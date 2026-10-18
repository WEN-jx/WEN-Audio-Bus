using System.Runtime.InteropServices;

namespace WenAudioBus.Core.Audio;

/// <summary>
/// The OBSERVATION side for one audio session: reads that session's current peak level through
/// <c>IAudioMeterInformation</c>.
/// </summary>
/// <remarks>
/// <para>
/// Deliberately kept apart from <see cref="SessionVolumeControl"/>: that one writes a setting, this
/// one only reads a level. Keeping them as separate types is what makes it obvious, at the type
/// level, that the one part of the product which looks at audio content cannot change anything.
/// </para>
/// <para>
/// The pointer is obtained by QueryInterface on the session control object discovery already holds,
/// so no second COM object chain is created per reading. A session that does not offer a meter
/// reports unavailable, rather than a permanent zero that would be indistinguishable from silence.
/// </para>
/// </remarks>
internal sealed class SessionMeter
{
    private IAudioMeterInformation? _meter;

    private SessionMeter(IAudioMeterInformation meter) => _meter = meter;

    /// <summary>
    /// QueryInterfaces the session control object for <c>IAudioMeterInformation</c>. Returns null
    /// when the session does not offer one, which is a normal answer rather than a failure.
    /// </summary>
    public static SessionMeter? TryCreate(IAudioSessionControl2 sessionControl)
    {
        try
        {
            return sessionControl as IAudioMeterInformation is { } meter
                ? new SessionMeter(meter)
                : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public bool IsAvailable => _meter is not null;

    /// <summary>
    /// Reads the current peak.
    /// </summary>
    /// <returns>
    /// False when the session offers no meter or the read failed. A true result with a zero peak
    /// means "an audible session that happens to be silent at this instant", which is a different
    /// thing from having no meter at all.
    /// </returns>
    public bool TryReadPeak(out float peak)
    {
        peak = 0f;

        var meter = _meter;
        if (meter is null)
        {
            return false;
        }

        try
        {
            peak = Sanitize(meter.GetPeakValue());
            return true;
        }
        catch (COMException)
        {
            return false;
        }
        catch (InvalidComObjectException)
        {
            return false;
        }
    }

    /// <summary>Drops the COM reference so a dead session is never read again.</summary>
    public void Release() => _meter = null;

    /// <summary>Clamps to [0, 1] and defends against NaN / Infinity.</summary>
    public static float Sanitize(float value)
    {
        if (!float.IsFinite(value))
        {
            return 0f;
        }

        return value < 0f ? 0f : value > 1f ? 1f : value;
    }
}
