// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Xeno.Combat;

namespace Xeno.Tests;

/// <summary>
/// --boss-policy: the on-foot play a player uses against a boss pair that out-damages the party's healing.
/// - Focus fire (<see cref="RouteFootThreat"/>): every physical turn, Combo and single-target Ether goes to the standing
///   opponent that has done the most damage (kills counting the felled member's whole HP) per HP it has left; before any
///   hit, the one with the least HP left. The attack page's target cursor is moved there before the first input
///   (retail 800819e0 locks it after the first input).
/// - Recovery only when needed: a fallen member is revived first with an owned revival item (the Item list: a revived member
///   at 30% often falls again to the next group hit, but keeping three bodies spreads the opponents' hits and kills and
///   won more rehearsals than reviving only members that could outlast it); then the
///   living member with the least HP is healed only when its HP is below the biggest single hit a standing opponent has
///   drawn so far (an instant kill does not count: no HP outlasts it). Before any hit the ordinary share rule applies.
///   The heal is a learned healing Ether whose last cast (this battle) restored enough, or one not yet seen, else the
///   smallest HP item (Item list, recovery 50 x factor, 8009ab..: XenogearsCombatRules.Items) that lifts the member over
///   that hit, else the biggest one.
/// - Offence: the strongest affordable Deathblow / Combo (the AP plan below); an offensive Ether only when this member's
///   visible totals favour it (no alternation).
/// </summary>
public sealed partial class RouteBattlePlayer
{
    public static bool BossPolicy;
    /// <summary>--boss-support[=N] (with --boss-policy): support consumables on the top N strikers (<see cref="BossSupport"/>).</summary>
    public static int BossSupportMembers;
    private readonly RouteFootThreat _threat = new();
    private int _focus = -1, _focusMoves;

