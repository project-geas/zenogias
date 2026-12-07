// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Xeno.Combat;

namespace Xeno.Tests;

/// <summary>
/// The validator's battle player: it plays a disc battle with the pad only, as a player does, from what the screen shows
/// (the command ring's highlighted command, the HP and EP numbers, the AP gauge, the item and Ether lists, the Deathblow
/// list with its inputs). Nothing is written into the battle: every action is a button press the battle's own input code
/// accepts or refuses.
/// On each turn: a member under 40% HP is healed (an HP item from the Item list, or an Ether that restores HP; with neither,
/// the low member runs: Escape, once under 30%), else the
/// foot actor alternates physical attacks with learned, affordable opponent-only damaging Ether, reserving one healing
/// Ether when available. Two completed casts without positive visible damage retire that ability for this encounter.
/// On physical turns it attacks: the strongest learned Deathblow the turn's AP can input (its listed inputs, then the 3-AP button), else a
/// combo that spends the AP (smaller inputs first, the 3-AP input last, so the turn's combo practises the Deathblow inputs).
/// A Gear's turn is GearPlayer's (one Gear player for every check). The ring is learned by pressing directions and seeing which command
/// lights up. Outside the player's turn (event dialogue, results) confirm is tapped.
/// Buttons (pad word): circle 0x20 ui_accept (3-AP input, confirm), triangle 0x10 battle_medium (2 AP), square 0x80
/// field_jump (1 AP), cross 0x40 ui_cancel (end the combo / cancel), directions ui_*.
/// </summary>
public sealed partial class RouteBattlePlayer
{
    private static readonly string[] Ring = ["ui_right", "ui_down", "ui_left", "ui_up"];
    private readonly Action<string> _log;
    private readonly GearPlayer.Feedback _gearFeedback=new();
    private readonly RouteFootEtherPolicy _footEther = new();
    private readonly RouteFootStatusPolicy _footStatus = new();
    private readonly RouteFootGuardPolicy _footGuard = new();
    private readonly RouteTargetNavigation _targetNavigation=new();
    private BattleEncounter? _guardReceiptEncounter;
    private CharacterState? _guardActor;
    private long _guardTurn;
    private int _guardTarget;
    private long _openingQueue=-1;
    private int _openingTarget;
    private CharacterState? _openingIdentity;
    private readonly Dictionary<(int Menu, int Direction), int> _ring = new();
    private string? _button; private int _hold, _rest, _tapAge;
    // The turn's intent: what the player decided when the turn came.
    private long _turn = -1; private int _turnSlot = -1, _listed;
    private enum Intent { Attack, HealItem, HealEpItem, ReviveItem, HealEther, OffensiveEther, AccuracyEther, Guard, Combo, Escape, FrameRepair, CallGear }
    /// <summary>The HP share under which a member with nothing to heal it runs (--escape-share, default 0.3).</summary>
    public static double EscapeShare = 0.3;
    /// <summary>The HP share under which a member is healed (--heal-share, default 0.4), and an absolute HP under which a
    /// member is healed whatever its share (--heal-below, default 0: a boss whose single hits take more than the share leaves).</summary>
    public static double HealShare = 0.4;
    public static bool NoOffensiveEther;
    public static int HealBelow;
    /// <summary>The Gear HP share under which a mounted member's Gear is repaired (--gear-heal-share, default 0.4; 0 turns Gear
    /// repair off), and an absolute Gear HP under which it is repaired whatever its share (--gear-heal-below, default 0).
    /// A Gear's own turn repairs with what the Gear ring offers: a learned, affordable Ether whose Gear record restores Gear HP
    /// (page 13h), else the Special Option Fix Frame HP (page 18h, option 0) when listed and the tank holds its fuel.</summary>
    public static double GearHealShare = 0.4;
    public static int GearHealBelow;
    /// <summary>--gear-repair-danger=F: a Gear is also repaired under F times the largest single number an enemy action has
    /// shown on a party Gear this battle (0 = off), so a repair comes before the next such hit can destroy it.</summary>
    public static double GearRepairDanger;
    private int GearFloor => Math.Max(GearHealBelow, (int)(GearRepairDanger * _gearFeedback.MaxPartyHit));
    /// <summary>Fuel a Gear keeps after paying for Fix Frame HP (--gear-repair-fuel-reserve, default 0), at least the fuel of
    /// --gear-repair-attacks (default 2) of its strongest basic attack (Gear attack record 2, the circle input), so a repair
    /// never leaves a boss fight's Gear unable to attack.</summary>
    public static int GearRepairFuelReserve;
    public static int GearRepairAttacks = 2;
    public static bool EscapeAll;
    /// <summary>--grind-escape=F,...: while a grind step runs, battles whose formation index is listed are escaped as
    /// --escape-all escapes (only where the formation leaves Escape enabled); the others are fought.</summary>
    public static readonly HashSet<int> GrindEscape = [];
    /// <summary>The formation index of the battle being played (the driver sets it as the battle starts; -1 unknown).</summary>
    public static int CurrentFormation = -1;
    /// <summary>--escape-all-gear: escape-all applies to mounted members too (the Gear ring's Escape, page 17h).</summary>
    public static bool EscapeAllGear;
    /// <summary>A grind route step is levelling: the cautious policy's outnumbered retreat is off (the battle is the point).</summary>
    public static bool Grinding;
    /// <summary>Party turns without any fall in the foes' total HP after which a grinding fight is escaped.</summary>
    public const int GrindStallTurns = 6;
    private BattleEncounter? _stallEncounter; private long _stallHp; private int _stallTurns;
    /// <summary>How many of the cheapest learned HP cure an actor keeps in EP before casting damaging or accuracy-down
    /// Ether (--ether-reserve-heals, default 1); a party with no EP recovery in reach saves its cures.</summary>
    public static int EtherReserveHeals = 1;
    private Intent _intent; private int _wantIndex = -1, _wantTarget = -1, _listTries, _targetTries, _goalTries, _moves;
    private readonly List<int> _plan = new(); private int _planStep;
    // The last press, to see whether the battle took it.
    private int _pressedMenu = -1, _pressedDirection = -1, _pressedCost; private long _pressedQueue; private int _pressedAp; private int _refusedCosts;
    private int _pressedChain; private bool _edgeSeen;
    /// <summary>The turn's plan is complete when its inputs are: the rest of the AP is banked (cross ends the input).</summary>
    private bool _planEnds;
    public int Turns, Attacks, Deathblows, Items, Ethers, Escapes, Ends, GearRepairs;

