using System.Windows.Threading;
using WenAudioBus.Core.Dsp;

namespace WenAudioBus.Core.Plugins.Bridge;

/// <summary>
/// How the bridge shows a plugin's editor.
/// </summary>
/// <remarks>
/// An interface rather than a direct reference to the window types, so the bridge's core stays
/// free of any dependency on the UI layer. The bridge process is the only place a plugin GUI can
/// live: a view attached to a window in the product's own process would put the plugin's drawing
/// code — and its crashes — back inside the product.
/// </remarks>
internal interface IPluginEditorSurface
{
    /// <summary>Whether an editor is currently open.</summary>
    bool IsOpen { get; }

    /// <summary>
    /// Opens the plugin's editor, either as its own window or inside one the product supplies.
    /// </summary>
    /// <param name="instance">The loaded plugin whose editor is wanted.</param>
    /// <param name="hostWindow">
    /// A window belonging to the product to embed the editor in, or zero for a top-level window.
    /// The child creates its window as a child of this handle; nothing is reparented afterwards,
    /// because a window created in the wrong style from the start is the bug that costs a day.
    /// </param>
    /// <param name="editorWindow">The editor's window handle, for the product to size and clip.</param>
    /// <param name="failure">Why it could not be shown, when the answer is false.</param>
    bool Open(Vst3ProcessorInstance instance, IntPtr hostWindow, out IntPtr editorWindow, out string? failure);

    /// <summary>Destroys the editor. Safe to call when nothing is open.</summary>
    void Close();
}

/// <summary>
/// The bridge child's service loop: one thread that answers commands and processes audio.
/// </summary>
/// <remarks>
/// <para>
/// <b>One thread, two channels.</b> The loop waits on the command event and the audio event at
/// once, so a single thread serves both. Two threads would need a gate between them, and that gate
/// would be held by the audio thread — the unbounded block §14.1 forbids. One thread cannot
/// deadlock against itself.
/// </para>
/// <para>
/// <b>What the child does with a plugin fault.</b> It records the fault, passes the input through
/// so the block is not lost, and keeps serving. The parent turns the recorded fault into an
/// exception, which is what makes the engine isolate the stage. The child never exits because a
/// plugin misbehaved: staying alive is what lets the next block be tried.
/// </para>
/// </remarks>
internal sealed class PluginBridgeServer : IDisposable
{
    private readonly string _objectName;
    private readonly Dispatcher? _dispatcher;
    private readonly IPluginEditorSurface? _editor;

    private PluginBridgeMemory? _memory;
    private PluginBridgeEvents? _events;
    private Thread? _thread;

    private Vst3ProcessorInstance? _instance;
    private IReadOnlyList<PluginParameterInfo> _parameters = [];
    private float[] _planarIn = [];
    private float[] _planarOut = [];

    /// <summary>
    /// The bytes the current command was given.
    /// </summary>
    /// <remarks>
    /// Lifted out of the shared region before the command runs, and the length field cleared with
    /// it. Without that, a command that returns no payload would leave the request's bytes sitting
    /// where the parent expects its answer, and the parent would read its own request back as a
    /// response.
    /// </remarks>
    private byte[] _requestPayload = [];

    private int _sampleRate;
    private int _channels;
    private int _maxBlockFrames;
    private int _tailBlocks;
    private int _tailDeclaredBlocks;
    private bool _configured;
    private bool _bypass;
    private volatile bool _running = true;

    public PluginBridgeServer(string objectName, Dispatcher? dispatcher, IPluginEditorSurface? editor)
    {
        _objectName = objectName ?? throw new ArgumentNullException(nameof(objectName));
        _dispatcher = dispatcher;
        _editor = editor;
    }

    /// <summary>Opens the shared objects and starts the loop on its own thread.</summary>
    public void Start()
    {
        _memory = PluginBridgeMemory.OpenExisting(_objectName);
        _events = PluginBridgeEvents.Open(_objectName);

        // The handshake is written before the loop starts, so a parent that is already waiting on
        // the ack event is released as soon as this call completes.
        var memory = _memory;
        memory.Write(PluginBridgeField.Version, PluginBridgeProtocol.Version);
        memory.Write(PluginBridgeField.ChildProcessId, Environment.ProcessId);
        memory.Write(PluginBridgeField.State, PluginBridgeState.Idle);

        _thread = new Thread(RunLoop)
        {
            IsBackground = true,
            Name = "wen-plugin-bridge",
        };

        _thread.Start();

        // Tells the parent the child is up. The parent's wait is also its startup-failure detector,
        // so this signal is the difference between "ready" and "the child died".
        _events.SignalAck();
    }

