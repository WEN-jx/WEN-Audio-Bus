using System.Runtime.InteropServices;

namespace WenAudioBus.Core.Audio;

/// <summary>
/// The CONTROL side for one audio session: reads and writes that session's
/// volume and mute through <c>ISimpleAudioVolume</c>.
/// </summary>
/// <remarks>
/// <para>
/// Deliberately kept separate from observation: <see cref="AudioSessionSnapshot"/>
/// stays an immutable observation record, and this type is the only place that
/// writes a <b>session</b> volume. It is session-scoped only — the endpoint
/// (system master) volume of the output device is a different surface with its
/// own type, <see cref="EndpointVolumeControl"/> (M7), and neither ever writes
/// through the other.
/// </para>
/// <para>
/// The <c>ISimpleAudioVolume</c> pointer is obtained by QueryInterface on the
/// session control object that discovery already holds, so no second COM
/// object chain is created per operation.
/// </para>
/// </remarks>
internal sealed class SessionVolumeControl
{
    /// <summary>
    /// WEN's own stable event-context GUID. Every write WEN performs carries it,
    /// so <c>OnSimpleVolumeChanged</c> can tell WEN's own echo apart from an
    /// external change (Windows Volume Mixer, another program) without needing
    /// any event bus or correlation bookkeeping.
    /// </summary>
    public static readonly Guid WenEventContext = new("6F1B9A24-5C3E-4B77-9E1D-2A8C4D6E0F31");

    private ISimpleAudioVolume? _volume;

    private SessionVolumeControl(ISimpleAudioVolume volume) => _volume = volume;

    /// <summary>
    /// QueryInterface the session control object for <c>ISimpleAudioVolume</c>.
    /// Returns null when the session does not offer volume control.
    /// </summary>
    public static SessionVolumeControl? TryCreate(IAudioSessionControl2 sessionControl)
    {
        try
        {
            return sessionControl as ISimpleAudioVolume is { } volume
                ? new SessionVolumeControl(volume)
                : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public bool IsAvailable => _volume is not null;

    public bool TryRead(out float volume, out bool mute)
    {
        volume = 1f;
        mute = false;

        var control = _volume;
        if (control is null)
        {
            return false;
        }

        try
        {
            control.GetMasterVolume(out volume);
            control.GetMute(out mute);
            volume = Sanitize(volume);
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

    public bool TrySetVolume(float level)
    {
        var control = _volume;
        if (control is null)
        {
            return false;
        }

        try
        {
            var context = WenEventContext;
            control.SetMasterVolume(Sanitize(level), ref context);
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

    public bool TrySetMute(bool mute)
    {
        var control = _volume;
        if (control is null)
        {
            return false;
        }

        try
        {
            var context = WenEventContext;
            control.SetMute(mute, ref context);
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

    /// <summary>Drops the COM reference so a dead session is never written to again.</summary>
    public void Release() => _volume = null;

    /// <summary>Clamps to [0, 1] and defends against NaN / Infinity.</summary>
    public static float Sanitize(float value)
    {
        if (float.IsNaN(value) || float.IsInfinity(value))
        {
            return 0f;
        }

        if (value < 0f)
        {
            return 0f;
        }

        return value > 1f ? 1f : value;
    }
}
