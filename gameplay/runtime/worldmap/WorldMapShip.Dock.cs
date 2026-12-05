// SPDX-License-Identifier: AGPL-3.0-only
using System;

namespace Xeno;

/// <summary>
/// The Yggdrasil task's dock (exit kind 2, states 0x20..0x22 and 0x40) and its surfacing on arrival mode 2 (states 0x24..0x26),
/// the two sequences that take the hull under the sea surface and out of it (8008e76c, table 80070a50). Units are retail.
/// <para>The dock (8008f2a4, circle in a shown dock record in state 3 or 4, 8008eeb4 / 8008f29c): state 0x20 with the goal +0x68 =
/// 0x30000 and the dust (group 2) at the hull with the angles the scratch pad 1f8000a0 holds (8008f2dc: not written this
/// frame). State 0x20 (8008f9d8) sinks 0x2000 a frame to the goal, then stops the dust (8008f9f4), hides landmark instances
/// 0..3 (8008fa10..8008fa1c), aims at (0x4b40, 0x1c00) (800941c4) and enters 0x21, which moves (8008bec8) at the goal's depth
/// until it is there, then 0x22, which ends in state 0x40 with the map loop's leave (8008faac: 8009d554 = 0, 8009d7cc = 0),
/// through the record 8009d7d8 the circle was pressed in (80071118..8007118c).</para>
/// <para>Arrival mode 2 (8008e474 -> state 0x24, 8008fac4): at 0x30000, hidden (instances 0..3), the hull aims at (0x4937,
/// 0x21e2) and moves there under the surface (0x25, 8008fbc8); there it shows instance 0, stands the goal +0x68 = the ground
/// + 0x18000 and starts the dust (group 2) at the goal with the scratch angles (8008fc38); state 0x26 (8008fc5c) rises 0x2000 a
/// frame to the goal, then stops the dust (8008fc78) and drives (state 3).</para>
/// </summary>
public sealed partial class WorldMapShip
{
    /// <summary>+0 of landmark instance 0 (the hull, [8009c620]): set, the draw skips it. The dock's sink (8008fa1c) and the
    /// mode-2 arrival (8008fb70) hide it; the surfacing shows it (8008fc4c).</summary>
    public bool HullHidden { get; private set; }
    /// <summary>The record 8009d7d8 the dock was entered from: the exit test's (group 2) or a moving object's (8008e078).</summary>
    public WorldMapExit? DockExit { get; private set; }
    /// <summary>State 0x22 ran (8008faac): the map loop leaves through <see cref="DockExit"/>.</summary>
    public bool Docked { get; private set; }
    private int _goal;

    /// <summary>1f8000a0..1f8000a5, the angles the ship's emitter starts read: written by the init (8008e424), the hull draws of
    /// states 3 and 4 (8008f190 / 8008f554), the flight (8008ed5c), the battle-return resume (8008e628), state 0x24 (8008fb84) and
    /// every emitter start with angles (-(+0x70 &gt;&gt; 12), +0x48, 8009bd3c). The dock's start (8008f2dc) and the surfacing's
    /// (8008fc38) read them without writing them. Between two ship frames the draw task overwrites them (800983a0,
    /// <see cref="DrawnAngles"/>) and the object tasks after it may write them again (<see cref="ObjectAngles"/>).</summary>
    private (short P, short H, short R)? _angles;

    private void Angles() => _angles = ((short)-(_pitch >> 12), (short)Heading, (short)Roll);

    /// <summary>The draw task's 800983a0 (80071b14) leaves 1f8000a0 = -((target x &gt;&gt; 12) &amp; 0x7ff) - 0x1000 + 5 * 0x800,
    /// 1f8000a2 = 0 (80098508) and 1f8000a4 = ((target z &gt;&gt; 12) &amp; 0x7ff) + 0x1000 - 5 * 0x800 (its 5 x 5 grid,
    /// 800984a0..800986d4) from the camera target 8009be28 / 8009be30; the draw routines after it (8009932c, 80073b04,
    /// 800737ec, 80086798, 800740b8 and their callees) store nothing at 1f8000a0..1f8000a5. Object tasks (slots 15..) run after
    /// it: the last one that wrote 1f8000a0 this frame (<paramref name="objects"/>, WorldMapSeaObjectSet.ScratchAngles) wins.</summary>
    public void DrawnAngles(int targetX, int targetZ, (short P, short H, short R)? objects)
    {
        ExpectDock(_map.Program);
        _angles = objects ?? ((short)(-((targetX >> 12) & 0x7ff) - 0x1000 + 5 * 0x800), 0, (short)(((targetZ >> 12) & 0x7ff) + 0x1000 - 5 * 0x800));
    }