    /// <summary>Ticks a confirm tap is held while the party cannot act (event windows, result screens): at least as long as
    /// the longest drawn battle frame (the title loop reads the buttons once per frame, TitleLoop -> DiscBattleView.Tick per
    /// FrameVblanks; a frame lasts its elapsed blanks + 1, at most 5), so every tap is read whatever the frame cadence. A
    /// 2-tick tap in a 12-tick cycle fell between the reads of 3- and 4-blank frames every time when the cycle's phase met
    /// them so (battle 2.1's first window never closed in one run); a player's press lasts longer.</summary>
    public const int Tap = 6;

    public RouteBattlePlayer(Action<string> log) { _log = log; }

    /// <summary>The button held this frame (null: none).</summary>
    public string? Step(BattleEncounter encounter,BattlePresentedAction presentedAction=default)
    {
        if(!ReferenceEquals(_guardReceiptEncounter,encounter))
        {_guardReceiptEncounter=encounter;_guardActor=null;_openingQueue=-1;_openingIdentity=null;}
        var observed=encounter.State.Queue;
        // Retire the preceding physical commitment before a later enemy recovery can open another window.
        if(_openingQueue>=0 && observed.Completed>=_openingQueue)
        {
            if(_openingIdentity!=null)_footGuard.PhysicalCommitted(_openingTarget,_openingIdentity);
            _openingQueue=-1;_openingIdentity=null;
        }
        _footGuard.Observe(encounter,presentedAction);
        if(_openingQueue<0 && (observed.Program is BattleProgram.PlayerAttack or BattleProgram.PlayerCombo) && observed.Actor is {Slot:>=0 and <3,Mounted:false} &&
           observed.Playback.Phase==Wol.Engine.Combat.SequencePhase.Playing && observed.Playback.Current.Kind==BattleActionKind.Attack && observed.Playback.Current.Owner==0)
        {
            int mask=observed.Playback.Current.TargetMask;
            if(mask!=0 && (mask&(mask-1))==0)
                for(int target=3;target<BattleState.SlotCount;target++)
                    if(mask==(1<<target) && _footGuard.RecoveryOpening(target))
                    {_openingQueue=observed.Running;_openingTarget=target;_openingIdentity=encounter.State[target].Character;break;}
        }
        // The ordinary Defend confirm completed this actual own command phase and set its native guard stance.
        // Navigation, intent and repeated button retries never count as completed Defend commands.
        if(_guardActor!=null && encounter.State.Cycle.Completed>=_guardTurn)
        {
            if((_guardActor.EntityFlags&1)!=0)
            { _log($"guard committed turn={_guardTurn} target={_guardTarget}"); }
            _guardActor=null;
        }
        _footStatus.Observe(encounter,presentedAction);
        _footEther.Observe(encounter);
        _threat.Observe(encounter);
        // An accepted basic input shows the chain it left: the practice planner's edge (chain before, cost) -> chain after.
        if (_pressedCost != 0 && encounter.State.Queue.Requested != _pressedQueue && encounter.State.Cycle.Requested == _turn && !_edgeSeen)
        { _edgeSeen = true; RouteFootProficiency.Learn(_pressedChain, _pressedCost, encounter.State.Chain); }
        int known=_gearFeedback.ZeroTargets;_gearFeedback.Observe(encounter);if(known!=_gearFeedback.ZeroTargets)_log($"Gear basic zero observed targets=0x{_gearFeedback.ZeroTargets:x}");
        ObserveGearEther(encounter);
        // A command's animation can finish between host input samples. Confirm taps while it plays can
        // remain held across that boundary and swallow the next deliberate strong-input edge.
        // Release only the player's transport here; retain the accepted-input receipt and plan progress.
        var cycle = encounter.State.Cycle;
        if (!encounter.PlayerCanAct && encounter.State.Script is not { CombatActive: false } &&
            encounter.State.Phase == BattlePhase.Player && cycle.Stage == TurnStage.Active &&
            cycle.Kind == TurnKind.Command && cycle.Slot is >= 0 and < 3 && cycle.Requested != cycle.Completed)
        {
            _button = null; _hold = _rest = _tapAge = 0;
            return null;
        }
        if (_hold > 0) { _hold--; return _button; }
        if (_rest > 0) { _rest--; return null; }
        if (!encounter.PlayerCanAct) { _tapAge++; return _tapAge % 12 < Tap ? "ui_accept" : null; }
        _tapAge = 0;
        var state = encounter.State; var actor = state[state.Cycle.Slot]; var controls = state.Controls;
        Observe(encounter);
        if (state.Cycle.Requested != _turn || state.Cycle.Slot != _turnSlot) Decide(encounter);
        // A Gear's turn: the Gear page as GearPlayer plays it (attack levels, learned Deathblows, Charge, Booster).
        if (actor.Mounted && _intent is not (Intent.Escape or Intent.HealEther or Intent.OffensiveEther or Intent.FrameRepair)) { int mask = GearPlayer.Command(encounter, booster: true, feedback: _gearFeedback); return mask == 0 ? null : Press(Action(mask)); }
        var selection = state.Selection;
        if (selection.Stage == BattleSelectionStage.List)
        {
            _targetNavigation.Reset();
            if(selection.Kind==BattleSelectionKind.Combo)return ComboInput(encounter);
            if(selection.Kind==BattleSelectionKind.SpecialOptions)
            {
                // 8008cfb8: one column, down/up step the cursor by one entry.
                if(_intent!=Intent.FrameRepair || ++_listTries>40){_intent=Intent.Attack;return Press("ui_cancel");}
                int rows=_wantIndex-selection.Cursor;
                return Press(rows==0?"ui_accept":rows>0?"ui_down":"ui_up");
            }
            if (_intent is not (Intent.HealItem or Intent.HealEpItem or Intent.ReviveItem or Intent.HealEther or Intent.OffensiveEther or Intent.AccuracyEther) || ++_listTries > 40) { _intent = Intent.Attack; return Press("ui_cancel"); }
            int index = selection.Scroll * 2 + selection.Cursor, delta = _wantIndex - index;
            if (delta == 0) return Press("ui_accept");
            return Press(delta >= 2 ? "ui_down" : delta == 1 ? "ui_right" : delta <= -2 ? "ui_up" : "ui_left");
        }
        if (selection.Stage == BattleSelectionStage.Targeting)
        {
            if(_intent==Intent.Combo)
            {
                int mask=(selection.Descriptor&7)!=0?state.AbilityTargets.Mask:1<<selection.Target;
                if(RouteFootEtherPolicy.ValidTarget(selection.Target,mask) && selection.Target==_wantTarget && mask==(1<<_wantTarget))return Press("ui_accept");
                return TargetInput(selection.Target,_wantTarget,state.AbilityTargets.Mask);
            }
            if (_intent is Intent.OffensiveEther or Intent.AccuracyEther)
            {
                int mask = (selection.Descriptor & 7) != 0 ? state.AbilityTargets.Mask : 1 << selection.Target;
                // A mounted pilot's single-target Ether goes to the enemy whose physical hit showed 0 (TryGearEther).
                bool exact = _intent==Intent.AccuracyEther || _intent==Intent.OffensiveEther && (actor.Mounted || BossPolicy) && _wantTarget>=3 && (selection.Descriptor&7)==0;
                if (RouteFootEtherPolicy.ValidTarget(selection.Target, mask) && (!exact || selection.Target==_wantTarget && mask==(1<<_wantTarget))) return Press("ui_accept");
                if (_intent==Intent.OffensiveEther && ++_targetTries > 8) { _intent = Intent.Attack; return Press("ui_cancel"); }
                return exact?TargetInput(selection.Target,_wantTarget,state.AbilityTargets.Mask):Press("ui_right");
            }
            if(_intent==Intent.ReviveItem)
            {
                int mask=(selection.Descriptor&7)!=0?state.AbilityTargets.Mask:1<<selection.Target;
                if(RouteFootRevivalPolicy.ExactDeadTarget(encounter,_wantTarget,selection.Target,mask))return Press("ui_accept");
                return TargetInput(selection.Target,_wantTarget,state.AbilityTargets.Mask);
            }
            if(_intent==Intent.HealEpItem)
            {
                int mask=(selection.Descriptor&7)!=0?state.AbilityTargets.Mask:1<<selection.Target;
                if(RouteFootHealingPolicy.ExactHealerTarget(_wantTarget,selection.Target,mask))return Press("ui_accept");
                return TargetInput(selection.Target,_wantTarget,state.AbilityTargets.Mask);
            }
            if(selection.Target==_wantTarget || (selection.Descriptor&7)!=0 && (state.AbilityTargets.Mask&~7)==0 && (state.AbilityTargets.Mask&(1<<_wantTarget))!=0)return Press("ui_accept");
            return TargetInput(selection.Target,_wantTarget,state.AbilityTargets.Mask);
        }
        int goal = _intent switch { Intent.HealItem or Intent.HealEpItem or Intent.ReviveItem => 2, Intent.HealEther or Intent.OffensiveEther when actor.Mounted => 0x13, Intent.FrameRepair => 0x18, Intent.HealEther or Intent.OffensiveEther or Intent.AccuracyEther => 4, Intent.Guard => 3, Intent.Combo => 7, Intent.CallGear => 0xa, Intent.Escape => actor.Mounted ? 0x17 : 9, _ => 1 };
        if (_intent == Intent.Attack && controls.AttackPage) return AttackInput(encounter);
        if (controls.Menu == goal)
        {
            // A command the battle does not take (a refused escape, an empty list) is given up after a few presses.
            if (++_goalTries > 4) { _log($"command {goal:x} refused: attack"); _intent = Intent.Attack; _goalTries = 0; return null; }
            if(_intent==Intent.Guard && controls.GuardCommand)
            { _guardActor=actor.Character;_guardTurn=state.Cycle.Requested;_guardTarget=_wantTarget; }
            return Press("ui_accept");
        }
        if (++_moves > 24)
        {
            // A ring the moves learned elsewhere may not hold here (a member with no AP left lights Combo and has no
            // Attack): forget the learned moves and fall back to Guard, then to the command that is lit.
            _moves = 0; _ring.Clear();
            if (_intent == Intent.Guard) { _log($"command {goal:x} not found on the ring (menu {controls.Menu:x}): confirm the lit command"); _intent = Intent.Attack; return Press("ui_accept"); }
            if (_intent == Intent.Attack) { _log($"command {goal:x} not found on the ring (menu {controls.Menu:x}): guard"); _intent = Intent.Guard; return null; }
            _log($"command {goal:x} not found on the ring (menu {controls.Menu:x}): attack"); _intent = Intent.Attack; return null;
        }
        int direction = Route(controls.Menu, goal);
        if (direction < 0)
        {
            // The command cannot be reached from here (disabled on this ring): attack instead, or confirm what is lit.
            if (_intent != Intent.Attack) { _log($"cannot reach command {goal:x} from {controls.Menu:x}: attack"); _intent = Intent.Attack; return null; }
            return Press("ui_accept");
        }
        _pressedMenu = controls.Menu; _pressedDirection = direction;
        return Press(Ring[direction]);
    }

