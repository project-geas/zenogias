// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Xeno.Combat;
using Xeno.Disc;

namespace Xeno.Battle;

/// <summary>
/// The action playback the encounter waits on, run by the battle effect interpreter: each combatant's battle sprite is
/// a <see cref="BattleEffectTask"/> with its animation sets (party: battle sprite +48 and the attack bundle +4c, 800b9a48;
/// enemy: its roster bank), and each queued action starts its drawing the way the battle's action reader does
/// (800aa7dc). A drawing's cycle callback (+68, called by 80/81/82/d4) ends it; then the receipt is acknowledged.
/// </summary>
public sealed partial class BattlePlayback : IBattleEffectHost
{
    private readonly BattleEncounter _encounter;
    private readonly Func<int> _random;
    private readonly XenoDisc _disc;
    public BattleEffectVm Vm { get; }
    /// <summary>The battle camera (the one owner of the battle view).</summary>
    public BattleCamera Camera { get; } = new();
    public readonly BattleEffectTask?[] Sprites = new BattleEffectTask?[BattleState.SlotCount];
    /// <summary>The sprite table 800ccb3c: each filled slot's drawing record, the sprite task on foot or, for a Gear, the
    /// record of its body (slot bits, place, drawing height +36), which the Gear interpreter moves. The effect programs read
    /// the targets through it (target +74, f8, bc).</summary>
    public readonly BattleEffectTask?[] Bodies = new BattleEffectTask?[BattleState.SlotCount];
    private long _receipt = -1;
    // 800b89fc -> 800b8a50/800b8a58: a newly allocated driver starts only after two
    // complete ordinary battle frames. The incoming record remains unbegun/unacknowledged.
    private bool _recordBeginPending;
    private int _driverPreludeFrames;
    // 800c3610 belongs to a native driver, not to an individual managed queue receipt.
    private bool _driverOpen;
    private int _driverOwnerSlot = -1;
    private long _previewResetSeen;
    private bool _fullEndCountPassed;
    private bool _fullEndEntered;
    private BattleEffectTask? _drawing;
    private bool _cycled;
    private int _delay;
    /// <summary>Drawings started, frames run and instructions' tasks, for the report.</summary>
    public int Drawings { get; private set; }
    public long Frames { get; private set; }
    /// <summary>Prints the travelling sprite's motion each frame (diagnostics).</summary>
    public static bool Trace = Environment.GetEnvironmentVariable("BATTLEFX_TRACE") == "1";
    /// <summary>Interface actions (attack name shown/hidden, queued camera) for the presentation; null when headless.</summary>
    public Action<BattleAction>? Interface;
    /// <summary>The presentation (renderer) the drawings report to; null when headless.</summary>
    public Action<BattleEffectTask>? Presentation;

    /// <summary>The mounted combatants' Gear controllers, run by the Gear action interpreter; null when no one is mounted.</summary>
    public BattleGears? Gears { get; private set; }

    /// <summary>800d36b8: the battle-entry mode the launch handed over (8005954c, stored by 800b8098 as the battle starts;
    /// Gear 33 jumps while it is nonzero).</summary>
    public BattleEntryMode EntryMode { get; }

    public BattlePlayback(BattleEncounter encounter, XenoDisc disc, int enemySet, byte[] arenaConfiguration, Func<int> random, BattleEntryMode entryMode, byte[][]? arenaModel = null)
    {
        EntryMode = entryMode;
        _encounter = encounter; _random = random; _disc = disc; _enemySet = enemySet; _arenaConfiguration = arenaConfiguration;
        // 800be330 draws the kernel random for the total's drifting copies.
        // The Gear call's drawing (800826cc -> 800baf48) is this playback's boarding.
        encounter.BoardingDrawing = Board;
        var executable = disc.Executable();
        Vm = new BattleEffectVm(this) { Arctangent = Xeno.Battling.BattlingArctangent.FromExecutable(executable), StaticLights = BattleModelPackets.StaticLights.FromExecutable(executable), Terrain = new BattleTerrain(arenaConfiguration), CommonBank = BattleEffectBanks.Common(disc) };
        encounter.State.Displays.Random = random; encounter.State.Displays.CountWindow = () => Vm.CountWindow;
        encounter.State.Displays.CountChange = delta => Vm.CountedTasks = unchecked(Vm.CountedTasks + delta);
        // Loader file 2615's callback 801e6e48 after the common bank's load: 80022224 binds it to the set record 8006be10 with
        // origin (380h, 0) and CLUT (0, 1d1h).
        Vm.CommonSetRecord.Origin = (0x380, 0); Vm.CommonSetRecord.Clut = (0, 0x1d1);
        // The battle's one camera (800b81fc..800b8260: eye from the arena configuration +0x482, target +0x47c; 800bb7f8),
        // whose effect controllers (drawing types 0a..0d) the interpreter runs.
        BattlePoint Point(int at) => new((short)(arenaConfiguration[at] | arenaConfiguration[at + 1] << 8), (short)(arenaConfiguration[at + 2] | arenaConfiguration[at + 3] << 8), (short)(arenaConfiguration[at + 4] | arenaConfiguration[at + 5] << 8));
        Camera.Start(Point(0x482), Point(0x47c));
        Vm.Camera = Camera;
        // The hit numbers and the total's copies are objects of the update list the tasks are in (800bd3ac / 800be330 ->
        // 8001d1d8 -> 8001cc18): they run in the battle frame's pass (800be8cc 8001c964) in their places, after the battle's
        // turn code that ran before the frame.
        var displays = encounter.State.Displays; displays.Serial = Vm.NextSerial; displays.InFramePass = true; Vm.Objects = displays;
        Vm.MusicFade = (volume, ticks) => MusicFade?.Invoke(volume, ticks);
        Vm.ModuleFile = module => disc.DirectoryFile(BattleEffectBanks.ModuleDirectory, module);
        var state = encounter.State;
        // The item command's drawing (f5, 800b93ac) runs on this playback: the command ring offers Items (the converter
        // path's view enabled it only with installed item drawings).
        state.Controls.ItemsEnabled = true;
        // The turn routine's end poses (800bfe48) are drawn here: the battle loop waits for them.
        state.TurnEnd.Presented = true;
        for (int slot = 0; slot < BattleState.SlotCount; slot++)
            if (state[slot].Filled && state[slot].Mounted) { CreateGears(); Gears!.StartPrograms(); break; }
        // 801e72f0..801e7488: the arena is Gear slot 1fh, its programs (arena configuration +514) run with the Gears' frame.
        if (arenaModel != null) { if (Gears == null) CreateGears(); Gears!.SetUpArena(arenaModel); }
        EnemySpriteRoster? roster = null;
        int partyColumns = 0;
        for (int slot = 0; slot < BattleState.SlotCount; slot++)
        {
            var participant = state[slot]; if (!participant.Filled) continue;
            if (participant.Mounted) { GearBody(slot); continue; }
            SpriteBank primary, alternate;
            if (slot < 3) { primary = BattleSprites.Party(disc, participant.Character.Id); alternate = BattleEffectBanks.PartyAttacks(disc, participant.Character.Id); }
            else { roster ??= EnemySpriteRoster.Load(disc, enemySet); primary = alternate = roster.Drawing(participant.EnemyType).Bank; }
            // 8002435c -> 80023804 (Initialize): a new task record, time factor 100h in +ac. The slot index the battle reads back
            // (800b9fec..800ba004: +a8 >> 30 | (+ac & 3) << 2) is written after it; its bits 2..3 live in +ac bits 0..1, so a
            // later reset of +ac would turn slots 4..7 into 0..3.
            var task = new BattleEffectTask { Name = $"slot {slot}", Primary = primary, Alternate = alternate }; task.Initialize(); task.Slot = slot;
            // 800245d8: animation n from the primary set (+48), ~n from the alternate set (+4c).
            task.Animations = animation => animation >= 0 ? (task.Primary!.Data, task.Primary.AnimationHeader(animation)) : (task.Alternate!.Data, task.Alternate.AnimationHeader(~animation));
            task.AliasTable = primary.AnimationTable + (primary.AnimationCount + 1) * 2;
            // 8002435c (from 800ba984's 800242f4): a sprite drawing (+3c mode 1), scale 1000h with the redraw bit (+3c bit 28,
            // 80022000); time factor 1 (set by Initialize above, 80023804).
            task.Set32(0x3c, 1);
            Vm.SetScale(task, 0x1000);
            // 800baa84..800baad0: +3c |= 4 (the sprite's own shadow, 8001e298 -> 8001e9bc), 80022000(2000h): scale 2000h on +2c
            // and the object's x / y / z scale words with +3c bit 28 (the object matrix +0c is built at its next draw, 80022038),
            // the motion scale +82 = 2000h, +78 = 0 (below).
            task.Set32(0x3c, task.U32(0x3c) | 4);
            Vm.SetScale(task, 0x2000);
            task.Set16(0x82, 0x2000);
            // +b0: the stance the sprite returns to (800b9c00 starts it on arrival). Every combatant's sprite is made by 801e67a4
            // (the party's from 801e6b6c, the enemies' from 801e6770, both with a2 = 1) -> 800ba984, whose tenth argument (801e67a4's
            // a2) is the stance (800baaa4) and the animation it starts (800baacc 800245d8): 1.
            task.Set8(0xb0, 1);
            // Position in retail units (16.16): the combatant's home.
            task.Set32(0, (int)Math.Round(participant.Position.X * 64) << 16); task.Set32(4, (int)Math.Round(-participant.Position.Y * 64) << 16); task.Set32(8, (int)Math.Round(participant.Position.Z * 64) << 16);
            task.Set32(0x78, 0);
            Sprites[slot] = Bodies[slot] = task; Vm.Add(task);
            // 8002435c: the record +7c exists in a battle too (800239a0) with its travel bit clear; 800244bc attaches the set
            // (+3c bit 30: its palettes go up with the first frame build).
            task.Travel = new byte[BattleEffectTask.TravelSize]; task.Set32(0x3c, task.U32(0x3c) | 0x40000000u);
            if (slot < 3) _attackSets[slot] = alternate;
            Vm.StartAnimation(task, 1);
            // 801e67a4 -> 800ba984(set, CLUT (0, 1c0h + slot), origin): the party's pictures at (100h + the widths of the
            // on-foot members before, 1c0h) (801e6b44..801e6b68, widths per character at 801e962c of the loader file),
            // an enemy's at its roster origin; after the sprite is made (and its first animations started) 801e683c..
            // 801e6878 write the origin into the set record +4/+6 and the record +7c bytes 0eh..11h.
            (int X, int Y) origin = slot < 3 ? (0x100 + partyColumns, 0x1c0) : roster!.Entries[participant.EnemyType].Origin;
            if (slot < 3) partyColumns += PartyWidth(disc, participant.Character.Id);
            task.SetRecord.Origin = origin; task.SetRecord.Clut = (0, 0x1c0 + slot);
            System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(task.Travel.AsSpan(0xe), (short)origin.X);
            System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(task.Travel.AsSpan(0x10), (short)origin.Y);
        }
    }