    /// <summary>Signals the loop to end and waits briefly for it.</summary>
    public void Stop()
    {
        _running = false;
        _events?.SignalCommand();
        _thread?.Join(TimeSpan.FromSeconds(3));
    }

    private void RunLoop()
    {
        var memory = _memory;
        var events = _events;

        if (memory is null || events is null)
        {
            return;
        }

        while (_running)
        {
            int index = events.WaitForService(100);

            if (index == PluginBridgeEvents.CommandIndex)
            {
                int command = memory.Read(PluginBridgeField.Command);

                // Shutdown is answered before it is acted on, so the parent is never left waiting
                // on a child that has already decided to leave.
                if (command == PluginBridgeCommand.Shutdown)
                {
                    memory.Write(PluginBridgeField.State, PluginBridgeState.Stopping);
                    CompleteCommand(memory, events, PluginBridgeStatus.Ok);
                    break;
                }

                HandleCommand(memory, events);
            }
            else if (index == PluginBridgeEvents.AudioIndex)
            {
                HandleAudio(memory, events);
            }
            else
            {
                memory.Write(
                    PluginBridgeField.Heartbeat,
                    memory.Read(PluginBridgeField.Heartbeat) + 1);
            }
        }

        Teardown();

        memory.Write(PluginBridgeField.State, PluginBridgeState.Stopping);

        // The child has nothing left to do, so the application it belongs to should end. Called
        // through the dispatcher because the process owns one.
        try
        {
            _dispatcher?.InvokeShutdown();
        }
        catch (Exception)
        {
            // The dispatcher may already be gone; the process is ending either way.
        }
    }

    // -----------------------------------------------------------------
    // Commands
    // -----------------------------------------------------------------

    private void HandleCommand(PluginBridgeMemory memory, PluginBridgeEvents events)
    {
        memory.Write(PluginBridgeField.State, PluginBridgeState.Busy);

        int command = memory.Read(PluginBridgeField.Command);

        // The request's bytes are taken out of the region first, and the length field is cleared,
        // so the response starts from a clean slate whatever the command decides to write.
        _requestPayload = memory.ReadPayload(memory.Read(PluginBridgeField.PayloadLength));
        memory.Write(PluginBridgeField.PayloadLength, 0);

        int status;
        string message;

        try
        {
            status = Execute(command, memory, out message);
        }
        catch (Exception ex)
        {
            status = PluginBridgeStatus.Internal;
            message = ex.Message;
        }

        if (status != PluginBridgeStatus.Ok && !string.IsNullOrEmpty(message))
        {
            // The payload carries the reason, so the parent can report something specific instead
            // of only a numeric code.
            memory.WritePayloadText(message);
        }

        memory.Write(PluginBridgeField.State, PluginBridgeState.Idle);
        CompleteCommand(memory, events, status);
    }

    private static void CompleteCommand(PluginBridgeMemory memory, PluginBridgeEvents events, int status)
    {
        memory.Write(PluginBridgeField.Status, status);
        memory.Write(PluginBridgeField.AckSeq, memory.Read(PluginBridgeField.CommandSeq));
        events.SignalAck();
    }

    private int Execute(int command, PluginBridgeMemory memory, out string message)
    {
        message = string.Empty;

        switch (command)
        {
            case PluginBridgeCommand.Ping:
                return PluginBridgeStatus.Ok;

            case PluginBridgeCommand.Load:
                return Load(memory, out message);

            case PluginBridgeCommand.Unload:
                return Unload();

            case PluginBridgeCommand.Configure:
                return Configure(memory, out message);

            case PluginBridgeCommand.SetBypass:
                _bypass = memory.Read(PluginBridgeField.ArgI0) != 0;
                return PluginBridgeStatus.Ok;

            case PluginBridgeCommand.GetParameterInfo:
                return GetParameterInfo(memory, out message);

            case PluginBridgeCommand.SetParameter:
                return SetParameter(memory, out message);

            case PluginBridgeCommand.GetState:
                return GetState(memory, out message);

            case PluginBridgeCommand.SetState:
                return SetState(memory, out message);

            case PluginBridgeCommand.OpenEditor:
                return OpenEditor(out message);

            case PluginBridgeCommand.CloseEditor:
                _editor?.Close();
                return PluginBridgeStatus.Ok;

            case PluginBridgeCommand.AttachEditor:
                return AttachEditor(memory, out message);

            case PluginBridgeCommand.GetTelemetry:
                WriteTelemetry(memory);
                return PluginBridgeStatus.Ok;

            case PluginBridgeCommand.Reset:
                return ResetPlugin();

            case PluginBridgeCommand.Scan:
                return Scan(memory, out message);

            default:
                message = $"unknown command {command}";
                return PluginBridgeStatus.UnknownCommand;
        }
    }

