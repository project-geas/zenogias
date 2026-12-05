// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Xeno.Battling;
using Xeno.Field;

namespace Xeno.Battle;

/// <summary>A point in battle world units (s16 words, y down), as the camera registers keep them.</summary>
public record struct BattlePoint(short X, short Y, short Z);

/// <summary>What the camera reads of one combatant slot: the battle record bytes +7 (hidden) and +8 (mounted) of
/// 800c3eb0 + 0x1c*slot, and the slot's drawing in the sprite table 800ccb3c (null: no drawing): its position words
/// +0/+4/+8 (16.16 fixed) and its height +0x36.</summary>
public record struct BattleCameraSubject(bool Drawn, bool Hidden, bool Mounted, int X, int Y, int Z, short Height)
{
    public readonly short WholeX => (short)(X >> 16);
    public readonly short WholeY => (short)(Y >> 16);
    public readonly short WholeZ => (short)(Z >> 16);
}

/// <summary>
/// The battle camera (battle overlay 800bb7f8..800bcaf8), the one owner of the battle view. Registers:
/// rate 800c3674, mask 800c3678, smoothing 800c3cbc, mode 800c3cc0, restore mode 800c367c, lock 800c37c8, the Gear
/// height switch 800c3688, the framing angles 800c3740 (pitch 0xc0), the framing distance 800c3cdc, the goals
/// 800d30a0 (eye) / 800d30a8 (target), the drawn eye 800d3354 and target 800d335c, the view angles and range
/// 800d30b0/800d30b2/800d30b8, the effect controllers' positions 8006f99c (eye) / 8006f9ac (target), the orbit
/// distance 800c3738 and angle 800c373c. The view each frame is LookAt(eye, target, up 800c3730 = (0, 0x1000, 0))
/// (800bb9d4 → 800bb844). Every routine works in the retail integer arithmetic, GTE steps included.
/// </summary>
public sealed partial class BattleCamera
{
    /// <summary>SetGeomScreen at the battle's start (8001be2c: 0x200; the battle's draw context keeps it) and the battle draw
    /// context's SetGeomOffset (800b8288: 0xa0, 0xa4).</summary>
    public const int ScreenDistance = 0x200, OffsetX = 0xa0, OffsetY = 0xa4;
    /// <summary>The framing's screen centre (800bc804 / 800bc81c: 0xa0, 0xa4).</summary>
    public const int FrameCentreX = 0xa0, FrameCentreY = 0xa4;
    /// <summary>800bc924: framings within this screen radius keep the base distance.</summary>
    public const int FrameRadius = 0x78;
    public static readonly BattlePoint Up = new(0, 0x1000, 0);

    /// <summary>The GTE's geometry offset (OFX, OFY): the draw context's 800b8288 (0xa0, 0xa4) unless an effect's sub 31
    /// (800b45dc: SetGeomOffset 0xa0, 0x70) or sub 32 (800b45f0: 0xa0, 0xa4) changed it. Projections (the framing radius
    /// 800bc7d4, bc case 17h) and the drawn view read it.</summary>
    public int GeomOffsetX = OffsetX, GeomOffsetY = OffsetY;
    public int Rate = 0x200, Mask = -1, Smoothing = 1, Mode, RestoreMode;
    public bool Locked, GearHeightsOff;
    public short Pitch = 0xc0, Yaw, Roll;
    public int Distance;
    /// <summary>80059454: the last framing distance, low 16 bits (800bc43c).</summary>
    public short SharedDistance;
    public BattlePoint EyeGoal, TargetGoal, Eye, Target;
    public short ViewPitch, ViewYaw;
    public int ViewRange;
    /// <summary>8006f99c / 8006f9ac: positions (16.16) the eye and target controller effects publish each frame (800bc018).</summary>
    public (int X, int Y, int Z) EyeController, TargetController;
    public int OrbitDistance = 0x200;
    public short OrbitAngle = 0xc0;