    /// <summary>801e962c (battle loader, directory 12 file 4 at 801e4000, <see cref="XenoDisc.DirectoryFile"/>(12, 2)):
    /// the VRAM width in words a character's battle pictures take, which moves the next on-foot party member's picture
    /// origin (801e6b58).</summary>
    private static int PartyWidth(XenoDisc disc, int character)
    {
        var loader = disc.DirectoryFile(BattleLoaderDirectory, BattleLoaderNumber);
        int at = 0x562c + character;   // 801e962c - 801e4000
        return (uint)at < (uint)loader.Length ? loader[at] : throw new BattleEffectException($"The battle loader (directory {BattleLoaderDirectory} number {BattleLoaderNumber}) has no picture width for character {character} (801e962c).");
    }
    /// <summary>The battle loader overlay (801e4000): directory 12, file 4 (DirectoryFile(12, 2); disc 1 file 2615, disc 2 file 2610).</summary>
    public const int BattleLoaderDirectory = 12, BattleLoaderNumber = 2;

    public int Random() => _random();
    public BattleEffectTask? SlotSprite(int slot) => (uint)slot < (uint)Bodies.Length ? Bodies[slot] : null;
    public int Character(int slot) => _encounter.State[slot].Filled ? _encounter.State[slot].Character.Id : 0xff;
    /// <summary>800aa454 on the battle's Gear controllers (the Gear action interpreter); null until a Gear owner is connected.</summary>
    public Action<int, int, int>? GearAnimationStart;
    public void GearAnimation(int slot, int sourceMask, int animation) =>
        (GearAnimationStart ?? throw new BattleEffectException($"Battle effect a4: the Gear of slot {slot} plays animation {animation} through its controller (800aa454), and no Gear interpreter is connected to the playback."))(slot, sourceMask, animation);
    public (int X, int Z) Home(int slot) => (Retail(_encounter.State[slot].Home.X), Retail(_encounter.State[slot].Home.Z));
    /// <summary>800c4928, the battle's Combo flag (<see cref="BattleState.Combo"/>).</summary>
    public bool ComboActive => _encounter.State.Combo;
    public int ActionResult(BattleEffectTask task)
    {
        // A battle event's sprite drawing (801e9430 sets 800c360c = 1): the result bytes of record 0, 800c3eb0 + 150h +
        // target = 800c4000 + target, which OP45 writes (the action records, record 0).
        if (_eventDrawings.Contains(task) || task.Parent is { } parent && _eventDrawings.Contains(Root(parent)) || EventCastRecord)
        {
            var aimed = task.Target ?? throw new BattleEffectException($"Battle effect f8 on {task.Name} has no target task (+74).");
            return EventRecordByte(aimed.Slot, $"Battle effect f8 on {task.Name}");
        }
        var target = task.Target ?? throw new BattleEffectException($"Battle effect f8 on {task.Name} has no target task (+74).");
        return RecordResult(target.Slot, $"Battle effect f8 on {task.Name}");
    }
    public void Drew(BattleEffectTask task) => Presentation?.Invoke(task);
    /// <summary>MoveImage on the battle's one VRAM (the view's; null when headless: no pictures are kept).</summary>
    public Action<int, int, int, int, int, int>? VramMove;
    public void MoveImage(int x, int y, int width, int height, int toX, int toY) { VramMoves++; VramMove?.Invoke(x, y, width, height, toX, toY); }
    /// <summary>MoveImage calls made (effects and ability loads).</summary>
    public int VramMoves { get; private set; }
    /// <summary>8b: the current action's results show (BattleDamageDisplays.Dispatch is 800bd2e4's order and type-7 rule).</summary>
    public void HitCue(BattleEffectTask task)
    {
        var state = _encounter.State;
        bool eventDrawing = _eventDrawings.Contains(Root(task)) || EventCastRecord;
        // 800bd3ac tests the native driver pointer 800c3610, not whether a managed receipt is pending. Without one (the
        // battle event overlay never allocates it; between actions it is freed, 800bee10) every number ends at 800bd3d8:
        // 800bd2e4 still reads the record 800c360c names (a battle event's 1 from its drawing 801e9430 or Gear action
        // 800aa400; the current or last action's; 0 from the module clear) and clears its amounts.
        if (!_driverOpen)
        {
            ClearHitAmounts(eventDrawing || EventRecordCurrent ? 0 : _resultRow, task); Hits++;
            return;
        }
        if (eventDrawing)
        {
            // A battle event's drawing (800c360c = 1) while an action driver runs: record 0's results, which OP45
            // prepared (80085388 + the type byte).
            Span<DamagePacket> packets = stackalloc DamagePacket[BattleState.SlotCount];
            var records = state.Records;
            for (int slot = 0; slot < packets.Length; slot++)
            {
                int type = records.Type(0, slot, "A battle event's hit cue (800bd2e4)");
                packets[slot] = new DamagePacket { Type = type == 0xff ? -1 : type, Amount = records.Amount(0, slot, "A battle event's hit cue (800bd2e4)") };
            }
            int attacker = Array.IndexOf(Sprites, Root(task));
            // A scripted cast's drawings (OP46) hang from the ability's own tasks: its actor is the cast's (800c3e1c).
            if (attacker < 0 && EventCastRecord && Vm.Actor is { } caster) attacker = caster.Slot;
            state.Displays.Dispatch(state, attacker, packets, HitBody, driver: true); Hits++;
            return;
        }
        // Old effects may show the retained current result record between input fragments.
        var actor = ResultActor(state, "A hit cue");
        var resultPackets = ResultPackets("A hit cue");
        state.Displays.Dispatch(state, actor.Slot, resultPackets, HitBody, driver: true); Hits++;
    }
    public int Hits { get; private set; }

    /// <summary>
    /// 800bd2e4 -> 800bd1fc with no action driver (800c3610 = 0) on record <paramref name="record"/> (800c360c - 1; -1
    /// when 800c360c is 0, whose bytes alias the combatant placements 48h before record 0). For each slot 0..10: a type 7
    /// (800bd334..800bd344) hides the actor's own (800c3e1c) from then on; a slot with a sprite record (8c8ch, 800bd348..
    /// 800bd354), a type other than ffh (800bd244) and an amount other than ffffh (800bd258) gets 800c3d38 / 800d3630 set
    /// (800bd28c / 800bd294) and 800bd3ac, which returns at 800bd3d8; then its amount becomes ffffh (800bd2c0). The two
    /// shown-total words are left as they are: only the total object reads them, which 800bde58 makes past 800bd3d8, and
    /// the next 800bd1fc sets them before it.
    /// </summary>
    private void ClearHitAmounts(int record, BattleEffectTask task)
    {
        const string reader = "A hit cue without an action driver (800bd2e4)";
        var state = _encounter.State; bool special = false;
        uint results = unchecked((uint)(0x800c4000 + record * BattleActionRecords.Size));
        uint amounts = unchecked((uint)(BattleActionRecords.Base + record * BattleActionRecords.Size));
        for (int slot = 0; slot < BattleState.SlotCount; slot++)
        {
            int type = record < 0 ? state.PlacementTailByte((uint)(results + slot), reader) : state.Records.Type(record, slot, reader);
            if (type == 7) special = true;
            if (Bodies[slot] is not { } body || special && ReferenceEquals(body, Vm.Actor) || type == 0xff) continue;
            uint at = (uint)(amounts + 2 * slot);
            int amount = record < 0
                ? state.PlacementTailByte(at, reader) | state.PlacementTailByte(at + 1, reader) << 8
                : state.Records.Read16(at, reader);
            if (amount == 0xffff) continue;
            if (record < 0) state.StorePlacementTailHalfword(at, 0xffff, reader);
            else { state.Records.Write8(at, 0xff); state.Records.Write8(at + 1, 0xff); }
        }
        if (Trace) Console.WriteLine($"BATTLEFX_HIT_NO_DRIVER task={task.Name} record={record}");
    }

    /// <summary>800c3eb0 + 8c8ch + slot * 4: the slot's sprite record the hit display reads (its place words and +ach bit 2);
    /// null when the slot has none.</summary>
    public HitBody? HitBody(int slot) => (uint)slot < (uint)Bodies.Length && Bodies[slot] is { } body ? new HitBody(body.S32(0), body.S32(4), body.S32(8), (body.SpeedWord & 4) != 0) : null;