    /// <summary>The pad bit of a held action (TitleLoop.SourceButtons' layout).</summary>
    public static int Mask(string action) => action switch { "ui_accept" => 0x20, "ui_cancel" => 0x40, "field_jump" => 0x80, "battle_medium" => 0x10, "ui_up" => 0x1000, "ui_right" => 0x2000, "ui_down" => 0x4000, "ui_left" => 0x8000, _ => throw new ArgumentException("No pad bit for " + action) };
    private static string Action(int mask) => mask switch { 0x20 => "ui_accept", 0x40 => "ui_cancel", 0x80 => "field_jump", 0x10 => "battle_medium", 0x1000 => "ui_up", 0x2000 => "ui_right", 0x4000 => "ui_down", 0x8000 => "ui_left", _ => throw new ArgumentException($"No action for pad 0x{mask:x}") };

    private string Press(string button) { _button = button; _hold = Tap - 1; _rest = 3; return button; }

    /// <summary>What the last press did: a ring move (learned), or an attack input the battle took or refused.</summary>
    private void Observe(BattleEncounter encounter)
    {
        var state = encounter.State;
        if (_pressedDirection >= 0) { _ring[(_pressedMenu, _pressedDirection)] = state.Controls.Menu; _pressedDirection = -1; }
        if (_pressedCost != 0)
        {
            if (state.Queue.Requested == _pressedQueue && state.RemainingAp == _pressedAp) _refusedCosts |= 1 << _pressedCost;
            else { _refusedCosts = 0; _planStep++; }
            _pressedCost = 0;
        }
    }

