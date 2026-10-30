namespace WenAudioBus.Core.Audio;

/// <summary>
/// Something that can report a level right now, without being told to start.
/// </summary>
/// <remarks>
/// The drawing side of the product takes this and nothing else, so an input's waveform can be
/// driven by a real device on this machine and by a fixed ramp in a check, with the same control.
/// </remarks>
internal interface IPeakSource
{
    /// <summary>
    /// Reads the current peak, 0..1.
    /// </summary>
    /// <returns>
    /// False when there is nothing to read. A true result with zero is "silent right now", which is
    /// a different thing from "no meter" — a flat line drawn for both would be a lie half the time.
    /// </returns>
    bool TryReadPeak(out float peak);
}