    /// <summary>The record a Gear program reads (3e): a battle event's Gear action reads record 0 (800aa384 sets 800c360c =
    /// 1; OP45 and 800aa384 write its result bytes), an action the current one's results (ffh: no packet).</summary>
    private int GearResult(int slot)
    {
        int type = RecordResult(slot, "A Gear program");
        return type < 0 ? 0xff : type & 0xff;
    }
    /// <summary>800c4000 + (800c360c - 1) * 48h + slot: the result byte of the record the last start left current: a battle
    /// event's record 0 after its Gear action (800aa384) or drawing, the current action's during an action, the last
    /// action's after it (the records stay until the next action is built).</summary>
    private int RecordResult(int slot, string reader)
    {
        if (EventRecordCurrent) return EventRecordByte(slot, reader);
        // BED80 resets 800c360c before the mounted startup program runs. Until a record is consumed,
        // its result read aliases the preceding combatant placement, not record 0 or the previous action.
        int type = _resultRow < 0
            ? _encounter.State.PlacementTailByte(unchecked((uint)(0x800c4000 - BattleActionRecords.Size + slot)), reader)
            : _encounter.State.Records.Type(_resultRow, slot, reader);
        return type == 0xff ? -1 : type;
    }
    /// <summary>Each original record names its actor (+23); an enemy reaction does not replace the turn's Queue.Actor.</summary>
    private static BattleParticipant DrawingActor(BattleState state, in BattleAction action)
    {
        if (action.Owner == 0) return state.Queue.Actor ?? throw new BattleEffectException("A playback action has no acting combatant.");
        int slot = action.Owner - 1;
        if ((uint)slot >= BattleState.SlotCount || !state[slot].Filled) throw new BattleEffectException($"A reaction drawing names empty/out-of-range slot {slot}.");
        return state[slot];
    }
    private BattleParticipant ResultActor(BattleState state, string reader)
    {
        if (_resultRow < 0) throw new BattleEffectException($"{reader} has no consumed result record.");
        int slot = state.Records.ActorOf(_resultRow, reader);
        if ((uint)slot >= BattleState.SlotCount || !state[slot].Filled) throw new BattleEffectException($"{reader} names empty/out-of-range actor {slot}.");
        return state[slot];
    }
    private int _resultRow = -1;
    private DamagePackets ResultPackets(string reader) => _resultRow >= 0 ? _encounter.State.Records.ResultPackets(_resultRow, reader)
        : throw new BattleEffectException($"{reader} has no consumed result record.");

    /// <summary>Gear 3f (800bf6cc -> 800bd2e4): while an action driver runs (800c3610; a battle event's Gear action has
    /// none) the current action's results show.</summary>
    private void GearHits()
    {
        var state = _encounter.State;
        if (_gearEvent || !_driverOpen) return;
        var actor = ResultActor(state, "A Gear hit cue");
        var resultPackets = ResultPackets("A hit cue");
        state.Displays.Dispatch(state, actor.Slot, resultPackets, HitBody, driver: _driverOpen); Hits++;
    }
    /// <summary>800aa7dc(record): the kind byte (800c402f + record*48h) of the first action record from
    /// <paramref name="record"/> on that is not f7h, ffh read as feh. The record number is absolute (the Gear program's 3a
    /// asks for record 2); the bytes are the ones the record builders left (<see cref="BattleActionRecords"/>).</summary>
    private int RecordKind(int record)
    {
        var records = _encounter.State.Records;
        for (int at = record; ; at++)
        {
            int kind = records.KindOf(at, $"800aa7dc({record})");   // past the 32 records the read leaves the model and throws
            if (kind == 0xf7) continue;
            return kind == 0xff ? 0xfe : kind;
        }
    }

    /// <summary>A battle event's Gear action runs (800aa384 until its end); the last record set was an event's (record 0).</summary>
    private bool _gearEvent, _eventRecord;
    /// <summary>800c360c is 1, record 0, from a battle event's Gear action (800aa400) that no action driver replaced since.</summary>
    private bool EventRecordCurrent => _gearEvent || _eventRecord && !_encounter.State.Queue.Playback.AwaitingPlayback;
    /// <summary>Screen fader and camera tremor requests for the presentation.</summary>
    public Action<int, int, int, int, int>? Fader;
    public Action<int, int, int, int>? Tremor;
    public void Fade(int mode, int red, int green, int blue, int duration) => Fader?.Invoke(mode, red, green, blue, duration);
    public void Shake(int x, int y, int z, int duration) => Tremor?.Invoke(x, y, z, duration);
    /// <summary>Sounds the drawings asked for (set, number), for the presentation's sound player.</summary>
    public Action<BattleEffectTask, object, int, uint>? Sounds;
    public void Sound(BattleEffectTask task, object soundSet, int sound, uint routine) => Sounds?.Invoke(task, soundSet, sound, routine);
    /// <summary>8003a14c on a set's sound, for the presentation's sound player (routine 8003a14c).</summary>
    public void StopSound(BattleEffectTask task, object soundSet, int sound) => Sounds?.Invoke(task, soundSet, sound, 0x8003a14c);
    public void Spawned(BattleEffectTask child) => Presentation?.Invoke(child);
    public void Released(BattleEffectTask task) => Presentation?.Invoke(task);

    // ---- battle event sprite drawings (the event interpreter's 801e9430 / 801e950c / 801e9550 / 801e9894) ----------

    /// <summary>800c4000 + slot: the result byte of action record 0 a battle event's scripted attack reads (OP45 stores the
    /// damage type there every execution, after 80085388 cleared the pending records; 800aa384 stores 0 for its first
    /// target). The one owner is <see cref="BattleState.Records"/>; the battle BSS starts it 0.</summary>
    private int EventRecordByte(int slot, string reader) => _encounter.State.Records.Read8((uint)(0x800c4000 + slot), reader);
    private readonly HashSet<BattleEffectTask> _eventDrawings = new();
    private static BattleEffectTask Root(BattleEffectTask task) { while (task.Parent is { } up) task = up; return task; }
    private BattleEffectTask EventSprite(int slot, string routine) =>
        (uint)slot < (uint)Sprites.Length && Sprites[slot] is { } task ? task : throw new BattleEffectException($"Battle event {routine}: slot {slot} has no battle sprite task (a mounted body runs the Gear program interpreter).");

    /// <summary>800bf85c(actor, target): the attacker becomes the actor (800c3e1c), the target mask 800d3634 = 1 &lt;&lt; target,
    /// the attacker's target (+74) and the target list (800d363c) the target alone.</summary>
    private void EventAttack(BattleEffectTask task, int target, string routine)
    {
        var aimed = ((uint)target < (uint)Bodies.Length ? Bodies[target] : null) ?? throw new BattleEffectException($"Battle event {routine}: slot {target} has no drawing record.");
        task.Target = aimed; Vm.Actor = task; Vm.Targets.Clear(); Vm.Targets.Add(aimed); Vm.TargetMask = 1 << target;
    }

    /// <summary>800aa384(gear, mask, action) from battle event 23: the Gear's body attacks the first target of the mask
    /// (800af400, 800bf85c), record 0's result byte for it is 0 (800c360c = 1, 800c4000[target] = 0) and the Gear's controller
    /// runs the action program (<see cref="BattleGears.EventAction"/>); <paramref name="ended"/> runs at its 02/03.</summary>
    public void StartEventGearAction(int gear, int mask, int action, Action ended)
    {
        var gears = Gears ?? throw new BattleEffectException($"Battle event 23 (800aa384): Gear action {action} of slot {gear} in a battle without Gear controllers.");
        int first = 0; while (first < 13 && ((mask >> first) & 1) == 0) first++;
        var body = ((uint)gear < (uint)Bodies.Length ? Bodies[gear] : null) ?? throw new BattleEffectException($"Battle event 23 (800aa384): slot {gear} has no drawing record.");
        EventAttack(body, first, "800aa384");
        _encounter.State.Records.Write8((uint)(0x800c4000 + first), 0);   // 800aa404..800aa414
        _gearEvent = true; _eventRecord = true;
        gears.EventAction(gear, mask, action, () => { _gearEvent = false; ended(); });
    }

    /// <summary>800c3620: the battle's effect bank is the Gear bank (directory 2ch file 5, 800bfba0); cleared when an
    /// actor on foot starts (800b8aec) or an attack bundle's bank replaces it (800c1050).</summary>
    private bool _gearBank;
    /// <summary>800bfba0's load of the Gear bank as the effect bank (null headless).</summary>
    public Action? LoadGearBank;

    /// <summary>Battle event 23's retire: 800b8d04 (the attack bundle's set released and the bundle freed, 800bf3a4) and
    /// 800bfba0 (unless it is already, the Gear bank becomes the effect bank: 800c3620 = 1, 800c3622 = 0).</summary>
    public void RetireEventGearAction()
    {
        FreeBundle();
        if (_gearBank) return;
        LoadGearBank?.Invoke(); _gearBank = true; Vm.VoiceLoaded = false;
    }

    /// <summary>801e9430(slot, animation): 800c360c = 1, the sprite plays <paramref name="animation"/> (800245d8; negative =
    /// ~n from the alternate set) with <paramref name="ended"/> as its cycle callback (80021bf8 -> 801e93e8); +b0 is the
    /// animation when it is 1, else ff. <paramref name="target"/> is the slot the drawing acts on (801e9894's target), or -1.</summary>
    public void StartEventAnimation(int slot, int animation, int target, Action ended)
    {
        var task = EventSprite(slot, "801e9430");
        if (target >= 0) EventAttack(task, target, "801e9894");
        task.Cycle = finished => { if (ReferenceEquals(finished, task)) { task.Cycle = null; ended(); } };   // 801e93e8 ends with 80021bf8(task, 0)
        Vm.StartAnimation(task, animation);
        task.Set8(0xb0, animation == 1 ? 1 : 0xff);
        _eventDrawings.Add(task);
    }
    /// <summary>
    /// 801e95e4 (walk) / 801e9694 (jump)(slot, x, y, z): the destination +a0/+a2/+a4 = (x, y, z). A walk faces it (800bef8c ->
    /// 80021fe0 heading, 800bef8c -> 800223b0 view), plays animation 2 and starts the distance task 800bf7c8(task, 8, 801e95b0),
    /// whose arrival plays the stance +b0 (1 when negative); a jump plays animation 3, whose program moves it. Both set the
    /// cycle callback 801e93e8 (<paramref name="ended"/>: the participant's busy byte clears at the first cycle's end).
    /// </summary>
    public void StartEventTravel(int slot, int x, int y, int z, bool walk, Action ended)
    {
        var task = EventSprite(slot, walk ? "801e95e4" : "801e9694");
        BattleEffectVm.SetDestination(task, x, y, z);
        if (walk)
        {
            Vm.SetHeading(task, Vm.Angle(task.S16(2), task.S16(0xa), task.S16(0xa0), task.S16(0xa4)));
            Vm.Direction(task, Vm.Angle(task.S16(2), task.S16(0xa), task.S16(0xa0), task.S16(0xa4)));
            Vm.StartAnimation(task, 2);
            Vm.WatchDistance(task, 8, arrived => { int stance = arrived.S8(0xb0); Vm.StartAnimation(arrived, stance < 0 ? 1 : stance); });
        }
        else Vm.StartAnimation(task, 3);
        task.Cycle = finished => { if (ReferenceEquals(finished, task)) { task.Cycle = null; ended(); } };   // 801e93e8 ends with 80021bf8(task, 0)
        _eventDrawings.Add(task);
    }

