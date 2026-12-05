// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Xeno.Battling;

namespace Xeno;

/// <summary>
/// The playable map's camera (modes 0..7), reimplemented once: task slot 9, the world camera (init 80091430, update
/// 800914d0), which follows the party's place 8009d55c with a lag and turns the heading 8009bd3a by L1/R1; task slot 10, the
/// camera (init 80091b54, update 80091c18), which picks the distance 8009d3f0 and pitch 8009bd38 by the terrain around the
/// eye (80091ff8) and fills the camera record 8009bd40 (80096f18); then the draw task's form-0 view 80097440 (80071a78) into
/// 8009c808, the matrix the terrain draw and the particles' draw 80089c78 use. Units are retail: angles 4096 to the turn,
/// places, distance and target in 20.12 map units.
/// <para>World camera slot words: +0x20 state, +4 message, +0x28..+0x34 its place, +0x50 the wanted heading, +0x54 the turn
/// step, +0x58 the heading in 20.12, +0x5c the turn's goal, +0x60 lagging (set while the place is more than 0x200 behind).
/// Camera slot words: +0x20 state, +0x22 frame count, +4 message, +0x50 the distance step (0..3), +0x54 the wanted
/// distance, +0x58 the wanted pitch, +0x60 the pitch in 20.12, +0x64 / +0x68 the pitch and the height-limit tables.</para>
/// </summary>
public sealed class WorldMapCamera
{
    /// <summary>The world camera's message (+4) 9..0x11 (jump table 80070be4) and the states (+0x20, jump table 80070c0c).</summary>
    public int WorldState, WorldMessage, Wanted, Step, Accumulated, Goal, Lagging;
    public readonly int[] Place = new int[4];
    public int CameraState, CameraMessage, Frames, Index, WantedDistance, WantedPitch, PitchAccumulated;
    /// <summary>+0x64 / +0x68 of the camera slot: the pitch table (8009b224 or 8009b22c) and the height table (8009b234 or
    /// 8009b23c), as addresses.</summary>
    public uint PitchTable, LimitTable;
    /// <summary>8009bd38 pitch, yaw, roll; 8009bd40 the camera record; 8009bd50 the up vector; 8009be28 the target (four
    /// words); 8009d3f0 the distance; 8009bbb4 the terrain window (x, y, z); 8009d144 the terrain draw form.</summary>
    public short Pitch, Yaw, Roll;
    public readonly short[] Camera = new short[8];
    public readonly int[] Up = new int[3], Target = new int[4], Window = new int[3];
    public int Distance, DrawForm;
    /// <summary>8009c808 as the draw task built it this frame.</summary>
    public BattlingMatrix View;

    private readonly WorldMapPackage _map;
    private WorldMapProgram Program => _map.Program;
    private const uint DistanceTable = 0x8009b214, FootPitch = 0x8009b224, FootLimit = 0x8009b234, ShipPitch = 0x8009b22c, ShipLimit = 0x8009b23c;
    private static bool _verified;

    public WorldMapCamera(WorldMapPackage map) { _map = map; Expect(map.Program); }

