namespace WenAudioBus.Core.Plugins;

/// <summary>
/// One editable parameter a plugin exposes.
/// </summary>
/// <remarks>
/// VST3 parameter values the host sets are always normalised to 0..1, whatever the displayed
/// unit is. Keeping that in the type rather than in a comment is what stops a caller passing a
/// decibel value into a normalised slot and getting a plausible-looking wrong result.
/// </remarks>
/// <param name="Index">The parameter's position in the controller's list.</param>
/// <param name="Id">The stable id the plugin uses to address it.</param>
/// <param name="Title">The display name.</param>
/// <param name="Units">The unit the plugin displays the value in, possibly empty.</param>
/// <param name="StepCount">How many discrete steps the parameter has; 0 means continuous.</param>
/// <param name="DefaultNormalized">The value the plugin considers its default.</param>
internal sealed record PluginParameterInfo(
    int Index,
    uint Id,
    string Title,
    string Units,
    int StepCount,
    double DefaultNormalized)
{
    /// <summary>True when the parameter moves in discrete steps rather than continuously.</summary>
    public bool IsDiscrete => StepCount > 0;

    /// <summary>A display name that is never empty, so a list row always reads sensibly.</summary>
    public string DisplayTitle => string.IsNullOrWhiteSpace(Title) ? $"Parameter {Index}" : Title;
}
