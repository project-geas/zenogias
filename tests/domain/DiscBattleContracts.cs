// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Wol.Engine.Combat;
using Xeno.Combat;
using Xeno.Disc;

namespace Xeno.Tests.Domain;

/// <summary>
/// A battle built from the disc at load time (--disc-battle=F.B[:JOIN] with --battle-image=disc1.bin): the campaign is
/// New Game from the kernel block, optionally with the field party instructions a launching field runs (JOIN: fe 18
/// joins as character ids, -id leaves like fe 19, an 'm' suffix mounts the member like fe 41, e.g. 70.15:-2+0m+3m), the encounter is
/// <see cref="BattleEncounter.FromDisc"/>, and it runs with player inputs (on foot the basic attack on the first enemy, a pilot the
/// Gear page as <see cref="Xeno.Tests.GearPlayer"/> plays it, renderer
/// receipts acknowledged as the drawing would; enemies decide through the enemy AI interpreter) until the battle ends or stops.
/// A formation with an event program runs it through the battle loop's calls (opening, call sites, closing run) with a
/// headless host that records each engine routine and finishes its waits a few frames later, as the scene would.
/// </summary>
internal static class DiscBattleContracts
{
    private sealed class Host : Xeno.Battle.BattleEventHostBase
    {
        public Xeno.Battle.BattleEventInterpreter? Interpreter;
        public BattleCinematicState? State;
        /// <summary>--disc-battle-drawn: sprite routines run on the battle effect interpreter's sprite tasks.</summary>
        public Xeno.Battle.BattlePlayback? Playback;
        public readonly System.Collections.Generic.SortedDictionary<string, int> Calls = new(StringComparer.Ordinal);
        private readonly System.Collections.Generic.List<(int Due, Action Done)> _pending = new();
        private int _frame, _dialogueOpen = -1;
        protected override void Note(string name) { Calls[name] = Calls.GetValueOrDefault(name) + 1; if (Environment.GetEnvironmentVariable("XENO_EVENT_NOTES") == "1") Console.WriteLine($"EVENT_NOTE {_frame} {name}"); }
        private void Later(Action done) => _pending.Add((_frame + 3, done));
        public void Frame() { _frame++; foreach (var (_, done) in _pending.Where(p => p.Due <= _frame).ToList()) done(); _pending.RemoveAll(p => p.Due <= _frame); }
        public override bool Dialogue(int actor, int message, int portrait, int flags)
        {
            if (_dialogueOpen < 0) { Note("Dialogue"); _dialogueOpen = _frame; return false; }
            if (_frame - _dialogueOpen < DialogueFrames) return false;
            _dialogueOpen = -1; State!.Dialogue = Xeno.Battle.BattleEventInterpreter.DialogueDefaults; return true;
        }
        public override void GearAction(int gear, int targetMask, int action)
        {
            Note("GearAction");
            if (Playback?.Gears != null) Playback.StartEventGearAction(gear, targetMask, action, () => Interpreter!.GearActionFinished(gear));
            else Later(() => Interpreter!.GearActionFinished(gear));
        }
        public override void GearActionRetire() { Note("GearActionRetire"); Playback?.RetireEventGearAction(); }
        public override void GearAnimation(int gear, int targetMask, int animation) { Note("GearAnimation"); Playback?.Gears?.Animate(gear, targetMask, animation); }
        public override void Choreography(int handle, int clip) { Note("Choreography"); Playback?.PlayChoreography(handle, clip); }
        public override (int Resource, int Handle) BindChoreography(int participant, int asset) { Note("BindChoreography"); return Playback?.BindChoreography(participant, asset) ?? (asset, participant); }
        public override void RemoveChoreography(int handle, int resource) { Note("RemoveChoreography"); Playback?.RemoveChoreography(handle); }
        public BattleEncounter? Encounter;
        public override bool Mount() { if (!Encounter!.Mount(Playback)) return false; Note("Mount"); return true; }
        public override void SpriteAnimation(int participant, int animation) { Note("SpriteAnimation"); Playback?.StartEventAnimation(participant, animation, -1, () => Interpreter!.SpriteFinished(participant)); }
        public override void SpriteAnimationRestart(int participant) { Note("SpriteAnimationRestart"); Playback?.RestartEventAnimation(participant); }
        public override void SpritePlaybackReset(int participant) { Note("SpritePlaybackReset"); Playback?.ResetEventPlayback(participant); }
        public override void SpriteTravel(int participant, int x, int y, int z, bool turn) { Note("SpriteTravel"); Later(() => Interpreter!.SpriteFinished(participant)); }
        public override void PrepareScriptedDamage(int target, int damageType) { Note("PrepareScriptedDamage"); Playback?.PrepareEventDamage(target, damageType); }
        public override void SpriteAttack(int attacker, int target, int animation)
        {
            Note("SpriteAttack");
            if (Playback != null) Playback.StartEventAnimation(attacker, animation, target, () => Interpreter!.SpriteFinished(attacker));
            else Later(() => Interpreter!.SpriteFinished(attacker));
        }
    }