    private static void Expect(WorldMapProgram program)
    {
        if (_verified) return;
        program.Expect("playable camera",
            // 80091430: the place from 8009d55c, roll 0, yaw = 8009d52c, travel modes 6..7 state 3.
            (0x80091444, 0x24a5d55c), (0x80091470, 0x9442d52c), (0x80091480, 0xa420bd3c), (0x800914c4, 0xa4c20020),
            // 800914d0: the message and state tables, L1/R1 (8009cd4c >> 2 & 3), the turn of 0x200 at 0x40, the lag shifts.
            (0x80091518, 0x8c220be4), (0x800915c0, 0x8c220c0c), (0x800915d4, 0x9442cd4c), (0x80091628, 0x2442fe00), (0x80091638, 0x24030040),
            (0x80091670, 0x28420c01), (0x8009169c, 0x000318c3), (0x80091740, 0x28420181), (0x8009182c, 0x00031943), (0x800917ac, 0x0c025ddc),
            (0x80091928, 0x000420c3), (0x80091944, 0x28840040), (0x80091914, 0x0c024d21), (0x80091ab4, 0x00021103), (0x80091b04, 0x0c024cd5),
            // 80091b54: distance 0x460000 / 0x280000, pitch -0x260, the tables.
            (0x80091ba4, 0x3c020046), (0x80091bb0, 0x2402fda0), (0x80091be0, 0x3c020028),
            // 80091c18: messages, the choice 80091ff8, distance and pitch approach, 80096f18.
            (0x80091d58, 0x0c0247fe), (0x80091d88, 0x8c23b214), (0x80091e6c, 0x3c020004), (0x80091ea0, 0x2482e000), (0x80091ef4, 0x24420f32),
            (0x80091f00, 0x24420799), (0x80091fa4, 0x24820002), (0x80091fc4, 0x0c025bc6),
            // 80091ff8: H / 2, the 6 x 6 cells, the limit + 0x50, the keep test 0x41.
            (0x8009208c, 0x8cc6bcdc), (0x800920d0, 0x2463fe80), (0x800920dc, 0x24420180), (0x80092118, 0x0c024d98), (0x80092140, 0x3c080008),
            (0x80092184, 0x24420050), (0x800921c8, 0x8422b234), (0x800921e8, 0x28420041),
            // 80071a58: form 0 draws with 80097440 of 8009bd40.
            (0x80071a5c, 0x8c42d144), (0x80071a78, 0x0c025d10));
        _verified = true;
    }

    private short Table(uint table, int index) => Program.Half(table + index * 2);

    /// <summary>The set-up's inits of slots 9 (80091430) and 10 (80091b54) for travel mode 8009be10, the followed place
    /// 8009d55c (four words) and the followed heading 8009d52c.</summary>
    public void Start(int travelMode, ReadOnlySpan<int> followed, int heading)
    {
        WorldMessage = CameraMessage = 0; WorldState = CameraState = 0; Frames = 0; Lagging = 0; Step = Goal = 0;
        followed[..4].CopyTo(Place);
        Roll = 0; Yaw = (short)heading; Wanted = Yaw; Accumulated = Yaw << 12;
        if (travelMode is >= 6 and < 8) WorldState = 3;
        // 80091b54: travel modes 1..5 the foot tables, 7 the ship's; 6 and below 1 leave the slot as it is.
        if (travelMode is > 0 and < 6) { Index = 3; Distance = 0x460000; Pitch = -0x260; PitchTable = FootPitch; LimitTable = FootLimit; }
        else if (travelMode == 7) { Index = 3; Distance = 0x280000; Pitch = -0x260; PitchTable = ShipPitch; LimitTable = ShipLimit; }
    }

    /// <summary>The battle return (<see cref="WorldMapEncounters.ReturnFromBattle"/>): the module runner zeroed the camera record
    /// 8009bd40, the up vector 8009bd50 and the view 8009c808, which nothing writes before slot 10 and the draw task's next
    /// frame; the set-up stores the draw form 8009d144 = 0 (8007235c). Every other camera word is restored or a slot word.</summary>
    public void ReturnFromBattle() { Array.Clear(Camera); Array.Clear(Up); View = default; DrawForm = 0; }

    /// <summary>80097770 to slot 9 or 10: taken only while the slot has none.</summary>
    public bool MessageWorld(int message) { if (WorldMessage != 0) return false; WorldMessage = message; return true; }
    public bool MessageCamera(int message) { if (CameraMessage != 0) return false; CameraMessage = message; return true; }

    /// <summary>One frame: slot 9 (800914d0) with the held pad 8009cd4c, the followed place and heading, slot 10 (80091c18), then
    /// the draw task's view (80071a58: form 0 80097440; form 1 80097244 is refused). Returns the message slot 9 sent to the
    /// Yggdrasil task (0xb, 800917ac) or 0.</summary>
    public int Frame(int held, ReadOnlySpan<int> followed, int followedHeading)
    {
        int sent = World(held, followed, followedHeading);
        Camera10(followed);
        if (DrawForm != 0) throw new NotSupportedException("The playable map's draw form 1 (80097244, 8009d144 != 0) is not converted.");
        View = WorldMapCutscene.ViewFromAngles(Program, Camera, Pitch, Yaw, Roll);
        return sent;
    }

