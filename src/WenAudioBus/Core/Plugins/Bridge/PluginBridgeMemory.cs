using System.IO.MemoryMappedFiles;
using System.Text;

namespace WenAudioBus.Core.Plugins.Bridge;

/// <summary>
/// Typed access to the one mapped file the parent and the bridge share.
/// </summary>
/// <remarks>
/// <para>
/// Three views are opened rather than one: the control block, the inbound audio and the outbound
/// audio. Each starts on a 64 KiB boundary, which is what Windows requires of a mapped view, and
/// each is opened once for the lifetime of the bridge rather than per exchange.
/// </para>
/// <para>
/// <b>Why the audio moves with <c>WriteArray</c> rather than field by field.</b> For a primitive
/// element type the accessor performs a bulk move; reading a float at a time through the accessor
/// would go through its generic arithmetic path per sample, which is orders of magnitude slower
/// and is exactly the kind of per-sample cost that must not appear on the audio thread.
/// </para>
/// </remarks>
internal sealed class PluginBridgeMemory : IDisposable
{
    private readonly MemoryMappedFile _file;
    private readonly MemoryMappedViewAccessor _control;
    private readonly MemoryMappedViewAccessor _audioIn;
    private readonly MemoryMappedViewAccessor _audioOut;
    private bool _disposed;

    private PluginBridgeMemory(
        MemoryMappedFile file,
        MemoryMappedViewAccessor control,
        MemoryMappedViewAccessor audioIn,
        MemoryMappedViewAccessor audioOut)
    {
        _file = file;
        _control = control;
        _audioIn = audioIn;
        _audioOut = audioOut;
    }

    /// <summary>Creates the shared regions and returns the owner's handle to them.</summary>
    public static PluginBridgeMemory Create(string objectName) => Open(objectName, createNew: true);

    /// <summary>Attaches to regions a parent has already created.</summary>
    public static PluginBridgeMemory OpenExisting(string objectName) => Open(objectName, createNew: false);

    private static PluginBridgeMemory Open(string objectName, bool createNew)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(objectName);

        var file = createNew
            ? MemoryMappedFile.CreateNew(objectName, PluginBridgeProtocol.TotalSize)
            : MemoryMappedFile.OpenExisting(objectName);

        try
        {
            var control = file.CreateViewAccessor(
                PluginBridgeProtocol.ControlOffset, PluginBridgeProtocol.ControlSize);
            var audioIn = file.CreateViewAccessor(
                PluginBridgeProtocol.AudioInOffset, PluginBridgeProtocol.AudioSize);
            var audioOut = file.CreateViewAccessor(
                PluginBridgeProtocol.AudioOutOffset, PluginBridgeProtocol.AudioSize);

            return new PluginBridgeMemory(file, control, audioIn, audioOut);
        }
        catch
        {
            // A half-built memory object is worse than none: the parent would see a name that
            // exists and assume the child is up.
            file.Dispose();
            throw;
        }
    }

    /// <summary>Reads a control field.</summary>
    public int Read(int offset) => _control.ReadInt32(offset);

    /// <summary>Writes a control field.</summary>
    public void Write(int offset, int value) => _control.Write(offset, value);

    /// <summary>Reads a control field holding a double.</summary>
    public double ReadDouble(int offset) => _control.ReadDouble(offset);

    /// <summary>Writes a control field holding a double.</summary>
    public void WriteDouble(int offset, double value) => _control.Write(offset, value);

    /// <summary>Copies a command payload out of the control region.</summary>
    public byte[] ReadPayload(int length)
    {
        int clamped = Math.Clamp(length, 0, PluginBridgeProtocol.PayloadCapacity);
        var buffer = new byte[clamped];

        if (clamped > 0)
        {
            _control.ReadArray(PluginBridgeProtocol.PayloadOffset, buffer, 0, clamped);
        }

        return buffer;
    }

    /// <summary>Copies a command payload into the control region and reports its length.</summary>
    public int WritePayload(byte[] payload)
    {
        ArgumentNullException.ThrowIfNull(payload);

        int clamped = Math.Clamp(payload.Length, 0, PluginBridgeProtocol.PayloadCapacity);
        if (clamped > 0)
        {
            _control.WriteArray(PluginBridgeProtocol.PayloadOffset, payload, 0, clamped);
        }

        _control.Write(PluginBridgeField.PayloadLength, clamped);
        return clamped;
    }

    /// <summary>Copies a UTF-8 string into the payload area.</summary>
    public int WritePayloadText(string text) =>
        WritePayload(Encoding.UTF8.GetBytes(text ?? string.Empty));

    /// <summary>Reads the payload area as UTF-8.</summary>
    public string ReadPayloadText(int length)
    {
        int clamped = Math.Clamp(length, 0, PluginBridgeProtocol.PayloadCapacity);
        if (clamped == 0)
        {
            return string.Empty;
        }

        var bytes = new byte[clamped];
        _control.ReadArray(PluginBridgeProtocol.PayloadOffset, bytes, 0, clamped);
        return Encoding.UTF8.GetString(bytes);
    }

    // The four audio moves are named from the direction of travel rather than from a caller, because
    // both processes use all of them and a name like "ReadAudio" means the opposite thing on each
    // side. Getting that wrong is silent: the child reads the region it was supposed to write, finds
    // zeros, and passes zeros back — audio that is processed correctly and then thrown away.

    /// <summary>Parent side: moves planar audio into the inbound region.</summary>
    public void WriteAudioIn(float[] planar, int count) =>
        _audioIn.WriteArray(0, planar, 0, count);

    /// <summary>Child side: moves planar audio out of the inbound region.</summary>
    public void ReadAudioIn(float[] planar, int count) =>
        _audioIn.ReadArray(0, planar, 0, count);

    /// <summary>Child side: moves planar audio into the outbound region.</summary>
    public void WriteAudioOut(float[] planar, int count) =>
        _audioOut.WriteArray(0, planar, 0, count);

    /// <summary>Parent side: moves planar audio out of the outbound region.</summary>
    public void ReadAudioOut(float[] planar, int count) =>
        _audioOut.ReadArray(0, planar, 0, count);

    /// <summary>Releases every view and the file mapping.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _audioOut.Dispose();
        _audioIn.Dispose();
        _control.Dispose();
        _file.Dispose();
    }
}
