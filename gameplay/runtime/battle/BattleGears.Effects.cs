// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Xeno.Battling;
using Xeno.Combat;
using Xeno.Disc;

namespace Xeno.Battle;

/// <summary>The Gear timeline's effect records (type 1, 800ae34c -> 800afb4c): a battle effect task spawned on the one
/// effect interpreter at a point of a Gear's skeleton, optionally following it (800afc68).</summary>
public sealed partial class BattleGears
{
    /// <summary>The battle's effect interpreter (the playback's), where the timeline's effects run.</summary>
    public BattleEffectVm? Effects;
    /// <summary>The common effect bank (frame set 8006be10: its data at 8006be20, directory 44).</summary>
    public SpriteBank? CommonSet;

    /// <summary>
    /// 800ae34c: record (14h bytes) +3 effect n, +4 result mask (800b12d0 of the first target) and bit 80h (n from the
    /// combatant's Gear weapon flags, entity +101h + n, and the first target's frame), +5 skeleton record, +6..+a point, +c ground mode (bit 80h: from the first target's
    /// Gear, or its home without one; 1 the controller's +60, 2 the arena point +4dc's ground), +d heading absolute, +e
    /// heading (else + the root's +56 + 400h), +10 scale (times +1c &gt;&gt; 8), +12 frame set (0 common 8006be10, else the bundle's
    /// 8005a474), +13 follow the bone.
    /// </summary>
    private void TimelineEffect(GearController c, byte[] data, int at)
    {
        int effect = data[at + 3];
        if ((data[at + 4] & 0x80) != 0)
        {
            // 800ae35c..800ae3a8: n plus the byte at 800ccde9 + (controller +20h)*170h + n, minus one (s5 = n + byte + ffffh):
            // entity +101h + n, the Gear record's weapon flag bytes +5dh..+5fh (a two-gun Gear's per-gun bytes,
            // GearEquipmentCatalog.Recalculate). 800ae410..800ae414: a negative half-word (n + byte == 0) spawns nothing.
            effect = unchecked((short)(effect + EntityRecordFields.ReadByte(_encounter.State[c.Slot].Character, 0x101 + effect) + 0xffff));
            if (effect < 0) return;
        }
        if (GearVm.TraceGear) Console.WriteLine($"GTRACE effect {c.Name} records={c.Skeleton.Count} target={FirstTarget()} bytes={Convert.ToHexString(data, at, 0x14)}");
        var source = c; int home = -1;
        // 800ae3b0..800ae3d0: +c bit 80h, and also +4 bit 80h, place the effect on the first target's Gear (or its home).
        if ((data[at + 0xc] & 0x80) != 0 || (data[at + 4] & 0x80) != 0)
        {
            int first = FirstTarget();
            if (Gear(first) is { } targetGear) source = targetGear; else home = first;
        }
        var matrix = Frame(source, data[at + 5]);
        if (home >= 0) { var h = Home(home); matrix.Tx = h.X & 0xffff; matrix.Ty = h.Y & 0xffff; matrix.Tz = h.Z & 0xffff; }
        var point = BattlingMath.ApplyShort(matrix, S16(data, at + 6), S16(data, at + 8), S16(data, at + 0xa), true);
        short x = (short)point.X, y = (short)point.Y, z = (short)point.Z;
        switch (data[at + 0xc] & 0x7f)
        {
            case 1: y = c.S16(0x60); break;
            case 2:
            {
                x = (short)ArenaWord(0x4dc); y = (short)ArenaWord(0x4de); z = (short)ArenaWord(0x4e0);
                int triangle = _terrain.Scan(x, z);
                y = (short)_terrain.PlaneHeight(triangle, x, y, z);
                break;
            }
        }
        int heading = data[at + 0xd] != 0 ? S16(data, at + 0xe) : c.Skeleton.S16(0, GearSkeleton.Rotation + 2) + S16(data, at + 0xe) + 0x400;
        int scale = S16(data, at + 0x10) * c.S16(0x1c) >> 8;
        var set = data[at + 0x12] != 0 ? Effects?.BoundSet ?? throw new GearProgramException($"Gear {c.Name}: timeline effect from frame set 8005a474 before anything was bound there (05's bundle, a cast).") : CommonSet ?? throw new GearProgramException("The common effect bank (8006be10) is not connected to the Gears.");
        if (!Passes(FirstTarget(), data[at + 4])) return;
        var effects = Effects ?? throw new GearProgramException("The Gears have no effect interpreter (80023fd8).");
        // 800afb4c: the task, its heading (80021fe0), view (800223b0) and scale (80022000).
        var task = effects.SpawnFree(set, effect, x, y, z, $"gear {c.Name} effect {effect}", data[at + 0x12] != 0 ? effects.FrameSetRecord : effects.CommonSetRecord);
        effects.SetHeading(task, (short)heading); effects.Direction(task, (short)heading); effects.SetScale(task, (short)scale);
        if (data[at + 0x13] == 0) return;
        // 800afc68 (installed by 8001cd6c before the task's own tick): each frame the point of the bone, its y the
        // controller's +60 when +c is set.
        int record = data[at + 5], px = S16(data, at + 6), py = S16(data, at + 8), pz = S16(data, at + 0xa), ground = data[at + 0xc];
        task.Follow = t =>
        {
            var m = Frame(c, record);
            var p = BattlingMath.ApplyShort(m, px, py, pz, true);
            int fy = ground != 0 ? c.S16(0x60) : p.Y;
            t.Set32(0, p.X << 16); t.Set32(4, fy << 16); t.Set32(8, p.Z << 16);
        };
    }

