using System.Runtime.InteropServices;

namespace WenAudioBus.Core.Plugins;

/// <summary>The outcome of one plugin process call.</summary>
internal enum Vst3ProcessStatus
{
    /// <summary>The plugin processed the block.</summary>
    Success,

    /// <summary>The plugin is not configured, or was released, and must not be called.</summary>
    NotReady,

    /// <summary>The plugin reported an error for this block.</summary>
    Faulted,
}

/// <summary>The result of one <see cref="Vst3ProcessorInstance.Process"/> call.</summary>
/// <param name="Status">What happened.</param>
/// <param name="ResultCode">The raw code the plugin returned, for diagnostics.</param>
/// <param name="Detail">A short human-readable explanation when something went wrong.</param>
internal readonly record struct Vst3ProcessOutcome(
    Vst3ProcessStatus Status,
    int ResultCode,
    string? Detail)
{
    public static Vst3ProcessOutcome Success(int resultCode) =>
        new(Vst3ProcessStatus.Success, resultCode, null);

    public static Vst3ProcessOutcome NotReady(string detail) =>
        new(Vst3ProcessStatus.NotReady, 0, detail);

    public static Vst3ProcessOutcome Faulted(int resultCode, string detail) =>
        new(Vst3ProcessStatus.Faulted, resultCode, detail);
}

/// <summary>
/// A live VST3 audio processor: the module handle, the factory, the component and the processor
/// interface, with the lifetime rules that keep them in the right order.
/// </summary>
/// <remarks>
/// <para>
/// <b>This is the crash-prone object, and it is treated that way.</b> Creating a plugin instance
/// is the operation that kills hosts: of 67 audio modules measured on the development machine, 12
/// took the host process down during creation. Nothing here tries to make that impossible —
/// in-process, a native access violation cannot be caught. What this class does instead is make
/// the risk <i>survivable in the places it can be</i> and <i>contained in the places it cannot</i>:
/// creation goes through <see cref="Vst3PluginManager"/>, which owns instances and never lets the
/// audio thread touch this path, and every call that can leave the object half-built unwinds in
/// the correct order before it reports failure.
/// </para>
/// <para>
/// <b>Teardown order is not arbitrary.</b> The processor stops processing, the component stops
/// being active, the buses are deactivated, both halves terminate, and only then are interfaces
/// released and the module unloaded. Releasing the module before terminating the objects that
/// live in it is a use-after-free that usually looks like a random crash somewhere later.
/// </para>
/// <para>
/// <b>Latency and tail are reports, not assumptions.</b> §13.2 forbids treating an unreported
/// latency as zero, so <see cref="LatencyIsKnown"/> starts false and only becomes true once the
/// plugin has been configured and successfully asked.
/// </para>
/// </remarks>
internal sealed class Vst3ProcessorInstance
{
    private const int MediaTypeAudio = 0;
    private const int DirectionInput = 0;
    private const int DirectionOutput = 1;
    private const int SymbolicSampleSize32 = 0;
    private const int ProcessModeRealtime = 0;
    private const uint KInfiniteTailSamples = 0xFFFFFFFF;

    // Audio bus arrangement: the channel counts an audio module is being asked to accept.
    private const int ArrangementStereo = 3;

    private readonly object _gate = new();

    private IntPtr _module;
    private IntPtr _factory;
    private IntPtr _component;
    private IntPtr _processor;
    private IntPtr _controller;

    /// <summary>The host context handed to <c>initialize</c>, owned by this instance.</summary>
    private ManagedHostContext? _hostContext;

    private IntPtr _setupBuffer;
    private IntPtr _inputChannelPointers;
    private IntPtr _outputChannelPointers;
    private IntPtr _inputBusBuffer;
    private IntPtr _outputBusBuffer;
    private IntPtr _processDataBuffer;

    private IntPtr[] _inputChannelStorage = Array.Empty<IntPtr>();
    private IntPtr[] _outputChannelStorage = Array.Empty<IntPtr>();

    private bool _initialized;
    private bool _active;
    private bool _processing;
    private bool _configured;
    private bool _disposed;
    private string? _controllerFailure;
    private ManagedComponentHandler? _componentHandler;

    /// <summary>
    /// The channel a parameter takes to the audio half. Created with the instance because the
    /// processor reads it every block and it must never be missing.
    /// </summary>
    private readonly ManagedParameterChanges _parameterChanges = new();

    private int _channels;
    private int _maxBlockFrames;
    private int _latencySamples;
    private bool _latencyKnown;

    private Vst3ProcessorInstance()
    {
    }

    /// <summary>The class this instance was created from.</summary>
    public PluginClass Class { get; private init; } = null!;

    /// <summary>The binary this instance's module was loaded from.</summary>
    public string BinaryPath { get; private init; } = string.Empty;

    /// <summary>The plugin's declared latency in samples, or 0 when it has not reported one.</summary>
    public int LatencySamples => _latencySamples;

    /// <summary>
    /// Whether <see cref="LatencySamples"/> is the plugin's own report. False means the plugin
    /// has not been asked successfully, not that its latency is zero (§13.2).
    /// </summary>
    public bool LatencyIsKnown => _latencyKnown;

    /// <summary>
    /// The plugin's declared tail in samples, or 0 when it reported none.
    /// </summary>
    /// <remarks>
    /// A tail of <see cref="KInfiniteTailSamples"/> means the plugin never stops ringing — a
    /// reverb with an infinite decay, typically. That is modelled as an infinite tail rather than
    /// a very large one, because a large number would eventually be reached and the engine would
    /// then stand down while the plugin was still producing audio.
    /// </remarks>
    public uint TailSamples { get; private set; }

    /// <summary>True when the plugin reported a tail that never ends.</summary>
    public bool HasInfiniteTail => TailSamples == KInfiniteTailSamples;

    /// <summary>Whether a controller (the parameter half) is available for this instance.</summary>
    public bool HasController => _controller != IntPtr.Zero;

    /// <summary>True when the editing half is a class of its own rather than the component.</summary>
    public bool HasSeparateController => _controller != IntPtr.Zero && _controller != _component;

    /// <summary>Why a separate controller could not be created, when that is what happened.</summary>
    public string? ControllerFailure => _controllerFailure;

    /// <summary>True when a separate controller was connected to its component.</summary>
    public bool ControllerConnected { get; private set; }

    /// <summary>Diagnostics: the class the controller was created from.</summary>
    public string? ControllerClassId { get; private set; }

    /// <summary>The result of asking the component for <c>IConnectionPoint</c>.</summary>
    public int ComponentConnectionQuery { get; private set; }

    /// <summary>The result of asking the controller for <c>IConnectionPoint</c>.</summary>
    public int ControllerConnectionQuery { get; private set; }

