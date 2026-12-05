// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using Xeno.Battling;

namespace Xeno;

/// <summary>
/// The map's registered cylinders (8009be6c: 32 records of 0x18 bytes {+0 the owner's task slot, +4 x, +8 y, +0xc z (20.12),
/// +0x10 height, +0x14 radius (map units)}, count 8009bd04) and the last test's result (8009d738 hit, 8009bd60 owner slot).
/// The object tasks register themselves every frame (8008bfd4: written at the count, which then wraps at 32, so the list is a
/// ring the count indexes); the movers test their next place against it (8008c040). No frame clears it on the map's sea
/// routes: only the descent (8008ec48), a Gear's frame (8008cc94) and the party task's messages (8008a7e0, 8008ab60) do.
/// </summary>
public sealed class WorldMapCylinders
{
    public readonly record struct Cylinder(int Owner, int X, int Y, int Z, int Height, int Radius);
    public readonly Cylinder[] Entries = new Cylinder[32];
    /// <summary>8009bd04 (signed halfword).</summary>
    public int Count;
    /// <summary>8009d738: 0 none, 1 within 0x10 units of a cylinder's rim, 2 inside one; 8009bd60: its owner's task slot (byte).</summary>
    public int Hit, Owner;

    /// <summary>8008bfd4(slot, place, radius, height).</summary>
    public void Register(int owner, int x, int y, int z, int radius, int height)
    {
        Entries[Count] = new(owner & 0xffff, x, y, z, (short)height, (short)radius);
        Count = (Count + 1) & 0x1f;
    }

    /// <summary>The map module's entry after a battle: the module runner 80019acc clears the map's bss (80019560 over
    /// 8009bbb4..8009d80c, record 800180bc), which holds the list, its count and the last test's hit and owner.</summary>
    public void Clear() { Array.Clear(Entries); Count = 0; Hit = 0; Owner = 0; }

    /// <summary>8008c040(point, own radius, own height, &amp;hit, &amp;owner): the first cylinder of the first <see cref="Count"/>
    /// whose height range meets the point's (the lower of the two less its own height, against the other's place: the span in
    /// map units below the summed heights) and whose x/z distance (80093534 the short way, SquareRoot0) is below the summed
    /// radii (hit 2) or within 0x10 more (hit 1). Both bytes are cleared first.</summary>
    public void Test(WorldMapPackage map, int x, int y, int z, int radius, int height)
    {
        Hit = 0; Owner = 0;
        for (int index = 0; index < (short)Count; index++)
        {
            var c = Entries[index];
            int span = unchecked(y < c.Y ? c.Y - (y - (height << 12)) : y - (c.Y - (c.Height << 12)));
            if ((span >> 12) >= height + c.Height) continue;
            int dx = unchecked(c.X - x) >> 12, dz = unchecked(c.Z - z) >> 12;
            WorldMapSeaObjects.WrapUnits(map, ref dx, ref dz);
            int distance = BattlingMath.SquareRoot0(unchecked(dx * dx + dz * dz)), reach = c.Radius + radius;
            if (distance < reach) Hit = 2;
            else if (distance < reach + 0x10) Hit = 1;
            else continue;
            Owner = c.Owner & 0xff; return;
        }
    }
}

/// <summary>Helpers of the object tasks, each one retail routine.</summary>
public static class WorldMapSeaObjects
{
    /// <summary>80093534: a difference in map units taken the short way round the map (beyond 0x4000 one map width, the
    /// record's chunks shifted left by 11, is added or taken off; z with the depth).</summary>
    public static void WrapUnits(WorldMapPackage map, ref int x, ref int z)
    {
        var record = map.Program.MapRecords[map.Configuration];
        int width = record.ChunksX << 11, depth = record.ChunksZ << 11;
        if (x < -0x4000) x += width; else if (x > 0x4000) x -= width;
        if (z < -0x4000) z += depth; else if (z > 0x4000) z -= depth;
    }

    /// <summary>80094154: SquareRoot0 of the squared x and z differences, each made positive and shifted down by 12.</summary>
    public static int DistanceXZ(int ax, int az, int bx, int bz)
    {
        int dx = Math.Abs(unchecked(ax - bx)) >> 12, dz = Math.Abs(unchecked(az - bz)) >> 12;
        return BattlingMath.SquareRoot0(unchecked(dx * dx + dz * dz));
    }

    /// <summary>80093354: <see cref="WorldMapMover.Wrap"/>.</summary>
    public static void Wrap(WorldMapPackage map, ref int x, ref int z) => WorldMapMover.Wrap(ref x, ref z, map);