    private void Decide(BattleEncounter encounter)
    {
        var state = encounter.State; var actor = state[state.Cycle.Slot];
        _footEther.Disarm(); _footStatus.Disarm();
        _turn = state.Cycle.Requested; _turnSlot = state.Cycle.Slot; Turns++;
        _targetNavigation.Reset();
        _plan.Clear(); _planStep = 0; _refusedCosts = 0; _planEnds = false; _wantIndex = _wantTarget = -1; _listTries = _targetTries = _goalTries = _moves = 0; _intent = Intent.Attack;
        if ((_listed & (1 << actor.Slot)) == 0)
        {
            // What the Ether list shows this member (once a battle).
            _listed |= 1 << actor.Slot; var list = encounter.Techniques; var shown = new List<string>();
            for (int ability = 0; ability < list.Length; ability++) if (list[ability] is { } t) shown.Add($"{ability}:cost{t.Cost}/desc{t.Descriptor:x}/{(encounter.TechniqueAvailable(ability) ? "usable" : "not")}");
            _log($"ethers slot={actor.Slot} character={actor.Character.Id} learned=0x{(actor.Mounted ? actor.Character.Abilities3 : actor.Character.Abilities1):x4} deathblows=0x{actor.Character.Abilities0:x4} {string.Join(" ", shown)}");
            if (_listed == 1 << actor.Slot)
            {
                var stocked = new List<string>(); var bag = encounter.World.Inventory.Categories.Length > 0 ? encounter.World.Inventory.Categories[0] : [];
                foreach (var stock in bag) if (stock.Item > 0 && stock.Quantity > 0) stocked.Add($"{stock.Item}x{stock.Quantity}/flags{encounter.ItemDefinition(stock.Item).Flags:x}/f{encounter.ItemDefinition(stock.Item).Factor}");
                _log($"item bag {string.Join(" ", stocked)}");
            }
            // What the Deathblow list shows: each learned row's inputs and its Combo cost.
            if (!actor.Mounted && encounter.FootPatterns is { } shownPatterns && encounter.FootDeathblows.Length == 7)
            {
                var rows = new List<string>(); Span<byte> codes = stackalloc byte[FootDeathblowPatterns.Width];
                for (int row = 0; row < 7; row++)
                {
                    if ((actor.Character.Abilities0 & (0x8000 >> row)) == 0) continue;
                    int shownLength = shownPatterns.Inputs(row, codes); var inputs = new List<int>();
                    for (int k = 0; k < shownLength; k++) inputs.Add(Cost(codes[k]));
                    rows.Add($"{row}:[{string.Join(" ", inputs)} 3]/combo{encounter.FootDeathblows[row].ComboCost}/{(encounter.FootDeathblows[row].Installed ? "ok" : "no")}");
                }
                _log($"deathblows slot={actor.Slot} character={actor.Character.Id} ap={actor.Character.ApPerTurn} stock={actor.Character.ApStock} proficiency={RouteFootProficiency.Shown(actor.Character)} {string.Join(" ", rows)}");
            }
            if (actor.Mounted)
            {
                // The Gear's attack table as its menus show it (fuel per record), for the Gear policy's budget.
                var attacks = encounter.GearAttacks; var rows = new List<string>();
                for (int record = 0; record < attacks.Length; record++) if (attacks[record].Installed) rows.Add($"r{record}:fuel{attacks[record].Fuel}{(record >= 3 && (actor.Character.Abilities2 & (0x8000 >> record)) != 0 ? "/learned" : "")}");
                var gear = actor.Character.Gear;
                _log($"gear table slot={actor.Slot} fuel={gear.Fuel}/{gear.MaxFuel} charge57={gear.Attribute57} max_level={actor.MaxAttackLevel} {string.Join(" ", rows)}");
            }
        }
        string who = $"slot={actor.Slot} hp={actor.Hp}/{actor.MaxHp} ep={actor.Character.Ep}/{actor.Character.CombatMaxEp} ap={state.RemainingAp}{(actor.Mounted ? $" fuel={actor.Character.Gear.Fuel}" : "")}";
        // The opponents' remaining HP, so a lost boss shows how close the party came.
        var foes = new List<string>();
        for (int slot = 3; slot < BattleState.SlotCount; slot++) { var foe = state[slot]; if (foe.Filled && foe.MaxHp > 0) foes.Add($"{slot}:{foe.Hp}/{foe.MaxHp}"); }
        if (foes.Count > 0) who += $" foes=[{string.Join(" ", foes)}]";
        // --escape-all: a player walking back to town runs from every battle whose formation leaves Escape enabled
        // (formation flag 80h sets the command-table bit 80h and greys it out, e.g. bosses).
        // A member under the escape share is cured first: refused escapes give the opponents free rounds, and walking
        // the next legs at a few HP loses the party to the next encounter.
        bool escapeAll = (EscapeAll || Grinding && GrindEscape.Contains(CurrentFormation)) && (!actor.Mounted ? (actor.Character.CommandsEnabled & 0x80) == 0 : EscapeAllGear && (actor.CommandTable & 0x80) == 0);
        // The member to heal: the lowest HP share among those under the heal share or under the absolute floor.
        int low = -1; double share = Math.Max(HealShare, EscapeShare), lowest = double.MaxValue;
        for (int slot = 0; slot < 3; slot++)
        {
            var member = state[slot]; if (!member.Filled || member.Hidden || member.Hp <= 0 || member.MaxHp <= 0) continue;
            double s = member.Hp / (double)member.MaxHp;
            // A mounted member's HP is its Gear's (frame HP): the Gear thresholds apply to it.
            double heal = member.Mounted ? GearHealShare : HealShare; int below = member.Mounted ? GearFloor : HealBelow;
            if ((s < Math.Max(heal, EscapeShare) || member.Hp < below) && s < lowest) { lowest = s; low = slot; }
        }
        if (low >= 0) share = lowest;
        // The striker (no cure of its own, and at least twice every other member's best visible offensive turn) keeps
        // striking: its turns heal (or revive, below) only when a member is under the escape share; the others cure at the
        // heal thresholds.
        // A member with a usable HP-restoring Ether is a healer, never the striker.
        bool cures = false;
        { var list = encounter.Techniques; for (int ability = 0; ability < list.Length && !cures; ability++) cures = list[ability] is { } t && encounter.TechniqueAvailable(ability) && HealingEther(t) && encounter.TechniqueRestoresHp(ability); }
        bool striker = !actor.Mounted && !cures && _footEther.Striker(actor.Slot, state);
        if (striker && low >= 0 && share >= EscapeShare) { _log($"turn {who}: striker keeps attacking (slot {low} at {share:0.00}) {_footEther.Totals(actor.Slot)}"); low = -1; share = Math.Max(HealShare, EscapeShare); }
        if (escapeAll && (low < 0 || share >= EscapeShare)) { _intent = Intent.Escape; Escapes++; _log($"turn {who}: escape (escape-all)"); return; }
        // Against a Gear-scale opponent, an on-foot party member whose ring offers Gear (page 0ah) calls its Gear first.
        if (!actor.Mounted && actor.GearCommandHalfword == 0 && (actor.CommandTable & 0x100) == 0 && actor.Character.Gear.Id >= 0 && actor.Character.Gear.Hp > 0)
        {
            bool gearFoe = false;
            for (int slot = 3; slot < BattleState.SlotCount && !gearFoe; slot++)
                gearFoe = state[slot].Filled && state[slot].Hp > 0 && state[slot].Mounted;
            if (gearFoe) { _intent = Intent.CallGear; _log($"turn {who}: call Gear (Gear opponent on screen)"); return; }
        }
        // Grinding fights instead of running, but a fight the party cannot finish (the foes' HP has not fallen for
        // GrindStallTurns of its turns: physical-proof foes with the Ether spent) is left as a player would, by Escape.
        if (Grinding && !actor.Mounted)
        {
            long foeHp = 0; for (int slot = 3; slot < BattleState.SlotCount; slot++) { var foe = state[slot]; if (foe.Filled && foe.MaxHp > 0) foeHp += Math.Max(0, foe.Hp); }
            if (!ReferenceEquals(_stallEncounter, encounter) || foeHp < _stallHp) { _stallEncounter = encounter; _stallHp = foeHp; _stallTurns = 0; }
            else if (++_stallTurns >= GrindStallTurns && (actor.Character.CommandsEnabled & 0x80) == 0) { _intent = Intent.Escape; Escapes++; _log($"turn {who}: escape (grind stall, foes unhurt for {_stallTurns} turns)"); return; }
        }
        if (BossPolicy && !actor.Mounted)
        {
            _focus = _threat.Focus(state); _focusMoves = 0;
            who += $" focus={_focus} threat=[{_threat.Shown(state)}] biggest={_threat.BiggestHit(state)}";
            if (BossEconomy ? BossEconomyRecovery(encounter, actor, who) : BossRecovery(encounter, actor, who)) return;
            low = -1;
        }
        if (low >= 0 && !actor.Mounted)
        {
            // An Ether that restores HP (the Ether list: its target is the party and its record heals) ...
            var techniques = encounter.Techniques;
            for (int ability = 0; ability < techniques.Length && _intent == Intent.Attack; ability++)
                if (techniques[ability] is { } technique && encounter.TechniqueAvailable(ability) && HealingEther(technique) && encounter.TechniqueRestoresHp(ability))
                { _intent = Intent.HealEther; _wantIndex = ability; }
            // ... else an HP item from the Item list.
            if (_intent == Intent.Attack && state.Controls.ItemsEnabled && (actor.Character.CommandsEnabled & 0x10) == 0)
            {
                // The list as the Item command shows it: the item bag's stocked consumables in bag order.
                var bag = encounter.World.Inventory.Categories.Length > 0 ? encounter.World.Inventory.Categories[0] : [];
                for (int slot = 0, index = 0; slot < bag.Length && index < 48; slot++)
                {
                    int item = bag[slot].Item; if (item <= 0 || bag[slot].Quantity <= 0 || item > 48) continue;
                    var definition = encounter.ItemDefinition(item);
                    if (definition.Supported && (definition.Flags & 0x8000) != 0) { _intent = Intent.HealItem; _wantIndex = index; break; }
                    index++;
                }
            }
            // With no direct HP recovery available, replenish an actual party healer's otherwise usable learned HP cure.
            // The Item command consumes the real stock and restores EP; the next turn re-evaluates the ordinary cure.
            if(_intent==Intent.Attack && RouteFootHealingPolicy.TrySelect(encounter,low,out int epItem,out int healer))
            {
                _intent=Intent.HealEpItem;_wantIndex=epItem;_wantTarget=healer;Items++;
                _log($"turn {who}: restore EP to healer slot {healer} with item #{epItem} for HP crisis slot {low}");return;
            }
            if (_intent == Intent.Attack)
            {
                var bag = encounter.World.Inventory.Categories.Length > 0 ? encounter.World.Inventory.Categories[0] : [];
                var shown = new List<string>();
                foreach (var stock in bag) if (stock.Item > 0 && stock.Quantity > 0) shown.Add($"{stock.Item}x{stock.Quantity}/flags{encounter.ItemDefinition(stock.Item).Flags:x}");
                for (int ability = 0; ability < techniques.Length; ability++) if (techniques[ability] is { } t) shown.Add($"ether{ability}:cost{t.Cost}/desc{t.Descriptor:x}/{(encounter.TechniqueAvailable(ability) ? "ok" : "no")}");
                _log($"turn {who}: slot {low} low, no heal on the lists (learned ethers 0x{actor.Character.Abilities1:x4}; {string.Join(" ", shown)})");
            }
            // Nothing heals: the actor runs (the ring's Escape), as a player with no recovery does.
            // Above that share it still fights: an escape is a coin flip (XenogearsCombatRules: roll < 50) and each
            // refused one gives the opponents a free round, so a nearly won battle is better finished.
            if (_intent == Intent.Attack && (escapeAll || actor.Slot == low && share < EscapeShare)) { _intent = Intent.Escape; Escapes++; _log($"turn {who}: escape"); return; }
            if (_intent != Intent.Attack) { _wantTarget = low; _log($"turn {who}: heal slot {low} ({state[low].Hp}/{state[low].MaxHp}) with {(_intent == Intent.HealEther ? "ether" : "item")} #{_wantIndex}"); if (_intent == Intent.HealEther) Ethers++; else Items++; return; }
        }
        // A Gear's turn repairs a Gear under the Gear thresholds before it considers retreat.
        if (actor.Mounted && low >= 0 && state[low].Mounted && TryGearRepair(encounter, actor, low, who)) return;
        // The native Gear ring has its own Escape page. Respect the same retreat threshold when it is
        // enabled; a grey command (formation flag 0x80) retains the normal Gear battle policy.
        if (actor.Mounted && actor.Slot == low && share < EscapeShare && (actor.CommandTable & 0x80) == 0)
        {
            _intent = Intent.Escape; Escapes++; _log($"turn {who}: escape"); return;
        }
        if (actor.Mounted && TryGearEther(encounter, actor, who)) return;
        if (actor.Mounted) { _log($"turn {who}: gear page abilities={actor.Character.Abilities0:x4}/{actor.Character.Abilities1:x4}/{actor.Character.Abilities2:x4}/{actor.Character.Abilities3:x4} level={actor.AttackLevel}/{actor.MaxAttackLevel} latched={state.GearTurnLevel} step={state.GearStep} tier={state.GearTier}"); return; }
        // Living-party recovery and retreat decisions above take priority; revive only an actual KO party body.
        if(!striker && !BossPolicy && RouteFootRevivalPolicy.TrySelect(encounter,out int revival,out int fallen))
        {
            _intent=Intent.ReviveItem;_wantIndex=revival;_wantTarget=fallen;Items++;
            _log($"turn {who}: revive slot {fallen} with item #{revival}");return;
        }
        // A selected enemy's actually presented, completed named nonattacking pose calls for bounded caution.
        // The native foot Defend command is selected with ordinary ring inputs, before committing any attack.
        int aim = BossPolicy && _focus >= 3 ? _focus : state.SelectedTarget;
        if(!state.FormationCommitted && _footGuard.AvoidPhysical(aim))
        { _intent=Intent.Guard;_wantTarget=aim;_log($"turn {who}: defend against visible stance target={_wantTarget}");return; }
        bool physicalOpening=_footGuard.RecoveryOpening(aim);
        // An affordable learned accuracy-down Ether is attempted once per selected enemy, across the party.
        // Only actual completed native casts consume the attempt; no enemy stats or success flags are inspected.
        if (!physicalOpening && (actor.CommandTable & 0x20)==0 && _footStatus.Allowed(aim))
        {
            int reserve=int.MaxValue,best=-1;var techniques=encounter.Techniques;
            for(int ability=0;ability<techniques.Length;ability++)
                if(techniques[ability] is { } t && encounter.TechniqueAvailable(ability) && HealingEther(t) && encounter.TechniqueRestoresHp(ability))reserve=Math.Min(reserve,t.Cost);
            reserve=reserve==int.MaxValue?0:reserve*EtherReserveHeals;
            for(int ability=0;ability<techniques.Length;ability++)
                if(techniques[ability] is { } t && encounter.TechniqueAvailable(ability) && encounter.TechniqueLowersPhysicalAccuracy(ability) &&
                   (t.Descriptor&7)==0 && RouteFootEtherPolicy.OpponentSelectable(t.Descriptor) && RouteFootEtherPolicy.Affordable(actor.Character.Ep,t.Cost,reserve) &&
                   (best<0 || t.Cost<techniques[best]!.Value.Cost))best=ability;
            if(best>=0)
            {
                _intent=Intent.AccuracyEther;_wantIndex=best;_wantTarget=aim;Ethers++;
                _footStatus.Arm(actor,techniques[best]!.Value.Record,_wantTarget);
                _log($"turn {who}: accuracy-down ether #{best} target={_wantTarget} reserve={reserve}");return;
            }
        }
        if(TryCombo(encounter,actor,aim))return;
        Span<int> physicalPlan = stackalloc int[7];
        int bestRow, length;
        if (Grinding)
        {
            // Deathblow practice: the inputs that put the most into the least practised proficiency counters; the rest is banked.
            length = RouteFootProficiency.Plan(state.RemainingAp, actor.Character.Proficiency, encounter.FootPatterns, actor.Character.Abilities0, physicalPlan);
            bestRow = -1; _planEnds = true;
            _log($"turn {who}: practice proficiency={RouteFootProficiency.Shown(actor.Character)} edges={RouteFootProficiency.Known}");
        }
        else if (BossPolicy) (bestRow, length) = PlanBossAttack(encounter, actor, state.RemainingAp, physicalPlan);
        else (bestRow, length) = PlanFootAttack(encounter, actor, state.RemainingAp, physicalPlan);
        _footEther.PreparePhysicalPlan(actor.Slot, actor.Character, actor.Character.Abilities0, state.RemainingAp, physicalPlan[..length]);
        // --no-offensive-ether: every on-foot turn is physical, keeping EP for healing Ethers (a foe that shrugs off Ether).
        // The kind of offensive turn: what the visible totals favour (PreferEther), else the alternation.
        bool alternate = _footEther.EtherTurn(actor.Slot); bool? prefer = _footEther.PreferEther(actor.Slot, actor.Character);
        // Grinding keeps every other physical turn for Deathblow practice, whatever the totals favour.
        bool etherTurn = Grinding ? alternate : BossPolicy ? prefer == true : prefer ?? alternate;
        if (BossPolicy && BossEconomy && !BossOldEther)
        {
            if (!NoOffensiveEther && !physicalOpening && (actor.CommandTable & 0x20) == 0 && TryBossEther(encounter, actor, aim, who)) return;
            etherTurn = false;
        }
        if (!NoOffensiveEther && !physicalOpening && etherTurn && (actor.CommandTable & 0x20) == 0)
        {
            // Opponents still standing (the visible enemy bodies): with two or more an affordable Ether that strikes
            // the whole group (descriptor low bits) is cast before a single-target one.
            int standing = 0;
            for (int slot = 3; slot < BattleState.SlotCount; slot++) { var foe = state[slot]; if (foe.Filled && !foe.Hidden && foe.Hp > 0) standing++; }
            int reserve = 0, cheapest = int.MaxValue;
            var techniques = encounter.Techniques;
            for (int ability = 0; ability < techniques.Length; ability++)
                if (techniques[ability] is { } healing && encounter.TechniqueAvailable(ability) && HealingEther(healing) && encounter.TechniqueRestoresHp(ability)) cheapest = Math.Min(cheapest, healing.Cost);
            if (cheapest != int.MaxValue) reserve = cheapest * EtherReserveHeals;
            int best = -1;
            for (int ability = 0; ability < techniques.Length; ability++)
                if (techniques[ability] is { } damage && encounter.TechniqueAvailable(ability) &&
                    RouteFootEtherPolicy.OpponentSelectable(damage.Descriptor) && encounter.TechniqueDealsEtherDamage(ability) &&
                    RouteFootEtherPolicy.Affordable(actor.Character.Ep, damage.Cost, reserve) && _footEther.Allowed(actor.Slot, ability) &&
                    (best < 0 || Better(damage, techniques[best]!.Value, standing))) best = ability;
            if (best >= 0 && ((techniques[best]!.Value.Descriptor & 7) != 0 || prefer == true || _footEther.TryOffense(actor.Slot, aim, best)))
            {
                _intent = Intent.OffensiveEther; _wantIndex = best; Ethers++; if (BossPolicy) _wantTarget = aim;
                _footEther.Arm(actor.Slot, best, techniques[best]!.Value.Record);
                _log($"turn {who}: offensive ether #{best} reserve={reserve} standing={standing} {_footEther.Totals(actor.Slot)}"); return;
            }
        }
        if(physicalOpening)_log($"turn {who}: physical recovery opening target={aim}");
        if(prefer==false)_log($"turn {who}: physical totals favoured {_footEther.Totals(actor.Slot)}");
        foreach (int cost in physicalPlan[..length]) _plan.Add(cost);
        if (bestRow >= 0) Deathblows++;
        _log($"turn {who}: attack {(bestRow >= 0 ? $"deathblow row {bestRow} " : "")}inputs {string.Join(" ", _plan)}");
    }