    /// <summary>Diagnostics: what <c>IComponent::getState</c> answered while seeding the controller.</summary>
    public int ComponentGetStateResult { get; private set; } = int.MinValue;

    /// <summary>Diagnostics: what <c>IEditController::setComponentState</c> answered.</summary>
    public int ControllerSetComponentStateResult { get; private set; } = int.MinValue;

    /// <summary>Diagnostics: whether the separately created controller really answers <c>IEditController</c>.</summary>
    public int ControllerSelfCheck { get; private set; } = int.MinValue;

    /// <summary>
    /// Diagnostics: what asking the component itself for <c>IEditController</c> answered.
    /// </summary>
    /// <remarks>
    /// A success here may be <c>kResultTrue</c> (1) rather than <c>kResultOk</c> (0): JUCE's
    /// queryInterface answers 1, and treating that as a refusal is how a whole family of plugins
    /// lost its editors. The value is recorded so the answer can never again be assumed.
    /// </remarks>
    public int ComponentEditControllerQuery { get; private set; } = int.MinValue;

    /// <summary>Diagnostics: the component's object pointer and vtable pointer.</summary>
    public (IntPtr Object, IntPtr Vtable) ComponentIdentity =>
        (_component, _component == IntPtr.Zero ? IntPtr.Zero : Marshal.ReadIntPtr(_component));

    /// <summary>Diagnostics: the controller's object pointer and vtable pointer.</summary>
    public (IntPtr Object, IntPtr Vtable) ControllerIdentity =>
        (_controller, _controller == IntPtr.Zero ? IntPtr.Zero : Marshal.ReadIntPtr(_controller));

    /// <summary>Why the last view request failed, when it did.</summary>
    public string? ViewFailure { get; private set; }

    /// <summary>Raised on control/UI threads when the plugin reports an edit or state change.</summary>
    public Action? StateChanged { get; set; }

    /// <summary>Whether the processor is currently configured and able to run.</summary>
    public bool IsReady => _configured && !_disposed;

    /// <summary>
    /// Why the last <see cref="Configure"/> attempt failed, or null when it succeeded.
    /// </summary>
    /// <remarks>
    /// Configuration is the step that decides whether a plugin processes audio at all, and every
    /// way it can fail used to be silent: the stage simply declined to run the plugin and the rack
    /// still showed it as loaded. Naming the refused call is what turns "the sound does not reach
    /// the plugin" into a diagnosis.
    /// </remarks>
    public string? ConfigureFailure { get; private set; }

    /// <summary>
    /// Creates the instance. Returns <c>null</c> and a reason rather than throwing, because this
    /// is the call that is most likely to fail and the caller has to keep going regardless.
    /// </summary>
    public static Vst3ProcessorInstance? TryCreate(
        PluginDescriptor descriptor,
        PluginClass pluginClass,
        out string? failure)
    {
        failure = null;

        if (pluginClass.Kind != PluginClassKind.AudioModule)
        {
            failure = $"class '{pluginClass.Name}' is not an audio module";
            return null;
        }

        var instance = new Vst3ProcessorInstance
        {
            Class = pluginClass,
            BinaryPath = descriptor.BinaryPath,
        };

        if (!instance.LoadAndCreate(out failure))
        {
            instance.Destroy();
            return null;
        }

        return instance;
    }

    private bool LoadAndCreate(out string? failure)
    {
        failure = null;

        _module = LoadLibraryEx(BinaryPath, IntPtr.Zero, LoadWithAlteredSearchPath);
        if (_module == IntPtr.Zero)
        {
            failure = $"LoadLibraryEx failed with win32 error {Marshal.GetLastWin32Error()}";
            return false;
        }

        var export = GetProcAddress(_module, "GetPluginFactory");
        if (export == IntPtr.Zero)
        {
            failure = "module does not export GetPluginFactory";
            return false;
        }

        // The VST3 entry-point contract: when a module exports InitDll, the host must call it
        // before anything else in the module is used. WaveShell is the measured case - without
        // this call GetPluginFactory dies with an access violation, which is why every Waves
        // module read as "crashed" before this line existed.
        if (!TryInitDll(out var initFailure))
        {
            failure = initFailure;
            return false;
        }

        var getFactory = Marshal.GetDelegateForFunctionPointer<GetPluginFactoryFn>(export);
        _factory = getFactory();
        if (_factory == IntPtr.Zero)
        {
            failure = "GetPluginFactory returned null";
            return false;
        }

        // createInstance is called with the class id the factory itself reported, in the canonical
        // dash-free form, placed in pinned native memory. The prototype measured that passing the
        // id as a managed byte array crashes inside the plugin, because the marshaler's temporary
        // buffer is not stable for the duration of the call.
        if (!TryCreateComponent(out failure))
        {
            return false;
        }

        int processorHr = Vst3Vtable.QueryInterface(_component, Vst3InterfaceIds.IAudioProcessor, out _processor);
        if (!Vst3Vtable.QueryInterfaceOk(processorHr, _processor))
        {
            failure = $"component does not provide IAudioProcessor ({Vst3Vtable.Describe(processorHr)})";
            return false;
        }

        // The context every real host hands over: a plugin that asks it for anything — a host
        // name, a message factory — used to get null, and the measured result on this machine was
        // a controller with zero parameters and no editor, indistinguishable from a plugin with
        // none. Passing it is cheap; not passing it costs whole plugins.
        _hostContext = new ManagedHostContext();

        var initialize = Vst3Vtable.Function<InitializeFn>(_component, 3);
        if (initialize(_component, _hostContext.Pointer) != Vst3Vtable.SOk)
        {
            failure = "IPluginBase::initialize failed";
            return false;
        }

        _initialized = true;

        // The controller is asked for only after the component is initialized, which is the order
        // every real host uses: it may be on the component itself, or a separate class the
        // component names through getControllerClassId. Both arrangements are normal: a plugin
        // whose editing half is a different class still processes audio, and a host that only
        // tries QueryInterface loses every parameter and every preset for it.
        //
        // The comparison is QueryInterfaceOk, not == kResultOk: JUCE answers a successful
        // queryInterface with kResultTrue (1), and treating that as a refusal once sent every
        // JUCE plugin down the separate-controller path — where the factory hands out an
        // empty stub it publishes only for compatibility, with no parameters and no editor.
        int controllerHr = Vst3Vtable.QueryInterface(
            _component, Vst3InterfaceIds.IEditController, out _controller);
        ComponentEditControllerQuery = controllerHr;
        if (!Vst3Vtable.QueryInterfaceOk(controllerHr, _controller))
        {
            _controller = IntPtr.Zero;
            _controllerFailure = TryCreateSeparateController();
        }

        // The host side of the controller contract. Several plugins answer createView with null
        // when no component handler has been set, so this is not bookkeeping: it is the difference
        // between a plugin that shows its interface and one that only shows a parameter list.
        TransferComponentState();
        ConnectController();
        AttachComponentHandler();

        return true;
    }