    /// <summary>801e950c: 800245d8 with the sprite's current animation (+af) again.</summary>
    public void RestartEventAnimation(int slot) { var task = EventSprite(slot, "801e950c"); Vm.StartAnimation(task, task.Animation); }
    /// <summary>801e9550: the slot's record in the sprite table 800ccb3c (a Gear's body record when mounted): +9e (wait) and
    /// +34 (frame base) = 0, +40 &amp;= ~fc.</summary>
    public void ResetEventPlayback(int slot)
    {
        var task = ((uint)slot < (uint)Bodies.Length ? Bodies[slot] : null) ?? throw new BattleEffectException($"Battle event 801e9550: slot {slot} has no record in the sprite table 800ccb3c.");
        task.Wait = 0; task.Frame = 0; task.Set32(0x40, task.S32(0x40) & ~0xfc);
    }
    /// <summary>OP45 every execution: 80085388 clears the pending damage records ([800c3eac]+2da = 0, no action may be
    /// queued while the event has the frame) and 800c4000[target] = the damage type.</summary>
    public void PrepareEventDamage(int target, int damageType)
    {
        if (_encounter.State.Queue.Playback.AwaitingPlayback) throw new BattleEffectException("Battle event OP45 clears the pending damage records (80085388) while an action still awaits its drawing.");
        if ((uint)target >= BattleState.SlotCount) throw new BattleEffectException($"Battle event OP45 names target {target}, outside the eleven result bytes 800c4000.");
        // 80085388: record 0's amounts (800c3fe8) 0 and result types (800c4000) ffh, then the target's type.
        _encounter.State.Records.ScriptedDamage(target, damageType);
    }

    /// <summary>One battle frame of the playback: start the current action's drawing, run the effect tasks, and
    /// acknowledge the receipt when the drawing has ended. While a c3 54's warp stopped the effect tasks inside the frame
    /// (<see cref="BattleEffectVm.FrameHeld"/>) the frame ends there; the next call goes on with the effect tasks and the rest
    /// of the frame. <paramref name="clock"/> gives the frame's update passes (<see cref="BattleFrameClock.Passes"/>): the
    /// blanks the previous frame took beyond its first run the kernel update list again (800be8d4..800be8fc), each after a
    /// camera update (<paramref name="camera"/>, 800bbab8); a global pause running out zeroes the count (<see cref="BattleFrameClock.PauseEnded"/>).</summary>
    public void Frame(BattleFrameClock? clock = null, Action? camera = null)
    {
        var state = _encounter.State; var playback = state.Queue.Playback;
        if (state.Controls.PreviewReset != _previewResetSeen)
        {
            _previewResetSeen = state.Controls.PreviewReset;
            if (_driverOpen) CancelPreviewDriver();
        }
        if (Vm.FrameHeld) { Vm.Frame(); if (!Vm.FrameHeld) FrameAfterTasks(state, playback); return; }
        Frames++;
        if (playback.AwaitingPlayback && playback.Requested != _receipt)
        {
            _receipt = playback.Requested; _drawing = null; _cycled = false; _delay = 0; _travel = null; _gearAction = false; _closeStep = 0; _sequenceClosed = false; _sequenceEndsDriver = false; _fullEndCountPassed = false; _fullEndEntered = false;
            _recordBeginPending = true;
            // BED4C allocates/opens only when the native driver is absent. Its two preceding BE790 calls must
            // finish through the normal frame owner, including held effects, camera and HUD.
            _driverPreludeFrames = _driverOpen ? 0 : 2;
            if (!_driverOpen) Camera.RestoreMode = 0; // 800b8a28, before both pre-open BE790 frames.
        }
        if (_recordBeginPending && _driverPreludeFrames == 0)
        {
            // FE within an existing list continues its driver (800b9658..800b9694), retaining cast variant,
            // target set and signals; it does not run 800b89fc again.
            if (!_driverOpen || playback.Current.Kind != BattleActionKind.Return) StartDriver(state);
            // 800b94ac: the action's defeated record ORs its mask (+172) into 800c3608.
            DefeatedPoses |= playback.Current.DefeatedMask;
            Begin(state, playback.Current);
            _recordBeginPending = false;
        }
        ReadBodies();
        Vm.HeldButtons = state.Controls.Buttons;   // 800bec18: the battle frame reads pad 1 into 800cbb08
        Vm.LoadModule();   // 800bea48: the battle frame loads the module the sets name (800beb04)
        // 800bea8c..800beaa0: a Gear's 73 asked for its ability resource (800591b4): 800b8068 loads it (800b7c34), casts it
        // on the actor (800b7e94) and marks it cast (800591b1 = 1).
        if (Gears is { AbilityRequest: not 0 } asking)
        {
            int resource = asking.AbilityRequest; asking.AbilityRequest = 0;
            LoadAbility(resource, () => { Cast(); asking.AbilityCast = true; });
        }
        if (Vm.CastRequest != null && Vm.Actor != null) { Vm.CastRequest = null; RunCast(); }
        // 800be790: the Gear controllers (800be89c 800a9a50 -> 800a9d88) run before the update list (800be8cc 8001c964).
        ObserveAbilityPartyExit();
        _gearFrames++; Gears?.Frame();
        UpdatePass(clock);
        for (int pass = 0, extra = clock?.CatchUp ?? 0; pass < extra && !Vm.FrameHeld; pass++) { camera?.Invoke(); UpdatePass(clock); }
        if (!Vm.FrameHeld) FrameAfterTasks(state, playback);
    }

    /// <summary>One run of the kernel update list (8001c964); a global pause that runs out zeroes the catch-up count.</summary>
    private void UpdatePass(BattleFrameClock? clock)
    {
        bool paused = Vm.GlobalPause > 0;
        Vm.Frame();
        if (paused && Vm.GlobalPause == 0) clock?.PauseEnded();
    }

    /// <summary>The battle frame after the effect tasks: travel, turn end, the published sprite table and the
    /// drawing's end.</summary>
    private void FrameAfterTasks(BattleState state, Wol.Engine.Combat.CommandSequence<BattleAction> playback)
    {
        AdvanceAbilityParty();
        AdvanceEventCast();
        AdvanceTravel();
        AdvanceTurnEnd();
        if (Trace && _travel is { } traced && !traced.Arrived) Console.WriteLine($"TRACE frame {Frames} pos ({traced.Task.S32(0) >> 16},{traced.Task.S32(4) >> 16},{traced.Task.S32(8) >> 16}) v ({traced.Task.S32(0xc)},{traced.Task.S32(0x10)},{traced.Task.S32(0x14)}) g {traced.Task.S32(0x1c)} speed {traced.Task.S32(0x18)} anim {traced.Task.Animation} cursor 0x{traced.Task.Cursor:x} wait {traced.Task.Wait} ground {traced.Task.S16(0x84)}");
        Publish();
        _eventDrawings.RemoveWhere(task => task.Released || task.Cursor < 0);
        if (_recordBeginPending)
        {
            // This point is reached only when the whole task pass has completed (including
            // FrameHeld resumption). Count frames, not catch-up passes or incomplete warp blanks.
            if (_driverPreludeFrames > 0) _driverPreludeFrames--;
            return; // The following normal frame starts the record after both EndFrame calls.
        }
        if (!playback.AwaitingPlayback || _receipt != playback.Requested || AbilityPartyHeld) return;
        bool finished = _gearAction ? Gears!.ActionEnded : _travel != null ? _travel.Arrived : _drawing == null ? _delay <= 0 : _cycled || _drawing.Cursor < 0;
        if (_drawing == null && _delay > 0) _delay--;
        if (!finished) return;
        if (_drawing != null) _drawing.Cycle = null;
        // The list's last action is followed by its ff record and the driver's end waits (800b95c8, 800b8ebc).
        bool last = playback.Index == playback.Count - 1;
        bool selectingTarget = state.Queue.Program == BattleProgram.PlayerApproach;
        if (!_driverEnded)
        {
            // Target selection is the native 87A38 driver's initial travel, not an ff record or cancel.
            // An attack fragment's ff still runs its native stance/fall handling.
            if ((last || playback.Current.Kind == BattleActionKind.Return) && !selectingTarget && !_sequenceClosed)
            {
                if (!CloseSequence(playback.Current.Kind)) return;
                _sequenceClosed = true;
            }
            bool keepDriver = selectingTarget || state.Queue.Program == BattleProgram.PlayerAttack && !_sequenceEndsDriver;
            bool fullEnd = playback.Current.Kind == BattleActionKind.Return || last && !keepDriver;
            if (fullEnd)
            {
                EnterFullDriverEnd();
                // 800b8f24..44 waits for counted effects BEFORE 800b8f4c's pose settlement.
                if (!_fullEndCountPassed)
                {
                    if (Vm.PendingTasks != 0) return;
                    _fullEndCountPassed = true;
                }
                if (!Settled()) return;
                EndDriver();
                state.Displays.EndTotal();
                Vm.CloseTaskCount();
                _driverOpen = false; _driverOwnerSlot = -1;
                _driverEnded = true;
            }
        }
        // Only an actual full driver end reaches 800ba4e0/800b136c, not a continuing input fragment.
        if (_driverEnded && Gears != null && !Gears.ReleaseBundles()) return;
        _driverEnded = false;
        if (!_encounter.CompletePlayback(_receipt)) throw new InvalidOperationException("The drawing no longer owns this playback receipt.");
    }

