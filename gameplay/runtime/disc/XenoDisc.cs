// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace Xeno.Disc;

/// <summary>Where disc bytes come from: the user's raw image during install, the installed copy at runtime.</summary>
public interface IXenoDiscSource : IDisposable
{
    string Identifier { get; }
    /// <summary>
    /// Xenogears' private file table (disc sector 24, 7-byte records: u24 sector, s32 size). A negative size is a
    /// directory record, size 0 or sector 0/0xffffff is empty (0xffffff ends the table).
    /// </summary>
    IReadOnlyList<(int Sector, int Size)> Entries { get; }
    /// <summary>The 61 directory start indices (disc sector 40).</summary>
    IReadOnlyList<short> Directories { get; }
    /// <summary>True when the entry is a real-time stream (STR movie with interleaved XA audio): its size counts
    /// 2336-byte sectors and it is kept as whole 2352-byte raw sectors.</summary>
    bool IsStream(int index);
    /// <summary>A file-table entry's data (2048-byte form-1 sectors). Empty entries give an empty array.</summary>
    byte[] File(int index);
    /// <summary>A stream entry as whole 2352-byte raw sectors (sync, header, subheader and EDC kept).</summary>
    byte[] RawStream(int index);
    byte[] Executable();
}

public enum XenoDiscRegion { NorthAmerica, Japan }

/// <summary>The one disc reader the runtime uses. Every decoder and interpreter reads original files through it.</summary>
public sealed class XenoDisc : IDisposable
{
    public const int FileTableDirectory = 4, MovieDirectory = 25, KernelDirectory = 16;
    private readonly IXenoDiscSource _source;
    private XenoDiscRegion? _region;
    public XenoDisc(IXenoDiscSource source) { _source = source; }
    public static XenoDisc OpenImage(string path) => new(new XenoDiscImage(path));
    public static XenoDisc OpenInstalled(string folder, XenoDiscVerification verification = XenoDiscVerification.Sizes) => new(new XenoDiscInstall(folder, verification));

    public string Identifier => _source.Identifier;
    public int DiscNumber => XenoDiscImage.DiscNumberOf(Identifier);
    public XenoDiscRegion Region => _region ??= XenoDiscImage.RegionOfExecutable(Executable());
    public bool IsJapanese => Region == XenoDiscRegion.Japan;
    public IReadOnlyList<(int Sector, int Size)> Entries => _source.Entries;
    public IReadOnlyList<short> Directories => _source.Directories;
    public static bool IsEmpty((int Sector, int Size) entry) => entry.Size <= 0 || entry.Sector is 0 or 0xffffff;
    public bool IsStream(int index) => _source.IsStream(index);
    public byte[] File(int index) => _source.File(index);
    /// <summary>File <paramref name="number"/> of directory <paramref name="directory"/>.</summary>
    public byte[] DirectoryFile(int directory, int number) => _source.File(Directories[directory] + number);
    /// <summary>Field archive <paramref name="index"/> (directory 4, two entries per field, from entry 182).</summary>
    public byte[] Field(int index) => _source.File(Directories[FileTableDirectory] + index * 2 + 182);
    public byte[] Executable() => _source.Executable();
    public byte[] RawStream(int index) => _source.RawStream(index);
    /// <summary>Movie <paramref name="fileNumber"/> of directory 25 as raw sectors (numbering as the reference reader).</summary>
    public byte[] Movie(int fileNumber) => _source.RawStream(Directories[MovieDirectory] + fileNumber - 2);
    public void Dispose() => _source.Dispose();

    /// <summary>The disc's LZSS: u32 output size, then flag bytes; set bit = 12-bit offset / 4-bit length+3 backreference.</summary>
    public static byte[] Unpack(ReadOnlySpan<byte> packed)
    {
        if (packed.Length < 4) throw new InvalidDataException("Packed data has no size header.");
        uint size = BinaryPrimitives.ReadUInt32LittleEndian(packed);
        if (size > 16_000_000) throw new InvalidDataException("Implausible unpacked size.");
        var output = new byte[size]; int written = 0, position = 4;
        byte Next(ReadOnlySpan<byte> data, ref int at) => at < data.Length ? data[at++] : (byte)0;
        while (written < size)
        {
            byte flags = Next(packed, ref position);
            for (int bit = 0; bit < 8 && written < size; bit++)
            {
                if ((flags & (1 << bit)) != 0)
                {
                    byte low = Next(packed, ref position), high = Next(packed, ref position);
                    int offset = low + ((high & 15) << 8), length = (high >> 4) + 3;
                    if (offset == 0 || offset > written) throw new InvalidDataException("Invalid backreference in packed data.");
                    for (int index = 0; index < length && written < size; index++, written++) output[written] = output[written - offset];
                }
                else output[written++] = Next(packed, ref position);
            }
        }
        return output;
    }
}

