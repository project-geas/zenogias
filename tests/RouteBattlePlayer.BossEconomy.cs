// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Xeno.Combat;

namespace Xeno.Tests;

/// <summary>
/// The boss policy's turn economy (--boss-policy): every on-foot turn is either damage or recovery, and recovery only pays
/// when the HP or body it buys outlasts what the opponents have shown they hit for. Only what a player sees is used: the
/// numbers drawn on the party and the opponents this battle (RouteFootThreat, RouteFootEtherPolicy), the HP/EP bars, and
/// the Item and Ether lists with their shown recovery (Item list text: HP items 50 x factor, EP items 10 x factor, a revival
/// item factor x 10% of max HP).
/// - Heal threshold: <see cref="RouteFootThreat.Danger"/> (one opponent's biggest single hit plus the others' group hits).
/// - A member whose max HP does not outlast the biggest single hit is not healed (no HP saves it), and a heal that cannot
///   lift the patient over the threshold is not spent while it stays under it.
/// - Two or more members under the threshold: a party-wide healing Ether first.
/// - Revival goes to the fallen member with the best shown turn, and is skipped when the revived HP would fall to the next
///   group hit, when the member could not outlast one single hit at full HP, or when the living members' best turns finish
///   the standing opponents within <see cref="BossReviveFinish"/> rounds. Alone, the last member always revives.
/// - EP items feed the main caster when the extra Ether damage they buy beats the giver's own best turn.
/// - Offensive Ether: the strongest seen this battle (whole-cast total), tried against the member's physical turn; unseen
///   Ethers are tried (up to <see cref="BossEtherExplore"/>) until one beats the physical turn.
/// </summary>
public sealed partial class RouteBattlePlayer
{
    /// <summary>--boss-economy=0 restores the earlier boss recovery (revive-first, single biggest hit threshold).</summary>
    public static bool BossEconomy = true;
    /// <summary>--boss-danger=0|1|2: heal threshold = the biggest single hit (0), <see cref="RouteFootThreat.Danger"/> (1), or
    /// max(single, group sum) (2).</summary>
    public static int BossDanger = 0;
    /// <summary>--boss-revive-finish=R: no revival while the living members' best turns finish the opponents in R rounds.</summary>
    public static double BossReviveFinish = 2;
    /// <summary>--boss-revive-gate=0|1: 1 skips a revival whose revived HP falls to the standing group hits.</summary>
    public static int BossReviveGate = 0;
    /// <summary>--boss-heal-min=F: a heal smaller than F x the biggest single hit is not spent (0 = any).</summary>
    public static double BossHealMin = 0;
    /// <summary>--boss-futile=0: heal members whose max HP does not outlast the biggest single hit, and heals that stay under it.</summary>
    public static bool BossFutile = true;
    /// <summary>--boss-heal-cap=F: a member above F x its max HP is not healed whatever the threshold (1 = off).</summary>
    public static double BossHealCap = 1;
    /// <summary>--boss-old-ether: the earlier offensive Ether choice (visible totals) instead of <see cref="TryBossEther"/>.</summary>
    public static bool BossOldEther;
    /// <summary>--boss-ether-explore-below=F: another unseen Ether is tried only while the best seen is under F x the physical turn.</summary>
    public static double BossEtherExploreBelow = 0.5;
    /// <summary>--boss-heal-first: heal living members before reviving.</summary>
    public static bool BossHealFirst;
    /// <summary>--boss-ether-explore=N: unseen offensive Ethers a member tries per battle before keeping the best seen.</summary>
    public static int BossEtherExplore = 3;
    /// <summary>--boss-ep-feed=0|1: EP items for the main caster.</summary>
    public static bool BossEpFeed = true;
    /// <summary>--boss-ether-dear: unseen offensive Ethers are tried dearest first (default: cheapest first).</summary>
    public static bool BossEtherDear;
    private readonly int[] _etherTries = new int[3];
    private BattleEncounter? _economyEncounter;

