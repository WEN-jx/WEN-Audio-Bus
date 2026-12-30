using WenAudioBus.Core.Localization;

namespace WenAudioBus.Core.Plugins;

/// <summary>
/// Maps VST3 plugin metadata into Pro Tools-style insert categories.
/// </summary>
/// <remarks>
/// Prefers real VST3 <c>subCategories</c> from <c>IPluginFactory2::getClassInfo2</c>, and falls
/// back to deterministic name/vendor rules so previously scanned indexes are categorized instantly
/// without forcing a slow full rescan.
/// </remarks>
internal static class PluginCategoryClassifier
{
    public const string All = "all";
    public const string Eq = "eq";
    public const string Dynamics = "dynamics";
    public const string Reverb = "reverb";
    public const string Delay = "delay";
    public const string ChannelStrip = "channel_strip";
    public const string Pitch = "pitch";
    public const string Distortion = "distortion";
    public const string Modulation = "modulation";
    public const string Restoration = "restoration";
    public const string Mastering = "mastering";
    public const string Instrument = "instrument";
    public const string Tools = "tools";
    public const string Other = "other";

    /// <summary>Display order mirroring a DAW insert menu.</summary>
    public static readonly IReadOnlyList<string> OrderedKeys =
    [
        Eq,
        Dynamics,
        Reverb,
        Delay,
        ChannelStrip,
        Pitch,
        Distortion,
        Modulation,
        Restoration,
        Mastering,
        Instrument,
        Tools,
        Other,
    ];

    public static string LabelFor(string key) => key switch
    {
        All => Strings.Current["Cat.All"],
        Eq => Strings.Current["Cat.Eq"],
        Dynamics => Strings.Current["Cat.Dynamics"],
        Reverb => Strings.Current["Cat.Reverb"],
        Delay => Strings.Current["Cat.Delay"],
        ChannelStrip => Strings.Current["Cat.ChannelStrip"],
        Pitch => Strings.Current["Cat.Pitch"],
        Distortion => Strings.Current["Cat.Distortion"],
        Modulation => Strings.Current["Cat.Modulation"],
        Restoration => Strings.Current["Cat.Restoration"],
        Mastering => Strings.Current["Cat.Mastering"],
        Instrument => Strings.Current["Cat.Instrument"],
        Tools => Strings.Current["Cat.Tools"],
        _ => Strings.Current["Cat.Other"],
    };

