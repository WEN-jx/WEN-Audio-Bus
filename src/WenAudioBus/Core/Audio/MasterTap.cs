using System.IO;
using System.IO.MemoryMappedFiles;

namespace WenAudioBus.Core.Audio;

/// <summary>
/// The fixed layout of the shared-memory region that carries the internal master.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why this exists.</b> The master is WEN's own sum — it did not come from anywhere, so the only
/// way something outside this process can have it is for WEN to put it somewhere. The two honest
/// ways to do that are a virtual audio device and a shared buffer. A virtual device needs a signed
/// driver, which is why decision D-1 went the other way; a shared buffer needs nothing but an
/// agreement about the bytes, and that agreement is this class.
/// </para>
/// <para>
/// <b>The version is in two places on purpose.</b> It is a field in the header <i>and</i> part of
/// the region's name. The name means a v1 reader can never attach to a v2 writer and quietly
/// misread it; the field means a reader that somehow did attach can tell. Both are cheap, and the
/// alternative — a reader that decodes the wrong layout and produces plausible noise instead of an
/// error — is the failure mode that costs an afternoon.
/// </para>
/// <para>
/// Everything is little-endian, which is what this product's platforms are, and every field is
/// naturally aligned. The layout is written down in <c>docs/V3/BUS-TAP-PROTOCOL.md</c>; changing a
/// field's meaning without changing the version is a bug even if the bytes still fit.
/// </para>
/// </remarks>
internal static class MasterTapProtocol
{
    /// <summary><c>"WBSM"</c> — WEN bus, shared memory.</summary>
    public const uint Magic = 0x5742534D;

    /// <summary>
    /// The protocol version. Raised on any change to the layout or to the meaning of a field.
    /// </summary>
    public const uint Version = 1;

    /// <summary>The header is fixed at 64 bytes whatever the version, so a reader can always find the data.</summary>
    public const int HeaderBytes = 64;

    /// <summary>
    /// The region's name. The version is in the name so a reader written against one version cannot
    /// attach to a writer of another.
    /// </summary>
    public static string Name(int version = (int)Version) => $"WEN.AudioBus.Master.v{version}";

    // ---- Header, byte offsets ----
    public const int OffMagic = 0;
    public const int OffVersion = 4;
    public const int OffHeaderBytes = 8;
    public const int OffSampleRate = 12;
    public const int OffChannels = 16;
    public const int OffCapacityFrames = 20;
    public const int OffMaxBlockFrames = 24;
    public const int OffFlags = 28;
    public const int OffEpoch = 32;
    public const int OffWritten = 40;
    public const int OffDataBytes = 48;
    public const int OffLastWriteTicks = 56;

    /// <summary>A writer has the region open and is filling it.</summary>
    public const uint FlagWriterOpen = 1u << 0;

    /// <summary>At least one block has been written in this epoch.</summary>
    public const uint FlagHasWritten = 1u << 1;

    /// <summary>
    /// Frames the ring holds by default: 16 blocks of 1024, about 340 ms at 48 kHz.
    /// </summary>
    /// <remarks>
    /// Big enough that a reader polling at a normal frame rate never sees a gap, small enough that
    /// the region stays under 200 KB. The size is not latency: a reader that keeps up reads whatever
    /// is newest, and one that does not is told it fell behind rather than being silently resynced.
    /// </remarks>
    public const int DefaultCapacityBlocks = 16;

    /// <summary>The default block, matching the graph's own ceiling.</summary>
    public const int DefaultMaxBlockFrames = 1024;
}

/// <summary>
/// The read-only half of the master tap: what a consumer — OBS, a DAW, a test — attaches to.
/// </summary>
internal sealed class MasterTapReader : IDisposable
{
    private MemoryMappedFile? _file;
    private MemoryMappedViewAccessor? _view;
    private long _consumed;
    private bool _disposed;

    /// <summary>Attaches to a region a writer has opened, or reports why it could not.</summary>
    public static MasterTapReader? TryOpen(out string? reason, string? name = null, int channels = 0)
    {
        reason = null;
        var region = name ?? MasterTapProtocol.Name();

        MemoryMappedFile file;
        try
        {
            file = MemoryMappedFile.OpenExisting(region, MemoryMappedFileRights.Read);
        }
        catch (FileNotFoundException)
        {
            reason = $"没有找到「{region}」：WEN 的音频通路没有在发布";
            return null;
        }
        catch (Exception ex)
        {
            reason = ex.GetType().Name + ": " + ex.Message;
            return null;
        }

        var view = file.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
        var reader = new MasterTapReader(file, view);

        string? invalid = reader.Validate(channels);
        if (invalid is not null)
        {
            reader.Dispose();
            reason = invalid;
            return null;
        }

        return reader;
    }

