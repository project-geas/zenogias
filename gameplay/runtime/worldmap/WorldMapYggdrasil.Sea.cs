// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Xeno.Battling;

namespace Xeno;

/// <summary>
/// Arrival modes 4 and 5 of the Yggdrasil task (8008e474: state 0x30, state 0x34), the two scripted sequences besides the
/// departure of mode 3, each ending in a field it names (the map leaves through 8009bbc4 = 1 with 8009d7cc = 0, 80071118).
/// <para>Mode 4 (states 0x30..0x32, 8008ff44 / 80090038 / 800901b8): the ship sails at sea over the waypoints of 8009b1d4 (the
/// task's +0x7c indexes them, 8 bytes each, x at +0, z at +4), riding the sea surface 0x18000 below it (80093a5c) with the wake
/// at sea (group 4, 80090160) every frame; the second waypoint sends the world camera (slot 9) message 0x10 (8008ffec); the
/// seventh the fader (slot 0) 0xd and state 0x32, which counts 0x40 frames down and names field 0x120 entry 6 (800901d0 /
/// 800901e4). Every frame of the three states moves (8008bec8) and turns (80090038..800900dc): an arrival steps the state back,
/// so a ship that reaches the last waypoint before the count ends returns to state 0x31 (no count) and then 0x30, which takes
/// the next table entry, as retail does.</para>
/// <para>Mode 5 (states 0x34..0x39, 8009021c..800905e4): the camera task (slot 10) gets message 0x11, the ship stands at
/// -0x100000 heading 0x200 with the velocity (rsin 0x200, -rcos 0x200) and sinks 0x1000 a frame while it moves 12 velocities a
/// frame (8009034c..80090384), the dust group 0x3f at its place while -0xffff &lt;= y &lt;= 0xffff (80090404, else stopped
/// 80090414); after 0x5a frames the world camera gets 0x11 (800902f0), after 0xb4 more the record's sound 0x38 plays
/// (80090340) and the ship moves 8 velocities a frame with group 0x2b at its place on the surface plane (y 0, 80090500) for
/// 0x78 frames, then stops it (80090450 / 800904a4) and, 0x5a frames on, sends the fader 0xd (80090540); 0x80 frames later
/// it names field 0x1f0 entry 0 (80090580..800905b4).</para>
/// </summary>
public sealed partial class WorldMapYggdrasil
{
    /// <summary>The map's draw clock and wave phase the sea surface reads (80093a5c, mode 4); the owner's.</summary>
    public WorldMapSurfaceClock? Surface { get; set; }
    /// <summary>+0x38 / +0x40 of mode 5: the velocity of heading 0x200 (8009023c..80090264).</summary>
    private int _sinkX, _sinkZ;

    private const long SailTable = 0x8009b1d4;

    /// <summary>The field each sequence names and, for mode 4, the first seven waypoints (the table goes on; state 0x30 reads
    /// whatever entry +0x7c reaches).</summary>
    /// <summary>The fields the arrival-mode-4 sail (800901d0: field 0x120 entry 6) and the mode-5 dive (80090580..800905b4: field 0x1f0 entry 0)
    /// leave to: exits the map can take, named before it runs.</summary>
    public static System.Collections.Generic.IEnumerable<(int Field, int Entry)> SeaDestinations(WorldMapPackage map)
    {
        foreach (int mode in new[] { 4, 5 }) { var departure = SeaDeparture(map, mode); yield return (departure.Field, departure.Entry); }
    }

    private static WorldMapDeparture SeaDeparture(WorldMapPackage map, int mode)
    {
        var program = map.Program;
        program.Expect($"Yggdrasil arrival mode {mode}", SeaWords);
        if (mode == 5) return new([], 0x80, 0x1f0, 0);
        var waypoints = new (int X, int Z)[7];
        for (int index = 0; index < 7; index++) waypoints[index] = (program.Half(SailTable + index * 8), program.Half(SailTable + 4 + index * 8));
        return new(waypoints, 0x40, 0x120, 6);
    }

    private int Sea(int x, int z)
    {
        var map = _map ?? throw new InvalidOperationException("The arrival-mode-4 sail rides the sea surface (80093a5c) of a map it was not given.");
        var surface = Surface ?? throw new InvalidOperationException("The arrival-mode-4 sail reads the sea surface (80093a5c) without the map's draw clock 8009c5bc.");
        return map.SurfaceHeight(x, z, surface.Clock, surface.Phase);
    }

