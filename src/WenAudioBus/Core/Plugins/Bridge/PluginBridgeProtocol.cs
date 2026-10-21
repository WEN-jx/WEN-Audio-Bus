namespace WenAudioBus.Core.Plugins.Bridge;

/// <summary>
/// The frozen contract between the resident product and its plugin-host bridge process.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why a bridge exists at all.</b> The V2-0 audit measured 67 qualified VST3 plugins on this
/// machine and found that 12 of them (18%) took the host process down. A plugin that kills its
/// host cannot be contained inside it — the only containment that actually works is a separate
/// address space. So the plugin runs in a child process of the product, and this file is the wire
/// between them.
/// </para>
/// <para>
/// <b>Why the layout is fixed numbers rather than a serialiser.</b> The audio exchange happens on
/// the audio thread, which may not allocate, may not block unboundedly and may not touch a file
/// (amendment §14.1). A fixed layout written straight into a mapped view is the only shape that
/// satisfies that: no allocation per exchange, no parsing, no length arithmetic on the hot path.
/// </para>
/// <para>
/// <b>Scope, and why this is not an N-12 violation.</b> V1 boundary N-12 confines IPC to the
/// Platform boundary under <c>Integration/</c>, so that the audio path, the settings store, the
/// view models and the tray never become IPC clients and the whole protocol surface stays in one
/// directory. This transport is a different thing in kind: it is a private parent/child channel
/// inside the product's own process family, it never touches the Platform, it opens no listening
/// socket and no named pipe, and it carries only the product's own audio blocks and commands. The
/// verifier pins both halves of that claim — the Platform keywords remain confined to
/// <c>Integration/</c>, and this directory is separately asserted to contain no Platform type, no
/// socket and no pipe, with an exact inventory of what it does open.
/// </para>
/// <para>
/// <b>Versioning.</b> The version is checked during the handshake, not assumed. A child that
/// reports a different version is refused rather than spoken to, because a layout mismatch would
/// be silent corruption rather than an error.
/// </para>
/// </remarks>
internal static class PluginBridgeProtocol
{
    /// <summary>Wire version. Bumped whenever any offset or command meaning changes.</summary>
    public const int Version = 1;

    /// <summary>
    /// The switch that turns the product executable into a bridge process.
    /// </summary>
    /// <remarks>
    /// The bridge is deliberately <b>the same executable</b> rather than a second project. Isolation
    /// comes from being a separate process, not from being a separate build: a child of this
    /// executable has its own address space, its own handle table and its own crash domain. Keeping
    /// it in one project also keeps the V1 invariant that the product is a single project with no
    /// package references intact.
    /// </remarks>
    public const string RoleArgument = "--plugin-host-bridge";

    /// <summary>Prefix for every kernel object the bridge creates.</summary>
    public const string ObjectNamePrefix = "WenBusPluginBridge.v1";

    // -----------------------------------------------------------------
    // Region layout. Offsets are absolute within the one mapped file.
    // -----------------------------------------------------------------

    /// <summary>Start of the control region.</summary>
    public const int ControlOffset = 0;

    /// <summary>
    /// Size of the control region, and also the alignment step for every later region.
    /// </summary>
    /// <remarks>
    /// A mapped view must start on the system allocation granularity, which is 64 KiB on Windows.
    /// Making the control region exactly that size means the audio regions can be opened as views
    /// at their natural offsets instead of needing a single view over the whole file.
    /// </remarks>
    public const int ControlSize = 64 * 1024;

    /// <summary>Start of the command payload, inside the control region.</summary>
    public const int PayloadOffset = 256;

    /// <summary>Bytes available for a command's payload.</summary>
    public const int PayloadCapacity = 32 * 1024;

    /// <summary>Start of the planar audio the product sends to the bridge.</summary>
    public const int AudioInOffset = ControlSize;

    /// <summary>Bytes per audio direction.</summary>
    /// <remarks>
    /// One mebibyte holds 32768 frames at 8 channels, which is far beyond any block the engine will
    /// produce (the V2-0 measurement was 1056 frames). Sizing it generously costs address space,
    /// not memory, and removes an entire class of "block did not fit" failure.
    /// </remarks>
    public const int AudioSize = 1024 * 1024;

    /// <summary>Start of the planar audio the bridge sends back.</summary>
    public const int AudioOutOffset = AudioInOffset + AudioSize;

    /// <summary>Total size of the mapped file.</summary>
    public const int TotalSize = AudioOutOffset + AudioSize;

    /// <summary>Largest frame count a single exchange may carry.</summary>
    public const int MaxAudioFrames = AudioSize / (sizeof(float) * MaxChannels);

    /// <summary>Largest channel count a single exchange may carry.</summary>
    public const int MaxChannels = 8;