    /// <summary>80087b84(direction, work, out): the frame whose third row is the direction: row 0 the normalised
    /// (0, 0x1000, 0) x direction (OuterProduct12 8004a480, VectorNormal 80048d7c), row 1 the normalised direction x row 0,
    /// row 2 the direction's low halfwords; then transposed in place (8004a8ec).</summary>
    public static BattlingMatrix Frame(int x, int y, int z)
    {
        var direction = new BattlingVector(x, y, z);
        var side = BattlingMath.OuterProduct12(new BattlingVector(0, 0x1000, 0), direction);
        BattlingMath.Normalize(side.X, side.Y, side.Z, out var row0);
        var top = BattlingMath.OuterProduct12(direction, new BattlingVector(row0.X, row0.Y, row0.Z));
        BattlingMath.Normalize(top.X, top.Y, top.Z, out var row1);
        var m = new BattlingMatrix
        {
            M00 = row0.X, M01 = row0.Y, M02 = row0.Z, M10 = row1.X, M11 = row1.Y, M12 = row1.Z,
            M20 = unchecked((short)x), M21 = unchecked((short)y), M22 = unchecked((short)z),
        };
        BattlingMath.Transpose(m, out var transposed);
        return transposed;
    }
}

/// <summary>
/// The Thames (object task 80087c6c / 80087fd0, the first object of the configurations whose list 8009a034 names it). It
/// owns the landmark instance the table 8009b674 gives for the configuration (the four before it hang from it, 80087f60)
/// and the 32 smoothed headings at 8009cd68. Before story progress 0xcd it lies at (0xd8, 0x728) on the ground; from 0xcd it
/// sails the eight-point route 8009af80 / 8009af90 (campaign words +0x1844 x, +0x1846 z, +0x1848 route point, +0x184a
/// placed): each frame it turns toward the route point (taking the next within 8 units), smooths its heading 63:1,
/// remembers it and moves by the heading of 31 frames before times its speed's top nibble, slows near the Yggdrasil's saved
/// place (+0x182c..+0x1830) unless the ship flies (y below -0xbf), starts its wake (emitter 0x13) above speed 0x1000, keeps
/// its campaign words and registers its cylinder (radius 0x80, height 0xb0, 0x30000 below its place).
/// </summary>
public sealed class WorldMapThames : WorldMapSeaObjectTask
{
    public const uint InitRoutine = 0x80087c6c, UpdateRoutine = 0x80087fd0;
    private const long Instances = 0x8009b674, RouteX = 0x8009af80, RouteZ = 0x8009af90;
    private readonly WorldMapPackage _map;
    private readonly WorldMapProgram _program;
    /// <summary>8009cd68: 32 headings {x, z} (halfwords at +0 and +4 of 8-byte records).</summary>
    public readonly short[] Headings = new short[64];
    /// <summary>The battle return's cleared bss (<see cref="WorldMapSeaObjectSet.Resume"/>).</summary>
    public void ClearHeadings() => Array.Clear(Headings);
    public int Instance { get; }
    public readonly List<WorldMapCutsceneCall> Calls = new();

    public WorldMapThames(WorldMapPackage map, int slot) : base(map, slot, InitRoutine, UpdateRoutine)
    {
        _map = map; _program = map.Program;
        Instance = (ushort)_program.Half(Instances + map.Configuration * 2);
    }

    /// <summary>The body and the four instances hanging from it (80087f60).</summary>
    public override IEnumerable<int> Owned { get { for (int index = Instance - 4; index <= Instance; index++) yield return index; } }
    /// <summary>80087c6c and 80087fd0 return 1 (80087f3c, 80088540).</summary>
    public override short Init(WorldMapSeaObjectFrame frame) { Init(frame.Instances, frame.Travel, frame.Progress); return 1; }
    public override short Update(WorldMapSeaObjectFrame frame) { Update(frame.Instances, frame.Travel, frame.Progress, frame.Cylinders); return 1; }

    private void Expect()
    {
        _program.Expect("Thames task", Words);
    }

    private int RouteXAt(int index) => (ushort)_program.Half(RouteX + index * 2);
    private int RouteZAt(int index) => (ushort)_program.Half(RouteZ + index * 2);

    /// <summary>The route point's normalised direction from the place (80094154 within 8 units takes the next point; 80093534;
    /// VectorNormal), as the init and the update both compute it.</summary>
    private (int X, int Z) Toward()
    {
        int point = Slot.Word(0x50);
        int distance = WorldMapSeaObjects.DistanceXZ(Slot.Word(0x28), Slot.Word(0x30), RouteXAt(point) << 12, RouteZAt(point) << 12);
        if (Math.Abs(distance) < 8) Slot.Word(0x50, (point + 1) & 7);
        point = Slot.Word(0x50);
        int dx = RouteXAt(point) - (Slot.Word(0x28) >> 12), dz = RouteZAt(point) - (Slot.Word(0x30) >> 12);
        WorldMapSeaObjects.WrapUnits(_map, ref dx, ref dz);
        BattlingMath.Normalize(dx, 0, dz, out var n);
        return (n.X, n.Z);
    }

    /// <summary>80087f60 (called by the init, 80087c9c, and the battle return's resume init): the four instances before the
    /// body hang from it (800848b4); returns 1.</summary>
    public const uint HangRoutine = 0x80087f60;

    private void Hang(WorldMapLandmarkInstance[] instances)
    {
        for (int child = Instance - 4; child < Instance; child++) instances[child].Parent = Instance;
    }

