// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Xeno.Disc;

namespace Xeno.Battle;

/// <summary>
/// A Gear's skeleton as the Gear interpreter and the track update (800a0838) see it: one 7ch-byte record per node, kept
/// byte for byte in <see cref="Records"/> (record 0 is the Gear's root object; record n+1 is bone n of the rig).
/// Pointer fields are held beside the records: the parent (+00, <see cref="Parents"/>) and the three channel tracks
/// (+70 rotation, +74 translation, +78 scale: <see cref="Tracks"/>).
/// <list type="bullet">
/// <item>+04 matrix dirty, +05 rotation dirty, +06 rotation order (8004a92c when set, else 8003f738); +0a (record 0)
/// node count;</item>
/// <item>+0c drawing matrix, +2c local matrix (rotation, translation +40..+48); +4c..+50 scale (s16, 4096 = 1);
/// +54..+58 rotation (s16, 4096 per turn); +5c..+64 translation (s32).</item>
/// </list>
/// </summary>
public sealed class GearSkeleton
{
    public const int RecordSize = 0x7c;
    public const int Rotation = 0x54, Translation = 0x5c, Scale = 0x4c;
    public readonly byte[] Records;
    /// <summary>Parent record of each record (+00 pointer); -1 = none.</summary>
    public readonly int[] Parents;
    /// <summary>[record, channel]: the track driving rotation (0, +70), translation (1, +74) and scale (2, +78); null = none.</summary>
    public readonly GearTrack?[,] Tracks;
    /// <summary>The rig the skeleton was built from (poses for the pose opcodes); null for a bare skeleton (retail cases).</summary>
    public GearRigData? Rig;

    public GearSkeleton(int count)
    {
        if (count < 1 || count > 0xffff) throw new GearProgramException($"A Gear skeleton of {count} records (+0a is a u16).");
        Records = new byte[count * RecordSize]; Parents = new int[count]; Tracks = new GearTrack?[count, 3];
        Array.Fill(Parents, -1);
        Set16(0, 0xa, count);
        for (int record = 0; record < count; record++) for (int axis = 0; axis < 3; axis++) Set16(record, Scale + axis * 2, 0x1000);
    }

    /// <summary>The skeleton of a decoded rig in its base pose (pose 0): record n+1 = bone n under record parent+1.</summary>
    public static GearSkeleton FromRig(GearRigData rig)
    {
        var skeleton = new GearSkeleton(rig.Bones.Length + 1) { Rig = rig };
        var pose = rig.BasePose();
        for (int bone = 0; bone < rig.Bones.Length; bone++)
        {
            int record = bone + 1;
            // 8009ec4c: a bone whose link names parent ffffh has no parent pointer (0), not record 0: its matrix is its own
            // local one (8009ef3c copies +0c to +2c), the root's transform applies when the Gear is drawn.
            skeleton.Parents[record] = rig.Bones[bone].Parent >= 0 ? rig.Bones[bone].Parent + 1 : -1;
            for (int axis = 0; axis < 3; axis++)
            {
                skeleton.Set16(record, Rotation + axis * 2, pose.Rotations[bone, axis]);
                skeleton.Set32(record, Translation + axis * 4, pose.Translations[bone, axis]);
            }
            skeleton.Set8(record, 4, 1); skeleton.Set8(record, 5, 1);
            // 8009edc4 / 8009edfc: +0a the record's index, +8 its object (the link's block, ffffh none).
            skeleton.Set16(record, 0xa, record); skeleton.Set16(record, 8, rig.Bones[bone].Model & 0xffff);
        }
        // 8009edd8: every record starts drawn (+7 = 1; timeline 7, 72 and the clone moves change it); the root not
        // (8009ed60: +7 = 0, +8 = ffffh).
        for (int record = 1; record < skeleton.Count; record++) skeleton.Set8(record, 7, 1);
        skeleton.Set16(0, 8, 0xffff);
        return skeleton;
    }

    public int Count => U16(0, 0xa);
    /// <summary>The track of a record's channel (0 rotation +70, 1 translation +74, 2 scale +78); null = none.</summary>
    public GearTrack? Track(int record, int channel) { At(record, 0); return Tracks[record, channel]; }
    private int At(int record, int offset)
    {
        if ((uint)record >= (uint)Parents.Length) throw new GearProgramException($"Gear skeleton record {record} is outside its {Parents.Length} records.");
        return record * RecordSize + offset;
    }
    public byte U8(int record, int at) => Records[At(record, at)];
    public ushort U16(int record, int at) => XenoBinary.U16(Records, At(record, at));
    public short S16(int record, int at) => XenoBinary.S16(Records, At(record, at));
    public int S32(int record, int at) => XenoBinary.S32(Records, At(record, at));
    public void Set8(int record, int at, int value) => XenoBinary.Set8(Records, At(record, at), value);
    public void Set16(int record, int at, int value) => XenoBinary.Set16(Records, At(record, at), value);
    public void Set32(int record, int at, int value) => XenoBinary.Set32(Records, At(record, at), value);

    /// <summary>A MATRIX (nine s16, two bytes pad, three s32 translation) at <paramref name="at"/> of a record (+0c, +2c).</summary>
    public Xeno.Battling.BattlingMatrix Matrix(int record, int at) => new()
    {
        M00 = S16(record, at), M01 = S16(record, at + 2), M02 = S16(record, at + 4), M10 = S16(record, at + 6), M11 = S16(record, at + 8),
        M12 = S16(record, at + 10), M20 = S16(record, at + 12), M21 = S16(record, at + 14), M22 = S16(record, at + 16),
        Tx = S32(record, at + 20), Ty = S32(record, at + 24), Tz = S32(record, at + 28),
    };
    public void SetMatrix(int record, int at, in Xeno.Battling.BattlingMatrix m)
    {
        Set16(record, at, m.M00); Set16(record, at + 2, m.M01); Set16(record, at + 4, m.M02); Set16(record, at + 6, m.M10); Set16(record, at + 8, m.M11);
        Set16(record, at + 10, m.M12); Set16(record, at + 12, m.M20); Set16(record, at + 14, m.M21); Set16(record, at + 16, m.M22);
        Set32(record, at + 20, m.Tx); Set32(record, at + 24, m.Ty); Set32(record, at + 28, m.Tz);
    }
}