    private void TurnToward(int limit, int shift)
    {
        int d = Wanted - Yaw;
        if (Math.Abs(d) > 0x800) d += d < 0 ? 0x1000 : -0x1000;
        if (Math.Abs(d) > limit) d = d < 0 ? -limit : limit;
        Accumulated = (Accumulated + ((d << 12) >> shift)) & 0xffffff; Yaw = (short)(Accumulated >> 12);
    }

    private int World(int held, ReadOnlySpan<int> followed, int followedHeading)
    {
        int sent = 0;
        switch (WorldMessage)
        {
            case 9: WorldMessage = 0; WorldState = 2; Wanted = (short)followedHeading; Accumulated = Yaw << 12; break;
            case 0xa: WorldMessage = 0; WorldState = 0; Wanted = Yaw; break;
            case 0xf: WorldState = 0x10; WorldMessage = 0; Wanted = 0x800; break;
            case 0x10: WorldState = 0x10; WorldMessage = 0; Wanted = 0xa00; break;
            case 0x11: WorldState = 0x10; WorldMessage = 0; Wanted = 0xc00; break;
        }
        bool approach = false;
        switch (WorldState)
        {
            case 0:
                switch ((held & 0xffff) >> 2 & 3)
                {
                    case 2: WorldState = 1; Step = 0x40; Goal = (Wanted + 0x200) & 0xfff; break;
                    case 1: case 3: WorldState = 1; Step = -0x40; Goal = (Wanted - 0x200) & 0xfff; break;
                }
                approach = true; break;
            case 1:
                Wanted = (Wanted + Step) & 0xfff;
                if (Wanted == Goal) WorldState = 0;
                approach = true; break;
            case 2:
                TurnToward(0x180, 3);
                if (Yaw == Wanted && Lagging == 0) { WorldState = 3; sent = 0xb; }
                break;
            case 0x10:
                TurnToward(0x180, 5);
                if (Yaw == Wanted && Lagging == 0) WorldState = 3;
                break;
        }
        if (approach)
        {
            // 8009164c: the heading eases toward the wanted one by an eighth (the short way round past 0xc00).
            if (Yaw == Wanted) Accumulated = Yaw << 12;
            else
            {
                int d = Wanted - Yaw;
                if (Math.Abs(d) > 0xc00) d += d < 0 ? 0x1000 : -0x1000;
                Accumulated = (Accumulated + ((d << 12) >> 3)) & 0xffffff; Yaw = (short)(Accumulated >> 12);
            }
        }
        if (WorldState is 0 or 1 or 2 or 0x10 or 3 && (Place[0] != followed[0] || Place[1] != followed[1] || Place[2] != followed[2]))
        {
            int dx = followed[0] - Place[0], dy = followed[1] - Place[1], dz = followed[2] - Place[2];
            WorldMapCutsceneRoutines.WrapDifference(Program, ChunksX, ChunksZ, ref dx, ref dz);
            if (WorldState == 3)
            {
                Place[1] += dy >> 4; Window[0] += dx; Window[2] += dz; Place[0] = followed[0]; Place[2] = followed[2];
            }
            else
            {
                int ax = dx >> 3, ay = dy >> 3, az = dz >> 3;
                if (Math.Abs(ax) < 0x40 && Math.Abs(az) < 0x40)
                {
                    Lagging = 0; Window[0] += dx; Window[2] += dz; Place[0] = followed[0]; Place[2] = followed[2];
                }
                else { Lagging = 1; Place[0] += ax; Place[2] += az; Window[0] += ax; Window[2] += az; }
                Place[1] += ay;
            }
        }
        WorldMapMover.Wrap(ref Place[0], ref Place[2], _map);
        Place.CopyTo(Target, 0);
        return sent;
    }

    private int ChunksX => Program.MapRecords[_map.Configuration].ChunksX;
    private int ChunksZ => Program.MapRecords[_map.Configuration].ChunksZ;

    private void Look(int distance, short pitch) { WorldMapCutscene.Look(Camera, Up, Target[1], distance, pitch, Yaw, Roll); Looks++; }
    /// <summary>Calls of 80096f18 so far (80091fc4, 800920ac): each ends leaving (0, -0x1000, 0) at the scratch 1f8000a0
    /// (80097030..80097044), which the Yggdrasil's next frame may read (WorldMapShip.LookAngles).</summary>
    public int Looks { get; private set; }