    /// <summary>800b81fc..800b8260 then 800bb7f8: goal and drawn eye from the arena configuration +0x482, target from +0x47c;
    /// rate 0x200, mask -1, smoothing on, mode 0.</summary>
    public void Start(BattlePoint eye, BattlePoint target)
    {
        EyeGoal = Eye = eye; TargetGoal = Target = target;
        Rate = 0x200; Mask = -1; Smoothing = 1; SetMode(0);
    }

    /// <summary>800bc2f0: mode 2 seeds the controller positions from the goals; mode 4 stops the smoothing (5); the other
    /// modes end the running eye and target controller effects (800bc398..800bc3e0, <see cref="EndController"/>).</summary>
    public void SetMode(int mode)
    {
        Mode = mode; Smoothing = 1;
        if (mode == 2)
        {
            EyeController = (EyeGoal.X << 16, EyeGoal.Y << 16, EyeGoal.Z << 16);
            TargetController = (TargetGoal.X << 16, TargetGoal.Y << 16, TargetGoal.Z << 16);
        }
        else if (mode == 4) Smoothing = 5;
        else RetireControllers();
    }

    /// <summary>800bc404(mask): unless locked, mode 1 framing the masked slots; then 80059454 = the framing distance.</summary>
    public void Frame(int mask, ReadOnlySpan<BattleCameraSubject> subjects)
    {
        if (!Locked) { SetMode(1); Fit(mask, subjects); }
        SharedDistance = (short)Distance;
    }

    /// <summary>
    /// 800bc460(mask): the goals that frame the masked, visible, drawn slots. Centre = the middle of their bounding box
    /// (16.16, &gt;&gt;17); a first eye at H*8 behind the centre along RotMatrix(800c3740) projects every subject (and a
    /// mounted one's top, y - height, unless 800c3688) and keeps the largest screen radius (×4, from (0xa0, 0xa4));
    /// within 0x78 the eye sits 2H back, beyond it 2H·radius/0x78. The mask is 16 bits; no subject leaves the goals.
    /// </summary>
    public void Fit(int mask, ReadOnlySpan<BattleCameraSubject> subjects)
    {
        Mask = mask;
        int bits = mask & 0xffff, count = 0, sumX = 0, sumY = 0, sumZ = 0;
        for (int slot = 0; slot < 11; slot++, bits = (bits & 0xffff) >> 1)
        {
            if ((bits & 1) == 0 || slot >= subjects.Length || subjects[slot].Hidden || !subjects[slot].Drawn) continue;
            var s = subjects[slot]; count++;
            unchecked { sumX += s.X >> 1; sumY += s.Y >> 1; sumZ += s.Z >> 1; }
        }
        if (count == 0) return;
        int minX = (sumX / count) << 1, minY = (sumY / count) << 1, minZ = (sumZ / count) << 1, maxX = minX, maxY = minY, maxZ = minZ;
        bits = mask & 0xffff;
        for (int slot = 0; slot < 11; slot++, bits = (bits & 0xffff) >> 1)
        {
            if ((bits & 1) == 0 || slot >= subjects.Length || subjects[slot].Hidden || !subjects[slot].Drawn) continue;
            var s = subjects[slot];
            if (maxX < s.X) maxX = s.X; if (s.X < minX) minX = s.X;
            if (maxZ < s.Z) maxZ = s.Z; if (s.Z < minZ) minZ = s.Z;
            if (maxY < s.Y) maxY = s.Y; if (s.Y < minY) minY = s.Y;
        }
        var centre = new BattlePoint((short)(unchecked(minX + maxX) >> 17), (short)(unchecked(minY + maxY) >> 17), (short)(unchecked(minZ + maxZ) >> 17));
        var rotation = RotMatrix(Pitch, Yaw, Roll);
        var back = Apply(rotation, 0, 0, (short)(ScreenDistance << 3));
        var eye = new BattlePoint((short)(centre.X - back.X), (short)(centre.Y + back.Y), (short)(centre.Z - back.Z));
        var view = LookAt(eye, centre, Up);
        int largest = 0;
        for (int slot = 0, b = mask & 0xffff; slot < 11; slot++, b = (b & 0xffff) >> 1)
        {
            if ((b & 1) == 0 || slot >= subjects.Length || subjects[slot].Hidden || !subjects[slot].Drawn) continue;
            var s = subjects[slot];
            largest = Math.Max(largest, Radius(view, s.WholeX, s.WholeY, s.WholeZ));
            if (s.Mounted && !GearHeightsOff) largest = Math.Max(largest, Radius(view, s.WholeX, (short)(s.WholeY - s.Height), s.WholeZ));
        }
        int radius = BattlingMath.SquareRoot0(largest), distance;
        if (radius < FrameRadius) distance = ScreenDistance << 1;
        else distance = unchecked(((radius << 14) / 120 << 1) * ScreenDistance) >> 14;
        Distance = distance;
        back = Apply(rotation, 0, 0, (short)distance);
        EyeGoal = new((short)(centre.X - back.X), (short)(centre.Y + back.Y), (short)(centre.Z - back.Z));
        TargetGoal = centre;
    }