    public override short Resume(uint routine, WorldMapSeaObjectFrame frame)
    {
        if (routine != HangRoutine) return base.Resume(routine, frame);
        Expect(); Calls.Clear();
        if (_program.Digest(0x80087f60, 0x80087fd0) != "a4946e9dc05eefe6") throw new InvalidDataException($"Unverified Thames hang routine 80087f60: digest {_program.Digest(0x80087f60, 0x80087fd0)}.");
        Hang(frame.Instances); return 1;
    }

    /// <summary>80087c6c.</summary>
    public void Init(WorldMapLandmarkInstance[] instances, WorldMapTravelState travel, int progress)
    {
        Expect();
        Hang(instances);
        Slot.Half(0x4a, 0x4000); Slot.Phase = 0;
        var body = instances[Instance];
        if ((progress & 0xffff) < 0xcd)
        {
            Slot.Word(0x28, 0xd8 << 16); Slot.Word(0x30, 0x728 << 16);
            body.Rotation = _program.BaseMatrixValue(); body.Turned = true;
            Slot.Word(0x2c, _map.GroundHeight(Slot.Word(0x28), Slot.Word(0x30)));
        }
        else
        {
            int z;
            if (travel.ThamesPlaced == 0) { travel.ThamesPlaced = 1; Slot.Word(0x50, 0); Slot.Word(0x28, RouteXAt(0) << 12); z = RouteZAt(0); }
            else { Slot.Word(0x50, travel.ThamesRoute); Slot.Word(0x28, travel.ThamesX << 12); z = travel.ThamesZ; }
            Slot.Word(0x30, z << 12);
            Slot.Word(0x2c, _map.GroundHeight(Slot.Word(0x28), Slot.Word(0x30)));
            var (nx, nz) = Toward();
            for (int index = 0; index < 32; index++) { Headings[index * 2] = (short)nx; Headings[index * 2 + 1] = (short)nz; }
            Slot.Word(0x58, 1); Slot.Word(0x54, 0);
            Slot.Word(0x38, Headings[2]); Slot.Word(0x3c, 0); Slot.Word(0x40, Headings[Slot.Word(0x58) * 2 + 1]);
        }
    }

    /// <summary>80087fd0.</summary>
    public void Update(WorldMapLandmarkInstance[] instances, WorldMapTravelState travel, int progress, WorldMapCylinders cylinders)
    {
        Expect(); Calls.Clear();
        var body = instances[Instance];
        void Stand() { body.X = Slot.Word(0x28) >> 12; body.Y = Slot.Word(0x2c) >> 12; body.Z = Slot.Word(0x30) >> 12; body.Moved = true; }
        if ((progress & 0xffff) < 0xcd)
        {
            Slot.Word(0x2c, _map.GroundHeight(Slot.Word(0x28), Slot.Word(0x30))); Stand();
        }
        else
        {
            var (sx, sz) = Toward();
            unchecked
            {
                Slot.Word(0x38, (Slot.Word(0x38) * 63 + sx) * 64 >> 12);
                Slot.Word(0x40, (Slot.Word(0x40) * 63 + sz) * 64 >> 12);
            }
            BattlingMath.Normalize(Slot.Word(0x38), Slot.Word(0x3c), Slot.Word(0x40), out var heading);
            Slot.Word(0x38, heading.X); Slot.Word(0x3c, heading.Y); Slot.Word(0x40, heading.Z);
            int at = Slot.Word(0x54);
            Headings[at * 2] = (short)Slot.Word(0x38); Headings[at * 2 + 1] = (short)Slot.Word(0x40); Slot.Word(0x54, (at + 1) & 0x1f);
            body.Rotation = WorldMapSeaObjects.Frame(Slot.Word(0x38), Slot.Word(0x3c), -Slot.Word(0x40)); body.Turned = true;
            int nibble = Slot.Half(0x4a) >> 12, back = Slot.Word(0x58);
            unchecked
            {
                Slot.Word(0x28, Slot.Word(0x28) + Headings[back * 2] * nibble);
                Slot.Word(0x30, Slot.Word(0x30) + Headings[back * 2 + 1] * nibble);
            }
            Slot.Word(0x58, (back + 1) & 0x1f);
            int x = Slot.Word(0x28), z = Slot.Word(0x30); WorldMapSeaObjects.Wrap(_map, ref x, ref z); Slot.Word(0x28, x); Slot.Word(0x30, z);
            Slot.Word(0x2c, _map.GroundHeight(x, z)); Stand();
            // 80088368..800883dc: the Yggdrasil's saved place against the Thames.
            int dx = travel.YggdrasilX - (x >> 12), dy = (short)travel.YggdrasilY, dz = travel.YggdrasilZ - (z >> 12);
            WorldMapSeaObjects.WrapUnits(_map, ref dx, ref dz);
            int distance = BattlingMath.SquareRoot0(unchecked(dx * dx + dz * dz));
            int speed = Slot.Half(0x4a);
            if (distance < 0x100 && dy >= -0xbf) speed = 0;
            else if (distance < 0x300 && dy >= -0xbf) { speed = (short)(speed - 0x100); if (speed < 0) speed = 0; }
            else { speed = (short)(speed + 0x200); if (speed > 0x4000) speed = 0x4000; }
            Slot.Half(0x4a, speed);
            if ((short)speed > 0x1000)
            {
                // 80088484..800884c8: the wake at the Thames, turned as its frame (8004a8ec, 80097070).
                BattlingMath.Transpose(body.Rotation, out var frame);
                if (!_program.AnglesOf(frame, out short pitch, out short yaw, out short roll)) throw new InvalidOperationException("80097070 over the Thames's frame keeps the scratch angles of an earlier call (row 2 x and z both 0).");
                Calls.Add(new(WorldMapCutsceneRoutines.EmitterStart, [0x13, 1, (short)body.X, (short)body.Y, (short)body.Z, WakeAngles, pitch, yaw, roll]));
                // 8008848c..800884a8: the wake's place goes through 1f8000a0.
                ScratchAngles = ((short)body.X, (short)body.Y, (short)body.Z);
            }
            else Calls.Add(new(WorldMapCutsceneRoutines.EmitterStop, [0x13]));
        }
        // 800884dc..80088538.
        travel.ThamesX = unchecked((ushort)(Slot.Word(0x28) >> 12)); travel.ThamesZ = unchecked((ushort)(Slot.Word(0x30) >> 12)); travel.ThamesRoute = unchecked((ushort)Slot.Word(0x50));
        cylinders.Register(SlotIndex, Slot.Word(0x28), Slot.Word(0x2c) + 0x30000, Slot.Word(0x30), 0x80, 0xb0);
    }

