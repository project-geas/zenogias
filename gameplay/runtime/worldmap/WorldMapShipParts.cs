// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Xeno.Battling;

namespace Xeno;

/// <summary>
/// Task slot 8 (init 800906e0, update 800907f4, battle-return resume 800907c4): the spin of the Yggdrasil's landmark instances 2
/// and 3, which hang from instance 0 (800848b4(0, 2), (0, 3)). The Yggdrasil task's message 9 (8008e7d4, the last rider aboard)
/// spins them up, message 0xa (8008f8f8 the disembark's end, 8008f76c the landing's) down. Words: +0x20 state, +4 message,
/// +0x50 / +0x54 the two angles (instance 2 turns by +0x50, instance 3 by +0x54 the other way), +0x58 / +0x5c their speeds.
/// </summary>
public sealed class WorldMapShipParts
{
    public int State { get; private set; }
    public int Message { get; private set; }
    public int AngleTwo { get; private set; }
    public int AngleThree { get; private set; } = 0x40;
    public int SpeedTwo { get; private set; }
    public int SpeedThree { get; private set; }
    /// <summary>Whether an update has written the instances' matrices since the set-up placed them (80084580: the placement's
    /// RotMatrixYXZ); the init 800906e0 and the battle-return resume 800907c4 only hang the instances from instance 0.</summary>
    public bool Turned { get; private set; }
    /// <summary>Whether instances 2 and 3 hang from instance 0 (+0x50, 800848b4 in the init and the resume); the set-up's
    /// placement 80084580 clears it.</summary>
    public bool Hung { get; private set; } = true;

    private static bool _verified;

    /// <summary>800906e0: travel modes 4..7 start spinning at full speed (state 3, speeds 0x80); 1..3 stand (state 0).</summary>
    public WorldMapShipParts(WorldMapProgram program, int travelMode)
    {
        Expect(program);
        if (travelMode is >= 4 and < 8) { State = 3; SpeedTwo = SpeedThree = 0x80; }
    }

    private static void Expect(WorldMapProgram program)
    {
        if (_verified) return;
        program.Expect("Yggdrasil parts task",
            (0x80090778, 0x2402_0040), (0x80090798, 0x2402_0003), (0x800907a0, 0x2402_0080), (0x80090828, 0x2402_0009), (0x8009083c, 0x2402_000a),
            (0x800908a0, 0x2442_0004), (0x800908a8, 0x2842_0011), (0x800908cc, 0x2842_0080), (0x80090928, 0x2442_fffc), (0x80090930, 0x2842_0070),
            (0x800909a4, 0x0044_1021), (0x800909a8, 0x0065_1823), (0x80072804, 0x3c04_8009), (0x80072808, 0x2484_07c4), (0x80072810, 0x2405_0008));
        _verified = true;
    }

    /// <summary>80097770 to slot 8: taken only while none is pending.</summary>
    public bool Send(int message) { if (Message != 0) return false; Message = message; return true; }

    /// <summary>800907c4 (registered at 80072804 on the return from a battle): the instances hang from instance 0 again; the
    /// words stay.</summary>
    public void Resume() => Hung = true;

    /// <summary>The set-up on the return from a battle placed the landmark instances again (8007244c, 80084580): placement
    /// matrices, no parent, until the resume and the next update.</summary>
    public void Placed() { Turned = false; Hung = false; }

    /// <summary>800907f4.</summary>
    public void Frame()
    {
        if (Message == 9) { Message = 0; State = 1; }
        else if (Message == 0xa) { Message = 0; State = 2; }
        switch (State)
        {
            case 0: SpeedTwo = SpeedThree = 0; break;
            case 1:
                SpeedTwo += 4;
                if (SpeedTwo >= 0x11) SpeedThree += 4;
                if (SpeedTwo >= 0x80) SpeedTwo = 0x80;
                if (SpeedThree >= 0x80) SpeedThree = 0x80;
                if (SpeedTwo >= 0x80 && SpeedThree >= 0x80) State = 3;
                break;
            case 2:
                SpeedTwo -= 4;
                if (SpeedTwo < 0x70) SpeedThree -= 4;
                if (SpeedTwo < 0) SpeedTwo = 0;
                if (SpeedThree < 0) SpeedThree = 0;
                if (SpeedTwo == 0 && SpeedThree == 0) State = 0;
                break;
        }
        AngleTwo = unchecked(AngleTwo + SpeedTwo); AngleThree = unchecked(AngleThree - SpeedThree);
        Turned = true;
    }

    /// <summary>Landmark instance <paramref name="instance"/> (2 or 3) as the draw reads it: its matrix +0x20 (800909b4..800909f8:
    /// RotMatrix 8004abbc of (0, +0x50 / +0x54 as a halfword, the instance's +0x1c), else the placement's RotMatrixYXZ) and its
    /// place as the draw's chain loop takes it, (x, y, -(+0x10)) with +0x10 the negated placement z (800846bc..800846c8).</summary>
    public void Local(WorldMapPackage map, int instance, out BattlingMatrix local)
    {
        if (instance is not (2 or 3)) throw new ArgumentOutOfRangeException(nameof(instance), instance, "Slot 8 turns landmark instances 2 and 3.");
        var p = map.Placements[instance];
        local = default;
        if (Turned)
        {
            var m = Xeno.Battle.BattleCamera.RotMatrix(0, (short)(instance == 2 ? AngleTwo : AngleThree), (short)p.RotationZ);
            local.M00 = m.M11; local.M01 = m.M12; local.M02 = m.M13; local.M10 = m.M21; local.M11 = m.M22; local.M12 = m.M23; local.M20 = m.M31; local.M21 = m.M32; local.M22 = m.M33;
        }
        else BattlingMath.RotMatrixYXZ((short)p.RotationX, (short)p.RotationY, (short)p.RotationZ, ref local);
        local.Tx = p.X; local.Ty = p.Y; local.Tz = p.Z;
    }

    /// <summary>Instance 0 as the Yggdrasil task leaves it for the draw: the matrix RotMatrixYXZ(-(+0x70 &gt;&gt; 12), +0x48, 8009bd3c)
    /// (8008ed48..8008ed78, 8008f17c..8008f1a8, 8008e614..8008e640) and the place +0x28..+0x30 &gt;&gt; 12 (80090620..80090660), whose
    /// z the draw negates (80084a68).</summary>
    public static BattlingMatrix Hull(int pitch, int heading, int roll, int x, int y, int z)
    {
        var hull = new BattlingMatrix();
        BattlingMath.RotMatrixYXZ((short)-(pitch >> 12), (short)heading, (short)roll, ref hull);
        hull.Tx = x >> 12; hull.Ty = y >> 12; hull.Tz = -(z >> 12);
        return hull;
    }

    /// <summary>The matrix the landmark draw 800848f4 draws instance 2 or 3 with: its chain loop (800849ac..80084bac) composes
    /// the instance with the one it hangs from (800848b4: instance 0; none: its own matrix and place) as CompMatrix does, the parent's rotation times the
    /// instance's (MVMVA per column, IR) and the parent's rotation applied to the low halves of the instance's place plus the
    /// parent's place (MVMVA with TR).</summary>
    public void Drawn(WorldMapPackage map, int instance, in BattlingMatrix hull, out BattlingMatrix drawn)
    {
        Local(map, instance, out var local);
        if (Hung) BattlingMath.Compose(hull, local, out drawn); else drawn = local;
    }
}