    /// <summary>
    /// Gear repair as a player chooses it from the Gear ring: a learned Ether the pilot can pay for whose Gear record restores
    /// Gear HP (the Ether list, page 13h), cheapest first; else the listed Special Option 0, Fix Frame HP (page 18h), when the
    /// tank holds its displayed fuel (plus --gear-repair-fuel-reserve). Only own-party Gears under the Gear thresholds.
    /// </summary>
    private bool TryGearRepair(BattleEncounter encounter, BattleParticipant actor, int low, string who)
    {
        var state = encounter.State; var target = state[low];
        if (_gearFeedback.HoldForSelfDrain && target.Hp > Math.Max(_gearFeedback.MaxPartyHit + 1000, 5000)) return false;
        double share = target.Hp / (double)target.MaxHp;
        if (!(share < GearHealShare || target.Hp < GearFloor)) return false;
        if ((actor.CommandTable & 0x20) == 0)
        {
            var techniques = encounter.Techniques; int best = -1;
            for (int ability = 0; ability < techniques.Length; ability++)
                if (techniques[ability] is { } t && encounter.TechniqueAvailable(ability) && HealingEther(t) && encounter.TechniqueRepairsGear(ability) &&
                    ((t.Descriptor & 0x4000) == 0 || low == actor.Slot) && (best < 0 || t.Cost < techniques[best]!.Value.Cost)) best = ability;
            if (best >= 0)
            {
                _intent = Intent.HealEther; _wantIndex = best; _wantTarget = low; Ethers++; GearRepairs++;
                _log($"turn {who}: repair Gear slot {low} ({target.Hp}/{target.MaxHp}) with Gear ether #{best} cost={techniques[best]!.Value.Cost}");
                return true;
            }
        }
        var options = encounter.SpecialOptions; var attacks = encounter.GearAttacks;
        int fuelReserve = Math.Max(GearRepairFuelReserve, attacks.Length > 2 ? GearRepairAttacks * attacks[2].Fuel : 0);
        // With --gear-repair-danger a Fix Frame HP whose shown recovery stays under one enemy hit is not repeated: the turn
        // buys less than the next hit takes, so the Gear keeps attacking instead.
        int repaired = _gearFeedback.SelfRepair(low);
        if (GearRepairDanger > 0 && low == actor.Slot && repaired > 0 && repaired < _gearFeedback.MaxPartyHit)
        {
            _log($"turn {who}: Fix Frame HP showed {repaired} < enemy hit {_gearFeedback.MaxPartyHit}: keep attacking");
            return false;
        }
        if (!options.IsEmpty && options[0] is { Installed: true } repair && encounter.SpecialOptionListed(0) &&
            actor.Character.Gear.Fuel >= repair.Cost + fuelReserve && (repair.Descriptor & 0x1000) == 0 && ((repair.Descriptor & 0x4000) == 0 || low == actor.Slot))
        {
            _intent = Intent.FrameRepair; _wantIndex = 0; _wantTarget = low; GearRepairs++;
            _log($"turn {who}: repair Gear slot {low} ({target.Hp}/{target.MaxHp}) with Fix Frame HP fuel={repair.Cost}");
            return true;
        }
        if (low != actor.Slot && TryGearRepair(encounter, actor, actor.Slot, who)) return true;
        var shown = new List<string>();
        var list = encounter.Techniques;
        for (int ability = 0; ability < list.Length; ability++) if (list[ability] is { } t) shown.Add($"ether{ability}:cost{t.Cost}/desc{t.Descriptor:x}/{(encounter.TechniqueAvailable(ability) ? "ok" : "no")}/{(encounter.TechniqueRepairsGear(ability) ? "repair" : "-")}");
        for (int option = 0; option < options.Length; option++) if (options[option] is { } o) shown.Add($"option{option}:fuel{o.Cost}/{(encounter.SpecialOptionListed(option) ? "listed" : "not")}/{(o.Installed ? "installed" : "unconverted")}");
        shown.Add($"fuel{actor.Character.Gear.Fuel}/reserve{fuelReserve}");
        _log($"turn {who}: Gear slot {low} low ({target.Hp}/{target.MaxHp}), no Gear repair on the ring ({string.Join(" ", shown)})");
        return false;
    }

