// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Xeno.Battling;

namespace Xeno;

/// <summary>Rules of the world map's Yggdrasil task (read by <see cref="WorldMapProgram"/>) (init 8008e190, update 8008e76c): speed by type
/// (8008e23c/8008e244), arrival reach (8008bef8), turn step (8008fe0c), the scripted departures by arrival mode and
/// the kernel ratan2 octant they aim with.</summary>
public sealed class WorldMapYggdrasilRules
{
    public required int?[] Speeds { get; init; }
    public required int Arrive { get; init; }
    public required int Turn { get; init; }
    public required BattlingArctangent Arctangent { get; init; }
    /// <summary>The kernel ratan2 octant (80057030, 1025 halfwords) the arctangent reads.</summary>
    public required short[] Octant { get; init; }
    public required System.Collections.Generic.Dictionary<int, WorldMapDeparture> Departures { get; init; }
}

/// <summary>One scripted departure: waypoints of 8009b1ac, the wait of state 0x2a and the field it names.</summary>
public sealed record WorldMapDeparture((int X, int Z)[] Waypoints, int Wait, int Field, int Entry);

/// <summary>
/// The Yggdrasil flying a scripted departure (states 0x28..0x2a of 8008e76c). Positions are 20.12 map units. One
/// Advance is one 30 Hz map frame; the saved Yggdrasil cells of the campaign follow it (800905e8..8009066c). The
/// height (80093978) is the scene's business.
/// </summary>
public sealed partial class WorldMapYggdrasil
{
    private readonly WorldMapYggdrasilRules _rules;
    private readonly WorldMapDeparture _departure;
    private readonly int _speed;
    public int X { get; private set; }
    public int Z { get; private set; }
    /// <summary>+0x2c (20.12, y grows downward): the init's travel-mode height (8008e2b0..8008e2f4: ground - 0x40000 in travel
    /// modes 4 and 5; 8008e358..8008e39c: the arrival place's y in mode 7), then each waypoint taken in state 0x28 the ground
    /// there + 0x18000 (8008fc9c..8008fcb8), and every move (8008bec8, states 0x28 and 0x29) the ground at the new place
    /// (8008bfac..8008bfb4). Null when the owner gave no map (the height is then not modelled).</summary>
    public int? Y { get; private set; }
    private readonly WorldMapPackage? _map;
    /// <summary>The drawn heading (+48, 4096 to the turn).</summary>
    public int Heading { get; private set; }
    public int State { get; private set; } = 0x28;
    /// <summary>+0 of landmark instances 1..3 ([8009c620] + 0x54, + 0xa8, + 0xfc): set by the init in travel modes 4 and 5
    /// (8008e33c..8008e344); no state of 0x28..0x39 writes it.</summary>
    public bool PartsHidden { get; }
    public int Aim { get; private set; }
    public int Index { get; private set; }
    public int Timer { get; private set; }
    public bool Done { get; private set; }
    private int _saved, _targetX, _targetZ, _directionX, _directionZ;

    /// <summary>8008e190 + 8008e474: the task starts at the arrival position with the saved heading and the type's speed.</summary>
    public WorldMapYggdrasil(WorldMapYggdrasilRules rules, int mode, int x, int z, int heading, int type, WorldMapPackage? map = null, int travelMode = 0, int? arrivalY = null)
    {
        _rules = rules; _map = map;
        if (map != null)
        {
            map.Program.Expect("Yggdrasil height", HeightWords);
            Y = travelMode switch
            {
                4 or 5 => map.GroundHeight(x << 12, z << 12) - 0x40000,
                7 => arrivalY ?? throw new InvalidOperationException("A travel-mode-7 departure reads the arrival place's y (8008e388, 8009c5b0), which the arrival left unset."),
                _ => throw new NotSupportedException($"A scripted departure in travel mode {travelMode}: the init's height (8008e24c, table 80070a10) is not converted."),
            };
        }
        // 8008e474..8008e4c8: arrival mode 3 starts state 0x28, 4 state 0x30, 5 state 0x34 (2 is the player's ship, WorldMapShip).
        WorldMapDeparture? departure = rules.Departures.TryGetValue(mode, out var found) ? found : null;
        if (departure == null && mode is 4 or 5)
        {
            departure = SeaDeparture(map ?? throw new InvalidOperationException($"The arrival-mode-{mode} sequence reads the map (80093a5c, the waypoints 8009b1d4)."), mode);
            State = mode == 4 ? 0x30 : 0x34;
        }
        if (departure == null) throw new InvalidOperationException($"World-map arrival mode {mode} has no scripted Yggdrasil sequence (8008e474: modes 3, 4 and 5; mode 2 is WorldMapShip's).");
        if ((uint)type >= (uint)rules.Speeds.Length || rules.Speeds[type] is not int speed) throw new InvalidOperationException($"Yggdrasil type {type} has no speed.");
        // 8008e33c..8008e344 (travel modes 4 and 5, 8008e2b0): the init hides landmark instances 1..3; mode 7 (8008e358) does not.
        PartsHidden = travelMode is 4 or 5;
        _departure = departure; _speed = speed; X = x << 12; Z = z << 12; Heading = heading & 0xffff; _saved = Heading;
        Turned = (Heading, 0);
    }