    /// <summary>--battle-world: the save the campaign starts from (null: New Game).</summary>
    internal static string? World;

    /// <summary>--battle-entry=N: the battle's entry mode (the route driver's battle_world line prints it; default Encounter).</summary>
    internal static BattleEntryMode Entry = BattleEntryMode.Encounter;

    /// <summary>--battle-trace: BattleTrace's per-frame log (the route driver's --battle-trace prints the same lines).</summary>
    internal static bool Trace;

    /// <summary>--disc-battle-frames=N: the drawn-frame budget of one run (default 36000).</summary>
    public static int Frames = 36000;
    /// <summary>--disc-battle-dialogue-frames=N: frames an event dialogue window stays open before the player closes it (default 3).</summary>
    public static int DialogueFrames = 3;
    public static void Run(string spec, string image, bool drawn = false, bool menu = false, bool items = false, bool fight = false, bool ether = false, bool player = false, bool gear = false)
    {
        var parts = spec.Split(':'); int field = int.Parse(parts[0].Split('.')[0], CultureInfo.InvariantCulture), formation = int.Parse(parts[0].Split('.')[1], CultureInfo.InvariantCulture);
        using var disc = XenoDisc.OpenImage(image);
        var world = Campaign(disc, parts, out string newGame);
        var arena = BattleArenaSource.Load(disc, BattleArenaSource.Formation(FieldArchive.Load(disc, field).Encounters, formation));
        // The battle start's entry step (TitleLoop.EnterDiscBattle runs the same): the standard entry's pieces and their rand().
        BattleEntryCapture.Begin(world, disc, Entry);
        var encounter = BattleEncounter.FromDisc(world, disc, field, formation);
        Run(disc, world, encounter, arena, field, formation, newGame, parts, drawn, menu, items, fight, ether, player, gear);
    }

