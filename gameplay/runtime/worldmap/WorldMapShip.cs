// SPDX-License-Identifier: AGPL-3.0-only
using System.Collections.Generic;
using System;
using Xeno.Battling;

namespace Xeno;

/// <summary>Rules of the Yggdrasil and map Gear tasks under player control, every value read from the world-map program
/// (FAT file 37) by <see cref="WorldMapProgram"/> with the instruction words it checked.</summary>
public sealed class WorldMapControlRules
{
    /// <summary>Heading offsets of the pad's direction nibble (held &gt;&gt; 12) 1..12 against the camera heading (jump tables
    /// 80070bb4 of the Yggdrasil and 80070b84 of the Gear, identical); null keeps the heading.</summary>
    public required int?[] Directions { get; init; }
    /// <summary>8008ef80..8008f000: the drawn heading turns at most this far a frame toward the pad's.</summary>
    public required int ShipTurn { get; init; }
    /// <summary>8008e0f0: headings 0, step, ... below 0x1000 are tried at this 20.12 distance with this mover row.</summary>
    public required int DisembarkDistance { get; init; }
    public required int DisembarkStep { get; init; }
    public required int DisembarkMover { get; init; }
    /// <summary>8008f8d0: the hull sinks this much a frame until it reaches the ground.</summary>
    public required int Descent { get; init; }
    /// <summary>8008f0bc: the hull's height above the ground after every step (y grows downward); 8008e2dc: on arrival.</summary>
    public required int DrivingLift { get; init; }
    public required int ArrivalLift { get; init; }
    /// <summary>Terrain type the ship keeps state 3 on (8008f23c); anything else enters state 4 (8008f260), which returns to
    /// state 3 on it (8008f668).</summary>
    public required int ShipTerrain { get; init; }
    /// <summary>8008f268: the spray countdown +0x22 state 4 starts with.</summary>
    public required int SeaSpray { get; init; }
    /// <summary>8008c580 / 8008c828: the Gear's speed +4a.</summary>
    public required int GearSpeed { get; init; }
    /// <summary>8008d1c4..8008d20c: the Gear walks out of the parked ship this far (map units) along the disembark heading.</summary>
    public required int GearWalkOut { get; init; }
    /// <summary>8008bec8: a scripted walk steps each axis by speed / 2 until it is within this many map units.</summary>
    public required int Arrive { get; init; }
    public required BattlingArctangent Arctangent { get; init; }
    /// <summary>Records behind the leader's trail cursor each party Gear stands on (tasks 5, 6: +0x58).</summary>
    public required int[] FollowerSpacing { get; init; }
    /// <summary>Records behind the cursor the party members on foot stand on (tasks 2, 3: +0x58 = 0xf at 8008b3b4, 0x1e at
    /// 8008bc38; read at 8008b738): the places 80075d4c gives their Gears when they board.</summary>
    public required int[] WalkerSpacing { get; init; }
    /// <summary>8008b3ac: the members' +0x4a (their walk into the ship, 8008bec8).</summary>
    public required int WalkerSpeed { get; init; }
    /// <summary>8008b9d4..8008b9e0 / 8008ba0c..8008ba18: message 2's walk-out of a member (map units along the Gear's heading).</summary>
    public required int MemberWalkOut { get; init; }
    /// <summary>8008a384 / 8008a394: the player task's +0x4a on foot (its mover step and its walk into the hull, 8008bec8).</summary>
    public required int LeaderSpeed { get; init; }
    public required int Trail { get; init; }
    /// <summary>8008eb30..8008eb54: the parked hull (states 0 and 1) stands this far from the ground (80093978 - 0x1000) and
    /// registers its cylinder (owner task 7) of this radius and height every frame (8008bfd4).</summary>
    public required int ParkedLift { get; init; }
    public required int ShipRadius { get; init; }
    public required int ShipHeight { get; init; }
    /// <summary>8008cb28..8008cb30 / 8008cc30..8008cc40: the Gear's own radius and height in its cylinder test (8008c040).</summary>
    public required int GearRadius { get; init; }
    public required int GearHeight { get; init; }
    /// <summary>8009b180: per cylinder hit (0..2, +3 when the owner is the Yggdrasil, task 7) whether a Gear's accepted step
    /// moves it (8008cb4c..8008cb80).</summary>
    public required bool[] CylinderMoves { get; init; }
    /// <summary>8008e888..8008e89c: the boarded hull rises to the ground + this (+0x68); 8008f6ec..8008f708: by this a frame
    /// in state 0xc, then drives (state 3).</summary>
    public required int BoardLift { get; init; }
    public required int Rise { get; init; }

    /// <summary>80090e14 / 80090c68 (first half): the pad heading from the held direction nibble and the camera heading.
    /// Returns whether any direction bit is held (the velocity is then (rsin, -rcos) of the heading).</summary>
    public bool Steer(int held, int camera, ref int heading, out int vx, out int vz)
    {
        int nibble = (held & 0xffff) >> 12;
        if (nibble is >= 1 and <= 12 && Directions[nibble - 1] is int offset) heading = offset == 0 ? camera & 0xffff : (camera + offset) & 0xfff;
        vx = vz = 0;
        if ((held & 0xf000) == 0) return false;
        vx = BattlingMath.Sin((short)heading); vz = -BattlingMath.Cos((short)heading); return true;
    }
}

/// <summary>What one ship frame asks of the scene.</summary>
public enum WorldMapShipEvent { None, Exit, Dock, Bridge, Disembarked, Dismounted, Boarded, Docked }

/// <summary>
/// The Yggdrasil task (7: init 8008e190, update 8008e76c) under player control: type 1 driving (state 3, 8008ee78),
/// the disembark (8008e0f0 and state 0x14, 8008f8d0) and the parked ship it leaves (state 1). Positions are 20.12 map
/// units; Lift is the hull's height relative to the ground under it (y grows downward). One Frame is one 30 Hz frame;
/// the campaign's saved Yggdrasil cells follow it (80090620 -> 8008e034: +0x182c..+0x1830 the place shifted down by 12,
/// then +0x1832 the heading). Its height +0x2c (<see cref="Y"/>) is the ground's (80093978) or the sea surface's (80093a5c,
/// read with the map's draw clock, <see cref="WorldMapSurfaceClock"/>) plus the state's lift, so the saved height +0x182e is
/// the retail one.
/// </summary>
public sealed partial class WorldMapShip
{
    private readonly WorldMapPackage _map;
    private readonly WorldMapControlRules _rules;
    private int _speed, _mover;
    public int X { get; private set; }
    public int Z { get; private set; }
    /// <summary>+0x48: the pad heading the input writes, turned toward from the saved heading; the drawn heading.</summary>
    public int Heading { get; private set; }
    public int Lift { get; private set; }
    /// <summary>+0x2c, 20.12, y down: 8008e2d4..8008e2f4 the arrival 0x40000 above the ground, 8008e2a0 a parked ship on it,
    /// 8008eb30..8008eb58 a parked ship's update 0x1000 above it, 8008f0b4..8008f118 the ground 0x18000 below each accepted
    /// step in state 3, 8008f418..8008f4ec the sea surface 0x18000 below the ship in state 4, 8008f8d0..8008f8f4 the disembark
    /// rising 0x800 a frame to the ground under the ship (+0x68, 8008eef0..8008eefc).</summary>
    public int Y { get; private set; }
    private int _ground;
    public int State { get; private set; } = 3;
    /// <summary>The passability row (80094060 travel mode) the hull's terrain steps test now (read-only, for planning tools).</summary>
    public int Mover => _mover;
    /// <summary>+0x78: the heading the disembark search found.</summary>
    public int DisembarkHeading { get; private set; } = -1;
    /// <summary>8009bd24 / 800a2e68 / 800ad7d8 after this frame's exit test (80094238, group 2): the shown exit's name,
    /// the message region's text and the exit record (index into group 2), each -1 when none.</summary>
    public int ShownName { get; private set; } = -1;
    public int Message { get; private set; } = -1;
    public int Record { get; private set; } = -1;
    public int Frames { get; private set; }
    /// <summary>+0x22 in state 4: the frames the entry spray (effect 3) has left.</summary>
    public int Spray { get; private set; }
    /// <summary>This frame's accepted moving step in state 4, which calls the encounter step 8007528c (8008f488..8008f4a0).</summary>
    public bool Stepped { get; private set; }
    private int _vx, _vz;
    /// <summary>The map's cylinders (8009be6c) the hull tests each accepted step against (8008c040: radius 0x40, height
    /// 0x20, the hull's place 0x18000 above the ground or the sea); null where no object task registers one.</summary>
    public WorldMapCylinders? Cylinders { get; set; }
    /// <summary>8008e078 after the exit test: a cylinder hit (8009d738) whose owner is task slot 15 or 16 shows that object's
    /// exit record (8009b6c4 / 8009b6d4, its name at +0xc) instead of the group's; null otherwise.</summary>
    public WorldMapExit? ObjectExit { get; private set; }

