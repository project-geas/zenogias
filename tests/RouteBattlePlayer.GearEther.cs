// SPDX-License-Identifier: AGPL-3.0-only
using System.Collections.Generic;
using Xeno.Combat;

namespace Xeno.Tests;

public sealed partial class RouteBattlePlayer
{
    /// <summary>
    /// A mounted pilot's damaging Ether, chosen as a player chooses it from what the screen showed: once this pilot's own
    /// Gear attack on an enemy displayed 0 (a hit, not a Miss; a later positive hit clears it), the pilot casts a learned, affordable
    /// opponent Ether from the Gear ring's Ether page (13h) instead of attacking (retail 8009d948 / 8009da04: an Ether
    /// record's offence is the pilot's Ether times the Gear's amplifier and the defence the target's Ether defence, so a
    /// Gear whose armour outweighs every attack the party has is still hurt by Ether). A group Ether is preferred while two
    /// or more living enemies resisted, else the cheapest single-target one on the resisting enemy. EP for the cheapest
    /// learned Gear repair Ether is kept (--ether-reserve-heals). A cast that shows no positive damage twice retires that
    /// Ether for the encounter.
    /// </summary>
    private static int GearRepairReserve(BattleEncounter encounter)
    {
        var techniques = encounter.Techniques; int reserve = int.MaxValue;
        for (int ability = 0; ability < techniques.Length; ability++)
            if (techniques[ability] is { } t && encounter.TechniqueAvailable(ability) && HealingEther(t) && encounter.TechniqueRepairsGear(ability)) reserve = System.Math.Min(reserve, t.Cost);
        return reserve == int.MaxValue ? 0 : reserve * EtherReserveHeals;
    }

    private bool TryGearEther(BattleEncounter encounter, BattleParticipant actor, string who)
    {
        var state = encounter.State;
        if ((actor.CommandTable & 0x20) != 0) return false;
        if (_gearZero[actor.Slot] == 0) return GearPlayer.Tactics && TryGearGroupEther(encounter, actor, who);
        int target = -1, resisting = 0;
        for (int slot = 3; slot < BattleState.SlotCount; slot++)
        {
            var foe = state[slot]; if (!foe.Filled || foe.Hidden || foe.Hp <= 0 || (_gearZero[actor.Slot] & 1 << slot) == 0) continue;
            resisting++; if (target < 0 || slot == state.SelectedTarget) target = slot;
        }
        if (target < 0) return false;
        var techniques = encounter.Techniques; int reserve = GearRepairReserve(encounter);
        int single = -1, group = -1;
        for (int ability = 0; ability < techniques.Length; ability++)
        {
            if (techniques[ability] is not { } t || !encounter.TechniqueAvailable(ability) || !encounter.TechniqueDealsEtherDamage(ability) ||
                !RouteFootEtherPolicy.OpponentSelectable(t.Descriptor) || !RouteFootEtherPolicy.Affordable(actor.Character.Ep, t.Cost, reserve) ||
                _gearEtherFailures.GetValueOrDefault((actor.Slot, ability)) >= 2) continue;
            ref int best = ref ((t.Descriptor & 7) != 0 ? ref group : ref single);
            if (best < 0 || t.Cost < techniques[best]!.Value.Cost) best = ability;
        }
        int chosen = resisting >= 2 && group >= 0 ? group : single >= 0 ? single : group;
        if (chosen < 0) return false;
        _intent = Intent.OffensiveEther; _wantIndex = chosen; _wantTarget = target; Ethers++;
        _gearEtherCast = (actor.Slot, chosen, state.Queue.Requested);
        _log($"turn {who}: Gear ether #{chosen} cost={techniques[chosen]!.Value.Cost} target={target} resisting={resisting} reserve={reserve}");
        return true;
    }

