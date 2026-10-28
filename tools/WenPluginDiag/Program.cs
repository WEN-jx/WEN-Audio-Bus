using System.Globalization;
using System.Text;
using WenAudioBus.Core.Dsp;
using WenAudioBus.Core.Plugins;

namespace WenPluginDiag;

/// <summary>
/// Answers one question about the plugin path: does a real VST3 module accept the format the
/// engine hands it, and does a block of audio come back out of it changed?
/// </summary>
/// <remarks>
/// <para>
/// <b>Why a separate harness.</b> The product reports a plugin as loaded from the moment the
/// instance exists, but "loaded" and "processing" are two different facts. <see cref="Vst3PluginStage"/>
/// declines to run a plugin whose <c>Configure</c> failed, and it does so silently: the stage stays
/// in the chain, the rack still shows the plugin, and the only symptom is that the sound is
/// unchanged. This tool walks the same steps the audio thread walks and prints the answer at each
/// one, so the failure has a name instead of a symptom.
/// </para>
/// <para>
/// It runs the raw instance <i>and</i> the stage, because the stage adds two steps of its own
/// (interleaving, and the <c>_prepared</c> flag that gates <c>Process</c>). A plugin that works
/// raw but not through the stage is a host defect; one that fails raw is the plugin's own refusal.
/// </para>
/// </remarks>
internal static class Program
{
    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        var options = Parse(args);

        if (!options.TryGetValue("module", out var modulePath) || modulePath.Length == 0)
        {
            Console.Error.WriteLine("usage: WenPluginDiag --module <path-to.vst3-or-dll> [--class <tuid>] "
                + "[--rate 48000] [--channels 2] [--block 1024] [--blocks 8] [--tone-db -20]");
            return 2;
        }

        if (!File.Exists(modulePath) && !Directory.Exists(modulePath))
        {
            Console.Error.WriteLine($"not found: {modulePath}");
            return 2;
        }

        int rate = Int(options, "rate", 48000);
        int channels = Int(options, "channels", 2);
        int block = Int(options, "block", AudioBlockFrames);
        int blocks = Int(options, "blocks", 8);
        double toneDb = Double(options, "tone-db", -20);

        Console.WriteLine($"module   : {modulePath}");
        Console.WriteLine($"format   : {rate} Hz / {channels} ch / {block} frames per block");

        // ---- 1. read the module -------------------------------------------------------------
        var descriptor = Vst3ModuleReader.TryRead(modulePath, modulePath, null, out var readFailure);
        if (descriptor is null)
        {
            Console.WriteLine($"READ     : FAILED - {readFailure}");
            return 1;
        }

        Console.WriteLine($"READ     : ok, {descriptor.Classes.Count} class(es), vendor '{descriptor.Vendor}'");

        var audioClasses = descriptor.AudioModules.ToList();
        if (audioClasses.Count == 0)
        {
            Console.WriteLine("READ     : the module publishes no audio module");
            return 1;
        }

        PluginClass? chosen = null;
        if (options.TryGetValue("class", out var wanted) && wanted.Length > 0)
        {
            chosen = audioClasses.FirstOrDefault(
                c => string.Equals(c.ClassId, wanted, StringComparison.OrdinalIgnoreCase));
            if (chosen is null)
            {
                Console.WriteLine($"CLASS    : no audio module with class id '{wanted}'. Candidates:");
                foreach (var c in audioClasses)
                {
                    Console.WriteLine($"           {c.ClassId}  {c.Name}");
                }

                return 1;
            }
        }
        else
        {
            chosen = audioClasses[0];
            Console.WriteLine($"CLASS    : {audioClasses.Count} audio module(s); using the first.");
            foreach (var c in audioClasses)
            {
                Console.WriteLine($"           {c.ClassId}  {c.Name}");
            }
        }

        Console.WriteLine($"CLASS    : {chosen.Name}  ({chosen.ClassId})");

        // ---- 2. create the instance ---------------------------------------------------------
        var instance = Vst3ProcessorInstance.TryCreate(descriptor, chosen, out var createFailure);
        if (instance is null)
        {
            Console.WriteLine($"CREATE   : FAILED - {createFailure}");
            return 1;
        }

        Console.WriteLine($"CREATE   : ok, controller {(instance.ControllerConnected ? "connected" : "absent")}"
            + (instance.ControllerClassId is null ? string.Empty : $" ({instance.ControllerClassId})"));