    /// <summary>The object tasks' last write to 1f8000a0 this frame (they run after the draw task, slots 15..).</summary>
    public void ObjectAngles((short P, short H, short R) written) => _angles = written;

    /// <summary>Slot 8 after the ship every frame (800909b4..800909ec, on every path through 80090994): 1f8000a0 = (0, +0x50,
    /// landmark instance 2's +0x1c), the angles its RotMatrix 8004abbc turns instance 2 by.</summary>
    public void PartsAngles(int angleTwo, int instanceTwoZ) => _angles = (0, (short)angleTwo, (short)instanceTwoZ);

    /// <summary>Slot 10's 80096f18 (80091fc4 / 800920ac, after slot 8) ends with 1f8000a0 = (0, -0x1000, 0) (80097030..80097044).</summary>
    public void LookAngles(WorldMapProgram program)
    {
        program.Expect("view build", LookWords);
        _angles = (0, -0x1000, 0);
    }
    private static readonly (long Address, uint Code)[] LookWords = [(0x80097030, 0x2402f000), (0x80097034, 0xa6600000), (0x8009703c, 0xa42200a2), (0x80097044, 0xa42000a4)];

    /// <summary>80089160(2, the place (x, <paramref name="y"/>, z) &gt;&gt; 12, 1f8000a0 as it stands).</summary>
    private void StaleDust(int y, string site)
    {
        if (_angles is { } a) Calls.Add(new(WorldMapCutsceneRoutines.EmitterStart, [2, 1, (short)(X >> 12), (short)(y >> 12), (short)(Z >> 12), 0x1f8000a0, a.P, a.H, a.R]));
        else throw new InvalidOperationException($"{site}: the dust (group 2) reads the scratch angles 1f8000a0 before any routine wrote them.");
    }

    /// <summary>8008e474: arrival mode 2 starts the surfacing (state 0x24) instead of the init's state.</summary>
    public void Surface()
    {
        ExpectDock(_map.Program);
        State = 0x24;
    }

    /// <summary>8008f2a4..8008f2e4: the dock starts in the frame of the circle.</summary>
    private void BeginDock()
    {
        ExpectDock(_map.Program);
        DockExit = ObjectExit ?? _map.ExitGroups[2][Record];
        State = 0x20; _goal = 0x30000;
        StaleDust(Y, "8008f2dc");
    }

    /// <summary>Hands the ship to the camera's height model: <see cref="Lift"/> is the hull above the ground (y grows downward).</summary>
    private void Lifted() => Lift = Y - _map.GroundHeight(X, Z);

    /// <summary>States 0x20..0x26 and 0x40.</summary>
    private WorldMapShipEvent UnderFrame()
    {
        var ygg = _map.Yggdrasil ?? throw new InvalidOperationException("The installed map has no Yggdrasil rules.");
        var result = WorldMapShipEvent.None;
        switch (State)
        {
            case 0x20:
                Y = unchecked(Y + 0x2000);
                if (Y >= _goal)
                {
                    Y = _goal; Calls.Add(new(WorldMapCutsceneRoutines.EmitterStop, [2]));
                    HullHidden = true; PartsHidden = true; State = 0x21;
                    (Heading, _vx, _vz) = WorldMapYggdrasil.AimFrom(ygg, X, Z, 0x4b40, 0x1c00); _target = (0x4b40, 0x1c00);
                }
                break;
            case 0x21:
                {
                    int x = X, z = Z;
                    if (WorldMapYggdrasil.Step(ygg, _speed, _target.X, _target.Z, _vx, _vz, ref x, ref z) == 3) State = 0x22;
                    X = x; Z = z; Y = _goal;
                }
                break;
            case 0x22:
                // 8008faa4..8008fabc: state 0x40 and the map loop's leave.
                State = 0x40; Docked = true; result = WorldMapShipEvent.Docked;
                break;
            case 0x24:
                Y = 0x30000; State = 0x25;
                (Heading, _vx, _vz) = WorldMapYggdrasil.AimFrom(ygg, X, Z, 0x4937, 0x21e2); _target = (0x4937, 0x21e2);
                HullHidden = true; PartsHidden = true; Angles();
                break;
            case 0x25:
                {
                    int x = X, z = Z;
                    bool there = WorldMapYggdrasil.Step(ygg, _speed, _target.X, _target.Z, _vx, _vz, ref x, ref z) == 3;
                    X = x; Z = z;
                    if (there)
                    {
                        State = 0x26; _goal = _map.GroundHeight(X, Z) + 0x18000;
                        StaleDust(_goal, "8008fc38"); HullHidden = false;
                    }
                    Y = 0x30000;
                }
                break;
            case 0x26:
                Y = unchecked(Y - 0x2000);
                if (_goal >= Y) { Y = _goal; Calls.Add(new(WorldMapCutsceneRoutines.EmitterStop, [2])); State = 3; }
                break;
        }
        Lifted();
        return result;
    }
    private (int X, int Z) _target;