    private int Load(PluginBridgeMemory memory, out string message)
    {
        message = string.Empty;

        string path = System.Text.Encoding.UTF8.GetString(_requestPayload);
        int classIndex = memory.Read(PluginBridgeField.ArgI0);

        if (string.IsNullOrWhiteSpace(path))
        {
            message = "no module path was supplied";
            return PluginBridgeStatus.BadArgument;
        }

        Unload();

        // The child re-reads the module rather than receiving a serialised descriptor. The module
        // is on this machine and the reader is the same one the parent used, so the class indices
        // agree by construction; passing a descriptor across would mean inventing a second format
        // for data that is already readable here.
        var scanner = new PluginScanner();
        var entry = scanner.Inspect(path);

        if (entry.Descriptor is not { } descriptor)
        {
            message = entry.Failure ?? "the module could not be read";
            return PluginBridgeStatus.PluginFault;
        }

        if (classIndex < 0 || classIndex >= descriptor.Classes.Count)
        {
            message = $"class index {classIndex} is out of range for '{descriptor.FileName}'";
            return PluginBridgeStatus.BadArgument;
        }

        var pluginClass = descriptor.Classes[classIndex];
        var instance = Vst3ProcessorInstance.TryCreate(descriptor, pluginClass, out var failure);

        if (instance is null)
        {
            message = failure ?? "the plugin could not be created";
            return PluginBridgeStatus.PluginFault;
        }

        _instance = instance;
        _parameters = instance.ReadParameters();

        memory.Write(PluginBridgeField.HasController, instance.HasController ? 1 : 0);
        memory.Write(PluginBridgeField.ParameterCount, _parameters.Count);
        memory.Write(PluginBridgeField.LatencyKnown, 0);
        memory.Write(PluginBridgeField.LatencySamples, 0);
        memory.Write(PluginBridgeField.TailBlocks, 0);
        memory.Write(PluginBridgeField.TailDeclaredBlocks, 0);
        memory.Write(PluginBridgeField.TailInfinite, 0);

        return PluginBridgeStatus.Ok;
    }

    private int Unload()
    {
        _editor?.Close();

        var instance = _instance;
        _instance = null;
        _parameters = [];
        _configured = false;
        _tailBlocks = 0;
        _tailDeclaredBlocks = 0;

        // Destroying the instance is what unloads the module. Doing it here, on the command thread,
        // is the point of the whole design: the crash-prone teardown is nowhere near the audio
        // path and, if it takes the process down, it takes only the child.
        instance?.Destroy();
        return PluginBridgeStatus.Ok;
    }

    private int Configure(PluginBridgeMemory memory, out string message)
    {
        message = string.Empty;

        var instance = _instance;
        if (instance is null)
        {
            message = "no plugin is loaded";
            return PluginBridgeStatus.NotLoaded;
        }

        _sampleRate = memory.Read(PluginBridgeField.ArgI0);
        _channels = memory.Read(PluginBridgeField.ArgI1);
        _maxBlockFrames = memory.Read(PluginBridgeField.ArgI2);

        var format = DspFormat.Create(_sampleRate, _channels, _maxBlockFrames);
        _sampleRate = format.SampleRate;
        _channels = format.Channels;
        _maxBlockFrames = format.MaxBlockFrames;

        int samples = format.SampleCount(format.MaxBlockFrames);
        if (_planarIn.Length < samples)
        {
            _planarIn = new float[samples];
            _planarOut = new float[samples];
        }

        _configured = false;

        if (!instance.Configure(format))
        {
            message = "the plugin refused the format";
            return PluginBridgeStatus.PluginFault;
        }

        // The tail is converted to blocks here, once, using the same block size the parent will
        // use. The plugin's report is in samples and is the only source: nothing here invents a
        // tail, and nothing here assumes one when the plugin reported none.
        _tailDeclaredBlocks = instance.TailSamples == 0
            ? 0
            : (int)Math.Min(
                int.MaxValue,
                Math.Ceiling((double)instance.TailSamples / Math.Max(1, format.MaxBlockFrames)));

        _tailBlocks = _tailDeclaredBlocks;
        _configured = true;

        WriteTelemetry(memory);
        return PluginBridgeStatus.Ok;
    }