    /// <summary>The scratch address 1f8000a8 the wake's angles are passed at (the emitter keeps the pointer's three halfwords).</summary>
    private const int WakeAngles = 0x1f8000a8;

    private static readonly (long Address, uint Code)[] Words =
    [
        (0x80087c98, 0x9431b674), (0x80088020, 0x9423b674), (0x80087cec, 0x2c6300cd), (0x8008804c, 0x2c6300cd), (0x80087cc0, 0x24024000), (0x80087cf8, 0x3c0200d8),
        (0x80087d00, 0x3c020728), (0x80087d58, 0x0c024e5e), (0x80087de8, 0x0c024e5e), (0x80088060, 0x0c024e5e), (0x80088330, 0x0c024e5e), (0x80087d6c, 0x9442ee7e),
        (0x80087d80, 0xa422ee7e), (0x80087d8c, 0x9442af80), (0x80087da8, 0x9425af90), (0x800880b0, 0x9422af80), (0x800880d4, 0x9422af90), (0x80087e38, 0x0c025055),
        (0x800880e8, 0x0c025055), (0x80087e5c, 0x28420008), (0x8008810c, 0x28420008), (0x80087e74, 0x30420007), (0x80088124, 0x30420007), (0x80087ec4, 0x0c024d4d),
        (0x8008817c, 0x0c024d4d), (0x800883ac, 0x0c024d4d), (0x80087ed0, 0x0c01235f), (0x80088188, 0x0c01235f), (0x800881d8, 0x0c01235f), (0x800881a0, 0x00061980),
        (0x800881ac, 0x00021180), (0x800881b4, 0x00021303), (0x80088200, 0xa423cd68), (0x80088218, 0xa423cd6c), (0x80088228, 0x3042001f), (0x80088310, 0x3042001f),
        (0x80088258, 0x0c021ee1), (0x800882c4, 0x00021703), (0x800882f8, 0x00021703), (0x80088320, 0x0c024cd5), (0x80088388, 0x8442ee62), (0x80088398, 0x9442ee64),
        (0x800883d8, 0x0c012313), (0x800883e4, 0x28620100), (0x800883ec, 0x28620300), (0x800883fc, 0x2842ff41), (0x80088418, 0x2842ff41), (0x8008842c, 0x2442ff00),
        (0x80088450, 0x24420200), (0x80088460, 0x28424001), (0x80088468, 0x24024000), (0x80088478, 0x28421001), (0x800884bc, 0x24040013), (0x800884c4, 0x0c022458),
        (0x800884d4, 0x0c022532), (0x800884d8, 0x24040013), (0x800884ec, 0xa422ee78), (0x80088500, 0xa422ee7a), (0x80088510, 0xa422ee7c), (0x80088518, 0x3c030003),
        (0x80088524, 0x24060080), (0x80088534, 0x240700b0), (0x80088538, 0x0c022ff5), (0x80087ee8, 0xa422cd68), (0x80087ef8, 0xa422cd6c), (0x80087f00, 0x28620100),
        (0x80087f0c, 0xae020058), (0x80087f8c, 0x0c02122d), (0x80087f98, 0x0c02122d), (0x80087fa4, 0x0c02122d), (0x80087fb0, 0x0c02122d), (0x80087fb4, 0x2485ffff),
        (0x80087c9c, 0x0c021fd8), (0x80087d1c, 0xacc20020), (0x80087d0c, 0x24a5a180), (0x80087f80, 0x9430b674), (0x80087fb8, 0x24020001),
    ];
}

