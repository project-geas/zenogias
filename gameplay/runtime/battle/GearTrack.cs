// SPDX-License-Identifier: AGPL-3.0-only
using System;

namespace Xeno.Battle;

/// <summary>
/// One channel track of a skeleton record (record +70 rotation, +74 translation, +78 scale): a 14h-byte record of the
/// shared track pool 800c3d0c (sized by 800a2234, taken by 800a2330, released by 800a23e8), advanced once per update by
/// 800a0838. The record's scalar fields are kept byte for byte in <see cref="Record"/>; for the stream kinds (0..2) the
/// words +04 (stream start) and +08 (stream cursor) are pointers into pose data, held as <see cref="Data"/> and the
/// offsets <see cref="DataStart"/> / <see cref="DataCursor"/>.
/// <list type="bullet">
/// <item>+00 in use; +01 repeat (restart instead of release at the end); +02 mode: low nibble the kind, bits 10h/20h/40h
/// skip x/y/z of a stream; +03 group (ffh: held, never released or replaced by the pose opcodes);</item>
/// <item>+04..+08 start (s16 x3), +0a..+0e delta, target or velocity (s16 x3), +10 elapsed, +12 ticks.</item>
/// </list>
/// Kinds (rotation table 80070514, translation 8007053c, scale 800a1720 switch): 0 absolute s16 stream, 1 s8 delta
/// stream (-128 escapes to an absolute s16), 2 rotation: u16 added per sample / translation: root-motion deltas through
/// the record's local matrix, 3 linear start + delta*(elapsed+1)/ticks, 4 approach (remaining/ticks per update until
/// the step is zero), 5 accelerate (+04 += +0a; value += +04), 6 time only, 7/8 rotation aim at the point +0a..+0e.
/// </summary>
public sealed class GearTrack
{
    public const int RecordSize = 0x14;
    public readonly byte[] Record = new byte[RecordSize];
    /// <summary>The track's index in its pool (its address: pool base + index * 14h).</summary>
    public int Index;
    /// <summary>The pose data a stream kind reads, its start (+04) and read cursor (+08).</summary>
    public byte[] Data = [];
    public int DataStart, DataCursor;

    public bool InUse { get => Record[0] != 0; set => Record[0] = (byte)(value ? 1 : 0); }
    public int Repeat { get => Record[1]; set => Record[1] = (byte)value; }
    public int Mode { get => Record[2]; set => Record[2] = (byte)value; }
    public int Kind => Record[2] & 0xf;
    public int Group { get => Record[3]; set => Record[3] = (byte)value; }
    public int Elapsed { get => S16(0x10); set => Set16(0x10, value); }
    public int Ticks { get => S16(0x12); set => Set16(0x12, value); }

    public byte U8(int at) => Record[at];
    public short S16(int at) => XenoBinary.S16(Record, at);
    public ushort U16(int at) => XenoBinary.U16(Record, at);
    public int S32(int at) => XenoBinary.S32(Record, at);
    public void Set8(int at, int value) => XenoBinary.Set8(Record, at, value);
    public void Set16(int at, int value) => XenoBinary.Set16(Record, at, value);
    public void Set32(int at, int value) => XenoBinary.Set32(Record, at, value);

    /// <summary>A stream track on pose data: +04 = +08 = <paramref name="offset"/>.</summary>
    public void Stream(byte[] data, int offset) { Data = data; DataStart = DataCursor = offset; }

    /// <summary>Next stream byte (signed) / u16 / s16 at the cursor, which advances (the word +08).</summary>
    public int StreamS8() { Check(1); return (sbyte)Data[DataCursor++]; }
    public int StreamU8() { Check(1); return Data[DataCursor++]; }
    public int StreamU16() { Check(2); int value = Data[DataCursor] | Data[DataCursor + 1] << 8; DataCursor += 2; return value; }
    private void Check(int bytes)
    {
        if (DataCursor < 0 || DataCursor + bytes > Data.Length) throw new GearProgramException($"Gear track {Index} (kind {Kind}) reads its stream at 0x{DataCursor:x}, outside its {Data.Length}-byte pose.");
    }
}

/// <summary>
/// The track pool 800c3d0c: { +00 records, +04 u16 hint (the lowest index that may be free), +06 u16 count }, one pool
/// for every skeleton the interpreter poses. Retail sizes it at battle setup (800a8b0c: 800a2234 with the count at
/// [800658c8]+348) and clears it with 800a22e8.
/// </summary>
public sealed class GearTrackPool
{
    public readonly GearTrack[] Tracks;
    /// <summary>+04: the next index 800a2330 tries.</summary>
    public int Hint;

    public GearTrackPool(int count)
    {
        if (count <= 0 || count > 0xffff) throw new ArgumentOutOfRangeException(nameof(count), $"A Gear track pool of {count} records.");
        Tracks = new GearTrack[count];
        for (int index = 0; index < count; index++) Tracks[index] = new GearTrack { Index = index };
    }

    /// <summary>800a22e8: hint 0, every record free.</summary>
    public void Clear() { Hint = 0; foreach (var track in Tracks) track.InUse = false; }

    /// <summary>800a2330: the record at the hint when it is free (null when it is not), and the hint moves on to the next
    /// free record (or the count). The caller marks the record in use.</summary>
    public GearTrack? Allocate()
    {
        if (Hint >= Tracks.Length) return null;
        var found = Tracks[Hint];
        if (found.InUse) return null;
        Hint++;
        while (Hint < Tracks.Length && Tracks[Hint].InUse) Hint++;
        return found;
    }

    /// <summary>800a23e8: the record is free and the hint drops to its index when lower.</summary>
    public void Free(GearTrack track)
    {
        if (track.Index < Hint) Hint = track.Index;
        track.InUse = false;
    }
}