    private int GetParameterInfo(PluginBridgeMemory memory, out string message)
    {
        message = string.Empty;

        int index = memory.Read(PluginBridgeField.ArgI0);
        if (index < 0 || index >= _parameters.Count)
        {
            message = $"parameter index {index} is out of range";
            return PluginBridgeStatus.BadArgument;
        }

        var parameter = _parameters[index];
        memory.Write(PluginBridgeField.ResultI0, (int)parameter.Id);
        memory.Write(PluginBridgeField.ResultI1, parameter.StepCount);
        memory.WriteDouble(PluginBridgeField.ResultD0, parameter.DefaultNormalized);

        // Title and units travel as one payload with a unit separator between them, which avoids
        // inventing a nested structure for two short strings.
        memory.WritePayloadText(parameter.Title + "\u001f" + parameter.Units);
        return PluginBridgeStatus.Ok;
    }

    private int SetParameter(PluginBridgeMemory memory, out string message)
    {
        message = string.Empty;

        var instance = _instance;
        if (instance is null)
        {
            message = "no plugin is loaded";
            return PluginBridgeStatus.NotLoaded;
        }

        int index = memory.Read(PluginBridgeField.ArgI0);
        if (index < 0 || index >= _parameters.Count)
        {
            message = $"parameter index {index} is out of range";
            return PluginBridgeStatus.BadArgument;
        }

        uint id = _parameters[index].Id;
        double value = memory.ReadDouble(PluginBridgeField.ArgD0);

        if (double.IsNaN(value))
        {
            // A read is expressed as a write of nothing, so the read path and the write path share
            // one command and cannot drift apart.
            memory.WriteDouble(PluginBridgeField.ResultD0, instance.GetParameter(id));
            return PluginBridgeStatus.Ok;
        }

        if (!instance.SetParameter(id, value))
        {
            message = "the plugin refused the value";
            return PluginBridgeStatus.PluginFault;
        }

        // The read-back is the plugin's own answer, not the value that was asked for: a plugin
        // that quantises must be seen to have quantised.
        memory.WriteDouble(PluginBridgeField.ResultD0, instance.GetParameter(id));
        return PluginBridgeStatus.Ok;
    }

    private int GetState(PluginBridgeMemory memory, out string message)
    {
        message = string.Empty;

        var instance = _instance;
        if (instance is null)
        {
            message = "no plugin is loaded";
            return PluginBridgeStatus.NotLoaded;
        }

        var state = instance.CaptureControllerState();
        if (state is null)
        {
            message = "the plugin did not produce a state";
            return PluginBridgeStatus.PluginFault;
        }

        memory.WritePayload(state);
        return PluginBridgeStatus.Ok;
    }

    private int SetState(PluginBridgeMemory memory, out string message)
    {
        message = string.Empty;

        var instance = _instance;
        if (instance is null)
        {
            message = "no plugin is loaded";
            return PluginBridgeStatus.NotLoaded;
        }

        var state = _requestPayload;
        if (!instance.RestoreControllerState(state))
        {
            message = "the plugin refused the state";
            return PluginBridgeStatus.PluginFault;
        }

        return PluginBridgeStatus.Ok;
    }