    /// <summary>
    /// How long the audio thread will wait for the bridge to answer one block.
    /// </summary>
    /// <remarks>
    /// Bounded on purpose. Amendment §14.1 forbids <i>unbounded</i> blocking on the audio thread,
    /// not blocking as such: a synchronised round trip is how out-of-process processing works at
    /// all. The bound is what converts "the plugin hung" from a frozen product into a fault the
    /// engine can isolate. It is set far above the measured round trip and far below anything a
    /// person would notice.
    /// </remarks>
    public const int AudioExchangeTimeoutMs = 500;

    /// <summary>How long a control-plane command waits for its answer.</summary>
    public const int CommandTimeoutMs = 15000;

    /// <summary>How long a scan may take before the child is abandoned.</summary>
    /// <remarks>
    /// This is the timeout V2-0 could not implement in process (U-12): a plugin that hangs inside
    /// <c>getClassInfo</c> cannot be interrupted in the same process, but it can simply be
    /// abandoned along with the process it is hanging.
    /// </remarks>
    public const int ScanTimeoutMs = 60000;

    /// <summary>How long the parent waits for a freshly started child to report ready.</summary>
    public const int StartupTimeoutMs = 20000;
}

/// <summary>
/// Fixed offsets inside the control region.
/// </summary>
/// <remarks>
/// Kept as named constants rather than a mapped struct so the reader cannot drift from the writer
/// by a compiler-inserted padding byte. Every field is four bytes and every offset is a multiple
/// of four, so the layout is the same on both sides by construction.
/// </remarks>
internal static class PluginBridgeField
{
    /// <summary>Wire version the child is speaking.</summary>
    public const int Version = 0;

    /// <summary>What the child is doing; see <see cref="PluginBridgeState"/>.</summary>
    public const int State = 4;

    /// <summary>Incremented by the parent when it posts a command.</summary>
    public const int CommandSeq = 8;

    /// <summary>Set by the child to the sequence it has finished.</summary>
    public const int AckSeq = 12;

    /// <summary>Command code; see <see cref="PluginBridgeCommand"/>.</summary>
    public const int Command = 16;

    /// <summary>Result code; see <see cref="PluginBridgeStatus"/>.</summary>
    public const int Status = 20;

    /// <summary>Bytes used in the payload area, in both directions.</summary>
    public const int PayloadLength = 24;

    /// <summary>Latency the plugin reports, in samples.</summary>
    public const int LatencySamples = 28;

    /// <summary>Non-zero when the plugin has actually reported a latency.</summary>
    public const int LatencyKnown = 32;

    /// <summary>Tail blocks the plugin still owes.</summary>
    public const int TailBlocks = 36;

    /// <summary>Non-zero when the plugin reported an endless tail.</summary>
    public const int TailInfinite = 40;

    /// <summary>Channels the child was configured for.</summary>
    public const int Channels = 44;

    /// <summary>Largest block the child was configured for.</summary>
    public const int MaxBlockFrames = 48;

    /// <summary>Sample rate the child was configured for.</summary>
    public const int SampleRate = 52;

    /// <summary>Non-zero when the plugin exposes an edit controller.</summary>
    public const int HasController = 56;

    /// <summary>Number of parameters the plugin exposes.</summary>
    public const int ParameterCount = 60;

    /// <summary>Last fault code the child recorded.</summary>
    public const int FaultCode = 64;

    /// <summary>Frames in the audio exchange currently in flight.</summary>
    public const int AudioFrames = 68;

    /// <summary>Channels in the audio exchange currently in flight.</summary>
    public const int AudioChannels = 72;

    /// <summary>Audio exchanges completed, used to detect a stale answer.</summary>
    public const int AudioSeq = 76;

    /// <summary>Child process id, for diagnostics.</summary>
    public const int ChildProcessId = 80;

    /// <summary>Child liveness counter, incremented on every service loop turn.</summary>
    public const int Heartbeat = 84;

    /// <summary>
    /// Tail blocks the plugin declared when it was configured.
    /// </summary>
    /// <remarks>
    /// Kept separately from <see cref="TailBlocks"/> because the two answer different questions.
    /// The remaining count says whether the tail has finished; the declared count says whether
    /// there is a tail at all. The engine needs the second one to decide whether to enter the Tail
    /// state, and it must not be confused by a counter that has already run down.
    /// </remarks>
    public const int TailDeclaredBlocks = 88;

    /// <summary>Per-exchange flags, cleared once consumed.</summary>
    public const int AudioFlags = 92;

    /// <summary>First integer argument of a command.</summary>
    public const int ArgI0 = 96;

    /// <summary>Second integer argument of a command.</summary>
    public const int ArgI1 = 100;

    /// <summary>Third integer argument of a command.</summary>
    public const int ArgI2 = 104;

    /// <summary>Fourth integer argument of a command.</summary>
    public const int ArgI3 = 108;

    /// <summary>First double argument of a command.</summary>
    public const int ArgD0 = 112;

    /// <summary>Second double argument of a command.</summary>
    public const int ArgD1 = 120;

