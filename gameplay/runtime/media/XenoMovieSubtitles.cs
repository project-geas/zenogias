// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using Xeno.Disc;

namespace Xeno.Media;

/// <summary>
/// Softsub overlay for STR movies patched with the Perfect Works Build softsub executable hook (800289dc -> 800107b0,
/// 80046208 -> 8001085c). Reads the movie cue table from the boot executable (80017208) and the 4-bit indexed MDEC-strip
/// bitmap file from the disc, compositing active cues onto decoded RGB24 movie frames.
/// </summary>
public sealed class XenoMovieSubtitles
{
    public readonly record struct Cue(
        uint Offset, ushort RowBytes, ushort XByteOffset,
        ushort ColumnStart, ushort ColumnEnd,
        ushort FrameStart, ushort FrameEnd);

    private const uint LoadHookAddress = 0x800289dc, LoadHookCode = 0x080041ec;
    private const uint DrawHookAddress = 0x80046208, DrawHookCode = 0x08004217;
    private const uint BaseFileAddress = 0x80010a74, TableAddress = 0x80017208;

    private readonly byte[] _data;
    private readonly Cue[] _cues;

    public IReadOnlyList<Cue> Cues => _cues;

    public XenoMovieSubtitles(byte[] data, Cue[] cues)
    {
        _data = data;
        _cues = cues;
    }

    /// <summary>True when <paramref name="executable"/> carries the softsub loader and draw hooks.</summary>
    public static bool HasHook(byte[] executable)
    {
        if (executable.Length < 0x800) return false;
        if (XenoExecutable.IsJapanese(executable)) return false;
        uint load = BinaryPrimitives.ReadUInt32LittleEndian(executable.AsSpan(0x18));
        return TryWord(executable, load, LoadHookAddress, out uint loadWord) && loadWord == LoadHookCode
            && TryWord(executable, load, DrawHookAddress, out uint drawWord) && drawWord == DrawHookCode;
    }

    /// <summary>Loads softsubs for movie <paramref name="movieFileNumber"/> (directory 25 numbering as <see cref="XenoDisc.Movie"/>)
    /// when the disc's boot executable has the softsub hook and a table entry for that movie; otherwise returns null.</summary>
    public static XenoMovieSubtitles? TryLoad(XenoDisc disc, int movieFileNumber)
    {
        byte[] exe = disc.Executable();
        if (!HasHook(exe)) return null;
        uint load = BinaryPrimitives.ReadUInt32LittleEndian(exe.AsSpan(0x18));
        if (!TryWord(exe, load, BaseFileAddress, out uint baseFile)) return null;
        int movieIndex = disc.Directories[XenoDisc.MovieDirectory] + movieFileNumber - 2;

        for (uint entry = TableAddress; TryWord(exe, load, entry, out uint desc) && desc != 0; entry += 8)
        {
            if (!TryWord(exe, load, entry + 4, out uint idx)) break;
            if ((int)idx != movieIndex) continue;
            if (!TryWord(exe, load, desc, out uint subFile)
                || !TryWord(exe, load, desc + 4, out uint startPtr)
                || !TryWord(exe, load, desc + 8, out uint endPtr))
                return null;
            int discEntry = (int)baseFile + (int)subFile - 1;
            if ((uint)discEntry >= (uint)disc.Entries.Count || XenoDisc.IsEmpty(disc.Entries[discEntry]) || disc.IsStream(discEntry))
                return null;
            byte[] data = disc.File(discEntry);
            if (data.Length < 64) return null;
            var cues = new List<Cue>();
            for (uint p = startPtr; p + 0x18 <= endPtr; p += 0x18)
            {
                if (!TryWord(exe, load, p, out uint offset)
                    || !TryU16(exe, load, p + 4, out ushort rowBytes)
                    || !TryU16(exe, load, p + 6, out ushort xByteOffset)
                    || !TryU16(exe, load, p + 10, out ushort colStart)
                    || !TryU16(exe, load, p + 12, out ushort colEnd)
                    || !TryU16(exe, load, p + 16, out ushort frameStart)
                    || !TryU16(exe, load, p + 18, out ushort frameEnd))
                    break;
                cues.Add(new(offset, rowBytes, xByteOffset, colStart, colEnd, frameStart, frameEnd));
            }
            return cues.Count > 0 ? new XenoMovieSubtitles(data, cues.ToArray()) : null;
        }
        return null;
    }

    /// <summary>Alpha-blends any cue active on <paramref name="frameNumber"/> onto the RGB24 frame buffer (80010958).</summary>
    public void Composite(int frameNumber, int width, int height, Span<byte> rgb)
    {
        if (_data.Length < 64 || width <= 0 || height <= 0 || rgb.Length < width * height * 3) return;
        for (int c = 0; c < _cues.Length; c++)
        {
            var cue = _cues[c];
            if (frameNumber < cue.FrameStart || frameNumber >= cue.FrameEnd) continue;
            int stripPixel = cue.XByteOffset / 3;
            int pixelCount = cue.RowBytes * 2;
            for (int col = cue.ColumnStart; col < cue.ColumnEnd; col++)
            {
                int src = (int)cue.Offset + (col - cue.ColumnStart) * cue.RowBytes;
                if (src < 0 || src + cue.RowBytes > _data.Length) continue;
                int baseX = col * 16;
                for (int i = 0; i < pixelCount; i++)
                {
                    byte packed = _data[src + (i >> 1)];
                    int palIndex = (i & 1) == 0 ? (packed & 0x0f) : (packed >> 4);
                    int pal = palIndex * 4;
                    byte alpha = _data[pal + 3];
                    if (alpha == 0) continue;
                    int p = stripPixel + i;
                    int px = baseX + (p & 15);
                    int py = p >> 4;
                    if ((uint)px >= (uint)width || (uint)py >= (uint)height) continue;
                    int dst = (py * width + px) * 3;
                    byte b = _data[pal], g = _data[pal + 1], r = _data[pal + 2];
                    if (alpha >= 0x80)
                    {
                        rgb[dst] = r; rgb[dst + 1] = g; rgb[dst + 2] = b;
                    }
                    else
                    {
                        int inv = 0x80 - alpha;
                        rgb[dst] = (byte)((r * alpha + rgb[dst] * inv) >> 7);
                        rgb[dst + 1] = (byte)((g * alpha + rgb[dst + 1] * inv) >> 7);
                        rgb[dst + 2] = (byte)((b * alpha + rgb[dst + 2] * inv) >> 7);
                    }
                }
            }
        }
    }

    private static bool TryWord(byte[] exe, uint load, uint ram, out uint value)
    {
        long at = 0x800L + ram - load;
        if (at < 0 || at + 4 > exe.Length) { value = 0; return false; }
        value = BinaryPrimitives.ReadUInt32LittleEndian(exe.AsSpan((int)at));
        return true;
    }

    private static bool TryU16(byte[] exe, uint load, uint ram, out ushort value)
    {
        long at = 0x800L + ram - load;
        if (at < 0 || at + 2 > exe.Length) { value = 0; return false; }
        value = BinaryPrimitives.ReadUInt16LittleEndian(exe.AsSpan((int)at));
        return true;
    }
}