    /// <summary>8008e2b0..8008e2fc (travel modes 4 and 5): state 3 at the arrival position with the arrival heading and the
    /// hull 0x40000 above the ground; the type's speed (800709f8).</summary>
    /// <para>8008e2fc: the riders +0x74 are the party count 8009c170 (<paramref name="riders"/>).</para>
    public WorldMapShip(WorldMapPackage map, WorldMapControlRules rules, int travelMode, int type, int x, int z, int heading, int riders = 0)
    {
        Riders = riders;
        _map = map; _rules = rules;
        // Travel mode 6 (and 0 or above 7) would take 8008e3d8, the saved place +0x182c..+0x1830 with its own height (8008dff4)
        // and no state of its own; no routine writes 6 to 8009be10: its stores are 8007338c (80073300: table 8006fb0c gives 4, 5,
        // 7, 7 by type aboard, else 1 or 2), 80075e70 (1 / 2), 8008a7d8 (1), 8008c914 (2), 8008d348 (2), 8008e87c (4), 8008e934
        // (5) and 8008ea8c (7), and no other module addresses it (exe.asm, ov.asm). Mode 7 is Flying; 1..3 Parked.
        if (travelMode is not (4 or 5)) throw new InvalidOperationException($"Travel mode {travelMode} (Yggdrasil type {type}): only 4 and 5 drive from the arrival (8008e2b0); 7 flies (8008e358), 1..3 park (8008e280 / 8008e290), and 6 is never written to 8009be10.");
        var ygg = map.Yggdrasil ?? throw new InvalidOperationException("The installed map has no Yggdrasil rules.");
        if ((uint)type >= (uint)ygg.Speeds.Length || ygg.Speeds[type] is not int speed) throw new InvalidOperationException($"Yggdrasil type {type} has no speed.");
        _speed = speed; _mover = travelMode; X = x; Z = z; Heading = heading & 0xffff; Lift = rules.ArrivalLift;
        ExpectHeights(map.Program);
        Y = unchecked(map.GroundHeight(x, z) + rules.ArrivalLift);
        Angles();   // 8008e414..8008e43c
    }

    private static void ExpectHeights(WorldMapProgram program)
    {
        program.Expect("Yggdrasil height", HeightWords);
    }
    private static readonly (long, uint)[] HeightWords =
    [
        (0x8008e2dc, 0x3c03fffc), (0x8008e2f0, 0x00431021), (0x8008eb38, 0x0c024e5e), (0x8008eb50, 0x2442f000), (0x8008eb58, 0xae42002c), (0x8008eef0, 0x0c024e5e),
        (0x8008eefc, 0xae420068), (0x8008f8d8, 0x2442f800), (0x8008f8e0, 0x0062102a), (0x8008f8f4, 0xae43002c), (0x8008f420, 0x0c024e97), (0x8008f4c0, 0x00501021),
        (0x8008f4d8, 0x0c024e97), (0x8008f4e8, 0x00431021), (0x8008f4ec, 0xae42002c), (0x8008f4c4, 0xae42002c), (0x8008f118, 0xae43002c), (0x8008e2a0, 0x0c024e5e),
        (0x8008e2ac, 0xae22002c), (0x8008e058, 0xa422ee62), (0x8009065c, 0x0c02380d), (0x8008e458, 0x0c02380d),
    ];

    private WorldMapShip(WorldMapPackage map, WorldMapControlRules rules) { _map = map; _rules = rules; }

    /// <summary>8008e190 for travel modes 1..3 (table 80070a10 -> 8008e280 / 8008e290): the ship parks at the saved Yggdrasil
    /// place (8008dff4) with the saved heading +0x1832 on the ground and its type's speed (800709f8); type 0 (8008e234) starts
    /// no ship. Travel mode 1 leaves phase 0, 2 and 3 set phase 1: both run the parked code 8008eb30 (table 80070a50), so the
    /// owner keeps state 1 for either.</summary>
    public static WorldMapShip? Parked(WorldMapPackage map, WorldMapControlRules rules, WorldMapTravelState travel)
    {
        if (travel.YggdrasilType is < 1 or > 4) return null;
        var ygg = map.Yggdrasil ?? throw new InvalidOperationException("The installed map has no Yggdrasil rules.");
        ExpectHeights(map.Program);
        int speed = ygg.Speeds[travel.YggdrasilType] ?? 0, x = (short)travel.YggdrasilX << 12, z = (short)travel.YggdrasilZ << 12;
        // 8008e2a0..8008e2ac: on the ground until its first update.
        var ship = new WorldMapShip(map, rules) { X = x, Z = z, Heading = travel.YggdrasilHeading, State = 1, Lift = 0, Y = map.GroundHeight(x, z), _speed = speed };
        ship.Angles();   // 8008e414..8008e43c
        return ship;
    }

    /// <summary>+4: the message slot 80097770 fills only while it is empty; the ship reads and clears it at the top of its
    /// update (8008e7a8..8008e7c4).</summary>
    private int _message;
    /// <summary>80097770: hand the ship a message; false while one is pending. Taking it sets the task's status to 1
    /// (80097798), which ends a runner wait (status 2, <see cref="Wait"/>).</summary>
    public bool Send(int message)
    {
        if (_message != 0) return false;
        _message = message; Wait = 0; return true;
    }
    /// <summary>Frames the runner still holds the task in status 2 (80097888, +2) after the type-3 boarding (8008ea7c).</summary>
    public int Wait { get; private set; }
    /// <summary>Whether the last frame ran the update (false while the runner's wait counted down, status 2).</summary>
    public bool Ran { get; private set; } = true;
    /// <summary>The travel mode 8009be10 the boarding wrote (8008e87c: 4, 8008e930: 5, 8008ea88: 7), or 0.</summary>
    public int TravelMode { get; private set; }
    /// <summary>The emitter group the type-3 boarding started at the hull (8008ea30..8008ea44), or 0.</summary>
    public int LaunchGroup { get; private set; }
    /// <summary>+0 of landmark instances 1..3 ([8009c620] + 0x54, + 0xa8, + 0xfc): set, the draw skips them. The init hides
    /// them in travel modes 4 and 5 (8008e5d8) and shows them in 6 and 7 (8008e5f4); the rise's end hides them (8008f71c),
    /// the descent's end shows them (8008f9b0).</summary>
    public bool PartsHidden { get; set; }
    /// <summary>+0x74: the riders that reported aboard (message 4) since the ship parked (8008e1e8, 8008f990 clear it).</summary>
    public int Riders { get; private set; }

    /// <summary>The parked ship's update while the party is in its Gears (task 7 runs after tasks 4..6): message 4
    /// (8008e7b8..8008eb00) counts a rider; when every party member (8009c170) has reported, the party is aboard (travel flag
    /// 0x4000, 8008e81c), the cylinder list empties (8008ea94) and type 1 rises in state 0xc with travel mode 4 (8008e86c), type
    /// 2 with travel mode 5 (8008e91c), toward the ground + <see cref="WorldMapControlRules.BoardLift"/> (+0x68), the first rise
    /// in the same frame. Otherwise states 0 and 1 (8008eb30) stand the hull <see cref="WorldMapControlRules.ParkedLift"/> off
    /// the ground (+0x2c = 80093978 - 0x1000) and register its cylinder (8008bfd4, owner 7) there. The saved cells follow
    /// (80090620). Returns true on boarding.</summary>
    /// <summary>8008e4f4, the ship's resume routine the set-up registers on the return from a battle (80072804..8007280c): run
    /// once instead of the update. It places instance 0 at the hull with the task's +0x24 and, by travel mode (table 80070a30):
    /// 1 the height on the ground (80093978, 8008e5a8), 2 and 3 the same with phase 1 (8008e5b8), 4 and 5 instances 1..3 hidden
    /// (8008e5d8), 6 and 7 shown (8008e5f4). The ship does not move and its saved cells are not stored.</summary>
    public void Resume(int travelMode)
    {
        // The update does not run this frame, so the ship makes no emitter call. 1f8000aa keeps the map's last write before the
        // battle: the battle overlay, its end module (directory 0x10 file 4), the executable and the module runner 80019acc
        // store nothing at 1f8000a8..ab (their scratch-pad bases reach 1f800051 at most; their scratch stacks stop above it).
        Calls.Clear(); Refused.Clear(); Messages.Clear(); MusicCalls.Clear();
        switch (travelMode)
        {
            case 1: Y = _map.GroundHeight(X, Z); Lift = 0; break;
            case 2 or 3: Y = _map.GroundHeight(X, Z); Lift = 0; State = 1; break;
            case 4 or 5: PartsHidden = true; break;
            case 6 or 7: PartsHidden = false; break;
        }
        Angles();   // 8008e614..8008e644
    }

