namespace WenAudioBus.Core.Plugins;

/// <summary>
/// A plugin that can enumerate and edit its parameters.
/// </summary>
/// <remarks>
/// <para>
/// This is what makes the generic parameter UI possible: a plugin with no editor, or an editor the
/// user does not want to open, is still fully adjustable as long as it publishes parameters — and
/// the VST3 contract says it must. Without this the only way to change a plugin would be its own
/// window, which is exactly the case §F-7 says must not be the only case.
/// </para>
/// <para>
/// Values are <b>normalised</b> on the way in and out. The unit a plugin displays is its own
/// business; a host that passed decibels into a normalised slot would get a plausible-looking wrong
/// answer, which is worse than an obvious one.
/// </para>
/// <para>
/// <b>Control plane only.</b> Every member talks to the plugin and may allocate; none belongs on
/// the audio path (§14.1).
/// </para>
/// </remarks>
internal interface IPluginParameterStage
{
    /// <summary>The parameters the plugin publishes, in the controller's order.</summary>
    IReadOnlyList<PluginParameterInfo> ReadParameters(int limit = 512);

    /// <summary>Reads one parameter's normalised value, or 0 when it cannot be read.</summary>
    double GetParameter(uint id);

    /// <summary>Writes one parameter's normalised value. False when the plugin refused.</summary>
    bool SetParameter(uint id, double normalized);
}