    /// <summary>
    /// --gear-tactics: a mounted pilot facing two or more standing enemies casts a learned, affordable group Ether (descriptor
    /// low bits: every enemy) when the screen has shown it to deal more per turn than the pilot's Gear attacks. Compared are
    /// the displayed numbers only: the mean total one cast of that Ether showed over all its targets, against the best per-turn
    /// rate of the Gear attacks (the mean basic hit, and each seen Deathblow with the basics that built its levels, as
    /// GearPlayer.AimTier rates them). Basic attacks run first so there is a rate to compare; then each group Ether is tried
    /// once. The EP reserve for the cheapest Gear repair Ether is kept (--ether-reserve-heals), and an Ether that shows no
    /// damage twice is retired (ObserveGearEther). The retail record (8009cbc4 with the Ether bit: offence = pilot Ether x
    /// amplifier / 4, 5 x offence - 4 x Ether defence) is what the shown numbers come from, so an Ether amplifier part or
    /// accessory raises the shown total and the choice follows it.
    /// </summary>
    private bool TryGearGroupEther(BattleEncounter encounter, BattleParticipant actor, string who)
    {
        var state = encounter.State; var table = encounter.GearAttacks;
        int standing = 0, target = -1;
        for (int slot = 3; slot < BattleState.SlotCount; slot++)
        {
            var foe = state[slot]; if (!foe.Filled || foe.Hidden || foe.Hp <= 0) continue;
            standing++; if (target < 0 || slot == state.SelectedTarget) target = slot;
        }
        if (standing < 2 || table.Length != 15) return false;
        double basic = -1;
        for (int record = 0; record < 3; record++) basic = System.Math.Max(basic, _gearFeedback.Dealt(actor.Slot, table[record].DamageRecord));
        if (basic < 0) return false;
        double rate = basic;
        for (int tier = 1; tier <= 3; tier++)
            for (int strength = 1; strength <= 3; strength++)
            {
                double seen = _gearFeedback.Dealt(actor.Slot, table[3 + (tier - 1) * 3 + strength - 1].DamageRecord);
                if (seen >= 0) rate = System.Math.Max(rate, (seen + tier * basic) / (tier + 1));
            }
        var techniques = encounter.Techniques; int reserve = GearRepairReserve(encounter);
        int chosen = -1; double best = rate;
        for (int ability = 0; ability < techniques.Length; ability++)
        {
            if (techniques[ability] is not { } t || (t.Descriptor & 7) == 0 || !encounter.TechniqueAvailable(ability) || !encounter.TechniqueDealsEtherDamage(ability) ||
                !RouteFootEtherPolicy.OpponentSelectable(t.Descriptor) || !RouteFootEtherPolicy.Affordable(actor.Character.Ep, t.Cost, reserve) ||
                _gearEtherFailures.GetValueOrDefault((actor.Slot, ability)) >= 2) continue;
            if (!_gearEtherShown.TryGetValue((actor.Slot, ability), out var shown)) { chosen = ability; best = double.MaxValue; break; }
            double mean = shown.Total / (double)shown.Casts;
            if (mean > best) { best = mean; chosen = ability; }
        }
        if (chosen < 0) return false;
        _intent = Intent.OffensiveEther; _wantIndex = chosen; _wantTarget = target; Ethers++;
        _gearEtherCast = (actor.Slot, chosen, state.Queue.Requested);
        _log($"turn {who}: Gear group ether #{chosen} cost={techniques[chosen]!.Value.Cost} standing={standing} attack_rate={rate:0} shown={(best == double.MaxValue ? "untried" : best.ToString("0"))} reserve={reserve}");
        return true;
    }

    /// <summary>Per pilot and Ether: the displayed damage totals of its completed casts (all targets of one cast summed).</summary>
    private readonly Dictionary<(int Slot, int Ability), (long Total, int Casts)> _gearEtherShown = new();
    private long _gearEtherTotal;
    private readonly Dictionary<(int Slot, int Ability), int> _gearEtherFailures = new();
    private (int Slot, int Ability, long Queue) _gearEtherCast = (-1, -1, -1);
    private BattleEncounter? _gearEtherEncounter;
    private readonly long[] _gearEtherSerial = new long[BattleState.SlotCount];
    private bool _gearEtherHit;
    /// <summary>Per party slot: the enemies whose last displayed result from that pilot's Gear attack (records 0..14) was 0.</summary>
    private readonly int[] _gearZero = new int[3];

    /// <summary>Watches the armed Gear Ether's own displayed results; a completed cast with no positive number counts a failure.</summary>
    private void ObserveGearEther(BattleEncounter encounter)
    {
        var state = encounter.State;
        if (!ReferenceEquals(_gearEtherEncounter, encounter)) { _gearEtherEncounter = encounter; _gearEtherFailures.Clear(); _gearEtherShown.Clear(); _gearEtherTotal = 0; _gearEtherCast = (-1, -1, -1); System.Array.Clear(_gearEtherSerial); System.Array.Clear(_gearZero); }
        var queue = state.Queue;
        bool attack = queue.Actor is { Slot: < 3, Mounted: true } && queue.Program == BattleProgram.PlayerAttack && queue.Playback.Phase == Wol.Engine.Combat.SequencePhase.Playing &&
            queue.Playback.Current.Kind == BattleActionKind.Attack && queue.Playback.Current.DamageRecord is >= 0 and < 15;
        for (int slot = 3; slot < BattleState.SlotCount; slot++)
        {
            ref readonly var popup = ref state.Displays[slot];
            if (popup.Serial <= _gearEtherSerial[slot]) continue;
            _gearEtherSerial[slot] = popup.Serial;
            if (attack && popup.Kind == 0 && (queue.Playback.Current.TargetMask & 1 << slot) != 0)
            {
                int pilot = queue.Actor!.Slot, known = _gearZero[pilot];
                _gearZero[pilot] = popup.Amount == 0 ? known | 1 << slot : known & ~(1 << slot);
                if (known != _gearZero[pilot]) _log($"Gear slot {pilot} attack showed {popup.Amount} on slot {slot}: zero targets 0x{_gearZero[pilot]:x}");
            }
            if (_gearEtherCast.Slot >= 0 && queue.Program == BattleProgram.PlayerTechnique && queue.Actor?.Slot == _gearEtherCast.Slot && popup.Kind == 0 && popup.Amount > 0) { _gearEtherHit = true; _gearEtherTotal += popup.Amount; }
        }
        if (_gearEtherCast.Slot >= 0 && queue.Requested > _gearEtherCast.Queue && queue.Completed >= queue.Requested && state.Cycle.Slot != _gearEtherCast.Slot)
        {
            if (!_gearEtherHit) _gearEtherFailures[(_gearEtherCast.Slot, _gearEtherCast.Ability)] = _gearEtherFailures.GetValueOrDefault((_gearEtherCast.Slot, _gearEtherCast.Ability)) + 1;
            var key = (_gearEtherCast.Slot, _gearEtherCast.Ability); var shown = _gearEtherShown.GetValueOrDefault(key);
            _gearEtherShown[key] = (shown.Total + _gearEtherTotal, shown.Casts + 1);
            _gearEtherCast = (-1, -1, -1); _gearEtherHit = false; _gearEtherTotal = 0;
        }
    }
}