    public bool ParkedFrame(WorldMapTravelState travel, int party)
    {
        bool boarded = false; int wait = 0; Calls.Clear(); Refused.Clear(); Messages.Clear(); MusicCalls.Clear();
        // 80097888: status 2 counts +2 down; the update does not run (its message waits).
        if (Wait > 0) { Wait--; Ran = false; return false; }
        Ran = true;
        if (_message == 4)
        {
            _message = 0;
            if (++Riders == party)
            {
                travel.Flags = (ushort)(travel.Flags | 0x4000);
                int kind = travel.Flags & 0x1fff;
                boarded = true;
                // 8008e7d4: every type sends task 8 (the hull's turning parts) message 9.
                Messages.Add((8, 9));
                if (kind is 1 or 2)
                {
                    // 8008e86c / 8008e91c: the rise (state 0xc), travel mode 4 / 5, the cylinder list emptied (8008ea94).
                    State = 0xc; _mover = kind == 1 ? 4 : 5; TravelMode = _mover; _ground = _map.GroundHeight(X, Z);
                    // 8008e90c / 8008e9c4: the dust (group 2) at the hull, turned as the hull.
                    Emit(2);
                    if (Cylinders != null) Cylinders.Count = 0;
                }
                else if (kind == 3)
                {
                    // 8008e9d4..8008ea94: the music fades (8003a89c over 0xf0 frames), emitter group 0x3e (0x3d off terrain 3,
                    // 80093f18) starts at the hull, tasks 9..11 get message 9, phase 8 with travel mode 7, the runner waits 0x3c
                    // frames (status 2, +2) and the cylinder list empties.
                    State = 8; TravelMode = 7; _mover = 7; wait = 0x3c; LaunchGroup = _map.TerrainType(X, Z) == 3 ? 0x3e : 0x3d;
                    MusicCalls.Add((MusicVolume, 0, 0xf0));
                    // 8008ea44: the group starts at the hull's place (1f8000a0, written 8008e9f0..8008ea1c) with no angles.
                    Calls.Add(new(WorldMapCutsceneRoutines.EmitterStart, [LaunchGroup, 1, (short)(X >> 12), (short)(Y >> 12), (short)(Z >> 12), 0]));
                    Messages.Add((9, 9)); Messages.Add((10, 9)); Messages.Add((11, 9));
                    if (Cylinders != null) Cylinders.Count = 0;
                }
                // Any other type has no branch (8008e864 -> 8008ea9c): only the flag, the in-Gear bytes and the timers; the hull
                // stays parked in phase 1 and the travel mode is kept.
            }
        }
        if (State == 0xc) RiseStep();
        else if (State == 8)
        {
            // 8008f690..8008f6e4: the hull rises 0x8000 a frame to -0x1e0000; there it waits for message 0xb from the world camera
            // (800917ac, once it has turned to the hull's heading); then +0x64 = 0 and phase 2, the player's flight, with the
            // map's flight music b+7 (800767d4).
            Y = unchecked(Y - 0x8000); Lift = Y - _ground;
            if (Y <= -0x1e0000)
            {
                Y = -0x1e0000; Lift = Y - _ground;
                if (_message == 0xb) { _flight = 0; State = 2; _message = 0; MusicCalls.Add((MusicSwitch, 7, 0)); }
            }
        }
        else if (State is 0 or 1)
        {
            _ground = _map.GroundHeight(X, Z);
            Y = unchecked(_ground + _rules.ParkedLift); Lift = _rules.ParkedLift;
            Cylinders?.Register(7, X, Y, Z, _rules.ShipRadius, _rules.ShipHeight);
        }
        Store(travel);
        // 8008ea70..8008ea80: the type-3 boarding's update returns 2 with +2 = 0x3c after its phase-8 step.
        Wait = wait;
        return boarded;
    }

    /// <summary>State 0xc (8008f6ec..8008f728): the hull's +0x2c rises by <see cref="WorldMapControlRules.Rise"/> a frame until
    /// it reaches +0x68 (the boarding ground + <see cref="WorldMapControlRules.BoardLift"/>), then drives (state 3) with landmark
    /// instances 1..3 hidden (<see cref="PartsHidden"/>).</summary>
    private void RiseStep()
    {
        Y = unchecked(Y + _rules.Rise); Lift = Y - _ground;
        if (Y >= _ground + _rules.BoardLift) { Y = _ground + _rules.BoardLift; Lift = _rules.BoardLift; State = 3; PartsHidden = true; }
    }

    /// <summary>8008e034 (80090620, and the init's 8008e458): x, y and z shifted down by 12 into +0x182c..+0x1830; then the
    /// heading into +0x1832 (80090664 / 8008e460).</summary>
    public void Store(WorldMapTravelState travel)
    {
        travel.YggdrasilX = unchecked((ushort)(X >> 12)); travel.YggdrasilY = unchecked((ushort)(Y >> 12)); travel.YggdrasilZ = unchecked((ushort)(Z >> 12)); travel.YggdrasilHeading = unchecked((ushort)Heading);
    }

    /// <summary>8008e0f0: the first heading 0, 0x100, ... whose 0x68-unit Gear step (mover row 2) the terrain accepts, or -1.</summary>
    public static int DisembarkSearch(WorldMapPackage map, WorldMapControlRules rules, int x, int z)
    {
        for (int heading = 0; heading < 0x1000; heading += rules.DisembarkStep)
            if (WorldMapMover.Move(map, rules.DisembarkMover, x, z, BattlingMath.Sin((short)heading), -BattlingMath.Cos((short)heading), rules.DisembarkDistance, out _, out _) == 1) return heading;
        return -1;
    }

    private void ExitTest() => (ShownName, Message, Record) = _map.ExitShown(2, X, Z);

    private WorldMapExitKind ShownKind() => ObjectExit is { } exit ? exit.Kind : _map.ExitGroups[2][Record].Kind;

    /// <summary>8008c040 over the step's place at the hull's height there (the ground's or the sea surface's plus the lift).
    /// True when the step stays inside a cylinder (hit 2).</summary>
    private bool Blocked(int x, int z, int y)
    {
        if (Cylinders is not { } cylinders) return false;
        _map.Program.ExpectCylinders();
        cylinders.Test(_map, x, y, z, 0x40, 0x20);
        return cylinders.Hit == 2;
    }

    /// <summary>80093a5c under the place, at the map's draw clock and wave phase.</summary>
    private int Sea(WorldMapSurfaceClock surface, int x, int z) => _map.SurfaceHeight(x, z, surface.Clock, surface.Phase);

    /// <summary>8008e078: after the group's exit test a cylinder hit by task slot 15 or 16 shows that object's exit.</summary>
    private void ObjectExits()
    {
        ObjectExit = null;
        if (Cylinders is not { Hit: not 0 } cylinders) return;
        var program = _map.Program; program.ExpectCylinders();
        long record = cylinders.Owner switch { 0xf => 0x8009b6c4, 0x10 => 0x8009b6d4, _ => 0 };
        if (record == 0) return;
        short H(int offset) => program.Half(record + offset);
        int field = H(8), kind = H(14);
        if ((uint)kind > 4) throw new System.IO.InvalidDataException($"The object exit record {record:x8} has kind {kind}.");
        ObjectExit = new(H(0), H(2), H(4), H(6), field & 0x3fff, field & 0xc000, H(10), H(12), (WorldMapExitKind)kind);
        ShownName = H(12); Record = -1;
    }

    /// <summary>80090e14 (second half): circle in a shown exit -> 1, cross -> 4, triangle outside every exit and message
    /// region -> the bridge request (8009d804); else 0.</summary>
    public static int Input(int pressed, int shown, int message, out bool bridge)
    {
        bridge = false;
        if ((pressed & 0x20) != 0 && shown != -1) return 1;
        if ((pressed & 0x40) != 0) return 4;
        if ((pressed & 0x10) != 0 && message == -1 && shown == -1) bridge = true;
        return 0;
    }

    /// <summary>8008ef80..8008f034: the drawn heading turns from the saved one (+0x1832) toward the pad's by at most the step.</summary>
    public static int Turn(int heading, int saved, int step)
    {
        int difference = (short)heading - (saved & 0xffff);
        if (Math.Abs(difference) > 0x800) difference += difference < 0 ? 0x1000 : -0x1000;
        if (Math.Abs(difference) > step) heading = (saved & 0xffff) + (difference < 0 ? -step : step);
        return heading & 0xfff;
    }