    // ---- the action driver's start and end (800b89fc / 800b8ebc): camera restore mode, attack bundle, voice bank ----

    /// <summary>800c361c (with 800c3618 loaded): the slot whose attack bundle is loaded, -1 = none; 800d3350: its sound
    /// set is registered.</summary>
    private int _bundleSlot = -1;
    /// <summary>800b8ebc ran for the finished action; its 800ba4e0 may still wait (800b136c).</summary>
    private bool _driverEnded;
    private bool _bundleRegistered;
    /// <summary>800bf354 -> 800c0fac: register the attack bundle of a party slot's character (seds, wds); returns the sound
    /// set object the tasks name (+50). 800c1140: its release. 800b8b68..800b8c04: the voice bank load. Null when headless.</summary>
    public Func<int, object>? RegisterBundle;
    public Action? ReleaseBundle, LoadVoiceBank;
    /// <summary>800bf9ec: directory 0x2c file 1's resident pictures are uploaded again through 8002dde4 / LoadImage,
    /// on the battle's one VRAM owner.</summary>
    public Action? ReloadResidentPictures;
    private object? _bundleSet;

    /// <summary>800b89fc: the camera's restore mode becomes 0 (800bc3f8), the signal 800c3624 clears; for an actor on foot
    /// (battle record +8 clear) whose set draws packed pictures (a party sprite, 8001ee68 = 0) the voice bank flag clears and
    /// the actor's attack bundle is loaded unless it is the loaded one (800bf2b8, after 800b8d7c freed the other); for one
    /// whose pictures lie in VRAM (an enemy) the voice bank is loaded once (800c3622 = 1).</summary>
    private void StartDriver(BattleState state)
    {
        _eventRecord = false;
        bool newDriver = !_driverOpen;
        var actor = DrawingActor(state, state.Queue.Playback.Current);
        // 800bed4c: a new native action driver is allocated (800c3610) and opens its task count (80059464 = 0,
        // 800591ac = 1).
        if (newDriver)
        {
            Vm.SignalRaised = false; // 800b8a68, after both pre-open frames and before BED4C.
            DefeatedPoses &= ~(1 << actor.Slot); // 800b8a74
            Vm.OpenTaskCount();
            _driverOpen = true;
            _driverOwnerSlot = (state.Queue.Actor ?? throw new InvalidOperationException("A native driver has no actor.")).Slot;
            // BED80 initializes 360c before the first record. FE itself continues the preceding consumed row.
            if (state.Queue.Playback.Current.Kind != BattleActionKind.Return) _resultRow = -1;
        }
        // 800bf3e8: the action's targets (record +14e) in slot order, each aimed at the actor (+74), the actor at the first.
        ReadBodies();
        Vm.Targets.Clear();
        var actorBody = Bodies[actor.Slot];
        int mask = state.Queue.Playback.Current.TargetMask; Vm.TargetMask = mask;
        for (int slot = 0; slot < Bodies.Length; slot++) if ((mask >> slot & 1) != 0 && Bodies[slot] is { } target) { if (actorBody != null) target.Target = actorBody; Vm.Targets.Add(target); }
        if (Vm.Targets.Count == 0 && actorBody != null) Vm.Targets.Add(actorBody);
        if (actorBody != null) { actorBody.Target = Vm.Targets[0]; Vm.Actor = actorBody; }
        if (newDriver) PreparedVariant = 0; // 800b8ab0, after the new driver's BF3E8 target binding.
        if (actor.Mounted && Gears != null)
        {
            // 800b8c08..800b8c2c, a mounted actor: the attack bundle retires (800b8d04), the Gear bank becomes the effect
            // bank (800bfba0), and the Gear runs animation 1ah at once (800bee2c -> 800aa320: its 04 loads the Gear's attack
            // bundle unless one is loaded). A return (record fe) continues the command and starts no driver.
            if (newDriver && state.Queue.Playback.Current.Kind != BattleActionKind.Return)
            {
                RetireEventGearAction();
                var current = state.Queue.Playback.Current;
                Gears.StartAction(actor.Slot, 0x1a, current.TargetMask != 0 ? current.TargetMask : 1 << current.Target);
            }
            return;
        }
        if (actor.Mounted || Sprites[actor.Slot] is not { } task) return;
        _gearBank = false;   // 800b8ad8..800b8aec: an actor on foot frees the effect bank (800c0f70)
        if (task.FrameSet is { SheetPictures: false })
        {
            Vm.VoiceLoaded = false;
            if (_bundleSlot != actor.Slot) { FreeBundle(); _bundleSlot = actor.Slot; }
        }
        else if (!Vm.VoiceLoaded) { LoadVoiceBank?.Invoke(); Vm.VoiceLoaded = true; }
    }

    /// <summary>80081c1c/80083a60 -> 800b8da4: full-AP target-selection cancel, not ff or FE.
    /// PreviewReset is raised only by that ordinary input path. No falls/count barrier/full teardown runs.</summary>
    private void CancelPreviewDriver()
    {
        var state = _encounter.State;
        if ((uint)_driverOwnerSlot >= (uint)Bodies.Length || Bodies[_driverOwnerSlot] is not { } task)
            throw new BattleEffectException("800b8da4: the current native driver's sprite is missing.");
        int slot = task.Slot; // +a8>>30 | (+ac&3)<<2, exactly the native encoded record index.
        if (state[slot].Mounted)
            // BEE2C forwards its literal a1=0 mask unchanged to AA320; it is not self-target or AA454.
            (Gears ?? throw new BattleEffectException("800b8da4: no Gear interpreter owns the mounted cancel.")).StartAction(slot, 0x1f, 0);
        else
        {
            var (x, z) = Home(slot);
            task.Set32(0, x << 16); task.Set32(8, z << 16);
            Vm.Ground(task); task.Set32(4, task.S16(0x84) << 16);
            Vm.StartAnimation(task, task.S8(0xb0)); task.Cycle = null;
        }
        Vm.CloseTaskCount();
        _driverOpen = false; _driverOwnerSlot = -1;
    }

    /// <summary>800b9a0c: as a party attack starts, the loaded bundle's sound set is registered once (800bf354; its wds
    /// replaces the voice bank, 800c3622 = 0) and becomes the attacker's +50.</summary>
    private void RegisterAttackSounds(BattleEffectTask task)
    {
        if (_bundleRegistered || _bundleSlot < 0) return;
        _bundleSet = RegisterBundle?.Invoke(_bundleSlot) ?? new object();
        _bundleRegistered = true; Vm.VoiceLoaded = false; _gearBank = false;
        task.SoundSet = _bundleSet;
    }

    /// <summary>800b8d04: the bundle's set is released (800bf3a4) and the bundle freed (800c3618 = 0).</summary>
    private void FreeBundle()
    {
        // 800b8d14 -> 800bf9ec: sub 37 restores directory 0x2c file 1's pictures through 8002dde4 / LoadImage.
        if (Vm.ResidentPicturesDue) { ReloadResidentPictures?.Invoke(); Vm.ResidentPicturesDue = false; }
        if (_bundleRegistered) { ReleaseBundle?.Invoke(); _bundleRegistered = false; }
        if (_bundleSet != null) foreach (var task in Vm.Tasks) if (ReferenceEquals(task.SoundSet, _bundleSet)) task.SoundSet = null;
        _bundleSet = null; _bundleSlot = -1;
    }

    /// <summary>800b8ebc entry (800b8ee0..800b8ef4): clear the header once before falls/count/pose waits.
    /// A child may raise a new signal while those frames run; the later cleanup must not clear it again.</summary>
    private void EnterFullDriverEnd()
    {
        if (_fullEndEntered) return;
        _fullEndEntered = true;
        Vm.SignalRaised = false; PreparedVariant = 0; Vm.VoiceLoaded = false;
    }

    /// <summary>800b8f50 onward: after the native falls/count/pose waits, free the bundle (800b8d7c ->800b8d04)
    /// and restore camera mode1. The entry header is already owned by EnterFullDriverEnd.</summary>
    private void EndDriver()
    {
        FreeBundle();
        // 800b8f9c..800b8fbc: a ducked battle music (800c35d4) returns to 7fh over 50h ticks (8003a89c).
        if (Vm.MusicDucked) { MusicFade?.Invoke(0x7f, 0x50); Vm.MusicDucked = false; }
        Camera.RestoreMode = 1;
    }

    /// <summary>The playback's state for a report: the drawing task (animation, cursor, wait) or the travel leg.</summary>
    public string Describe() => DescribeDrawing() + (Vm.CountedTasks != 0 ? $"; counted tasks {Vm.CountedTasks}: {string.Join(", ", System.Linq.Enumerable.Select(System.Linq.Enumerable.Where(Vm.Tasks, t => t.Counted && !t.Released), t => $"{t.Name}@{t.Cursor:x}"))}" : "");

    private string DescribeDrawing()
    {
        if (_travel != null) return $"travel leg {_travel.Index}/{_travel.Route.Length} final={_travel.Final} at ({_travel.Task.S16(2)},{_travel.Task.S16(0xa)}) to ({_travel.Task.S16(0xa0)},{_travel.Task.S16(0xa4)}) distance {_travel.Distance} animation {_travel.Task.Animation} cursor 0x{_travel.Task.Cursor:x}";
        if (_gearAction && Gears!.Gear(Gears.Acting) is { } gear) return $"Gear slot {Gears.Acting} animation {gear.Animation} cursor 0x{gear.Cursor:x} op {(gear.Cursor >= 0 && gear.Cursor + 2 <= gear.Program.Length ? Convert.ToHexString(gear.Program, gear.Cursor, Math.Min(6, gear.Program.Length - gear.Cursor)) : "-")} +35 {gear.U8(0x35)} waits(+4c {gear.ConditionResume:x} +50 {gear.TimerResume:x} +54 {gear.LandingResume:x})";
        if (_drawing != null) return $"drawing {_drawing.Name} animation {_drawing.Animation} cursor 0x{_drawing.Cursor:x} wait {_drawing.Wait} cycled {_cycled}";
        return $"delay {_delay} close={_closeStep}/{_sequenceClosed} fullEnd={_fullEndEntered}/{_fullEndCountPassed} ended={_driverEnded} pending={Vm.PendingTasks} gears={(Gears == null ? "-" : string.Join(",", System.Linq.Enumerable.Select(System.Linq.Enumerable.Range(0, 0xb), s => Gears.Controllers[s] is { } c ? $"{s}:{c.U8(0x38)}/a{c.Animation}@{c.Cursor:x}:{(c.Cursor >= 0 && c.Cursor + 2 <= c.Program.Length ? Convert.ToHexString(c.Program, c.Cursor, Math.Min(6, c.Program.Length - c.Cursor)) : "-")}" : "")).Trim(','))}";
    }

