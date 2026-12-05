// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Xeno.Battling;

namespace Xeno.Battle;

/// <summary>
/// The camera tracks a Gear program drives (Gear opcodes 65..6a; battle overlay 800b0164 / 800b00f4 / 800b026c): nine
/// records of the Gear track pool 800c3d0c held at 800c3bac[9]. Tracks 0..6 move the camera parameters, 7 the drawn target
/// (800d335c), 8 the drawn eye (800d3354), each from its start (+04..+08) towards its goal over +12 updates. While
/// <see cref="TracksRunning"/> (800c3df8) the Gear frame (800a9a50) runs <see cref="UpdateTracks"/> after the controllers,
/// and the camera stays in mode 4 (no smoothing), so the view is LookAt(eye, target) of what the tracks wrote.
/// <list type="bullet">
/// <item>Parameters (<see cref="TrackValues"/>, by track): 0 eye yaw 800c3b90, 1 target yaw 800c3ba0, 2 eye pitch
/// 800c3b94, 3 eye distance 800c3b98, 4 target distance 800c3ba4, 5 target lift 800c3ba8, 6 eye lift 800c3b9c (jump table
/// 8007079c).</item>
/// <item>Track record: +00 in use, +02 kind (bit 0: approach instead of linear; low nibble below 2: the goal follows Gears),
/// +03 the id 69 waits for, +04..+08 start, +0a..+0e goal (or: slot, height, second slot), +10 elapsed, +12 updates.</item>
/// </list>
/// </summary>
public sealed partial class BattleCamera
{
    public const int CameraTracks = 9, TargetTrack = 7, EyeTrack = 8;
    /// <summary>800c3bac[9]: the camera's track records (null = none).</summary>
    public readonly GearTrack?[] Tracks = new GearTrack?[CameraTracks];
    /// <summary>800c3b90.. by track (see the class summary).</summary>
    public readonly short[] TrackValues = new short[7];
    /// <summary>800c3df8: the camera tracks run each Gear frame.</summary>
    public bool TracksRunning;
    /// <summary>800c3b84: the track id 69 waits for (ffh = none); 800c3b88: bit 0 a track of that id still runs this update,
    /// bit 1 one ended; 800c3b8c: 6a's cut (eye and target start at their goals on the next update).</summary>
    public int TrackWait = 0xff, TrackState, TrackCut;
    /// <summary>800c3542 / 800c3544 / 800c3546: the eye's ground probe (800b0b14): the last triangle, height and draw
    /// buffer it was looked up in (initial values from the battle overlay's data: -1, 7d00h, -1).</summary>
    public short GroundHint = -1, GroundHeight = 0x7d00, GroundBuffer = -1;

    private static readonly uint[] ValueAddresses = [0x800c3b90, 0x800c3ba0, 0x800c3b94, 0x800c3b98, 0x800c3ba4, 0x800c3ba8, 0x800c3b9c];
    /// <summary>The address of parameter track <paramref name="track"/> (for errors and reports).</summary>
    public static uint ValueAddress(int track) => ValueAddresses[track];

    /// <summary>800b0164: unless locked (800c37c8), track <paramref name="index"/> (taken from the pool when it has none; nothing
    /// when the pool has none free) gets kind, id, start, goal and its update count; elapsed 0.</summary>
    public void SetTrack(GearTrackPool pool, int index, int kind, int id, int startX, int startY, int startZ, int goalX, int goalY, int goalZ, int updates)
    {
        if (Locked) return;
        if ((uint)index >= CameraTracks) throw new GearProgramException($"Camera track {index} (800b0164): the table 800c3bac holds nine.");
        var t = Tracks[index] ??= pool.Allocate();
        if (t == null) return;
        t.Set8(0, 1); t.Set8(1, 0); t.Set8(2, kind); t.Set8(3, id);
        t.Set16(4, startX); t.Set16(6, startY); t.Set16(8, startZ); t.Set16(0xa, goalX); t.Set16(0xc, goalY); t.Set16(0xe, goalZ);
        t.Set16(0x10, 0); t.Set16(0x12, updates);
    }

    /// <summary>800b00f4: every camera track returns to the pool (800a23e8) and the table clears (800b00d0).</summary>
    public void ReleaseTracks(GearTrackPool pool)
    {
        for (int index = 0; index < CameraTracks; index++) if (Tracks[index] is { } t) pool.Free(t);
        Array.Clear(Tracks);
    }

    /// <summary>Gear opcode 68 (800adbf4): the tracks are released, the camera enters mode 4 unless locked (800bcaa4), the
    /// tracks run (800c3df8 = 1, wait id ffh), both yaws are <paramref name="heading"/> (ratan2 of the drawn target - eye in
    /// x/z, 12 bits), the other parameters and the cut 0.</summary>
    public void StartTracks(GearTrackPool pool, int heading)
    {
        ReleaseTracks(pool);
        if (!Locked) SetMode(4);
        TracksRunning = true; TrackWait = 0xff;
        Array.Clear(TrackValues);
        TrackValues[0] = TrackValues[1] = (short)(heading & 0xfff);
        TrackCut = 0;
    }