/// <summary>
/// A raw single-track 2352-byte BIN (or its CUE). Used only by the installer. Reads are positional, so one image can
/// be read from several threads.
/// </summary>
public sealed class XenoDiscImage : IXenoDiscSource
{
    public const int RawSector = 2352, DataOffset = 24, DataSize = 2048, XaSector = 2336;
    /// <summary>CD-XA subheader submode bits (raw sector byte 18).</summary>
    public const byte SubmodeRealTime = 0x40, SubmodeForm2 = 0x20;
    private readonly SafeFileHandle _handle;
    private readonly List<(int, int)> _entries = new();
    private readonly short[] _directories = new short[61];
    public string Identifier { get; }
    public string Path { get; }
    public int SectorCount { get; }
    public IReadOnlyList<(int Sector, int Size)> Entries => _entries;
    public IReadOnlyList<short> Directories => _directories;

    public static int DiscNumberOf(string identifier) => identifier switch
    {
        "DS01_XENOGEARS" => 1,
        "DS02_XENOGEARS" => 2,
        _ => throw new InvalidDataException($"Unknown Xenogears disc identifier '{identifier}'."),
    };

    /// <summary>Detects the PlayStation region from the PS-X EXE header marker at offset 0x4c (Japan vs North America).</summary>
    public static XenoDiscRegion RegionOfExecutable(ReadOnlySpan<byte> executable)
    {
        if (executable.Length >= 0x80)
        {
            var header = Encoding.ASCII.GetString(executable.Slice(0x4c, Math.Min(0x50, executable.Length - 0x4c)));
            if (header.Contains("for Japan area", StringComparison.OrdinalIgnoreCase)) return XenoDiscRegion.Japan;
            if (header.Contains("for North America area", StringComparison.OrdinalIgnoreCase)) return XenoDiscRegion.NorthAmerica;
        }
        return XenoDiscRegion.NorthAmerica;
    }