    /// <summary>The boss policy's recovery for an on-foot turn: true when it chose a revive or a heal.</summary>
    private bool BossRecovery(BattleEncounter encounter, BattleParticipant actor, string who)
    {
        var state = encounter.State;
        // A turn that has shown enough to fell the focus does that first: its hits and kills stop with it.
        long best = _footEther.BestTurn(actor.Slot, state);
        if (_focus >= 3 && best > 0 && best >= state[_focus].Hp)
        { _log($"turn {who}: finish focus {_focus} ({state[_focus].Hp} HP, best turn {best}) before recovery (boss)"); return false; }
        // The striker (BestTurn twice every other member's) keeps striking unless a member is under half the biggest hit.
        bool striker = _footEther.Striker(actor.Slot, state);
        int standing = 0;
        for (int slot = 0; slot < 3; slot++) if (state[slot] is { Filled: true, Hidden: false } m && m.Hp > 0) standing++;
        if ((!striker || standing <= 1) && RouteFootRevivalPolicy.TrySelect(encounter, out int revival, out int fallen))
        {
            _intent = Intent.ReviveItem; _wantIndex = revival; _wantTarget = fallen; Items++;
            _log($"turn {who}: revive slot {fallen} with item #{revival} (boss)"); return true;
        }
        int threshold = _threat.BiggestHit(state), low = -1;
        for (int slot = 0; slot < 3; slot++)
        {
            var member = state[slot]; if (!member.Filled || member.Hidden || member.Hp <= 0 || member.MaxHp <= 0 || member.Mounted) continue;
            bool needs = threshold > 0 ? member.Hp <= (striker ? threshold / 2 : threshold) && member.Hp < member.MaxHp : member.Hp / (double)member.MaxHp < Math.Max(HealShare, EscapeShare) || member.Hp < HealBelow;
            if (needs && (low < 0 || member.Hp < state[low].Hp)) low = slot;
        }
        if (low < 0) return BossSupport(encounter, actor, who);
        var patient = state[low];
        long need = Math.Min(patient.MaxHp - patient.Hp, Math.Max(1, (threshold > 0 ? threshold : (long)(patient.MaxHp * HealShare)) - patient.Hp + 1));
        // A healing Ether that reaches the patient: the cheapest one seen to restore enough, else one not seen yet.
        var techniques = encounter.Techniques; int known = -1, unseen = -1;
        if ((actor.CommandTable & 0x20) == 0)
            for (int ability = 0; ability < techniques.Length; ability++)
            {
                if (techniques[ability] is not { } t || !encounter.TechniqueAvailable(ability) || !HealingEther(t) || !encounter.TechniqueRestoresHp(ability)) continue;
                if ((t.Descriptor & 0x4000) != 0 && low != actor.Slot) continue;
                int cure = _threat.Cure(actor.Character.Id, ability);
                if (cure >= need) { if (known < 0 || t.Cost < techniques[known]!.Value.Cost) known = ability; }
                else if (cure == 0 && (unseen < 0 || t.Cost > techniques[unseen]!.Value.Cost)) unseen = ability;
            }
        int ether = known >= 0 ? known : unseen;
        // The HP items the Item list shows (stocked consumables in bag order).
        int item = -1; long itemHeal = 0;
        Span<int> itemIndexes = stackalloc int[48]; Span<long> itemHeals = stackalloc long[48];
        int healingItems = CollectHealingItems(encounter, actor, itemIndexes, itemHeals);
        for (int i = 0; i < healingItems; i++)
        {
            long heal = itemHeals[i];
            bool better = item < 0 || (heal >= need ? itemHeal < need || heal < itemHeal : itemHeal < need && heal > itemHeal);
            if (better) { item = itemIndexes[i]; itemHeal = heal; }
        }
        if (ether >= 0 && (known >= 0 || item < 0 || itemHeal < need))
        {
            _intent = Intent.HealEther; _wantIndex = ether; _wantTarget = low; Ethers++; _threat.ArmCure(actor.Character.Id, ether);
            _log($"turn {who}: heal slot {low} ({patient.Hp}/{patient.MaxHp}) under biggest hit {threshold} with ether #{ether} (seen {_threat.Cure(actor.Character.Id, ether)}) (boss)"); return true;
        }
        if (item >= 0)
        {
            _intent = Intent.HealItem; _wantIndex = item; _wantTarget = low; Items++;
            _log($"turn {who}: heal slot {low} ({patient.Hp}/{patient.MaxHp}) under biggest hit {threshold} with item #{item} (+{itemHeal}) (boss)"); return true;
        }
        _log($"turn {who}: slot {low} under biggest hit {threshold}, nothing to heal with (boss)");
        return false;
    }

    /// <summary>
    /// --boss-support[=N]: with nobody to revive or heal, an owned support consumable from the Item list goes to the party's
    /// strikers: the Speed Star (record flags 800h, status mask 8000h: XenogearsCombatRules.Items puts it in +84, and
    /// TickReadiness then steps that member's readiness by 2 instead of 1). The living members are ranked by their best
    /// visible turn (before any has shown: learned Deathblows, then attack); the first of the top N (default 1) that does not
    /// carry the status receives it. The best striker gives one to itself only when no other member is standing to do it.
    /// The status clears on a fall (revival clears +84) and when its duration runs out; it is renewed then.
    /// </summary>
    private bool BossSupport(BattleEncounter encounter, BattleParticipant actor, string who)
    {
        var state = encounter.State;
        if (BossSupportMembers <= 0 || !state.Controls.ItemsEnabled || (actor.CommandTable & 0x10) != 0) return false;
        Span<int> ranked = stackalloc int[3]; int count = 0;
        long Rank(int slot) => _footEther.BestTurn(slot, state) is var turn && turn > 0 ? 1_000_000 + turn
            : System.Numerics.BitOperations.PopCount((uint)(state[slot].Character.Abilities0 & 0xffff)) * 256 + state[slot].Character.CombatAttack;
        for (int slot = 0; slot < 3; slot++)
        {
            var member = state[slot]; if (!member.Filled || member.Hidden || member.Hp <= 0 || member.Mounted) continue;
            int at = count++; while (at > 0 && Rank(ranked[at - 1]) < Rank(slot)) { ranked[at] = ranked[at - 1]; at--; }
            ranked[at] = slot;
        }
        int target = -1;
        for (int k = 0; k < Math.Min(count, BossSupportMembers) && target < 0; k++)
            if (((state[ranked[k]].Character.Status84 | state[ranked[k]].Character.Status86) & 0x8000) == 0) target = ranked[k];
        if (target < 0) return false;
        // The best striker does not spend a turn on itself while another member stands to hand it the item.
        if (target == ranked[0] && target == actor.Slot && count > 1) return false;
        var bag = encounter.World.Inventory.Categories.Length > 0 ? encounter.World.Inventory.Categories[0] : [];
        for (int slot = 0, index = 0; slot < bag.Length && index < 48; slot++)
        {
            int id = bag[slot].Item; if (id <= 0 || bag[slot].Quantity <= 0 || id > 48) continue;
            var definition = encounter.ItemDefinition(id);
            if (definition.Supported && (definition.Flags & 0xc100) == 0 && (definition.Flags & 0x800) != 0 && definition.StatusMask == 0x8000 && (definition.Descriptor & 0x9000) == 0)
            {
                _intent = Intent.HealItem; _wantIndex = index; _wantTarget = target; Items++;
                _log($"turn {who}: support item #{index} (item {id}, speed) on slot {target} (rank {Rank(target)}) (boss)"); return true;
            }
            index++;
        }
        return false;
    }