    /// <summary>
    /// Copies the component's state into a separate controller, which is what gives it parameters.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A plugin whose editing half is a different class starts as an empty shell: no parameters, no
    /// defaults, nothing to draw. The ABI's answer is <c>getState</c> on the component followed by
    /// <c>setComponentState</c> on the controller, and the host is the only one who can do it.
    /// </para>
    /// <para>
    /// The measurement is blunt: every plugin that answered <c>createView</c> with null on this
    /// machine had zero parameters, and the one that worked had 165. That is the same bug wearing
    /// two faces — an editor cannot be built for a controller that knows nothing.
    /// </para>
    /// </remarks>
    private void TransferComponentState()
    {
        if (_controller == IntPtr.Zero || _controller == _component)
        {
            return;
        }

        try
        {
            using var outbound = new ManagedStateStream();

            var getState = Vst3Vtable.Function<ComponentGetStateFn>(_component, 13);
            ComponentGetStateResult = getState(_component, outbound.Pointer);
            if (ComponentGetStateResult != Vst3Vtable.SOk)
            {
                return;
            }

            using var inbound = new ManagedStateStream(outbound.ToArray());

            var setComponentState =
                Vst3Vtable.Function<ControllerSetComponentStateFn>(_controller, 5);

            ControllerSetComponentStateResult = setComponentState(_controller, inbound.Pointer);
        }
        catch (Exception)
        {
            // A plugin that refuses the transfer still loads; its editor is what suffers.
        }
    }

    /// <summary>
    /// Connects a separate component and controller, which the ABI requires the host to do.
    /// </summary>
    /// <remarks>
    /// A plugin whose editing half is a different class still processes audio while the two are
    /// unconnected, which is why the gap was invisible: parameters and presets worked. What does not
    /// work is the editor — the controller builds its view from state the connection carries, and
    /// plugins built on JUCE (Valhalla, UVI, Krotos, Accentize, SSL on this machine) answer
    /// <c>createView</c> with null until it exists. FabFilter's own framework does not care, which is
    /// exactly why a single working plugin was not evidence that the host was right.
    /// </remarks>
    private void ConnectController()
    {
        if (_controller == IntPtr.Zero || _controller == _component)
        {
            return;
        }

        IntPtr componentPoint = IntPtr.Zero;
        IntPtr controllerPoint = IntPtr.Zero;

        try
        {
            ComponentConnectionQuery =
                Vst3Vtable.QueryInterface(_component, Vst3InterfaceIds.IConnectionPoint, out componentPoint);

            // A successful QueryInterface may answer kResultTrue (1) rather than kResultOk (0):
            // JUCE's component does, and treating that as a refusal is how the connection - and
            // with it the controller's parameters and its editor - was lost.
            if (ComponentConnectionQuery < 0 || componentPoint == IntPtr.Zero)
            {
                return;
            }

            ControllerConnectionQuery =
                Vst3Vtable.QueryInterface(_controller, Vst3InterfaceIds.IConnectionPoint, out controllerPoint);
            if (ControllerConnectionQuery < 0 || controllerPoint == IntPtr.Zero)
            {
                return;
            }

            var connect = Vst3Vtable.Function<ConnectFn>(componentPoint, 3);
            _ = connect(componentPoint, controllerPoint);

            var connectBack = Vst3Vtable.Function<ConnectFn>(controllerPoint, 3);
            _ = connectBack(controllerPoint, componentPoint);

            ControllerConnected = true;
        }
        catch (Exception)
        {
            // A plugin that refuses the connection is still a plugin; the editor is what is lost.
        }
        finally
        {
            Vst3Vtable.TryRelease(componentPoint);
            Vst3Vtable.TryRelease(controllerPoint);
        }
    }

    /// <summary>
    /// Hands the controller the host's <c>IComponentHandler</c>, once.
    /// </summary>
    /// <remarks>
    /// The handler is created before the view because a controller is entitled to check for it when
    /// <c>createView</c> is called. A controller that refuses the handler is left without one rather
    /// than failing the load: a plugin with parameters and no editor still processes audio.
    /// </remarks>
    private void AttachComponentHandler()
    {
        if (_controller == IntPtr.Zero || _componentHandler is not null)
        {
            return;
        }

        var handler = new ManagedComponentHandler();

        // An edit made in the plugin's own window reaches the sound the same way one made in the
        // parameter list does: the value goes on the block queue. Without this the plugin's window
        // is a control that only the plugin can hear. It also marks the preset dirty for timely save.
        handler.Edited = (id, value) =>
        {
            _parameterChanges.Add(id, value);
            StateChanged?.Invoke();
        };
        handler.StateChanged = () => StateChanged?.Invoke();

        try
        {
            var setHandler = Vst3Vtable.Function<SetComponentHandlerFn>(_controller, 16);
            if (setHandler(_controller, handler.Pointer) != Vst3Vtable.SOk)
            {
                handler.Dispose();
                return;
            }

            _componentHandler = handler;
        }
        catch (Exception)
        {
            handler.Dispose();
        }
    }

    /// <summary>
    /// Creates the component half of the plugin.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Both identifiers are 16 raw bytes, not strings.</b> The ABI declares
    /// <c>createInstance(FIDString cid, FIDString iid, void** obj)</c>; <c>FIDString</c> is
    /// <c>const char*</c>, and what it points at is the 16-byte TUID, exactly as the factory
    /// reports it in <c>PClassInfo::cid</c>. Passing the 32-character hex text instead — which
    /// this method used to do — makes the plugin compare 16 bytes of ASCII against a class id and
    /// answer <c>kNoInterface</c> for every class, so no plugin could ever be instantiated.
    /// </para>
    /// <para>
    /// The class index is <i>not</i> a parameter; an earlier draft modelled one and the plugin read
    /// a string pointer out of the wrong register. The class is identified only by its cid.
    /// </para>
    /// </remarks>
    private bool TryCreateComponent(out string? failure)
    {
        failure = null;

        var classId = Tuid.FromPlainString(Class.ClassId);
        if (classId is null)
        {
            failure = $"class id is not a 32-character TUID: '{Class.ClassId}'";
            return false;
        }

        var createInstance = Vst3Vtable.Function<CreateInstanceFn>(_factory, 6);
        var classIdPointer = AllocateTuid(classId);
        var interfaceIdPointer = AllocateTuid(Vst3InterfaceIds.IComponent);

        try
        {
            int hr = createInstance(_factory, classIdPointer, interfaceIdPointer, out _component);
            if (hr != Vst3Vtable.SOk || _component == IntPtr.Zero)
            {
                failure = $"createInstance failed ({Vst3Vtable.Describe(hr)}) "
                        + $"for class '{Class.Name}' cid={Class.ClassId}";
                return false;
            }

            return true;
        }
        finally
        {
            Marshal.FreeHGlobal(classIdPointer);
            Marshal.FreeHGlobal(interfaceIdPointer);
        }
    }