    /// <summary>Gear opcode 0f (800ab58c): mode 1 unless locked (800bcad0), the tracks released (800b00f4), 800c3df8 = 0.</summary>
    public void EndTracks(GearTrackPool pool)
    {
        if (!Locked) SetMode(1);
        ReleaseTracks(pool);
        TracksRunning = false;
    }

    /// <summary>
    /// 800b026c(pool, updates, 0, buffer): <paramref name="updates"/> times every track in order 0..8. A track's goal is its
    /// literal +0a..+0e, or (kind below 2) the root of slot +0a's Gear (its home 800c3eb0 without one) raised by +0c, halfway
    /// to slot +0e's when that is set. The target (7) lies at the target distance and yaw from it, lowered by the target lift;
    /// the eye (8) at the eye distance along yaw and pitch, lowered by the eye lift, pushed out of the Gears (800b0ff4) and
    /// never below the ground ahead of the drawn eye (800b0b14). Linear tracks (bit 0 clear) reach start + (goal - start) ·
    /// (elapsed + 1) / updates; approach tracks move their start by (goal - start) / updates until that step is zero. A
    /// parameter track ends after its updates (bit 1 of 800c3b88 when its id is awaited), eye and target hold their last.
    /// The cut (6a) is cleared at the end.
    /// </summary>
    public void UpdateTracks(GearTrackPool pool, int updates, int buffer, IGearHost stage, BattleTerrain terrain)
    {
        TrackState = 0;
        for (int pass = 0; pass < updates; pass++)
            for (int index = 0; index < CameraTracks; index++)
            {
                var t = Tracks[index]; if (t == null) continue;
                int kind = t.U8(2);
                int x, y, z;
                if ((kind & 0xf) < 2)
                {
                    int slot = t.S16(0xa);
                    if (stage.Gear(slot) is { } gear) { var s = gear.Skeleton; x = s.U16(0, GearSkeleton.Translation); y = s.U16(0, GearSkeleton.Translation + 4) - t.U16(0xc); z = s.U16(0, GearSkeleton.Translation + 8); }
                    else { var home = stage.Home(slot); x = home.X & 0xffff; y = (home.Y & 0xffff) - t.U16(0xc); z = home.Z & 0xffff; }
                    int second = t.S16(0xe);
                    if (second >= 0)
                    {
                        int ox, oy, oz;
                        if (stage.Gear(second) is { } other) { var s = other.Skeleton; ox = s.S32(0, GearSkeleton.Translation); oy = s.S32(0, GearSkeleton.Translation + 4); oz = s.S32(0, GearSkeleton.Translation + 8); }
                        else { var home = stage.Home(second); ox = home.X & 0xffff; oy = home.Y & 0xffff; oz = home.Z & 0xffff; }
                        x = Half((short)x + ox); y = Half((short)y + oy - t.S16(0xc)); z = Half((short)z + oz);
                    }
                }
                else { x = t.U16(0xa); y = t.U16(0xc); z = t.U16(0xe); }
                if (index == TargetTrack)
                {
                    y -= (ushort)TrackValues[5];
                    x += PsxMath.Round12(-TrackValues[4] * BattlingMath.Sin(TrackValues[1]));
                    z += PsxMath.Round12(-TrackValues[4] * BattlingMath.Cos(TrackValues[1]));
                }
                if (index == EyeTrack)
                {
                    int rise = PsxMath.Round12(TrackValues[3] * BattlingMath.Sin(TrackValues[2]));
                    int reach = -PsxMath.Round12(TrackValues[3] * BattlingMath.Cos(TrackValues[2]));
                    x += PsxMath.Round12(reach * BattlingMath.Sin(TrackValues[0]));
                    int lifted = y + (-rise - (ushort)TrackValues[6]);
                    y = lifted;
                    z += PsxMath.Round12(reach * BattlingMath.Cos(TrackValues[0]));
                    var point = new BattlePoint((short)x, (short)y, (short)z);
                    if (PushOut(ref point, stage)) { x = (ushort)point.X; z = (ushort)point.Z; }
                    int ground = GroundAhead(buffer, stage, terrain);
                    if ((short)ground < (short)lifted) y = ground;
                }
                if (TrackCut != 0 && index >= TargetTrack) { t.Set16(4, x); t.Set16(6, y); t.Set16(8, z); }
                int ticks = t.S16(0x12);
                if (ticks == 0) throw new GearProgramException($"Camera track {index} has 0 updates (800b026c divides by +12).");
                int nx, ny, nz;
                if ((kind & 1) == 0)
                {
                    int elapsed = (short)(t.U16(0x10) + 1);
                    nx = t.S16(4) + unchecked(((short)x - t.S16(4)) * elapsed) / ticks;
                    ny = t.S16(6) + unchecked(((short)y - t.S16(6)) * elapsed) / ticks;
                    nz = t.S16(8) + unchecked(((short)z - t.S16(8)) * elapsed) / ticks;
                }
                else
                {
                    int dx = ((short)x - t.S16(4)) / ticks, dy = ((short)y - t.S16(6)) / ticks, dz = ((short)z - t.S16(8)) / ticks;
                    nx = t.S16(4); ny = t.S16(6); nz = t.S16(8);
                    if ((short)dx != 0 || (short)dy != 0 || (short)dz != 0) { nx += dx; ny += dy; nz += dz; t.Set16(0x10, 0); }
                    else t.Set16(0x10, ticks);
                    t.Set16(4, nx); t.Set16(6, ny); t.Set16(8, nz);
                }
                t.Set16(0x10, t.U16(0x10) + 1);
                if (t.S16(0x10) < t.S16(0x12)) { if (t.U8(3) == TrackWait) TrackState |= 1; }
                else if (index >= TargetTrack) t.Set16(0x10, ticks - 1);
                else
                {
                    if (t.U8(3) == TrackWait) TrackState |= 2;
                    pool.Free(t); Tracks[index] = null;
                }
                if (index < TargetTrack) TrackValues[index] = (short)nx;
                else if (index == TargetTrack) Target = new((short)nx, (short)ny, (short)nz);
                else Eye = new((short)nx, (short)ny, (short)nz);
            }
        TrackCut = 0;
    }

