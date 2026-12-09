// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Numerics;
using Xeno.Battle;
using Xeno.Disc;

namespace Xeno.Stages;

/// <summary>
/// The Gear frame's bodies: every controller of 800d3368 (slots 0..1eh, the drawing loop 800a9e70 / 8009f844) shows the rig
/// its slot holds now. A body is built the first time its slot holds a rig, and again when the slot's rig changes: a
/// boarding sets one up during the battle (800bb540), CopyEnemy trades them (800aa79c), a clone (13h..1eh) takes its
/// source's while it lives (800ab898). Records n+1 are bone n under the root's drawing matrix (record 0 +0c, translation
/// +5c..+64), as 8009fb70 draws them.
/// </summary>
public sealed partial class PortableBattleStage
{
    /// <summary>The arena's own slot (1fh): its parts are the arena's models, not a Gear body.</summary>
    private const int GearBodySlots = BattleGears.ArenaSlot;

    /// <summary>Each rig's bone models once loaded into the stage (model index per bone, -1 none), shared by the bodies
    /// that show it (a clone shows its source's rig).</summary>
    private readonly Dictionary<GearRigData, int[]> _rigModels = new(ReferenceEqualityComparer.Instance);
    private readonly GearRigData?[] _bodyRigs = new GearRigData?[GearBodySlots];
    private readonly int[] _bodyGeneration = new int[GearBodySlots];
    private readonly int[] _bodyBones = new int[GearBodySlots];
    private Matrix4x4[] _boneWorld = new Matrix4x4[64];

    private static string BoneId(int slot, int generation, int bone) => $"gear_{slot}_{generation}_b{bone}";

    private int[] RigModels(GearRigData rig)
    {
        if (_rigModels.TryGetValue(rig, out var indices)) return indices;
        var (models, textures) = PortableFieldDiscDocument.BuildGearModels(rig, $"rig{_rigModels.Count}_");
        var load = new List<Wol.Engine.World.PortableModel>();
        indices = new int[models.Length];
        int first = _mount.Field.LoadedModels;
        for (int bone = 0; bone < models.Length; bone++)
        {
            if (models[bone] is not { } model) { indices[bone] = -1; continue; }
            indices[bone] = first + load.Count;
            load.Add(model);
        }
        if (load.Count > 0 && !_mount.Field.LoadModels(load, textures))
            throw new InvalidOperationException($"Gear rig {rig.Resource}: its bone models did not load.");
        if (_mount.Field.LoadedModels != first + load.Count)
            throw new InvalidOperationException($"Gear rig {rig.Resource}: {load.Count} bone models loaded as {_mount.Field.LoadedModels - first}.");
        _rigModels[rig] = indices;
        return indices;
    }

    private void HideBody(int slot)
    {
        for (int bone = 0; bone < _bodyBones[slot]; bone++)
        {
            string id = BoneId(slot, _bodyGeneration[slot], bone);
            if (_mount.Field.HasActor(id)) _mount.Field.SetActorVisible(id, false);
        }
        _bodyRigs[slot] = null;
        CastGearShadows();
    }

    /// <summary>The shown Gears' bones cast the arena's shadows (where its presentation draws them).</summary>
    private void CastGearShadows()
    {
        var casters = new List<string>();
        for (int slot = 0; slot < GearBodySlots; slot++)
            if (_bodyRigs[slot] != null)
                for (int bone = 0; bone < _bodyBones[slot]; bone++) casters.Add(BoneId(slot, _bodyGeneration[slot], bone));
        _mount.Field.SetShadowCasters(casters);
    }

    private void ShowBody(int slot, GearRigData rig)
    {
        HideBody(slot);
        var models = RigModels(rig);
        int generation = ++_bodyGeneration[slot];
        for (int bone = 0; bone < models.Length; bone++)
            if (models[bone] >= 0) _mount.Field.AddActor(BoneId(slot, generation, bone), models[bone], Vector3.Zero);
        _bodyBones[slot] = models.Length;
        _bodyRigs[slot] = rig;
        CastGearShadows();
    }

    private void SyncGears()
    {
        var gears = Playback.Gears;
        if (gears == null) return;
        for (int slot = 0; slot < GearBodySlots; slot++)
        {
            var controller = gears.Controllers[slot];
            var rig = controller == null ? null : gears.Rigs[slot];
            if (rig == null) { if (_bodyRigs[slot] != null) HideBody(slot); continue; }
            if (!ReferenceEquals(rig, _bodyRigs[slot])) ShowBody(slot, rig);
            PoseBody(slot, controller!, rig);
        }
    }

