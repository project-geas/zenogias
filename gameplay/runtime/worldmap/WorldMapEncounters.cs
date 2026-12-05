// SPDX-License-Identifier: AGPL-3.0-only
using System;

namespace Xeno;

/// <summary>The world map's random encounters: the step timer (80075228, 8007528c), the frame check of the map
/// loop (80071774..80071868) and the weighted selection (80075e7c), over the campaign's retail random seed
/// (8003fa38, the campaign's one generator XenoWorld.NextRandom on seed 8005a1fc). One instance lives as long as its map scene, so a battle returns to the same timers, as retail
/// does by saving and restoring them (80075460, 80075780).</summary>
public sealed partial class WorldMapEncounters
{
    public readonly WorldMapPackage Package;
    /// <summary>8009c854: step numbers on which an encounter falls due.</summary>
    public readonly ushort[] Timers = new ushort[16];
    /// <summary>8009bcc4 timers in use, 8009be40 period in steps, 8009d64c steps until the refill, 8009d80c timers
    /// that reached zero on this frame's step.</summary>
    public int Count, Period, Countdown, Due;
    /// <summary>8009d554: set on every map entry (80071308), cleared when a battle or an exit starts.</summary>
    public bool Enabled;
    /// <summary>Frames until the fader clears its busy flag 8009c178: it starts at 0xf8 and loses 4 per frame.</summary>
    public int FadeFrames;
    /// <summary>The level slot 0's fader 800925a0 draws this frame: it starts at 0xf8 (800923dc) and each update draws the level,
    /// then lowers it by the step 8009d3cc (4, 80072324) until it falls below 0 (800928e0..80092904, the busy flag cleared),
    /// so the level drawn is the frames left times the step; 0 once the fade is done.</summary>
    public int FadeLevel => System.Math.Min(FadeFrames * Package.Program.FadeStep, Package.Program.FadeTop);
    /// <summary>The region and formation the last check chose; Formation is -1 while no battle is requested.</summary>
    public int Region = -1, Formation = -1, Source = -1;
    /// <summary>Whether every formation this map can select is installed. A map that is not armed draws nothing
    /// and never starts a battle; the installer records the missing formations.</summary>
    public bool Armed;
    public int Steps { get; private set; }
    private bool _entered, _arrived;
    private int _lastX, _lastZ;

    /// <summary>Where the map's arrival placed the party (<see cref="WorldMapArrivalRoutine"/>), null before the map starts.</summary>
    public WorldMapArrivalPlace? Arrival { get; set; }

    public WorldMapEncounters(WorldMapPackage package, bool armed) { Package = package; Armed = armed; }

    /// <summary>80075228: clear the timers; the first step refills them.</summary>
    public void Reset(ushort travelFlags)
    {
        Array.Clear(Timers); Countdown = 1; Period = (travelFlags & 0x4000) != 0 ? Package.AboardPeriod : Package.FootPeriod; Count = Package.EncounterCount; Due = 0;
    }

    /// <summary>8007528c: one movement step of the party.</summary>
    public void Step(Func<int> random)
    {
        Steps++;
        if (--Countdown == 0)
        {
            if (Count > 0 && Period == 0) throw new InvalidOperationException("The encounter period is zero.");
            for (int timer = 0; timer < Count; timer++)
            {
                int step;
                if (timer == 0) step = random() % Period + 1;
                else
                {
                    bool repeated;
                    do
                    {
                        step = random() % Period + 1; repeated = false;
                        for (int earlier = 0; earlier < timer; earlier++) if ((short)Timers[earlier] == step) { repeated = true; break; }
                    } while (repeated);
                }
                Timers[timer] = unchecked((ushort)step);
            }
            Countdown = Period;
        }
        Due = 0;
        for (int timer = 0; timer < Count; timer++) if (--Timers[timer] == 0) Due++;
    }

    /// <summary>80075e7c: choose a formation of the region under the point. A region whose row sums to zero has no battle.</summary>
    public bool Select(int x, int z, int progress, Func<int> random, out int region, out int formation)
    {
        if (!Package.HasRegions) throw new InvalidOperationException($"World-map record {Package.Configuration} has no encounter regions (ten-section metadata).");
        region = Package.EncounterRegion(x, z); formation = -1;
        var weights = Package.Regions[region].Weights.AsSpan(Package.EncounterRow(progress) * 16, 16);
        int sum = 0; foreach (byte weight in weights) sum += weight;
        if (sum <= 0) return false;
        // The routine consumes roll + 1 units of weight; the formation holding the last unit is chosen.
        int remaining = random() % sum + 1; formation = 0;
        while (true)
        {
            int weight = weights[formation];
            if (remaining <= weight) return true;
            remaining -= weight; formation++;
        }
    }

