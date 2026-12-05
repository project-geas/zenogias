// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Xeno.Battling;

namespace Xeno;

/// <summary>
/// The Yggdrasil task's flight (phase 2, 8008eb64..8008ee74, the pad read 80090fb4 and the flying mover 80095cd4) and landing
/// (phase 0x10, 8008f72c..8008f8cc), entered from the type-3 boarding's launch (8008f6b0..8008f6e4) or an arrival in travel
/// mode 7 (8008e358). Units are retail: places 20.12, angles 4096 to the turn.
/// <para>Task words: +0x58 the heading in 20.12, +0x5c its turn rate, +0x60 the forward speed (signed, at most the type's
/// speed +0x4a &lt;&lt; 12), +0x64 the pad read's first-frame flag, +0x6c the pitch control state, +0x70 the pitch in 20.12
/// (&#177;0x80000), +0x7c the landing dust's pending flag, +0x68 the landing ground, +0x78 the disembark heading.</para>
/// <para>The flight writes the camera heading 8009bd3a and roll 8009bd3c (<see cref="Camera"/>): the world camera (slot 9) stands
/// in state 3 then and leaves both to the ship.</para>
/// </summary>
public sealed partial class WorldMapShip
{
    private int _flight, _turnAccumulated, _turnRate, _pitch, _pitchState, _dustPending, _landGround;
    /// <summary>+0x60: the forward speed in flight (20.12 map units a frame).</summary>
    public int Speed { get; private set; }
    /// <summary>+0x70: the pitch in 20.12; the hull is drawn turned by -(+0x70 &gt;&gt; 12) about x (8008ed48..8008ed8c).</summary>
    public int Pitch => _pitch;
    /// <summary>The camera tasks' record the flight writes its heading and roll into (8009bd3a / 8009bd3c); null in an owner run
    /// without the camera tasks (the roll is then the init's 0, 80091480).</summary>
    public WorldMapCamera? Camera { get; set; }
    /// <summary>8009bd3c: the camera roll, which the drawn hull and its emitter angles take.</summary>
    public int Roll => Camera?.Roll ?? 0;
    /// <summary>Messages this frame's update sent the map's other tasks (80097770: slot, message), in order: 8 the hull's turning
    /// parts, 9 / 10 the camera tasks, 11 the screen offset task. The party's tasks (1..6) take theirs through the frame's event
    /// (<see cref="WorldMapShipEvent.Disembarked"/>, <see cref="WorldMapShipEvent.Boarded"/>).</summary>
    public readonly List<(int Slot, int Message)> Messages = new();
    /// <summary>The music calls this frame made: <see cref="MusicVolume"/> (8003a89c on [80062528]: volume, frames) and
    /// <see cref="MusicSwitch"/> (800767d4: the record's map file to play from the start at 0x7f, 7 the flight piece [8009c888],
    /// 5 the map piece [8009c884]).</summary>
    public readonly List<(uint Routine, int A, int B)> MusicCalls = new();
    public const uint MusicVolume = 0x8003a89c, MusicSwitch = 0x800767d4;

    private static bool _flightVerified;

