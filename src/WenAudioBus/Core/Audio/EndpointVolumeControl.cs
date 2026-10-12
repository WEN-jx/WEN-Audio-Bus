using System.Runtime.InteropServices;

namespace WenAudioBus.Core.Audio;

/// <summary>
/// The CONTROL side for one audio endpoint (an output device): reads and writes
/// that device's master volume and mute through <c>IAudioEndpointVolume</c>.
/// </summary>
/// <remarks>
/// <para>
/// This is the endpoint counterpart of <see cref="SessionVolumeControl"/>, and
/// the only place in the product that writes an endpoint volume. The two are
/// deliberately separate types writing through separate interfaces: the endpoint
/// is the device, the session is one application on it, and neither ever writes
/// through the other. See docs/Product Constitution.md §4.3.
/// </para>
/// <para>
/// Writes carry <see cref="SessionVolumeControl.WenEventContext"/> so the
/// control-change callback can tell WEN's own echo apart from a change made by
/// Windows or another program, without any event bus or polling.
/// </para>
/// <para>
/// A value that cannot be read is reported as a failed read, never as 0. Turning
/// "I could not tell" into "silence" would mute the whole machine.
/// </para>
/// </remarks>
internal sealed class EndpointVolumeControl
{
    private IAudioEndpointVolume? _volume;
    private IAudioEndpointVolumeCallback? _sink;
    private bool _subscribed;

    private EndpointVolumeControl(IAudioEndpointVolume volume) => _volume = volume;

    /// <summary>
    /// Activates <c>IAudioEndpointVolume</c> on an output device.
    /// Returns null when the device does not offer it.
    /// </summary>
    public static EndpointVolumeControl? TryCreate(IMMDevice device)
    {
        try
        {
            var iid = CoreAudioGuids.IAudioEndpointVolume;
            device.Activate(ref iid, ClsCtx.All, IntPtr.Zero, out var raw);

            if (raw is IAudioEndpointVolume volume)
            {
                return new EndpointVolumeControl(volume);
            }

            // Activated, but not the interface that was asked for. Release it
            // rather than leaving the proxy parked until a collection.
            ReleaseCom(raw);
            return null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public bool IsAvailable => _volume is not null;

    /// <summary>True once a change callback has been registered.</summary>
    public bool IsSubscribed => _subscribed;

    /// <summary>
    /// Registers the endpoint change callback. Failure is not fatal: the volume
    /// still works, only the automatic refresh on external changes is lost.
    /// </summary>
    public bool TrySubscribe(IAudioEndpointVolumeCallback sink)
    {
        var control = _volume;
        if (control is null || _subscribed)
        {
            return false;
        }

        try
        {
            control.RegisterControlChangeNotify(sink);
            _sink = sink;
            _subscribed = true;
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
            control.GetMasterVolumeLevelScalar(out volume);
            control.GetMute(out mute);

            if (!float.IsFinite(volume))
            {
                // Unreadable, not silent. Report the failure and keep the
                // previous value rather than claiming the device is at 0.
                volume = 1f;
                mute = false;
                return false;
            }

            volume = Clamp01(volume);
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
        if (control is null || !float.IsFinite(level))
        {
            return false;
        }

        try
        {
            var context = SessionVolumeControl.WenEventContext;
            control.SetMasterVolumeLevelScalar(Clamp01(level), ref context);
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
            var context = SessionVolumeControl.WenEventContext;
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

    /// <summary>
    /// Unregisters the callback and drops every COM reference, so a device that
    /// has gone away is never written to again.
    /// </summary>
    public void Release()
    {
        var control = _volume;
        _volume = null;

        if (control is not null && _subscribed && _sink is not null)
        {
            try
            {
                control.UnregisterControlChangeNotify(_sink);
            }
            catch (COMException)
            {
            }
            catch (InvalidComObjectException)
            {
            }
        }

        _subscribed = false;
        _sink = null;

        ReleaseCom(control);
    }

    /// <summary>Clamps to [0, 1]. Callers reject non-finite values first.</summary>
    public static float Clamp01(float value) => value < 0f ? 0f : value > 1f ? 1f : value;

    private static void ReleaseCom(object? comObject)
    {
        if (comObject is null)
        {
            return;
        }

        try
        {
            Marshal.ReleaseComObject(comObject);
        }
        catch (ArgumentException)
        {
        }
        catch (InvalidComObjectException)
        {
        }
    }
}