    /// <summary>The emitter calls this frame's update made (80089160 start, 800894c8 stop), in order, with the arguments the
    /// oracle logs; the map's one emitter dispatch runs them (<see cref="WorldMapEncounters"/>). Converted call sites: states
    /// 3, 4, 2 and 0x10 and the boardings (8008ef4c, 8008ef54, 8008f208, 8008f218, 8008f248, 8008f258, 8008f5d0, 8008f5e4, 8008f630,
    /// 8008f640, 8008f674, 8008f67c, 8008e90c, 8008e9c4, 8008ea44, 8008ec08, 8008ec10, 8008ee28..8008ee60, 8008f838, 8008f840, 8008f8c0).</summary>
    public readonly List<WorldMapCutsceneCall> Calls = new();
    /// <summary>Emitter calls this frame that were refused rather than run, with their reason.</summary>
    public readonly List<string> Refused = new();
    public const string StaleSpray = "8008f248..8008f25c: the spray (group 3) starts at the scratch place 1f8000a8 the ship did not write this frame (no velocity, 8008f1d4 skipped 8008f1e8..8008f20c); its y 1f8000aa was written by no map routine since the scratch pad was the map's (the module's entry 80070cfc, the set-up 80071cdc, every task's init and slots 0..6's updates write none), so it holds the previous module's value";
    private (short X, short Z) _cells;
    /// <summary>The destination cells the last state-3 step's edge test left at 1f8000a8 / 1f8000ac (80094af8 / 80094b00).</summary>
    public (short X, short Z) StaleCells => _cells;
    /// <summary>1f8000aa as the map's routines last wrote it (the y of the place 1f8000a8), or null while no map routine has
    /// written it since the scratch pad became the map's (the init; a battle's return): every ship emitter start at 1f8000a8 writes
    /// it (<see cref="Emit(int, int, int)"/>), the flight's dust test (8008edf4) too; the draw task (slot 14, 800983a0 at
    /// 80071b14) writes 0 every frame (80098500) and the object tasks after it may write it again (<see cref="Drawn"/>).</summary>
    public int? ScratchY { get; private set; }
    /// <summary>The frame loop after the ship: the draw task's 800983a0 wrote 1f8000aa = 0; object tasks that run after it
    /// (slots 15..) leave it unknown (their writes, 80087798 / 800878bc / 80087b34 / 800887d0 / 800970b8 / 80093b70, are not kept).</summary>
    public void Drawn(bool objects) => ScratchY = objects ? null : 0;

    /// <summary>1f8000aa as the module before the map left it, at the map's entry (null: not known). From a field it is the
    /// last write of the field's model-surface collision, the RotTrans 8004a54c (swc2 at 8004a564, from 80083288 at 8008377c, its
    /// block 1f800080 from the scratch allocator 8007cd3c): IR3 of the last primitive's corner 2 sign-extended, so 0 or -1; a
    /// field with no model-surface actor (+4 bit 0x80) keeps the value of the module before it. The runner 80019acc, the loader
    /// and the decompressor 80032eb4 write none.</summary>
    public void EnterScratch(int? y) => ScratchY = y is int value ? (short)value : null;

    /// <summary>80089160(group, 1f8000a8, 1f8000a0): the hull's place (+0x28..+0x30 &gt;&gt; 12) and the angles (-(+0x70 &gt;&gt; 12), the
    /// heading +0x48, the camera roll 8009bd3c): +0x70 is only ever cleared (8008e1f0) and the playable map's roll is 0 (80091480).</summary>
    private void Emit(int group) => Emit(group, _pitch, Roll);

    /// <summary>80089160(group, 1f8000a8 = the hull's place &gt;&gt; 12, 1f8000a0 = the angles -(+0x70 &gt;&gt; 12), +0x48, 8009bd3c).</summary>
    private void Emit(int group, int pitch, int roll)
    {
        ScratchY = (short)(Y >> 12); _angles = ((short)-(pitch >> 12), (short)Heading, (short)roll);
        Calls.Add(new(WorldMapCutsceneRoutines.EmitterStart, [group, 1, (short)(X >> 12), (short)(Y >> 12), (short)(Z >> 12), 0x1f8000a0, (short)-(pitch >> 12), (short)Heading, (short)roll]));
    }

    /// <summary>One map frame. <paramref name="held"/> and <paramref name="pressed"/> are the retail pad words (8009cd4c,
    /// 8009bd10); <paramref name="camera"/> the camera heading 8009bd3a; <paramref name="surface"/> the map's draw clock the sea
    /// surface reads; <paramref name="travel"/> the campaign cells.</summary>
    public WorldMapShipEvent Frame(int held, int pressed, int camera, WorldMapSurfaceClock surface, WorldMapTravelState travel)
    {
        var result = WorldMapShipEvent.None; Frames++; Stepped = false; Ran = true; Calls.Clear(); Refused.Clear(); Messages.Clear(); MusicCalls.Clear();
        // A boarded hull that does not drive: type 3 waiting (status 2) and lifting (phase 8), or a type without a branch still
        // parked (phase 1, 8008eb30, registering its cylinder every frame with nobody emptying the list).
        if (Wait > 0 || State is 8 or 0 or 1) { ParkedFrame(travel, -1); return result; }
        if (State == 2) { result = FlightFrame(held, pressed, travel); Store(travel); return result; }
        if (State == 0x10) { result = LandingFrame(travel); Store(travel); return result; }
        if (State is >= 0x20 and <= 0x26 or 0x40) { result = UnderFrame(); Store(travel); return result; }
        int SteerAndReadInput()
        {
            int heading = Heading; bool steering = _rules.Steer(held, camera, ref heading, out int vx, out int vz); Heading = heading;
            if (steering) { _vx = vx; _vz = vz; }
            int input = Input(pressed, ShownName, Message, out bool bridge);
            if (bridge) result = WorldMapShipEvent.Bridge;
            if (input == 1)
            {
                if (ShownKind() == WorldMapExitKind.Dock) { BeginDock(); result = WorldMapShipEvent.Dock; }
                else result = WorldMapShipEvent.Exit;
            }
            return input;
        }
        if (State == 3)
        {
            // 80090e14.
            int input = SteerAndReadInput();
            if (input == 1) { }
            else if (input == 4)
            {
                // 8008eec4: a frame whose search fails does nothing else.
                int found = DisembarkSearch(_map, _rules, X, Z);
                if (found >= 0)
                {
                    State = 0x14; DisembarkHeading = found; Record = ShownName = Message = -1; _ground = _map.GroundHeight(X, Z);
                    // 8008ef00..8008ef58: the landing dust (group 2) at the hull, the wake (group 1) stopped.
                    Emit(2); Calls.Add(new(WorldMapCutsceneRoutines.EmitterStop, [1]));
                }
            }
            else
            {
                // 8008ef80..8008f034: turn the drawn heading toward the pad's from the saved one.
                Heading = Turn(Heading, travel.YggdrasilHeading, _rules.ShipTurn);
                if (WorldMapMover.Step(_map, _mover, X, Z, ref _vx, ref _vz, _speed << 12, out int nx, out int nz, out _cells))
                {
                    // 8008f0b4..8008f124: the hull 0x18000 above the ground at the step (80093978) is tested against the
                    // registered cylinders; inside one (hit 2) it stays.
                    int y = unchecked(_map.GroundHeight(nx, nz) + _rules.DrivingLift);
                    if (!Blocked(nx, nz, y)) { X = nx; Z = nz; Y = y; Lift = _rules.DrivingLift; }
                }
                ExitTest(); ObjectExits();
                Angles();   // 8008f174..8008f1ac: the hull draw's angles at 1f8000a0
                // 8008f1c4..8008f21c: a frame with a velocity (+0x38 | +0x40) starts the wake (group 1) at the hull, else stops it.
                bool moving = _vx != 0 || _vz != 0;
                if (moving) Emit(1); else Calls.Add(new(WorldMapCutsceneRoutines.EmitterStop, [1]));
                _vx = _vz = 0;
                // 8008f22c..8008f270: off the ship terrain the ship enters state 4 with the entry spray (effect 3): the wake stops
                // and group 3 starts at the place the scratch pad 1f8000a8 holds, the one 8008f1e8..8008f20c wrote this frame.
                if (_map.TerrainType(X, Z) != _rules.ShipTerrain)
                {
                    Calls.Add(new(WorldMapCutsceneRoutines.EmitterStop, [1]));
                    // A frame without a velocity (an arrival at rest off the ship terrain) did not write 1f8000a8 itself: x and z
                    // are the destination cells the mover's edge test 80094a5c left there (80094af8 / 80094b00), y (1f8000aa) the
                    // last write of any routine before (ScratchY).
                    if (moving) Emit(3);
                    else if (ScratchY is int y) Calls.Add(new(WorldMapCutsceneRoutines.EmitterStart, [3, 1, _cells.X, y, _cells.Z, 0x1f8000a0, (short)-(_pitch >> 12), (short)Heading, (short)Roll]));
                    else Refused.Add($"{StaleSpray}: x {_cells.X}, z {_cells.Z} (80094a5c's destination cells), y unknown");
                    State = 4; Spray = _rules.SeaSpray;
                }
            }
        }
        else if (State == 4)
        {
            // 8008f274: the same pad read; circle in a shown exit docks or hands over as in state 3; cross does not disembark.
            if (SteerAndReadInput() != 1)
            {
                // 8008f2ec..8008f36c the turn, 8008f374..8008f40c the step with its retry.
                Heading = Turn(Heading, travel.YggdrasilHeading, _rules.ShipTurn);
                bool accepted = WorldMapMover.Step(_map, _mover, X, Z, ref _vx, ref _vz, _speed << 12, out int nx, out int nz);
                // 8008f418..8008f4ec: the hull rides 0x18000 above the sea surface (80093a5c) whether or not it moved; an
                // accepted step that no registered cylinder stops (8008c040, the hull 0x18000 above the surface) moves it,
                // and a step with a velocity calls the encounter step.
                Lift = _rules.DrivingLift;
                if (accepted && !Blocked(nx, nz, unchecked(Sea(surface, nx, nz) + _rules.DrivingLift))) { X = nx; Z = nz; Stepped = _vx != 0 || _vz != 0; }
                Y = unchecked(Sea(surface, X, Z) + _rules.DrivingLift);
                // 8008f4f0..8008f534: the saved place, the exit test (group 2) and the moving objects' exits (8008e078).
                ExitTest(); ObjectExits();
                Angles();   // 8008f538..8008f570: the hull draw's angles at 1f8000a0
                // 8008f588..8008f648: the spray counts down; a frame without a velocity ends the wake and the spray.
                // 8008f588..8008f5e8: while it lasts the spray (group 3) starts at the hull, then stops; 8008f5ec..8008f648 a
                // frame with a velocity starts the wake at sea (group 4), else stops it and the spray.
                if (--Spray <= 0) { Spray = 0; Calls.Add(new(WorldMapCutsceneRoutines.EmitterStop, [3])); } else Emit(3);
                if (_vx == 0 && _vz == 0) { Calls.Add(new(WorldMapCutsceneRoutines.EmitterStop, [4])); Spray = 0; } else Emit(4);
                _vx = _vz = 0;
                // 8008f63c..8008f68c: the terrain test reads the mover's output (scratch 1f800090): the destination, or after a
                // second refusal the second slide vector. On the ship terrain the ship returns to state 3.
                if (_map.TerrainType(nx, nz) == _rules.ShipTerrain)
                {
                    // 8008f674..8008f68c: back on the ship terrain the spray and the wake at sea stop.
                    Calls.Add(new(WorldMapCutsceneRoutines.EmitterStop, [3])); Calls.Add(new(WorldMapCutsceneRoutines.EmitterStop, [4])); State = 3;
                }
                // 8008f66c / 8008f688 -> 8008ec44: the frame's end empties the cylinder list (8009bd04 = 0); the objects that
                // run after the ship register again before its next test.
                if (Cylinders != null) Cylinders.Count = 0;
            }
        }
        else if (State == 0xc) RiseStep();
        else if (State == 0x14)
        {
            // 8008f8d0: sink to the ground, then hand the party to its Gears (messages 1:3, 4:3, 2:3/5:3, 3:3/6:3), clear the
            // aboard and resume bits (8008f9ac) and reset the encounter timers (80075228); the ship parks in state 1.
            Y = unchecked(Y - _rules.Descent); Lift = Y - _ground;
            // Landed (8008f8e4..8008f9bc) with no emitter call: the landing dust (group 2) is stopped only by the dock's descent
            // (8008f9f4, state 0x20).
            if (_ground >= Y) { Messages.Add((8, 0xa)); Y = _ground; Lift = 0; State = 1; Riders = 0; PartsHidden = false; travel.Flags = (ushort)(travel.Flags & 0x3fff); result = WorldMapShipEvent.Disembarked; }
        }
        // 80090620: the campaign's saved cells follow the ship in every state.
        Store(travel);
        return result;
    }
}

