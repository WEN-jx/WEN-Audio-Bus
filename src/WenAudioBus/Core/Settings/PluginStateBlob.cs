using System.IO;
using System.Text;

namespace WenAudioBus.Core.Settings;

/// <summary>
/// The sidecar that carries plugin presets when they do not fit in the settings file.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why a second file at all.</b> A settings file is meant to be a small, readable, atomically
/// replaceable thing. Plugin presets are the opposite: opaque, potentially megabytes each, and
/// meaningful only to the plugin that produced them. Concatenating them into the JSON would make
/// every save allocate and rewrite the whole payload, and would make the file impossible to inspect
/// by hand — which is the one property the V1 file deliberately kept.
/// </para>
/// <para>
/// <b>Why a format of our own.</b> The payload is already opaque, so the container only has to do
/// three things: say how many entries there are, say how long each is, and refuse to be read past
/// its end. A length-prefixed list does exactly that with no dependency and no ambiguity. Anything
/// richer would be a format nobody reads.
/// </para>
/// <para>
/// <b>What happens when it is wrong.</b> Every failure is per entry, never per file: a truncated
/// sidecar yields the entries that are complete and null for the rest, so one damaged preset costs
/// that preset and nothing else. That is the same rule the settings file follows for applications.
/// </para>
/// </remarks>
internal static class PluginStateBlob
{
    /// <summary>Eight ASCII bytes that identify the file and its version.</summary>
    private static readonly byte[] Magic = "WENPSB01"u8.ToArray();

    /// <summary>Refuse absurd entry counts rather than allocating for them.</summary>
    private const int MaxEntries = 4096;

    /// <summary>Writes the entries atomically, replacing any previous sidecar.</summary>
    /// <returns>True on success; false with a one-line reason otherwise.</returns>
    public static bool TryWrite(string path, IReadOnlyList<byte[]?> entries, out string? error)
    {
        error = null;
        var temporary = path + ".tmp";

        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            using (var stream = new FileStream(
                       temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: false))
            {
                writer.Write(Magic);
                writer.Write(entries.Count);

                foreach (var entry in entries)
                {
                    if (entry is null || entry.Length == 0)
                    {
                        writer.Write(-1);
                        continue;
                    }

                    writer.Write(entry.Length);
                    writer.Write(entry);
                }

                writer.Flush();
                stream.Flush(flushToDisk: true);
            }

            if (File.Exists(path))
            {
                try
                {
                    File.Replace(temporary, path, destinationBackupFileName: null, ignoreMetadataErrors: true);
                }
                catch (Exception)
                {
                    File.Copy(temporary, path, overwrite: true);
                    File.Delete(temporary);
                }
            }
            else
            {
                File.Move(temporary, path);
            }

            return true;
        }
        catch (Exception ex)
        {
            error = ex.GetType().Name + ": " + ex.Message;

            try
            {
                if (File.Exists(temporary))
                {
                    File.Delete(temporary);
                }
            }
            catch
            {
                // A stray temporary file is not worth failing twice over.
            }

            return false;
        }
    }

    /// <summary>
    /// Reads the entries. Never throws: an unreadable file is an empty list.
    /// </summary>
    /// <remarks>
    /// The count in the header is honoured only up to what the file actually contains, so a
    /// sidecar that was truncated mid-write yields the complete entries before the cut.
    /// </remarks>
    public static IReadOnlyList<byte[]?> Read(string path, out string? note)
    {
        note = null;
        var entries = new List<byte[]?>();

        if (!File.Exists(path))
        {
            note = "no state file";
            return entries;
        }

        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: false);

            var magic = reader.ReadBytes(Magic.Length);
            if (magic.Length != Magic.Length || !magic.AsSpan().SequenceEqual(Magic))
            {
                note = "state file has an unexpected header";
                return entries;
            }

            int count = reader.ReadInt32();
            if (count < 0 || count > MaxEntries)
            {
                note = $"state file declares {count} entr(ies)";
                return entries;
            }

            for (int i = 0; i < count; i++)
            {
                if (stream.Position >= stream.Length)
                {
                    note = $"state file ends after {entries.Count} of {count} entr(ies)";
                    break;
                }

                int length = reader.ReadInt32();
                if (length < 0)
                {
                    entries.Add(null);
                    continue;
                }

                if (length > PluginSnapshotCaps.MaxStateBytesPerPlugin)
                {
                    note = $"entry {i} declares {length} byte(s), beyond the per-plugin limit";
                    entries.Add(null);
                    continue;
                }

                var payload = reader.ReadBytes(length);
                entries.Add(payload.Length == length ? payload : null);

                if (payload.Length != length)
                {
                    note = $"entry {i} is short: {payload.Length} of {length} byte(s)";
                }
            }

            return entries;
        }
        catch (Exception ex)
        {
            note = ex.GetType().Name + ": " + ex.Message;
            return entries;
        }
    }

    /// <summary>Removes the sidecar, if it exists. A missing file is not a failure.</summary>
    public static void Delete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // A sidecar left behind is harmless: nothing references it, and the next split
            // overwrites it. Failing the save over it would not be.
        }
    }
}
