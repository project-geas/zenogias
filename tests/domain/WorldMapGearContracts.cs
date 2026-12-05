// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Linq;
using System.IO;
using System.Text.Json;

namespace Xeno.Tests.Domain;

/// <summary>The map's Gear tasks (runtime/worldmap/WorldMapShip.cs WorldMapGear / WorldMapGearFollower / WorldMapPartyTrail,
/// the parked ship's update, WorldMapEncounters.Control.cs) against the retail tasks 1..7 run frame by frame by
/// tests/validate_worldmap_gears.py --export-cases: the parked Gear tasks of an on-foot arrival (8008c364), the shared trail
/// on foot (8008a494, 8008aa88), L2+R2 on foot (80071594..80071688 with 80075d4c) and the Gears after it; and the re-board of
/// the parked sand cruiser (cylinder 8008eb54 / 8008c040, circle 80090d84, Gear phases 8..12, party Gear phases 8..10, ship
/// message 4 and rise 8008f6ec into state 3).</summary>
internal static class WorldMapGearContracts
{
    // Oracle task rows (slots 1..7): status, phase, +0x22, +0x24 hidden, x, y, z, heading, sprite animation +0xaf, +0x58, +0x74, +4.
    private const int Phase = 1, Hidden = 3, X = 4, Y = 5, Z = 6, Heading = 7, Pose = 8, Riders = 10;