    private static int Retail(float engine) => (int)Math.Round(engine * 64);

    /// <summary>The approach in progress (the battle's action driver 800c3610: route index +2c, state +1c, distance +44).</summary>
    private sealed class TravelState(BattleEffectTask task, BattleEffectTask target, BattleWaypoint[] route)
    {
        public readonly BattleEffectTask Task = task, Target = target;
        public readonly BattleWaypoint[] Route = route;
        public int Index, Distance;
        /// <summary>False: walking to a route waypoint (state 6, then the next leg 800bf4f0); true: the final jump beside
        /// the target (state 2, then arrival 800b9c00).</summary>
        public bool Final, Arrived;
        /// <summary>800b9b30, the movement animation's cycle callback (+68): the state it ended in (+49), handled first
        /// in the next frame (800ba090: 2 arrival, 6 the next leg).</summary>
        public bool Cycled;
    }
    private TravelState? _travel;

    /// <summary>800bf0c4: the next route waypoint (x, z; jump flag -> animation 3, else walk 2) through 800bf1ec, or past the
    /// route's end the destination becomes the sprite's own place and the final leg begins (800bf4f0).</summary>
    private void RouteStep(TravelState travel)
    {
        var task = travel.Task;
        if (travel.Index >= travel.Route.Length) { BattleEffectVm.SetDestination(task, task.S16(2), 0, task.S16(0xa)); FinalLeg(travel); return; }
        var waypoint = travel.Route[travel.Index++];
        BattleEffectVm.SetDestination(task, Retail(waypoint.Position.X), 0, Retail(waypoint.Position.Z));
        Move(travel, waypoint.Animation);
    }

    /// <summary>800bf1ec: the planar distance to the destination (800c07cc) is kept, the sprite faces it (800bef8c ->
    /// 80021fe0, 800223b0) and plays the movement animation.</summary>
    private void Move(TravelState travel, int animation)
    {
        var task = travel.Task;
        travel.Distance = PlanarDistance(task);
        int heading = Vm.Angle(task.S16(2), task.S16(0xa), task.S16(0xa0), task.S16(0xa4));
        Vm.SetHeading(task, heading); Vm.Direction(task, heading);
        // 800b97a8 / 800b8c98: the approach's cycle callback (+68) is 800b9b30.
        task.Cycle = cycled => { if (ReferenceEquals(cycled, travel.Task)) travel.Cycled = true; };
        Vm.StartAnimation(task, animation); Drawings++;
    }

    /// <summary>800bf4f0: at the route's end the sprite is placed on its destination and jumps (animation 3) to the
    /// target's side, 50h short of it along x, at its z (arriving at once when already there); otherwise the next waypoint.</summary>
    private void FinalLeg(TravelState travel)
    {
        var task = travel.Task; var target = travel.Target;
        if (travel.Index < travel.Route.Length) { RouteStep(travel); return; }
        task.Set32(0, task.S16(0xa0) << 16); task.Set32(8, task.S16(0xa4) << 16);
        int tx = target.S16(2);
        BattleEffectVm.SetDestination(task, task.S16(2) < tx ? tx - 0x50 : tx + 0x50, 0, target.S16(0xa));
        if (task.S16(0xa0) == task.S16(2) && task.S16(0xa4) == task.S16(0xa)) { Arrive(travel); return; }
        travel.Final = true; Move(travel, 3);
    }

    /// <summary>800b9c00: placed on the destination, the stance (+b0) plays and the pair face each other (800b9b54).</summary>
    private void Arrive(TravelState travel)
    {
        var task = travel.Task;
        task.Set32(0, task.S16(0xa0) << 16); task.Set32(8, task.S16(0xa4) << 16);
        task.Cycle = null;
        Vm.StartAnimation(task, task.S8(0xb0));
        Face(task, travel.Target);
        travel.Arrived = true;
    }

    /// <summary>800b9b54: a faces b (800bef24 -> 800223b0, 80021fe0); b faces a unless it lies dead (animation 15h).</summary>
    public void Face(BattleEffectTask a, BattleEffectTask b)
    {
        if (ReferenceEquals(a, b)) return;
        int heading = Vm.Angle(a.S16(2), a.S16(0xa), b.S16(2), b.S16(0xa)); Vm.Direction(a, heading); Vm.SetHeading(a, heading);
        if (b.Animation == 0x15) return;
        heading = Vm.Angle(b.S16(2), b.S16(0xa), a.S16(2), a.S16(0xa)); Vm.Direction(b, heading); Vm.SetHeading(b, heading);
    }

    /// <summary>800c07cc: SquareRoot0 of the squared (s16) x and z differences to the destination.</summary>
    private static int PlanarDistance(BattleEffectTask task)
    {
        int dx = (short)(task.S16(2) - task.S16(0xa0)), dz = (short)(task.S16(0xa) - task.S16(0xa4));
        return Xeno.Battling.BattlingMath.SquareRoot0(unchecked(dx * dx + dz * dz));
    }

    /// <summary>States 6 and 2 of the action driver (800ba40c, 800ba38c): when the planar distance has grown the leg is
    /// over (the next leg 800bf4f0, or arrival 800b9c00); otherwise it is kept.</summary>
    private void AdvanceTravel()
    {
        var travel = _travel; if (travel == null || travel.Arrived) return;
        if (travel.Cycled)
        {
            travel.Cycled = false;
            if (travel.Final) Arrive(travel); else FinalLeg(travel);
            return;
        }
        int distance = PlanarDistance(travel.Task);
        if (travel.Distance < distance) { if (travel.Final) Arrive(travel); else FinalLeg(travel); }
        else travel.Distance = distance;
    }

    /// <summary>A Gear body's record follows the Gear (its place and drawing height, written by the Gear interpreter).</summary>
    private void ReadBodies()
    {
        var state = _encounter.State;
        for (int slot = 0; slot < Bodies.Length; slot++)
        {
            if (Bodies[slot] is not { } body || ReferenceEquals(body, Sprites[slot])) continue;
            var p = state[slot].Position;
            body.Set32(0, Retail(p.X) << 16); body.Set32(4, Retail(-p.Y) << 16); body.Set32(8, Retail(p.Z) << 16);
            if (GearHeight != null) body.Set16(0x36, GearHeight(slot));
        }
    }
    /// <summary>A Gear's drawing height (+36) from the presentation's rig, null when headless (then 0).</summary>
    public Func<int, int>? GearHeight;

    /// <summary>What the battle camera reads of each slot (800bc460): the sprite table entry's 16.16 place and, for a Gear,
    /// its drawing height +36, with the battle record's hidden (+7) and mounted (+8) bytes.</summary>
    public void CameraSubjects(Span<BattleCameraSubject> subjects)
    {
        ReadBodies();
        var state = _encounter.State;
        for (int slot = 0; slot < BattleState.SlotCount && slot < subjects.Length; slot++)
        {
            var body = Bodies[slot]; var actor = state[slot];
            subjects[slot] = body == null || !actor.Filled ? default : new(true, actor.Hidden, actor.Mounted, body.S32(0), body.S32(4), body.S32(8), actor.Mounted ? body.S16(0x36) : (short)0);
        }
    }

    /// <summary>800bbab8, once per drawn frame: the camera's frame update over the sprite table (view angles through the
    /// kernel arctangent).</summary>
    public void UpdateCamera()
    {
        Span<BattleCameraSubject> subjects = stackalloc BattleCameraSubject[BattleState.SlotCount];
        CameraSubjects(subjects); Camera.Update(subjects, default, Vm.Arctangent);
    }

    /// <summary>800bc404(mask) from an effect program (sub 41): the camera frames the masked slots as drawn now.</summary>
    public void FrameCamera(int mask)
    {
        Span<BattleCameraSubject> subjects = stackalloc BattleCameraSubject[BattleState.SlotCount];
        CameraSubjects(subjects); Camera.Frame(mask, subjects);
    }

    /// <summary>The sprites' places are the combatants' positions (engine units).</summary>
    private void Publish()
    {
        var state = _encounter.State;
        for (int slot = 0; slot < Sprites.Length; slot++)
        {
            var task = Sprites[slot]; if (task == null) continue;
            state[slot].Position = new System.Numerics.Vector3(task.S32(0) / 65536f / 64f, -task.S32(4) / 65536f / 64f, task.S32(8) / 65536f / 64f);
        }
    }

    /// <summary>The battle frames run so far (800be790's 800a9a50 calls), for the Gears' pulse 800c3b7c.</summary>
    private int _gearFrames;

    /// <summary>800c3df0 and the ability resource 800b7c34 loaded (word &amp; 1ffh, directory 14) by a PrepareAbility.</summary>
    public int PreparedVariant, LoadedAbility = -1;
    /// <summary>800b7e10..800b7e44: the ability resource's second file (retail directory 0x0c file 2a + 23h, the engine's
    /// directory 14 file 2a + 21h), when longer than 10h bytes, is streamed into VRAM (80029eb0: the texture stream of
    /// 8002bbd8 / 8002bfc0, records 1200h / 1201h); the battle's one VRAM owner takes it. Null = no VRAM (headless).</summary>
    public Action<int>? LoadAbilityPictures;