    /// <summary>New Game from the kernel block with the spec's field party instructions (joins, leaves, mounts) and items.</summary>
    internal static XenoWorld Campaign(XenoDisc disc, string[] parts, out string newGame)
    {
        var world = XenoNewGame.Create(disc);
        // --battle-world=SAVE: the campaign a save holds (a route save earned by play) instead of New Game.
        if (World is { } save)
        {
            using var document = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(save));
            world = XenoWorld.ReadSave(document.RootElement);
        }
        newGame = string.Join('+', Enumerable.Range(0, 3).Select(slot => world.PartyIdentity(slot)).Where(id => id != XenoWorld.EmptyPartySlot));
        if (parts.Length > 1)
            foreach (string join in parts[1].Split('+', StringSplitOptions.RemoveEmptyEntries))
            {
                if (join.StartsWith('-')) { world.LeaveParty(int.Parse(join[1..], CultureInfo.InvariantCulture)); continue; }
                int id = int.Parse(join.TrimEnd('m'), CultureInfo.InvariantCulture); world.JoinParty(id); world.Roster.Get(id).Available = true;
                if (join.EndsWith('m')) world.Roster.Get(id).Mounted = true;
            }
        // F.B:joins:items: the campaign the battle starts from may carry battle items (category 0, one of each listed),
        // as a later save would; the battle itself is played through the command ring.
        if (parts.Length > 2) foreach (string item in parts[2].Split('+', StringSplitOptions.RemoveEmptyEntries)) if (!world.Inventory.Add(0, int.Parse(item, CultureInfo.InvariantCulture), 1)) throw new Exception($"The inventory has no room for item {item}.");
        return world;
    }

    private static void Run(XenoDisc disc, XenoWorld world, BattleEncounter encounter, BattleArenaData arena, int field, int formation, string newGame, string[] parts, bool drawn, bool menu, bool items, bool fight, bool ether = false, bool player = false, bool gear = false)
    {
        var state = encounter.State;
        // Gear bytes no routine writes (+f, +74): a save that predates them reads the kernel's (GearKernelRecords).
        foreach (int slot in Enumerable.Range(0, 3)) if (state[slot].Filled && state[slot].Mounted)
        {
            var record = state[slot].Character.Gear; bool saved = record.SavedAttribute74 >= 0;
            Console.WriteLine($"DISC_BATTLE_GEAR_KERNEL slot={slot} gear={record.Id} attribute74={record.Attribute74} second_gun={record.SecondGunId} from={(saved ? "record" : "kernel")}");
            if (record.Attribute74 < 0 || record.SecondGunId < 0) throw new Exception($"Gear {record.Id} has no +74/+f after the battle loaded.");
        }
        Console.WriteLine($"DISC_BATTLE battle={field}.{formation} new_game_party={newGame} arena_models={arena.Models.Count} arena_objects={arena.Objects.Count}");
        for (int slot = 0; slot < BattleState.SlotCount; slot++)
        {
            var actor = state[slot]; if (!actor.Filled) continue;
            bool live = slot < 3 && ReferenceEquals(actor.Character, world.Roster.Get(actor.Character.Id));
            Console.WriteLine($"  slot={slot} {(slot < 3 ? "character=" + actor.Character.Id + (live ? " (live roster record)" : " (copy)") : "enemy_type=" + actor.EnemyType)} mounted={actor.Mounted} hp={actor.Hp}/{actor.MaxHp} attack={actor.Character.Attack} defence={actor.Character.Defence} agility={actor.Character.Agility} row={actor.Row} home=({actor.Home.X:0.###},{actor.Home.Z:0.###})" + (slot >= 3 ? $" exp={actor.ExpReward} gold={actor.GoldReward}" : ""));
            if (slot < 3 && !live && !actor.Guest) throw new Exception("A party slot does not hold the live roster record.");
        }
        // XENO_DUMP_ITEMS=1: the battle's consumable definitions (8009ab.., 16-byte records) as loaded.
        if (Environment.GetEnvironmentVariable("XENO_DUMP_ITEMS") == "1") for (int id = 1; id < 48; id++) Console.WriteLine($"DISC_BATTLE_ITEM {id} {encounter.ItemDefinition(id)}");
        var gearFeedback=new Xeno.Tests.GearPlayer.Feedback();
        var routePlayer = player ? new Xeno.Tests.RouteBattlePlayer(line => Console.WriteLine($"DISC_BATTLE_PLAYER {line}")) : null;
        int itemsUsed = 0, itemTurns = 2, listTicks = 0, ethers = 0, abilityGearFrames = 0, etherShown = 0;
        int ticks = 0, attacks = 0, receipts = 0, eventFrames = 0, calls = 0, warpFrames = 0; string stop = ""; bool calling = false;
        // The battle-entry mode a field's launch hands over (8005954c): a story battle is a literal launch, which takes the
        // field's scripted register (5 unless the field's fe b8 changed it, 80070670); a fourth spec part names another.
        var entry = parts.Length > 3 ? Xeno.BattleEntryRegisters.Mode(int.Parse(parts[3], CultureInfo.InvariantCulture)) : Xeno.BattleEntryMode.Scripted;
        // --disc-battle-drawn: every action plays its drawing on the battle effect interpreter instead of being
        // acknowledged at once; the run stops at the first opcode or state the interpreter does not have.
        var drawing = drawn ? new Xeno.Battle.BattlePlayback(encounter, disc, new BattleFormation(BattleArenaSource.Formation(FieldArchive.Load(disc, field).Encounters, formation)).EnemySet, arena.Configuration, world.NextRandom, entry, arena.ModelParts) : null;
        if (drawing != null) drawing.Vm.PictureSlots = world.PictureSlots;
        // The battle camera's framings (800bc404) as the rendered battle (DiscBattleView.Camera) makes them: the battle start's
        // framing of the living, shown combatants (80071230: 800bc404(800d39dc)), and in the command phase the acting member
        // and the selected targets (BattleControls.CameraMask) whenever that mask changes; then the frame's camera update
        // (800bbab8). Without them the camera's moves, which the action drivers wait on, ran from another place, so a
        // drawing could last a few frames longer or shorter than in the rendered battle and its per-frame random draws
        // (8003fa38) moved the generator away from the route's.
        int framedMask = int.MinValue;
        void PresentCamera()
        {
            if (drawing == null) return;
            if (state.Cycle.Stage != TurnStage.Finished && encounter.PlayerCanAct && state.Controls.CameraMask != framedMask) { drawing.FrameCamera(state.Controls.CameraMask); framedMask = state.Controls.CameraMask; }
            drawing.UpdateCamera();
        }
        if (drawing != null)
        {
            int startMask = 0;
            for (int slot = 0; slot < BattleState.SlotCount; slot++) if (state[slot] is { Filled: true, Hidden: false } shown && (shown.Status7c & 0xc000) == 0) startMask |= 1 << slot;
            drawing.FrameCamera(startMask); framedMask = startMask;
        }
        Host? host = null;
        if (encounter.EventProgram != null) { host = new Host { State = state.Script, Playback = drawing, Encounter = encounter }; host.Interpreter = encounter.AttachEvent(host); }
        int gearPresses = 0, gearCalls = 0;
        // XENO_TRACE_RANDOM=FILE: every kernel random draw (XenoWorld.NextSeed) with the tick, the value and its callers.
        using var randomTrace = Environment.GetEnvironmentVariable("XENO_TRACE_RANDOM") is { Length: > 0 } tracePath ? new System.IO.StreamWriter(tracePath) : null;
        if (randomTrace != null) world.RandomDrawn = seed =>
        {
            var callers = new System.Diagnostics.StackTrace(1, false).GetFrames().Select(frame => frame.GetMethod()).Where(method => method != null && method.Name is not ("NextRandom" or "NextSeed")).Take(4).Select(method => method!.DeclaringType?.Name + "." + method.Name);
            randomTrace.WriteLine($"R t={ticks} v={(seed >> 16) & 0x7fff} {string.Join(" < ", callers)}");
        };
        // The battle's one clock: each iteration is a drawn frame; its update passes catch up the blanks the previous frame took.
        var clock = new Xeno.Battle.BattleFrameClock();
        if (encounter.Event is { } clocked) clocked.ClockCountsWaits = true;
        // The frame's end: the HUD ticks (8008a9c0 -> 8008a3ec count the event's OP2B waits down in HUD mode 2), then the
        // frame's elapsed blanks.
        void EndFrame()
        {
            if (encounter.Event is { } waits && state.Script is { CameraMode: 2 }) for (int tick = 0; tick < clock.HudTicks; tick++) waits.Tick();
            clock.End(Xeno.Battle.BattleFrameCost.Elapsed(state));
        }
        var trace = Trace ? new Xeno.Tests.BattleTrace(line => Console.WriteLine("DISC_BATTLE_PLAYER " + line)) : null;
        if (trace != null && randomTrace == null) world.RandomDrawn = _ => trace.Drawn();
        for (; ticks < Frames; ticks++, EndFrame())
        {
            trace?.Observe(encounter, world.RandomSeed);
            gearFeedback.Observe(encounter);
            // c3 54's screen warp holds the battle frame for its own loop (BattleEffectVm.HoldFrame).
            if (drawing?.Vm.ScreenWarp != null) { drawing.Vm.HoldFrame(); warpFrames++; continue; }
            // Then the battle frame the warp stopped goes on (the rest of the effect tasks and of the playback's frame).
            if (drawing?.Vm.FrameHeld == true) { drawing.Frame(clock, drawing.UpdateCamera); PresentCamera(); continue; }
            if (host != null)
            {
                host.Frame();
                try
                {
                    if (encounter.AdvanceEvent()) { drawing?.Frame(clock, drawing.UpdateCamera); PresentCamera(); eventFrames++; if (!calling) calls++; calling = encounter.Event!.Calling; continue; }
                }
                catch (Xeno.Battle.BattleEventException error) { stop = "event: " + error.Message; break; }
                catch (Xeno.Battle.BattleEffectException error) { stop = "event drawing: " + error.Message; break; }
                catch (Xeno.Battle.GearProgramException error) { stop = "event Gear: " + error.Message; break; }
                calling = false;
            }
            if (state.Cycle.Stage == TurnStage.Finished)
            {
                if (encounter.AdvanceClosing()) { stop = "finished " + state.Phase + (state.Script is { } closed ? $" closing={closed.Closing} end_requested={closed.EndRequested}" : "") + $" battle_counter={world.BattleCounter}"; break; }
                continue;
            }
            if (ether && encounter.PlayerCanAct && state[state.Cycle.Slot].Mounted && (etherShown & 1 << state.Cycle.Slot) == 0)
            {
                etherShown |= 1 << state.Cycle.Slot; var pilot = state[state.Cycle.Slot].Character; var list = encounter.Techniques.ToArray();
                Console.WriteLine($"DISC_BATTLE_ETHER slot={state.Cycle.Slot} character={pilot.Id} gear={pilot.Gear.Id} learned=0x{pilot.Abilities3:x4} ep={pilot.Ep} techniques=" + string.Join(',', Enumerable.Range(0, list.Length).Where(i => list[i] != null).Select(i => $"{i}:anim{list[i]!.Value.Animation:x}/cost{list[i]!.Value.Cost}")));
            }
            if (items && encounter.PlayerCanAct && state.Controls.ItemsEnabled && !state.FormationCommitted && itemsUsed < itemTurns)
            {
                // --disc-battle-items: the player turns the command ring to Items (left until a page whose down is Items, then
                // down), confirms it, the
                // first item and its default target (each press on one tick, released on the next).
                var before = state.Selection.Stage;
                listTicks = state.Selection.Stage == BattleSelectionStage.List ? listTicks + 1 : 0;
                // An empty list takes no confirm: the player cancels (cross) and fights on.
                if (listTicks > 8) { itemTurns = itemsUsed; encounter.SetButtons(0x40); goto ticked; }
                int press = state.Selection.Stage != BattleSelectionStage.Idle || state.Controls.ItemCommand ? 0x20 : state.Controls.Menu is 1 or 3 or 4 ? 0x4000 : 0x8000;
                encounter.SetButtons(ticks % 2 == 0 ? press : 0);
                if (before != BattleSelectionStage.Committed && state.Selection.Stage == BattleSelectionStage.Committed) itemsUsed++;
            }
            else if (ether && encounter.PlayerCanAct && state[state.Cycle.Slot].Mounted && state.GearStep == 0 && ethers < 2 && (encounter.TechniqueAvailable(0) || state.Selection.Stage != BattleSelectionStage.Idle))
            {
                // --disc-battle-ether: a mounted pilot whose Gear technique list starts with an available technique turns the
                // ring up from Attack to it, confirms it and its default target (each press on one tick, released on the
                // next); otherwise the Gear page is played as --disc-battle-fight plays it.
                var before = state.Selection.Stage; var controls = state.Controls;
                int press = state.Selection.Stage != BattleSelectionStage.Idle || controls.TechniqueCommand ? 0x20 : controls.AttackCommand ? 0x1000 : 0x2000;
                encounter.SetButtons(ticks % 2 == 0 ? press : 0);
                if (before != BattleSelectionStage.Committed && state.Selection.Stage == BattleSelectionStage.Committed) ethers++;
            }
            else if (gear && encounter.PlayerCanAct && !state[state.Cycle.Slot].Mounted && gearPresses < 6)
            {
                // --disc-battle-gear: a player on foot turns the ring up (one press, released on the next tick) to the Gear page
                // and confirms it (800826cc); a page it cannot reach falls back to --disc-battle-fight's play.
                if (ticks % 2 == 0) { encounter.SetButtons(state.Controls.GearCommand ? 0x20 : 0x1000); gearPresses++; if (state.Controls.GearCommand) gearCalls++; }
                else encounter.SetButtons(0);
            }
            else if (routePlayer != null)
            {
                // --disc-battle-player: the rendered route's battle player (RouteBattlePlayer), its held button as the pad word.
                string? held = routePlayer.Step(encounter);
                encounter.SetButtons(held == null ? 0 : Xeno.Tests.RouteBattlePlayer.Mask(held));
            }
            else if (fight || gear)
            {
                if (encounter.PlayerCanAct && state[state.Cycle.Slot].Mounted) gearPresses = 0;
                // --disc-battle-fight: controller buttons, pressed on one tick and released on the next. A mounted fighter plays
                // the Gear page as a player would (GearPlayer: Booster while the tank is at least half full, Bart's Wild Smile,
                // attack levels, learned Deathblows, Charge); on foot the player
                // confirms the ring's command.
                int buttons = ticks % 2 == 0 && encounter.PlayerCanAct ? state[state.Cycle.Slot].Mounted ? Xeno.Tests.GearPlayer.Command(encounter, booster: true, feedback: gearFeedback) : 0x20 : 0;
                if (buttons != 0) attacks++;
                encounter.SetButtons(buttons);
            }
            else if (menu)
            {
                // --disc-battle-menu: the player confirms the command ring (circle, 0x20) as the Godot view does: pressed on
                // one tick, released on the next, while the party may act.
                encounter.SetButtons(encounter.PlayerCanAct && ticks % 2 == 0 ? 0x20 : 0);
                if (encounter.PlayerCanAct && ticks % 2 == 0) attacks++;
            }
            else if ((uint)state.Cycle.Slot < 3 && state[state.Cycle.Slot].Mounted && (encounter.PlayerCanAct || state.Controls.Buttons != 0))
            {
                // A pilot plays the Gear page as a player would (GearPlayer, as --disc-battle-fight): the strongest attack the
                // tank allows, learned Deathblows, Booster while the tank is at least half full, Charge when fuel runs short;
                // pressed on one tick, released on the next. Tapping only the weakest attack decided 62.2 by a few HP either
                // way, by nothing but the random sequence.
                int buttons = ticks % 2 == 0 && encounter.PlayerCanAct ? Xeno.Tests.GearPlayer.Command(encounter, booster: true, feedback: gearFeedback) : 0;
                if (buttons != 0) attacks++;
                encounter.SetButtons(buttons);
            }
            else if (encounter.PlayerCanAct)
            {
                // A player on foot attacks an enemy the targeting policy offers (the cursor skips the others: rows out of reach,
                // hidden or untargetable ones), closes a committed turn when the attack is refused, or defends when no
                // enemy can be targeted (the ring's Defend).
                int target = state.Cycle.Enemies.Where(slot => state[slot].Hp > 0).DefaultIfEmpty(-1).FirstOrDefault(encounter.IsPlayerTarget, -1);
                if (target >= 0 && encounter.Attack(1, target)) attacks++;
                else if (!encounter.EndAttack() && !encounter.Defend()) { stop = "the player has no accepted input"; break; }
            }
            ticked:
            var result = encounter.AdvanceTick(clock.HudTicks);
            if (!result.Succeeded) { stop = result.Error ?? ""; break; }
            var playback = state.Queue.Playback;
            if (drawing != null)
            {
                long before = playback.Completed;
                try { drawing.Frame(clock, drawing.UpdateCamera); PresentCamera(); if (drawing.Gears?.Controllers[Xeno.Battle.BattleGears.AbilitySlot] != null) abilityGearFrames++; } catch (Xeno.Battle.BattleEffectException error) { stop = error.Message; break; } catch (Xeno.Battle.GearProgramException error) { stop = error.Message; break; }
                if (playback.Completed != before) receipts++;
            }
            else if (playback.AwaitingPlayback && encounter.CompletePlayback(playback.Requested)) receipts++;
        }
        if (drawing != null && stop == "" && state.Queue.Playback.AwaitingPlayback)
            stop = $"tick budget: waiting on {state.Queue.Playback.Current.Kind} of slot {state.Queue.Actor?.Slot}; " + drawing.Describe();
        Console.WriteLine($"DISC_BATTLE_RUN battle={field}.{formation}{(drawn ? $" drawn drawings={drawing!.Drawings} frames={drawing.Frames} spawns={drawing.Vm.Spawns} controllers={drawing.Vm.ControllersStarted} most_tasks={drawing.Vm.MostTasks} modules={drawing.Vm.ModuleDrawingsStarted}{(drawing.Vm.ModuleKinds.Count > 0 ? "(" + string.Join(',', drawing.Vm.ModuleKinds.Select(k => $"{k.Key}:{k.Value}")) + ")" : "")} {(warpFrames > 0 ? $" warp_frames={warpFrames}" : "")} status_drawings={drawing.StatusDrawingsStarted} vram_moves={drawing.VramMoves}" : "")} ticks={ticks}{(items ? $" item_commits={itemsUsed}" : "")}{(ether ? $" ether_commits={ethers} ability_gear_frames={abilityGearFrames}" : "")} player_attacks={attacks}{(gear ? $" gear_calls={gearCalls} boarded={string.Join(',', Enumerable.Range(0, 3).Where(slot => state[slot].Filled && state[slot].Mounted))}" : "")} receipts={receipts} stop=\"{stop}\"");
        world.RandomDrawn = null;
        Console.WriteLine($"DISC_BATTLE_END battle={field}.{formation} " + string.Join(" ", Enumerable.Range(0, BattleState.SlotCount).Where(slot => state[slot].Filled).Select(slot => $"slot{slot}={state[slot].Hp}/{state[slot].MaxHp}")) + $" turns={state.Cycle.Requested}");
        if (host != null) Console.WriteLine($"DISC_BATTLE_EVENT battle={field}.{formation} event={new BattleFormation(BattleArenaSource.Formation(FieldArchive.Load(disc, field).Encounters, formation)).Event} calls={calls} event_frames={eventFrames} executed={encounter.Event!.Executed} halted={(state.Script!.Halted ? 1 : 0)} camera_mode={state.Script.CameraMode} routines={string.Join(',', host.Calls.Select(p => $"{p.Key}:{p.Value}"))}");
        world.EndBattle();
    }
}