    private void EconomyReset(BattleEncounter encounter)
    {
        if (ReferenceEquals(_economyEncounter, encounter)) return;
        _economyEncounter = encounter; Array.Clear(_etherTries);
    }

    private static ReadOnlySpan<ItemStack> Bag(BattleEncounter encounter) => encounter.World.Inventory.Categories.Length > 0 ? encounter.World.Inventory.Categories[0] : [];

    private static bool Living(BattleState state, int slot) => state[slot] is { Filled: true, Hidden: false } m && m.Hp > 0;

    /// <summary>The boss economy's recovery turn: true when it chose a revive, a heal, an EP item or a support item.</summary>
    private bool BossEconomyRecovery(BattleEncounter encounter, BattleParticipant actor, string who)
    {
        EconomyReset(encounter);
        var state = encounter.State;
        long best = _footEther.BestTurn(actor.Slot, state);
        if (_focus >= 3 && best > 0 && best >= state[_focus].Hp)
        { _log($"turn {who}: finish focus {_focus} ({state[_focus].Hp} HP, best turn {best}) before recovery (boss)"); return false; }
        bool striker = _footEther.Striker(actor.Slot, state);
        int standing = 0;
        for (int slot = 0; slot < 3; slot++) if (Living(state, slot)) standing++;
        if (!BossHealFirst && TryBossRevive(encounter, actor, who, striker, standing)) return true;
        if (TryBossHeal(encounter, actor, who, striker)) return true;
        if (BossHealFirst && TryBossRevive(encounter, actor, who, striker, standing)) return true;
        if (BossEpFeed && TryBossEpFeed(encounter, actor, who)) return true;
        return BossSupport(encounter, actor, who);
    }

    private int HealThreshold(BattleState state) => BossDanger switch
    {
        1 => _threat.Danger(state),
        2 => Math.Max(_threat.BiggestHit(state), _threat.GroupSum(state)),
        _ => _threat.BiggestHit(state),
    };

    private bool TryBossRevive(BattleEncounter encounter, BattleParticipant actor, string who, bool striker, int standing)
    {
        var state = encounter.State;
        if (striker && standing > 1) return false;
        if (!state.Controls.ItemsEnabled || (actor.CommandTable & 0x10) != 0 || actor.Mounted) return false;
        // The fallen member worth a body most: one whose max HP survives the standing group hits first, then the best turn shown (then max HP).
        int groupThreat = _threat.GroupSum(state);
        int fallen = -1; long fallenBest = -2; bool fallenSurvives = false;
        for (int slot = 0; slot < 3; slot++)
        {
            if (!RouteFootRevivalPolicy.DeadTarget(state, slot)) continue;
            bool survives = groupThreat == 0 || state[slot].MaxHp > groupThreat;
            long turn = _footEther.BestTurn(slot, state);
            if (fallen < 0 || survives != fallenSurvives && survives || survives == fallenSurvives && (turn > fallenBest || turn == fallenBest && state[slot].MaxHp > state[fallen].MaxHp))
            { fallen = slot; fallenBest = turn; fallenSurvives = survives; }
        }
        if (fallen < 0) return false;
        var bag = Bag(encounter); int item = -1; long revived = 0;
        for (int slot = 0, index = 0; slot < bag.Length && index < 48; slot++)
        {
            var stock = bag[slot]; if (stock.Item <= 0 || stock.Item > 48 || stock.Quantity <= 0) continue;
            var definition = encounter.ItemDefinition(stock.Item);
            if (RouteFootRevivalPolicy.Supported(definition, state[fallen].MaxHp))
            {
                long hp = unchecked((ushort)(unchecked((int)state[fallen].MaxHp * definition.Factor) / 10));
                // The smallest revival that does the job: a full-HP revival is kept while a partial one is stocked.
                if (item < 0 || hp < revived) { item = index; revived = hp; }
            }
            index++;
        }
        if (item < 0) return false;
        if (standing > 1)
        {
            int single = _threat.BiggestHit(state), group = _threat.GroupSum(state);
            if (BossReviveGate >= 1 && group > 0 && revived <= group)
            { _log($"turn {who}: skip revive slot {fallen}: revived {revived} HP falls to group hits {group} (boss)"); return false; }
            if (BossReviveGate >= 1 && single > 0 && state[fallen].MaxHp <= single)
            { _log($"turn {who}: skip revive slot {fallen}: max HP {state[fallen].MaxHp} under single hit {single} (boss)"); return false; }
            if (BossReviveFinish > 0)
            {
                long living = 0, foes = 0;
                for (int slot = 0; slot < 3; slot++) if (Living(state, slot)) living += Math.Max(0, _footEther.BestTurn(slot, state));
                for (int slot = 3; slot < BattleState.SlotCount; slot++) if (state[slot] is { Filled: true, Hidden: false } f && f.Hp > 0 && f.MaxHp > 0) foes += f.Hp;
                if (living > 0 && living * BossReviveFinish >= foes)
                { _log($"turn {who}: skip revive slot {fallen}: living turns {living} x{BossReviveFinish} finish {foes} HP (boss)"); return false; }
            }
        }
        _intent = Intent.ReviveItem; _wantIndex = item; _wantTarget = fallen; Items++;
        _log($"turn {who}: revive slot {fallen} (best turn {fallenBest}) with item #{item} (+{revived}) (boss)"); return true;
    }