    private int OpenEditor(out string message)
    {
        message = string.Empty;

        var instance = _instance;
        if (instance is null)
        {
            message = "no plugin is loaded";
            return PluginBridgeStatus.NotLoaded;
        }

        if (_editor is null)
        {
            message = "this bridge has no editor surface";
            return PluginBridgeStatus.Internal;
        }

        // A window must be created on the thread that owns the dispatcher, so the request is
        // marshalled there and the answer is waited for. This is the control plane, so blocking is
        // acceptable here in a way it never is on the audio path.
        bool opened = false;
        string? failure = null;
        IntPtr window = IntPtr.Zero;

        void Open() => opened = _editor.Open(instance, IntPtr.Zero, out window, out failure);

        if (_dispatcher is null || _dispatcher.CheckAccess())
        {
            Open();
        }
        else
        {
            _dispatcher.Invoke(Open);
        }

        if (!opened)
        {
            message = failure ?? "the editor could not be shown";
            return PluginBridgeStatus.PluginFault;
        }

        return PluginBridgeStatus.Ok;
    }

    /// <summary>
    /// Creates the editor inside a window the product owns.
    /// </summary>
    /// <remarks>
    /// The product sends the handle in the payload and gets the editor's own handle back the same
    /// way, because a window handle is 64 bits and the command's integer arguments are 32. The
    /// editor is created as a child of that handle from the start: a window created top-level and
    /// reparented afterwards keeps its own style, its own frame and its own z-order, which is why
    /// the "embedded" editors people ship that way still look like windows.
    /// </remarks>
    private int AttachEditor(PluginBridgeMemory memory, out string message)
    {
        message = string.Empty;

        var instance = _instance;
        if (instance is null)
        {
            message = "no plugin is loaded";
            return PluginBridgeStatus.NotLoaded;
        }

        if (_editor is null)
        {
            message = "this bridge has no editor surface";
            return PluginBridgeStatus.Internal;
        }

        var handleBytes = memory.ReadPayload(sizeof(long));
        if (handleBytes.Length < sizeof(long))
        {
            message = "the product did not send a window to embed the editor in";
            return PluginBridgeStatus.BadArgument;
        }

        var hostWindow = new IntPtr(BitConverter.ToInt64(handleBytes, 0));
        if (hostWindow == IntPtr.Zero)
        {
            message = "the product did not send a window to embed the editor in";
            return PluginBridgeStatus.BadArgument;
        }

        bool attached = false;
        string? failure = null;
        IntPtr window = IntPtr.Zero;

        void Attach() => attached = _editor.Open(instance, hostWindow, out window, out failure);

        if (_dispatcher is null || _dispatcher.CheckAccess())
        {
            Attach();
        }
        else
        {
            _dispatcher.Invoke(Attach);
        }

        if (!attached || window == IntPtr.Zero)
        {
            message = failure ?? "the editor could not be attached to the product's window";
            return PluginBridgeStatus.PluginFault;
        }

        memory.WritePayload(BitConverter.GetBytes(window.ToInt64()));
        return PluginBridgeStatus.Ok;
    }

    private int ResetPlugin()
    {
        var instance = _instance;
        if (instance is null)
        {
            return PluginBridgeStatus.NotLoaded;
        }

        instance.ResetProcessing();
        _tailBlocks = _tailDeclaredBlocks;
        return PluginBridgeStatus.Ok;
    }

    private int Scan(PluginBridgeMemory memory, out string message)
    {
        message = string.Empty;

        string raw = System.Text.Encoding.UTF8.GetString(_requestPayload);
        var roots = raw
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();

        if (roots.Count == 0)
        {
            roots.AddRange(PluginScanner.DefaultRoots());
        }

        var scanner = new PluginScanner();
        var entries = scanner.Scan(roots);

        // Entries are newline separated; an entry's fields are tab separated; the classes inside an
        // entry are separated by a unit separator and their own fields by a record separator. Three
        // levels, three different characters, so no field can be mistaken for a delimiter.
        var builder = new System.Text.StringBuilder();
        foreach (var entry in entries)
        {
            if (builder.Length > 0)
            {
                builder.Append('\n');
            }

            builder.Append(entry.Path).Append('\t');
            builder.Append(entry.Failure ?? string.Empty).Append('\t');

            var descriptor = entry.Descriptor;
            if (descriptor is null)
            {
                continue;
            }

            builder.Append(descriptor.Vendor).Append('\t');

            for (int i = 0; i < descriptor.Classes.Count; i++)
            {
                if (i > 0)
                {
                    builder.Append('\u001f');
                }

                var pluginClass = descriptor.Classes[i];
                builder.Append(pluginClass.Name).Append('\u001e');
                builder.Append(pluginClass.ClassId).Append('\u001e');
                builder.Append(pluginClass.ClassIndex).Append('\u001e');
                builder.Append(pluginClass.Category);
            }
        }

        memory.WritePayloadText(builder.ToString());
        return PluginBridgeStatus.Ok;
    }