    /// <summary>Copies a TUID into unmanaged memory for the duration of one native call.</summary>
    private static IntPtr AllocateTuid(byte[] tuid)
    {
        var pointer = Marshal.AllocHGlobal(Vst3Layout.TuidBytes);
        Marshal.Copy(tuid, 0, pointer, Vst3Layout.TuidBytes);
        return pointer;
    }

    /// <summary>
    /// Creates the editing half when the component does not itself implement it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The ABI's <c>IComponent::getControllerClassId</c> tells the host which class provides the
    /// controller, and the factory instantiates it. Skipping this step is one of the most common
    /// host bugs: the audio still passes, so nothing looks broken, but every parameter, every
    /// preset and the entire editor are missing, and the plugin appears to be a pass-through.
    /// </para>
    /// <para>
    /// A plugin that has no controller at all is legitimate — a pure effect with no adjustable
    /// state — so a failure here is recorded and returned rather than treated as fatal.
    /// </para>
    /// </remarks>
    private string? TryCreateSeparateController()
    {
        if (_factory == IntPtr.Zero || _component == IntPtr.Zero)
        {
            return "no factory or component available";
        }

        // getControllerClassId writes a TUID into the caller's buffer and returns S_OK when the
        // component has a separate controller. A component that returns anything else simply does
        // not have one.
        var classIdBuffer = Marshal.AllocHGlobal(Vst3Layout.TuidBytes);
        string? classId;
        try
        {
            for (int offset = 0; offset < Vst3Layout.TuidBytes; offset++)
            {
                Marshal.WriteByte(classIdBuffer, offset, 0);
            }

            var getControllerClassId = Vst3Vtable.Function<GetControllerClassIdFn>(_component, 5);
            int hr = getControllerClassId(_component, classIdBuffer);
            if (hr != Vst3Vtable.SOk)
            {
                return "component does not name a controller class (it has none)";
            }

            var raw = new byte[Vst3Layout.TuidBytes];
            Marshal.Copy(classIdBuffer, raw, 0, Vst3Layout.TuidBytes);
            classId = Tuid.ToPlainString(raw);

            // A zeroed id means "no separate controller"; the ABI uses the empty TUID for that.
            if (classId.All(c => c == '0'))
            {
                return "component reports an empty controller class id";
            }
        }
        finally
        {
            Marshal.FreeHGlobal(classIdBuffer);
        }

        var createInstance = Vst3Vtable.Function<CreateInstanceFn>(_factory, 6);
        var controllerClassId = Tuid.FromPlainString(classId);
        if (controllerClassId is null)
        {
            return $"controller class id is not a 32-character TUID: '{classId}'";
        }

        var classIdPointer = AllocateTuid(controllerClassId);
        var interfaceIdPointer = AllocateTuid(Vst3InterfaceIds.IEditController);

        try
        {
            int hr = createInstance(
                _factory, classIdPointer, interfaceIdPointer, out var controller);

            if (hr != Vst3Vtable.SOk || controller == IntPtr.Zero)
            {
                return $"controller class {classId} could not be created ({Vst3Vtable.Describe(hr)})";
            }

            var initialize = Vst3Vtable.Function<InitializeFn>(controller, 3);
            if (initialize(controller, _hostContext?.Pointer ?? IntPtr.Zero) != Vst3Vtable.SOk)
            {
                Vst3Vtable.TryRelease(controller);
                return $"controller class {classId} refused to initialise";
            }

            // Ask the new object what it is. A factory is allowed to answer createInstance with an
            // object that does not implement the requested interface, and a controller that is
            // really something else accepts the call, reports zero parameters, refuses
            // setComponentState and returns no view — every symptom at once, with no error.
            ControllerSelfCheck =
                Vst3Vtable.QueryInterface(controller, Vst3InterfaceIds.IEditController, out var echo);
            if (echo != IntPtr.Zero)
            {
                Vst3Vtable.TryRelease(echo);
            }

            _controller = controller;
            ControllerClassId = classId;
            return null;
        }
        finally
        {
            Marshal.FreeHGlobal(classIdPointer);
            Marshal.FreeHGlobal(interfaceIdPointer);
        }
    }

    /// <summary>
    /// Activates the instance and tells the plugin what format it will be asked to process.
    /// Re-calling this with a new format re-configures the plugin without recreating it.
    /// </summary>
    public bool Configure(Dsp.DspFormat format)
    {
        lock (_gate)
        {
            if (_disposed || _processor == IntPtr.Zero || _component == IntPtr.Zero)
            {
                ConfigureFailure = _disposed
                    ? "the instance has been released"
                    : "the instance has no processor or component interface";
                return false;
            }

            if (_configured && _channels == format.Channels && _maxBlockFrames == format.MaxBlockFrames)
            {
                ConfigureFailure = null;
                return true;
            }

            if (_configured)
            {
                // A format change requires the whole activation sequence to run again.
                DeactivateCore();
            }

            _channels = format.Channels;
            _maxBlockFrames = format.MaxBlockFrames;

            if (!AllocateProcessBuffers(_channels, _maxBlockFrames))
            {
                ConfigureFailure = $"process buffers could not be allocated for "
                    + $"{_maxBlockFrames} frames x {_channels} channel(s)";
                return false;
            }

            var setup = new ProcessSetupAbi
            {
                ProcessMode = ProcessModeRealtime,
                SymbolicSampleSize = SymbolicSampleSize32,
                MaxSamplesPerBlock = _maxBlockFrames,
                SampleRate = format.SampleRate,
            };

            Marshal.StructureToPtr(setup, _setupBuffer, false);

            var setupProcessing = Vst3Vtable.Function<SetupProcessingFn>(_processor, 7);
            int setupResult = setupProcessing(_processor, _setupBuffer);
            if (setupResult != Vst3Vtable.SOk)
            {
                ConfigureFailure = $"IAudioProcessor::setupProcessing refused the format "
                    + $"({Vst3Vtable.Describe(setupResult)})";
                return false;
            }

            var setBusArrangements = Vst3Vtable.Function<SetBusArrangementsFn>(_processor, 3);

            // Ask for the channel count the engine actually uses. A plugin that refuses falls
            // back to whatever arrangement it prefers, which is legal and still processable.
            var arrangementBuffer = Marshal.AllocHGlobal(sizeof(long));
            try
            {
                long arrangement = format.Channels >= 2 ? ArrangementStereo : 0;
                Marshal.WriteInt64(arrangementBuffer, arrangement);
                _ = setBusArrangements(_processor, arrangementBuffer, 1, arrangementBuffer, 1);
            }
            finally
            {
                Marshal.FreeHGlobal(arrangementBuffer);
            }

            var activateBus = Vst3Vtable.Function<ActivateBusFn>(_component, 10);
            activateBus(_component, MediaTypeAudio, DirectionInput, 0, 1);
            activateBus(_component, MediaTypeAudio, DirectionOutput, 0, 1);

            var setActive = Vst3Vtable.Function<SetActiveFn>(_component, 11);
            int activeResult = setActive(_component, 1);
            if (activeResult != Vst3Vtable.SOk)
            {
                ConfigureFailure = $"IComponent::setActive(true) was refused "
                    + $"({Vst3Vtable.Describe(activeResult)})";
                return false;
            }

            _active = true;

            var setProcessing = Vst3Vtable.Function<SetProcessingFn>(_processor, 8);
            setProcessing(_processor, 1);
            _processing = true;

            // Only now is the plugin able to answer these truthfully.
            _latencySamples = unchecked((int)Vst3Vtable.Function<GetLatencySamplesFn>(_processor, 6)(_processor));
            _latencyKnown = true;

            TailSamples = Vst3Vtable.Function<GetTailSamplesFn>(_processor, 10)(_processor);

            // Push the controller's own state into the processor so a plugin that keeps its
            // parameters in the controller starts from a defined place rather than from whatever
            // the audio half happened to be constructed with.
            SyncControllerToProcessorCore();

            _configured = true;
            ConfigureFailure = null;
            return true;
        }
    }