    private bool TryBossHeal(BattleEncounter encounter, BattleParticipant actor, string who, bool striker)
    {
        var state = encounter.State;
        int single = _threat.BiggestHit(state), threshold = HealThreshold(state);
        // The HP items the Item list shows (stocked consumables in bag order): index and shown recovery.
        int[] itemIndex = new int[48]; long[] itemHeal = new long[48];
        int items = CollectHealingItems(encounter, actor, itemIndex, itemHeal);
        var techniques = encounter.Techniques.ToArray(); bool etherOk = (actor.CommandTable & 0x20) == 0;
        // The best recovery the actor can give one patient: an Ether seen to restore N (unseen: assumed to clear the need), an item.
        long BestFor(int patient, long need, out int ether, out int item, out long amount)
        {
            ether = item = -1; amount = 0; int known = -1, unseen = -1;
            if (etherOk)
                for (int ability = 0; ability < techniques.Length; ability++)
                {
                    if (techniques[ability] is not { } t || !encounter.TechniqueAvailable(ability) || !HealingEther(t) || !encounter.TechniqueRestoresHp(ability)) continue;
                    if ((t.Descriptor & 0x4000) != 0 && patient != actor.Slot) continue;
                    int cure = _threat.Cure(actor.Character.Id, ability);
                    if (cure >= need) { if (known < 0 || t.Cost < techniques[known]!.Value.Cost) known = ability; }
                    else if (cure == 0 && (unseen < 0 || t.Cost > techniques[unseen]!.Value.Cost)) unseen = ability;
                    else if (cure > 0 && known < 0 && (ether < 0 || cure > amount)) { ether = ability; amount = cure; }
                }
            if (known >= 0) { ether = known; amount = _threat.Cure(actor.Character.Id, known); }
            else if (unseen >= 0) { ether = unseen; amount = need; }
            long itemAmount = 0;
            for (int k = 0; k < items; k++)
            {
                long heal = itemHeal[k];
                bool better = item < 0 || (heal >= need ? itemAmount < need || heal < itemAmount : itemAmount < need && heal > itemAmount);
                if (better) { item = itemIndex[k]; itemAmount = heal; }
            }
            // An item clears what a known Ether does not (and is preferred over gambling on an unseen Ether when the item heals substantially).
            if (item >= 0 && (ether < 0 || amount < need && itemAmount > amount || known < 0 && itemAmount >= Math.Min(need, 300))) { ether = -1; amount = itemAmount; }
            else item = -1;
            return amount;
        }
        int groupHit = _threat.GroupSum(state);
        int low = -1, needy = 0; long lowNeed = 0;
        for (int slot = 0; slot < 3; slot++)
        {
            var member = state[slot]; if (!member.Filled || member.Hidden || member.Hp <= 0 || member.MaxHp <= 0 || member.Mounted) continue;
            // When single exceeds MaxHp (instant kill) and BossFutile is off, heal to survive the group hit (if MaxHp > groupHit)
            // rather than topping off members whose MaxHp cannot survive it anyway.
            int effectiveThreshold = !BossFutile && single > member.MaxHp
                ? (groupHit > 0 && member.MaxHp > groupHit ? groupHit : Math.Max((int)(member.MaxHp * HealShare), HealBelow))
                : threshold;
            bool needs = effectiveThreshold > 0 ? member.Hp <= (striker ? effectiveThreshold / 2 : effectiveThreshold) && member.Hp < member.MaxHp && member.Hp <= BossHealCap * member.MaxHp
                : member.Hp / (double)member.MaxHp < Math.Max(HealShare, EscapeShare) || member.Hp < HealBelow;
            if (!needs) continue;
            // No HP outlasts a single hit bigger than the member's max HP: its heals only feed the next hit.
            if (BossFutile && single > 0 && member.MaxHp <= single) continue;
            long need = Math.Min(member.MaxHp - member.Hp, Math.Max(1, (effectiveThreshold > 0 ? effectiveThreshold : (long)(member.MaxHp * HealShare)) - member.Hp + 1));
            needy++;
            if (low < 0 || member.Hp < state[low].Hp) { low = slot; lowNeed = need; }
        }
        if (low < 0) return false;
        // Two or more members under the threshold: a party-wide healing Ether reaches them all.
        if (needy >= 2 && etherOk)
        {
            int group = -1;
            for (int ability = 0; ability < techniques.Length; ability++)
                if (techniques[ability] is { } t && encounter.TechniqueAvailable(ability) && HealingEther(t) && encounter.TechniqueRestoresHp(ability) &&
                    (t.Descriptor & 7) != 0 && (t.Descriptor & 0x4000) == 0 && (group < 0 || t.Cost > techniques[group]!.Value.Cost)) group = ability;
            if (group >= 0)
            {
                _intent = Intent.HealEther; _wantIndex = group; _wantTarget = low; Ethers++; _threat.ArmCure(actor.Character.Id, group);
                _log($"turn {who}: group heal {needy} members under {threshold} with ether #{group} (boss)"); return true;
            }
        }
        var patient = state[low];
        long amountGiven = BestFor(low, lowNeed, out int ether, out int item, out long amount);
        if (ether < 0 && item < 0) { _log($"turn {who}: slot {low} under {threshold}, nothing to heal with (boss)"); return false; }
        // A heal that leaves the patient under one biggest single hit buys nothing that hit does not take back.
        if (BossFutile && single > 0 && (patient.Hp + amountGiven <= single || amountGiven < BossHealMin * single && amountGiven < patient.MaxHp - patient.Hp))
        { _log($"turn {who}: skip heal slot {low} ({patient.Hp}/{patient.MaxHp}): +{amountGiven} stays under single hit {single} (boss)"); return false; }
        if (ether >= 0)
        {
            _intent = Intent.HealEther; _wantIndex = ether; _wantTarget = low; Ethers++; _threat.ArmCure(actor.Character.Id, ether);
            _log($"turn {who}: heal slot {low} ({patient.Hp}/{patient.MaxHp}) under {threshold} with ether #{ether} (seen {_threat.Cure(actor.Character.Id, ether)}) (boss)"); return true;
        }
        _intent = Intent.HealItem; _wantIndex = item; _wantTarget = low; Items++;
        _log($"turn {who}: heal slot {low} ({patient.Hp}/{patient.MaxHp}) under {threshold} with item #{item} (+{amount}) (boss)"); return true;
    }

