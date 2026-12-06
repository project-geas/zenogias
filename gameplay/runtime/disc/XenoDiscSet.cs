// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;

namespace Xeno.Disc;

/// <summary>
/// The installed Disc 1 and Disc 2 opened together: the one service every decoder and interpreter uses to get
/// original files. Layout: <c>&lt;root&gt;/disc1/</c> and <c>&lt;root&gt;/disc2/</c>, each an <see cref="XenoDiscInstall"/>.
/// Reads are thread-safe. <see cref="Unpacked"/> keeps a small least-recently-used cache of unpacked files; cached
/// data is shared, so it is handed out read-only.
/// </summary>
public sealed class XenoDiscSet : IDisposable
{
    public const int DiscCount = 2;
    private readonly XenoDisc[] _discs;
    private readonly object _cacheLock = new();
    private readonly Dictionary<(int Disc, int Index, int Offset), LinkedListNode<(int Disc, int Index, int Offset, byte[] Data)>> _cache = new();
    private readonly LinkedList<(int Disc, int Index, int Offset, byte[] Data)> _order = new();
    private long _cachedBytes;
    public long CacheLimit { get; }
    public string Root { get; }

    private XenoDiscSet(string root, XenoDisc[] discs, long cacheLimit) { Root = root; _discs = discs; CacheLimit = cacheLimit; }

    public static string DiscFolder(string root, int disc) => Path.Combine(root, $"disc{disc}");

    /// <summary>True when both discs have a completed install (disc.json present). Does not verify.</summary>
    public static bool IsInstalled(string root)
    {
        for (int disc = 1; disc <= DiscCount; disc++) if (!System.IO.File.Exists(Path.Combine(DiscFolder(root, disc), XenoDiscInstall.IndexName))) return false;
        return true;
    }

    /// <summary>Opens both installed discs, verifying each against its disc.json (sizes by default, hashes on request, or
    /// none: then only each read checks its own file, as every read does).</summary>
    public static XenoDiscSet Open(string root, XenoDiscVerification verification = XenoDiscVerification.Sizes, long cacheLimit = 64L << 20, Action<XenoDiscProgress>? progress = null)
    {
        var discs = new XenoDisc[DiscCount];
        try
        {
            for (int disc = 1; disc <= DiscCount; disc++)
            {
                int number = disc;
                var install = new XenoDiscInstall(DiscFolder(root, disc), verification, (done, total) => progress?.Invoke(new XenoDiscProgress(number, "verify", done, total)));
                discs[disc - 1] = new XenoDisc(install);
                if (discs[disc - 1].DiscNumber != disc) throw new InvalidDataException($"{DiscFolder(root, disc)} holds {install.Identifier}, not Disc {disc}.");
            }
        }
        catch { foreach (var disc in discs) disc?.Dispose(); throw; }
        return new XenoDiscSet(root, discs, cacheLimit);
    }

    /// <summary>
    /// Copies the user's two disc images (BIN or CUE) into <paramref name="root"/>/disc1 and /disc2, then verifies every
    /// file's SHA-256. Nothing is converted. Throws with the reason when an image is not the expected disc.
    /// </summary>
    public static void Install(string disc1Image, string disc2Image, string root, Action<XenoDiscProgress>? progress = null)
    {
        string[] chosen = [disc1Image, disc2Image];
        string?[] images = new string?[DiscCount];
        XenoDiscRegion? region = null;
        for (int i = 0; i < DiscCount; i++)
        {
            using var image = new XenoDiscImage(chosen[i]);
            int actual = XenoDiscImage.DiscNumberOf(image.Identifier);
            if (images[actual - 1] != null) throw new InvalidDataException($"Both chosen images are Disc {actual} ({image.Identifier}).");
            var discRegion = XenoDiscImage.RegionOfExecutable(image.Executable());
            if (region != null && region != discRegion) throw new InvalidDataException("Both discs must be from the same region (US or Japan).");
            region = discRegion;
            images[actual - 1] = chosen[i];
        }
        Directory.CreateDirectory(root);
        for (int disc = 1; disc <= DiscCount; disc++)
        {
            using var image = new XenoDiscImage(images[disc - 1]!);
            XenoDiscInstall.Copy(image, DiscFolder(root, disc), progress);
        }
        using var installed = Open(root, XenoDiscVerification.Hashes, 0, progress);
    }

    /// <summary>Disc 1 or 2.</summary>
    public XenoDisc Disc(int disc) => disc is >= 1 and <= DiscCount ? _discs[disc - 1] : throw new ArgumentOutOfRangeException(nameof(disc), disc, "Xenogears has discs 1 and 2.");
    public XenoDiscRegion Region => Disc(1).Region;
    public bool IsJapanese => Region == XenoDiscRegion.Japan;

    /// <summary>A file-table entry's original bytes (a fresh array the caller owns).</summary>
    public byte[] File(int disc, int index) => Disc(disc).File(index);
    public byte[] DirectoryFile(int disc, int directory, int number) => Disc(disc).DirectoryFile(directory, number);
    public byte[] RawStream(int disc, int index) => Disc(disc).RawStream(index);
    public byte[] Executable(int disc) => Disc(disc).Executable();

    /// <summary>
    /// LZSS data (<see cref="XenoDisc.Unpack"/>) starting <paramref name="offset"/> bytes into a file-table entry
    /// (0 for a packed file; an archive's component offset otherwise), cached.
    /// </summary>
    public ReadOnlyMemory<byte> Unpacked(int disc, int index, int offset = 0)
    {
        var key = (disc, index, offset);
        lock (_cacheLock)
        {
            if (_cache.TryGetValue(key, out var node)) { _order.Remove(node); _order.AddFirst(node); return node.Value.Data; }
        }
        var file = File(disc, index);
        if (offset < 0 || offset >= file.Length) throw new InvalidDataException($"Offset {offset} is outside disc {disc} entry {index} ({file.Length} bytes).");
        var data = XenoDisc.Unpack(file.AsSpan(offset));
        lock (_cacheLock)
        {
            if (_cache.TryGetValue(key, out var raced)) return raced.Value.Data;
            if (data.Length > CacheLimit) return data;
            var node = _order.AddFirst((disc, index, offset, data)); _cache[key] = node; _cachedBytes += data.Length;
            while (_cachedBytes > CacheLimit && _order.Last is { } last)
            {
                _order.RemoveLast(); _cache.Remove((last.Value.Disc, last.Value.Index, last.Value.Offset)); _cachedBytes -= last.Value.Data.Length;
            }
        }
        return data;
    }

    public void Dispose() { foreach (var disc in _discs) disc.Dispose(); }
}