/// <summary>
/// The drifting object (object task 80088570 / 80088720, the second object of the configurations whose list names it, so
/// task slot 16 and the exit record 8009b6d4). It owns the landmark instances from the one the table 8009b688 gives for the
/// configuration: the pairs at 8009afa0 (offsets {parent, child}, ended by a parent of -1) hang them together (8008868c), the
/// two turns +0x50 (by +0x54 = 4) and +0x58 (by +0x5c = 0xc) give RotMatrixYXZ(0, turn, 0) to the instances 5 and 3, 2, 1, 0
/// above it, and instance 12 above it stands at its place. It hangs 0x280 units up and drifts 0xb50 a frame in x and z
/// (speed +0x4a 1) unless the Yggdrasil's saved place is within 0x300 units and above -0x240 (y), from (0, 0x4800) the first
/// time (+0x1854 placed) and from the campaign words +0x184c..+0x1852 (low 16 bits of the 20.12 place, then map units)
/// after; it keeps them and registers its cylinder (radius 0x180, height 0xc0) every frame.
/// </summary>
public sealed class WorldMapDrift : WorldMapSeaObjectTask
{
    public const uint InitRoutine = 0x80088570, UpdateRoutine = 0x80088720;
    private const long Instances = 0x8009b688, Hangs = 0x8009afa0;
    private readonly WorldMapPackage _map;
    private readonly WorldMapProgram _program;
    public int Instance { get; }
    private static readonly (uint Store, int Offset, int Matrix)[] Copies = [(0x80088824, 5, 0), (0x8008887c, 3, 1), (0x800888c0, 2, 1), (0x80088900, 1, 1), (0x80088940, 0, 1)];

    public WorldMapDrift(WorldMapPackage map, int slot) : base(map, slot, InitRoutine, UpdateRoutine)
    {
        _map = map; _program = map.Program;
        Instance = (ushort)_program.Half(Instances + map.Configuration * 2);
    }

    /// <summary>The fourteen instances from its own (the hangings 8009afa0, the turned 5, 3, 2, 1, 0 and the standing 12).</summary>
    public override IEnumerable<int> Owned { get { for (int index = Instance; index < Instance + 14; index++) yield return index; } }
    /// <summary>80088570 and 80088720 return 1 (80088668, 80088b0c).</summary>
    public override short Init(WorldMapSeaObjectFrame frame) { Init(frame.Instances, frame.Travel); return 1; }
    public override short Update(WorldMapSeaObjectFrame frame) { Update(frame.Instances, frame.Travel, frame.Cylinders); return 1; }

    private void Expect()
    {
        _program.Expect("drifting object task", Words);
    }

    private void Keep(WorldMapTravelState travel)
    {
        int x = Slot.Word(0x28), z = Slot.Word(0x30);
        travel.DriftLowX = unchecked((ushort)x); travel.DriftX = unchecked((ushort)(x >> 12)); travel.DriftLowZ = unchecked((ushort)z); travel.DriftZ = unchecked((ushort)(z >> 12));
    }

    /// <summary>8008868c (called by the init and the battle return's resume init): the pairs 8009afa0 hang together
    /// (800848b4); returns 1.</summary>
    public const uint HangRoutine = 0x8008868c;

    private void Hang(WorldMapLandmarkInstance[] instances)
    {
        for (long pair = Hangs; _program.Half(pair) != -1; pair += 4) instances[Instance + _program.Half(pair + 2)].Parent = Instance + _program.Half(pair);
    }

    public override short Resume(uint routine, WorldMapSeaObjectFrame frame)
    {
        if (routine != HangRoutine) return base.Resume(routine, frame);
        Expect();
        if (_program.Digest(0x8008868c, 0x80088720) != "a03fc9e3923057af") throw new InvalidDataException($"Unverified drifting object hang routine 8008868c: digest {_program.Digest(0x8008868c, 0x80088720)}.");
        Hang(frame.Instances); return 1;
    }

    /// <summary>80088570 (with 8008868c).</summary>
    public void Init(WorldMapLandmarkInstance[] instances, WorldMapTravelState travel)
    {
        Expect();
        Hang(instances);
        Slot.Word(0x54, 4); Slot.Phase = 0; Slot.Word(0x50, 0); Slot.Word(0x58, 0); Slot.Word(0x5c, 0xc);
        Slot.Word(0x2c, unchecked((int)0xffd80000));
        if (travel.DriftPlaced == 0) { travel.DriftPlaced = 1; Slot.Word(0x28, 0); Slot.Word(0x30, 0x480 << 16); }
        else { Slot.Word(0x28, ((short)travel.DriftX << 12) + travel.DriftLowX); Slot.Word(0x30, ((short)travel.DriftZ << 12) + travel.DriftLowZ); }
        Slot.Word(0x40, 0xb50); Slot.Word(0x38, 0xb50); Slot.Word(0x3c, 0); Slot.Half(0x4a, 1);
        Keep(travel);
    }