/// <summary>
/// The party's trail 8009cec4: 32 records of 0x14 bytes (place, heading +0x10) and the cursor 8009d154, one for the map. The
/// player task's init fills every record with its place (8008a494..8008a4dc, every travel mode); a riding leader's Gear init
/// (8008c63c..8008c684) and its walk-out end (8008d2c4..8008d330) fill it again; each accepted step with a velocity of the
/// leader on foot (8008aa88..8008aae0) or in its Gear (8008cbc0..8008cc18) writes the next record. The party members on foot
/// (tasks 2 and 3, 8008b644) and in their Gears (tasks 5 and 6, 8008d794) stand <see cref="WorldMapControlRules.FollowerSpacing"/>
/// records behind the cursor.
/// </summary>
public sealed class WorldMapPartyTrail
{
    private readonly (int X, int Z, int Heading)[] _records;
    public int Cursor { get; private set; }

    public WorldMapPartyTrail(WorldMapControlRules rules, int x, int z, int heading)
    {
        if (rules.Trail is <= 0 or > 64 || (rules.Trail & (rules.Trail - 1)) != 0) throw new InvalidOperationException("The installed map has no party trail.");
        _records = new (int, int, int)[rules.Trail]; Fill(x, z, heading);
    }

    public int Length => _records.Length;
    public (int X, int Z, int Heading) Record(int index) => _records[index & (_records.Length - 1)];

    /// <summary>Every record at one place, the cursor at 0.</summary>
    public void Fill(int x, int z, int heading) { Cursor = 0; Array.Fill(_records, (x, z, heading & 0xffff)); }

    /// <summary>The cursor moves on and the record there takes the place.</summary>
    public void Advance(int x, int z, int heading) { Cursor = (Cursor + 1) & (_records.Length - 1); _records[Cursor] = (x, z, heading & 0xffff); }

    /// <summary>The record <paramref name="behind"/> records back from the cursor.</summary>
    public (int X, int Z, int Heading) Behind(int behind) => _records[(Cursor - behind) & (_records.Length - 1)];
}

/// <summary>The vanish of a parked Gear task that message 8 sends into the ship (task 4: 8008d01c..8008d0f4; tasks 5 and 6:
/// 8008da7c..8008db54, the same code): phase 0x18 skips the effect for character 7 (+0x22 = 1, phase 0x1a), otherwise starts
/// effect group task + 1 (80089160) at the task's place in map units (+0x28..+0x30 shifted down by 12) and counts +0x22 = 8;
/// phase 0x19 hides the task at the end of the count (+0x24 = 1) and counts 0x10; phase 0x1a at its end poses the sprite 3
/// (800245d8), hides it and enters phase 2 (aboard).</summary>
internal static class WorldMapGearVanish
{
    public static void Step(ref int state, ref int countdown, ref bool hidden, ref int pose, bool sprite, int identity, int task, int x, int y, int z, Action<int, int, int, int>? burst)
    {
        switch (state)
        {
            case 0x18:
                if (identity == 7) { countdown = 1; state = 0x1a; return; }
                burst?.Invoke(task + 1, x >> 12, y >> 12, z >> 12); countdown = 8; state = 0x19; return;
            case 0x19:
                if (--countdown > 0) return;
                hidden = true; countdown = 0x10; state = 0x1a; return;
            case 0x1a:
                if (--countdown > 0) return;
                // 800245d8 on a task whose init made no sprite (+0x4c = 0, cleared by 800976c8) reads the word at address 0x48 (800245ec),
                // inside the COP0 debug-break vector 0x40..0x5f, which neither the kernel (psx-spx: not used by the kernel) nor any
                // code of the executable, its start-up 80019524 (bss 8005_92b8.. only), the map, field or battle module writes. Zero
                // there stores 0 at word 0x64 and returns (800245fc): no state of the map's. Its value at run time is the BIOS
                // reset's, which no disc file holds; the model takes the zero branch.
                if (sprite) pose = 3;
                hidden = true; state = 2; return;
            default: throw new InvalidOperationException($"Gear task {task} phase {state:x} is not part of the vanish.");
        }
    }
}

/// <summary>
/// The player's Gear task (4: init 8008c530, update 8008c844). After the party leaves the Yggdrasil, state 0x30 places the
/// Gear at the saved ship position facing the disembark heading, 0x31 walks it 0x60 units out (8008bec8), 0x32 makes it
/// the party's mover (travel mode 2, 8008d340), and state 1 drives it with the pad (80090c68, mover 80095414 row 2,
/// encounter step 8007528c on every accepted step with a velocity, exit group 1) while the leader rides; while the leader
/// walks the same state is the parked branch 8008cca4 (pose 3, place kept). Circle within the parked ship's cylinder starts
/// the re-board (states 8..12 and 2).
/// </summary>
public sealed partial class WorldMapGear
{
    private readonly WorldMapPackage _map;
    private readonly WorldMapControlRules _rules;
    public int X { get; private set; }
    public int Z { get; private set; }
    /// <summary>+0x2c (20.12, y down): the ground at its place at the init (8008c4ac, 8008c4e8, 8008c5ec; 0 for a Gear left in a
    /// field, 8008c454) and after each walk step (8008bec8: 8008bfac); a driving step the mover accepts takes the mover's height,
    /// the ground at the destination - 0x4000 (80095538..80095544, 8008cb88..8008cb9c). The camera follows it (8009d560).</summary>
    public int Y { get; private set; }
    public int Heading { get; private set; }
    public int State { get => _state; private set => _state = value; }
    private int _state = 0x30, _countdown, _message, _pose;
    private bool _hidden;
    /// <summary>+0x24: the model is not drawn (a Gear left in a field, 8008c44c; a rider inside the Yggdrasil, 8008cf1c).</summary>
    public bool Hidden { get => _hidden; private set => _hidden = value; }
    /// <summary>+0x22: the vanish's countdown (phases 0x19 / 0x1a).</summary>
    public int Countdown => _countdown;
    /// <summary>False for a task revived by a message after its init ended it (8008c400): 8008c28c never made its sprite.</summary>
    public bool HasSprite { get; private set; } = true;
    /// <summary>80089160(group, place, 0): the vanish's effect group at the place (map units).</summary>
    public Action<int, int, int, int>? Burst { get; set; }
    public int ShownName { get; private set; } = -1;
    public int Message { get; private set; } = -1;
    public int Record { get; private set; } = -1;
    /// <summary>This frame's pad read 80090c68 ended in 80090a18 (state 1, no circle request), which raises the L2+R2 request.</summary>
    public bool PadRead { get; private set; }
    /// <summary>Accepted steps with a velocity: each is one call of the encounter step.</summary>
    public int Steps { get; private set; }
    /// <summary>The sprite animation +0xaf: 8008c28c starts it at 0 riding, 3 parked; riding 0 standing / 1 moving
    /// (8008ca2c..8008ca78); parked 3 (8008cca4).</summary>
    public int Pose { get => _pose; private set => _pose = value; }
    /// <summary>The trail emitters of state 1 (8008ca04..8008ca88: moving, place x, y, z in 20.12, heading), bound by the map's
    /// owner (<see cref="WorldMapEncounters.GearTrail"/>).</summary>
    public Action<bool, int, int, int, int>? TrailEmitters { get; set; }
    private int _vx, _vz, _targetX, _targetZ;
    private readonly WorldMapShip? _ship;
    private readonly WorldMapPartyTrail _trail;
    /// <summary>The cylinder list 8009be6c the Gear's steps are tested against (the parked ship registers its own there); its
    /// last test's hit is what the next circle reads (80090d84).</summary>
    public WorldMapCylinders Cylinders => _ship?.Cylinders ?? (_own ??= new WorldMapCylinders());
    private WorldMapCylinders? _own;