    /// <summary>80071774..80071858, after this frame's step: with no fade, no menu request, the party outside every
    /// exit and message region, encounters enabled and a timer due, the selection runs; a chosen formation
    /// disables encounters, which ends the map loop (800719c0). The field scene carries the party on foot, so the
    /// regions are those of exit group 0 (8008ab10).</summary>
    public bool Check(int x, int z, int progress, bool busy, Func<int> random, int group = 0)
    {
        if (FadeFrames != 0 || busy || !Enabled || Due == 0 || group >= 0 && Package.ExitAt(group, x, z) >= 0) return false;
        if (!Select(x, z, progress, random, out int region, out int formation)) return false;
        Region = region; Formation = formation; Source = Package.Regions[region].Source; Enabled = false;
        return true;
    }

    /// <summary>The encounter part of a map frame for a party moved by its place alone (no player task: the encounter harness):
    /// the fader, the step when the place changed, then the map loop's check. Returns true when a battle must start; Region,
    /// Formation and Source then name it. A chosen battle freezes the map until Enter. <paramref name="busy"/> is a pending
    /// menu or departure. A map whose player task walks the party runs <see cref="AdvanceFoot"/> instead.</summary>
    public bool Advance(XenoWorld world, int x, int z, int heading, bool busy)
    {
        if (Leader != null) throw new InvalidOperationException("The player task walks the party (AdvanceFoot); its place is not set from outside.");
        _partyX = x; _partyZ = z; _partyY = null;
        if (Formation >= 0) return false;
        if (!_entered) { Reset(world.WorldMap.Flags); Enter(); _entered = true; }
        StartSeaObjects(world);
        // An arrival places the party (80073398); only movement after it is a step.
        if (_arrived) { _lastX = x; _lastZ = z; _arrived = false; }
        if (FadeFrames > 0) FadeFrames--;
        bool moved = x != _lastX || z != _lastZ; _lastX = x; _lastZ = z;
        SeaObjects?.Advance(world);
        // A map that is not armed keeps its entry state and fade (the menu reads them) but never steps or draws.
        if (!Armed) return false;
        if (moved) Step(world.NextRandom);
        bool start = Check(x, z, world.Variables.Read(0, false), busy, world.NextRandom);
        // 80071868 clears the due count every frame, so an encounter that falls due behind a gate is lost.
        Due = 0;
        return start;
    }

    /// <summary>One map frame on foot (runner order 80097800): the player task (task 1, <see cref="WorldMapLeader"/>) with the
    /// pad and the camera heading 8009bd3a, the tasks after it (2..7, <see cref="FootTasks"/>), the object tasks (slots 15..),
    /// then the map loop: the encounter step of an accepted step (8008aadc) and the check (80071774..80071868). Returns true
    /// when a battle must start.</summary>
    public bool AdvanceFoot(XenoWorld world, int held, int pressed, int camera, bool busy)
    {
        var leader = Leader ?? throw new InvalidOperationException("No player task walks the party.");
        Confirmed = 0;
        if (Formation >= 0) return false;
        if (!_entered) { Reset(world.WorldMap.Flags); Enter(); _entered = true; }
        StartSeaObjects(world);
        if (FadeFrames > 0) FadeFrames--;
        bool stepped = false;
        if (!ResumeFrame(world))
        {
            BindTaskEmitters(world);
            stepped = leader.Frame(held, pressed, camera, TravelMode, FootCylinders, LeaderParty(world));
            if (leader.State != 2) { _partyX = leader.X; _partyZ = leader.Z; _partyY = leader.Y; }   // 8008ab24 / 8008adc0: 8009d55c
            WalkerShadow(leader.Hidden, leader.X, leader.Z);   // 8008b274..8008b288
            // 8008b240..8008b270: the update stores its place and heading as the saved place (+0x1820/22/24).
            world.WorldMap.Saved[0] = unchecked((ushort)(leader.X >> 12)); world.WorldMap.Saved[1] = unchecked((ushort)(leader.Z >> 12)); world.WorldMap.Saved[2] = unchecked((ushort)leader.Heading);
            // 8008a854..8008a868: circle in a shown exit (or a shown contact exit) ends the walk and the map's encounters.
            if (leader.Confirmed) { Confirmed = 1; Enabled = false; }
            FootTasks(world);
        }
        SeaObjects?.Advance(world);   // the object tasks (slots 15..) run their updates, or their resume inits (WorldMapSeaObjectSet)
        ObjectAngles();
        if (!Armed) { Due = 0; return false; }
        if (stepped) Step(world.NextRandom);
        bool start = Gear == null && !Aboard && Check(_partyX, _partyZ, world.Variables.Read(0, false), busy, world.NextRandom);
        Due = 0;
        return start;
    }