    private void WriteTelemetry(PluginBridgeMemory memory)
    {
        var instance = _instance;

        memory.Write(PluginBridgeField.LatencySamples, instance?.LatencySamples ?? 0);
        memory.Write(PluginBridgeField.LatencyKnown, instance?.LatencyIsKnown == true ? 1 : 0);
        memory.Write(PluginBridgeField.HasController, instance?.HasController == true ? 1 : 0);
        memory.Write(PluginBridgeField.ParameterCount, _parameters.Count);
        memory.Write(PluginBridgeField.TailBlocks, _tailBlocks);
        memory.Write(PluginBridgeField.TailDeclaredBlocks, _tailDeclaredBlocks);
        memory.Write(PluginBridgeField.TailInfinite, instance?.HasInfiniteTail == true ? 1 : 0);
        memory.Write(PluginBridgeField.Channels, _channels);
        memory.Write(PluginBridgeField.MaxBlockFrames, _maxBlockFrames);
        memory.Write(PluginBridgeField.SampleRate, _sampleRate);
    }

    // -----------------------------------------------------------------
    // Audio
    // -----------------------------------------------------------------

    private void HandleAudio(PluginBridgeMemory memory, PluginBridgeEvents events)
    {
        int frames = memory.Read(PluginBridgeField.AudioFrames);
        int channels = memory.Read(PluginBridgeField.AudioChannels);
        int flags = memory.Read(PluginBridgeField.AudioFlags);
        memory.Write(PluginBridgeField.AudioFlags, 0);
        memory.Write(PluginBridgeField.FaultCode, 0);

        int samples = frames * channels;
        bool answered = false;

        if (frames > 0 && channels > 0 && samples > 0
            && samples <= _planarIn.Length && samples <= _planarOut.Length)
        {
            memory.ReadAudioIn(_planarIn, samples);

            bool processed = false;
            var instance = _instance;

            if (instance is not null && _configured && !_bypass)
            {
                try
                {
                    var outcome = instance.Process(_planarIn, _planarOut, frames, channels);
                    if (outcome.Status == Vst3ProcessStatus.Success)
                    {
                        processed = true;
                    }
                    else
                    {
                        // Recorded rather than thrown: the child stays alive to serve the next
                        // block, and the parent converts the code into the exception the engine's
                        // fault containment is driven by.
                        memory.Write(PluginBridgeField.FaultCode, 100 + (int)outcome.Status);
                    }
                }
                catch (Exception)
                {
                    memory.Write(PluginBridgeField.FaultCode, 500);
                }
            }

            if (!processed)
            {
                // Pass-through. A block must always be answered, or the parent's bounded wait would
                // expire on a child that was merely unconfigured.
                Array.Copy(_planarIn, _planarOut, samples);
            }

            if ((flags & PluginBridgeAudioFlag.RearmTail) != 0)
            {
                _tailBlocks = _tailDeclaredBlocks;
            }
            else if (_tailBlocks > 0)
            {
                _tailBlocks--;
            }

            memory.Write(PluginBridgeField.TailBlocks, _tailBlocks);
            memory.WriteAudioOut(_planarOut, samples);
            answered = true;
        }

        memory.Write(PluginBridgeField.AudioSeq, memory.Read(PluginBridgeField.AudioSeq) + 1);

        if (answered)
        {
            events.SignalAudioOut();
        }
        else
        {
            // Refuse invalid audio blocks explicitly with a fault code before signaling the parent,
            // so the parent isolates the fault immediately instead of reading stale/silent output.
            memory.Write(PluginBridgeField.FaultCode, 400);
            events.SignalAudioOut();
        }
    }

    private void Teardown()
    {
        try
        {
            Unload();
        }
        catch (Exception)
        {
            // The child is ending; a plugin that refuses to unload must not delay that.
        }

        _planarIn = [];
        _planarOut = [];
    }

    public void Dispose()
    {
        Stop();
        _events?.Dispose();
        _events = null;
        _memory?.Dispose();
        _memory = null;
    }
}