    /// <summary>
    /// Runs one block. Called on the audio thread: no allocation, no locks beyond the instance's
    /// own gate (which is uncontended because only the audio thread processes), no I/O.
    /// </summary>
    /// <param name="input">De-interleaved input, one contiguous channel run per channel.</param>
    /// <param name="output">De-interleaved output, same layout.</param>
    /// <param name="frames">Frames in this block.</param>
    /// <param name="channels">Channels in this block.</param>
    public Vst3ProcessOutcome Process(float[] input, float[] output, int frames, int channels)
    {
        if (_disposed || !_configured || _processor == IntPtr.Zero)
        {
            return Vst3ProcessOutcome.NotReady("instance is not configured");
        }

        if (channels > _channels || frames > _maxBlockFrames)
        {
            return Vst3ProcessOutcome.NotReady(
                $"block of {frames} frames x {channels} channels exceeds the configured "
                + $"{_maxBlockFrames} x {_channels}");
        }

        try
        {
            PublishChannels(input, _inputChannelStorage, channels, frames);

            var inputBus = new AudioBusBuffersAbi
            {
                NumChannels = channels,
                SilenceFlags = 0,
                ChannelBuffers32 = _inputChannelPointers,
            };

            var outputBus = new AudioBusBuffersAbi
            {
                NumChannels = channels,
                SilenceFlags = 0,
                ChannelBuffers32 = _outputChannelPointers,
            };

            Marshal.StructureToPtr(inputBus, _inputBusBuffer, false);
            Marshal.StructureToPtr(outputBus, _outputBusBuffer, false);

            var processData = new ProcessDataAbi
            {
                ProcessMode = ProcessModeRealtime,
                SymbolicSampleSize = SymbolicSampleSize32,
                NumSamples = frames,
                NumInputs = 1,
                NumOutputs = 1,
                Inputs = _inputBusBuffer,
                Outputs = _outputBusBuffer,

                // The only channel a parameter has into the processor. Handing over null - which
                // this used to do for every block - means "nothing changed this block", so a value
                // written to the controller reached the display and stopped there.
                InputParameterChanges = _parameterChanges.Pointer,
            };

            Marshal.StructureToPtr(processData, _processDataBuffer, false);

            var process = Vst3Vtable.Function<ProcessFn>(_processor, 9);
            int hr = process(_processor, _processDataBuffer);

            if (hr != Vst3Vtable.SOk)
            {
                return Vst3ProcessOutcome.Faulted(hr, Vst3Vtable.Describe(hr));
            }

            // Copy the plugin's output back out. A VST3 processor writes into the buffers the
            // host gave it, so without this the host would hand the plugin audio, receive the
            // result into its own native buffers, and then discard it — the plugin would appear
            // to be a mute. That is exactly the failure this line fixes, and it produced silence
            // rather than an error, which is why it has to be checked by ear-level evidence
            // (non-zero output energy) rather than by a return code.
            ReadBackChannels(output, _outputChannelStorage, channels, frames);

            return Vst3ProcessOutcome.Success(hr);
        }
        catch (Exception ex)
        {
            // The audio thread must never see a managed exception leave a plugin call.
            return Vst3ProcessOutcome.Faulted(0, $"{ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            // The block has consumed them. Keeping them would replay an old value on every block
            // and quietly overwrite whatever the plugin's own editor does next.
            _parameterChanges.Clear();
        }
    }

    /// <summary>Clears the plugin's internal state without tearing it down.</summary>
    public void ResetProcessing()
    {
        lock (_gate)
        {
            if (_disposed || _processor == IntPtr.Zero || !_configured)
            {
                return;
            }

            // The published way to flush a VST3 processor is to stop and restart processing.
            // There is no reset entry point in the audio-processor interface, so a host that
            // needs one does exactly this.
            var setProcessing = Vst3Vtable.Function<SetProcessingFn>(_processor, 8);
            setProcessing(_processor, 0);
            setProcessing(_processor, 1);

            _latencySamples = unchecked(
                (int)Vst3Vtable.Function<GetLatencySamplesFn>(_processor, 6)(_processor));
            _latencyKnown = true;
        }
    }

    /// <summary>
    /// Asks the plugin for an editor view. The caller owns the returned pointer and must release
    /// it; a plugin that has no editor returns false rather than a null view that looks like a bug.
    /// </summary>
    /// <remarks>
    /// Control-plane only. Creating a view is allowed to allocate, load resources and take real
    /// time — none of which may happen on the audio thread.
    /// </remarks>
    public bool TryCreateView(string name, out IntPtr view)
    {
        view = IntPtr.Zero;

        lock (_gate)
        {
            ViewFailure = null;

            if (_disposed || _controller == IntPtr.Zero)
            {
                ViewFailure = "plugin has no edit controller";
                return false;
            }

            var namePointer = Marshal.StringToHGlobalAnsi(name);
            try
            {
                var createView = Vst3Vtable.Function<CreateViewFn>(_controller, 17);

                // Both signatures are served by one call: a plugin built on the current SDK
                // returns the pointer and ignores the second argument, an older one returns a
                // status and writes the pointer into it. Whichever is non-null is the view.
                IntPtr returned = createView(_controller, namePointer, out var written);
                view = returned != IntPtr.Zero ? returned : written;
            }
            catch (Exception ex)
            {
                ViewFailure = $"createView threw {ex.GetType().Name}";
                return false;
            }
            finally
            {
                Marshal.FreeHGlobal(namePointer);
            }

            if (view == IntPtr.Zero)
            {
                ViewFailure = "plugin returned no view";
                return false;
            }

            return true;
        }
    }

    /// <summary>
    /// Reads the plugin's editable parameters, for the fallback editor and for preset display.
    /// </summary>
    /// <remarks>
    /// Returns an empty list rather than throwing when the plugin has no controller: a plugin with
    /// no parameters is unusual but not an error.
    /// </remarks>
    public IReadOnlyList<PluginParameterInfo> ReadParameters(int limit = 512)
    {
        lock (_gate)
        {
            if (_disposed || _controller == IntPtr.Zero)
            {
                return Array.Empty<PluginParameterInfo>();
            }

            var getParameterCount = Vst3Vtable.Function<GetParameterCountFn>(_controller, 8);
            var getParameterInfo = Vst3Vtable.Function<GetParameterInfoFn>(_controller, 9);

            int count;
            try
            {
                count = getParameterCount(_controller);
            }
            catch (Exception)
            {
                return Array.Empty<PluginParameterInfo>();
            }

            if (count <= 0)
            {
                return Array.Empty<PluginParameterInfo>();
            }

            int usable = Math.Min(count, Math.Max(1, limit));
            var infoSize = Marshal.SizeOf<ParameterInfoAbi>();
            var infoBuffer = Marshal.AllocHGlobal(infoSize);
            var parameters = new List<PluginParameterInfo>(usable);

            try
            {
                for (int index = 0; index < usable; index++)
                {
                    for (int offset = 0; offset < infoSize; offset++)
                    {
                        Marshal.WriteByte(infoBuffer, offset, 0);
                    }

                    int result;
                    try
                    {
                        result = getParameterInfo(_controller, index, infoBuffer);
                    }
                    catch (Exception)
                    {
                        continue;
                    }

                    if (result != Vst3Vtable.SOk)
                    {
                        continue;
                    }

                    var info = Marshal.PtrToStructure<ParameterInfoAbi>(infoBuffer);
                    parameters.Add(new PluginParameterInfo(
                        Index: index,
                        Id: info.Id,
                        Title: Tuid.ReadFixedUtf16(info.Title),
                        Units: Tuid.ReadFixedUtf16(info.Units),
                        StepCount: info.StepCount,
                        DefaultNormalized: info.DefaultNormalizedValue));
                }
            }
            finally
            {
                Marshal.FreeHGlobal(infoBuffer);
            }

            return parameters;
        }
    }

    /// <summary>Reads one parameter's current normalised value.</summary>
    public double GetParameter(uint id)
    {
        lock (_gate)
        {
            if (_disposed || _controller == IntPtr.Zero)
            {
                return 0;
            }

            return Vst3Vtable.Function<GetParamNormalizedFn>(_controller, 14)(_controller, id);
        }
    }

    /// <summary>Sets one parameter's normalised value, so that the sound follows it.</summary>
    /// <remarks>
    /// <para>
    /// Two halves, and both are required. The controller is told the value, which is what the
    /// parameter list, the plugin's own editor and a later state capture all read. The processor
    /// is told through <see cref="ManagedParameterChanges"/>, which is the only path that reaches
    /// the audio. Writing just the controller — what a host that leaves
    /// <c>inputParameterChanges</c> null is doing — produces a control that moves and a sound that
    /// does not, and there is no error to notice it by.
    /// </para>
    /// <para>
    /// The change is queued even when the controller call fails: a plugin whose editing half is
    /// missing can still be told what to do by the half that makes the sound.
    /// </para>
    /// </remarks>
    public bool SetParameter(uint id, double value)
    {
        if (_disposed)
        {
            return false;
        }

        double clamped = Math.Clamp(value, 0.0, 1.0);
        _parameterChanges.Add(id, clamped);

        lock (_gate)
        {
            if (_controller == IntPtr.Zero)
            {
                return true;
            }

            int result = Vst3Vtable.Function<SetParamNormalizedFn>(_controller, 15)(
                _controller, id, clamped);

            return result == Vst3Vtable.SOk;
        }
    }

    /// <summary>Diagnostics: how many parameter changes are waiting for the next block.</summary>
    public int PendingParameterChanges => _parameterChanges.Count;

    /// <summary>Diagnostics: how many changes were refused because the table was full.</summary>
    public int DroppedParameterChanges => _parameterChanges.Dropped;

    /// <summary>Copies the controller's state into the processor, if there is a controller.</summary>
    public void SyncControllerToProcessor()
    {
        lock (_gate)
        {
            SyncControllerToProcessorCore();
        }
    }

    /// <summary>
    /// Serialises the plugin's state into a byte array, for storing with a track.
    /// </summary>
    /// <remarks>
    /// Returns null when there is no controller or the plugin does not serialise, which is a
    /// normal outcome. Control-plane only: this allocates the whole preset in one array.
    /// </remarks>
    private static readonly byte[] StateEnvelopeMagic = "WEN3ST\0\x01"u8.ToArray();

    /// <summary>
    /// Captures both component (processor) and edit-controller state into a self-describing envelope.
    /// </summary>
    /// <remarks>
    /// Many VST3 plugins store their authoritative parameters in <c>IComponent::getState</c> while
    /// <c>IEditController::getState</c> is empty or UI-only. Wrapping both halves separately keeps
    /// single- and dual-component plugins accurate without changing any outer snapshot or bridge schema.
    /// </remarks>
    public byte[]? CaptureControllerState()
    {
        lock (_gate)
        {
            if (_disposed || (_controller == IntPtr.Zero && _component == IntPtr.Zero))
            {
                return null;
            }

            byte[]? compState = null;
            if (_component != IntPtr.Zero)
            {
                try
                {
                    using var compStream = new ManagedStateStream();
                    var getCompState = Vst3Vtable.Function<ComponentGetStateFn>(_component, 13);
                    if (getCompState(_component, compStream.Pointer) == Vst3Vtable.SOk)
                    {
                        var bytes = compStream.ToArray();
                        if (bytes.Length > 0)
                        {
                            compState = bytes;
                        }
                    }
                }
                catch (Exception)
                {
                    compState = null;
                }
            }

            byte[]? ctrlState = null;
            if (_controller != IntPtr.Zero && (_controller != _component || compState is null))
            {
                try
                {
                    using var ctrlStream = new ManagedStateStream();
                    var getCtrlState = Vst3Vtable.Function<ControllerGetStateFn>(_controller, 7);
                    if (getCtrlState(_controller, ctrlStream.Pointer) == Vst3Vtable.SOk)
                    {
                        var bytes = ctrlStream.ToArray();
                        if (bytes.Length > 0)
                        {
                            ctrlState = bytes;
                        }
                    }
                }
                catch (Exception)
                {
                    ctrlState = null;
                }
            }

            if (compState is null && ctrlState is null)
            {
                return null;
            }

            int compLen = compState?.Length ?? 0;
            int ctrlLen = ctrlState?.Length ?? 0;
            var packed = new byte[StateEnvelopeMagic.Length + 8 + compLen + ctrlLen];
            var span = packed.AsSpan();
            StateEnvelopeMagic.CopyTo(span);
            BitConverter.TryWriteBytes(span[8..12], compLen);
            BitConverter.TryWriteBytes(span[12..16], ctrlLen);
            int offset = 16;
            if (compState is not null)
            {
                compState.CopyTo(span[offset..]);
                offset += compLen;
            }

            if (ctrlState is not null)
            {
                ctrlState.CopyTo(span[offset..]);
            }

            return packed;
        }
    }

    /// <summary>
    /// Restores a previously captured state envelope (or legacy raw blob) into both halves of the plugin.
    /// </summary>
    /// <remarks>
    /// Follows the VST3 contract for envelope snapshots: component state first, then
    /// <c>IEditController::setComponentState</c> for separate controllers so UI knobs stay aligned,
    /// then controller state if present.
    /// </remarks>
    public bool RestoreControllerState(byte[]? state)
    {
        lock (_gate)
        {
            if (_disposed || state is null || state.Length == 0
                || (_controller == IntPtr.Zero && _component == IntPtr.Zero))
            {
                return false;
            }

            if (TryUnpackStateEnvelope(state, out var compState, out var ctrlState))
            {
                bool anyOk = false;

                if (compState.Length > 0)
                {
                    if (_component != IntPtr.Zero)
                    {
                        using var compStream = new ManagedStateStream(compState);
                        var setCompState = Vst3Vtable.Function<ComponentSetStateFn>(_component, 12);
                        if (setCompState(_component, compStream.Pointer) == Vst3Vtable.SOk)
                        {
                            anyOk = true;
                        }
                    }

                    if (_controller != IntPtr.Zero && _controller != _component)
                    {
                        using var syncStream = new ManagedStateStream(compState);
                        var setComponentState = Vst3Vtable.Function<ControllerSetComponentStateFn>(_controller, 5);
                        if (setComponentState(_controller, syncStream.Pointer) == Vst3Vtable.SOk)
                        {
                            anyOk = true;
                        }
                    }
                }

                if (ctrlState.Length > 0 && _controller != IntPtr.Zero)
                {
                    using var ctrlStream = new ManagedStateStream(ctrlState);
                    var setCtrlState = Vst3Vtable.Function<ControllerSetStateFn>(_controller, 6);
                    if (setCtrlState(_controller, ctrlStream.Pointer) == Vst3Vtable.SOk)
                    {
                        anyOk = true;
                    }
                }

                return anyOk;
            }

            // Legacy raw blob compatibility (captured before WEN3ST envelope existed).
            if (_controller == IntPtr.Zero)
            {
                return false;
            }

            using var controllerStream = new ManagedStateStream(state);
            var setState = Vst3Vtable.Function<ControllerSetStateFn>(_controller, 6);

            if (setState(_controller, controllerStream.Pointer) != Vst3Vtable.SOk)
            {
                return false;
            }

            if (_component != IntPtr.Zero)
            {
                using var componentStream = new ManagedStateStream(state);
                var setComponentState = Vst3Vtable.Function<ComponentSetStateFn>(_component, 12);
                _ = setComponentState(_component, componentStream.Pointer);
            }

            return true;
        }
    }

    private static bool TryUnpackStateEnvelope(byte[] raw, out byte[] componentState, out byte[] controllerState)
    {
        componentState = Array.Empty<byte>();
        controllerState = Array.Empty<byte>();

        if (raw.Length < 16 || !raw.AsSpan(0, StateEnvelopeMagic.Length).SequenceEqual(StateEnvelopeMagic))
        {
            return false;
        }

        int compLen = BitConverter.ToInt32(raw, 8);
        int ctrlLen = BitConverter.ToInt32(raw, 12);
        if (compLen < 0 || ctrlLen < 0 || (long)16 + compLen + ctrlLen != raw.Length)
        {
            return false;
        }

        if (compLen > 0)
        {
            componentState = raw.AsSpan(16, compLen).ToArray();
        }

        if (ctrlLen > 0)
        {
            controllerState = raw.AsSpan(16 + compLen, ctrlLen).ToArray();
        }

        return true;
    }

    private void SyncControllerToProcessorCore()
    {
        if (_controller == IntPtr.Zero || _component == IntPtr.Zero)
        {
            return;
        }

        using var stream = new ManagedStateStream();
        var getState = Vst3Vtable.Function<ControllerGetStateFn>(_controller, 7);
        if (getState(_controller, stream.Pointer) != Vst3Vtable.SOk)
        {
            return;
        }

        var payload = stream.ToArray();
        if (payload.Length == 0)
        {
            return;
        }

        using var replay = new ManagedStateStream(payload);
        var setState = Vst3Vtable.Function<ComponentSetStateFn>(_component, 12);
        _ = setState(_component, replay.Pointer);
    }

    /// <summary>Tears the instance down in the order the ABI requires. Safe to call twice.</summary>
    public void Destroy()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                DeactivateCore();
            }
            catch (Exception)
            {
                // Teardown continues regardless of what a dying plugin does.
            }