    /// <summary>800941c4.</summary>
    private void AimAt(int x, int z) => (Heading, _directionX, _directionZ) = AimFrom(_rules, X, Z, x, z);

    /// <summary>800941c4 (the one implementation): the heading from the place (20.12) to the target (map units) and its
    /// velocity +0x38 / +0x40 (rsin, -rcos).</summary>
    internal static (int Heading, int Dx, int Dz) AimFrom(WorldMapYggdrasilRules rules, int x, int z, int targetX, int targetZ)
    {
        int heading = (rules.Arctangent.Atan2((targetZ << 12) - z, (targetX << 12) - x) + 0x400) & 0xfff;
        return (heading, BattlingMath.Sin(heading), -BattlingMath.Cos(heading));
    }

    /// <summary>8008bec8: each axis steps until it is within reach; 3 once both are. 80093354 wraps the position.</summary>
    private int Move()
    {
        int x = X, z = Z, result = Step(_rules, _speed, _targetX, _targetZ, _directionX, _directionZ, ref x, ref z);
        X = x; Z = z;
        // 8008bfa4..8008bfb4: the ship stands on the ground at its new place (80093978).
        if (_map != null) Y = _map.GroundHeight(X, Z);
        return result;
    }

    /// <summary>8008bec8 (the one implementation) without its height: each axis steps by half the type's speed +0x4a until it is
    /// within reach of the target +0x50 / +0x54; 3 once both are.</summary>
    internal static int Step(WorldMapYggdrasilRules rules, int speed, int targetX, int targetZ, int dx, int dz, ref int x, ref int z)
    {
        int half = speed / 2, result = 0;
        if (Math.Abs(targetX - (x >> 12)) < rules.Arrive) result |= 1; else x = unchecked(x + dx * half);
        if (Math.Abs(targetZ - (z >> 12)) < rules.Arrive) result |= 2; else z = unchecked(z + dz * half);
        x &= (1 << 27) - 1; z &= (1 << 27) - 1;
        return result;
    }

    /// <summary>The emitter calls this frame made (80089160), in order, as <see cref="WorldMapShip.Calls"/>.</summary>
    public readonly System.Collections.Generic.List<WorldMapCutsceneCall> Calls = new();
    /// <summary>Messages this frame sent the map's other tasks (80097770: slot, message): 8008fd34 the world camera (slot 9) 0xf
    /// when the second waypoint is taken; 8008fd64 the fader (slot 0) 0xd with the last; arrival modes 4 and 5: 8008fff0 slot 9
    /// 0x10, 8009001c slot 0 0xd, 8009022c slot 10 0x11, 800902f0 slot 9 0x11, 80090540 slot 0 0xd.</summary>
    public readonly System.Collections.Generic.List<(int Slot, int Message)> Messages = new();
    /// <summary>8009bd3c, the camera roll the wake's angles take (the camera tasks' record; 0 without them, 80091480).</summary>
    public WorldMapCamera? Camera { get; set; }