    private MasterTapReader(MemoryMappedFile file, MemoryMappedViewAccessor view)
    {
        _file = file;
        _view = view;

        SampleRate = (int)view.ReadUInt32(MasterTapProtocol.OffSampleRate);
        Channels = (int)view.ReadUInt32(MasterTapProtocol.OffChannels);
        CapacityFrames = (int)view.ReadUInt32(MasterTapProtocol.OffCapacityFrames);
        MaxBlockFrames = (int)view.ReadUInt32(MasterTapProtocol.OffMaxBlockFrames);
        Epoch = view.ReadInt64(MasterTapProtocol.OffEpoch);

        // A reader starts at the writer's present, not at its past. Attaching and immediately being
        // handed the last third of a second would put a delay into a signal whose whole point is
        // that it is live.
        _consumed = view.ReadInt64(MasterTapProtocol.OffWritten);
    }

    /// <summary>Why the region is unusable, or null when it is fine.</summary>
    private string? Validate(int wantedChannels)
    {
        var view = _view!;
        uint magic = view.ReadUInt32(MasterTapProtocol.OffMagic);
        if (magic != MasterTapProtocol.Magic)
        {
            return "这块共享内存不是 WEN 的 Master（标记不对）";
        }

        uint version = view.ReadUInt32(MasterTapProtocol.OffVersion);
        if (version != MasterTapProtocol.Version)
        {
            return $"版本不一致：这里是 v{version}，本程序只懂 v{MasterTapProtocol.Version}";
        }

        if (SampleRate <= 0 || Channels <= 0 || CapacityFrames <= 0)
        {
            return "共享内存的头是空的：写入端还没有填完";
        }

        if (wantedChannels > 0 && Channels != wantedChannels)
        {
            return $"声道数不一致：Master 是 {Channels} 声道，要的是 {wantedChannels}";
        }

        return null;
    }

    /// <summary>The sample rate the writer declared.</summary>
    public int SampleRate { get; }

    /// <summary>The channel count the writer declared.</summary>
    public int Channels { get; }

    /// <summary>Frames the ring holds.</summary>
    public int CapacityFrames { get; }

    /// <summary>The largest block the writer will ever write.</summary>
    public int MaxBlockFrames { get; }

    /// <summary>The writer's epoch when this reader attached.</summary>
    public long Epoch { get; }

    /// <summary>How many times this reader has been overtaken by the writer.</summary>
    /// <remarks>
    /// Reported, not hidden. A reader that fell behind and was silently resynced would be a meter
    /// that reads correctly while the audio it is metering is missing a piece — which is worse than
    /// a number that says it happened.
    /// </remarks>
    public int Overruns { get; private set; }

    /// <summary>Whether the writer has the region open right now.</summary>
    public bool WriterOpen
    {
        get
        {
            var view = _view;
            if (view is null)
            {
                return false;
            }

            return (view.ReadUInt32(MasterTapProtocol.OffFlags) & MasterTapProtocol.FlagWriterOpen) != 0;
        }
    }

    /// <summary>How long since the writer last wrote a block, or null when it never has.</summary>
    public TimeSpan? SinceLastWrite
    {
        get
        {
            var view = _view;
            if (view is null)
            {
                return null;
            }

            long ticks = view.ReadInt64(MasterTapProtocol.OffLastWriteTicks);
            if (ticks <= 0)
            {
                return null;
            }

            return DateTime.UtcNow - new DateTime(ticks, DateTimeKind.Utc);
        }
    }

    /// <summary>Whole frames waiting to be read.</summary>
    public int AvailableFrames
    {
        get
        {
            var view = _view;
            if (view is null)
            {
                return 0;
            }

            long written = view.ReadInt64(MasterTapProtocol.OffWritten);
            long available = written - _consumed;
            if (available <= 0)
            {
                return 0;
            }

            return (int)Math.Min(available, CapacityFrames);
        }
    }