    /// <summary>80088720.</summary>
    public void Update(WorldMapLandmarkInstance[] instances, WorldMapTravelState travel, WorldMapCylinders cylinders)
    {
        Expect();
        Slot.Word(0x50, (Slot.Word(0x50) + Slot.Word(0x54)) & 0xfff);
        Slot.Word(0x58, (Slot.Word(0x58) + Slot.Word(0x5c)) & 0xfff);
        ScratchAngles = (0, (short)Slot.Word(0x50), 0);   // 8008879c..800887c4
        var turns = new BattlingMatrix[2];
        BattlingMath.RotMatrixYXZ(0, (short)Slot.Word(0x50), 0, ref turns[0]);
        BattlingMath.RotMatrixYXZ(0, (short)Slot.Word(0x58), 0, ref turns[1]);
        foreach (var (store, offset, matrix) in Copies)
        {
            if ((_program.Code(store) & 0xffff) != 0x20 + offset * 0x54) throw new InvalidDataException($"Unverified drifting object copy: {store:x8} holds {_program.Code(store):x8}.");
            var target = instances[Instance + offset]; target.Rotation = turns[matrix]; target.Turned = true;
        }
        int x = Slot.Word(0x28), z = Slot.Word(0x30);
        int dx = travel.YggdrasilX - (x >> 12), dy = (short)travel.YggdrasilY, dz = travel.YggdrasilZ - (z >> 12);
        WorldMapSeaObjects.WrapUnits(_map, ref dx, ref dz);
        int distance = BattlingMath.SquareRoot0(unchecked(dx * dx + dz * dz));
        Slot.Half(0x4a, distance < 0x300 && dy < -0x240 ? 0 : 1);
        int speed = Slot.Half(0x4a);
        unchecked { x += Slot.Word(0x38) * speed; z += Slot.Word(0x40) * speed; }
        WorldMapSeaObjects.Wrap(_map, ref x, ref z); Slot.Word(0x28, x); Slot.Word(0x30, z);
        var body = instances[Instance + 12]; body.X = x >> 12; body.Y = Slot.Word(0x2c) >> 12; body.Z = z >> 12; body.Moved = true;
        cylinders.Register(SlotIndex, x, Slot.Word(0x2c), z, 0x180, 0xc0);
        Keep(travel);
    }

    private static readonly (long Address, uint Code)[] Words =
    [
        (0x80088594, 0x2463ee88), (0x800885a0, 0xaca20054), (0x800885b4, 0xaca2005c), (0x800885cc, 0x3c02ffd8), (0x800885d4, 0x3c020480), (0x800885e4, 0x8442ee82),
        (0x800885ec, 0x9484ee80), (0x80088608, 0x8442ee86), (0x80088610, 0x9463ee84), (0x80088624, 0x24020b50), (0x80088640, 0xa423ee80), (0x80088654, 0xa422ee82),
        (0x80088660, 0xa422ee84), (0x80088674, 0xa423ee86), (0x8008869c, 0x8c42c610), (0x800886c4, 0x9432b688), (0x800886ec, 0x0c02122d), (0x80088778, 0x9432b688),
        (0x80088784, 0x30630fff), (0x80088790, 0x30420fff), (0x800887d4, 0x0c012a4b), (0x800887e8, 0x0c012a4b), (0x80088978, 0x9463ee60), (0x80088990, 0x8442ee62),
        (0x800889a0, 0x9442ee64), (0x800889b4, 0x0c024d4d), (0x800889e0, 0x0c012313), (0x800889e8, 0x28420300), (0x80088a00, 0x2842fdc0), (0x80088a10, 0xa620004a),
        (0x80088a14, 0xa622004a), (0x80088a5c, 0x0c024cd5), (0x80088ac0, 0xac4303f8), (0x80088ad0, 0x24060180), (0x80088ad4, 0x0c022ff5), (0x80088ad8, 0x240700c0),
        (0x80088ae4, 0xa422ee80), (0x80088af8, 0xa422ee82), (0x80088b04, 0xa422ee84), (0x80088b18, 0xa423ee86),
    ];
}

/// <summary>
/// The playable map's object tasks: the list 8009a034[configuration] the set-up registers at 8007272c..8007277c after the fixed
/// list, so from task slot 15, each routine pair one typed task (<see cref="WorldMapSeaObjectTask"/>). The first runner pass
/// runs their inits in slot order; every later frame runs, after the movers, the update of each task whose state is 1 (the
/// runner 80097800 writes each routine's return into the state). They work on the record's landmark instances (80084580) and
/// the campaign words and register their cylinders into the one list the ship tests. A routine pair with no typed task is
/// refused with its addresses.
/// </summary>
public sealed class WorldMapSeaObjectSet
{
    public const long Lists = 0x8009a034, FirstSlot = 15;
    public WorldMapCylinders Cylinders { get; } = new();
    /// <summary>The record's landmark instances (80084580); the battle return's set-up places them again.</summary>
    public WorldMapLandmarkInstance[] Instances { get; private set; }
    private readonly WorldMapPackage _map;
    public IReadOnlyList<WorldMapSeaObjectTask> Tasks => _tasks;
    public WorldMapThames? Thames { get; }
    public WorldMapDrift? Drift { get; }
    private readonly List<WorldMapSeaObjectTask> _tasks = new();
    /// <summary>The instances any task writes, in index order: the map draws them per the tasks' state.</summary>
    public IReadOnlyList<int> Owned { get; }