    private WorldMapGear(WorldMapShip? ship, WorldMapPartyTrail trail, WorldMapPackage map, WorldMapControlRules rules)
    {
        _map = map; _rules = rules; _ship = ship; _trail = trail;
    }

    /// <summary>8008c5b8..8008c688: an arrival in travel mode 1..3 with party slot 0 in its Gear (+0x22b1 == 1) starts the
    /// Gear in state 1 at the arrival place with the party heading 8009c584 and fills the trail there.</summary>
    public WorldMapGear(WorldMapPackage map, WorldMapControlRules rules, WorldMapShip? parked, WorldMapPartyTrail trail, WorldMapArrivalPlace place) : this(parked, trail, map, rules)
    {
        X = place.X; Z = place.Z; Heading = place.Heading & 0xffff; State = 1; Y = map.GroundHeight(X, Z);
        _trail.Fill(X, Z, Heading);
    }

    /// <summary>8008c364 for a slot not in its Gear (8008c530 in travel mode 1): a Gear on the map (variable word 21 + 3 * slot
    /// at least 0x400, 8008c464) stands at its saved place, one left in a field (8008c408 with a Gear) is hidden at the origin;
    /// both keep the saved heading +0x1826 + 2 * slot. Phase 0 runs the update's phase-1 code (table 800707cc).</summary>
    public static WorldMapGear Parked(WorldMapPackage map, WorldMapControlRules rules, WorldMapShip? ship, WorldMapPartyTrail trail, int x, int z, int heading, bool hidden) =>
        new(ship, trail, map, rules) { X = x, Z = z, Y = hidden ? 0 : map.GroundHeight(x, z), Heading = heading & 0xffff, State = 1, Hidden = hidden, Pose = 3 };

    /// <summary>80097770 to a task whose init ended it (8008c364 returned 3 through 8008c400, which left +0x24 = 1 and the place
    /// 0 at 8008c44c..8008c460; the init went on to store the saved heading +0x1826, 8008c568): the message revives it in
    /// status 1 with no sprite (+0x4c cleared by 800976c8).</summary>
    public static WorldMapGear Revived(WorldMapPackage map, WorldMapControlRules rules, WorldMapShip? ship, WorldMapPartyTrail trail, int heading) =>
        new(ship, trail, map, rules) { State = 1, Hidden = true, Heading = heading & 0xffff, HasSprite = false, Pose = -1 };

    /// <summary>8008c6ec, the resume after a battle: 8008c364 placed the task again (place, +0x24) and made its sprite at
    /// <paramref name="pose"/>; phase, heading and velocity are kept.</summary>
    /// <remarks>8008c364 again: +0x2c the ground at the place (8008c4ac / 8008c4e8 / 8008c5ec), 0 for a Gear left in a field (8008c454).</remarks>
    public void Resume(int x, int z, bool hidden, int pose, bool inField = false) { X = x; Z = z; Y = inField ? 0 : _map.GroundHeight(x, z); Hidden = hidden; Pose = pose; HasSprite = true; }

    /// <summary>80097770: a message is taken only while none is pending (8008c87c reads and clears it); message 8 names the
    /// ship the vanish goes into.</summary>
    public bool Send(int message, WorldMapShip target)
    {
        if (_message != 0) return false;
        if (target != _ship) throw new InvalidOperationException("The leader's Gear is sent into a ship other than the parked one.");
        _message = message; return true;
    }

    /// <summary>80075d4c: a parked Gear task is moved to its member when the slot boards (place +0x28..+0x30 from task 1 and
    /// +0x58, not the heading +0x48) and drawn again (+0x24 = 0); its phase and the trail stay as they were.</summary>
    public void Board(int x, int y, int z)
    {
        if (State != 1) throw new InvalidOperationException($"A map Gear in state {State:x} cannot be boarded.");
        // 80075d90..80075da8: task 1's +0x28..+0x30, its height included.
        X = x; Y = y; Z = z; Hidden = false;
    }

    /// <summary>Travel mode once the Gear has the party (8008d340); 0 before.</summary>
    public int TravelMode => State == 1 ? 2 : 0;

    /// <summary>The trail record a party Gear <paramref name="behind"/> records back stands on.</summary>
    public (int X, int Z, int Heading) Trail(int behind) => _trail.Behind(behind);

    private void ExitTest() => (ShownName, Message, Record) = _map.ExitShown(1, X, Z);

    /// <summary>800941c4 from a place to a target: the heading (ratan2 + 0x400) and the unit velocity along it.</summary>
    internal static (int Heading, int Vx, int Vz) Aim(WorldMapControlRules rules, int x, int z, int tx, int tz)
    {
        int heading = (rules.Arctangent.Atan2(tz - z, tx - x) + 0x400) & 0xfff;
        return (heading, BattlingMath.Sin(heading), -BattlingMath.Cos(heading));
    }

    /// <summary>8008bec8: each axis steps by the task's speed +0x4a / 2 until it is within reach of the target (map units);
    /// true when both are.</summary>
    internal static bool Walk(WorldMapControlRules rules, int speed, ref int x, ref int z, int vx, int vz, int targetX, int targetZ)
    {
        int half = speed / 2, reached = 0;
        if (Math.Abs(targetX - (x >> 12)) < rules.Arrive) reached |= 1; else x = unchecked(x + vx * half);
        if (Math.Abs(targetZ - (z >> 12)) < rules.Arrive) reached |= 2; else z = unchecked(z + vz * half);
        x &= (1 << 27) - 1; z &= (1 << 27) - 1;
        return reached == 3;
    }

    /// <summary>80090c68 (second half): circle with a cylinder hit (8009d738) -> 3 (re-board), circle in a shown exit -> 1;
    /// triangle outside every exit and message region requests the main menu (8009d804); else 0.</summary>
    public static int Input(int pressed, int shown, int message, bool cylinder, out bool menu)
    {
        menu = false;
        if ((pressed & 0x20) != 0) { if (cylinder) return 3; if (shown != -1) return 1; }
        if ((pressed & 0x10) != 0 && message == -1 && shown == -1) menu = true;
        return 0;
    }