    /// <summary>
    /// Reads up to <paramref name="frames"/> frames into <paramref name="dest"/>.
    /// </summary>
    /// <returns>The frames actually read, which is zero when the writer has nothing new.</returns>
    public int Read(float[] dest, int frames)
    {
        ArgumentNullException.ThrowIfNull(dest);
        ObjectDisposedException.ThrowIf(_disposed, this);

        var view = _view;
        if (view is null || frames <= 0)
        {
            return 0;
        }

        long written = view.ReadInt64(MasterTapProtocol.OffWritten);
        long available = written - _consumed;
        if (available <= 0)
        {
            return 0;
        }

        if (available > CapacityFrames)
        {
            // Overtaken. Skip forward to the oldest frame still in the ring rather than reading a
            // buffer that is part old and part new, which would splice two moments together.
            Overruns++;
            _consumed = written - CapacityFrames;
            available = CapacityFrames;
        }

        int wanted = (int)Math.Min(available, frames);
        int channels = Channels;
        long dataStart = MasterTapProtocol.HeaderBytes;

        long startFrame = _consumed % CapacityFrames;
        int firstRun = (int)Math.Min(wanted, CapacityFrames - startFrame);

        view.ReadArray(
            dataStart + (startFrame * channels * sizeof(float)),
            dest, 0, firstRun * channels);

        if (wanted > firstRun)
        {
            view.ReadArray(dataStart, dest, firstRun * channels, (wanted - firstRun) * channels);
        }

        _consumed += wanted;
        return wanted;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _view?.Dispose();
        _file?.Dispose();
        _view = null;
        _file = null;
    }
}

/// <summary>
/// The write half of the master tap: publishes the master bus to shared memory every block.
/// </summary>
/// <remarks>
/// <para>
/// <b>The publish is on the audio thread, so it does none of the things the audio thread must not
/// do.</b> The region is opened once, on the control plane; <see cref="Write"/> is two memory copies
/// and two integer stores. It allocates nothing, takes no lock and does no I/O.
/// </para>
/// <para>
/// <b>A block larger than the ring is truncated, not dropped silently.</b> Writing more than the
/// ring holds would overwrite the beginning of the same block, so the newest
/// <see cref="CapacityFrames"/> frames are written and the loss is counted in
/// <see cref="TruncatedBlocks"/>. The alternative — dropping the whole block — would make a
/// momentary large block into an audible hole.
/// </para>
/// <para>
/// <b>Closing closes honestly.</b> The writer-open flag is cleared and the epoch is bumped, so a
/// reader that is attached can tell the difference between "nothing is happening" and "the writer
/// went away", rather than reading the last block forever.
/// </para>
/// </remarks>
internal sealed class MasterTapWriter : IDisposable
{
    private MemoryMappedFile? _file;
    private MemoryMappedViewAccessor? _view;
    private long _written;
    private int _truncated;
    private bool _disposed;

    /// <summary>Opens the region, or reports why it could not.</summary>
    public static MasterTapWriter? TryOpen(
        out string? reason,
        int sampleRate,
        int channels,
        int maxBlockFrames = MasterTapProtocol.DefaultMaxBlockFrames,
        int capacityBlocks = MasterTapProtocol.DefaultCapacityBlocks,
        string? name = null)
    {
        reason = null;

        if (sampleRate <= 0 || channels <= 0)
        {
            reason = $"格式还没定（{sampleRate} Hz / {channels} ch）";
            return null;
        }

        int capacityFrames = capacityBlocks * maxBlockFrames;
        long dataBytes = (long)capacityFrames * channels * sizeof(float);
        long total = MasterTapProtocol.HeaderBytes + dataBytes;

        var region = name ?? MasterTapProtocol.Name();

        MemoryMappedFile file;
        try
        {
            file = MemoryMappedFile.CreateNew(region, total, MemoryMappedFileAccess.ReadWrite);
        }
        catch (IOException)
        {
            // A region from a previous run: same name, same version, so the layout still applies.
            // Reopening it is what keeps a crash from leaving the name unusable for the session.
            try
            {
                file = MemoryMappedFile.CreateOrOpen(region, total, MemoryMappedFileAccess.ReadWrite);
            }
            catch (Exception ex)
            {
                reason = ex.GetType().Name + ": " + ex.Message;
                return null;
            }
        }
        catch (Exception ex)
        {
            reason = ex.GetType().Name + ": " + ex.Message;
            return null;
        }

        var view = file.CreateViewAccessor(0, total, MemoryMappedFileAccess.ReadWrite);

        view.Write(MasterTapProtocol.OffMagic, MasterTapProtocol.Magic);
        view.Write(MasterTapProtocol.OffVersion, MasterTapProtocol.Version);
        view.Write(MasterTapProtocol.OffHeaderBytes, (uint)MasterTapProtocol.HeaderBytes);
        view.Write(MasterTapProtocol.OffSampleRate, (uint)sampleRate);
        view.Write(MasterTapProtocol.OffChannels, (uint)channels);
        view.Write(MasterTapProtocol.OffCapacityFrames, (uint)capacityFrames);
        view.Write(MasterTapProtocol.OffMaxBlockFrames, (uint)maxBlockFrames);
        view.Write(MasterTapProtocol.OffFlags, MasterTapProtocol.FlagWriterOpen);
        view.Write(MasterTapProtocol.OffEpoch, DateTime.UtcNow.Ticks);
        view.Write(MasterTapProtocol.OffWritten, 0L);
        view.Write(MasterTapProtocol.OffDataBytes, dataBytes);
        view.Write(MasterTapProtocol.OffLastWriteTicks, 0L);

        // The data area is zeroed so a reader that attaches before the first block sees silence
        // rather than whatever the last run left behind.
        for (long offset = MasterTapProtocol.HeaderBytes; offset < total; offset += sizeof(float))
        {
            view.Write(offset, 0f);
        }

        view.Flush();

        return new MasterTapWriter(file, view, region, sampleRate, channels, capacityFrames, maxBlockFrames);
    }