    /// <summary>80089160(group, 1f8000a8 = the place &gt;&gt; 12 with <paramref name="y"/>, 1f8000a0 = (-(+0x70 &gt;&gt; 12), +0x48,
    /// 8009bd3c)); +0x70 is cleared at the init (8008e1f0) and never written by these states.</summary>
    private void Emit(int group, int y) => Calls.Add(new(WorldMapCutsceneRoutines.EmitterStart, [group, 1, (short)(X >> 12), (short)y, (short)(Z >> 12), 0x1f8000a0, 0, (short)Heading, Camera?.Roll ?? 0]));

    private void Stop(int group) => Calls.Add(new(WorldMapCutsceneRoutines.EmitterStop, [group]));

    /// <summary>One frame of states 0x30..0x39.</summary>
    private void SeaFrame()
    {
        if (State <= 0x32) Sail();
        else Sink();
    }

    /// <summary>States 0x30..0x32.</summary>
    private void Sail()
    {
        if (State == 0x30)
        {
            // 8008ff44..8008ffe8: the next waypoint at the sea surface's height here.
            State = 0x31; Y = Sea(X, Z) + 0x18000;
            var program = _map!.Program;
            (_targetX, _targetZ) = (program.Half(SailTable + Index * 8), program.Half(SailTable + 4 + Index * 8));
            AimAt(_targetX, _targetZ); Aim = Heading; Index++;
            if (Index == 2) Messages.Add((9, 0x10));
            if (Index == 7) { Messages.Add((0, 0xd)); Timer = 0x40; State = 0x32; }
        }
        else if (State == 0x32 && --Timer < 0) Done = true;   // 800901b8..80090214
        // 80090038..800900dc: the move (an arrival steps the state back) and the drawn heading's turn toward the aim.
        if (Move() == 3) State--;
        Turn();
        // 800900e0..80090164: the hull rides the sea surface; the wake at sea starts at its place.
        int y = Sea(X, Z) + 0x18000; Y = y;
        Emit(4, y >> 12);
    }

    /// <summary>80090038..800900dc / 8008fda0..8008fe34: the drawn heading turns from the saved one by the step toward the aim.</summary>
    private void Turn()
    {
        int difference = Aim - _saved;
        if (Math.Abs(difference) > 0x800) difference += difference < 0 ? 0x1000 : -0x1000;
        if (Math.Abs(difference) > _rules.Turn) Heading = _saved + (difference >= 0 ? _rules.Turn : -_rules.Turn);
        Heading &= 0xfff; _saved = Heading;
    }

    /// <summary>States 0x34..0x39.</summary>
    private void Sink()
    {
        var map = _map ?? throw new InvalidOperationException("The arrival-mode-5 sequence wraps its place in a map (80093354) it was not given.");
        bool fast = true;
        switch (State)
        {
            case 0x34:
                // 8009021c..800902b8, then state 0x35's code in the same frame.
                Messages.Add((10, 0x11)); State = 0x35; Y = unchecked((int)0xfff00000); Heading = 0x200; _saved = Heading;
                _sinkX = BattlingMath.Sin(0x200); _sinkZ = -BattlingMath.Cos(0x200); Timer = 0x5a; Aim = 0;
                goto case 0x35;
            case 0x35:
                if (--Timer < 0) { Messages.Add((9, 0x11)); Timer = 0xb4; State = 0x36; }
                break;
            case 0x36:
                // 80090300..80090344: the record's sound 0x38 (80039e60 with the set's identifier [8006259c] + 0x14).
                if (--Timer < 0) { Timer = 0x78; State = 0x37; Calls.Add(new(WorldMapCutsceneRoutines.SoundStart, [0x38])); }
                break;
            case 0x37:
                if (--Timer < 0) { Timer = 0x5a; State = 0x38; Stop(0x2b); }
                fast = false;
                break;
            case 0x38:
                if (--Timer < 0) { Messages.Add((0, 0xd)); Timer = 0x80; State = 0x39; }
                Drift();
                return;
            case 0x39:
                if (--Timer < 0) Done = true;
                Drift();
                return;
        }
        int x = X, z = Z;
        if (fast)
        {
            // 8009034c..800903a4: 12 velocities, wrapped; 0x1000 lower; the dust 0x3f within 0xffff of the plane y 0.
            x = unchecked(x + _sinkX * 12); z = unchecked(z + _sinkZ * 12); WorldMapMover.Wrap(ref x, ref z, map); X = x; Z = z;
            int y = unchecked(Y!.Value + 0x1000); Y = y;
            if ((uint)(y + 0xffff) > 0x1fffe) Stop(0x3f); else Emit(0x3f, y >> 12);
            return;
        }
        // 80090458..80090504: 8 velocities, wrapped; 0x1000 lower; group 0x2b on the plane y 0 until state 0x38.
        x = unchecked(x + _sinkX * 8); z = unchecked(z + _sinkZ * 8); WorldMapMover.Wrap(ref x, ref z, map); X = x; Z = z;
        Y = unchecked(Y!.Value + 0x1000);
        if (State == 0x38) Stop(0x2b); else Emit(0x2b, 0);
    }