    public static string Classify(PluginDescriptor descriptor, PluginClass pluginClass)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(pluginClass);
        return Classify(pluginClass.SubCategories, pluginClass.Name, descriptor.Vendor, descriptor.FileName);
    }

    public static string Classify(string? subCategories, string? name, string? vendor, string? fileName)
    {
        if (TryFromSubCategories(subCategories, out var fromVst3))
        {
            return fromVst3;
        }

        var n = (name ?? string.Empty).Trim();
        var v = (vendor ?? string.Empty).Trim();
        var f = (fileName ?? string.Empty).Trim();
        // Match primarily against the plugin display name (file name often embeds vendor names like "FabFilter").
        var combined = $"{n} {f}";

        // Restoration / noise reduction checked first so "DeReverb" / "DeRoom" never land in Reverb.
        if (HasAny(combined,
            "deroom", "dereverb", "de-reverb", "de-feedback", "defeedback",
            "clarity vx", "dxrevive", "voicegate", "dialogueenhance", "dialogue enhance",
            "z-noise", "x-noise", "ns1", "denoise", "de-noise", "declick", "de-click",
            "dehum", "de-hum", "declip", "de-clip", "everclean", "restoration", "rx "))
        {
            return Restoration;
        }

        // Mastering / surround upmix-downmix.
        if (HasAny(combined,
            "ozone", "dts neural", "upmix", "downmix", "mono2stereo", "mastering",
            "surround", "atmos", "ambisonic"))
        {
            return Mastering;
        }

        // Instruments & sound-design generators (checked before short words like "one" or "twin").
        if (HasAny(combined,
            "keyscape", "omnisphere", "trilian", "serum", "massive", "kontakt",
            "weaponiser", "krotos studio", "fabfilter one", "fabfilter twin",
            "synth", "piano", "sampler")
            || (v.Contains("FabFilter", StringComparison.OrdinalIgnoreCase)
                && (EqualsWord(n, "One") || n.StartsWith("Twin", StringComparison.OrdinalIgnoreCase)))
            || (v.Contains("Krotos", StringComparison.OrdinalIgnoreCase)
                && n.StartsWith("Concept", StringComparison.OrdinalIgnoreCase)))
        {
            return Instrument;
        }

        // Channel strips & plugin racks.
        if (HasAny(combined,
            "mixhub", "omni channel", "channel strip", "channelstrip",
            "studiorack", "multimod rack", "ssl 4000", "scheps", "api 550"))
        {
            return ChannelStrip;
        }

        // Pitch / harmony / vocal tuning.
        if (HasAny(combined,
            "waves tune", "autotune", "auto-tune", "melodyne", "pitch",
            "harmony", "ovox", "vocoder", "formant"))
        {
            return Pitch;
        }

        // Tools / metering / routing / analysis.
        if (HasAny(combined,
            "insight", "wlm", "loudness", "meter", "relay", "key detector",
            "waves stream", "analyzer", "scope", "tuner", "trim", "utility", "span", "youlean"))
        {
            return Tools;
        }

        // Delay / echo (before EQ so "FreqEcho" never matches "eq").
        if (HasAny(combined,
            "timeless", "freqecho", "delay", "echo", "echoboy", "h-delay", "repeater"))
        {
            return Delay;
        }

        // EQ / spectral shaping.
        if (HasAny(combined,
            "pro-q", "shape it", "spectralbalance", "spectral balance",
            "equalizer", "equaliser", "linear phase", "pultec")
            || HasWord(combined, "eq"))
        {
            return Eq;
        }

        // Dynamics (compressors, limiters, gates, de-essers, transient shapers).
        if (HasAny(combined,
            "pro-c", "pro-l", "pro-mb", "pro-g", "pro-ds",
            "transient", "compressor", "limiter", "de-esser", "deesser",
            "expander", "maximizer", "silk vocal", "la-2a", "1176")
            || HasWord(combined, "gate")
            || HasWord(combined, "comp"))
        {
            return Dynamics;
        }

        // Reverb / spatial / room simulation.
        if (HasAny(combined,
            "pro-r", "sparkverb", "exoverb", "dearvr", "chameleon",
            "magma springs", "spaceblender", "space rider", "airmusic", "place it",
            "reverb", "spring", "chamber", "convolution", "spatial")
            || HasWord(combined, "verb")
            || HasWord(combined, "plate")
            || HasWord(combined, "hall"))
        {
            return Reverb;
        }

        // Distortion / saturation / guitar & bass amps.
        if (HasAny(combined,
            "saturn", "voltage amps", "pretube", "obliterate",
            "saturat", "distort", "overdrive", "decapitator")
            || HasWord(combined, "fuzz")
            || HasWord(combined, "tape")
            || HasWord(combined, "tube")
            || HasWord(combined, "amp")
            || HasWord(combined, "amps")
            || HasWord(combined, "drive"))
        {
            return Distortion;
        }

        // Modulation / filters / creative FX (word-boundary "filter" ignores "FabFilter").
        if (HasAny(combined,
            "volcano", "simplon", "spacemodulator", "gemstones", "x-orcism",
            "dehumaniser", "chorus", "flanger", "phaser", "tremolo", "vibrato",
            "rotary", "modulat", "shifter")
            || HasWord(combined, "filter")
            || (v.Contains("FabFilter", StringComparison.OrdinalIgnoreCase)
                && EqualsWord(n, "Micro")))
        {
            return Modulation;
        }

        return Other;
    }

    private static bool TryFromSubCategories(string? subCategories, out string category)
    {
        category = Other;
        if (string.IsNullOrWhiteSpace(subCategories))
        {
            return false;
        }

        var tokens = subCategories
            .Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (tokens.Length == 0)
        {
            return false;
        }

        // Check specific tokens before broader ones like "Fx" or "Spatial".
        if (ContainsToken(tokens, "Restoration", "Noise Reduction", "De-Esser"))
        {
            if (ContainsToken(tokens, "De-Esser") && !ContainsToken(tokens, "Restoration", "Noise Reduction"))
            {
                category = Dynamics;
                return true;
            }

            category = Restoration;
            return true;
        }

        if (ContainsToken(tokens, "Instrument", "Synth", "Sampler", "Drum", "External"))
        {
            category = Instrument;
            return true;
        }

        if (ContainsToken(tokens, "Channel Strip"))
        {
            category = ChannelStrip;
            return true;
        }

        if (ContainsToken(tokens, "Mastering", "Surround", "Up-Downmix"))
        {
            category = Mastering;
            return true;
        }

        if (ContainsToken(tokens, "EQ", "Equalizer"))
        {
            category = Eq;
            return true;
        }

        if (ContainsToken(tokens, "Dynamics", "Compressor", "Limiter", "Gate", "Expander", "Transient"))
        {
            category = Dynamics;
            return true;
        }

        if (ContainsToken(tokens, "Delay"))
        {
            category = Delay;
            return true;
        }

        if (ContainsToken(tokens, "Reverb", "Spatial"))
        {
            category = Reverb;
            return true;
        }

        if (ContainsToken(tokens, "Pitch Shift", "Pitch"))
        {
            category = Pitch;
            return true;
        }

        if (ContainsToken(tokens, "Distortion", "Saturation", "Amplifier", "Guitar", "Bass"))
        {
            category = Distortion;
            return true;
        }

        if (ContainsToken(tokens, "Modulation", "Filter", "Vocoder", "Stereo"))
        {
            category = Modulation;
            return true;
        }

        if (ContainsToken(tokens, "Analyzer", "Tools", "Network", "Meter", "Generator"))
        {
            category = Tools;
            return true;
        }

        return false;
    }

    private static bool ContainsToken(string[] tokens, params string[] candidates)
    {
        foreach (var token in tokens)
        {
            foreach (var candidate in candidates)
            {
                if (token.Equals(candidate, StringComparison.OrdinalIgnoreCase)
                    || token.Contains(candidate, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool HasAny(string text, params string[] needles)
    {
        foreach (var needle in needles)
        {
            if (text.Contains(needle, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool EqualsWord(string text, string word) =>
        text.Equals(word, StringComparison.OrdinalIgnoreCase);

    private static bool HasWord(string text, string word)
    {
        int start = 0;
        while ((start = text.IndexOf(word, start, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            bool leftOk = start == 0 || !char.IsLetterOrDigit(text[start - 1]);
            int end = start + word.Length;
            bool rightOk = end >= text.Length || !char.IsLetterOrDigit(text[end]);
            if (leftOk && rightOk)
            {
                return true;
            }

            start += word.Length;
        }

        return false;
    }
}