    /// <summary>The instruction words the flight's constants are read from.</summary>
    private static void ExpectFlight(WorldMapProgram program)
    {
        if (_flightVerified) return;
        program.Expect("Yggdrasil flight",
            // 8008f6a8..8008f6e4: the launch height, message 0xb, phase 2, 800767d4 with [8009c888] / [8009d800].
            (0x8008f694, 0x2403_8000), (0x8008f69c, 0x3c03_ffe2), (0x8008f6ac, 0x2402_000b), (0x8008f6c0, 0x2402_0002), (0x8008f6c8, 0x8c84_c888), (0x8008f6d0, 0x8ca5_d800), (0x8008f6dc, 0x0c01_d9f5),
            // 80090fb4: roll targets +-0x60, turn rate +-0x10000 by 0x1200 / 0x1000, the roll step |roll - target| >> 4 (8 at rest).
            (0x80091004, 0x2408_0008), (0x8009101c, 0x240a_1200), (0x80091020, 0x2403_ffa0), (0x80091064, 0x3082_a00c), (0x80091078, 0x240a_1000), (0x8009108c, 0x0002_4103),
            // the pitch control: decay 0x2000, steps 0x4000, limits +-0x80000.
            (0x800911a8, 0x2442_2000), (0x80091210, 0x2442_c000), (0x80091204, 0x3c03_fff8), (0x80091240, 0x2442_4000), (0x80091234, 0x3c03_0008),
            // the speed: square (0x80) with R2 (2) back, +-0x1000 a frame, limit +0x4a << 12, decay 0x1000.
            (0x8009126c, 0x3062_0080), (0x80091274, 0x3062_0002), (0x80091288, 0x2442_f000), (0x80091294, 0x2442_1000), (0x800912b4, 0x8622_004a), (0x80091310, 0x2442_1000),
            // the velocity: rsin / rcos of 8009bd3a, rsin of +0x70 >> 12, VectorNormal 80048d7c; the buttons.
            (0x80091328, 0x0c00_fe2c), (0x80091348, 0x0c00_fe33), (0x8009135c, 0x0c01_235f), (0x80091370, 0x3042_0020), (0x8009139c, 0x3042_0040), (0x800913d4, 0x3042_0010),
            // 8008ec6c the flying mover with +0x60 and 8009be10; 8008ebb4 the disembark search 0x68000; 8008ebe8 message 0xa to slot 0xb.
            (0x8008ec6c, 0x0c02_5735), (0x8008ec68, 0x8e47_0060), (0x8008ebb0, 0x3c06_0006), (0x8008ebb8, 0x34c6_8000), (0x8008ebe0, 0x2404_000b), (0x8008ebe4, 0x2405_000a),
            // the dust: within 0x5ffff of the ground with a speed, groups 0x3f (terrain 2) and 0x3c (terrain 3).
            (0x8008eda0, 0x3c03_0005), (0x8008eda8, 0x3463_ffff), (0x8008ee20, 0x2404_003f), (0x8008ee3c, 0x2404_003c),
            // 80095cd4: floor ground - 0x20000 at most 0x20000, ceiling -0x280000.
            (0x80095e04, 0x3c03_fffe), (0x80095e0c, 0x3c02_0002), (0x80095e28, 0x3c05_ffd8),
            // 8008f72c: the landing sinks 0x8000 a frame; dust below -0x200000; 800767d4 with [8009c884] / [8009d3d0].
            (0x8008f72c, 0x3403_8000), (0x8008f850, 0x3c02_ffe0), (0x8008f74c, 0x8c84_c884), (0x8008f754, 0x8ca5_d3d0), (0x8008f8b4, 0x2404_003d), (0x8008f8b8, 0x2404_003e));
        _flightVerified = true;
    }

    /// <summary>The flight's task words +0x58, +0x5c, +0x60, +0x64, +0x68, +0x6c, +0x70, +0x78, +0x7c.</summary>
    public int[] FlightWords() => [_turnAccumulated, _turnRate, Speed, _flight, _landGround, _pitchState, _pitch, DisembarkHeading, _dustPending];

    /// <summary>8008e358 (travel mode 7): phase 2 at the arrival place with its height (8009c5b0), the arrival heading and the party
    /// count as riders; the type's speed (800709f8).</summary>
    public static WorldMapShip Flying(WorldMapPackage map, WorldMapControlRules rules, int type, int x, int y, int z, int heading, int riders)
    {
        var ygg = map.Yggdrasil ?? throw new InvalidOperationException("The installed map has no Yggdrasil rules.");
        if ((uint)type >= (uint)ygg.Speeds.Length || ygg.Speeds[type] is not int speed) throw new InvalidOperationException($"Yggdrasil type {type} has no speed.");
        ExpectFlight(map.Program);
        var ship = new WorldMapShip(map, rules) { X = x, Y = y, Z = z, Heading = heading & 0xffff, State = 2, Riders = riders, _speed = speed, _mover = 7, Lift = y - map.GroundHeight(x, z) };
        ship.Angles();   // 8008e414..8008e43c
        return ship;
    }