    /// <summary>
    /// The boss turn's physical plan: the learned Deathblow with the most input AP the turn can pay (its inputs, then X with
    /// at least 3 AP left), the later row on equal cost (the Deathblow list grows stronger down the list: e.g. Emeralda's
    /// row 6 "X X" records 13 against row 3 "1 1 1 X" record 10 at the same 6 AP). Whatever AP the Deathblow leaves is banked
    /// (the plan ends the input) for a Combo: Combo rows cost exactly their input AP (record +17h), so banking on purpose
    /// only trades the inputs' own hits away; the leftovers are spent by <see cref="TryCombo"/> once two rows fit.
    /// With no Deathblow the ordinary AP-spending combo.
    /// </summary>
    private (int Row, int Length) PlanBossAttack(BattleEncounter encounter, BattleParticipant actor, int ap, Span<int> plan)
    {
        int bestCost = -1, bestRow = -1, count = 0; Span<byte> codes = stackalloc byte[FootDeathblowPatterns.Width];
        if (encounter.FootPatterns is { } patterns)
            for (int row = 0; row < 7; row++)
            {
                if ((actor.Character.Abilities0 & (0x8000 >> row)) == 0 || !encounter.FootDeathblowInstalled(actor.Slot, row)) continue;
                int length = patterns.Inputs(row, codes), cost = 0;
                for (int k = 0; k < length; k++) cost += Cost(codes[k]);
                if (length > 0 && cost + 3 <= ap && cost >= bestCost) { bestCost = cost; bestRow = row; }
            }
        if (bestRow < 0) return PlanFootAttack(encounter, actor, ap, plan);
        int inputs = encounter.FootPatterns!.Inputs(bestRow, codes);
        for (int k = 0; k < inputs; k++) plan[count++] = Cost(codes[k]);
        plan[count++] = 3; _planEnds = true;
        return (bestRow, count);
    }

    /// <summary>The attack page's target cursor toward the focus before the first input (null: on it, or not reachable).</summary>
    private string? FocusInput(BattleEncounter encounter)
    {
        var state = encounter.State;
        if (!BossPolicy || _focus < 3 || state.FormationCommitted || state.SelectedTarget == _focus || _focusMoves > 16) return null;
        if (state[_focus] is not { Filled: true, Hidden: false } foe || foe.Hp <= 0) return null;
        int mask = 0;
        for (int slot = 3; slot < BattleState.SlotCount; slot++) if (state[slot] is { Filled: true, Hidden: false } f && f.Hp > 0 && encounter.IsPlayerTarget(slot)) mask |= 1 << slot;
        int direction = _targetNavigation.Next(state.SelectedTarget, _focus, mask);
        if (direction < 0) { _focusMoves = int.MaxValue; _log($"focus {_focus} not reachable from target {state.SelectedTarget}: attack it"); return null; }
        _focusMoves++; return Press(Ring[direction]);
    }
}
