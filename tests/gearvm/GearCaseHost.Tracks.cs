// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text.Json;
using Xeno.Battle;

namespace Xeno.Tests.GearVm;

/// <summary>The rig state of a retail case (retail_setups_tracks.py): the track pool 800c3d0c and its records, the
/// skeleton's track and parent pointers, the pose table at controller +14. Pointers become pool indices, record
/// indices and pose offsets here, and back into retail form for the comparison.</summary>
internal sealed partial class GearCaseHost
{
    private const uint PoolHeader = 0x800c3d0c, PoseTable = 0x801b0000, Program = 0x80190000, Skeleton = 0x80181000;
    private uint _poolBase;
    private readonly Dictionary<uint, byte[]> _poses = new();
    private readonly Dictionary<byte[], uint> _poseAddress = new(ReferenceEqualityComparer.Instance);

    private byte[] PoseAt(uint address)
    {
        if (_poses.TryGetValue(address, out var pose)) return pose;
        var block = Block("memory", address, 0x18, out int offset) ?? throw new GearProgramException($"case: no pose at {address:x8}");
        pose = block[offset..]; _poses[address] = pose; _poseAddress[pose] = address; return pose;
    }

    public byte[] Pose(GearController controller, int pose, out bool held)
    {
        held = false;
        if (pose >= 0x40) throw new GearProgramException($"case: pose {pose:x2} is not from the rig's table");
        var table = Block("memory", PoseTable + 4 + (uint)pose * 4, 4, out int at) ?? throw new GearProgramException($"case: pose table has no entry {pose}");
        return PoseAt(BinaryPrimitives.ReadUInt32LittleEndian(table.AsSpan(at)));
    }

    partial void PrepareTracks(GearController controller, Xeno.Battle.GearVm vm)
    {
        var header = Block("memory", PoolHeader, 8, out int h);
        if (header == null) return;
        _poolBase = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(h));
        int count = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(h + 6));
        var pool = new GearTrackPool(count) { Hint = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(h + 4)) };
        var records = Block("memory", _poolBase, count * GearTrack.RecordSize, out int p)!;
        foreach (var t in pool.Tracks) Array.Copy(records, p + t.Index * GearTrack.RecordSize, t.Record, 0, GearTrack.RecordSize);
        vm.TrackPool = pool;
        var s = controller.Skeleton; var raw = Convert.FromHexString(Item.GetProperty("skel").GetString()!);
        for (int r = 0; r < s.Count; r++)
        {
            uint parent = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(r * GearSkeleton.RecordSize));
            s.Parents[r] = parent == 0 ? -1 : (int)((parent - Skeleton) / GearSkeleton.RecordSize);
            for (int channel = 0; channel < 3; channel++)
            {
                uint pointer = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(r * GearSkeleton.RecordSize + 0x70 + channel * 4));
                s.Tracks[r, channel] = pointer == 0 ? null : pool.Tracks[(pointer - _poolBase) / GearTrack.RecordSize];
            }
        }
    }

    partial void CompareTracks(GearController controller, Xeno.Battle.GearVm vm, List<string> differences)
    {
        if (_poolBase == 0) return;
        // The sub-timeline of a pose event list: +a0 / +a4 point into the pose.
        if (controller.TimelineData is { } list && _poseAddress.TryGetValue(list, out uint address))
        {
            controller.CallReturn = (int)(address + controller.CallReturn - Program);
            BinaryPrimitives.WriteUInt32LittleEndian(controller.Record.AsSpan(0xa4), (uint)(address + controller.TimelineStart));
        }
        var pool = vm.TrackPool;
        var expected = Block("recorded", _poolBase, pool.Tracks.Length * GearTrack.RecordSize, out int p)!;
        foreach (var t in pool.Tracks)
        {
            var mine = (byte[])t.Record.Clone();
            if (t.Data.Length > 0 && t.Kind < 3 && _poseAddress.TryGetValue(t.Data, out uint pose))
            {
                BinaryPrimitives.WriteUInt32LittleEndian(mine.AsSpan(4), (uint)(pose + t.DataStart));
                BinaryPrimitives.WriteUInt32LittleEndian(mine.AsSpan(8), (uint)(pose + t.DataCursor));
            }
            for (int b = 0; b < GearTrack.RecordSize; b++)
                if (mine[b] != expected[p + t.Index * GearTrack.RecordSize + b]) { differences.Add($"track {t.Index}+{b:x2} {mine[b]:x2}!={expected[p + t.Index * GearTrack.RecordSize + b]:x2}"); break; }
        }
        var header = Block("recorded", PoolHeader, 8, out int h)!;
        int hint = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(h + 4));
        if (hint != pool.Hint) differences.Add($"pool hint {pool.Hint}!={hint}");
        var s = controller.Skeleton;
        var raw = Block("recorded", Skeleton, s.Count * GearSkeleton.RecordSize, out int k)!;
        for (int r = 0; r < s.Count; r++)
            for (int channel = 0; channel < 3; channel++)
            {
                uint want = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(k + r * GearSkeleton.RecordSize + 0x70 + channel * 4));
                uint have = s.Tracks[r, channel] is { } t ? _poolBase + (uint)(t.Index * GearTrack.RecordSize) : 0;
                if (want != have) differences.Add($"r{r} channel {channel} track {have:x8}!={want:x8}");
            }
    }
}