    // 800bc7d4..800bc85c: RotTransPers, then ((sx - a0) * 4)^2 + ((sy - a4) * 4)^2 with 14-bit wrap of each offset.
    private int Radius(in GteMatrix view, short x, short y, short z)
    {
        var (sx, sy) = FieldProjection.RotTransPers(view, (x, y, z), ScreenDistance, GeomOffsetX, GeomOffsetY);
        int dx = (short)((sx - FrameCentreX) << 18 >> 16), dy = (short)((sy - FrameCentreY) << 18 >> 16);
        return unchecked(dx * dx + dy * dy);
    }

    /// <summary>800bbab8, once per drawn frame (800be848 / 800be8ec): mode 1 re-frames the stored mask, mode 2 takes the
    /// controllers' whole positions as goals, mode 3 orbits <paramref name="orbit"/> (800d39ec) at 800c3738 / 800c373c;
    /// with smoothing on (1) the drawn eye and target move by GPF(rate, goal - drawn) (s16 differences, &gt;&gt;12), landing on
    /// the goal when the step is zero; then the view angles and range.</summary>
    public void Update(ReadOnlySpan<BattleCameraSubject> subjects, BattleCameraSubject orbit = default, BattlingArctangent? arctangent = null)
    {
        switch (Mode)
        {
            case 1: Fit(Mask, subjects); break;
            case 2:
                EyeGoal = new((short)(EyeController.X >> 16), (short)(EyeController.Y >> 16), (short)(EyeController.Z >> 16));
                TargetGoal = new((short)(TargetController.X >> 16), (short)(TargetController.Y >> 16), (short)(TargetController.Z >> 16));
                break;
            case 3:
            {
                var p = new BattlePoint(orbit.WholeX, orbit.WholeY, orbit.WholeZ);
                int back = PsxMath.Round12(BattlingMath.Cos(OrbitAngle) * OrbitDistance), lift = PsxMath.Round12(BattlingMath.Sin(OrbitAngle) * OrbitDistance);
                EyeGoal = new(p.X, (short)(p.Y - lift), (short)(p.Z - back)); TargetGoal = p;
                break;
            }
        }
        if (Smoothing == 1) { Eye = Approach(Eye, EyeGoal, Rate); Target = Approach(Target, TargetGoal, Rate); }
        int dx = Target.X - Eye.X, dy = Target.Y - Eye.Y, dz = Target.Z - Eye.Z;
        int sx = (short)dx * (short)dx, sy = (short)dy * (short)dy, sz = (short)dz * (short)dz;
        int flat = BattlingMath.SquareRoot0(unchecked(sx + sz));
        ViewRange = BattlingMath.SquareRoot0(unchecked(sx + sy + sz));
        if (arctangent != null) { ViewYaw = (short)-arctangent.Atan2(dz, dx); ViewPitch = (short)-arctangent.Atan2(dy, flat); }
    }

    // 800bbc68..800bbd44: GPF sf=1 on the s16 differences; a zero step lands on the goal.
    private static BattlePoint Approach(BattlePoint current, BattlePoint goal, int rate)
    {
        int Step(int difference) => Math.Clamp((int)((long)(short)rate * (short)difference >> 12), -0x8000, 0x7fff);
        int x = Step(goal.X - current.X), y = Step(goal.Y - current.Y), z = Step(goal.Z - current.Z);
        if ((x | y | z) == 0) return goal;
        return new((short)(current.X + x), (short)(current.Y + y), (short)(current.Z + z));
    }