    private void PoseBody(int slot, GearController controller, GearRigData rig)
    {
        var s = controller.Skeleton;
        int count = Math.Min(rig.Bones.Length + 1, s.Count);
        if (_boneWorld.Length < count) _boneWorld = new Matrix4x4[count];
        var world = _boneWorld;

        // Record 0: the root's drawing matrix (+0c) at the root's place (+5c..+64).
        var m = s.Matrix(0, 0x0c);
        const int tOff = GearSkeleton.Translation;
        world[0] = GteRootMatrix(m.M00, m.M01, m.M02, m.M10, m.M11, m.M12, m.M20, m.M21, m.M22,
            s.S32(0, tOff) / 64f, -s.S32(0, tOff + 4) / 64f, s.S32(0, tOff + 8) / 64f);

        const int rOff = GearSkeleton.Rotation;
        const int kOff = GearSkeleton.Scale;
        for (int record = 1; record < count; record++)
        {
            int b = record - 1;
            var q = BoneRotation(s.S16(record, rOff), s.S16(record, rOff + 2), s.S16(record, rOff + 4));
            var pos = new Vector3(s.S32(record, tOff) / 64f, -s.S32(record, tOff + 4) / 64f, s.S32(record, tOff + 8) / 64f);
            var scl = new Vector3(s.S16(record, kOff) / 4096f, s.S16(record, kOff + 2) / 4096f, s.S16(record, kOff + 4) / 4096f);
            var local = Matrix4x4.CreateScale(scl) * Matrix4x4.CreateFromQuaternion(q) * Matrix4x4.CreateTranslation(pos);
            int parent = rig.Bones[b].Parent;
            if (parent >= b) throw new InvalidOperationException($"Gear rig {rig.Resource}: bone {b} is posed before its parent {parent}.");
            world[record] = local * world[parent < 0 ? 0 : parent + 1];

            string id = BoneId(slot, _bodyGeneration[slot], b);
            if (!_mount.Field.HasActor(id)) continue;
            // The record's model is drawn while its +7 is set (a record's own flag; its children keep theirs).
            bool visible = s.U8(record, 7) != 0;
            _mount.Field.SetActorVisible(id, visible);
            if (!visible) continue;
            var w = world[record];
            var basis = new Matrix4x4(
                w.M11, w.M12, w.M13, 0f,
                w.M21, w.M22, w.M23, 0f,
                w.M31, w.M32, w.M33, 0f,
                0f, 0f, 0f, 1f);
            _mount.Field.SetActorBasisTransform(id, new Vector3(w.M41, w.M42, w.M43), basis);
        }
    }

    /// <summary>A GTE drawing matrix in the converted world ((x, -y, z) / 64): its rows and columns of y negated, as a
    /// row-vector transform (row i is the image of axis i, the GTE matrix's column i).</summary>
    private static Matrix4x4 GteRootMatrix(
        int m00, int m01, int m02,
        int m10, int m11, int m12,
        int m20, int m21, int m22,
        float tx, float ty, float tz)
    {
        return new Matrix4x4(
             m00 / 4096f, -m10 / 4096f,  m20 / 4096f, 0f,
            -m01 / 4096f,  m11 / 4096f, -m21 / 4096f, 0f,
             m02 / 4096f, -m12 / 4096f,  m22 / 4096f, 0f,
             tx,           ty,           tz,          1f);
    }

    /// <summary>A bone rotation (x, y, z in 4096 per turn) as drawn: x and z negated, composed as the converter's
    /// half-angle product.</summary>
    private static Quaternion BoneRotation(int x, int y, int z)
    {
        double hx = -x * Math.Tau / 8192.0, hy = y * Math.Tau / 8192.0, hz = -z * Math.Tau / 8192.0;
        double sx = Math.Sin(hx), sy = Math.Sin(hy), sz = Math.Sin(hz);
        double cx = Math.Cos(hx), cy = Math.Cos(hy), cz = Math.Cos(hz);
        return new Quaternion(
            (float)(sx * cy * cz + cx * sy * sz),
            (float)(cx * sy * cz - sx * cy * sz),
            (float)(cx * cy * sz + sx * sy * cz),
            (float)(cx * cy * cz - sx * sy * sz));
    }
}
