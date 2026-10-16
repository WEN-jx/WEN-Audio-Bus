namespace WenAudioBus.Core.Dsp;

/// <summary>
/// What changed about the chain. §13.1.5 names exactly these as the events that require the host to
/// re-evaluate latency, so they are the events the chain can report rather than a free-form string.
/// </summary>
internal enum PluginChainChange
{
    /// <summary>A stage was added (§13.1.5 "插入").</summary>
    Inserted,

    /// <summary>A stage was taken out (§13.1.5 "移除").</summary>
    Removed,

    /// <summary>The order changed (§13.1.5 "链排序变化").</summary>
    Reordered,

    /// <summary>A stage was enabled or disabled (§13.1.5 "启用、禁用").</summary>
    EnabledChanged,

    /// <summary>A stage was bypassed or un-bypassed (§13.1.5 "Bypass").</summary>
    BypassChanged,

    /// <summary>The user corrected a stage's latency.</summary>
    OverrideChanged,

    /// <summary>The buffer or the format changed (§13.1.5 "缓冲区变化").</summary>
    BufferChanged,

    /// <summary>The sample rate or channel layout changed.</summary>
    FormatChanged,

    /// <summary>Every stage was removed at once.</summary>
    Cleared,
}