    /// <summary>A scripted Yggdrasil sequence owns the map while it runs (arrival modes 3, 4 and 5 start one, 8008e474; mode 2 is
    /// the player's ship surfacing, BeginShip); encounters, the party task and the menu read are idle then.</summary>
    public WorldMapYggdrasil? Departure { get; private set; }
    /// <summary>The departure's arrival mode once it has named its field (8008fef8..8008ff38), else 0.</summary>
    public int DepartureFinished { get; private set; }
    private int _departureMode;
    /// <summary>Map frames the departure has run.</summary>
    public int DepartureFrames { get; private set; }

    /// <summary>80073448 + 8008e190: an aboard arrival in a scripted mode starts the Yggdrasil at the saved position
    /// when travel flag 0x2000 is set (and clears it), otherwise at the entry point.</summary>
    public void BeginDeparture(XenoWorld world, int mode, WorldMapArrivalPlace place)
    {
        var travel = world.WorldMap; var rules = Package.Yggdrasil ?? throw new InvalidOperationException("The installed map has no Yggdrasil rules.");
        if (!travel.Aboard) throw new InvalidOperationException($"World-map arrival mode {mode} needs the party aboard the Yggdrasil (travel flag 0x4000).");
        // The place is the one arrival routine's (WorldMapArrivalRoutine: entry point, or with flag 0x2000 the saved place).
        int x = place.X >> 12, z = place.Z >> 12;
        Departure = new WorldMapYggdrasil(rules, mode, x, z, travel.YggdrasilHeading, travel.YggdrasilType, Package, travel.TravelMode(false), place.Y); _departureMode = mode; _entered = true; Enabled = false;
        // 8008e458: the init stores the place and height; the set-up registered the object tasks (8007272c) beside it.
        Departure.Store(travel);
        StartSeaObjects(world);
    }

    /// <summary>One map frame of the departure; the campaign's saved cells follow the ship.</summary>
    public bool AdvanceDeparture(XenoWorld world)
    {
        if (Departure is not { } ship || DepartureFinished != 0) return false;
        ship.Camera ??= Camera; ship.Surface ??= Surface;
        bool done = ship.Advance(); ship.Store(world.WorldMap); DepartureFrames++;
        // 80097770 to the camera tasks: slot 9 (0xf 8008fd34, 0x10 8008fff0, 0x11 800902f0), slot 10 (0x11 8009022c).
        if (Camera is { } camera) foreach (var (slot, message) in ship.Messages) if (slot == 9) camera.MessageWorld(message); else if (slot == 10) camera.MessageCamera(message);
        // The runner (80097800) passes the object tasks (slots 15..) after the ship (slot 7) while it flies the departure too.
        SeaObjects?.Advance(world);
        if (done) { DepartureFinished = _departureMode; Enabled = false; }
        return done;
    }

    /// <summary>The party's last map position (20.12) seen by Advance.</summary>
    public int X => _partyX;
    public int Z => _partyZ;
    private int _partyX, _partyZ;

    /// <summary>80090b88..80090c44 (party task): the triangle press edge (0x10) requests the main menu only while the
    /// party stands outside every exit and message region of its group (0x80094238 leaves the shown name 8009bd24
    /// and the message 800a2e68 at -1). The field scene carries the party on foot: group 0.</summary>
    public bool MenuRequested(int pressed, bool pending) => (pressed & 0x10) != 0 && !pending && Departure == null && Package.ExitAt(0, _partyX, _partyZ) < 0;

    /// <summary>80071890..800718e8 (map loop): a pending request opens the menu only with no fade (8009c178) and
    /// encounters enabled (8009d554); otherwise it is dropped (80071974). Travel modes 1..3 open the kernel menu
    /// (0x8001c634); the Yggdrasil modes 4..7 return to the bridge instead (0x8007193c, not converted).</summary>
    public bool MenuDispatchable(int travelMode)
    {
        if (travelMode is < 1 or > 3) throw new InvalidOperationException($"World-map travel mode {travelMode} does not open the main menu.");
        return FadeFrames == 0 && Enabled;
    }

    /// <summary>Map entry and the return from a battle: encounters are enabled again and the fade restarts (800712f0..80071308, 800723dc).</summary>
    public void Enter() { Enabled = true; FadeFrames = Package.FadeFrames; Formation = -1; _arrived = true; }
}
