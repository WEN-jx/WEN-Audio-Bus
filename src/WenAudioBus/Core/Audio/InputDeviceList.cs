using System.Runtime.InteropServices;

namespace WenAudioBus.Core.Audio;

/// <summary>One Windows capture device, and whether it can be used right now.</summary>
internal sealed record InputDevice(string Id, string Name, DeviceState State)
{
    /// <summary>True when Windows has made this the default capture device.</summary>
    public bool IsDefault { get; init; }

    /// <summary>True when the device is there and ready.</summary>
    public bool IsPresent => State == DeviceState.Active;

    /// <summary>Why the device cannot be used, or null when it can.</summary>
    public string? Note => State switch
    {
        DeviceState.Active => null,
        DeviceState.Unplugged => "已拔下",
        DeviceState.NotPresent => "不存在",
        DeviceState.Disabled => "已禁用",
        _ => "状态未知",
    };

    /// <summary>The key this device's track carries. Never collides with an application's.</summary>
    public string Key => KeyFor(Id);

    /// <summary>
    /// The prefix every hardware input's key carries.
    /// </summary>
    /// <remarks>
    /// The reason it exists is in the acceptance criterion: an input must never be confusable with
    /// an application's session row. Applications are keyed by executable identity
    /// (<c>exe:</c>, <c>proc:</c>, <c>sid:</c>), and a hardware input is keyed by device id under
    /// <c>input:</c>. Two namespaces that cannot overlap is a stronger guarantee than a check that
    /// they do not.
    /// </remarks>
    public const string KeyPrefix = "input:";

    /// <summary>The track key for a capture device.</summary>
    public static string KeyFor(string deviceId) => KeyPrefix + deviceId;

    /// <summary>Whether a key names a hardware input rather than an application.</summary>
    public static bool IsInputKey(string? key)
        => key is not null && key.StartsWith(KeyPrefix, StringComparison.Ordinal);

    /// <summary>The device id a key carries, or null when it is not an input key.</summary>
    public static string? DeviceIdOf(string? key)
        => IsInputKey(key) ? key![KeyPrefix.Length..] : null;
}

/// <summary>
/// The capture devices Windows knows about, read through MMDevice.
/// </summary>
/// <remarks>
/// <para>
/// Deliberately the same shape as <see cref="OutputDeviceList"/>: the two questions are the same
/// question pointed the other way, and a product that answered them with two different mechanisms
/// would have two different failure modes to explain.
/// </para>
/// <para>
/// <b>Enumeration does not open anything.</b> Reading a device's format means activating it, which
/// is slow enough to be felt and can fail on a device that is present. So the list carries names and
/// states only, and <see cref="InputFormatProbe"/> is what asks one device what it speaks — when the
/// user points at it, not before.
/// </para>
/// </remarks>
internal static class InputDeviceList
{
    /// <summary>Reads the capture devices. Never throws; an empty list is a real answer.</summary>
    public static List<InputDevice> Enumerate(IMMDeviceEnumerator? enumerator, string? defaultId)
    {
        var devices = new List<InputDevice>();

        if (enumerator is null)
        {
            return devices;
        }

        IMMDeviceCollection? collection = null;

        try
        {
            enumerator.EnumAudioEndpoints(EDataFlow.eCapture, DeviceState.All, out collection);

            if (collection is null)
            {
                return devices;
            }

            collection.GetCount(out int count);

            for (int i = 0; i < count; i++)
            {
                collection.Item(i, out IMMDevice device);

                if (device is null)
                {
                    continue;
                }

                try
                {
                    device.GetId(out string id);
                    device.GetState(out DeviceState state);

                    devices.Add(new InputDevice(id ?? string.Empty, FriendlyName(device, id), state)
                    {
                        IsDefault = string.Equals(id, defaultId, StringComparison.OrdinalIgnoreCase),
                    });
                }
                finally
                {
                    Marshal.FinalReleaseComObject(device);
                }
            }
        }
        catch (COMException)
        {
            // No capture devices at all is a real answer, not a failure.
        }
        finally
        {
            if (collection is not null)
            {
                Marshal.FinalReleaseComObject(collection);
            }
        }

        devices.Sort(static (left, right) =>
        {
            if (left.IsDefault != right.IsDefault)
            {
                return left.IsDefault ? -1 : 1;
            }

            return string.Compare(left.Name, right.Name, StringComparison.CurrentCultureIgnoreCase);
        });

        return devices;
    }

    /// <summary>The id of the default capture device, or null when there is none.</summary>
    public static string? DefaultId(IMMDeviceEnumerator? enumerator)
    {
        if (enumerator is null)
        {
            return null;
        }

        try
        {
            enumerator.GetDefaultAudioEndpoint(EDataFlow.eCapture, ERole.eConsole, out IMMDevice device);
            if (device is null)
            {
                return null;
            }

            try
            {
                device.GetId(out string id);
                return id;
            }
            finally
            {
                Marshal.FinalReleaseComObject(device);
            }
        }
        catch (COMException)
        {
            return null;
        }
    }

    private static string FriendlyName(IMMDevice device, string? id)
    {
        IPropertyStore? store = null;

        try
        {
            device.OpenPropertyStore(Stgm.Read, out store);

            if (store is null)
            {
                return Fallback(id);
            }

            var key = DevicePropertyKeys.FriendlyName;
            store.GetValue(ref key, out var value);

            try
            {
                if (value.VarType != PropVariantType.LpwStr || value.Value1 == IntPtr.Zero)
                {
                    return Fallback(id);
                }

                var name = Marshal.PtrToStringUni(value.Value1);
                return string.IsNullOrWhiteSpace(name) ? Fallback(id) : name!.Trim();
            }
            finally
            {
                if (value.Value1 != IntPtr.Zero)
                {
                    Marshal.FreeCoTaskMem(value.Value1);
                }
            }
        }
        catch (COMException)
        {
            return Fallback(id);
        }
        finally
        {
            if (store is not null)
            {
                Marshal.FinalReleaseComObject(store);
            }
        }
    }

    private static string Fallback(string? id)
        => string.IsNullOrWhiteSpace(id) ? "(未命名输入设备)" : id!;
}
