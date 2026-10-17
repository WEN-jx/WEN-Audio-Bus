namespace WenAudioBus.Core.Plugins.Bridge;

/// <summary>
/// Loads VST3 plugins into their own child processes, one child per plugin.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why one child per plugin.</b> §14.2.3 requires that a plugin cannot take the product down,
/// and the V2-0 measurement that produced that requirement is blunt: 12 of 67 usable plugins on
/// this machine crashed the host that loaded them in process. A shared child would turn any one
/// of those into a fault that removes every plugin at once; a child per plugin makes the blast
/// radius exactly one slot, which is the granularity the engine's fault containment already works
/// at.
/// </para>
/// <para>
/// <b>What this type owns.</b> The child processes and their shared regions — nothing else. It does
/// not decide which plugins are in a chain, does not process audio, and holds no UI state. That
/// keeps the one operation that can crash (module load) in a single place that the control plane
/// can call, which is what §14.2.5 asks for: management work stays off the audio path.
/// </para>
/// <para>
/// <b>Failure is reported, not swallowed.</b> A load that fails returns <c>null</c> and leaves the
/// reason in <see cref="LastFailure"/>, because a plugin the user added that silently does nothing
/// is indistinguishable from a plugin the host forgot.
/// </para>
/// </remarks>
internal sealed class IsolatedPluginHost : IDisposable
{
    private sealed record LoadedPlugin(
        RemoteVst3PluginStage Stage,
        PluginHostBridgeProcess Bridge,
        PluginBridgeClient Client);

    private readonly List<LoadedPlugin> _loaded = [];
    private readonly string _executablePath;
    private bool _disposed;

    /// <param name="executablePath">
    /// The product executable. The child is a second instance of it, started with the bridge
    /// switch, so isolation comes from a process boundary rather than from a second project.
    /// </param>
    public IsolatedPluginHost(string executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            throw new ArgumentException("the product executable path is required", nameof(executablePath));
        }

        _executablePath = executablePath;
    }

    /// <summary>How many plugins are currently loaded, each in its own child.</summary>
    public int PluginCount => _loaded.Count;

    /// <summary>How many child processes are alive for those plugins.</summary>
    public int ProcessCount => _loaded.Count(l => l.Bridge.IsAlive);

    /// <summary>The child process id of the plugin at <paramref name="index"/>, for diagnostics.</summary>
    public int ChildProcessIdAt(int index) =>
        index >= 0 && index < _loaded.Count ? _loaded[index].Bridge.ChildProcessId : 0;

    /// <summary>Why the last load failed, or null when it succeeded.</summary>
    public string? LastFailure { get; private set; }

    /// <summary>
    /// Loads one class of one module into a fresh child process.
    /// </summary>
    /// <returns>
    /// A stage that carries the child, or <c>null</c> when the module could not be loaded. The
    /// caller is expected to report the null rather than to treat it as an empty slot.
    /// </returns>
    public RemoteVst3PluginStage? Load(PluginDescriptor descriptor, PluginClass pluginClass, string instanceKey)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(pluginClass);
        ObjectDisposedException.ThrowIf(_disposed, this);

        LastFailure = null;

        PluginHostBridgeProcess? bridge = null;
        PluginBridgeClient? client = null;

        try
        {
            bridge = PluginHostBridgeProcess.Start(_executablePath);
            client = new PluginBridgeClient(bridge);

            // The bundle path is what gets recorded: it is the thing the user recognises, and the
            // child resolves it to the real binary itself.
            if (!client.Load(descriptor.BundlePath, pluginClass.ClassIndex, out var failure))
            {
                LastFailure = failure ?? "the child could not load the module";
                client.Dispose();
                bridge.Dispose();
                return null;
            }

            var stage = new RemoteVst3PluginStage(pluginClass.Name, instanceKey, client);
            stage.SetPluginClass(pluginClass);
            _loaded.Add(new LoadedPlugin(stage, bridge, client));
            return stage;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // A child that cannot even be started is a load failure like any other; the product
            // keeps running and the user is told, which is the whole point of isolating it.
            LastFailure = $"{ex.GetType().Name}: {ex.Message}";
            client?.Dispose();
            bridge?.Dispose();
            return null;
        }
    }

    /// <summary>
    /// Ends the child that owns <paramref name="stage"/>.
    /// </summary>
    /// <remarks>
    /// Called when a plugin leaves a chain. The child is ended here rather than from the audio
    /// thread because ending a process is an unbounded kernel call.
    /// </remarks>
    public bool Release(RemoteVst3PluginStage stage)
    {
        ArgumentNullException.ThrowIfNull(stage);

        int index = _loaded.FindIndex(l => ReferenceEquals(l.Stage, stage));
        if (index < 0)
        {
            return false;
        }

        var loaded = _loaded[index];
        _loaded.RemoveAt(index);

        loaded.Client.Dispose();
        loaded.Bridge.Dispose();
        return true;
    }

    /// <summary>Why the child that owns <paramref name="stage"/> is no longer answering, if it is not.</summary>
    public bool IsAlive(RemoteVst3PluginStage stage)
    {
        int index = _loaded.FindIndex(l => ReferenceEquals(l.Stage, stage));
        return index >= 0 && _loaded[index].Bridge.IsAlive;
    }

    /// <summary>Ends every child this host started.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        // Reverse order, so a child started later is not left orphaned by an earlier teardown.
        for (int i = _loaded.Count - 1; i >= 0; i--)
        {
            var loaded = _loaded[i];
            loaded.Client.Dispose();
            loaded.Bridge.Dispose();
        }

        _loaded.Clear();
    }
}