    public static void Run(string path, string discs)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path)); var root = document.RootElement;
        using var set = Xeno.Disc.XenoDiscSet.Open(discs);
        var map = WorldMapPackage.Load(set, 1, root.GetProperty("configuration").GetInt32());
        var rules = map.Controls ?? throw new Exception("The installed map has no control rules.");
        int frames = 0, parked = 0, boardFrame = -1, riseFrames = 0, cases = 0; var stats = new ScriptStats();
        foreach (var c in root.GetProperty("cases").EnumerateArray())
        {
            string name = c.GetProperty("name").GetString()!; cases++;
            if (name == "foot") frames += Foot(map, rules, c, ref parked);
            else if (name == "reboard") frames += Reboard(map, rules, c, ref boardFrame, ref riseFrames);
            else if (c.TryGetProperty("steps", out _))
            {
                // A case on another configuration (its own "configuration") runs on that record's map.
                var own = c.TryGetProperty("configuration", out var other) ? WorldMapPackage.Load(set, 1, other.GetInt32()) : map;
                frames += Script(own, own.Controls ?? throw new Exception("The installed map has no control rules."), c, stats);
            }
            else throw new Exception("Unknown Gear case " + name);
        }
        PartySprites(set, map);
        Console.WriteLine($"XENO_WORLDMAP_GEAR_CONTRACT_PASS cases={cases} frames={frames} parked_checks={parked} board_frame={boardFrame} rise_frames={riseFrames}");
        WorldMapPartsContracts.Report();
        Console.WriteLine($"XENO_WORLDMAP_PARTY_CONTRACT_PASS scripted={stats.Cases} steps={stats.Steps} leader_rows={stats.Leaders} gear_heights={stats.GearHeights} member_rows={stats.Members} gear_rows={stats.Gears} ship_rows={stats.Ships} emitter_checks={stats.Emitters} camera_rows={stats.Cameras} flight_rows={stats.Flights} ship_calls={stats.ShipCalls} shadows={stats.Shadows} refused={string.Join(',', stats.Refused)}");
    }

    private static int I(JsonElement row, int index) => row[index].GetInt32();

    /// <summary>The map's party sprite banks (80071d20..80071d98, <see cref="WorldMapProgram.ExpectPartySprites"/>): every party
    /// id 0..11 reads directory 0x24 file id (800288ec(id + 2)) through the one sprite-bank decoder; the field guest (11) gets
    /// file 11, on each disc a byte copy of file 0's bank.</summary>
    private static void PartySprites(Xeno.Disc.XenoDiscSet set, WorldMapPackage map)
    {
        map.Program.ExpectPartySprites(); var line = new System.Text.StringBuilder();
        for (int disc = 1; disc <= 2; disc++)
        {
            var source = set.Disc(disc); int banks = 0;
            for (int id = 0; id < WorldMapProgram.PartySprites; id++)
            {
                var bank = new Xeno.Disc.SpriteBank(source.DirectoryFile(WorldMapProgram.PartySpriteDirectory, WorldMapProgram.PartySpriteFile(id)));
                if (bank.AnimationCount == 0) throw new Exception($"Disc {disc}: party id {id}'s map sprite bank has no animation.");
                banks++;
            }
            var guest = source.DirectoryFile(WorldMapProgram.PartySpriteDirectory, WorldMapProgram.PartySpriteFile(XenoWorld.FieldGuest));
            if (WorldMapProgram.PartySpriteFile(XenoWorld.FieldGuest) != 11) throw new Exception("The guest's map sprite is not directory 0x24 file 11 (800288ec(13)).");
            // 80071d7c..80071d80: a slot's Gear bank is 800288ec(Gear byte + 0x13), directory 0x24 file byte + 0x11 (the program's
            // numbering two ahead), the field guest's from its +0xa18 byte like any other character's.
            if (map.Program.Code(0x80071d80) != 0x24840013) throw new Exception("80071d80 no longer adds 0x13 to the Gear byte.");
            int gearBanks = 0;
            for (int gear = 0; gear < 17; gear++)
            {
                var data = source.DirectoryFile(WorldMapProgram.PartySpriteDirectory, gear + 0x11);
                if (data.Length == 0) continue;
                if (new Xeno.Disc.SpriteBank(data).AnimationCount == 0) throw new Exception($"Disc {disc}: Gear {gear}'s map sprite bank has no animation.");
                gearBanks++;
            }
            line.Append($" disc{disc}_gear_banks={gearBanks}");
            line.Append($" disc{disc}_banks={banks} guest_file=11 guest_is_file0={guest.AsSpan().SequenceEqual(source.DirectoryFile(WorldMapProgram.PartySpriteDirectory, 0))}");
        }
        Console.WriteLine("XENO_WORLDMAP_PARTY_SPRITES_PASS" + line);
    }

    private static (XenoWorld World, WorldMapEncounters Owner, WorldMapArrivalPlace Place) Start(WorldMapPackage map, JsonElement c, bool mounted)
    {
        var world = new XenoWorld(); var ids = c.GetProperty("ids"); var members = new int[3];
        for (int slot = 0; slot < 3; slot++) { members[slot] = I(ids, slot); var member = new CharacterState(members[slot]); world.Roster.AddInactive(member); }
        world.Roster.SetActive(members);
        for (int slot = 0; slot < 3; slot++) { var member = world.PartyRecord(slot)!; world.AssignGear(member, member.Id); member.Mounted = mounted; }
        var (travel, arrival, _) = LoadTravelAndArrival(world, c);
        if (travel.EntryTravelMode(mounted) != c.GetProperty("travel_mode").GetInt32()) throw new Exception("The case's travel mode differs from the flags'.");
        var owner = new WorldMapEncounters(map, false) { Arrival = arrival };
        return (world, owner, arrival);
    }

    private static (WorldMapTravelState Travel, WorldMapArrivalPlace Arrival, JsonElement Place) LoadTravelAndArrival(XenoWorld world, JsonElement c)
    {
        var words = c.GetProperty("words");
        for (int slot = 0; slot < 3; slot++) for (int part = 0; part < 3; part++) world.Variables.Write(WorldMapEncounters.GearWords + slot * 6 + part * 2, I(words[slot], part));
        var ygg = c.GetProperty("yggdrasil"); var travel = world.WorldMap;
        travel.Flags = (ushort)c.GetProperty("flags").GetInt32(); travel.YggdrasilX = (ushort)I(ygg, 0); travel.YggdrasilY = (ushort)I(ygg, 1); travel.YggdrasilZ = (ushort)I(ygg, 2); travel.YggdrasilHeading = (ushort)I(ygg, 3);
        var headings = c.GetProperty("gear_headings"); for (int slot = 0; slot < 3; slot++) travel.Saved[3 + slot] = (ushort)I(headings, slot);
        var place = c.GetProperty("place");
        var arrival = new WorldMapArrivalPlace(I(place, 0), c.TryGetProperty("place_y", out var placeY) ? placeY.GetInt32() : 0, I(place, 1), c.GetProperty("heading").GetInt32(), WorldMapArrivalSource.SavedPlace);
        return (travel, arrival, place);
    }

    /// <summary>A task's place, heading, phase (retail phase 0 runs phase 1's code in both tasks: tables 800707cc, 800708f4,
    /// 80070a50) and visibility against the oracle row.</summary>
    private static void Task(string what, int frame, JsonElement row, int x, int z, int heading, int state, bool hidden)
    {
        int phase = I(row, Phase) == 0 ? 1 : I(row, Phase);
        if (x != I(row, X) || z != I(row, Z) || heading != I(row, Heading) || (state == 0 ? 1 : state) != phase || hidden != (I(row, Hidden) != 0))
            throw new Exception($"{what} frame {frame}: at {x},{z} heading {heading:x} state {state:x} hidden {hidden}, retail {row}.");
    }

    private static void Words(string what, int frame, XenoWorld world, JsonElement words, JsonElement saved)
    {
        for (int slot = 0; slot < 3; slot++)
        {
            for (int part = 0; part < 3; part++)
                if ((world.Variables.Read(WorldMapEncounters.GearWords + slot * 6 + part * 2, false) & 0xffff) != I(words[slot], part)) throw new Exception($"{what} frame {frame}: variable words of slot {slot} differ from retail {words[slot]}.");
            if (world.WorldMap.Saved[3 + slot] != I(saved, 3 + slot)) throw new Exception($"{what} frame {frame}: saved Gear heading of slot {slot} {world.WorldMap.Saved[3 + slot]:x} differs from retail {I(saved, 3 + slot):x}.");
        }
    }

    private static void TrailMatches(string what, int frame, WorldMapPartyTrail trail, JsonElement f)
    {
        var records = f.GetProperty("trail");
        if (trail.Cursor != f.GetProperty("cursor").GetInt32()) throw new Exception($"{what} frame {frame}: trail cursor {trail.Cursor}, retail {f.GetProperty("cursor")}.");
        for (int index = 0; index < trail.Length; index++)
        {
            var (x, z, heading) = trail.Record(index); var r = records[index];
            if (x != I(r, 0) || z != I(r, 1) || heading != I(r, 2)) throw new Exception($"{what} frame {frame}: trail record {index} ({x},{z},{heading:x}) differs from retail {r}.");
        }
    }

    private static int Foot(WorldMapPackage map, WorldMapControlRules rules, JsonElement c, ref int parked)
    {
        var (world, owner, place) = Start(map, c, false);
        owner.BeginFoot(world, place);
        var frames = c.GetProperty("frames"); var trail = owner.Trail!; int count = 0;
        // The init frame: tasks 4..6 parked at their words or hidden (8008c364), pose 3 (8008c28c); the ship parked.
        var first = frames[0]; var tasks = first.GetProperty("tasks");
        for (int slot = 0; slot < 3; slot++)
        {
            var row = tasks[3 + slot];
            if (I(row, Pose) != 3) throw new Exception($"Retail did not pose the parked Gear of slot {slot} as 3: {row}.");
            if (slot == 0) { var g = owner.ParkedGear ?? throw new Exception("No parked Gear task for slot 0."); Task("Parked Gear 4", 0, row, g.X, g.Z, g.Heading, g.State, g.Hidden); }
            else { var f = owner.ParkedFollower(slot) ?? throw new Exception($"No parked Gear task for slot {slot}."); Task($"Parked Gear {4 + slot}", 0, row, f.X, f.Z, f.Heading, f.State, f.Hidden); }
            parked++;
        }
        var ship = owner.Ship ?? throw new Exception("No parked Yggdrasil.");
        Task("Parked ship", 0, tasks[6], ship.X, ship.Z, ship.Heading, ship.State, false);
        Words("Foot init", 0, world, first.GetProperty("words"), first.GetProperty("saved"));
        TrailMatches("Foot init", 0, trail, first);
        // The walk: the player task (task 1, WorldMapLeader) walks with the pad; the trail advances on every step (8008aa88);
        // the members on foot (tasks 2 and 3) stand on its records 0xf and 0x1f behind the cursor, the place 80075d4c hands
        // their Gears.
        var leader = owner.Leader ?? throw new Exception("No player task on foot.");
        for (int frame = 1; frame < frames.GetArrayLength(); frame++)
        {
            var f = frames[frame]; var lead = f.GetProperty("tasks")[0];
            owner.AdvanceFoot(world, f.GetProperty("held").GetInt32(), f.GetProperty("pressed").GetInt32(), 0, false);
            Task("Leader", frame, lead, leader.X, leader.Z, leader.Heading, leader.State, leader.Hidden);
            if (leader.Y != I(lead, Y)) throw new Exception($"Foot walk frame {frame}: leader height {leader.Y}, retail {lead}.");
            TrailMatches("Foot walk", frame, trail, f);
            for (int slot = 1; slot < 3; slot++)
            {
                var member = f.GetProperty("tasks")[slot]; var (mx, mz, mh) = trail.Behind(rules.WalkerSpacing[slot - 1]);
                if (I(member, X) != mx || I(member, Z) != mz || I(member, Heading) != mh) throw new Exception($"Foot walk frame {frame}: party member {slot} (task {1 + slot}) {member} does not stand on trail record -{rules.WalkerSpacing[slot - 1]} ({mx},{mz},{mh:x}).");
            }
            for (int slot = 0; slot < 3; slot++) if (I(f.GetProperty("tasks")[3 + slot], Pose) != 3) throw new Exception($"Foot walk frame {frame}: retail Gear {4 + slot} left pose 3.");
            count++;
        }
        // L2+R2 (gate states are the owner's: no fade, no exit shown, no encounter due).
        owner.FadeFrames = 0;
        if (!owner.FootToggle(world, 3, false, leader.X, leader.Z)) throw new Exception("L2+R2 on foot did not seat the party.");
        var toggled = c.GetProperty("toggled"); var gear = owner.Gear ?? throw new Exception("The leader's Gear did not board.");
        var inGear = toggled.GetProperty("in_gear"); var copy = toggled.GetProperty("copy");
        for (int slot = 0; slot < 3; slot++)
        {
            if ((world.PartyRecord(slot)!.Mounted ? 1 : 0) != I(inGear, slot) || world.WorldMap.GearCopy[slot] != I(copy, slot)) throw new Exception($"L2+R2: slot {slot} in-Gear/copy differ from retail {inGear}/{copy}.");
            if ((world.Variables.Read(WorldMapEncounters.GearWords + slot * 6, false) & 0xffff) != I(toggled.GetProperty("words")[slot], 0)) throw new Exception($"L2+R2: slot {slot}'s field word differs from retail.");
        }
        if (world.WorldMap.TravelMode(true) != toggled.GetProperty("travel_mode").GetInt32()) throw new Exception("L2+R2: the travel mode differs.");
        var toggledTasks = toggled.GetProperty("tasks");
        Task("Boarded Gear 4", 0, toggledTasks[3], gear.X, gear.Z, gear.Heading, gear.State, gear.Hidden);
        for (int slot = 1; slot < 3; slot++) { var f = owner.Followers[slot - 1]!; Task($"Boarded Gear {4 + slot}", 0, toggledTasks[3 + slot], f.X, f.Z, f.Heading, f.State, f.Hidden); }
        // The Gears drive.
        var after = c.GetProperty("after"); int steps = 0, expected = 0;
        for (int frame = 0; frame < after.GetArrayLength(); frame++)
        {
            var f = after[frame];
            owner.AdvanceControl(world, f.GetProperty("held").GetInt32(), f.GetProperty("pressed").GetInt32(), 0, false);
            var t = f.GetProperty("tasks");
            Task("Gear 4", frame, t[3], gear.X, gear.Z, gear.Heading, gear.State, gear.Hidden);
            for (int slot = 1; slot < 3; slot++) { var g = owner.Followers[slot - 1]!; Task($"Gear {4 + slot}", frame, t[3 + slot], g.X, g.Z, g.Heading, g.State, g.Hidden); }
            TrailMatches("Gear drive", frame, trail, f);
            Words("Gear drive", frame, world, f.GetProperty("words"), f.GetProperty("saved"));
            expected += f.GetProperty("steps").GetInt32(); steps = gear.Steps;
            if (steps != expected) throw new Exception($"Gear drive frame {frame}: {steps} encounter steps, retail {expected}.");
            count++;
        }
        return count + 1;
    }

    private static int Reboard(WorldMapPackage map, WorldMapControlRules rules, JsonElement c, ref int boardFrame, ref int riseFrames)
    {
        var (world, owner, place) = Start(map, c, true);
        owner.BeginGears(world, place);
        var frames = c.GetProperty("frames"); var ship = owner.Ship ?? throw new Exception("No parked Yggdrasil."); var gear = owner.Gear!;
        var followers = new[] { owner.Followers[0]!, owner.Followers[1]! }; int count = 0, steps = 0;
        (int X, int Z, int Heading) before = (ship.X, ship.Z, ship.Heading); int boarded = -1;
        void Check(int frame, JsonElement f)
        {
            var t = f.GetProperty("tasks");
            if (owner.Gear != null || frame == boarded)
            {
                Task("Gear 4", frame, t[3], gear.X, gear.Z, gear.Heading, gear.State, gear.Hidden);
                for (int slot = 1; slot < 3; slot++) { var g = followers[slot - 1]; Task($"Gear {4 + slot}", frame, t[3 + slot], g.X, g.Z, g.Heading, g.State, g.Hidden); }
            }
            // Aboard the Gear tasks stay in phase 2, hidden, on the ship's place of the frame before (the owner keeps only
            // their saved words, checked below).
            else for (int slot = 0; slot < 3; slot++) Task($"Aboard Gear {4 + slot}", frame, t[3 + slot], before.X, before.Z, before.Heading, 2, true);
            var s = t[6]; int y = ship.Y;
            if (y - ship.Lift != map.GroundHeight(ship.X, ship.Z) && ship.State is 1 or 0xc) throw new Exception($"Ship frame {frame}: height {y} and lift {ship.Lift} disagree with the ground.");
            // The ship's height is compared once it has updated (the init frame stands it on the ground, 8008e2a0).
            if (frame > 0 && y != I(s, Y)) throw new Exception($"Ship frame {frame}: height {y} (lift {ship.Lift}), retail {s}.");
            Task("Ship", frame, s, ship.X, ship.Z, ship.Heading, ship.State, false);
            if (ship.Riders != I(s, Riders)) throw new Exception($"Ship frame {frame}: {ship.Riders} riders, retail {s}.");
            var cylinders = gear.Cylinders;
            if (cylinders.Hit != f.GetProperty("hit").GetInt32() || cylinders.Hit != 0 && cylinders.Owner != f.GetProperty("owner").GetInt32() || cylinders.Count != f.GetProperty("count").GetInt32())
                throw new Exception($"Frame {frame}: cylinders hit {cylinders.Hit} owner {cylinders.Owner} count {cylinders.Count}, retail {f.GetProperty("hit")} {f.GetProperty("owner")} {f.GetProperty("count")}.");
            bool mounted = world.PartyRecord(0)!.Mounted;
            if (world.WorldMap.Flags != f.GetProperty("flags").GetInt32() || world.WorldMap.TravelMode(mounted) != f.GetProperty("travel_mode").GetInt32()) throw new Exception($"Frame {frame}: flags {world.WorldMap.Flags:x4} travel mode {world.WorldMap.TravelMode(mounted)}, retail {f.GetProperty("flags")} {f.GetProperty("travel_mode")}.");
            var inGear = f.GetProperty("in_gear");
            for (int slot = 0; slot < 3; slot++) if ((world.PartyRecord(slot)!.Mounted ? 1 : 0) != I(inGear, slot)) throw new Exception($"Frame {frame}: in-Gear byte of slot {slot} differs.");
            var position = f.GetProperty("position");
            if (owner.X != I(position, 0) || owner.Z != I(position, 2)) throw new Exception($"Frame {frame}: party place {owner.X},{owner.Z}, retail {position}.");
            Words("Re-board", frame, world, f.GetProperty("words"), f.GetProperty("saved"));
        }
        Check(0, frames[0]);
        for (int frame = 1; frame < frames.GetArrayLength(); frame++)
        {
            var f = frames[frame]; before = (ship.X, ship.Z, ship.Heading);
            var happened = owner.AdvanceControl(world, f.GetProperty("held").GetInt32(), f.GetProperty("pressed").GetInt32(), 0, false);
            if (happened == WorldMapShipEvent.Boarded) boardFrame = boarded = frame;
            if (ship.State == 0xc) riseFrames++;
            Check(frame, f);
            if (owner.Gear != null) { steps += f.GetProperty("steps").GetInt32(); if (gear.Steps != steps) throw new Exception($"Re-board frame {frame}: {gear.Steps} encounter steps, retail {steps}."); }
            count++;
        }
        if (boardFrame < 0 || owner.Gear != null || !owner.Aboard || ship.State != 3) throw new Exception("The re-board did not end aboard in state 3.");
        return count + 1;
    }

    private sealed class ScriptStats { public int Cases, Steps, Members, Gears, Ships, Emitters, Leaders, Cameras, Flights, ShipCalls, GearHeights, Shadows; public readonly System.Collections.Generic.List<string> Refused = new(); }

    /// <summary>A scripted case (tests/validate_worldmap_gears.py case()): the party per slot (ids, in-Gear bytes, Gears), the
    /// arrival's Begin (aboard, the leader riding, or the leader on foot), then every step: an on-foot frame runs
    /// <see cref="WorldMapEncounters.Advance"/> with the leader's retail place, a mover frame <see cref="WorldMapEncounters.AdvanceControl"/>;
    /// 'toggle' is L2+R2 after the frame (on foot <see cref="WorldMapEncounters.FootToggle"/>; riding, the frame's own
    /// dismount). Each step compares tasks 2..7, the in-Gear bytes and their copy, the variable words, the travel mode and
    /// flags, the cylinder list, landmark instances 1..3 and the emitter groups of the party tasks.</summary>
    private static int Script(WorldMapPackage map, WorldMapControlRules rules, JsonElement c, ScriptStats stats)
    {
        string name = c.GetProperty("name").GetString()!;
        var world = new XenoWorld(); var ids = c.GetProperty("ids"); var inGear = c.GetProperty("in_gear"); var gears = c.GetProperty("gears");
        var active = new System.Collections.Generic.List<int>(); int guest = -1;
        for (int slot = 0; slot < 3; slot++) { int id = I(ids, slot); if (id == 0xff) continue; if (id == XenoWorld.FieldGuest) { guest = active.Count; continue; } world.Roster.AddInactive(new CharacterState(id)); active.Add(id); }
        world.Roster.SetActive(active.ToArray());
        if (guest >= 0) world.RestoreGuest(true, guest);
        for (int slot = 0; slot < 3; slot++)
            if (world.PartyRecord(slot) is { } member)
            {
                int gear = gears.TryGetProperty(member.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), out var g) ? g.GetInt32() : 0xff;
                if (gear != 0xff) world.AssignGear(member, gear);
                member.Mounted = I(inGear, slot) != 0;
            }
        // The guest's Gear byte (campaign +0x26c + 0xa0 + 11 * 0xa4 = +0xa18, byte +0xa0 of Gear record 0, which no typed field
        // holds): the campaign's carried record keeps it.
        if (gears.TryGetProperty("11", out var guestByte))
        {
            const int at = XenoWorld.CharacterRecords + 0xa0 + XenoWorld.FieldGuest * XenoWorld.CharacterRecordSize;
            world.RecordCarried = new byte[XenoMemoryCard.RecordSize]; world.RecordCarried[at] = (byte)guestByte.GetInt32();
            if (world.CampaignByte(at) != guestByte.GetInt32()) throw new Exception("The guest's Gear byte is not the campaign's +0xa18.");
        }
        var (travel, arrival, place) = LoadTravelAndArrival(world, c);
        // 80073300 at the entry: the saved place the members' inits read (+0x1820..+0x1824) is the arrival's here.
        // 8008a4e0..8008a514 (task 1's init, before tasks 2 and 3): its place and heading; on foot the place is the arrival's,
        // riding or aboard it is still the cleared origin.
        if (c.GetProperty("travel_mode").GetInt32() < 4 && I(inGear, 0) == 0) { travel.Saved[0] = (ushort)(I(place, 0) >> 12); travel.Saved[1] = (ushort)(I(place, 1) >> 12); }
        travel.Saved[2] = (ushort)c.GetProperty("heading").GetInt32();
        var owner = new WorldMapEncounters(map, false) { Arrival = arrival };
        owner.StartEffects(1);
        int mode = c.GetProperty("travel_mode").GetInt32();
        if (mode >= 4) owner.BeginShip(world, arrival);
        else if (I(inGear, 0) != 0) owner.BeginGears(world, arrival);
        else owner.BeginFoot(world, arrival);
        if (owner.TravelMode != mode) throw new Exception($"{name}: travel mode {owner.TravelMode}, retail {mode}.");
        // 80071d6c..80071d98: the set-up loads the guest's Gear bank from its +0xa18 byte (none for 0xff).
        if (guest >= 0 && gears.TryGetProperty("11", out var guestGear) && owner.CharacterGearByte(world, XenoWorld.FieldGuest) != guestGear.GetInt32()) throw new Exception($"{name}: the guest's Gear byte {owner.CharacterGearByte(world, XenoWorld.FieldGuest):x}, retail {guestGear.GetInt32():x}.");
        // With the camera tasks (slots 9 and 10 after the movers; their inits after the ship's, 80091430 / 80091b54).
        bool camera = c.TryGetProperty("camera", out var withCamera) && withCamera.GetInt32() != 0;
        if (camera) owner.StartCamera(mode, c.GetProperty("heading").GetInt32());
        var steps = c.GetProperty("steps"); stats.Cases++;
        var emitters = new System.Collections.Generic.Dictionary<int, bool>();
        int[] groups = [0x2c, 0x2d, 0x2e, 0x2f, 0x30, 0x31, 5, 6, 7];
        for (int index = 0; index < steps.GetArrayLength(); index++)
        {
            var f = steps[index]; string kind = f.GetProperty("kind").GetString()!;
            bool nextToggle = index + 1 < steps.GetArrayLength() && steps[index + 1].GetProperty("kind").GetString() == "toggle", ridingBefore = owner.Gear != null;
            try
            {
                // The object task's cylinder the oracle registers before each frame (8008bfd4, after the movers' frame before).
                if (kind is "init" or "frame" or "message" && c.TryGetProperty("standin", out var standin))
                    owner.PartyCylinders.Register(I(standin, 0), I(standin, 1), I(standin, 2), I(standin, 3), I(standin, 4), I(standin, 5));
                if (kind == "frame")
                {
                    int held = f.GetProperty("held").GetInt32(), pressed = f.GetProperty("pressed").GetInt32();
                    if (nextToggle) owner.FadeFrames = 0;
                    if (owner.Gear != null || owner.Ship is { State: not (0 or 1) } || owner.Ship is { Wait: > 0 } || owner.Stranded) owner.AdvanceControl(world, held, pressed, camera ? owner.Camera!.Yaw & 0xfff : 0, false);
                    else owner.AdvanceFoot(world, held, pressed, camera ? owner.Camera!.Yaw & 0xfff : 0, false);
                    if (camera) owner.CameraFrame(held, c.GetProperty("heading").GetInt32());
                }
                else if (kind == "message")
                {
                    // 80097770 before the frame, as the case's sender calls it; then the frame.
                    var m = f.GetProperty("message"); int task = I(m, 0), message = I(m, 1);
                    // 80097770 to task 1, 2 / 3 or 5 / 6 (the typed owners' one message slot each).
                    bool taken = task switch
                    {
                        1 => (owner.Leader ?? throw new Exception($"{name}: message to a player task that does not live.")).Send(message),
                        2 or 3 => owner.Members[task - 2]!.Send(message),
                        5 or 6 => ((IWorldMapTaskTarget)(owner.GearTask(task - 4) ?? throw new Exception($"{name}: message to Gear task {task}, which does not live."))).Send(message),
                        _ => throw new Exception($"{name}: message to task {task}."),
                    };
                    if (taken != (I(m, 2) != 0)) throw new Exception($"{name} step {index}: message {message} to task {task} taken {taken}, retail {m}.");
                    if (owner.Gear != null) owner.AdvanceControl(world, 0, 0, 0, false); else owner.AdvanceFoot(world, 0, 0, 0, false);
                }
                else if (kind == "resume") owner.ResumeTasks();
                else if (kind is "menu" or "battle")
                {
                    // The bytes copied (the menu's opening 800758fc, or 80071814 as a battle is chosen), the Gear option
                    // (801e27f0: a mounted member gets off, one with a Gear gets on) per slot, then 80075d4c (the menu's
                    // return, or the battle return before the resume routines).
                    WorldMapEncounters.CopyGearBytes(world);
                    foreach (var at in f.GetProperty("slots").EnumerateArray())
                        if (world.PartyRecord(at.GetInt32()) is { } record) record.Mounted = !record.Mounted && record.Gear.Id >= 0;
                    owner.Regroup(world);
                    if (kind == "battle") owner.ResumeTasks();
                }
                else if (kind == "toggle" && owner.Gear == null)
                {
                    var lead = owner.Leader ?? throw new Exception($"{name}: L2+R2 on foot with no player task."); owner.FadeFrames = 0;
                    owner.FootToggle(world, 3, false, lead.X, lead.Z);
                }
            }
            catch (Exception error) { throw new Exception($"{name} step {index}: {error.Message}", error); }
            if (camera && kind is "frame" or "resume") Flight(name, index, f, owner, stats);
            else if (kind == "frame" && owner.Ship is { } calling) ShipCalls($"{name} step {index}", f, calling, stats);
            foreach (var call in f.GetProperty("calls").EnumerateArray())
            {
                long routine = call[0].GetInt64(); int group = call[1].GetInt32();
                if (Array.IndexOf(groups, group) < 0) continue;
                if (routine == 0x80089160) emitters[group] = true; else if (routine == 0x800894c8) emitters[group] = false;
            }
            // 80074794: the ground shadows the movers registered this step, in the runner's order.
            var retailShadows = f.GetProperty("calls").EnumerateArray().Where(call => call[0].GetInt64() == 0x80074794).Select(call => $"{call[1].GetInt32()}:{call[2].GetInt32()}:{call[3].GetInt32()}").ToList();
            var ownShadows = owner.Shadows.Take().Select(r => $"{r.Kind}:{r.X}:{r.Z}").ToList();
            if (!ownShadows.SequenceEqual(retailShadows)) throw new Exception($"{name} step {index} ({kind}): shadows [{string.Join(' ', ownShadows)}], retail [{string.Join(' ', retailShadows)}].");
            stats.Shadows += ownShadows.Count;
            if (kind == "frame" && nextToggle && ridingBefore) continue;   // riding: the toggle row checks the frame
            Compare(name, index, f, world, owner, rules, map, stats);
            foreach (var (group, on) in emitters)
            {
                bool live = (owner.Effects!.Emitters[group * WorldMapEffects.GroupSize * WorldMapEffects.EmitterSize + 0x4f] & 0x80) != 0;
                if (live != on) throw new Exception($"{name} step {index}: emitter group {group:x} is {(live ? "on" : "off")}, retail {(on ? "started" : "stopped")} it.");
                stats.Emitters++;
            }
            stats.Steps++;
        }
        return steps.GetArrayLength();
    }

    /// <summary>The camera record and tasks against the oracle (8009bd38 pitch / yaw / roll, 8009d3f0, slots 9 and 10's state and
    /// message), the flight's words while the ship flies or lands, and the ship's emitter and music calls this frame.</summary>
    private static void Flight(string name, int index, JsonElement f, WorldMapEncounters owner, ScriptStats stats)
    {
        string at = $"{name} step {index}"; var camera = owner.Camera!; var words = f.GetProperty("camera"); var tasks = f.GetProperty("camera_tasks");
        int[] own = [camera.Pitch, camera.Yaw, camera.Roll, camera.Distance, camera.WorldState, camera.WorldMessage, camera.CameraState, camera.CameraMessage];
        int[] retail = [I(words, 0), I(words, 1), I(words, 2), I(words, 3), I(tasks, 0), I(tasks, 1), I(tasks, 2), I(tasks, 3)];
        if (!own.AsSpan().SequenceEqual(retail)) throw new Exception($"{at}: camera [{string.Join(',', own)}], retail [{string.Join(',', retail)}].");
        // Slot 10's +0x50 step, +0x54 / +0x58 the wanted distance and pitch, +0x60 the pitch in 20.12; slot 9's place +0x28..+0x30.
        int[] ownSlots = [camera.Index, camera.WantedDistance, camera.WantedPitch, camera.PitchAccumulated, camera.Place[0], camera.Place[1], camera.Place[2]];
        int[] retailSlots = [I(tasks, 6), I(tasks, 7), I(tasks, 8), I(tasks, 9), I(tasks, 10), I(tasks, 11), I(tasks, 12)];
        if (!ownSlots.AsSpan().SequenceEqual(retailSlots)) throw new Exception($"{at}: camera slots [{string.Join(',', ownSlots)}], retail [{string.Join(',', retailSlots)}] (ship state {owner.Ship?.State} riders {owner.Ship?.Riders} messages {string.Join(' ', owner.Ship?.Messages ?? new())} camera msg {camera.CameraMessage}).");
        stats.Cameras++;
        // Slot 8: state, message, the angles +0x50 / +0x54 and speeds +0x58 / +0x5c.
        var parts = f.GetProperty("spin"); var p = owner.ShipParts!;
        int[] ownParts = [p.State, p.Message, p.AngleTwo, p.AngleThree, p.SpeedTwo, p.SpeedThree];
        if (!Enumerable.Range(0, 6).All(i => ownParts[i] == I(parts, i))) throw new Exception($"{at}: slot 8 [{string.Join(',', ownParts)}], retail {parts}.");
        WorldMapPartsContracts.Check(at, f, owner);
        if (owner.Ship is not { } ship) return;
        if (ship.State is 2 or 0x10)
        {
            var flight = f.GetProperty("flight"); var mine = ship.FlightWords();
            // +0x58, +0x5c, +0x60, +0x64, +0x68 (the landing ground, phase 0x10 only), +0x6c, +0x70, +0x78 (landing only), +0x7c.
            for (int word = 0; word < 9; word++)
            {
                if (word is 4 or 7 && ship.State != 0x10) continue;
                if (mine[word] != I(flight, word)) throw new Exception($"{at}: flight word {word} {mine[word]:x}, retail {I(flight, word):x} (all [{string.Join(',', mine)}] vs {flight}).");
            }
            stats.Flights++;
        }
        ShipCalls(at, f, ship, stats);
    }

    /// <summary>The Yggdrasil task's emitter and music calls this frame against the retail log.</summary>
    private static void ShipCalls(string at, JsonElement f, WorldMapShip ship, ScriptStats stats)
    {
        string Call(JsonElement call) => $"{call[0].GetInt64():x8}({string.Join(',', call.EnumerateArray().Skip(1).Select(v => v.GetInt64()))})";
        int[] groups = [0, 1, 2, 3, 4, 0x3c, 0x3d, 0x3e, 0x3f];
        var retailCalls = f.GetProperty("calls").EnumerateArray().Where(call => call[0].GetInt64() is 0x80089160 or 0x800894c8 && Array.IndexOf(groups, call[1].GetInt32()) >= 0 || call[0].GetInt64() is 0x8003a89c or 0x800767d4).Select(Call).ToList();
        var ownCalls = ship.Calls.Where(call => Array.IndexOf(groups, call.Arguments[0]) >= 0).Select(call => $"{call.Routine:x8}({string.Join(',', call.Arguments)})")
            .Concat(ship.MusicCalls.Select(call => call.Routine == WorldMapShip.MusicVolume ? $"{call.Routine:x8}({call.A},{call.B})" : $"{call.Routine:x8}({call.A})")).ToList();
        // Retail logs each call where it is made: the music calls come before the boarding's emitter start (8008e9dc), after the
        // launch's (8008f6dc: none then), and the landing's switch before its stops (8008f760 / 8008f838).
        if (!ownCalls.OrderBy(x => x).SequenceEqual(retailCalls.OrderBy(x => x))) throw new Exception($"{at}: ship calls [{string.Join(' ', ownCalls)}], retail [{string.Join(' ', retailCalls)}].");
        stats.ShipCalls += ownCalls.Count;
    }

    private static void Compare(string name, int index, JsonElement f, XenoWorld world, WorldMapEncounters owner, WorldMapControlRules rules, WorldMapPackage map, ScriptStats stats)
    {
        var t = f.GetProperty("tasks"); string at = $"{name} step {index}";
        bool aboardNow = owner.Gear == null && (owner.Ship is { State: not (0 or 1) } || owner.Stranded || owner.Ship is { Wait: > 0 });
        if (owner.Leader is { } leader && owner.Gear == null && !aboardNow)
        {
            Task($"{at} leader", index, t[0], leader.X, leader.Z, leader.Heading, leader.State, leader.Hidden);
            if (I(t[0], Pose) != leader.Pose) throw new Exception($"{at}: leader pose {leader.Pose}, retail {t[0]}.");
            if (I(t[0], 9) != leader.Count) throw new Exception($"{at}: leader +0x58 {leader.Count}, retail {t[0]}.");
            // +0x2c: the ground at the init, the mover's ground - 0x4000 after a step (8008aa64), the Gear's / the ship's copied.
            if (leader.Y != I(t[0], Y)) throw new Exception($"{at}: leader height {leader.Y}, retail {t[0]}.");
            stats.Leaders++;
        }
        for (int slot = 1; slot < 3; slot++)
        {
            var row = t[slot]; var member = owner.Members[slot - 1];
            if (I(row, 0) == 3) { if (member != null) throw new Exception($"{at}: member task {1 + slot} lives, retail ended it."); continue; }
            if (member == null) throw new Exception($"{at}: no member task {1 + slot}, retail {row}.");
            Task($"{at} member {1 + slot}", index, row, member.X, member.Z, member.Heading & 0xffff, member.State, member.Hidden);
            if (I(row, Pose) != member.Pose) throw new Exception($"{at}: member {1 + slot} pose {member.Pose}, retail {row}.");
            stats.Members++;
        }
        bool aboard = owner.Gear == null && (owner.Ship is { State: not (0 or 1) } || owner.Stranded || owner.Ship is { Wait: > 0 });
        for (int slot = 0; slot < 3 && !aboard; slot++)
        {
            var row = t[3 + slot];
            (int X, int Z, int H, int State, bool Hidden, int Pose)? task = slot == 0
                ? (owner.Gear ?? owner.ParkedGear) is { } g ? (g.X, g.Z, g.Heading, g.State, g.Hidden, g.Pose) : null
                : owner.GearTask(slot) is { } p ? (p.X, p.Z, p.Heading, p.State, p.Hidden, p.Pose) : null;
            if (I(row, 0) == 3) { if (task != null) throw new Exception($"{at}: Gear task {4 + slot} lives, retail ended it."); continue; }
            if (task is not { } k) throw new Exception($"{at}: no Gear task {4 + slot}, retail {row}.");
            Task($"{at} Gear {4 + slot}", index, row, k.X, k.Z, k.H & 0xffff, k.State, k.Hidden);
            // The leader's Gear's +0x2c (WorldMapGear.Y): the ground at its inits and walk steps, the mover's ground - 0x4000 after a
            // drive step, task 1's when L2+R2 boards it (80075d90..80075da8).
            if (slot == 0 && (owner.Gear ?? owner.ParkedGear) is { } own && own.Y != I(row, Y)) throw new Exception($"{at}: Gear 4 height {own.Y}, retail {row}.");
            if (slot == 0) stats.GearHeights++;
            if ((slot > 0 || !EncountersInGear(world, 0)) && I(row, Pose) != k.Pose) throw new Exception($"{at}: Gear {4 + slot} pose {k.Pose}, retail {row}.");
            stats.Gears++;
        }
        if (owner.Ship is { } ship)
        {
            var s = t[6];
            Task($"{at} ship", index, s, ship.X, ship.Z, ship.Heading, ship.State, false);
            if (index > 0 && ship.Y != I(s, Y)) throw new Exception($"{at}: ship height {ship.Y}, retail {s}.");
            if (ship.Riders != I(s, Riders)) throw new Exception($"{at}: ship riders {ship.Riders}, retail {s}.");
            var parts = f.GetProperty("parts");
            for (int part = 0; part < 3; part++) if ((I(parts, part) != 0) != ship.PartsHidden) throw new Exception($"{at}: landmark instance {part + 1} hidden {ship.PartsHidden}, retail {parts}.");
            // Aboard with no object task the owner keeps no list: retail's is empty then.
            var cylinders = ship.Cylinders ?? new WorldMapCylinders();
            if (cylinders.Count != f.GetProperty("count").GetInt32() || cylinders.Hit != f.GetProperty("hit").GetInt32() || cylinders.Hit != 0 && cylinders.Owner != f.GetProperty("owner").GetInt32())
                throw new Exception($"{at}: cylinders count {cylinders.Count} hit {cylinders.Hit} owner {cylinders.Owner}, retail {f.GetProperty("count")} {f.GetProperty("hit")} {f.GetProperty("owner")}.");
            stats.Ships++;
        }
        var bytes = f.GetProperty("in_gear"); var copy = f.GetProperty("copy");
        for (int slot = 0; slot < 3; slot++)
            if ((WorldMapEncounters.InGear(world, slot) ? 1 : 0) != I(bytes, slot) || world.WorldMap.GearCopy[slot] != I(copy, slot)) throw new Exception($"{at}: in-Gear bytes / copy of slot {slot} differ from retail {bytes} / {copy}.");
        if (owner.TravelMode != f.GetProperty("travel_mode").GetInt32() || world.WorldMap.Flags != f.GetProperty("flags").GetInt32()) throw new Exception($"{at}: travel mode {owner.TravelMode} flags {world.WorldMap.Flags:x4}, retail {f.GetProperty("travel_mode")} {f.GetProperty("flags")}.");
        Words(at, index, world, f.GetProperty("words"), f.GetProperty("saved"));
    }

    private static bool EncountersInGear(XenoWorld world, int slot) => WorldMapEncounters.InGear(world, slot);
}