    /// <summary>The best offensive Ether a member has shown this battle (whole-cast total) and its index (-1: none).</summary>
    private (int Ability, long Total) BestSeenEther(BattleEncounter encounter, int slot, bool affordableOnly, long ep, int reserve)
    {
        var techniques = encounter.TechniquesFor(encounter.State[slot]); int best = -1; long total = 0;
        for (int ability = 0; ability < techniques.Length && ability < 16; ability++)
        {
            if (techniques[ability] is not { } t || (encounter.State[slot].Character.Abilities1 & (0x8000 >> ability)) == 0 || !_footEther.Allowed(slot, ability)) continue;
            if (affordableOnly && !RouteFootEtherPolicy.Affordable(ep, t.Cost, reserve)) continue;
            long seen = _footEther.CastBest(slot, ability);
            if (seen > total) { best = ability; total = seen; }
        }
        return (best, total);
    }

    /// <summary>An EP item for the member whose Ether out-damages its physical turn, when it cannot pay that Ether and the
    /// extra damage the restored EP buys beats this member's own best turn.</summary>
    private bool TryBossEpFeed(BattleEncounter encounter, BattleParticipant actor, string who)
    {
        var state = encounter.State;
        if (!state.Controls.ItemsEnabled || (actor.CommandTable & 0x10) != 0 || actor.Mounted) return false;
        long mine = Math.Max(0, _footEther.BestTurn(actor.Slot, state));
        var bag = Bag(encounter);
        for (int caster = 0; caster < 3; caster++)
        {
            if (!Living(state, caster) || state[caster].Mounted) continue;
            var member = state[caster];
            var (ability, total) = BestSeenEther(encounter, caster, false, 0, 0);
            if (ability < 0) continue;
            int cost = encounter.TechniquesFor(member)[ability]!.Value.Cost;
            if (cost <= member.Character.Ep) continue;
            long physical = Math.Max(0, _footEther.PhysicalTotal(caster)), gain = total - physical;
            if (gain <= 0) continue;
            for (int slot = 0, index = 0; slot < bag.Length && index < 48; slot++)
            {
                var stock = bag[slot]; if (stock.Item <= 0 || stock.Item > 48 || stock.Quantity <= 0) continue;
                var definition = encounter.ItemDefinition(stock.Item);
                if (RouteFootHealingPolicy.CanFund(definition, actor.Slot, caster, member.Character.Ep, member.Character.CombatMaxEp, cost))
                {
                    long restored = Math.Min(member.Character.Ep + definition.Factor * 10L, member.Character.CombatMaxEp);
                    long casts = restored / cost, value = casts * gain;
                    if (caster != actor.Slot && value <= mine) break;
                    if (caster == actor.Slot && value <= physical) break;
                    _intent = Intent.HealEpItem; _wantIndex = index; _wantTarget = caster; Items++;
                    _log($"turn {who}: EP item #{index} for caster slot {caster} ({member.Character.Ep} EP, ether #{ability} cost {cost} shows {total} vs physical {physical}: {casts} casts) (boss)");
                    return true;
                }
                index++;
            }
        }
        return false;
    }