    /// <summary>One map frame (task 4 runs before tasks 5..7). Returns true when the frame's step calls the encounter step
    /// (8008cc14). <paramref name="confirm"/> is set when circle asks to enter the shown exit (80090d6c..80090da8 -> 8008c9b4).
    /// <paramref name="followers"/> are the party Gears of slots 1 and 2 riding with the leader (null for a slot that does not
    /// ride) and <paramref name="present"/> has bit n set for an occupied party slot n (character id not 0xff): the re-board
    /// hands them its message.</summary>
    public bool Frame(int held, int pressed, int camera, WorldMapTravelState travel, out bool confirm, WorldMapGearFollower?[]? followers = null, int present = 0, int riding = -1, WorldMapPartyMember?[]? members = null, Func<int, WorldMapGearFollower>? revive = null, int identity = -1)
    {
        confirm = false; PadRead = false;
        // 8008c87c..8008c92c: messages 3 (the descent's walk-out), 4 (the leader in), 7 (a party Gear in), 8 (the vanish).
        TakeMessage();
        if (PartyPhase()) return false;
        // 8008c95c..8008c968: phase 1 with the leader's in-Gear byte clear is the parked branch 8008cca4: pose 3 once, the
        // trail group 0x2c stopped then.
        if (State is 0 or 1 && (riding & 1) == 0)
        {
            if (Pose != 3) { Pose = 3; TrailEmitters?.Invoke(false, X, 0, Z, Heading); }
            return false;
        }
        switch (State)
        {
            case 0x30:
            {
                if (_ship == null) throw new InvalidOperationException("A map Gear walks out only of a parked Yggdrasil.");
                // 8008d194: the saved ship position (8008dff4) and the ship's +0x78; aim 0x60 units out (800941c4).
                X = (short)travel.YggdrasilX << 12; Z = (short)travel.YggdrasilZ << 12; Hidden = false;
                int heading = _ship.DisembarkHeading;
                int tx = X + BattlingMath.Sin((short)heading) * _rules.GearWalkOut, tz = Z - BattlingMath.Cos((short)heading) * _rules.GearWalkOut;
                (Heading, _vx, _vz) = Aim(_rules, X, Z, tx, tz);
                _targetX = tx >> 12; _targetZ = tz >> 12; State = 0x31;
                goto case 0x31;
            }
            case 0x31:
            {
                int x = X, z = Z; bool reached = Walk(_rules, _rules.GearSpeed, ref x, ref z, _vx, _vz, _targetX, _targetZ); X = x; Z = z; Y = _map.GroundHeight(X, Z);
                if (reached) { _vx = _vz = 0; State = 0x32; }
                return false;
            }
            case 0x32:
                // 8008d2c4: the trail starts here, every record at the Gear, and the Gear becomes the party's mover.
                _trail.Fill(X, Z, Heading);
                State = 1; return false;
            case 0 or 1:
            {
                int heading = Heading; bool steering = _rules.Steer(held, camera, ref heading, out int vx, out int vz); Heading = heading;
                if (steering) { _vx = vx; _vz = vz; }
                int input = Input(pressed, ShownName, Message, Cylinders.Hit != 0, out _);
                // 8008c9cc / 8008c9b4: the re-board and the exit request skip the step and end the frame (8008cc94 empties the
                // cylinder list); neither reaches 80090a18.
                if (input == 3) { State = 8; Cylinders.Count = 0; return false; }
                if (input == 1) { confirm = true; Cylinders.Count = 0; return false; }
                // 8008ca04..8008ca88: no velocity stops the leader Gear's trail emitters (animation 0), a velocity runs 8008c1dc at
                // the place (animation 1).
                Pose = _vx != 0 || _vz != 0 ? 1 : 0;
                TrailEmitters?.Invoke(_vx != 0 || _vz != 0, X, _map.GroundHeight(X, Z), Z, Heading);
                PadRead = true;
                bool stepped = false;
                if (WorldMapMover.Step(_map, 2, X, Z, ref _vx, ref _vz, _rules.GearSpeed << 12, out int nx, out int nz))
                {
                    // 8008cb28..8008cb80: the destination at its ground height (the mover's 80093978) against the cylinders; the
                    // hit's entry of 8009b180 (+3 for the Yggdrasil's own, owner 7) decides whether the Gear moves.
                    _map.Program.ExpectCylinders();
                    int ny = unchecked(_map.GroundHeight(nx, nz) - 0x4000);
                    Cylinders.Test(_map, nx, ny, nz, _rules.GearRadius, _rules.GearHeight);
                    if (_rules.CylinderMoves[Cylinders.Owner == 7 ? Cylinders.Hit + 3 : Cylinders.Hit])
                    {
                        X = nx; Z = nz; Y = ny;
                        // 8008cbc0..8008cc18: a step with a velocity advances the trail before the encounter step.
                        if (_vx != 0 || _vz != 0) { stepped = true; Steps++; _trail.Advance(X, Z, Heading); }
                    }
                }
                else
                {
                    // 8008cc24..8008cc40: a refused step tests the Gear's own place.
                    _map.Program.ExpectCylinders();
                    Cylinders.Test(_map, X, Y, Z, _rules.GearRadius, _rules.GearHeight);
                }
                ExitTest(); _vx = _vz = 0; Cylinders.Count = 0;
                return stepped;
            }
            case 8:
            case 9:
            {
                // 8008cd04 / 8008cd8c: party slot 1, then 2. An empty slot (id 0xff) is passed. A slot in its Gear (in-Gear byte
                // 1) gets message 1 for its Gear (walk into the ship, its +6 the hit's owner), retried until taken. A slot on foot
                // (8008cd5c / 8008cde4): its member (task 2 / 3) gets message 1 and the hit's owner as its +6, its Gear task
                // (5 / 6) message 8, neither retried, and the phase moves on.
                int slot = State - 7;
                if ((present & (1 << slot)) == 0) { State++; return false; }
                if (_ship == null || Cylinders.Owner != 7) throw new InvalidOperationException($"The re-board's cylinder belongs to task {Cylinders.Owner}, not the Yggdrasil (7).");
                bool slotRides = riding < 0 ? followers?[slot - 1] != null : (riding & (1 << slot)) != 0;
                if (slotRides)
                {
                    if (followers?[slot - 1] is not { } follower) throw new InvalidOperationException($"Party slot {slot} rides a Gear task that does not live.");
                    if (follower.Send(1, _ship)) State++;
                    return false;
                }
                if (members?[slot - 1] is not { } member) throw new InvalidOperationException($"Re-boarding with party slot {slot} on foot needs its member task {1 + slot} (8008cd5c).");
                // 8008cd7c: a Gear task its init ended (8008c364 returned 3) is revived by the message (80097770: status 1).
                var parked = followers?[slot - 1] ?? revive?.Invoke(slot) ?? throw new InvalidOperationException($"Party slot {slot}'s Gear task {4 + slot} cannot be revived.");
                member.Send(1); member.Target = _ship; parked.Send(8, _ship);
                State++;
                return false;
            }
            case 0xa:
            {
                // 8008ce14: aim at the ship (800941c4 toward task [8009bd60] +0x28), then walk in the same frame.
                var ship = _ship!;
                (Heading, _vx, _vz) = Aim(_rules, X, Z, ship.X, ship.Z);
                _targetX = ship.X >> 12; _targetZ = ship.Z >> 12; Pose = 1; State = 0xb;   // 8008ce74: animation 1
                goto case 0xb;
            }
            case 0xb:
            {
                // 8008ce8c: 8008bec8 until both axes are within reach; the party's place 8009d55c follows; 8008cef0 runs the trail
                // group 0x2c at the new place.
                int x = X, z = Z; bool reached = Walk(_rules, _rules.GearSpeed, ref x, ref z, _vx, _vz, _targetX, _targetZ); X = x; Z = z; Y = _map.GroundHeight(X, Z);
                if (reached) State = 0xc;
                TrailEmitters?.Invoke(true, X, _map.GroundHeight(X, Z), Z, Heading);
                return false;
            }
            case 0xc:
                // 8008cf00: message 4 to the ship; once it is taken the Gear is hidden aboard (phase 2), group 0x2c stopped (8008cf24).
                if (_ship!.Send(4)) { Hidden = true; State = 2; TrailEmitters?.Invoke(false, X, 0, Z, Heading); }
                return false;
            case 2:
                // 8008ccd4: aboard, the Gear keeps the ship's place and heading (task 7 runs after it: last frame's).
                X = _ship!.X; Z = _ship.Z; Heading = _ship.Heading;
                return false;
            case 0x18 or 0x19 or 0x1a:
                // 8008d01c..8008d0f4: the vanish (character byte 8006f368 = party slot 0).
                WorldMapGearVanish.Step(ref _state, ref _countdown, ref _hidden, ref _pose, HasSprite, identity, 4, X, Hidden ? 0 : _map.GroundHeight(X, Z), Z, Burst);
                return false;
            default: throw new InvalidOperationException($"Map Gear state {State:x} is not converted.");
        }
    }
}

/// <summary>
/// A party Gear (tasks 5 and 6, update 8008d678): message 3 starts it in state 0x30 like the leader (8008dbb8: the saved ship
/// cells, the ship's +0x78, aim 0x60 out) but its first walk step comes on the next frame (8008dc64); 0x31 walks (8008bec8),
/// 0x32 enters state 1, where a riding slot stands on the trail record +0x58 behind the cursor (8008d794..8008d888) and a
/// walking slot's Gear stays parked (8008d88c: pose 3). Message 1 (the leader's re-board) walks it into the ship (8..10, 2).
/// </summary>
public sealed partial class WorldMapGearFollower
{
    private readonly WorldMapControlRules _rules;
    private readonly WorldMapShip? _ship;
    private readonly WorldMapPartyTrail _trail;
    /// <summary>+0x58: the records behind the cursor it stands on (8008d438 / 8008ddb4 set 0xf / 0x1f; 80075d4c copies its party
    /// member's when the slot boards on foot).</summary>
    public int Spacing { get; private set; }
    public int X { get; private set; }
    public int Z { get; private set; }
    public int Heading { get; private set; }
    public int State { get => _state; private set => _state = value; }
    private int _state = 0x30, _countdown, _pose;
    private bool _hidden;
    /// <summary>+0x24 (see <see cref="WorldMapGear.Hidden"/>).</summary>
    public bool Hidden { get => _hidden; private set => _hidden = value; }
    /// <summary>False for a task revived by message 8 after its init ended it (<see cref="Revived"/>).</summary>
    public bool HasSprite { get; private set; } = true;
    private int _vx, _vz, _targetX, _targetZ, _message;
    private WorldMapShip? _target;