    /// <summary>First integer result of a command.</summary>
    public const int ResultI0 = 128;

    /// <summary>Second integer result of a command.</summary>
    public const int ResultI1 = 132;

    /// <summary>First double result of a command.</summary>
    public const int ResultD0 = 136;

    /// <summary>Highest offset this class defines, used to sanity-check the control region size.</summary>
    public const int HighestOffset = ResultD0 + 8;
}

/// <summary>Bits in <see cref="PluginBridgeField.AudioFlags"/>.</summary>
internal static class PluginBridgeAudioFlag
{
    /// <summary>
    /// The parent wants the plugin's tail counter re-armed before this block is produced.
    /// </summary>
    /// <remarks>
    /// Set when the engine decides a tail is about to begin, cleared by the child once it has been
    /// honoured. Sending it in the same exchange as the audio means the re-arm costs no round trip.
    /// </remarks>
    public const int RearmTail = 1;
}

/// <summary>What the bridge process is currently doing.</summary>
internal static class PluginBridgeState
{
    /// <summary>The child is starting up and has not yet read its command line.</summary>
    public const int Starting = 0;

    /// <summary>The child is waiting for work.</summary>
    public const int Idle = 1;

    /// <summary>The child is inside a command.</summary>
    public const int Busy = 2;

    /// <summary>The child recorded a fault; it is still alive but its plugin is not usable.</summary>
    public const int Faulted = 3;

    /// <summary>The child is shutting down.</summary>
    public const int Stopping = 4;
}

/// <summary>Commands the parent can post to the bridge.</summary>
internal static class PluginBridgeCommand
{
    /// <summary>Handshake. Answers with the wire version and the child's process id.</summary>
    public const int Ping = 1;

    /// <summary>Loads a module and creates the class at <c>ArgI0</c>.</summary>
    public const int Load = 2;

    /// <summary>Destroys the instance and releases the module.</summary>
    public const int Unload = 3;

    /// <summary>Configures the plugin: <c>ArgI0</c> sample rate, <c>ArgI1</c> channels, <c>ArgI2</c> max frames.</summary>
    public const int Configure = 4;

    /// <summary>Sets the host's bypass decision; <c>ArgI0</c> is 0 or 1.</summary>
    public const int SetBypass = 5;

    /// <summary>Reads one parameter's description into the payload; <c>ArgI0</c> is the index.</summary>
    public const int GetParameterInfo = 6;

    /// <summary>Reads a parameter; <c>ArgI0</c> index, <c>ArgD0</c> value in, <c>ResultD0</c> value out.</summary>
    public const int SetParameter = 7;

    /// <summary>Writes the plugin state into the payload.</summary>
    public const int GetState = 8;

    /// <summary>Reads the plugin state from the payload.</summary>
    public const int SetState = 9;

    /// <summary>Creates and shows the plugin editor.</summary>
    public const int OpenEditor = 10;

    /// <summary>Destroys the plugin editor.</summary>
    public const int CloseEditor = 11;

    /// <summary>Refreshes the telemetry fields from the live instance.</summary>
    public const int GetTelemetry = 12;

    /// <summary>Scans roots listed in the payload and writes the result back into it.</summary>
    public const int Scan = 13;

    /// <summary>Clears the plugin's internal state without recreating it.</summary>
    public const int Reset = 14;

    /// <summary>Ends the service loop and exits the process.</summary>
    public const int Shutdown = 15;

    /// <summary>
    /// Creates the editor as a child of the HWND sent in the payload and answers with its own
    /// handle in the payload, so the product can embed the plugin's UI in its own layout.
    /// </summary>
    public const int AttachEditor = 16;
}

/// <summary>Result codes a bridge command can return.</summary>
internal static class PluginBridgeStatus
{
    /// <summary>The command completed.</summary>
    public const int Ok = 0;

    /// <summary>The command is not understood by this wire version.</summary>
    public const int UnknownCommand = -1;

    /// <summary>An argument was missing or out of range.</summary>
    public const int BadArgument = -2;

    /// <summary>No instance is loaded.</summary>
    public const int NotLoaded = -3;

    /// <summary>The plugin itself refused or faulted.</summary>
    public const int PluginFault = -4;

    /// <summary>The child failed in its own code.</summary>
    public const int Internal = -5;

    /// <summary>The instance has not been configured yet.</summary>
    public const int NotConfigured = -6;
}

/// <summary>
/// The failure the remote stage raises when the bridge cannot answer.
/// </summary>
/// <remarks>
/// Deliberately an exception rather than a status value: the engine's fault containment is driven
/// by an exception escaping a stage, so this is the shape that makes out-of-process failure behave
/// exactly like in-process failure — the stage leaves the chain, that block is silenced, the rest
/// of the chain keeps running, and the engine stays in one of the five states.
/// </remarks>
internal sealed class PluginBridgeException : Exception
{
    public PluginBridgeException(string message)
        : base(message)
    {
    }
}
