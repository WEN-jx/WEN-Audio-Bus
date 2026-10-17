namespace WenAudioBus.Core.Dsp;

/// <summary>
/// A stage that can serialise its own preset and take one back.
/// </summary>
/// <remarks>
/// <para>
/// This is the narrowest thing a snapshot needs from a plugin, and it is deliberately narrower than
/// "a plugin": it says nothing about VST3, nothing about streams, and nothing about where the bytes
/// go. <see cref="Core.Settings"/> can therefore carry a plugin's state without knowing what a
/// plugin is, and a stage that cannot serialise simply does not implement this.
/// </para>
/// <para>
/// <b>Control plane only.</b> Both members allocate the whole preset and talk to the plugin, so
/// neither belongs on the audio path (§14.1). A host calls them when the user saves or restores,
/// never per block.
/// </para>
/// </remarks>
internal interface IPluginStateStage
{
    /// <summary>
    /// The binary the plugin was loaded from, so a snapshot can find it again.
    /// </summary>
    /// <remarks>
    /// The bundle path is not enough on its own: a <c>.vst3</c> bundle is a directory, and the class
    /// inside it is what actually goes on a track. Both are recorded, and both are needed to load
    /// the same plugin back.
    /// </remarks>
    string? PluginBinaryPath { get; }

    /// <summary>The class id inside that binary, as the 32-character hex string the factory uses.</summary>
    string? PluginClassId { get; }

    /// <summary>
    /// Serialises the plugin's preset, or returns null when it has none to give.
    /// </summary>
    /// <remarks>
    /// Null is a normal answer, not a failure: a plugin without a controller, or one that declines
    /// to serialise, is simply not snapshotted. The caller records "no state" rather than inventing
    /// an empty one, because an empty array and "this plugin has no preset" mean different things
    /// when the snapshot is restored.
    /// </remarks>
    byte[]? CaptureState();

    /// <summary>Pushes a preset back. False when the plugin rejected it.</summary>
    bool RestoreState(byte[] state);
}