    /// <summary>The BIN a CUE sheet names (single-track raw images only); any other path is returned unchanged.</summary>
    public static string ResolveImage(string path)
    {
        if (!path.EndsWith(".cue", StringComparison.OrdinalIgnoreCase)) return path;
        var tracks = Regex.Matches(System.IO.File.ReadAllText(path), "^\\s*FILE\\s+(?:\"([^\"\\r\\n]+)\"|(\\S+))\\s+BINARY\\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
        var modes = Regex.Matches(System.IO.File.ReadAllText(path), "^\\s*TRACK\\s+\\d+\\s+(\\S+)\\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
        if (tracks.Count != 1 || modes.Count != 1) throw new InvalidDataException("Provide a single-track raw BIN/CUE disc image.");
        if (!modes[0].Groups[1].Value.Equals("MODE2/2352", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException($"The CUE track is {modes[0].Groups[1].Value}; a raw MODE2/2352 track is required.");
        string bin = tracks[0].Groups[1].Success ? tracks[0].Groups[1].Value : tracks[0].Groups[2].Value;
        return System.IO.Path.IsPathRooted(bin) ? bin : System.IO.Path.Combine(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path)) ?? ".", bin);
    }

    public XenoDiscImage(string path)
    {
        Path = ResolveImage(path);
        _handle = System.IO.File.OpenHandle(Path, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.RandomAccess);
        try
        {
            long length = RandomAccess.GetLength(_handle);
            Span<byte> sync = stackalloc byte[12];
            if (length < 64 * RawSector || RandomAccess.Read(_handle, sync, 0) != 12 || !sync.SequenceEqual(Convert.FromHexString("00ffffffffffffffffffff00")))
                throw new InvalidDataException("A raw 2352-byte BIN is required, including XA movie sectors.");
            if (length % RawSector != 0) throw new InvalidDataException("Truncated raw disc: size is not a multiple of 2352.");
            SectorCount = (int)(length / RawSector);
            var id = Read(23, 32); int end = Array.IndexOf(id, (byte)0);
            Identifier = Encoding.ASCII.GetString(id, 0, end < 0 ? id.Length : end);
            DiscNumberOf(Identifier);
            var table = Read(24, 32768);
            for (int at = 0; at < table.Length - 6; at += 7)
                _entries.Add((table[at] | table[at + 1] << 8 | table[at + 2] << 16, BinaryPrimitives.ReadInt32LittleEndian(table.AsSpan(at + 3))));
            var directories = Read(40, 122);
            for (int index = 0; index < 61; index++) _directories[index] = BinaryPrimitives.ReadInt16LittleEndian(directories.AsSpan(index * 2));
            SanitizeFileTable();
        }
        catch { _handle.Dispose(); throw; }
    }

    /// <summary>
    /// Clears non-file-table data placed in unused regions of the 32 KiB file-table buffer (for example, community
    /// patches such as Perfect Works Build store MIPS code caves past the 0xffffff end-of-table sentinel and in unused
    /// dead gaps between directories). Retail tables are left untouched.
    /// </summary>
    private void SanitizeFileTable()
    {
        const int MaxCdSectors = 0x100000, MaxEntryBytes = 0x20000000;
        int sentinel = _entries.Count;
        for (int index = 0; index < _entries.Count; index++)
            if (_entries[index].Item1 == 0xffffff) { sentinel = index; break; }
        for (int index = sentinel + 1; index < _entries.Count; index++) _entries[index] = (0, 0);

        var owned = new bool[sentinel];
        for (int index = 0; index < sentinel; index++)
        {
            var (sector, size) = _entries[index];
            if (size >= 0 || sector <= 0 || sector >= MaxCdSectors) continue;
            long count = -(long)size;
            if (count > sentinel - index - 1) continue;
            int end = index + (int)count;
            int firstChildSector = -1;
            for (int child = index + 1; child <= end; child++)
            {
                var entry = _entries[child];
                if (!XenoDisc.IsEmpty(entry)) { firstChildSector = entry.Item1; break; }
            }
            if (firstChildSector != sector) continue;
            for (int at = index; at <= end; at++) owned[at] = true;
            index = end;
        }

        for (int start = 0; start < sentinel;)
        {
            if (owned[start]) { start++; continue; }
            int end = start;
            while (end < sentinel && !owned[end]) end++;
            bool referenced = false;
            foreach (short directoryStart in _directories)
                if (directoryStart >= start && directoryStart < end) { referenced = true; break; }
            if (!referenced)
            {
                bool codeCave = false;
                for (int at = start; at < end; at++)
                {
                    var (sector, size) = _entries[at];
                    if (size < 0 || sector >= MaxCdSectors || size > MaxEntryBytes) { codeCave = true; break; }
                }
                if (codeCave) for (int at = start; at < end; at++) _entries[at] = (0, 0);
            }
            start = end;
        }
    }

    /// <summary>Whole raw sectors.</summary>
    public void ReadRaw(int sector, Span<byte> destination)
    {
        if (sector < 0 || destination.Length % RawSector != 0 || sector + destination.Length / RawSector > SectorCount)
            throw new InvalidDataException($"Raw read of {destination.Length / RawSector} sectors at {sector} runs past the image ({SectorCount} sectors).");
        if (RandomAccess.Read(_handle, destination, (long)sector * RawSector) != destination.Length) throw new IOException($"Short read at sector {sector}.");
    }

    /// <summary>Mode-2 form-1 user data from consecutive sectors.</summary>
    public byte[] Read(int sector, int size)
    {
        if (sector < 0 || size < 0) throw new InvalidDataException("Negative disc range.");
        var result = new byte[size];
        int sectors = (size + DataSize - 1) / DataSize;
        var raw = new byte[Math.Min(sectors, 256) * RawSector];
        for (int done = 0; done < sectors;)
        {
            int count = Math.Min(sectors - done, 256);
            ReadRaw(sector + done, raw.AsSpan(0, count * RawSector));
            for (int at = 0; at < count; at++)
            {
                int offset = (done + at) * DataSize;
                raw.AsSpan(at * RawSector + DataOffset, Math.Min(DataSize, size - offset)).CopyTo(result.AsSpan(offset));
            }
            done += count;
        }
        return result;
    }

    public bool IsStream(int index)
    {
        var entry = _entries[index];
        if (XenoDisc.IsEmpty(entry)) return false;
        Span<byte> subheader = stackalloc byte[8];
        if (entry.Item1 >= SectorCount || RandomAccess.Read(_handle, subheader, (long)entry.Item1 * RawSector + 16) != 8)
            throw new InvalidDataException($"File-table entry {index} starts at sector {entry.Item1}, past the image ({SectorCount} sectors).");
        return (subheader[2] & SubmodeRealTime) != 0;
    }

    /// <summary>Sectors an entry occupies on the disc.</summary>
    public int SectorsOf(int index)
    {
        var (_, size) = _entries[index];
        if (XenoDisc.IsEmpty(_entries[index])) return 0;
        if (!IsStream(index)) return (size + DataSize - 1) / DataSize;
        if (size % XaSector != 0) throw new InvalidDataException($"Stream entry {index} has size {size}, not a whole number of 2336-byte XA sectors.");
        return size / XaSector;
    }

    /// <summary>Bytes the installed copy of an entry holds.</summary>
    public long InstalledBytes(int index) => XenoDisc.IsEmpty(_entries[index]) ? 0 : IsStream(index) ? (long)SectorsOf(index) * RawSector : _entries[index].Item2;

    public byte[] File(int index)
    {
        var entry = _entries[index];
        if (XenoDisc.IsEmpty(entry)) return [];
        if (IsStream(index)) throw new InvalidDataException($"File-table entry {index} is a real-time stream; read it with RawStream.");
        return Read(entry.Item1, entry.Item2);
    }

    public byte[] RawStream(int index)
    {
        if (!IsStream(index)) throw new InvalidDataException($"File-table entry {index} is not a real-time stream.");
        var data = new byte[SectorsOf(index) * RawSector];
        ReadRaw(_entries[index].Item1, data);
        return data;
    }

    /// <summary>
    /// Streams an entry exactly as the install stores it into <paramref name="output"/>, checking every sector's mode
    /// and subheader: a data entry must be form-1 throughout (form-2 sectors would not hold 2048 user bytes), a stream
    /// is copied raw. Returns the bytes written.
    /// </summary>
    public long CopyEntry(int index, Stream output, IncrementalHash? hash = null, Action<long>? progress = null)
    {
        var entry = _entries[index];
        if (XenoDisc.IsEmpty(entry)) return 0;
        bool stream = IsStream(index);
        int sectors = SectorsOf(index), first = entry.Item1;
        if (first + sectors > SectorCount) throw new InvalidDataException($"File-table entry {index} (sector {first}, {sectors} sectors) runs past the image ({SectorCount} sectors).");
        const int Chunk = 512;
        var raw = new byte[Math.Min(sectors, Chunk) * RawSector];
        long written = 0, remaining = stream ? (long)sectors * RawSector : entry.Item2;
        for (int done = 0; done < sectors;)
        {
            int count = Math.Min(sectors - done, Chunk);
            var span = raw.AsSpan(0, count * RawSector);
            ReadRaw(first + done, span);
            for (int at = 0; at < count; at++)
            {
                var sector = span.Slice(at * RawSector, RawSector);
                int number = first + done + at;
                if (sector[15] != 2) throw new InvalidDataException($"Sector {number} of entry {index} is mode {sector[15]}, not mode 2.");
                if (!sector.Slice(16, 4).SequenceEqual(sector.Slice(20, 4))) throw new InvalidDataException($"Sector {number} of entry {index} has mismatched subheader copies.");
                if (!stream && (sector[18] & SubmodeForm2) != 0) throw new InvalidDataException($"Sector {number} of data entry {index} is form 2.");
                ReadOnlySpan<byte> payload = stream ? sector : sector.Slice(DataOffset, (int)Math.Min(DataSize, remaining));
                output.Write(payload); hash?.AppendData(payload);
                written += payload.Length; remaining -= payload.Length;
            }
            done += count;
            progress?.Invoke(written);
        }
        return written;
    }

    /// <summary>The root boot executable named by SYSTEM.CNF (ISO9660, outside the private file table).</summary>
    public byte[] Executable()
    {
        var volume = Read(16, 2048);
        if (!volume.AsSpan(0, 7).SequenceEqual("\u0001CD001\u0001"u8) || BinaryPrimitives.ReadUInt16LittleEndian(volume.AsSpan(128)) != 2048) throw new InvalidDataException("Invalid boot ISO9660 volume.");
        var root = Read((int)BinaryPrimitives.ReadUInt32LittleEndian(volume.AsSpan(158)), (int)BinaryPrimitives.ReadUInt32LittleEndian(volume.AsSpan(166)));
        var files = new Dictionary<string, (int, int)>(StringComparer.Ordinal);
        for (int offset = 0; offset < root.Length;)
        {
            int length = root[offset];
            if (length == 0) { offset = (offset / 2048 + 1) * 2048; continue; }
            if (length < 34 || offset + length > root.Length) throw new InvalidDataException("Truncated boot directory record.");
            int count = root[offset + 32];
            if (33 + count > length) throw new InvalidDataException("Truncated boot directory name.");
            if ((root[offset + 25] & 2) == 0)
                files[Encoding.ASCII.GetString(root, offset + 33, count).ToUpperInvariant()] = ((int)BinaryPrimitives.ReadUInt32LittleEndian(root.AsSpan(offset + 2)), (int)BinaryPrimitives.ReadUInt32LittleEndian(root.AsSpan(offset + 10)));
            offset += length;
        }
        if (!files.TryGetValue("SYSTEM.CNF;1", out var configuration)) throw new InvalidDataException("Missing disc boot configuration.");
        var boot = Regex.Match(Encoding.ASCII.GetString(Read(configuration.Item1, configuration.Item2)), @"(?im)^\s*BOOT\s*=\s*cdrom:\\?([^\\\r\n]+)\s*$");
        if (!boot.Success || !files.TryGetValue(boot.Groups[1].Value.Trim().ToUpperInvariant(), out var executable)) throw new InvalidDataException("Missing root boot executable.");
        var raw = Read(executable.Item1, executable.Item2);
        if (raw.Length < 2048 || !raw.AsSpan(0, 8).SequenceEqual("PS-X EXE"u8) || BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(28)) > raw.Length - 2048) throw new InvalidDataException("Truncated original boot executable.");
        return raw;
    }

    public void Dispose() => _handle.Dispose();
}

public enum XenoDiscVerification { None, Sizes, Hashes }

/// <summary>Install progress: bytes copied (or hashed while verifying) out of the total.</summary>
public readonly record struct XenoDiscProgress(int Disc, string Phase, long Done, long Total);

/// <summary>
/// The installed copy of one disc: <c>disc.json</c> (identifier, file table, directories, bytes and SHA-256 per
/// file) plus <c>files/NNNNN.bin</c> (data entries), <c>files/NNNNN.str</c> (stream entries as raw 2352-byte sectors)
/// and <c>executable.bin</c>. Install copies; it never converts. Reads open their own file handle, so one install can
/// be read from several threads.
/// </summary>
public sealed class XenoDiscInstall : IXenoDiscSource
{
    public const string IndexName = "disc.json", ExecutableName = "executable.bin";
    public const int Schema = 2;
    private readonly string _folder;
    private readonly List<(int, int)> _entries = new();
    private readonly short[] _directories;
    private readonly HashSet<int> _streams = new();
    private readonly Dictionary<string, (long Bytes, string Sha256)> _files = new(StringComparer.Ordinal);
    public string Identifier { get; }
    public string Folder => _folder;
    public IReadOnlyList<(int Sector, int Size)> Entries => _entries;
    public IReadOnlyList<short> Directories => _directories;
    public IReadOnlyDictionary<string, (long Bytes, string Sha256)> Files => _files;