    /// <summary>800905c0..800905e4: 8 velocities, not wrapped; the height stays.</summary>
    private void Drift() { X = unchecked(X + _sinkX * 8); Z = unchecked(Z + _sinkZ * 8); }

    private static readonly (long Address, uint Code)[] SeaWords =
    [
        // 8008e474..8008e4c8: modes 4 and 5 start states 0x30 and 0x34.
        (0x8008e4c4, 0x24020030), (0x8008e4a8, 0x24020034),
        // state 0x30: the sea surface + 0x18000, the table 8009b1d4 / 8009b1d8, message 0x10 to slot 9 at the second, 0xd and 0x40 at the seventh.
        (0x8008ff54, 0x0c024e97), (0x8008ff60, 0x34a58000), (0x8008ff80, 0x8422b1d4), (0x8008ffa4, 0x8422b1d8), (0x8008ffe4, 0x14500004), (0x8008ffec, 0x24040009),
        (0x8008fff4, 0x24050010), (0x8008fffc, 0x24020007), (0x80090010, 0x24030040),
        // 80090038..80090164: the sea surface again and the wake at sea (group 4).
        (0x800900f0, 0x0c024e97), (0x800900f8, 0x3c040001), (0x800900fc, 0x34848000), (0x80090128, 0x24040004), (0x80090160, 0x0c022458),
        // state 0x32: field 0x120, entry 6.
        (0x800901d0, 0x24020120), (0x800901e4, 0x24020006),
        // state 0x34: message 0x11 to slot 10, y -0x100000, heading 0x200, 0x5a.
        (0x8009021c, 0x2404000a), (0x80090224, 0x24050011), (0x80090238, 0x3c02fff0), (0x80090240, 0x24020200), (0x80090274, 0x2403005a),
        // state 0x35: message 0x11 to slot 9, 0xb4; state 0x36: 0x78 and sound 0x38.
        (0x800902d8, 0x24040009), (0x800902dc, 0x24050011), (0x800902e4, 0x240300b4), (0x80090318, 0x24020078), (0x80090340, 0x0c00e798), (0x80090344, 0x34840038),
        // 8009034c..80090418: 12 velocities, 0x1000, the band 0x1fffe, group 0x3f.
        (0x80090354, 0x00021840), (0x80090360, 0x00031880), (0x8009038c, 0x3484fffe), (0x80090394, 0x3403ffff), (0x80090398, 0x24421000), (0x800903ac, 0x2404003f),
        (0x80090404, 0x0c022458), (0x80090414, 0x0c022532),
        // state 0x37: group 0x2b, 0x5a; 8 velocities; state 0x38 stops it.
        (0x8009043c, 0x2404002b), (0x80090444, 0x2403005a), (0x80090450, 0x0c022532), (0x80090460, 0x000210c0), (0x80090498, 0x24020038), (0x800904a4, 0x0c022532), (0x80090500, 0x0c022458),
        // state 0x38: 0x80; state 0x39: field 0x1f0, entry 0 (8006f954 cleared); 800905c0 8 velocities.
        (0x80090534, 0x24030080), (0x80090580, 0x240201f0), (0x800905ac, 0xa420f954), (0x800905c8, 0x000210c0),
    ];
}
