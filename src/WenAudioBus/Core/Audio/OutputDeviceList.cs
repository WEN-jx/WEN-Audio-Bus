using System.Runtime.InteropServices;

namespace WenAudioBus.Core.Audio;

/// <summary>One Windows playback device, and whether it is the one in use.</summary>
internal sealed record OutputDevice(string Id, string Name, DeviceState State)
{
    /// <summary>True when Windows is currently sending playback to it.</summary>
    public bool IsDefault { get; init; }

    /// <summary>True when the device is there and ready, whatever Windows has chosen.</summary>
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
}

/// <summary>
/// The playback devices Windows knows about, read through MMDevice.
/// </summary>
/// <remarks>
/// <para>
/// <b>What this is for, and what it is not.</b> The product plays on the current default endpoint
/// and never moves an application to a different one — that would need a private Windows interface,
/// which the project's own constitution rules out. So this list is not a switch: it is the honest
/// answer to "what is actually plugged in, and which of those am I listening to". Confusing the two
/// is exactly how a product ends up promising a switch it cannot deliver.
/// </para>
/// <para>
/// <b>The preference is a memory, not a command.</b> What is saved is the device the user was last
/// on. When Windows is on something else, the product says so and offers to open the Windows page
/// where the choice is actually made. That is the whole of route A: visible, remembered, and truthful
/// about where the decision lives.
/// </para>
/// </remarks>
internal static class OutputDeviceList
{
    /// <summary>
    /// The devices worth showing: the ones that can play, plus whichever one Windows is on.
    /// </summary>
    /// <remarks>
    /// Windows remembers devices nobody can hear — unplugged headphones, a disabled HDMI output,
    /// endpoints left behind by a driver that was removed. A list of "what can I listen on" that
    /// includes them is a list of things the user cannot act on, and the product cannot switch to
    /// any of them either. The one exception is the default device: it is where playback is going,
    /// so it stays whatever its state says, otherwise the column could not name the thing it is
    /// writing into.
    /// </remarks>
    public static List<OutputDevice> Audible(IEnumerable<OutputDevice> devices) =>
        devices.Where(static device => device.IsPresent || device.IsDefault).ToList();

    /// <summary>Reads the playback devices. Never throws; an empty list is a real answer.</summary>
    public static List<OutputDevice> Enumerate(IMMDeviceEnumerator? enumerator, string? defaultId)
    {
        var devices = new List<OutputDevice>();

        if (enumerator is null)
        {
            return devices;
        }

        IMMDeviceCollection? collection = null;

        try
        {
            // Every state, not just the active ones: a device that is plugged in but disabled, or
            // one that has just been unplugged, is exactly the case the panel has to explain.
            enumerator.EnumAudioEndpoints(EDataFlow.eRender, DeviceState.All, out collection);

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

                    devices.Add(new OutputDevice(id ?? string.Empty, FriendlyName(device, id), state)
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
            // A machine with no audio stack at all gives an empty list, and that is an answer, not a
            // failure to report.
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
                // VT_LPWSTR payloads are allocated with CoTaskMemAlloc.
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

    // A device with no readable name is still a device. Showing the id is not friendly, but showing
    // nothing at all would leave the user guessing which entry is which.
    private static string Fallback(string? id)
        => string.IsNullOrWhiteSpace(id) ? "(未命名设备)" : id!;
}