        try
        {
            var format = DspFormat.Create(rate, channels, block);

            // ---- 3. configure ------------------------------------------------------------------
            bool configured = instance.Configure(format);
            Console.WriteLine($"CONFIGURE: {(configured ? "ok" : "FAILED")}"
                + (configured ? string.Empty : $" - {instance.ConfigureFailure ?? "no reason reported"}"));

            if (configured)
            {
                Console.WriteLine($"           latency {instance.LatencySamples} samples "
                    + $"({instance.LatencySamples * 1000.0 / rate:0.00} ms), "
                    + $"known={instance.LatencyIsKnown}, tail={instance.TailSamples}");
            }

            // ---- 4. raw block ------------------------------------------------------------------
            if (configured)
            {
                RawBlock(instance, rate, channels, block, blocks, toneDb);
            }

            // ---- 5. the product path: the stage ------------------------------------------------
            var stage = new Vst3PluginStage(chosen.Name, "diag#0");
            stage.SetPluginClass(chosen);
            stage.Attach(instance);

            stage.Prepare(format);
            StageBlock(stage, rate, channels, block, blocks, toneDb);
        }
        finally
        {
            instance.Destroy();
        }

        return 0;
    }

    private const int AudioBlockFrames = 1024;

    private static void RawBlock(Vst3ProcessorInstance instance, int rate, int channels,
                                 int block, int blocks, double toneDb)
    {
        int samples = block * channels;
        var input = new float[samples];
        var output = new float[samples];
        Tone(input, rate, channels, block, toneDb);

        double inRms = Rms(input, samples);
        var statuses = new Dictionary<string, int>(StringComparer.Ordinal);
        double outRms = 0;
        bool identical = true;

        for (int i = 0; i < blocks; i++)
        {
            Array.Clear(output);
            var outcome = instance.Process(input, output, block, channels);
            string key = outcome.Status + (string.IsNullOrEmpty(outcome.Detail) ? string.Empty : ": " + outcome.Detail);
            statuses[key] = statuses.GetValueOrDefault(key) + 1;

            if (i == blocks - 1)
            {
                outRms = Rms(output, samples);
                for (int s = 0; s < samples; s++)
                {
                    if (output[s] != input[s])
                    {
                        identical = false;
                        break;
                    }
                }
            }
        }

        Console.WriteLine("RAW      : " + string.Join(", ", statuses.Select(p => $"{p.Key} x{p.Value}")));
        Console.WriteLine($"           in {Db(inRms):0.0} dBFS -> out {Db(outRms):0.0} dBFS"
            + (identical ? "  (output identical to input: the plugin did not change the block)" : "  (block changed)"));
    }

    private static void StageBlock(Vst3PluginStage stage, int rate, int channels,
                                   int block, int blocks, double toneDb)
    {
        int samples = block * channels;
        var buffer = new float[samples];
        Tone(buffer, rate, channels, block, toneDb);
        double inRms = Rms(buffer, samples);

        string failure = string.Empty;
        double outRms = 0;
        bool identical = true;

        try
        {
            for (int i = 0; i < blocks; i++)
            {
                var work = (float[])buffer.Clone();
                stage.Process(work, 0, block);

                if (i == blocks - 1)
                {
                    outRms = Rms(work, samples);
                    for (int s = 0; s < samples; s++)
                    {
                        if (work[s] != buffer[s])
                        {
                            identical = false;
                            break;
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            failure = ex.GetType().Name + ": " + ex.Message;
        }

        Console.WriteLine($"STAGE    : {(failure.Length == 0 ? "processed" : "THREW - " + failure)}");
        Console.WriteLine($"           in {Db(inRms):0.0} dBFS -> out {Db(outRms):0.0} dBFS"
            + (identical ? "  (unchanged: the stage did not run the plugin)" : "  (block changed)"));
        Console.WriteLine($"           instance attached={stage.HasInstance}, slot={stage.SlotState}");
    }

    private static void Tone(float[] buffer, int rate, int channels, int block, double db)
    {
        double amplitude = Math.Pow(10, db / 20.0);
        for (int frame = 0; frame < block; frame++)
        {
            float value = (float)(amplitude * Math.Sin(2 * Math.PI * 440.0 * frame / rate));
            for (int channel = 0; channel < channels; channel++)
            {
                buffer[frame * channels + channel] = value;
            }
        }
    }

    private static double Rms(float[] buffer, int samples)
    {
        double sum = 0;
        for (int i = 0; i < samples; i++)
        {
            sum += buffer[i] * (double)buffer[i];
        }

        return Math.Sqrt(sum / Math.Max(1, samples));
    }

    private static double Db(double linear) => 20 * Math.Log10(Math.Max(linear, 1e-12));

    private static Dictionary<string, string> Parse(string[] args)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (!arg.StartsWith("--", StringComparison.Ordinal))
            {
                continue;
            }

            string key = arg[2..];
            if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                map[key] = args[++i];
            }
            else
            {
                map[key] = "true";
            }
        }

        return map;
    }

    private static int Int(Dictionary<string, string> o, string k, int fallback) =>
        o.TryGetValue(k, out var v)
        && int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int r) ? r : fallback;

    private static double Double(Dictionary<string, string> o, string k, double fallback) =>
        o.TryGetValue(k, out var v)
        && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double r) ? r : fallback;
}