    /// <summary>800b7c34(resource): the ability's sprite bank (file 2a + 20h) and its pictures (file 2a + 21h).</summary>
    private void LoadAbility(int resource, Action ready)
    {
        // 800b7c40..800b7ce4: resource e3h first keeps the three Gear texture places (800c3668) at (280h / 240h / 200h, 100h).
        if (resource == 0xe3)
            for (int n = 0; n < 3; n++) MoveImage(BattleEffectVm.GearTexturePlaces[n].X, BattleEffectVm.GearTexturePlaces[n].Y, 0x40, 0x100, BattleEffectVm.GearTextureStores[n], 0x100);
        // 800b7ce8: then the loaded bundle retires (800b8d7c -> 800b8d04: its set released, 800bf3a4, and 800c3618 freed).
        FreeBundle();
        LoadedAbility = resource;
        // 800b7d54..800b7df8: the resource's kind, its part 1's first u16 &gt;&gt; 12 &amp; 3 (800594f0 holds the bank, retail
        // directory 0ch file 2a + 22h). 0 leaves the party as it is.
        var bank = LoadAbilityBank(resource);
        var data = bank.Data; int part = XenoBinary.S32(data, 4);
        if (part < 0 || part + 2 > data.Length) throw new BattleEffectException($"800b7d54: ability resource {resource:x}'s part 1 at {part:#x} lies outside its {data.Length:#x} bytes.");
        int kind = XenoBinary.U16(data, part) >> 12 & 3;
        if (kind != 0) ClearParty(resource, kind, () => { LoadAbilityPictures?.Invoke(resource); ready(); });
        else { LoadAbilityPictures?.Invoke(resource); ready(); }
    }


    /// <summary>800b9fb4 -> 800b7e94: the loaded ability (directory 14, <see cref="LoadedAbility"/>) is cast on the actor
    /// (800c3e1c). A bank whose pictures lie in VRAM (8001ee68 of its frame table) runs its animation 800c3df0 as a child of
    /// the actor (80023b84), drawing from the ability's own frames; otherwise the bank becomes the actor's alternate set
    /// (+4c, 80021bf0) and the actor plays its animation 0 (800245d8 with -1).</summary>
    private SpriteBank LoadAbilityBank(int resource)
    {
        if (_abilityBank is { } loaded && _abilityBankNumber == resource) return loaded;
        _abilityBank = BattleEffectBanks.Ability(_disc, resource);
        _abilityBankNumber = resource;
        return _abilityBank;
    }

    private bool Cast()
    {
        if (_abilityPartyKind != 0) _abilityPartyCastStarted = true; // the action enters the kind's state-8 wait
        var actor = Vm.Actor ?? throw new BattleEffectException("A cast (800c3628) without an actor (800c3e1c).");
        if (LoadedAbility < 0) throw new BattleEffectException($"{actor.Name} casts (sub 2f) but no ability resource is loaded (800b7c34).");
        var bank = LoadAbilityBank(LoadedAbility);
        // 800b7f28 / 800b7f30: the ability resource is bound as frame set 8005a474 (80022224, which notes its module) and its
        // module loaded (800beb04). 800b7ed4..800b7f28: the record takes origin (380h, 100h) and CLUT (0, 1f4h).
        Vm.BoundSet = bank; Vm.NoteAttach(bank); Vm.LoadModule();
        Vm.FrameSetRecord.Origin = (0x380, 0x100); Vm.FrameSetRecord.Clut = (0, 0x1f4);
        if (bank.SheetPictures)
        {
            // 800b7fa4: 80023b84 with the record 8005a474 as the child's +24.
            var child = Vm.Spawn(actor, bank.Data, bank.AnimationHeader(PreparedVariant), Vm.FrameSetRecord);
            child.Primary = child.Alternate = bank; child.OnAlternate = false; child.AliasTable = bank.AnimationTable + (bank.AnimationCount + 1) * 2;
            CastSounds(actor, child);
            return false;
        }
        actor.Alternate = bank;
        Vm.StartAnimation(actor, -1);
        CastSounds(actor, actor);
        return true;
    }

    /// <summary>800b7fd4..800b8010: the ability resource's sounds are registered (800c0fac, the routine of the attack
    /// bundles: seds from part 3 on, its wds the effect bank) and become +50 of the drawing and the actor; 800d3350 = 1 (the
    /// action's end releases them, 800bf3a4); 800c35d4 = 1 and the battle music fades to 60h over 78h ticks (8003a89c).</summary>
    private void CastSounds(BattleEffectTask actor, BattleEffectTask drawing)
    {
        // 800c0fac registers the part's seds (80038428) and returns its address whatever the driver answered. The cast path
        // never reads 800d3350 (only an attack start does, 800b9a0c), and the ability load 800b7c34 retired the previous
        // bundle (800b7ce8 -> 800b8d7c) and made the ability resource the bundle 800c3618 (800b7e64). So a registered set
        // here is this resource's own seds from an earlier cast in the same action (an enemy ability casting resource e8h
        // twice): its key +14h (18h for the ability resources, 100h for 12h/5ch; every attack bundle's is 7) is in the
        // driver's list, 80038428 refuses it through 8003f6b0(15h), and the +50 sounds keep playing from the registered set.
        bool refused = _bundleRegistered;
        // 800c0fac (800c1000..800c1104): each part of the resource from 3 on that is neither "wds " nor "seds" is bound as
        // frame set 8005a474 (800c10b4, 80022224).
        var data = (_abilityBank ?? throw new BattleEffectException("800c0fac without a cast ability resource.")).Data;
        int parts = XenoBinary.S32(data, 0);
        for (int part = 3; part < parts; part++)
        {
            int at = XenoBinary.S32(data, 4 + 4 * part), end = part + 1 < parts ? XenoBinary.S32(data, 8 + 4 * part) : data.Length;
            uint tag = XenoBinary.U32(data, at);
            if (tag != 0x20736477 && tag != 0x73646573) Vm.BoundSet = new SpriteBank(data[at..end]);
        }
        if (!refused) { _bundleSet = RegisterAbilitySounds?.Invoke(LoadedAbility) ?? new object(); _bundleRegistered = true; }
        drawing.SoundSet = actor.SoundSet = _bundleSet;
        Vm.MusicDucked = true; MusicFade?.Invoke(0x60, 0x78);
    }
    /// <summary>800c0fac on an ability resource (directory 14 file 2a + 20h); the sound owner's routine. Null when headless.</summary>
    public Func<int, object>? RegisterAbilitySounds;
    /// <summary>8003a89c(800c3e54, volume, ticks): the battle music's volume moves (the one sound service's music fade).</summary>
    public Action<int, int>? MusicFade;

    /// <summary>800c3623: an item's cast pose (f5 sets it): after a cast that spawned the ability, a party actor plays 13h
    /// instead of 12h (800ba010).</summary>
    private bool _itemCast;

    /// <summary>800b9fb4..800ba038, the action driver's frame with a cast request (800c3628): the cast (800b7e94); when the
    /// actor plays the ability itself the action's cycle callback (800b9b30) waits on that animation, otherwise a party actor
    /// plays its cast pose (13h after an item, else 12h) and 800c3623 clears.</summary>
    private void RunCast()
    {
        var actor = Vm.Actor!;
        bool own = Cast();
        if (!own)
        {
            if (actor.Slot >= 3) return;
            Vm.StartAnimation(actor, _itemCast ? 0x13 : 0x12); _itemCast = false;
        }
        _drawing = actor; _cycled = false;
        actor.Cycle = ended => { if (ReferenceEquals(ended, _drawing)) _cycled = true; };
    }

    /// <summary>800bf600(resource, task): the sprite plays its pose +af (cycle callback 800bf5e8) while the battle frames
    /// run (800be790) until the pose cycled, with the ability resource loaded (800b7c34); the callback is cleared
    /// (80021bf8(task, 0)) and <paramref name="then"/> continues the action reader's case.</summary>
    private void Prepare(BattleEffectTask task, int pose, int resource, Action then)
    {
        LoadAbility(resource, () =>
        {
            task.Set8(0xaf, pose); _drawing = task; _cycled = false;
            task.Cycle = ended => { if (!ReferenceEquals(ended, task)) return; task.Cycle = null; then(); };
            Vm.StartAnimation(task, pose); Drawings++;
        });
    }
    /// <summary>The party members' attack bundles (800c3618 once loaded), which an attack makes the alternate set (+4c).</summary>
    private readonly SpriteBank?[] _attackSets = new SpriteBank?[3];
    private SpriteBank? _abilityBank;
    private BattleOverlayTables? _overlay;
    private int _abilityBankNumber = -1;
    /// <summary>The current action is a Gear program (it ends when the program's 02/03 end the action, 800b9258).</summary>
    private bool _gearAction;