    /// <summary>The typed task of one routine pair, or null when none is converted.</summary>
    public static WorldMapSeaObjectTask? Create(WorldMapPackage map, int slot, uint init, uint update)
    {
        switch (init, update)
        {
            case (WorldMapThames.InitRoutine, WorldMapThames.UpdateRoutine): return new WorldMapThames(map, slot);
            case (WorldMapDrift.InitRoutine, WorldMapDrift.UpdateRoutine): return new WorldMapDrift(map, slot);
            case (WorldMapSpinningPair.InitRoutine, WorldMapSpinningPair.UpdateRoutine): return new WorldMapSpinningPair(map, slot);
            case (WorldMapStoryObject.InitRoutine, WorldMapStoryObject.UpdateRoutine): return new WorldMapStoryObject(map, slot);
            case (WorldMapIdleObject.InitRoutine, WorldMapIdleObject.UpdateRoutine): return new WorldMapIdleObject(map, slot);
        }
        foreach (var shape in WorldMapStandingCylinder.Shapes) if ((init, update) == (shape.Init, shape.Update)) return new WorldMapStandingCylinder(map, slot, shape);
        foreach (var shape in WorldMapTurnedPair.Shapes) if ((init, update) == (shape.Init, shape.Update)) return new WorldMapTurnedPair(map, slot, shape);
        return null;
    }

    /// <summary>The configuration's list (8009a034), each pair a typed task in its slot; a pair with no typed task is refused.</summary>
    public static IEnumerable<WorldMapSeaObjectTask> List(WorldMapPackage map)
    {
        var program = map.Program; long list = (uint)program.Word(Lists + map.Configuration * 4);
        for (int index = 0; ; index++)
        {
            uint init = (uint)program.Word(list + index * 8), update = (uint)program.Word(list + index * 8 + 4);
            if (init == 0) yield break;
            int slot = (int)FirstSlot + index;
            yield return Create(map, slot, init, update) ?? throw new NotSupportedException($"World-map {map.Configuration} object task slot {slot} ({init:x8} / {update:x8}) is not converted.");
        }
    }

    private WorldMapSeaObjectSet(WorldMapPackage map, WorldMapTravelState travel, int progress)
    {
        _map = map;
        Instances = WorldMapLandmarkInstance.Place(map);
        _tasks.AddRange(List(map));
        Thames = _tasks.Find(task => task is WorldMapThames) as WorldMapThames;
        Drift = _tasks.Find(task => task is WorldMapDrift) as WorldMapDrift;
        var owned = new SortedSet<int>(); foreach (var task in _tasks) owned.UnionWith(task.Owned);
        Owned = new List<int>(owned);
        var frame = Frame(travel, progress);
        foreach (var task in _tasks) task.Slot.State = task.Init(frame);
    }

    /// <summary>A frame's inputs: the instances, the campaign words, the story progress (8006ef64) and the cylinders.</summary>
    public WorldMapSeaObjectFrame Frame(WorldMapTravelState travel, int progress) => new(Instances, travel, progress, Cylinders);

    /// <summary>The configuration's objects, or null when its list names none.</summary>
    public static WorldMapSeaObjectSet? Start(WorldMapPackage map, XenoWorld world) => Start(map, world.WorldMap, world.Variables.Read(0, false));

    public static WorldMapSeaObjectSet? Start(WorldMapPackage map, WorldMapTravelState travel, int progress)
    {
        var set = new WorldMapSeaObjectSet(map, travel, progress);
        return set._tasks.Count == 0 ? null : set;
    }

    /// <summary>One frame of the objects, in slot order after the movers, as the runner 80097800 passes them: state 0 runs the
    /// routine at +0x18 (the listed init, or a resume init), state 1 the update, and the return becomes the state; state 3
    /// does nothing. (No object reaches the runner's states 2 and 4: nothing calls 800977c4 / 800977e0 and no object routine
    /// returns them; such a state is refused.)</summary>
    public void Advance(XenoWorld world) => Advance(Frame(world.WorldMap, world.Variables.Read(0, false)));

    /// <summary>The last of this pass's writes to the scratch 1f8000a0 (<see cref="WorldMapSeaObjectTask.ScratchAngles"/>, in
    /// slot order), or null when no task wrote there.</summary>
    public (short P, short H, short R)? ScratchAngles { get; private set; }

    public void Advance(WorldMapSeaObjectFrame frame)
    {
        ScratchAngles = null;
        foreach (var task in _tasks)
            switch (task.Slot.State)
            {
                case 0: task.Slot.State = task.RunInit(frame); break;
                case 1: task.ClearScratch(); task.Slot.State = task.Update(frame); if (task.ScratchAngles is { } written) ScratchAngles = written; break;
                case 3: break;
                default: throw new NotSupportedException($"World-map object task slot {task.SlotIndex} is in runner state {task.Slot.State} (80097800: 2 waits 8009788c, 4 releases 800978b0), which no object reaches in retail.");
            }
    }