    /// <summary>80090fb4: the flight's pad read. Returns 1 (circle in a shown exit), 4 (cross at rest and level) or 0; triangle
    /// outside every exit and message region raises the bridge request.</summary>
    private int FlightPad(int held, int pressed, out bool bridge)
    {
        var camera = Camera ?? throw new InvalidOperationException("The Yggdrasil flies (80090fb4) without the camera tasks it writes 8009bd3a / 8009bd3c into.");
        bridge = false; held &= 0xffff;
        if (_flight == 0) { _flight = 1; _turnRate = 0; _turnAccumulated = (short)Heading << 12; }
        else if (_flight == 1)
        {
            int roll = 0, turn = 0, rollStep = 8, turnStep = 0x1200;
            if ((held & 0x8000) != 0) { roll = -0x60; turn = -0x10000; }
            if ((held & 0x2000) != 0) { roll += 0x60; turn += 0x10000; }
            if ((held & 4) != 0) { roll -= 0x60; turn -= 0x10000; }
            if ((held & 8) != 0) { roll += 0x60; turn += 0x10000; }
            if ((held & 0xa00c) != 0) { turnStep = 0x1000; rollStep = Math.Abs(camera.Roll - roll) >> 4; }
            int now = camera.Roll;
            if (now != roll)
            {
                int d = Math.Abs(now - roll); if (d < rollStep) rollStep = d;
                camera.Roll = (short)(now < roll ? now + rollStep : now - rollStep);
            }
            if (_turnRate != turn)
            {
                int d = Math.Abs(_turnRate - turn); if (d < turnStep) turnStep = d;
                _turnRate = _turnRate < turn ? _turnRate + turnStep : _turnRate - turnStep;
            }
        }
        _turnAccumulated = unchecked(_turnAccumulated + _turnRate);
        Heading = (_turnAccumulated >> 12) & 0xfff; camera.Yaw = (short)Heading;
        // 8009113c: the pitch control (+0x6c).
        switch (_pitchState)
        {
            case 0: _pitchState = 1; _pitch = 0; break;
            case 1:
                if (_pitch != 0) _pitch += _pitch < 0 ? 0x2000 : -0x2000;
                if ((held & 0x4000) != 0) _pitchState = 2;
                if ((held & 0x1000) != 0) _pitchState = 3;
                break;
            case 2:
                if ((held & 0x4000) == 0) _pitchState = 1;
                else { _pitch -= 0x4000; if (_pitch < -0x80000) _pitch = -0x80000; }
                break;
            case 3:
                if ((held & 0x1000) == 0) _pitchState = 1;
                else { _pitch += 0x4000; if (_pitch > 0x80000) _pitch = 0x80000; }
                break;
        }
        // 80091260: square (0x80) speeds up, with R2 (2) backwards, to the type's speed; released the speed decays.
        if ((held & 0x80) != 0)
        {
            Speed += (held & 2) != 0 ? -0x1000 : 0x1000;
            int limit = _speed << 12;
            if (Speed < -limit) Speed = -limit;
            if (limit < Speed) Speed = limit;
        }
        else if (Speed != 0) Speed += Speed < 0 ? 0x1000 : -0x1000;
        // 8009131c..80091360: the velocity (rsin heading, rsin pitch, -rcos heading), normalised.
        BattlingMath.Normalize(BattlingMath.Sin((short)camera.Yaw), BattlingMath.Sin((short)(_pitch >> 12)), -BattlingMath.Cos((short)camera.Yaw), out var v);
        _vx = v.X; _vy = v.Y; _vz = v.Z;
        // 80091364..80091414.
        if ((pressed & 0x20) != 0 && ShownName != -1) return 1;
        if ((pressed & 0x40) != 0 && Speed == 0 && camera.Roll == 0) return 4;
        if ((pressed & 0x10) != 0 && Message == -1 && ShownName == -1) bridge = true;
        return 0;
    }
    private int _vy;