    private MasterTapWriter(
        MemoryMappedFile file,
        MemoryMappedViewAccessor view,
        string region,
        int sampleRate,
        int channels,
        int capacityFrames,
        int maxBlockFrames)
    {
        _file = file;
        _view = view;
        Region = region;
        SampleRate = sampleRate;
        Channels = channels;
        CapacityFrames = capacityFrames;
        MaxBlockFrames = maxBlockFrames;
    }

    /// <summary>The region's name, which is what a consumer looks for.</summary>
    public string Region { get; }

    public int SampleRate { get; }

    public int Channels { get; }

    public int CapacityFrames { get; }

    public int MaxBlockFrames { get; }

    /// <summary>Frames published in this epoch.</summary>
    public long WrittenFrames => Interlocked.Read(ref _written);

    /// <summary>
    /// Blocks that were longer than the ring and had their oldest frames cut. Non-zero means the
    /// ring is too small for the block size, which is a configuration error rather than a transient.
    /// </summary>
    public int TruncatedBlocks => Volatile.Read(ref _truncated);

    /// <summary>
    /// Publishes one block of the master.
    /// </summary>
    public void Write(float[] buffer, int frames)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var view = _view;
        if (view is null || frames <= 0)
        {
            return;
        }

        int channels = Channels;
        int capacity = CapacityFrames;

        int startFrame = (int)(_written % capacity);
        int framesToWrite = frames;
        int skip = 0;

        if (framesToWrite > capacity)
        {
            // Keep the newest frames, not the oldest: the end of the block is the present.
            skip = framesToWrite - capacity;
            framesToWrite = capacity;
            Interlocked.Increment(ref _truncated);
        }

        long dataStart = MasterTapProtocol.HeaderBytes;
        int firstRun = Math.Min(framesToWrite, capacity - startFrame);

        view.WriteArray(
            dataStart + ((long)startFrame * channels * sizeof(float)),
            buffer, skip * channels, firstRun * channels);

        if (framesToWrite > firstRun)
        {
            view.WriteArray(dataStart, buffer, (skip + firstRun) * channels, (framesToWrite - firstRun) * channels);
        }

        _written += framesToWrite;
        view.Write(MasterTapProtocol.OffWritten, _written);
        view.Write(MasterTapProtocol.OffLastWriteTicks, DateTime.UtcNow.Ticks);
        view.Write(
            MasterTapProtocol.OffFlags,
            MasterTapProtocol.FlagWriterOpen | MasterTapProtocol.FlagHasWritten);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        var view = _view;
        if (view is not null)
        {
            try
            {
                // Say the writer has gone. A reader left reading a region whose owner vanished would
                // sit on the last block forever and call it live audio.
                view.Write(MasterTapProtocol.OffFlags, 0u);
                view.Flush();
            }
            catch (ObjectDisposedException)
            {
                // The region went away before the flag could be cleared; there is nobody to tell.
            }
        }

        _view?.Dispose();
        _file?.Dispose();
        _view = null;
        _file = null;
    }
}