    private static bool _dockVerified;
    private static void ExpectDock(WorldMapProgram program)
    {
        if (_dockVerified) return;
        program.Expect("Yggdrasil dock / surfacing", DockWords);
        _dockVerified = true;
    }

    private static readonly (long Address, uint Code)[] DockWords =
    [
        // 8008e48c: arrival mode 2 -> state 0x24; 8008eeb0 / 8008f298 the dock kind 2.
        (0x8008e48c, 0x24020024), (0x8008eeb0, 0x24020002), (0x8008f298, 0x24020002),
        // 8008f2a4..8008f2dc: state 0x20, the goal 0x30000, the dust.
        (0x8008f2a4, 0x24020020), (0x8008f2b0, 0x3c030003), (0x8008f2dc, 0x0c022458),
        // state 0x20: 0x2000 a frame, the stop, instance 0 hidden, the aim (0x4b40000, 0x1c00000); 0x21's arrival 3; 0x22 -> 0x40.
        (0x8008f9e0, 0x24422000), (0x8008f9f4, 0x0c022532), (0x8008fa1c, 0xa4620000), (0x8008fa30, 0x3c0204b4), (0x8008fa38, 0x3c0201c0), (0x8008fa7c, 0x24030003), (0x8008faa4, 0x24020040),
        // state 0x24: (0x4937000, 0x21e2000) at 0x30000, instance 0 hidden; 0x25: the ground + 0x18000, the dust, instance 0 shown.
        (0x8008fac4, 0x3c090493), (0x8008fac8, 0x35297000), (0x8008facc, 0x3c08021e), (0x8008fad0, 0x35082000), (0x8008fae8, 0x3c030003), (0x8008fb70, 0xa4a20000),
        (0x8008fbfc, 0x3c050001), (0x8008fc00, 0x34a58000), (0x8008fc04, 0x24040002), (0x8008fc38, 0x0c022458), (0x8008fc4c, 0xa4400000),
        // state 0x26: 0x2000 a frame up, the stop, state 3.
        (0x8008fc64, 0x2442e000), (0x8008fc78, 0x0c022532), (0x8008fc80, 0x24020003),
        // 800983a0 on 8009be28 (80071b10..80071b18): -(x >> 12 & 0x7ff) - 0x1000 and its negation for z, 1f8000a2 = 0, the
        // grid's 5 x 5 steps of +0x800 in x and -0x800 in z.
        (0x80071b10, 0x2610be28), (0x80071b14, 0x0c0260e8), (0x80071b18, 0x02002021), (0x800984a4, 0x304207ff), (0x800984a8, 0x00021023), (0x800984ac, 0x2442f000),
        (0x80098514, 0x304207ff), (0x80098518, 0x00021023), (0x8009851c, 0x2442f000), (0x80098528, 0x00021023), (0x80098508, 0xa42000a2), (0x80098558, 0xa64200a0),
        (0x800986ac, 0x24420800), (0x800986b4, 0x2a820005), (0x800986c8, 0x2442f800), (0x800986d0, 0x2ae20005),
    ];
}