    public XenoDiscInstall(string folder, XenoDiscVerification verification = XenoDiscVerification.Sizes, Action<long, long>? progress = null)
    {
        _folder = folder;
        string indexPath = System.IO.Path.Combine(folder, IndexName);
        if (!System.IO.File.Exists(indexPath)) throw new FileNotFoundException($"No installed disc at {folder} (missing {IndexName}).", indexPath);
        using var index = JsonDocument.Parse(System.IO.File.ReadAllBytes(indexPath));
        var root = index.RootElement;
        if (!root.TryGetProperty("schema", out var schema) || schema.GetInt32() != Schema) throw new InvalidDataException($"Installed disc at {folder} has an old layout; reinstall the disc.");
        Identifier = root.GetProperty("identifier").GetString() ?? throw new InvalidDataException("Installed disc has no identifier.");
        XenoDiscImage.DiscNumberOf(Identifier);
        foreach (var entry in root.GetProperty("entries").EnumerateArray()) _entries.Add((entry[0].GetInt32(), entry[1].GetInt32()));
        var directories = root.GetProperty("directories");
        _directories = new short[directories.GetArrayLength()];
        for (int at = 0; at < _directories.Length; at++) _directories[at] = directories[at].GetInt16();
        foreach (var stream in root.GetProperty("streams").EnumerateArray()) _streams.Add(stream.GetInt32());
        foreach (var file in root.GetProperty("files").EnumerateObject())
            _files[file.Name] = (file.Value.GetProperty("bytes").GetInt64(), file.Value.GetProperty("sha256").GetString() ?? "");
        for (int at = 0; at < _entries.Count; at++)
        {
            if (XenoDisc.IsEmpty(_entries[at])) { if (_streams.Contains(at)) throw new InvalidDataException($"Installed disc lists empty entry {at} as a stream."); continue; }
            string name = EntryName(at, _streams.Contains(at));
            if (!_files.TryGetValue(name, out var listed)) throw new InvalidDataException($"Installed disc index lacks {name} for entry {at}.");
            if (!_streams.Contains(at) && listed.Bytes != _entries[at].Item2) throw new InvalidDataException($"Installed disc index lists {listed.Bytes} bytes for {name}; the file table says {_entries[at].Item2}.");
        }
        if (!_files.ContainsKey(ExecutableName)) throw new InvalidDataException("Installed disc index lacks the executable.");
        Verify(verification, progress);
    }