    private static (int Row,int Length) PlanFootAttack(BattleEncounter encounter, BattleParticipant actor, int ap, Span<int> plan)
    {
        // The strongest learned Deathblow the AP allows: its inputs, then the 3-AP input with at least 3 AP left.
        int bestCost = -1, bestRow = -1, count = 0; Span<byte> codes = stackalloc byte[FootDeathblowPatterns.Width];
        if (encounter.FootPatterns is { } patterns)
            for (int row = 0; row < 7; row++)
            {
                if ((actor.Character.Abilities0 & (0x8000 >> row)) == 0 || !encounter.FootDeathblowInstalled(actor.Slot, row)) continue;
                int length = patterns.Inputs(row, codes), cost = 0;
                for (int k = 0; k < length; k++) cost += Cost(codes[k]);
                if (length > 0 && cost + 3 <= ap && cost > bestCost) { bestCost = cost; bestRow = row; }
            }
        if (bestRow >= 0)
        {
            int length = encounter.FootPatterns!.Inputs(bestRow, codes);
            for (int k = 0; k < length; k++) plan[count++] = Cost(codes[k]);
            plan[count++] = 3;
        }
        else
        {
            // A combo spending the AP: 1- and 2-AP inputs first, then the 3-AP input when 3 are left.
            int left = ap;
            while (left > 3) { int c = left - 3 >= 2 ? 2 : 1; plan[count++] = c; left -= c; }
            if (left == 3) plan[count++] = 3; else if (left > 0) plan[count++] = left;
        }
        return (bestRow,count);
    }

