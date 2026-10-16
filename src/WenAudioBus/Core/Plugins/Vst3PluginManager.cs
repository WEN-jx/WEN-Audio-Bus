using WenAudioBus.Core.Dsp;

namespace WenAudioBus.Core.Plugins;

/// <summary>What a track's plugin slot currently holds.</summary>
internal enum PluginSlotState
{
    /// <summary>Nothing is loaded. No module is mapped and no instance exists.</summary>
    Empty,

    /// <summary>An instance exists and its resources are held, but it is not in the processing path.</summary>
    Bypassed,

    /// <summary>An instance exists and takes part in processing.</summary>
    Active,

    /// <summary>The module could not be read or the instance could not be created.</summary>
    Failed,
}

/// <summary>
/// Where the plugin manager runs the work that can crash.
/// </summary>
/// <remarks>
/// <para>
/// §14.2.5 requires plugin management to be isolated from real-time processing, and the measured
/// evidence says why: 12 of 67 audio modules on the development machine take the whole process
/// down when they are instantiated. There is no managed exception that catches a native access
/// violation, so "isolated" cannot mean "wrapped in try/catch" — it has to mean "kept off the
/// thread that must not die".
/// </para>
/// <para>
/// The manager therefore never creates, configures or destroys an instance on the audio thread.
/// Everything in <see cref="Vst3PluginManager"/> is control-plane work; only
/// <see cref="Vst3PluginStage.Process"/> runs on the audio thread, and it touches nothing but the
/// instance's already-prepared process buffers.
/// </para>
/// <para>
/// <b>What is still not isolated, and is not pretended to be.</b> A plugin that faults on the
/// audio thread takes the process with it. Cross-process hosting is the only defence, it is a
/// separate architecture with its own latency and its own failure modes, and it is tracked as a
/// deliberate follow-on rather than quietly claimed as done. The fault isolation the manager
/// <i>does</i> provide is the managed kind: a plugin that throws, returns an error, or fails to
/// configure is isolated and the rest of the chain keeps running.
/// </para>
/// </remarks>
internal sealed class Vst3PluginManager : IDisposable
{
    private readonly object _gate = new();
    private readonly List<Vst3PluginStage> _stages = new();
    private readonly List<Vst3ProcessorInstance> _instances = new();

    private bool _disposed;

    /// <summary>Every stage currently owned by the manager, in insertion order.</summary>
    public IReadOnlyList<Vst3PluginStage> Stages
    {
        get
        {
            lock (_gate)
            {
                return _stages.ToArray();
            }
        }
    }

    /// <summary>How many live native instances the manager holds.</summary>
    public int LiveInstanceCount
    {
        get
        {
            lock (_gate)
            {
                return _instances.Count;
            }
        }
    }

    /// <summary>
    /// Creates an instance for a plugin class and returns a stage that carries it.
    /// </summary>
    /// <remarks>
    /// The stage is returned even when instantiation fails, in the <see cref="PluginSlotState.Failed"/>
    /// state. That is deliberate: a track whose plugin failed has to be able to say so, and a
    /// silent absence is indistinguishable from a plugin the user never added.
    /// </remarks>
    public Vst3PluginStage Load(PluginDescriptor descriptor, PluginClass pluginClass)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(pluginClass);

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var stage = new Vst3PluginStage(
                pluginClass.Name,
                $"{descriptor.FileName}#{pluginClass.ClassIndex}");
            stage.SetPluginClass(pluginClass);

            var instance = Vst3ProcessorInstance.TryCreate(descriptor, pluginClass, out var failure);

            if (instance is null)
            {
                stage.Detach();
                stage.MarkFailed(failure ?? "instantiation failed");
                _stages.Add(stage);
                return stage;
            }

            stage.Attach(instance);
            _instances.Add(instance);
            _stages.Add(stage);
            return stage;
        }
    }

    /// <summary>
    /// Bypasses or un-bypasses a stage.
    /// </summary>
    /// <remarks>
    /// Bypass keeps the instance alive and keeps its reported latency available, which is exactly
    /// the distinction §10.3 draws: bypass is a routing decision and disable is a resource
    /// decision, and this method only ever makes the routing one.
    /// </remarks>
    public void SetBypass(Vst3PluginStage stage, bool bypass)
    {
        ArgumentNullException.ThrowIfNull(stage);

        lock (_gate)
        {
            stage.SetBypass(bypass);
        }
    }

    /// <summary>
    /// Releases a stage's runtime resources without destroying it, which is the "disable" half of
    /// §10.3's distinction and what the Disabled state requires (§10.2).
    /// </summary>
    public void Disable(Vst3PluginStage stage)
    {
        ArgumentNullException.ThrowIfNull(stage);

        lock (_gate)
        {
            stage.SetBypass(true);
            stage.Release();
        }
    }

    /// <summary>Removes a stage and destroys its instance. The plugin slot becomes empty.</summary>
    public void Unload(Vst3PluginStage stage)
    {
        ArgumentNullException.ThrowIfNull(stage);

        lock (_gate)
        {
            _stages.Remove(stage);

            foreach (var instance in _instances.ToArray())
            {
                if (ReferenceEquals(instance.Class, stage.PluginClass))
                {
                    instance.Destroy();
                    _instances.Remove(instance);
                }
            }

            stage.Detach();
            stage.Dispose();
        }
    }

    /// <summary>
    /// Destroys every instance and clears the manager.
    /// </summary>
    /// <remarks>
    /// Destroys in reverse order. VST3 plugins are allowed to share state between instances of
    /// the same module, and tearing down a module that another live instance still lives in is a
    /// use-after-free.
    /// </remarks>
    public void UnloadAll()
    {
        lock (_gate)
        {
            foreach (var stage in _stages)
            {
                stage.Detach();
                stage.Dispose();
            }

            _stages.Clear();

            for (int index = _instances.Count - 1; index >= 0; index--)
            {
                _instances[index].Destroy();
            }

            _instances.Clear();
        }
    }

    /// <summary>
    /// Reads a plugin's state into a byte array, for storing with a track.
    /// </summary>
    /// <remarks>
    /// Control-plane only. Returns null when the plugin has no controller or does not serialise,
    /// which is a normal outcome for a plugin that has no state to save.
    /// </remarks>
    public byte[]? CaptureState(Vst3ProcessorInstance instance)
    {
        ArgumentNullException.ThrowIfNull(instance);

        lock (_gate)
        {
            return instance.CaptureControllerState();
        }
    }

    /// <summary>Restores a previously captured state. Control-plane only.</summary>
    public bool RestoreState(Vst3ProcessorInstance instance, byte[]? state)
    {
        ArgumentNullException.ThrowIfNull(instance);

        lock (_gate)
        {
            return instance.RestoreControllerState(state);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            UnloadAll();
            _disposed = true;
        }
    }
}