    public static string EntryName(int index, bool stream) => $"files/{index:D5}.{(stream ? "str" : "bin")}";
    private string PathOf(string name) => System.IO.Path.Combine(_folder, name);

    /// <summary>Checks every installed file against disc.json: sizes, or sizes and SHA-256. Throws naming the first bad file.</summary>
    public void Verify(XenoDiscVerification mode, Action<long, long>? progress = null)
    {
        if (mode == XenoDiscVerification.None) return;
        long total = 0, done = 0;
        foreach (var file in _files.Values) total += file.Bytes;
        var buffer = new byte[1 << 20];
        foreach (var (name, (bytes, sha256)) in _files)
        {
            var info = new FileInfo(PathOf(name));
            if (!info.Exists) throw new InvalidDataException($"Installed disc file {name} is missing.");
            if (info.Length != bytes) throw new InvalidDataException($"Installed disc file {name} has {info.Length} bytes; disc.json says {bytes}.");
            if (mode == XenoDiscVerification.Hashes)
            {
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                using var stream = new FileStream(info.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.SequentialScan);
                for (int read; (read = stream.Read(buffer)) > 0;) { hash.AppendData(buffer, 0, read); done += read; progress?.Invoke(done, total); }
                string actual = Convert.ToHexStringLower(hash.GetHashAndReset());
                if (actual != sha256) throw new InvalidDataException($"Installed disc file {name} fails its checksum (SHA-256 {actual}, disc.json {sha256}).");
            }
        }
    }