    /// <summary>The drawing matrix of a skeleton record: record 0's +0c, else it composed with the record's +2c (8004931c).
    /// Retail (800ae42c / 800afc9c) indexes the skeleton block (8009ec4c, count*7ch) without a bound: a record past it reads
    /// the 20h bytes the battle heap holds there (<see cref="Heap"/>), within the Gear's own set-up blocks.</summary>
    private BattlingMatrix Frame(GearController c, int record)
    {
        var s = c.Skeleton; var root = s.Matrix(0, 0x0c);
        if (record == 0) return root;
        if ((record < s.Count ? s.Matrix(record, 0x2c) : PastSkeleton(c, record)) is not { } local)
            // The owner's ruling of 2026-11-13 (PastSkeleton): the effect at the target Gear's root position whatever its
            // offset (a zero rotation, the root's translation).
            return new BattlingMatrix { Tx = root.Tx, Ty = root.Ty, Tz = root.Tz };
        BattlingMath.Compose(root, local, out var composed);
        return composed;
    }

    /// <summary>The MATRIX retail reads at skeleton + record*7ch + 2ch past the skeleton's block; null under the owner's ruling of 2026-11-13: a byte retail reads there that no battle routine ever wrote
    /// (memory the previous mode left) places the effect at the target's root instead of stopping. Every other unknown
    /// byte (an OT link, a block that is not modelled) keeps its error.</summary>
    private BattlingMatrix? PastSkeleton(GearController c, int record)
    {
        var s = c.Skeleton;
        var blocks = Array.IndexOf(Controllers, c) is int slot && slot >= 0 ? SetUpBlocks[slot] : null;
        if (blocks == null) throw new GearProgramException($"Gear {c.Name}: skeleton record {record} of {s.Count}: retail reads past the skeleton's heap block (8009ec4c), and this Gear's set-up blocks are not on the battle heap.");
        uint at = blocks.Skeleton + (uint)(record * GearSkeleton.RecordSize + 0x2c);
        var bytes = new byte[0x20];
        for (int k = 0; k < bytes.Length; k++)
        {
            // CompMatrix 8004931c reads the rotation (+0..+11) and the low half-words of the translation (+14, +18, +1c:
            // its MVMVA takes them as an SVECTOR); the pad +12 and the translation's high halves are not read.
            if (k is 0x12 or 0x13 or 0x16 or 0x17 or 0x1a or 0x1b or 0x1e or 0x1f) continue;
            var b = Heap.ByteAt(at + (uint)k, out string writer);
            if (b == null && blocks.Owns(writer) && blocks.Blocks.Find(x => x.Owner.Name == writer) is { Owner: GearPacketMemory left } leftBlock
                && left.State[(int)(at + (uint)k - leftBlock.Address)] == GearPacketMemory.NeverWritten)
            {
                // The owner's ruling of 2026-11-13. Retail reads this matrix out of memory the previous mode left (bytes no
                // battle routine writes: the packet buffer's unwritten words), so the effect lands wherever that leftover
                // memory puts it. The port places it at the target Gear's root position (record 0 +0c's translation).
                return null;
            }
            if (b == null || !blocks.Owns(writer))
            {
                string why = b != null ? "past the Gear's own set-up blocks, where the battle's other allocations are not modelled in retail order."
                    : blocks.Blocks.Find(x => x.Owner.Name == writer) is { Owner: GearPacketMemory memory } block ? $"{memory.Why((int)(at + (uint)k - block.Address))} (block +{at + (uint)k - block.Address:x})."
                    : "those bytes are not modelled.";
                throw new GearProgramException($"Gear {c.Name}: skeleton record {record} of {s.Count}: retail reads the matrix at skeleton +{at - blocks.Skeleton:x}h ({at - blocks.Skeleton - (uint)(s.Count * GearSkeleton.RecordSize):x}h past its block, 800ae42c / 800afc9c), byte +{k:x} in {writer}: {why}");
            }
            bytes[k] = b.Value;
        }
        short H(int o) => XenoBinary.S16(bytes, o);
        int W(int o) => XenoBinary.S32(bytes, o);
        return new BattlingMatrix { M00 = H(0), M01 = H(2), M02 = H(4), M10 = H(6), M11 = H(8), M12 = H(10), M20 = H(12), M21 = H(14), M22 = H(16), Tx = W(20), Ty = W(24), Tz = W(28) };
    }

    private int FirstTarget() { int first = 0; while (first < 13 && ((Targets >> first) & 1) == 0) first++; return first; }
    private static short S16(byte[] data, int at) => XenoBinary.S16(data, at);
}