    /// <summary>
    /// The return from a map battle. The map loop's battle start (8009d7cc = 1) leaves the map through 8007299c, which saves the
    /// whole task list (80075460: 0x40 slots of 0x80 bytes to 8005a4e4) and sets arrival bit 0x8000; the map's entry turns that
    /// bit into 8009c894 = 1 (80070f64..80070f7c) and the set-up then restores the list (800723f8 -> 8007565c), places the
    /// record's landmark instances again (8007244c -> 80084580: rotations, places, parents and shown flags as the record has
    /// them, fresh packet buffers) and, instead of registering the lists (800726c0 -> 80072784), puts a resume init into some
    /// slots (800976fc: +0 = 0, +0x18 = the routine; <see cref="ResumeInits"/>). The objects keep every slot word, so each
    /// continues where it stood; a slot given a resume init runs it on the runner's next pass. The cylinder list 8009be6c /
    /// 8009bd04 and the Thames's headings 8009cd68 are not in the saved block: the module runner cleared them with the rest of
    /// the map's bss when the map came back (<see cref="WorldMapCylinders.Clear"/>), and neither the set-up nor the Thames's
    /// re-hang 80087f60 writes them, so the Thames reads zero headings until its updates fill them again (80088200).
    /// </summary>
    public void Resume()
    {
        Cylinders.Clear(); Thames?.ClearHeadings();
        Instances = WorldMapLandmarkInstance.Place(_map);
        foreach (var (slot, routine) in ResumeInits(_map.Program, _map.Configuration))
        {
            var task = _tasks.Find(task => task.SlotIndex == slot) ?? throw new InvalidDataException($"World-map {_map.Configuration}: the battle return registers {routine:x8} in slot {slot}, which holds no object task.");
            task.Slot.State = 0; task.Slot.Init = routine;
        }
    }

    /// <summary>
    /// 80072844..80072908, the set-up's resume branch for the object slots: configurations 3..8 jump through the table 8006faf4
    /// (80072850..80072870) to a run of 800976fc(routine, slot) calls ending at 8007290c; others register none. The run is read
    /// from the program: lui / addiu build the arguments, jal 800976fc registers them after its delay slot, j continues.
    /// </summary>
    public static IReadOnlyList<(int Slot, uint Routine)> ResumeInits(WorldMapProgram program, int configuration)
    {
        program.Expect("battle-return set-up", ResumeWords);
        var inits = new List<(int, uint)>();
        if ((uint)(configuration - 3) >= 6) return inits;
        const long End = 0x8007290c, Register = 0x800976fc;
        var registers = new int[32];
        void Execute(long address)
        {
            uint code = program.Code(address); int rs = (int)(code >> 21) & 31, rt = (int)(code >> 16) & 31; short immediate = unchecked((short)code);
            switch (code >> 26)
            {
                case 0x0f: registers[rt] = immediate << 16; break;                                          // lui
                case 0x09: registers[rt] = unchecked(registers[rs] + immediate); break;                       // addiu
                case 0 when code == 0: break;                                                                 // nop
                default: throw new NotSupportedException($"The battle-return set-up instruction {code:x8} at {address:x8} is not one the resume run uses.");
            }
            registers[0] = 0;
        }
        long pc = (uint)program.Word(0x8006faf4 + (configuration - 3) * 4);
        for (int steps = 0; pc != End; steps++)
        {
            if (steps > 64 || pc < 0x80072878 || pc > End) throw new InvalidDataException($"The battle-return set-up of configuration {configuration} leaves its run at {pc:x8}.");
            uint code = program.Code(pc); long target = (pc & 0xf0000000) | ((code & 0x3ffffff) << 2);
            switch (code >> 26)
            {
                case 0x03:
                    if (target != Register) throw new NotSupportedException($"The battle-return set-up calls {target:x8} at {pc:x8}.");
                    Execute(pc + 4); inits.Add((registers[5], unchecked((uint)registers[4]))); pc += 8; break;
                case 0x02: Execute(pc + 4); pc = target; break;
                default: Execute(pc); pc += 4; break;
            }
        }
        return inits;
    }

    private static readonly (long Address, uint Code)[] ResumeWords =
    [
        (0x800723fc, 0x8c42c894), (0x80072404, 0x14400007), (0x80072424, 0x0c01d597), (0x8007244c, 0x0c021160), (0x800726c4, 0x8c63c894), (0x800726d4, 0x1062002b),
        (0x80072844, 0x3c02800a), (0x80072848, 0x8c42c610), (0x80072850, 0x2443fffd), (0x80072854, 0x2c620006), (0x80072858, 0x1040002c), (0x80072868, 0x8c22faf4), (0x80072870, 0x00400008),
    ];

    /// <summary>The object exits 8008e078 can show (8009b6c4 for slot 15, 8009b6d4 for slot 16): their destinations.</summary>
    public static IEnumerable<WorldMapExit> Exits(WorldMapProgram program)
    {
        foreach (long record in new[] { 0x8009b6c4L, 0x8009b6d4L })
        {
            short H(int offset) => program.Half(record + offset);
            yield return new(H(0), H(2), H(4), H(6), H(8) & 0x3fff, H(8) & 0xc000, H(10), H(12), (WorldMapExitKind)H(14));
        }
    }
}