    public bool IsStream(int index) => _streams.Contains(index);

    public byte[] File(int index)
    {
        if (XenoDisc.IsEmpty(_entries[index])) return [];
        if (_streams.Contains(index)) throw new InvalidDataException($"File-table entry {index} is a real-time stream; read it with RawStream.");
        return Read(EntryName(index, false));
    }
    public byte[] RawStream(int index)
    {
        if (!_streams.Contains(index)) throw new InvalidDataException($"File-table entry {index} is not a real-time stream.");
        return Read(EntryName(index, true));
    }
    /// <summary>Path of an entry's installed file, for decoders that stream large files (movies) instead of loading them.
    /// Its size is checked against disc.json first.</summary>
    public string EntryPath(int index)
    {
        string name = EntryName(index, _streams.Contains(index)); var info = new FileInfo(PathOf(name));
        Check(name, info.Exists ? info.Length : -1);
        return info.FullName;
    }
    public byte[] Executable() => Read(ExecutableName);

    /// <summary>
    /// Every read checks the bytes it got against disc.json, so an install opened without the up-front size pass
    /// (<see cref="XenoDiscVerification.None"/>, the game's start) still reports a missing or truncated file, by name,
    /// when the file is first used. The check costs nothing: the whole file is read anyway.
    /// </summary>
    private byte[] Read(string name)
    {
        string path = PathOf(name);
        if (!System.IO.File.Exists(path)) Check(name, -1);
        var bytes = System.IO.File.ReadAllBytes(path);
        Check(name, bytes.Length);
        return bytes;
    }
    private void Check(string name, long length)
    {
        if (!_files.TryGetValue(name, out var listed)) throw new InvalidDataException($"Installed disc index lacks {name}.");
        if (length < 0) throw new InvalidDataException($"Installed disc file {name} is missing.");
        if (length != listed.Bytes) throw new InvalidDataException($"Installed disc file {name} has {length} bytes; disc.json says {listed.Bytes}.");
    }
    public void Dispose() { }