            if (_component != IntPtr.Zero && _initialized)
            {
                try
                {
                    Vst3Vtable.Function<TerminateFn>(_component, 4)(_component);
                }
                catch (Exception)
                {
                }
            }

            if (_controller != IntPtr.Zero && _initialized)
            {
                try
                {
                    Vst3Vtable.Function<TerminateFn>(_controller, 4)(_controller);
                }
                catch (Exception)
                {
                }
            }

            FreeProcessBuffers();

            // The handler is the host's object: the plugin must not be left holding a pointer into
            // memory this instance is about to free.
            if (_componentHandler is not null)
            {
                _componentHandler.Edited = null;
                _componentHandler.StateChanged = null;
                _componentHandler.Dispose();
                _componentHandler = null;
            }

            // The context is handed to initialize and may still be held by either half.
            _hostContext?.Dispose();
            _hostContext = null;

            // Same rule for the parameter channel: the processor may still be holding the pointer
            // it was handed with the last block.
            _parameterChanges.Dispose();

            // Child interfaces first, then the component, then the factory, then the module.
            Vst3Vtable.TryRelease(_controller);
            Vst3Vtable.TryRelease(_processor);
            Vst3Vtable.TryRelease(_component);
            Vst3Vtable.TryRelease(_factory);

            _controller = IntPtr.Zero;
            _processor = IntPtr.Zero;
            _component = IntPtr.Zero;
            _factory = IntPtr.Zero;