    public WorldMapGearFollower(WorldMapControlRules rules, WorldMapShip? ship, WorldMapPartyTrail trail, int task, int? spacing = null)
    {
        if (task is not (5 or 6) || rules.FollowerSpacing.Length != 2) throw new InvalidOperationException($"Task {task} is not a converted party Gear.");
        _rules = rules; _ship = ship; _trail = trail; Spacing = spacing ?? rules.FollowerSpacing[task - 5]; Task = task;
    }

    public int Task { get; }
    /// <summary>8008d820 / 8008d84c / 8008d8ac: the trail emitter group task + 0x28.</summary>
    public int Group => Task + 0x28;
    /// <summary>The sprite animation +0xaf (8008c28c: 0 riding, 3 parked; 8008d7fc..8008d848 riding 0 / 1; 8008d88c parked 3).</summary>
    public int Pose { get => _pose; private set => _pose = value; }
    /// <summary>+0x5c: the saved heading the init read (+0x1826 + 2 * slot, 8008d458); the trail emitter's direction.</summary>
    public int Direction { get; set; }
    /// <summary>+0x22: the vanish's countdown (phases 0x19 / 0x1a).</summary>
    public int Countdown => _countdown;
    /// <summary>The trail emitter calls (group, moving, place x, y, z, direction), as <see cref="WorldMapPartyMember.Emitters"/>.</summary>
    public Action<int, bool, int, int, int, int>? Emitters { get; set; }
    /// <summary>80089160(group, place, 0): the vanish's effect group started at the place (map units).</summary>
    public Action<int, int, int, int>? Burst { get; set; }
    /// <summary>80093978: the height +0x2c of a parked task drawn on the map (8008c4ac; a hidden one keeps 0, 8008c454), which
    /// the vanish's effect reads.</summary>
    public Func<int, int, int>? Ground { get; set; }

    /// <summary>8008d45c..8008d4b4 (task 5; 8008dd6c task 6): an arrival in travel mode 1..3 with the slot in its Gear starts
    /// the party Gear in state 1 at the arrival place with the party heading; its update then stands it on the trail.</summary>
    public WorldMapGearFollower(WorldMapControlRules rules, WorldMapShip? ship, WorldMapPartyTrail trail, int task, WorldMapArrivalPlace place) : this(rules, ship, trail, task)
    {
        X = place.X; Z = place.Z; Heading = place.Heading & 0xffff; State = 1;
    }

    /// <summary>8008c364 for a slot not in its Gear, as <see cref="WorldMapGear.Parked"/> (saved heading +0x1828 / +0x182a).</summary>
    public static WorldMapGearFollower Parked(WorldMapControlRules rules, WorldMapShip? ship, WorldMapPartyTrail trail, int task, int x, int z, int heading, bool hidden) =>
        new(rules, ship, trail, task) { X = x, Z = z, Heading = heading & 0xffff, State = 1, Hidden = hidden, Pose = 3, Direction = heading & 0xffff };

    /// <summary>As <see cref="WorldMapGear.Revived"/> for task 5 or 6 (8008d3f0 / 8008dd6c go on after 8008c364 returned 3:
    /// the saved heading +0x1828 / +0x182a, 8008d428).</summary>
    public static WorldMapGearFollower Revived(WorldMapControlRules rules, WorldMapShip? ship, WorldMapPartyTrail trail, int task, int heading) =>
        new(rules, ship, trail, task) { State = 1, Hidden = true, Heading = heading & 0xffff, Direction = heading & 0xffff, HasSprite = false, Pose = -1 };

    /// <summary>80075d4c: as <see cref="WorldMapGear.Board"/> for a party Gear (task 5 or 6), from its party member (task 2 or
    /// 3): its place and its +0x58, the member's trail spacing.</summary>
    public void Board(int x, int z, int spacing)
    {
        if (State != 1) throw new InvalidOperationException($"A party Gear in state {State:x} cannot be boarded.");
        X = x; Z = z; Hidden = false; Spacing = spacing;
    }

    /// <summary>Aboard (phase 2, 8008d8bc) the task stands on the ship's place until message 3 starts its walk-out.</summary>
    internal void StandAboard(WorldMapShip ship) { X = ship.X; Z = ship.Z; Heading = ship.Heading; }

    /// <summary>8008d520 / 8008de9c, as <see cref="WorldMapGear.Resume"/>.</summary>
    public void Resume(int x, int z, bool hidden, int pose) { X = x; Z = z; Hidden = hidden; Pose = pose; HasSprite = true; }

    /// <summary>80097770: message 1 names the ship to walk into (its +6); message 8 (the leader's re-board while this slot
    /// walks, 8008cd7c) sends the parked Gear into the ship by itself. False while a message is pending.</summary>
    public bool Send(int message, WorldMapShip target)
    {
        if (_message != 0) return false;
        _message = message; _target = target; return true;
    }

    /// <summary>One update (8008d678). <paramref name="inGear"/> is the slot's in-Gear byte (8008d778), <paramref
    /// name="identity"/> its character (8008da7c).</summary>
    public void Frame(WorldMapTravelState travel, bool inGear = true, int identity = -1)
    {
        // 8008d6a4..8008d74c: message 1 starts the walk into the named ship (phase 8), 2 the step out (0x20), 3 the walk-out of
        // the hull (0x30), 4 the slot in (0x40), 5 the walk to the leader's Gear (0x10), 8 the vanish (0x18).
        TakeMessage();
        if (PartyPhase()) return;
        switch (State)
        {
            case 0x18 or 0x19 or 0x1a:
                // 8008da7c..8008db54: the vanish (character byte 8006f364 + task = the slot's).
                WorldMapGearVanish.Step(ref _state, ref _countdown, ref _hidden, ref _pose, HasSprite, identity, Task, X, Hidden ? 0 : Ground?.Invoke(X, Z) ?? 0, Z, Burst);
                return;
            case 0x30:
            {
                if (_ship == null) throw new InvalidOperationException("A party Gear walks out only of a parked Yggdrasil.");
                X = (short)travel.YggdrasilX << 12; Z = (short)travel.YggdrasilZ << 12; int heading = _ship.DisembarkHeading; Hidden = false;
                int tx = X + BattlingMath.Sin((short)heading) * _rules.GearWalkOut, tz = Z - BattlingMath.Cos((short)heading) * _rules.GearWalkOut;
                (Heading, _vx, _vz) = WorldMapGear.Aim(_rules, X, Z, tx, tz);
                _targetX = tx >> 12; _targetZ = tz >> 12; Pose = 1; State = 0x31; return;   // 8008dc58: animation 1
            }
            case 0x31:
            {
                int x = X, z = Z; bool reached = WorldMapGear.Walk(_rules, _rules.GearSpeed, ref x, ref z, _vx, _vz, _targetX, _targetZ); X = x; Z = z;
                if (reached) { _vx = _vz = 0; Pose = 0; State = 0x32; }   // 8008dc84: animation 0
                return;
            }
            case 0x32: State = 1; return;
            case 0 or 1:
            {
                // 8008d778..8008d8b8: a riding slot stands on the trail record +0x58 behind the cursor (the same place: animation
                // 0, group stopped; another: animation 1 and 8008c1dc at the old place); a walking slot's Gear stays parked (pose 3
                // once, group stopped then).
                if (!inGear)
                {
                    if (Pose != 3) { Pose = 3; Emitters?.Invoke(Group, false, X, 0, Z, Direction); }
                    return;
                }
                var (rx, rz, rh) = _trail.Behind(Spacing);
                if (rx == X && rz == Z) { if (Pose != 0) { Pose = 0; Emitters?.Invoke(Group, false, X, 0, Z, Direction); } }
                else { Pose = 1; Emitters?.Invoke(Group, true, X, 0, Z, Direction); }
                (X, Z, Heading) = (rx, rz, rh); return;
            }
            case 8:
            {
                // 8008d8ec: aim at the named ship, then walk in the same frame (8008d934).
                var ship = _target!;
                (Heading, _vx, _vz) = WorldMapGear.Aim(_rules, X, Z, ship.X, ship.Z);
                _targetX = ship.X >> 12; _targetZ = ship.Z >> 12; Pose = 1; State = 9;
                goto case 9;
            }
            case 9:
            {
                int x = X, z = Z; bool reached = WorldMapGear.Walk(_rules, _rules.GearSpeed, ref x, ref z, _vx, _vz, _targetX, _targetZ); X = x; Z = z;
                if (reached) State = 0xa;
                Emitters?.Invoke(Group, true, X, 0, Z, Direction);   // 8008d95c: 8008c1dc at the new place
                return;
            }
            case 0xa:
                // 8008d96c: message 4 to the ship; once taken the Gear is hidden aboard and its group stopped.
                if (_target!.Send(4)) { Hidden = true; State = 2; Emitters?.Invoke(Group, false, X, 0, Z, Direction); }
                return;
            case 2:
                // 8008d8bc: aboard, the ship's place and heading (task 7 runs after it).
                var aboard = _target ?? _ship ?? throw new InvalidOperationException("A party Gear aboard has no ship.");
                X = aboard.X; Z = aboard.Z; Heading = aboard.Heading; return;
            default: throw new InvalidOperationException($"Party Gear state {State:x} is not converted.");
        }
    }
}