    /// <summary>
    /// Copies every non-empty file-table entry (data entries as their user bytes, stream entries as raw sectors) and
    /// the boot executable into <paramref name="folder"/>, recording bytes and SHA-256 per file in disc.json. The copy
    /// is staged in a sibling folder and replaces <paramref name="folder"/> only when complete.
    /// </summary>
    public static void Copy(XenoDiscImage image, string folder, Action<XenoDiscProgress>? progress = null)
    {
        folder = System.IO.Path.GetFullPath(folder).TrimEnd(System.IO.Path.DirectorySeparatorChar);
        if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any() && !System.IO.File.Exists(System.IO.Path.Combine(folder, IndexName)))
            throw new IOException($"{folder} exists and is not an installed disc; refusing to replace it.");
        string staging = folder + ".partial";
        if (Directory.Exists(staging)) Directory.Delete(staging, true);
        Directory.CreateDirectory(System.IO.Path.Combine(staging, "files"));
        int disc = XenoDiscImage.DiscNumberOf(image.Identifier);
        var streams = new List<int>();
        var files = new List<(string Name, long Bytes, string Sha256)>();
        long total = 0, done = 0;
        for (int index = 0; index < image.Entries.Count; index++)
        {
            total += image.InstalledBytes(index);
            if (image.IsStream(index)) streams.Add(index);
        }
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        for (int index = 0; index < image.Entries.Count; index++)
        {
            if (XenoDisc.IsEmpty(image.Entries[index])) continue;
            string name = EntryName(index, image.IsStream(index));
            long before = done, bytes;
            using (var output = new FileStream(System.IO.Path.Combine(staging, name), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
                bytes = image.CopyEntry(index, output, hash, written => progress?.Invoke(new XenoDiscProgress(disc, "copy", before + written, total)));
            if (bytes != image.InstalledBytes(index)) throw new InvalidDataException($"Entry {index} copied {bytes} bytes, expected {image.InstalledBytes(index)}.");
            done += bytes;
            files.Add((name, bytes, Convert.ToHexStringLower(hash.GetHashAndReset())));
        }
        var executable = image.Executable();
        System.IO.File.WriteAllBytes(System.IO.Path.Combine(staging, ExecutableName), executable);
        files.Add((ExecutableName, executable.Length, Convert.ToHexStringLower(SHA256.HashData(executable))));
        using (var stream = System.IO.File.Create(System.IO.Path.Combine(staging, IndexName)))
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject(); writer.WriteNumber("schema", Schema); writer.WriteString("identifier", image.Identifier);
            writer.WriteNumber("image_sectors", image.SectorCount);
            writer.WriteStartArray("entries"); foreach (var (sector, size) in image.Entries) { writer.WriteStartArray(); writer.WriteNumberValue(sector); writer.WriteNumberValue(size); writer.WriteEndArray(); } writer.WriteEndArray();
            writer.WriteStartArray("directories"); foreach (short start in image.Directories) writer.WriteNumberValue(start); writer.WriteEndArray();
            writer.WriteStartArray("streams"); foreach (int streamIndex in streams) writer.WriteNumberValue(streamIndex); writer.WriteEndArray();
            writer.WriteStartObject("files");
            foreach (var (name, bytes, sha256) in files) { writer.WriteStartObject(name); writer.WriteNumber("bytes", bytes); writer.WriteString("sha256", sha256); writer.WriteEndObject(); }
            writer.WriteEndObject();
            writer.WriteEndObject();
        }
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        Directory.Move(staging, folder);
    }
}