            if (_module != IntPtr.Zero)
            {
                try
                {
                    FreeLibrary(_module);
                }
                catch (Exception)
                {
                }

                _module = IntPtr.Zero;
            }

            _initialized = false;
            _active = false;
            _processing = false;
            _configured = false;
            _latencyKnown = false;
            _disposed = true;
        }
    }

    private void DeactivateCore()
    {
        if (!_configured)
        {
            return;
        }

        if (_processing && _processor != IntPtr.Zero)
        {
            try
            {
                Vst3Vtable.Function<SetProcessingFn>(_processor, 8)(_processor, 0);
            }
            catch (Exception)
            {
            }
        }

        _processing = false;

        if (_active && _component != IntPtr.Zero)
        {
            try
            {
                Vst3Vtable.Function<SetActiveFn>(_component, 11)(_component, 0);
            }
            catch (Exception)
            {
            }

            try
            {
                var activateBus = Vst3Vtable.Function<ActivateBusFn>(_component, 10);
                activateBus(_component, MediaTypeAudio, DirectionInput, 0, 0);
                activateBus(_component, MediaTypeAudio, DirectionOutput, 0, 0);
            }
            catch (Exception)
            {
            }
        }

        _active = false;
        _configured = false;
    }

    private static void PublishChannels(
        float[] source, IntPtr[] channelStorage, int channels, int frames)
    {
        for (int channel = 0; channel < channels; channel++)
        {
            var destination = channelStorage[channel];
            int sourceOffset = channel * frames;

            // Marshal.Copy is a bulk move; a per-sample loop here would cost real time on the
            // audio thread for no benefit.
            Marshal.Copy(source, sourceOffset, destination, frames);
        }
    }

    /// <summary>
    /// Copies the plugin's per-channel output back into the caller's contiguous array.
    /// </summary>
    /// <remarks>
    /// The mirror of <see cref="PublishChannels"/>, and the other half of the round trip. A
    /// processor writes its result into the output buffers it was handed; the host is the party
    /// responsible for moving that result somewhere useful.
    /// </remarks>
    private static void ReadBackChannels(
        float[] destination, IntPtr[] channelStorage, int channels, int frames)
    {
        for (int channel = 0; channel < channels; channel++)
        {
            var source = channelStorage[channel];
            int destinationOffset = channel * frames;

            Marshal.Copy(source, destination, destinationOffset, frames);
        }
    }

    /// <summary>
    /// Allocates the channel pointer arrays and the per-channel sample buffers the plugin writes
    /// into. Every buffer is allocated once per format and reused for every block.
    /// </summary>
    private bool AllocateProcessBuffers(int channels, int maxBlockFrames)
    {
        FreeProcessBuffers();

        if (channels <= 0 || maxBlockFrames <= 0)
        {
            return false;
        }

        int bytesPerChannel = maxBlockFrames * sizeof(float);

        _inputChannelStorage = new IntPtr[channels];
        _outputChannelStorage = new IntPtr[channels];

        for (int channel = 0; channel < channels; channel++)
        {
            _inputChannelStorage[channel] = Marshal.AllocHGlobal(bytesPerChannel);
            _outputChannelStorage[channel] = Marshal.AllocHGlobal(bytesPerChannel);
        }

        _inputChannelPointers = Marshal.AllocHGlobal(IntPtr.Size * channels);
        _outputChannelPointers = Marshal.AllocHGlobal(IntPtr.Size * channels);

        for (int channel = 0; channel < channels; channel++)
        {
            Marshal.WriteIntPtr(_inputChannelPointers, channel * IntPtr.Size, _inputChannelStorage[channel]);
            Marshal.WriteIntPtr(_outputChannelPointers, channel * IntPtr.Size, _outputChannelStorage[channel]);
        }

        _inputBusBuffer = Marshal.AllocHGlobal(Marshal.SizeOf<AudioBusBuffersAbi>());
        _outputBusBuffer = Marshal.AllocHGlobal(Marshal.SizeOf<AudioBusBuffersAbi>());
        _processDataBuffer = Marshal.AllocHGlobal(Marshal.SizeOf<ProcessDataAbi>());
        _setupBuffer = Marshal.AllocHGlobal(Marshal.SizeOf<ProcessSetupAbi>());

        return true;
    }

    private void FreeProcessBuffers()
    {
        foreach (var pointer in _inputChannelStorage)
        {
            if (pointer != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(pointer);
            }
        }

        foreach (var pointer in _outputChannelStorage)
        {
            if (pointer != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(pointer);
            }
        }

        _inputChannelStorage = Array.Empty<IntPtr>();
        _outputChannelStorage = Array.Empty<IntPtr>();

        FreeIfAllocated(ref _inputChannelPointers);
        FreeIfAllocated(ref _outputChannelPointers);
        FreeIfAllocated(ref _inputBusBuffer);
        FreeIfAllocated(ref _outputBusBuffer);
        FreeIfAllocated(ref _processDataBuffer);
        FreeIfAllocated(ref _setupBuffer);
    }

    private static void FreeIfAllocated(ref IntPtr pointer)
    {
        if (pointer != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(pointer);
            pointer = IntPtr.Zero;
        }
    }

    private const uint LoadWithAlteredSearchPath = 0x00000008;

    /// <summary>
    /// Calls the module's optional <c>InitDll</c>. Modules without it are simply ready.
    /// </summary>
    private bool TryInitDll(out string? failure)
    {
        failure = null;

        var address = GetProcAddress(_module, "InitDll");
        if (address == IntPtr.Zero)
        {
            return true;
        }

        try
        {
            var init = Marshal.GetDelegateForFunctionPointer<InitDllFn>(address);
            if (!init())
            {
                failure = "the module's InitDll reported failure";
                return false;
            }
        }
        catch (Exception ex)
        {
            failure = $"InitDll threw {ex.GetType().Name}";
            return false;
        }

        return true;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate bool InitDllFn();

    [DllImport("kernel32.dll", EntryPoint = "LoadLibraryExW",
               SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadLibraryEx(string fileName, IntPtr file, uint flags);

    [DllImport("kernel32.dll", EntryPoint = "GetProcAddress",
               SetLastError = true, CharSet = CharSet.Ansi, BestFitMapping = false)]
    private static extern IntPtr GetProcAddress(IntPtr module, string name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool FreeLibrary(IntPtr module);
}