    /// <summary>The offensive Ether to cast: against two or more standing opponents a group one first; then the cheaper.</summary>
    private static bool Better(BattleTechnique candidate, BattleTechnique best, int standing)
    {
        bool group = (candidate.Descriptor & 7) != 0, bestGroup = (best.Descriptor & 7) != 0;
        if (standing >= 2 && group != bestGroup) return group;
        if (standing < 2 && group != bestGroup) return !group;
        return candidate.Cost < best.Cost;
    }

    private static int Cost(byte code) => code switch { 2 => 1, 3 => 2, _ => 3 };

    /// <summary>An Ether whose target is the party (not the opponents, not revival): the HP-restoring ones the list shows.</summary>
    private static bool HealingEther(BattleTechnique technique) => (technique.Descriptor & 0x9000) == 0;

    private string? AttackInput(BattleEncounter encounter)
    {
        var state = encounter.State; int ap = state.RemainingAp;
        if (FocusInput(encounter) is { } aimed) return aimed;
        if (_planEnds && _planStep >= _plan.Count && ap > 0)
        {
            // The planned inputs are in: the rest of the AP is banked for a Combo (cross ends the input).
            if (state.FormationCommitted) { Ends++; return Press("ui_cancel"); }
            _planEnds = false;
        }
        int want = _planStep < _plan.Count ? _plan[_planStep] : 3;
        if (want > ap) want = ap;
        // A refused input: the next smaller one; none left, the combo ends (cross).
        while (want > 0 && (_refusedCosts & (1 << want)) != 0) want--;
        if (want <= 0 || ap <= 0)
        {
            if (ap > 0 && state.RemainingAp != state[state.Cycle.Slot].Character.ApPerTurn) { Ends++; _refusedCosts = 0; return Press("ui_cancel"); }
            _refusedCosts = 0; return null;
        }
        _pressedCost = want; _pressedQueue = state.Queue.Requested; _pressedAp = ap; _pressedChain = state.Chain; _edgeSeen = false; Attacks++;
        return Press(want == 3 ? "ui_accept" : want == 2 ? "battle_medium" : "field_jump");
    }