    /// <summary>800bb9d4 → 800bb844: the frame's view, LookAt(drawn eye, drawn target, up).</summary>
    public GteMatrix View() => LookAt(Eye, Target, Up);

    /// <summary>800bb844(matrix, eye, target, up): f = VectorNormal(target - eye), r = VectorNormal(up × f), u = VectorNormal(f × r)
    /// (OuterProduct12 8004a480), rows r, u, f; translation = -ApplyMatrix(R, eye) (80049cec).</summary>
    public static GteMatrix LookAt(BattlePoint eye, BattlePoint target, BattlePoint up)
    {
        var f = Normal(target.X - eye.X, target.Y - eye.Y, target.Z - eye.Z);
        var side = Cross(up.X, up.Y, up.Z, f.X, f.Y, f.Z);
        var r = Normal(side.X, side.Y, side.Z);
        var upward = Cross(f.X, f.Y, f.Z, r.X, r.Y, r.Z);
        var u = Normal(upward.X, upward.Y, upward.Z);
        var rotation = new GteMatrix(r.X, r.Y, r.Z, u.X, u.Y, u.Z, f.X, f.Y, f.Z, 0, 0, 0);
        var t = Apply(rotation, eye.X, eye.Y, eye.Z);
        return rotation with { TX = -t.X, TY = -t.Y, TZ = -t.Z };
    }

    private static (short X, short Y, short Z) Normal(int x, int y, int z)
    {
        BattlingMath.Normalize(x, y, z, out var normal);
        return (normal.X, normal.Y, normal.Z);
    }

    // OP sf=1 with the first vector on the rotation diagonal (low 16 bits) and the second in IR (s16): MAC (s32).
    private static (int X, int Y, int Z) Cross(int ax, int ay, int az, int bx, int by, int bz)
    {
        long a1 = (short)ax, a2 = (short)ay, a3 = (short)az, b1 = (short)bx, b2 = (short)by, b3 = (short)bz;
        return ((int)((a2 * b3 - a3 * b2) >> 12), (int)((a3 * b1 - a1 * b3) >> 12), (int)((a1 * b2 - a2 * b1) >> 12));
    }

    /// <summary>ApplyMatrix 80049cec: MVMVA sf=1 of the rotation on an s16 vector, MAC words.</summary>
    public static (int X, int Y, int Z) Apply(GteMatrix m, short x, short y, short z)
    {
        int Row(int row) => (int)(((long)m[row, 0] * x + (long)m[row, 1] * y + (long)m[row, 2] * z) >> 12);
        return (Row(0), Row(1), Row(2));
    }

    /// <summary>RotMatrix 8004abbc (sine table 800523f0): rows (cy·cz, sx·sy·cz − sz·cx, cx·sy·cz + sx·sz),
    /// (sz·cy, sx·sy·sz + cx·cz, cx·sy·sz − sx·cz), (−sy, sx·cy, cx·cy), each product &gt;&gt;12 in the retail order.</summary>
    public static GteMatrix RotMatrix(int x, int y, int z)
    {
        int sx = BattlingMath.Sin(x), cx = BattlingMath.Cos(x), sy = BattlingMath.Sin(y), cy = BattlingMath.Cos(y), sz = BattlingMath.Sin(z), cz = BattlingMath.Cos(z);
        int sxsy = sx * sy >> 12, cxsy = sy * cx >> 12;
        return new((short)(cy * cz >> 12), (short)((sxsy * cz >> 12) - (sz * cx >> 12)), (short)((cxsy * cz >> 12) + (sx * sz >> 12)),
            (short)(sz * cy >> 12), (short)((sxsy * sz >> 12) + (cx * cz >> 12)), (short)((cxsy * sz >> 12) - (sx * cz >> 12)),
            (short)-sy, (short)(sx * cy >> 12), (short)(cx * cy >> 12), 0, 0, 0);
    }
}