    /// <summary>The best shown turn of the other living members (0: none shown).</summary>
    private long OthersBest(BattleState state, int slot)
    {
        long best = 0;
        for (int other = 0; other < 3; other++) if (other != slot && Living(state, other)) best = Math.Max(best, _footEther.BestTurn(other, state));
        return best;
    }

    /// <summary>The boss policy's offensive Ether: the strongest seen this battle when it beats the member's physical turn;
    /// while none has, an unseen one (a group one against two or more opponents, else the cheapest) up to the try budget.</summary>
    private bool TryBossEther(BattleEncounter encounter, BattleParticipant actor, int aim, string who)
    {
        EconomyReset(encounter);
        var state = encounter.State; var techniques = encounter.Techniques;
        int standing = 0;
        for (int slot = 3; slot < BattleState.SlotCount; slot++) { var foe = state[slot]; if (foe.Filled && !foe.Hidden && foe.Hp > 0) standing++; }
        int reserve = 0, cheapest = int.MaxValue;
        for (int ability = 0; ability < techniques.Length; ability++)
            if (techniques[ability] is { } healing && encounter.TechniqueAvailable(ability) && HealingEther(healing) && encounter.TechniqueRestoresHp(ability)) cheapest = Math.Min(cheapest, healing.Cost);
        if (cheapest != int.MaxValue) reserve = cheapest * EtherReserveHeals;
        int seen = -1, unseen = -1; long seenTotal = 0;
        for (int ability = 0; ability < techniques.Length && ability < 16; ability++)
        {
            if (techniques[ability] is not { } t || !encounter.TechniqueAvailable(ability) || !RouteFootEtherPolicy.OpponentSelectable(t.Descriptor) ||
                !encounter.TechniqueDealsEtherDamage(ability) || !RouteFootEtherPolicy.Affordable(actor.Character.Ep, t.Cost, reserve) || !_footEther.AllowedAgainst(actor.Slot, ability, state, aim, (t.Descriptor & 7) != 0)) continue;
            long total = _footEther.CastValue(actor.Slot, ability, state, aim, (t.Descriptor & 7) != 0);
            if (total >= 0) { if (seen < 0 || total > seenTotal) { seen = ability; seenTotal = total; } }
            else if (unseen < 0 || (BossEtherDear ? t.Cost > techniques[unseen]!.Value.Cost : Better(t, techniques[unseen]!.Value, standing))) unseen = ability;
        }
        long physical = _footEther.PhysicalTotal(actor.Slot);
        int pick = -1; string why = "";
        // Only a member whose Status screen shows more Ether than Attack casts before any physical turn. Before its first
        // physical turn it keeps its best seen Ether while that shows at least half the other members' best turn; else one
        // physical turn is the comparison.
        // Only a member whose Status screen shows more Ether than Attack tries its offensive Ethers (as the earlier policy).
        var shownStats = CharacterEquipmentCatalog.Display(actor.Character);
        if (seen < 0 && shownStats.Ether <= shownStats.Attack) return false;
        if (unseen >= 0 && _etherTries[actor.Slot] < BossEtherExplore && (seen < 0 || physical >= 0 && seenTotal < BossEtherExploreBelow * physical))
        { pick = unseen; why = "try"; _etherTries[actor.Slot]++; }
        else if (seen >= 0 && seenTotal > 0 && (physical >= 0 ? seenTotal > physical : 2 * seenTotal >= OthersBest(state, actor.Slot)))
        { pick = seen; why = "best"; }
        if (pick < 0) return false;
        _intent = Intent.OffensiveEther; _wantIndex = pick; _wantTarget = aim; Ethers++;
        _footEther.Arm(actor.Slot, pick, techniques[pick]!.Value.Record);
        var shown = new System.Collections.Generic.List<string>();
        for (int ability = 0; ability < techniques.Length && ability < 16; ability++) if (_footEther.CastBest(actor.Slot, ability) >= 0 || !_footEther.Allowed(actor.Slot, ability)) shown.Add($"{ability}:{(_footEther.Allowed(actor.Slot, ability) ? _footEther.CastBest(actor.Slot, ability) : -2)}");
        _log($"turn {who}: offensive ether #{pick} ({why}; seen {seenTotal} physical {physical}) reserve={reserve} standing={standing} casts=[{string.Join(" ", shown)}] (boss)"); return true;
    }

    private static int CollectHealingItems(BattleEncounter encounter, BattleParticipant actor, Span<int> itemIndex, Span<long> itemHeal)
    {
        int items = 0;
        if (!encounter.State.Controls.ItemsEnabled || (actor.CommandTable & 0x10) != 0) return 0;
        var bag = Bag(encounter);
        for (int slot = 0, index = 0; slot < bag.Length && index < 48; slot++)
        {
            int id = bag[slot].Item; if (id <= 0 || bag[slot].Quantity <= 0 || id > 48) continue;
            var definition = encounter.ItemDefinition(id);
            if (definition.Supported && (definition.Flags & 0xc000) == 0x8000 && definition.Descriptor is 0 or 0x2000)
            { itemIndex[items] = index; itemHeal[items] = definition.Factor * 50L; items++; }
            index++;
        }
        return items;
    }
}