    private string TargetInput(int current,int wanted,int mask)
    {
        int direction=_targetNavigation.Next(current,wanted,mask);
        if(direction>=0)return Press(Ring[direction]);
        _log($"target {wanted} not reachable from cursor {current}: cancel selection");
        _intent=Intent.Attack;return Press("ui_cancel");
    }

    /// <summary>The first direction of a known way from one ring command to another, else an untried direction here.</summary>
    private int Route(int from, int to)
    {
        var first = new Dictionary<int, int> { [from] = -1 }; var queue = new Queue<int>(); queue.Enqueue(from);
        while (queue.Count > 0)
        {
            int menu = queue.Dequeue();
            for (int direction = 0; direction < 4; direction++)
                if (_ring.TryGetValue((menu, direction), out int next) && !first.ContainsKey(next))
                {
                    first[next] = menu == from ? direction : first[menu];
                    if (next == to) return first[next];
                    queue.Enqueue(next);
                }
        }
        // Unknown: try a direction not pressed yet from a command already reached (here first).
        for (int direction = 0; direction < 4; direction++) if (!_ring.ContainsKey((from, direction))) return direction;
        foreach (var (menu, way) in first)
            for (int direction = 0; direction < 4; direction++) if (!_ring.ContainsKey((menu, direction)) && menu != from) return way;
        return -1;
    }
}