    private static int Half(int value) => (short)PsxMath.Half(value);

    /// <summary>800b0ff4(drawn target, point) -> 800b0d70: the x/z direction from the point to the target (512 long);
    /// among the Gears (slots 0..10, +34 set) whose top (root y - height 800aa600) lies above the point, the widest whose
    /// circle (radius 800aa650 + 80h about its root moved back by a sixth of the direction) holds the point pushes it out to
    /// that circle. Returns whether one did.</summary>
    private bool PushOut(ref BattlePoint point, IGearHost stage)
    {
        int dx = (short)(Target.X - point.X), dz = (short)(Target.Z - point.Z);
        int distance = BattlingMath.SquareRoot0(unchecked(dx * dx + dz * dz)) + 1;
        short dirX = (short)((dx << 9) / distance), dirZ = (short)((dz << 9) / distance);
        int best = -1; short bestReach = 0; int bestX = 0, bestZ = 0;
        for (int slot = 0; slot < 11; slot++)
        {
            var gear = stage.Gear(slot);
            short reach = (short)((gear?.Radius() ?? 0) + 0x80);
            if (gear == null || gear.U8(0x34) == 0) continue;
            var s = gear.Skeleton;
            if (!(s.S32(0, GearSkeleton.Translation + 4) - gear.Height() < point.Y)) continue;
            if (best >= 0 && !(bestReach < reach)) continue;
            int cx = s.U16(0, GearSkeleton.Translation) - dirX / 6, cz = s.U16(0, GearSkeleton.Translation + 8) - dirZ / 6;
            int ox = (short)(point.X - cx), oz = (short)(point.Z - cz);
            int d = BattlingMath.SquareRoot0(unchecked(ox * ox + oz * oz)) + 1;
            if (!(d < reach)) continue;
            best = slot; bestReach = reach;
            bestX = cx + ox * reach / d; bestZ = cz + oz * reach / d;
        }
        if (best < 0) return false;
        point = new((short)bestX, point.Y, (short)bestZ);
        return true;
    }

    /// <summary>800b0b14(buffer): the point 512 ahead of the drawn eye towards the drawn target (y difference quartered); once
    /// per draw buffer and inside the arena's rectangle (configuration +34c..+352: x between +34e and +34c, z between +350
    /// and +352) its ground is looked up from the last triangle (800a5914 depth 5, else 800a579c) and kept; otherwise the
    /// kept height.</summary>
    private int GroundAhead(int buffer, IGearHost stage, BattleTerrain terrain)
    {
        int dx = (short)(Target.X - Eye.X), dyRaw = Target.Y - Eye.Y, dz = (short)(Target.Z - Eye.Z);
        int dy = (dyRaw < 0 ? dyRaw + 3 : dyRaw) >> 2;
        int distance = BattlingMath.SquareRoot0(unchecked(dx * dx + dy * dy + dz * dz)) + 1;
        short px = (short)(Eye.X + (dx << 9) / distance), py = (short)(Eye.Y + (dy << 9) / distance), pz = (short)(Eye.Z + (dz << 9) / distance);
        bool inside = (short)stage.ArenaWord(0x34e) < px && px < (short)stage.ArenaWord(0x34c) && (short)stage.ArenaWord(0x350) < pz && pz < (short)stage.ArenaWord(0x352);
        if (!inside || (short)buffer == GroundBuffer) return GroundHeight;
        GroundBuffer = (short)buffer;
        int triangle = terrain.Find(px, pz, GroundHint, 5);
        if (triangle < 0) triangle = terrain.Scan(px, pz);
        if (triangle < 0) return GroundHeight;
        GroundHint = (short)triangle;
        GroundHeight = (short)terrain.PlaneHeight(triangle, px, py, pz);
        return GroundHeight;
    }
}