    /// <summary>One map frame. Returns true on the frame the departure names its field.</summary>
    public bool Advance()
    {
        Calls.Clear(); Messages.Clear();
        if (Done) return false;
        if (State >= 0x30) { bool turns = State <= 0x32 || State == 0x34; SeaFrame(); if (turns) Turned = (Heading, Camera?.Roll ?? 0); return Done; }
        bool moving = State is 0x28 or 0x29;
        if (State == 0x28)
        {
            if (_map != null) Y = _map.GroundHeight(X, Z) + 0x18000;
            State = 0x29; (_targetX, _targetZ) = _departure.Waypoints[Index]; AimAt(_targetX, _targetZ); Aim = Heading; Index++;
            if (Index == 2) Messages.Add((9, 0xf));
            if (Index == _departure.Waypoints.Length) { State = 0x2a; Timer = _departure.Wait; Messages.Add((0, 0xd)); }
        }
        else if (State == 0x2a && --Timer < 0) Done = true;
        if (moving && Move() == 3) State--;
        // 8008fda0..8008fe34: turn the drawn heading by the step toward the aim.
        Turn();
        // 8008fe44..8008fe8c: the wake (group 1) starts at the place (1f8000a8, its height +0x2c) turned by -(+0x70 >> 12) (cleared
        // at the init, 8008e1f0), the heading and the camera roll 8009bd3c (1f8000a0).
        if (Y is int y) Calls.Add(new(WorldMapCutsceneRoutines.EmitterStart, [1, 1, (short)(X >> 12), (short)(y >> 12), (short)(Z >> 12), 0x1f8000a0, 0, (short)Heading, Camera?.Roll ?? 0]));
        // 8008fe90..8008fed4: instances 0 and 1 turned by the drawn heading.
        Turned = (Heading, Camera?.Roll ?? 0);
        return Done;
    }

    public WorldMapDeparture Departure => _departure;

    /// <summary>The heading and roll instance 0's matrix (+0x20) and instance 1's (+0x74) were last turned by: RotMatrixYXZ(
    /// -(+0x70 &gt;&gt; 12), +0x48, 8009bd3c) at the init (8008e43c / 8008e450), every frame of states 0x28..0x2a (8008febc /
    /// 8008fed0) and 0x30..0x32 (80090194 / 800901a8), and once in state 0x34 (800902a0 / 800902b4); states 0x35..0x39 leave it.
    /// +0x70 is only ever cleared (8008e1f0).</summary>
    public (int Heading, int Roll) Turned { get; private set; }

    /// <summary>Instance 0 as the departure leaves it for the landmark draw (<see cref="WorldMapShipParts.Hull"/>): the last
    /// matrix (<see cref="Turned"/>) at the place +0x28..+0x30 &gt;&gt; 12 every frame (800905e8 -&gt; 80090620..80090660).</summary>
    public Xeno.Battling.BattlingMatrix Hull() => WorldMapShipParts.Hull(0, Turned.Heading, Turned.Roll, X, Y ?? 0, Z);

    /// <summary>800905e8..8009066c (8008e034): the campaign keeps the position and height in map units and the heading.</summary>
    public void Store(WorldMapTravelState travel)
    {
        travel.YggdrasilX = unchecked((ushort)(X >> 12)); travel.YggdrasilZ = unchecked((ushort)(Z >> 12)); travel.YggdrasilHeading = (ushort)Heading;
        if (Y is int y) travel.YggdrasilY = unchecked((ushort)(y >> 12));
    }

    private static readonly (long Address, uint Code)[] HeightWords =
    [
        (0x8008e2d4, 0x0c024e5e), (0x8008e2dc, 0x3c03fffc), (0x8008e2f0, 0x00431021), (0x8008e2f4, 0xae22002c), (0x8008e39c, 0xae24002c),
        (0x8008fc9c, 0x0c024e5e), (0x8008fca4, 0x3c050001), (0x8008fca8, 0x34a58000), (0x8008fcb4, 0x00451021), (0x8008fcb8, 0xae42002c), (0x8008bfac, 0x0c024e5e), (0x8008bfb4, 0xae02002c),
        (0x8008e044, 0xa422ee60), (0x8008e058, 0xa422ee62),
    ];
}