    private void Begin(BattleState state, in BattleAction action)
    {
        // FE/FF and synthetic preparation steps consume no row; ordinary animation/control records do.
        // 8b/f8 read (800c360c - 1) from the one canonical result bank, with its original knownness.
        if (state.Records.TryPlaybackRecord(state.Queue.Playback.Index, out int row)) _resultRow = row;
        var actor = DrawingActor(state, action);
        if (actor.Mounted && Gears != null && action.Kind == BattleActionKind.PrepareAbility)
        {
            // 800b9eac (the Gear action player's ability record): driver state 9, 800c3df0 = (word >> 9) & 3f and 800d39e4 =
            // word & 1ffh, the resource the Gear's 73 casts; nothing is drawn and the next record is read.
            PreparedVariant = (action.Argument >> 9) & 0x3f; state.PreparedAbility = action.Argument & 0x1ff;
            return;
        }
        if (actor.Mounted && Gears != null && action.Kind is BattleActionKind.Attack or BattleActionKind.Animation or BattleActionKind.Approach or BattleActionKind.Return)
        {
            // The Gear action player 800b9c84: an action record's kind byte below f3h is the Gear animation it plays
            // (800b9f04: 800bee2c(slot, target +14e, kind)); fe returns (800b9d8c: 800bee2c(slot, target, 4)).
            // An approach is the driver's start without an attack (800b89fc with a0 = 0: 800b8c80, 800bee2c(slot, target,
            // 2)).
            int animation = action.Kind switch
            {
                BattleActionKind.Attack or BattleActionKind.Animation => action.Animation,
                BattleActionKind.Approach => 2,
                BattleActionKind.Return => 4,
                _ => throw new BattleEffectException($"Battle playback {action.Kind} of mounted slot {actor.Slot}: the Gear action player's record kind for it is not traced."),
            };
            // 800b9f04..800b9f14: the slot's body (800c3eb0 + 8c8ch + slot*4) becomes the actor 800c3e1c (800b8048).
            Vm.Actor = Bodies[actor.Slot];
            // 800c3e30 is the record's target mask (+14e); a return names its slot.
            Gears.StartAction(actor.Slot, animation, action.TargetMask != 0 ? action.TargetMask : 1 << action.Target);
            if(action.Kind==BattleActionKind.Attack)Interface?.Invoke(action);
            // A return (record fe, 800b9d8c) sets the driver state 0ah, which ends the action (800b8ebc) once nothing is
            // pending (800ba2d4: 800bf720 against 80059464), the Gear walking home on its own; the others end at the
            // program's 02/03 (800b9258).
            _gearAction = action.Kind != BattleActionKind.Return; Drawings++;
            return;
        }
        switch (action.Kind)
        {
            // An action record's kind byte below f3h is the animation the actor plays (800b9564 -> 800b98f4): an enemy
            // context's attack (1) or animation (4) alike.
            case BattleActionKind.Attack:
            case BattleActionKind.Animation:
            {
                var task = Sprites[actor.Slot] ?? throw new BattleEffectException($"Slot {actor.Slot} has no battle sprite task (a mounted body runs the Gear program interpreter).");
                // 800b9a7c: a party attack below 16 starts negated, drawn from the attack bundle (+4c); an enemy attack is
                // its bank's animation (80078998 -> 800aa7dc).
                Vm.VoicedMask = 0;   // 800b9904
                _eventDrawings.Remove(task); // the action's record (800c360c) is read from here on
                task.Cycle = ended => { if (ReferenceEquals(ended, _drawing)) _cycled = true; };
                // 800b98f4..800b9900: the attacking sprite becomes the actor (800b8048); its target (+74) is the first of the
                // action's targets (800bf3e8).
                Vm.Actor = task;
                // 800b9a40..800b9a48: a party attack's sprite takes the loaded attack bundle as its alternate set (+4c).
                // 800b9970..800b99fc: a party sprite drawing packed pictures (8001ee68 = 0) with an animation of 10h or more
                // casts a technique: its ability resource is animation - 10h + 800c3630[character], the pose 1ch below
                // 800c3648[character], else 11h (BattleOverlayTables.TechniqueDrawing); 800bf600 plays the pose and loads it,
                // then the cast is requested (800bf730).
                if (actor.Slot < 3 && action.Animation >= 0x10 && task.FrameSet is { SheetPictures: false })
                {
                    _overlay ??= new BattleOverlayTables(_disc);
                    var (resource, pose) = _overlay.TechniqueDrawing(actor.Character.Id, action.Animation);
                    Prepare(task, pose, resource, () => Vm.CastRequest = task);
                    if(action.Kind==BattleActionKind.Attack)Interface?.Invoke(action);
                    break;
                }
                // 800b9a0c..800b9a94: below 10h a party attack is drawn from the attack bundle (~n, the bundle becomes +4c).
                if (actor.Slot < 3) { task.Alternate = _attackSets[actor.Slot]; RegisterAttackSounds(task); }
                Vm.StartAnimation(task, actor.Slot < 3 ? ~action.Animation : action.Animation); _drawing = task; Drawings++;
                if(action.Kind==BattleActionKind.Attack)Interface?.Invoke(action);
                break;
            }
            case BattleActionKind.Delay: _delay = action.Delay; break;
            // f5 (800b93ac): the actor (800b8048); 800c3df0 = word >> 9 &amp; 3f; 800bf600 plays pose 11h with the resource
            // word &amp; 1ffh loaded; then the cast is requested (800bf730), the sprite plays 13h and 800c3623 = 1.
            case BattleActionKind.Item:
            {
                var task = Sprites[actor.Slot] ?? throw new BattleEffectException($"Battle playback Item of mounted slot {actor.Slot}: a Gear's item runs the Gear action player (800b9c84), which the Gear interpreter owns.");
                Vm.Actor = task;
                PreparedVariant = (action.Animation >> 9) & 0x3f;
                Prepare(task, 0x11, action.Animation & 0x1ff, () => { Vm.CastRequest = task; Vm.StartAnimation(task, 0x13); _itemCast = true; });
                break;
            }
            // Retail's action records have no separate preparation: a technique's pose and resource are part of its attack
            // record (800b98f4 -> 800bf600, the Attack case above); this record of the encounter's plan draws nothing.
            case BattleActionKind.CastPrepare: break;
            case BattleActionKind.PrepareAbility:
            {
                // 800b9420: the actor (800b8048); 800c3df0 = (word >> 9) &amp; 3f; +af = 11h; 800bf600 plays animation 11h of
                // the sprite's own set with the cycle callback 800bf5e8 and loads the ability resource word &amp; 1ffh
                // (800b7c34), stepping battle frames until the program cycles.
                var task = Sprites[actor.Slot] ?? throw new BattleEffectException($"Battle playback PrepareAbility of slot {actor.Slot}: a mounted body loads the resource for its Gear (800b9eac), which the Gear interpreter owns.");
                Vm.Actor = task;
                PreparedVariant = (action.Argument >> 9) & 0x3f;
                LoadAbility(action.Argument & 0x1ff, () =>
                {
                    task.Set8(0xaf, 0x11);
                    task.Cycle = ended => { if (ReferenceEquals(ended, _drawing)) _cycled = true; };
                    Vm.StartAnimation(task, 0x11); _drawing = task; Drawings++;
                });
                break;
            }
            // The calculation already moved the formation membership; the action draws nothing.
            case BattleActionKind.Relocate: break;
            // Context type 5 (80078d48) only sets 800d39e0; it makes no action record.
            case BattleActionKind.FollowUp: break;
            case BattleActionKind.CopyEnemy:
            {
                // Record fb (80078e24 wrote +1a = the source). Mounted, 800b9e50: driver state 9 (800bf0b4), 800aa79c(actor,
                // source) (BattleGears.Trade); the next record follows.
                if (actor.Mounted) { (Gears ?? throw new BattleEffectException($"Battle playback CopyEnemy of mounted slot {actor.Slot}: the battle has no Gear controllers (800d3368).")).Trade(actor.Slot, action.Target); break; }
                // On foot, 800b9814: the cycle callback clears (80021bf8(actor, 0)), driver +48 = 1; the actor's +24 becomes
                // the source's set record and +7c bytes e..11 (the picture origin 800222bc reads in a battle) the source's;
                // +3c bit 30 (the set changed) is set; the frame buffer is made again for the source's frames
                // (800320e8, 80031894, 80031bdc: no model here, frames are drawn from the set). The next record follows.
                var task = Sprites[actor.Slot] ?? throw new BattleEffectException($"Slot {actor.Slot} has no battle sprite task.");
                var source = Sprites[action.Target] ?? throw new BattleEffectException($"CopyEnemy source slot {action.Target} has no battle sprite task (800ccb3c).");
                task.Cycle = null;
                task.SetRecordOf = source.SetRecordOf ?? source;
                if (source.Travel != null || task.Travel != null)
                {
                    if (source.Travel == null || task.Travel == null) throw new BattleEffectException($"CopyEnemy: only one of slots {actor.Slot} and {action.Target} carries a +7c record.");
                    source.Travel.AsSpan(0xe, 4).CopyTo(task.Travel.AsSpan(0xe));
                }
                task.Set32(0x3c, task.U32(0x3c) | 0x40000000u);
                break;
            }
            // The attack name, its removal and the queued camera selection belong to the battle interface and camera,
            // which the presentation draws (Interface); they run no effect program.
            case BattleActionKind.ShowName: case BattleActionKind.HideName: case BattleActionKind.Camera: Interface?.Invoke(action); break;
            case BattleActionKind.DefaultAnimation:
            {
                if ((action.Argument & ~0xff) != 0) throw new BattleEffectException($"Battle playback DefaultAnimation with flags {action.Argument:x} is not modelled.");
                // Mounted, record fc is the Gear action player's 800b9ddc: 800aa760(slot, record +172) stores the byte in the
                // slot's controller +2a (the stance; nothing without a controller, 800d3368), driver state 9 (800bf0b4), and
                // the next record follows (800b9e98). Nothing is drawn.
                if (actor.Mounted && Gears != null) { Gears.Gear(actor.Slot)?.Set8(0x2a, action.Argument & 0xff); break; }
                var task = Sprites[actor.Slot] ?? throw new BattleEffectException($"Slot {actor.Slot} has no battle sprite task.");
                task.Set8(0xb0, action.Argument);
                Interface?.Invoke(action);
                break;
            }
            case BattleActionKind.Approach:
            {
                var task = Sprites[actor.Slot] ?? throw new BattleEffectException($"Slot {actor.Slot} has no battle sprite task (a mounted body runs the Gear program interpreter).");
                var target = Bodies[action.Target] ?? throw new BattleEffectException($"The approach target slot {action.Target} has no drawing record.");
                _travel = new TravelState(task, target, action.Route ?? []); RouteStep(_travel);
                break;
            }
            case BattleActionKind.Return:
            {
                // 800b96c0: at home the return is over (800b9b30); else the destination is home and animation 4 plays.
                var task = Sprites[actor.Slot] ?? throw new BattleEffectException($"Slot {actor.Slot} has no battle sprite task.");
                int x = Retail(action.Home.X), z = Retail(action.Home.Z);
                if (task.S16(2) == x && task.S16(0xa) == z) break;
                BattleEffectVm.SetDestination(task, x, 0, z);
                task.Cycle = ended => { if (ReferenceEquals(ended, _drawing)) _cycled = true; };
                Vm.StartAnimation(task, 4); _drawing = task; Drawings++;
                break;
            }
            default:
                throw new BattleEffectException($"Battle playback action {action.Kind} (animation {action.Animation}) of slot {actor.Slot} has no drawing yet.");
        }
    }
}