    /// <summary>Phase 2 (8008eb64..8008ee74).</summary>
    private WorldMapShipEvent FlightFrame(int held, int pressed, WorldMapTravelState travel)
    {
        ExpectFlight(_map.Program);
        int input = FlightPad(held, pressed, out bool bridge);
        if (input == 1) return WorldMapShipEvent.Exit;   // 8008faac
        if (input == 4)
        {
            // 8008eb84..8008ec4c: a terrain the Gear may stand on (80094060, row 2) with a heading the Gear can walk out on lands.
            if (!_map.MayEnter(2, _map.TerrainType(X, Z))) return WorldMapShipEvent.None;
            int found = DisembarkSearch(_map, _rules, X, Z);
            if (found < 0) return WorldMapShipEvent.None;
            State = 0x10; DisembarkHeading = found; _landGround = _map.GroundHeight(X, Z); _ground = _landGround;
            Messages.Add((11, 0xa)); MusicCalls.Add((MusicVolume, 0, 0xf0));
            Calls.Add(new(WorldMapCutsceneRoutines.EmitterStop, [0x3c])); Calls.Add(new(WorldMapCutsceneRoutines.EmitterStop, [0x3f]));
            _dustPending = 1; Record = ShownName = Message = -1; ObjectExit = null;
            if (Cylinders != null) { Cylinders.Owner = 0; Cylinders.Hit = 0; Cylinders.Count = 0; }
            return WorldMapShipEvent.None;
        }
        var result = bridge ? WorldMapShipEvent.Bridge : WorldMapShipEvent.None;
        // 8008ec54..8008ecf0: the flying mover; a refusal stops the ship, an accepted place inside a cylinder (8008c040, radius
        // 0x40, height 0x20) stops its speed.
        if (WorldMapMover.Fly(_map, _mover, X, Y, Z, _vx, _vy, _vz, Speed, out int nx, out int ny, out int nz, out _))
        {
            if (!Blocked(nx, nz, ny)) { X = nx; Y = ny; Z = nz; } else Speed = 0;
        }
        else { Speed = 0; _vz = _vx = 0; }
        Lift = Y - _map.GroundHeight(X, Z);
        // 8008ecf4..8008ed3c: the exit test (group 2) and the moving objects' exits.
        ExitTest(); ObjectExits();
        Angles();   // 8008ed48..8008ed78: the hull draw's angles at 1f8000a0
        // 8008ed90..8008ee64: within 0x5ffff of the ground with a speed, dust at the hull by the terrain under it.
        int ground = _map.GroundHeight(X, Z);
        if (Math.Abs(ground - Y) <= 0x5ffff && Speed != 0)
        {
            ScratchY = (short)(Y >> 12);
            int terrain = _map.TerrainType(X, Z);
            if (terrain == 2) { Emit(0x3f, _pitch, Roll); Calls.Add(new(WorldMapCutsceneRoutines.EmitterStop, [0x3c])); }
            else if (terrain == 3) { Emit(0x3c, _pitch, Roll); Calls.Add(new(WorldMapCutsceneRoutines.EmitterStop, [0x3f])); }
            else { Calls.Add(new(WorldMapCutsceneRoutines.EmitterStop, [0x3c])); Calls.Add(new(WorldMapCutsceneRoutines.EmitterStop, [0x3f])); }
        }
        else { Calls.Add(new(WorldMapCutsceneRoutines.EmitterStop, [0x3c])); Calls.Add(new(WorldMapCutsceneRoutines.EmitterStop, [0x3f])); }
        _vx = _vy = _vz = 0;
        // 8008ec44: the frame's end empties the cylinder list.
        if (Cylinders != null) Cylinders.Count = 0;
        return result;
    }

    /// <summary>Phase 0x10 (8008f72c..8008f8cc): the hull sinks 0x8000 a frame to the ground +0x68; once below -0x200000 the dust
    /// (group 0x3e on terrain 3, else 0x3d) starts once at its place on that ground. On the ground it parks (phase 1) with the
    /// map piece again (800767d4 [8009c884]), sends the turning parts and both camera tasks message 0xa and the party message 3,
    /// seats every present slot in its Gear, clears the aboard and resume bits, stops groups 0 and 1 and resets the timers
    /// (80075228). Landmark instances 1..3 keep their flag (8008f848 jumps past 8008f9b0).</summary>
    private WorldMapShipEvent LandingFrame(WorldMapTravelState travel)
    {
        Y = unchecked(Y + 0x8000); Lift = Y - _landGround;
        if (Y < _landGround)
        {
            if (Y > -0x200000 && _dustPending != 0)
            {
                _dustPending = 0;
                int group = _map.TerrainType(X, Z) == 3 ? 0x3e : 0x3d;
                Calls.Add(new(WorldMapCutsceneRoutines.EmitterStart, [group, 1, (short)(X >> 12), (short)(_landGround >> 12), (short)(Z >> 12), 0]));
            }
            return WorldMapShipEvent.None;
        }
        Y = _landGround; Lift = 0; State = 1; _mover = 2;
        MusicCalls.Add((MusicSwitch, 5, 0));
        Messages.Add((8, 0xa)); Messages.Add((9, 0xa)); Messages.Add((10, 0xa));
        _vx = _vy = _vz = 0; Riders = 0; travel.Flags = (ushort)(travel.Flags & 0x3fff);
        Calls.Add(new(WorldMapCutsceneRoutines.EmitterStop, [0])); Calls.Add(new(WorldMapCutsceneRoutines.EmitterStop, [1]));
        return WorldMapShipEvent.Disembarked;
    }
}