    private void Camera10(ReadOnlySpan<int> followed)
    {
        switch (CameraMessage)
        {
            case 0xa: PitchTable = FootPitch; LimitTable = FootLimit; CameraMessage = 0; if (Index == 0) Index = 1; break;
            case 9: PitchTable = ShipPitch; LimitTable = ShipLimit; CameraMessage = 0; if (Index == 0) Index = 1; break;
            case 0xe: CameraMessage = 0; CameraState = 0; DrawForm = 0; break;
            case 0x11: Distance = 0x400000; CameraState = 3; CameraMessage = 0; WantedPitch = -0x100; break;
        }
        bool look = true;
        switch (CameraState)
        {
            case 0:
            {
                int chosen = Choose(Index, followed);
                if (chosen != Index)
                {
                    CameraState = 1; Frames = 0; Index = chosen; Take();
                    PitchAccumulated = Pitch << 12;
                }
                break;
            }
            case 1:
                if ((short)Frames >= 5)
                {
                    int chosen = Choose(Index, followed);
                    if (chosen != Index) { Index = chosen; Take(); }
                    Frames = 0;
                }
                if (WantedDistance != Distance)
                {
                    int d = WantedDistance - Distance;
                    if (d <= 0) Distance -= 0x2000;
                    else
                    {
                        d = d > 0x40000 ? 0x40000 >> 3 : d >> 3;
                        Distance = d < 0x40 ? WantedDistance : Distance + d;
                    }
                }
                if (WantedPitch != Pitch)
                {
                    int d = (WantedPitch - Pitch) << 12;
                    PitchAccumulated += d < 0 ? d >> 5 : Index == 0 ? 0xf32 : 0x799;
                    Pitch = (short)(PitchAccumulated >> 12);
                }
                if (WantedDistance == Distance && WantedPitch == Pitch) CameraState = 0;
                break;
            case 2:
                // 80091f5c: the record's second point (0, target y, 0); no 80096f18.
                Camera[4] = 0; Camera[6] = 0; Camera[5] = (short)(Target[1] >> 12); look = false; break;
            case 3:
                if (Pitch != WantedPitch) Pitch = (short)(Pitch + 2);
                break;
            default: look = false; break;
        }
        if (look) Look(Distance, Pitch);
        Frames = (Frames + 1) & 0xffff;
    }

    private void Take()
    {
        WantedDistance = (int)Program.Code(DistanceTable + Index * 4); WantedPitch = Table(PitchTable, Index);
    }

    /// <summary>80091ff8(step, pitch table, height table): for steps 0..2 in turn, the camera record at that step's distance
    /// less H / 2 (8009bcdc) and the table's pitch (80096f18 into 8009bd40) and the 6 x 6 cells of 0x80 units from (eye x -
    /// 0x180, eye z + 0x180) (wrapped 80093354, the height byte of each vertex word 80093660): the first step whose lowest
    /// height * 8 is above the table's height + the followed y + 0x50 is taken, else 3. A smaller step than the current one is
    /// kept only when its height (table 8009b234) differs from that lowest height by more than 0x40.</summary>
    private int Choose(int current, ReadOnlySpan<int> followed)
    {
        int y = followed[1] >> 12, step = 0, lowest8 = 0, half = Program.Projection / 2;
        for (; step < 3; step++)
        {
            int lowest = 0;
            Look((int)Program.Code(DistanceTable + step * 4) - (half << 12), Table(PitchTable, step));
            int z = unchecked(Target[2] - ((Camera[2] + 0x180) << 12)) & unchecked((int)0xfff80000);
            int x0 = unchecked(Target[0] + ((Camera[0] - 0x180) << 12)) & unchecked((int)0xfff80000);
            for (int row = 0; row < 6; row++, z += 0x80000)
            {
                int x = x0;
                for (int column = 0; column < 6; column++, x += 0x80000)
                {
                    int wx = x, wz = z; WorldMapMover.Wrap(ref wx, ref wz, _map); x = wx; z = wz;
                    int height = _map.VertexHeight(wx, wz);
                    if (height < lowest) lowest = height;
                }
            }
            lowest8 = lowest << 3;
            if (Table(LimitTable, step) + y + 0x50 < lowest8) break;
        }
        if (step < current && Math.Abs(Program.Half(FootLimit + current * 2) + y - (lowest8 - 0x50)) < 0x41) return current;
        return step;
    }
}
