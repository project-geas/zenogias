// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Wol.Engine.Combat;

namespace Xeno.Combat;

/// <summary>Retail integer arithmetic over the campaign's actual character records.</summary>
public sealed partial class XenogearsCombatRules : ICombatRules<XenoWorld, CombatCommand>
{
    /// <summary>
    /// 800720a8..800720d8: a party member's command phase (80080160 / 80080c94) has returned; when it still counts
    /// ([800c3eac]+2eah, <see cref="BattleControls.CommandCounts"/>) the battle count 8005941c (u16) goes up by one.
    /// </summary>
    public static void CommandPhaseReturned(XenoWorld world, BattleState battle)
    {
        battle.Combo=false; // 80080ac0: the completed command phase releases the Combo animation flag.
        if (battle.Controls.CommandCounts) world.BattleCounter = (world.BattleCounter + 1) & 0xffff;
    }

    /// <summary>
    /// Retail 8009a5ec..8009a618 in the Gear turn setup's latch (8009a2d4, from 8007ff14 for a mounted slot): a tank of 0
    /// (Gear +38h, unsigned halfword) clears bit 8000h of the Gear's +80h and of the pilot entity's +84h (the Booster).
    /// </summary>
    /// <summary>
    /// The on-foot driver 80094368..800943ac: a command-loadout-4 attacker's records 4 and 5 take their element (record
    /// +22h) from entity +0ch / +14h (the power traits 1 and 2). The patched programs (80094394 -> 8009b368) read the element
    /// of the equipped ammunition instead (entity +70h / +71h, row ammunition - 32h past the consumables at 800d2500, +0ch)
    /// and store it into that power trait as well.
    /// </summary>
    private static bool AmmunitionElement(BattleState battle, CharacterState shooter, int record, out int element, out string? error)
    {
        error = null; int gun = record - 3;
        if (!battle.Program.AmmunitionElement) { element = gun == 1 ? shooter.PowerTrait1 : shooter.PowerTrait2; element &= 0xff; return true; }
        int row = (shooter.Ammunition[gun] & 0xff) - 0x32;
        if ((uint)row >= (uint)battle.AmmunitionElements.Length)
        {
            element = 0; error = $"8009b39c: ammunition {shooter.Ammunition[gun]:x2} reads 800d2500 row {row}, outside the {battle.AmmunitionElements.Length} rows battle bank part 2 holds past its consumables.";
            return false;
        }
        element = battle.AmmunitionElements[row];
        if (gun == 1) shooter.PowerTrait1 = element; else shooter.PowerTrait2 = element;
        return true;
    }

    /// <summary>
    /// 8009ab38: with the Def Up mark (entity +88h bit 400h on foot, Gear +80h bit 2000h mounted) the slot's ether records
    /// target every candidate (descriptor 1): Gear records 21 and 23..28 mounted, on-foot records 22 and 24..32 otherwise.
    /// The rebalanced program (8009abb0) drops the mounted branch and, for command loadout 3, rewrites on-foot records 25,
    /// 26 and 28..31 only.
    /// </summary>
    internal static void SpreadDescriptors(BattleState battle, BattleParticipant slot) => RewriteDescriptors(battle, slot, false);

    /// <summary>
    /// 8009ac48: the same records go back to 2000h (one target of either side) and the mark is cleared (Gear +80h mounted,
    /// entity +88h on foot). The rebalanced program (8009ace8) writes on-foot records 28..31 back to 2000h and 25 / 26 to
    /// 4000h for command loadout 3, and clears entity +88h bit 400h in every case (mounted too).
    /// </summary>
    internal static void RestoreDescriptors(BattleState battle, BattleParticipant slot) => RewriteDescriptors(battle, slot, true);

    private static void RewriteDescriptors(BattleState battle, BattleParticipant slot, bool restore)
    {
        var c = slot.Character;
        if (!(slot.Mounted ? (c.Gear.Status80 & 0x2000) != 0 : (c.Status88 & 0x400) != 0)) return;
        int word = restore ? 0x2000 : 1;
        if (battle.Program.DefUpDescriptors && c.CommandLoadout == 3)
        {
            for (int record = 28; record <= 31; record++) slot.RecordDescriptors[record] = word;
            slot.RecordDescriptors[25] = slot.RecordDescriptors[26] = restore ? 0x4000 : 1;
        }
        else if (slot.Mounted && !battle.Program.DefUpDescriptors)
        {
            slot.GearRecordDescriptors[21] = word;
            for (int record = 23; record <= 28; record++) slot.GearRecordDescriptors[record] = word;
            if (restore) c.Gear.Status80 &= 0xdfff;
            return;
        }
        else for (int record = 22; record <= 32; record++) if (record != 23) slot.RecordDescriptors[record] = word;
        if (restore) c.Status88 &= 0xfbff;
    }

    /// <summary>The word whose bit 8000h is the Booster on the cockpit panel (8009a61c / rebalanced 8009a60c): Gear +80h, or +82h.</summary>
    internal static int BoosterWord(BattleState battle, GearState gear) => battle.Program.BoosterLampStatus82 ? gear.Status82 : gear.Status80;

    public static (int Status80,int Status84) EmptyTankBooster(long fuel,int status80,int status84)
        => (fuel & 0xffff) == 0 ? (status80 & 0x7fff, status84 & 0x7fff) : (status80, status84);

    public CommandResult Execute(XenoWorld world, in CombatCommand arguments, CommandExecutor<XenoWorld, CombatCommand> executor)
    {
        var battle = world.Battle;
        if (battle == null) return new(false, "No encounter is active.");
        if (arguments.Operation is CombatOperation.ItemEffect or CombatOperation.ConsumeItem or CombatOperation.SelectAbilityTargets or CombatOperation.BuildItemInventory or CombatOperation.ItemTransaction) return ExecuteItem(world,arguments,executor);
        if (arguments.Operation == CombatOperation.ChooseAutomaticCommand) return ChooseAutomaticCommand(world, battle, arguments.Attacker);
        if (arguments.Operation == CombatOperation.PayAutomaticEther) return PayAutomaticEther(battle, arguments);
        if (arguments.Operation == CombatOperation.PrepareBoarding) return PrepareBoarding(battle, arguments.Attacker);
        if (arguments.Operation == CombatOperation.ApplyLevels)
        {
            var results = battle.Rewards; if (results.LevelsApplied) return CommandResult.Success;
            uint seed = world.RandomSeed; int advances = 0;
            for (int character = 0; character < results.Gains.Length; character++)
            {
                var gain = results.Gains[character]; if (!gain.Eligible || !world.Roster.TryGet(character, out var actor)) continue;
                if ((uint)actor.CommandLoadout >= results.GrowthProfiles.Length) return new(false, "Missing character growth profile.");
                var profile = results.GrowthProfiles[actor.CommandLoadout];
                for (int track = 0; track < 2; track++)
                {
                    uint award = track == 0 ? gain.Physical : gain.Ether; int level = track == 0 ? actor.Level : actor.EtherLevel;
                    if (track == 0) actor.PhysicalExp = unchecked(actor.PhysicalExp + award); else actor.EtherExp = unchecked(actor.EtherExp + award);
                    int remaining = unchecked((int)((long)(track == 0 ? actor.PhysicalExpRemaining : actor.EtherExpRemaining) - (level == 99 ? 0 : award)));
                    if (track == 0) actor.PhysicalExpRemaining = remaining; else actor.EtherExpRemaining = remaining;
                    while (remaining <= 0)
                    {
                        if (++advances > 32768) return new(false, "Result level progression exceeds its execution bound.");
                        int previousLevel=level;
                        level = (level + 1) & 255; if (level >= 100 && results.StandardProgression) level = (level - 1) & 255;
                        if ((uint)level >= results.Thresholds.Length) return new(false, "Missing level experience threshold.");
                        if (track == 0) { actor.Level = level;results.Growth[character].PhysicalLevels+=level-previousLevel; } else { actor.EtherLevel = level;results.Growth[character].EtherLevels+=level-previousLevel; }
                        remaining = unchecked(remaining + results.Thresholds[level]);
                        if (track == 0) actor.PhysicalExpRemaining = remaining; else actor.EtherExpRemaining = remaining;
                        for (int stat = track == 0 ? 0 : 5; stat < (track == 0 ? 5 : 8); stat++)
                        {
                            bool below = level < 100;
                            int current = stat switch { 0 => unchecked((int)actor.MaxHp), 1 => actor.Attack, 2 => actor.Defence, 3 => actor.Hit, 4 => actor.Evade, 5 => unchecked((int)actor.MaxEp), 6 => actor.Ether, _ => actor.EtherDefence };
                            int previousStat=current;
                            var targets = below ? profile.Below : profile.Above;
                            int target = stat switch { 0 => targets.MaxHp, 1 => targets.Attack, 2 => targets.Defence, 3 => targets.Hit, 4 => targets.Evade, 5 => targets.MaxEp, 6 => targets.Ether, _ => targets.EtherDefence };
                            int denominator = (below ? stat == 5 ? 99 : 100 : stat == 0 ? 201 : 200) - level;
                            seed = world.NextSeed();
                            int roll = (int)((seed >> 16) & 32767) % 100;
                            int score = unchecked(target - current + (stat == 0 && below ? 99 - level : 0));
                            if (stat == 0)
                            {
                                denominator = unchecked(denominator * 100); if (denominator == 0) return new(false, "Integer division by zero.");
                                score = below ? unchecked(score * roll) / denominator : unchecked(score / denominator * roll * 2);
                                score = unchecked((short)(score + 2)); if (score >= 0) current = unchecked((ushort)(current + score));
                            }
                            else
                            {
                                score = unchecked(score * 100); score = denominator == 0 ? score < 0 ? 1 : -1 : score / denominator;
                                score = unchecked((short)(score - 50 + roll)); if (score >= 50) current = (current + 1) & 255;
                            }
                            current = Math.Min(current, stat == 0 ? 999 : stat == 5 ? 99 : 200);
                            ref var growth=ref results.Growth[character];int delta=current-previousStat;
                            switch (stat) { case 0:growth.MaxHp+=delta;break;case 1:growth.Attack+=delta;break;case 2:growth.Defence+=delta;break;case 3:growth.Hit+=delta;break;case 4:growth.Evade+=delta;break;case 5:growth.MaxEp+=delta;break;case 6:growth.Ether+=delta;break;default:growth.EtherDefence+=delta;break; }
                            switch (stat) { case 0: actor.MaxHp = current; break; case 1: actor.Attack = current; break; case 2: actor.Defence = current; break; case 3: actor.Hit = current; break; case 4: actor.Evade = current; break; case 5: actor.MaxEp = current; break; case 6: actor.Ether = current; break; default: actor.EtherDefence = current; break; }
                        }
                    }
                }
            }
            results.LevelsApplied = true; return CommandResult.Success;
        }
        if (arguments.Operation == CombatOperation.ApplyApLevels)
        {
            var results = battle.Rewards; if (results.ApLevelsApplied) return CommandResult.Success;
            for (int character = 0; character < 11; character++)
            {
                if (!world.Roster.TryGet(character, out var actor)) continue;
                int current = actor.ApPerTurn;
                if (current < 3 || current > 6 || current == 6 && !world.AdvancedDeathblows) continue;
                if ((uint)character >= results.ApThresholds.Length || results.ApThresholds[character].Length <= current - 3) return new(false, "Missing AP progression threshold.");
                if (actor.Level >= results.ApThresholds[character][current - 3]) actor.ApPerTurn = current + 1;
            }
            results.ApLevelsApplied = true; return CommandResult.Success;
        }
        if (arguments.Operation == CombatOperation.ApplyUnlocks)
        {
            var results = battle.Rewards; if (results.UnlocksApplied) return CommandResult.Success;
            foreach (int slot in battle.Cycle.Party)
            {
                var participant = battle[slot]; if (!participant.Filled || (participant.Character.Status7c & 0x8000) != 0) continue;
                var actor = participant.Character; int character = actor.Id;
                if ((uint)character >= results.UnlockProfiles.Length || results.UnlockProfiles[character] is not { } profile) continue;
                ref var notice = ref results.Unlocks[slot]; int level = actor.Level, physical = actor.Abilities0, ether = actor.Abilities1;
                var routines = profile.Routines;
                // Retail 801e3a78..801e3ba8 chooses the routines by the fighter's character byte.
                for (int candidate = 0; routines.Primary && candidate < 13; candidate++)
                {
                    if (candidate == 7 && !world.AdvancedDeathblows) break;
                    int mask = 0x8000 >> candidate; if ((physical & mask) != 0) continue;
                    if (level < profile.Levels[candidate]) break;
                    var required = profile.Primary[candidate]; bool learned = true;
                    for (int practice = 0; practice < 7; practice++) if (actor.Proficiency[practice] < required[practice]) { learned = false; break; }
                    if (learned)
                    {
                        physical |= mask; actor.Abilities0 = physical; notice.Physical = candidate;
                        results.Notices.Add(new(slot, 0, candidate, character)); break;
                    }
                }
                for (int candidate = 0; routines.Secondary && candidate < 12; candidate++)
                {
                    int required = profile.Secondary[candidate]; if (required == 255) break;
                    int mask = 0x8000 >> candidate;
                    if (level >= required && (ether & mask) == 0)
                    {
                        ether |= mask; actor.Abilities1 = ether; notice.Ether = candidate + 1;
                        results.Notices.Add(new(slot, 1, candidate, character)); break;
                    }
                }
                for (int category = 0; category < 2; category++)
                {
                    if (!(category == 0 ? routines.DerivedPhysical : routines.DerivedEther)) continue;
                    var mappings = category == 0 ? profile.DerivedPhysical : profile.DerivedEther;
                    int flags = category == 0 ? actor.Abilities2 : actor.Abilities3;
                    for (int index = 0; index < mappings.Length; index++)
                    {
                        int mapping = mappings[index]; if (mapping == (category == 0 ? 255 : 0)) break;
                        if (((category == 0 ? physical : ether) & (0x8000 >> ((mapping - 1) & 31))) != 0) flags |= 0x8000 >> (index + (category == 0 ? 3 : 0));
                    }
                    if (category == 0) actor.Abilities2 = flags & 0xffff; else actor.Abilities3 = flags & 0xffff;
                }
                if (routines.GearDeathblowLevels)
                {
                    // 801e3ea4: each level byte of the derived physical table (until ffh) teaches bit 1000h>>i
                    // of ability word 2, every row in one pass and without a notice.
                    int flags = actor.Abilities2;
                    for (int index = 0; index < 9; index++)
                    {
                        int required = profile.DerivedPhysical[index]; if (required == 255) break;
                        if (level >= required) flags |= 0x1000 >> index;
                    }
                    actor.Abilities2 = flags & 0xffff;
                }
                if (routines.ScaledGear >= 0)
                {
                    // 801e3fb0 rebuilds that Gear record from the fighter: max HP 200x, engine output attack/5+1,
                    // armour and ether defence 10x max HP. Attack comes from the current battle entity (801e44ec),
                    // not its canonical base stat. The record belongs to the roster member who holds it.
                    GearState? gear = null;
                    foreach (var member in world.Roster.Active) if (member.Gear.Id == routines.ScaledGear) gear = member.Gear;
                    foreach (var member in world.Roster.Inactive) if (member.Gear.Id == routines.ScaledGear) gear = member.Gear;
                    if (gear is null) return new(false, "The scaled Result Gear record has no holder.");
                    gear.MaxHp = 200L * actor.CombatMaxHp; gear.EngineOutput = (actor.CombatAttack / 5 + 1) & 255;
                    gear.Armour = gear.EtherDefence = (int)((10 * actor.CombatMaxHp) & 0xffff);
                }
            }
            foreach (int slot in battle.Cycle.Party)
            {
                var participant = battle[slot]; if (!participant.Filled) continue; var actor = participant.Character;
                int level = actor.Level, flags = actor.Abilities2;
                if (level >= 50) flags |= 8; if (level >= 60) flags |= 4; if (level >= 70) flags |= 2; actor.Abilities2 = flags & 0xffff;
            }
            results.UnlocksApplied = true; return CommandResult.Success;
        }
        if (arguments.Operation is CombatOperation.AwardResults or CombatOperation.PublishNotices or CombatOperation.CommitRewardGold or CombatOperation.RollDrops or CombatOperation.DeliverResults or CombatOperation.FinalizeResults)
        {
            var results = battle.Rewards;
            if (arguments.Operation == CombatOperation.PublishNotices) { results.NoticesReady = true; return CommandResult.Success; }
            if (arguments.Operation == CombatOperation.FinalizeResults)
            {
                if (results.Finalized) return CommandResult.Success;
                foreach (int slot in battle.Cycle.Party)
                {
                    var participant = battle[slot]; if (!participant.Filled) continue; var actor = participant.Character;
                    ReturnLoadoutSevenHp(participant);
                    actor.Hp = Math.Min(actor.Hp, actor.MaxHp); actor.Ep = Math.Min(actor.Ep, actor.MaxEp);
                    if ((actor.Status7c & 0xc000) != 0) actor.Hp = 1;
                    var gear=actor.Gear;
                    // Retail return handlers 8009be0c / 801e2888 clamp the assigned
                    // Gear and recover a disabled Gear before retiring combat conditions.
                    if((uint)gear.Id<17 && gear.Id!=7)
                    {
                        gear.Hp=Math.Min(gear.Hp,gear.MaxHp);gear.Fuel=Math.Min(gear.Fuel,gear.MaxFuel);
                        if((gear.Status7c&0x8000)!=0)gear.Hp=gear.MaxHp/10;
                    }
                    // Retire the character's encounter effects. No entry-condition snapshot is restored.
                    actor.EndEncounter();
                }
                results.Finalized = true; return CommandResult.Success;
            }
            if (arguments.Operation == CombatOperation.RollDrops)
            {
                if (results.DropsReady) return CommandResult.Success;
                bool trader = results.TraderCard;
                foreach (int slot in battle.Cycle.Party) if (battle[slot].Filled && (battle[slot].Character.Status32 & 0x800) != 0) trader = true;
                results.TraderCard = trader; uint seed = world.RandomSeed;
                foreach (int slot in battle.Cycle.Enemies)
                {
                    if ((results.EnemyMask & (1 << (slot - 3))) == 0) continue;
                    var enemy = battle[slot];
                    for (int priority = 0; priority < 2; priority++)
                    {
                        seed = world.NextSeed(); int fullRoll = (int)((seed >> 16) & 32767), roll = fullRoll % 100;
                        world.RandomSeed = seed; results.DropRoll = roll; results.DropQuotient = fullRoll - roll;
                        var drop = priority == 0 ? enemy.PrimaryDrop : enemy.SecondaryDrop;
                        if (roll >= drop.Chance && !(priority == 0 && trader)) continue;
                        results.Drops[slot - 3] = drop; break;
                    }
                }
                results.DropsReady = true; return CommandResult.Success;
            }
            int code = results.ResultCode;
            bool eligible = (code & 0xc0) == 0 && code != 0x21 && !results.Cancelled && results.ExitMode != 3;
            if (arguments.Operation==CombatOperation.CommitRewardGold)
            {
                if (eligible && !results.GoldCommitted) { world.Gold=results.GoldAfter;results.GoldCommitted=true; }
                return CommandResult.Success;
            }
            if (arguments.Operation == CombatOperation.DeliverResults)
            {
                if (results.Delivered) return CommandResult.Success;
                if (eligible)
                {
                    var committed=executor.ExecuteChild(world,new CombatCommand(CombatOperation.CommitRewardGold));if (!committed.Succeeded) return committed;
                    if (!results.SilentResult)
                    {
                        if (arguments.Categories == null) return new(false, "Missing reward inventory categories.");
                        for (int lane = 0; lane < results.Drops.Length; lane++)
                        {
                            var drop = results.Drops[lane]; if (drop.Item <= 0 || (uint)drop.Class >= arguments.Categories.Length) continue;
                            int category = arguments.Categories[drop.Class], row = -1;
                            if ((uint)category >= world.Inventory.Categories.Length) return new(false, "Invalid reward inventory category.");
                            for (int index = 0; index < results.Items.Count; index++)
                                if (results.Items[index].Category == category && results.Items[index].Item == drop.Item) { row = index; break; }
                            if (row < 0) results.Items.Add(new(category, drop.Item, 1));
                            else results.Items[row] = results.Items[row] with { Quantity = results.Items[row].Quantity + 1 };
                            world.Inventory.Add(category, drop.Item, 1);
                        }
                    }
                }
                results.Delivered = true; return CommandResult.Success;
            }
            if (results.Ready) return CommandResult.Success;
            if (eligible)
            {
                uint exp = results.Exp, gold = results.Gold; int mask = results.EnemyMask;
                foreach (int slot in battle.Cycle.Enemies)
                {
                    var enemy = battle[slot];
                    if (!enemy.Filled || enemy.RewardExcluded || enemy.RewardVisualExcluded || (enemy.Character.Status7c & 0x8000) == 0) continue;
                    exp = unchecked(exp + enemy.ExpReward); gold = unchecked(gold + enemy.GoldReward); mask |= 1 << (slot - 3);
                }
                results.Exp = exp; results.Gold = gold; results.EnemyMask = mask; results.GoldAfter = Math.Min(9999999u, unchecked(world.Gold + gold));
                int adjustment = unchecked((int)(exp / 4) * results.QuarterStep); uint adjusted = unchecked(exp - (uint)adjustment); int survivors = results.Survivors;
                foreach (int slot in battle.Cycle.Party) if (battle[slot].Filled && (battle[slot].Character.Status7c & 0xc000) == 0) survivors++;
                results.Adjustment = adjustment; results.AdjustedExp = adjusted; results.Survivors = survivors;
                if (survivors > 0)
                {
                    uint share = adjusted / (uint)survivors, bench = adjusted / 3 * 3 / 4; results.ActiveShare = share; results.BenchShare = bench;
                    for (int character = 0; character < results.Gains.Length; character++)
                    {
                        BattleParticipant? active = null;
                        foreach (int slot in battle.Cycle.Party)
                            if (battle[slot].Filled && battle[slot].Character.Id == character) { active = battle[slot]; break; }
                        ref var gain = ref results.Gains[character];
                        if (active == null) { gain.Eligible = true; gain.Physical = gain.Ether = bench; continue; }
                        var member = active.Character; if ((member.Status7c & 0xc000) != 0) continue;
                        gain.Eligible = true; uint physicalWeight = Math.Max(1u, active.PhysicalExpWeight), etherWeight = Math.Max(1u, active.EtherExpWeight);
                        uint physical = unchecked(share * physicalWeight) / (physicalWeight + etherWeight), ether = unchecked(share * etherWeight) / (physicalWeight + etherWeight);
                        if (results.StandardProgression) physical = ether = share;
                        physical = Math.Max(1u, physical); ether = Math.Max(1u, ether);
                        int status = member.Status32; if ((status & 0x2000) != 0) { physical = unchecked(physical + physical / 2); ether = unchecked(ether + ether / 2); }
                        if ((status & 0x1000) != 0) ether = unchecked(ether + ether / 2);
                        gain.Physical = physical; gain.Ether = ether;
                    }
                }
            }
            results.Ready = true; return CommandResult.Success;
        }
        if (arguments.Operation is CombatOperation.BeginSequence or CombatOperation.AdvanceSequence or CombatOperation.FinishSequence)
        {
            var queue = battle.Queue;
            if (arguments.Operation == CombatOperation.FinishSequence)
            {
                if (queue.Playback.Phase != SequencePhase.Complete) return new(false, "The action sequence has not completed playback.");
                queue.Completed = queue.Running; queue.NameNext = true; return CommandResult.Success;
            }
            if (arguments.Operation == CombatOperation.BeginSequence)
            {
                var actor = arguments.Attacker;
                if (actor == null || !ReferenceEquals(battle[actor.Slot], actor) || !actor.Filled) return new(false, "Invalid sequence actor.");
                if (actor.Slot < 3) queue.Playback.Begin(ref battle.PlayerPlan); else queue.Playback.Begin(ref battle.Decisions.Plan);
                queue.Running = queue.Requested; queue.Actor = actor; queue.Program = queue.ExpectedProgram;
                queue.PlanRequested = checked(queue.PlanRequested + 1); return CommandResult.Success;
            }
            if (queue.PlanCompleted != queue.PlanRequested) return new(false, "The action sequence has not been calculated.");
            queue.Playback.Advance(); return CommandResult.Success;
        }
        if (arguments.Operation == CombatOperation.CalculatePlan)
        {
            var queue = battle.Queue; var participant = arguments.Attacker;
            if (participant == null || !ReferenceEquals(battle[participant.Slot], participant) || !participant.Filled || arguments.Profiles == null || arguments.Targets == null) return new(false, "Invalid combat action plan.");
            if (queue.Playback.Phase!=SequencePhase.Prepared || queue.PlanRequested<=0 || queue.Running!=queue.Requested || !ReferenceEquals(queue.Actor,participant)) return new(false,"The calculation has no prepared sequence owner.");
            if (queue.PlanCompleted==queue.PlanRequested) return CommandResult.Success;
            battle.Decisions.ReactionEndsTurn = false; if (battle.Decisions.ReadyProgram == BattleProgram.Reaction) { battle.Decisions.ReadySlot = -1; battle.Decisions.ReadyProgram = BattleProgram.None; }
            var actor = participant.Character; AttackProfile? profile = null;
            foreach (var candidate in arguments.Profiles)
                if (candidate.Character == -1) { profile = candidate; break; } else if (candidate.Character == actor.Id && candidate.Gear == (participant.Mounted ? actor.Gear.Id : -1)) profile = candidate;
            if (profile == null) return new(false, "Missing combatant command profile.");
            int supportedMask = 0;
            foreach (var target in arguments.Targets)
            {
                if (!ReferenceEquals(battle[target.Slot], target)) return new(false, "Target belongs to another encounter.");
                supportedMask |= 1 << target.Slot;
            }
            Span<DamagePacket> aggregate = stackalloc DamagePacket[BattleState.SlotCount];
            // 80079778 -> 80079790: an enemy's plan starts its running totals over (80085350).
            if (participant.Slot >= 3) battle.Records.ResetAccumulators();
            foreach (ref var action in queue.Playback.Preparation)
            {
                if (action.Kind is BattleActionKind.Approach or BattleActionKind.Relocate)
                {
                    BattleParticipant? target = null;
                    foreach (var candidate in arguments.Targets) if (action.TargetMask == 0 || (action.TargetMask & (1 << candidate.Slot)) != 0) { target = candidate; break; }
                    if (target == null) return new(false, "Unsupported combat approach target.");
                    participant.CurrentTarget=target.Slot;
                    var move=BattleEncounter.ApproachMove(action.Delay,participant.Mounted);
                    if(move==BattleEncounter.FirstMove.GearRow && participant.Slot>=3)
                    {
                        // 80078c04..80078c38: a mounted enemy's approach moves it to its target's Gear row (800881b8).
                        var moved=battle.MoveGearRow(participant.Slot,target.Slot);if(!moved.Succeeded)return moved;
                    }
                    if(participant.Mounted) { action.Target=target.Slot;action.Home=participant.Home;continue; }
                    // 800877e0 reads the route [config +140h + actor row*40h + target row*8] before the move, and an on-foot
                    // actor's approach then calls 80087edc (80078c20) whatever the target's body: a mounted target's row
                    // byte is its Gear row.
                    int row = participant.Row, targetRow = target.Row;
                    if ((uint)row >= (uint)battle.Routes.Length || (uint)targetRow >= (uint)battle.Routes[row].Length) return new(false, $"800877e0: rows {row} -> {targetRow} of slots {participant.Slot} / {target.Slot} lie outside the eight routes of the arena configuration.");
                    action.Target = target.Slot; action.StartHome = participant.Home; action.Route = battle.Routes[row][targetRow];
                    if (move == BattleEncounter.FirstMove.Row && !(participant.Slot < 3 && action.Kind == BattleActionKind.Approach))
                    {
                        var moved = battle.MoveRow(participant.Slot, target.Slot); if (!moved.Succeeded) return moved;
                    }
                    action.Home = participant.Home; continue;
                }
                if (action.Kind==BattleActionKind.Item)
                {
                    // 80085c48 (from the item input 8008ba04): 800c48e8 = 0 and the hit mask 800d2c94 = the item's target mask.
                    battle.DefeatedMask=0; battle.PlayerHitMask=action.TargetMask&0xffff;
                    var use=executor.ExecuteChild(world,new CombatCommand(CombatOperation.ItemTransaction,participant,Target:battle[action.Target],Mask:action.TargetMask,Variable:action.Argument,ModifierTarget:battle[action.Target],Item:action.Item));
                    if (!use.Succeeded) return use;
                    for (int slot=0;slot<BattleState.SlotCount;slot++) action.Impact[slot]=battle.Damage[slot];
                    battle.Records.CommitTotals(action.Impact);   // 80085c88 -> 80085454
                    if (queue.Program==BattleProgram.PlayerItem && participant.Slot<3) PublishCommitted(battle,participant,in action);
                    continue;
                }
                if (action.Kind == BattleActionKind.FollowUp)
                {
                    // 80078d48 as the plan is played (800793f0, from 80079778): 800d39e0 = the row's word +6.
                    battle.Decisions.FollowUpMask = action.TargetMask & 0xffff; continue;
                }
                if (action.Kind == BattleActionKind.CopyEnemy)
                {
                    // 80078e24: the source is the first of slots 0..10 in the context's mask (800d2e62 against 800c3448).
                    // The actor takes its name byte, its four program words and two program flags (all from the type,
                    // 801e4870) and its whole 170h entity; record fb (+1a source, +03 actor) is queued for the playback.
                    int source = -1; for (int slot = 0; slot < 11; slot++) if ((action.TargetMask & (1 << slot)) != 0) { source = slot; break; }
                    if (source < 0) return new(false, $"CopyEnemy of slot {participant.Slot} names no source in its mask {action.TargetMask:x} (80078e24 would read an unset slot).");
                    var copied = battle[source];
                    if (!copied.Filled || source < 3 || participant.Slot < 3) return new(false, $"CopyEnemy of slot {participant.Slot} names slot {source}, which holds no enemy program words (800d3400 + (slot-3)*40h).");
                    participant.EnemyType = copied.EnemyType; participant.ReactionProgram = copied.ReactionProgram; participant.EndTurnProgram = copied.EndTurnProgram;
                    actor.CopyEntity(copied.Character);
                    // Entity bytes the participant owns: +54h, +148h, +149h, +162h and the Gear's armour loss (+a4h + 99h).
                    participant.HyperGauge = copied.HyperGauge; participant.AttackLevel = copied.AttackLevel; participant.MaxAttackLevel = copied.MaxAttackLevel; participant.GearDefenceLoss = copied.GearDefenceLoss;
                    participant.Mode4Turns = copied.Mode4Turns;
                    action.Target = source; continue;
                }
                if (action.Kind != BattleActionKind.Attack) continue;
                if ((action.TargetMask & (65535 ^ supportedMask)) != 0) return new(false, $"Unsupported combat packet target: actor={participant.Slot}, targets={action.TargetMask:x}, installed={supportedMask:x}.");
                if ((uint)action.DamageRecord >= profile.Records.Length || profile.Records[action.DamageRecord] is not { } recipients) return new(false, $"Unsupported combat packet record {action.DamageRecord} of slot {participant.Slot} (character {participant.Character.Id}, mounted {participant.Mounted}, {profile.Records.Length} records).");
                for (int targetSlot=0;targetSlot<11;targetSlot++) if ((action.TargetMask&(1<<targetSlot))!=0) { action.Target=targetSlot;break; }
                if(action.TargetMask!=0)participant.CurrentTarget=action.Target;
                aggregate.Clear(); for (int i = 0; i < aggregate.Length; i++) aggregate[i].Type = -1;
                // 80085ccc, the start of every evaluation (an attack input 80087da8, a Combo input 8008c6d4, an ability input
                // 8008af64, an enemy context row 800789f8): 800c48e8 = 0 and the hit mask 800d2c94 = the evaluation's target mask.
                // The party turn's post pass (80072118..8007214c) marks each enemy of 800d2c94 hit (800c3d1a) for its
                // end-of-turn program (80079c24), so an Ether or Special Option hit runs it as a physical hit does.
                battle.DefeatedMask = 0; battle.PlayerHitMask = action.TargetMask & 0xffff; int evaluated = action.DamageRecord;
                // 80094310 (on foot) and 8009c28c (a Gear) clear the failed-cast byte 800d2dc4 and call 80096824 once before
                // the recipient loop for a loadout-1 Ether caster. Kind 2's 80095a78 does not read the failed-cast byte:
                // selector and duration still execute; the Gear physical handler divides by three (8009d2b4).
                battle.EtherCastFailed = false;
                // 800942c0 (on foot) and 8009c23c (a Gear): 8009ac48(actor, 1) before the cast roll, for an ether record.
                bool ether = (uint)action.DamageRecord < profile.EtherCastBonuses.Length && profile.EtherCastBonuses[action.DamageRecord] >= 0;
                if (ether) RestoreDescriptors(battle, participant);
                if (actor.CommandLoadout == 1 &&
                    (uint)action.DamageRecord < profile.EtherCastBonuses.Length &&
                    profile.EtherCastBonuses[action.DamageRecord] is >= 0 and var castBonus)
                    // 80096888: the roll fails at or above Ether + bonus; the rebalanced branch fails below it (the doubled cast).
                    if (world.NextRandom() % 100 < actor.CombatEther + castBonus == battle.Program.EtherCastRollInverted) { battle.ConditionMessage = 0x38; battle.EtherCastFailed = true; }
                foreach (var target in arguments.Targets)
                {
                    if ((action.TargetMask & (1 << target.Slot)) == 0) continue;
                    var targetRecipients = recipients;
                    if (participant.Mounted && !target.Mounted && action.DamageRecord is < 3 or >= 12 and < 15)
                    {
                        // Retail 8009ca90: against a recipient on foot a Gear's basic records 0..2 use
                        // records 15..17, and its mode-4 records 12..14 use the same three.
                        int footRecord = action.DamageRecord < 3 ? action.DamageRecord + 15 : action.DamageRecord + 3;
                        if ((uint)footRecord >= profile.Records.Length || profile.Records[footRecord] is not { } foot) return new(false, "Unsupported Gear record against a recipient on foot.");
                        targetRecipients = foot; evaluated = footRecord;
                    }
                    else evaluated = action.DamageRecord;
                    if ((uint)target.Slot >= targetRecipients.Length || targetRecipients[target.Slot] is not { } steps) return new(false, "Missing combat target command profile.");
                    var result = executor.ExecuteSteps(world, steps); if (!result.Succeeded) return result;
                    if (participant.Mounted) AdvanceAttackLevel(battle, participant, action.DamageRecord);
                    for (int slot = 0; slot < BattleState.SlotCount; slot++) if (battle.Damage[slot].Type != -1) aggregate[slot] = battle.Damage[slot];
                }
                // 8009c474..8009c494: after the recipient loop a command-loadout-4 Gear attacker spends ammunition (8009e788).
                if (participant.Mounted && actor.CommandLoadout == 4) ConsumeGearAmmunition(world, actor.Gear, action.DamageRecord);
                // 80094254 / 800942f8 (after the Gear driver) and 8009461c (after the on-foot loop): 8009ab38(actor).
                SpreadDescriptors(battle, participant);
                aggregate.CopyTo(battle.Damage);
                DescribeAttack(battle, participant, profile, evaluated, action.DamageRecord);
                if (queue.Program == BattleProgram.PlayerAttack && participant.Slot < 3)
                {
                    // Retail 80087af0: inputs are published and the target's reaction runs between the
                    // evaluation and the commit 80085c88, so a reaction can rewrite the uncommitted packet.
                    var reacted = React(world, battle, participant, arguments.Reactions);
                    if (!reacted.Succeeded) return reacted;
                    for (int slot = 0; slot < BattleState.SlotCount; slot++) aggregate[slot] = battle.Damage[slot];
                }
                var apply = new CombatCommand(CombatOperation.ApplyDamage);
                var application = Execute(world, apply, executor); if (!application.Succeeded) return application;
                for (int slot = 0; slot < BattleState.SlotCount; slot++)
                {
                    action.Impact[slot]=aggregate[slot];
                    if (aggregate[slot].Type!=-1 && battle[slot].Filled && battle[slot].Hp<=0) action.DefeatedMask|=(ushort)(1<<slot);
                }
                battle.DefeatedMask |= action.DefeatedMask;
                battle.Records.CommitTotals(action.Impact);   // 80085c88 -> 80085454
                if (queue.Program == BattleProgram.PlayerTechnique && participant.Slot < 3) PublishCommitted(battle, participant, in action);
                if (participant.Slot < 3 && !participant.Mounted && action.DamageRecord < 7 && actor.Proficiency[action.DamageRecord] < 65000)
                    actor.Proficiency[action.DamageRecord] = (actor.Proficiency[action.DamageRecord] + actor.LearningRate + actor.LearningModifier) & 0xffff;
            }
            AppendReaction(battle);
            queue.PlanCompleted = queue.PlanRequested; return CommandResult.Success;
        }
        if (arguments.Operation == CombatOperation.AdvanceTurn)
        {
            // 80070eb0(0) -> 801e879c: the battle loop calls the formation's event program (when it has one, 800c3d48) at its
            // call sites; the call runs the event until its next OP22 while the battle waits (CombatActive false). A halted
            // event returns at once (801e87d0), so the turn goes on.
            static bool OfferEvent(BattleState battle)
            {
                if (battle.Script is not { EventInstalled: true, Halted: false } script) return false;
                script.CombatActive = false; return true;
            }
            var cycle = battle.Cycle; var timing = battle.Timing; var queue = battle.Queue;
            for (int transitions = 0; transitions < 128; transitions++)
            {
                int slot = cycle.Slot;
                if (cycle.Stage == TurnStage.Start)
                {
                    battle.Phase = BattlePhase.Initializing; timing.Enabled = false;
                    timing.InitializeRequested = checked(timing.InitializeRequested + 1); cycle.Stage = TurnStage.Initialized; return CommandResult.Success;
                }
                if (cycle.Stage == TurnStage.Initialized)
                {
                    if (timing.InitializeCompleted != timing.InitializeRequested) return CommandResult.Success;
                    cycle.Stage = TurnStage.Check; continue;
                }
                if (cycle.Stage == TurnStage.Check)
                {
                    // 800713ac..800713cc: the main loop leaves when the event ended the battle (OP37 801e74b8: 800d2fc4 and
                    // the end byte 800c48ea = 1), which battle end treats as a victory.
                    if (battle.Script is { EndRequested: true })
                    {
                        battle.Rewards.ResultCode = 1; battle.Phase = BattlePhase.Victory; timing.Enabled = false; cycle.Result = BattlePhase.Victory; cycle.Stage = TurnStage.Finished; return CommandResult.Success;
                    }
                    for (int side = 0; side < 2; side++)
                    {
                        bool alive = false;
                        foreach (int candidate in side == 0 ? cycle.Party : cycle.Enemies)
                            if (battle[candidate].Filled && !battle[candidate].Hidden && battle[candidate].Hp > 0 && ((candidate<3 || !battle[candidate].Mounted ? battle[candidate].Character.Status7c : battle[candidate].Character.Gear.Status7c)&0xc000)==0) { alive = true; break; }
                        if (alive) continue;
                        var outcome = side == 0 ? BattlePhase.Defeat : BattlePhase.Victory;
                    if(outcome==BattlePhase.Defeat)battle.Rewards.ResultCode=0x81;
                        battle.Phase = outcome; timing.Enabled = false; cycle.Result = outcome; cycle.Stage = TurnStage.Finished; return CommandResult.Success;
                    }
                    // 800723e0: while 800d39e0 is set the main loop plays the follow-up turns instead of choosing the next actor.
                    if (battle.Decisions.FollowUpMask != 0) { cycle.Stage = TurnStage.FollowUp; continue; }
                    battle.Phase = BattlePhase.Waiting; timing.Enabled = true;
                    cycle.TimeSeen = timing.Completed; cycle.Stage = TurnStage.Time; return CommandResult.Success;
                }
                if (cycle.Stage == TurnStage.FollowUp)
                {
                    // 80072324: for each slot 3..10 in 800d39e0 the pass first clears 100h bytes at its caller's s2 (8007235c),
                    // then revives the slot and plays a turn. No routine between the field main loop and this pass sets s2:
                    // 8007954c, 8001996c, 80019acc, the battle mode 8001b6c4, the main loop 80070f40 (its own s2 store,
                    // 800713f4, comes after its loop) and 800723e0; every later mode runs nested under the field loop's
                    // 8007954c -> 80019acc. So s2 is the field loop's -1 (8007816c) and the clear writes ffffffffh and then
                    // 0..feh, the kernel's low RAM with the exception vector at 80h: retail does not survive it. A mask
                    // without slots 3..10 plays nothing and the main loop asks again (800723e0), so no turn follows.
                    int mask = battle.Decisions.FollowUpMask;
                    for (int follower = 3; follower < BattleState.SlotCount; follower++)
                        if ((mask >> follower & 1) != 0)
                            return new(false, $"80072324: the follow-up pass (800d39e0 = {mask:x}, slot {follower}) clears 100h bytes at its caller's s2, the field main loop's -1 (8007816c): ffffffffh and 0..feh, the kernel's exception vector; retail does not survive it.");
                    cycle.Stage = TurnStage.Check; return CommandResult.Success;
                }
                if (cycle.Stage == TurnStage.Time)
                {
                    if (timing.Completed <= cycle.TimeSeen) return CommandResult.Success;
                    timing.Enabled = false; timing.SelectRequested = checked(timing.SelectRequested + 1); cycle.Stage = TurnStage.Selected; return CommandResult.Success;
                }
                if (cycle.Stage == TurnStage.Selected)
                {
                    if (timing.SelectCompleted != timing.SelectRequested) return CommandResult.Success;
                    slot = timing.ActiveSlot;
                    if (slot < 0) { cycle.Stage = TurnStage.Check; continue; }
                    if ((uint)slot >= BattleState.SlotCount) return new(false, "Invalid active combat participant.");
                    var selected = battle[slot];
                    if (!selected.Filled || selected.Hp <= 0) { selected.ReadinessReady = -1; cycle.Stage = TurnStage.Check; continue; }
                    battle.StatusExpiration.Target = selected; battle.StatusExpiration.Requested = checked(battle.StatusExpiration.Requested + 1);
                    cycle.Slot = slot; cycle.Stage = TurnStage.Status; return CommandResult.Success;
                }
                if (cycle.Stage == TurnStage.Finished) return CommandResult.Success;
                if ((uint)slot >= BattleState.SlotCount) return new(false, "Invalid active combat participant.");
                var participant = battle[slot];
                if (cycle.Stage == TurnStage.Status)
                {
                    if (battle.StatusExpiration.Completed != battle.StatusExpiration.Requested) return CommandResult.Success;
                    battle.Phase = slot < 3 ? BattlePhase.Player : BattlePhase.Enemy; cycle.Requested = checked(cycle.Requested + 1);
                    var actor = participant.Character;
                    // 80071c50: every turn starts with the hit mask 800d2c94 clear (a skipped turn's post pass finds no one hit).
                    battle.PlayerHitMask = 0; cycle.Kind = TurnKindOf(participant);
                    // 80071b9c: the name labels count from 1; 80071bd8: the turn's running result totals start over (80085350);
                    // 80071c20: the action record index 0.
                    battle.Records.BeginTurn();
                    // 80071bc4: no condition message yet.
                    battle.ConditionMessage = 0; battle.Message.Stage = BattleMessage.Step.None;
                    if (slot < 3 && cycle.Kind == TurnKind.Skipped)
                    {
                        // 80072064 / 80072080 -> 800720f8: no command phase, so no count (800720a8) and no AP stock.
                        cycle.Completed = cycle.Requested; cycle.Stage = TurnStage.Active; continue;
                    }
                    // The automatic turn (80080c94) is played by the encounter (ChooseAutomaticCommand); none of the command
                    // phase's setup (8007ff14, 80085e78) runs for it.
                    if (slot < 3 && cycle.Kind == TurnKind.Command)
                    {
                        // 8008060c -> 8009ab00: the command phase clears the defending bit (enemies keep theirs).
                        actor.EntityFlags &= 254;
                        // 800802f8..800804e8: the slot's command table from +7ah and the character's entries.
                        participant.CommandTable = CommandTable(world, participant);
                        battle.RemainingAp = actor.ApPerTurn; battle.Chain = 0; battle.FormationCommitted = false; battle.InputCount = 0; battle.DeathblowsTriggered = 0;
                        // Retail 80085e78/8008024c clear the Gear input state; 8009a2d4 latches the attack level.
                        battle.GearStep = 0; battle.GearTier = -1; battle.GearTurnLevel = participant.AttackLevel;
                        if (participant.Mounted && (actor.Gear.Fuel & 0xffff) == 0)
                        {
                            // 8007ff14 -> 8009a5ec..8009a618: a Gear turn with an empty tank ends the Booster.
                            // The rebalanced program clears Gear +82h bit 8000h alone (8009a5f4..8009a608).
                            var gear = actor.Gear;
                            if (battle.Program.BoosterLampStatus82) gear.Status82 &= 0x7fff;
                            else (gear.Status80, actor.Status84) = EmptyTankBooster(gear.Fuel, gear.Status80, actor.Status84);
                        }
                        if (participant.Mounted && participant.AttackLevel == 4)
                        {
                            // 8009a63c..8009a6ac: at level 4 the turn counts entity +162h down; at zero the Gear loses +80h bit
                            // 4000h, the level (+148h) and the Hyper gauge (entity +54h) return to 0.
                            participant.Mode4Turns = (participant.Mode4Turns - 1) & 255;
                            if (participant.Mode4Turns == 0) { actor.Gear.Status80 &= 0xbfff; participant.AttackLevel = 0; participant.HyperGauge = 0; }
                        }
                        else if (participant.Mounted && participant.AttackLevel == 3 && world.AdvancedDeathblows)
                        {
                            // 8009a6cc..8009a794: with 8006f8ea bit 4000h set, rand() % 100 (8003fa38) below the Infinity chance the
                            // same call latched for the panel (8009a45c..8009a52c, GearCommandPanel.Latch: zero below pilot level 50)
                            // enters mode 4: Gear +80h |= 4000h, entity +162h = 3 turns (6 when entity +32h has bit 40h,
                            // 8009a75c..8009a784), entity +148h + 1.
                            var gearState = actor.Gear;
                            if (!GearCommandPanel.Latch(out var panel, slot, gearState.Status7c, BoosterWord(battle, gearState), unchecked((int)gearState.Fuel), unchecked((int)gearState.MaxFuel), 0, 0, 0, 0, 0, 0, 0,
                                    unchecked((uint)gearState.Hp), unchecked((uint)gearState.MaxHp), participant.HyperGauge, world.AdvancedDeathblows, actor.Level, gearState.Id, participant.AttackLevel))
                                return new(false, $"8009a484: Gear max HP {gearState.MaxHp} below 10 divides by zero in the Infinity chance.");
                            if (Roll(world) % 100 < panel.InfinityChance)
                            {
                                gearState.Status80 |= 0x4000;
                                participant.Mode4Turns = (actor.Status32 & 0x40) != 0 ? 6 : 3;
                                participant.AttackLevel = (participant.AttackLevel + 1) & 255;
                            }
                        }
                    }
                    else if (slot >= 3)
                    {
                        // A skipped enemy turn still decides (800799c8, 80071ca8); the encounter drops the plan unplayed.
                        battle.Decisions.ReadySlot = -1; battle.Decisions.TurnSlot = slot;
                        queue.ExpectedActor = participant; queue.ExpectedProgram = BattleProgram.Turn; queue.Requested = checked(queue.Requested + 1);
                    }
                    cycle.Stage = TurnStage.Active; return CommandResult.Success;
                }
                if (cycle.Stage == TurnStage.Active)
                {
                    if (slot >= 3)
                    {
                        if (queue.Completed != queue.Requested) return CommandResult.Success;
                        // 80071964 / 80071ae0 (80071dfc..80071e04): the condition message.
                        if (!battle.Message.Advance(battle.ConditionMessage, (battle.PlayerHitMask & battle.DefeatedMask) != 0)) return CommandResult.Success;
                        // 80071e14: the enemy's turn played; the event is called before the turn ends (80072158).
                        cycle.Completed = cycle.Requested; cycle.Stage = TurnStage.Finish; if (OfferEvent(battle)) return CommandResult.Success; continue;
                    }
                    if (cycle.Completed != cycle.Requested) return CommandResult.Success;
                    // 800720f8 / 80072100: the condition message.
                    if (!battle.Message.Advance(battle.ConditionMessage, (battle.PlayerHitMask & battle.DefeatedMask) != 0)) return CommandResult.Success;
                    if (cycle.Kind != TurnKind.Skipped) CommandPhaseReturned(world, battle);
                    if (cycle.Kind == TurnKind.Command && battle.FormationCommitted) participant.Character.ApStock = Math.Min(28, (participant.Character.ApStock + battle.RemainingAp) & 255);
                    // 80072110: the party member's turn played; the event is called before the hit enemies' programs (80079c24).
                    cycle.PostIndex = 0; cycle.Stage = TurnStage.Post; if (OfferEvent(battle)) return CommandResult.Success; continue;
                }
                if (cycle.Stage == TurnStage.PostWait)
                {
                    if (queue.Completed != queue.Requested) return CommandResult.Success;
                    // 80079db0: each hit enemy's program played (80079778); the event is called after it.
                    cycle.Stage = TurnStage.Post; if (OfferEvent(battle)) return CommandResult.Success; continue;
                }
                if (cycle.Stage == TurnStage.Post)
                {
                    if (cycle.PostIndex >= cycle.Enemies.Length) { cycle.Stage = TurnStage.Finish; continue; }
                    int enemy = cycle.Enemies[cycle.PostIndex++]; var target = battle[enemy];
                    // 80079c24: every enemy is visited; the hit byte (800c3d1a) and the end-of-turn flag (800c3d19) are tested
                    // as they stand, so an enemy that took another's programs (CopyEnemy) runs the copied one.
                    if ((battle.PlayerHitMask & (1 << enemy)) == 0 || !target.Filled || !target.EndTurnProgram || target.Hp <= 0 && (target.Character.Status34 & 0x800) == 0) continue;
                    battle.Phase = BattlePhase.PlayerEnd; battle.Decisions.ReadySlot = -1; battle.Decisions.ReadyProgram = BattleProgram.None; battle.Decisions.EndTurnSlot = enemy;
                    queue.ExpectedActor = target; queue.ExpectedProgram = BattleProgram.EndTurn; queue.Requested = checked(queue.Requested + 1);
                    cycle.Stage = TurnStage.PostWait; return CommandResult.Success;
                }
                if (cycle.Stage == TurnStage.Finish)
                {
                    // 80072178..800721c8: every slot's current target is chosen again (800841e0) and its side byte set (80085310).
                    for (int each = 0; each < BattleState.SlotCount; each++)
                    {
                        var p = battle[each]; if (!p.Filled) continue;
                        // The opposing side's slots are walked in place (an unfilled slot is skipped by the priority rule).
                        var chosen = PrioritizeTargets(battle, p, each < 3 ? cycle.Enemies : cycle.Party); if (!chosen.Succeeded) return chosen;
                        p.CurrentTarget = battle.Priority.Default;
                        p.Side = (uint)p.CurrentTarget < BattleState.SlotCount && (ushort)Math.Round(battle[p.CurrentTarget].Home.X * 64) < (ushort)Math.Round(p.Home.X * 64);
                    }
                    var tick = TurnEndStatus(world, battle, participant, executor); if (!tick.Succeeded) return tick;
                    // 80072238: the end poses (800bfe48) run before the turn's reload; the presenter completes them.
                    if (battle.TurnEnd.Presented) { battle.TurnEnd.Requested = checked(battle.TurnEnd.Requested + 1); cycle.Stage = TurnStage.Poses; return CommandResult.Success; }
                    cycle.Stage = TurnStage.Poses;
                }
                if (cycle.Stage == TurnStage.Poses)
                {
                    if (battle.TurnEnd.Requested != battle.TurnEnd.Completed) return CommandResult.Success;
                    if (!participant.Filled || participant.Hp <= 0) { participant.ReadinessReady = -1; cycle.Stage = TurnStage.Check; continue; }
                    timing.ReloadCompletedSlot = -1; timing.ReloadTarget = participant; cycle.Stage = TurnStage.Reloaded; return CommandResult.Success;
                }
                if (cycle.Stage == TurnStage.Reloaded)
                {
                    if (timing.ReloadCompletedSlot != slot) return CommandResult.Success;
                    participant.Readiness = participant.ReadinessSaved = timing.ReloadValue; participant.ReadinessReady = 0;
                    cycle.Stage = TurnStage.Check; continue;
                }
                return new(false, "Invalid combat turn stage.");
            }
            return new(false, "Combat turn progression exceeds its execution bound.");
        }
        if (arguments.Operation==CombatOperation.AttemptEscape)
        {
            var actor=arguments.Attacker;var cycle=battle.Cycle;
            if (actor==null || actor.Slot is <0 or >2 || !ReferenceEquals(battle[actor.Slot],actor) || cycle.Slot!=actor.Slot || battle.Phase!=BattlePhase.Player || cycle.Stage!=TurnStage.Active || cycle.Requested==cycle.Completed || battle.Queue.Requested!=battle.Queue.Completed || battle.FormationCommitted || !actor.Filled || actor.Hp<=0 || (actor.Status7c&0x8000)!=0 || (actor.CommandTable&0x80)!=0) return new(false,"The current player cannot attempt escape.");
            // 8009a9d0..8009a9e4: the escape roll first clears the last attack's record index 800d2caa (block +5fc2h).
            battle.LastAttack=battle.LastAttack with { Record=0 };
            uint seed=world.NextSeed();
            battle.EscapeRoll=(int)((seed>>16)&32767)%100;battle.EscapeSucceeded=battle.EscapeRoll<50;battle.Timing.Enabled=false;
            // 800835b4: a successful escape sets the end byte (0x40) and closes the command phase like any other, so it counts.
            if (battle.EscapeSucceeded) { battle.Phase=cycle.Result=BattlePhase.Escaped;cycle.Stage=TurnStage.Finished;battle.Rewards.ResultCode=0x40;CommandPhaseReturned(world,battle); }
            else cycle.Completed=cycle.Requested;
            return CommandResult.Success;
        }
        if (arguments.Operation == CombatOperation.BeginDecision)
        {
            Array.Clear(battle.Decisions.Contexts); battle.Decisions.Plan.Clear(); battle.Decisions.ReactionEndsTurn = false; return CommandResult.Success;
        }
        if (arguments.Operation == CombatOperation.AppendAction)
        {
            int cursor = arguments.Cursor;
            if ((uint)cursor >= 32 || cursor != battle.Decisions.Plan.Count) return new(false, "Invalid enemy action cursor.");
            if (arguments.ActionKind == BattleActionKind.End) return CommandResult.Success;
            var row = battle.Decisions.Contexts;
            var appended = new BattleAction(arguments.ActionKind, row[cursor,1], unchecked((sbyte)row[cursor,arguments.ActionKind==BattleActionKind.Animation?4:2]), row[cursor,3], unchecked((short)(row[cursor,4] | row[cursor,5] << 8)), row[cursor,6] | row[cursor,7] << 8, row[cursor,4]);
            // 80078658: a name row takes the next label while the counter is below 9; 8007887c: a hide row the label rendered last.
            // 8007893c: an attack (80078998) or ability (800791fc) row with a name byte (+3) first builds a name row of its own.
            var labels = battle.Records;
            if (arguments.ActionKind == BattleActionKind.ShowName || arguments.ActionKind is BattleActionKind.Attack or BattleActionKind.PrepareAbility && appended.Name != 0)
                appended.Label = labels.NameLabels < 9 ? labels.NameLabels++ : -1;
            else if (arguments.ActionKind == BattleActionKind.HideName) appended.Label = labels.NameLabels - 1;
            battle.Decisions.Plan.Add(appended);
            return CommandResult.Success;
        }
        if (arguments.Operation == CombatOperation.SetHidden)
        {
            // Retail 8007e154 (enemy command 63) stores its operand in the acting enemy's placement byte
            // 800c3eb7. With bit 0x80 it calls the row move 80087edc(slot,slot), which returns at its
            // first test because both rows are the same. Otherwise 800883ac removes the enemy from its
            // formation row (800d301c + (row + 8 + 16*mounted)*4): the count is decremented without a
            // guard and the member bit (800c3eb5) is cleared.
            var participant = arguments.Attacker;
            if (participant == null || participant.Slot < 3 || !ReferenceEquals(battle[participant.Slot], participant) || !participant.Filled || (uint)arguments.Group > 255) return new(false, "Invalid enemy participant.");
            participant.HiddenState = (byte)arguments.Group;
            if ((arguments.Group & 0x80) == 0 && !battle.LeaveRow(participant, participant.Mounted)) return new(false, "The enemy has no formation row to leave.");
            return CommandResult.Success;
        }
        if (arguments.Operation is CombatOperation.ChooseTarget or CombatOperation.ChooseHiddenEnemy or CombatOperation.ChooseMatchingLoadout or CombatOperation.CountRow or CombatOperation.SelectPartyRow)
        {
            var participant = arguments.Attacker;
            if (participant == null || participant.Slot < 3 || !ReferenceEquals(battle[participant.Slot], participant) || !participant.Filled) return new(false, "Invalid enemy participant.");
            var memory = battle.Decisions.Enemies[participant.Slot - 3];
            if (arguments.Operation == CombatOperation.ChooseTarget)
            {
                if ((uint)arguments.Variable >= memory.Words.Length) return new(false, "Invalid enemy word variable.");
                int row = participant.Row, eligible = 0, tested = 0, selected = 0;
                for (int slot = 0; slot < 3; slot++)
                {
                    var target = battle[slot]; if (!target.Filled) continue; var actor = target.Character;
                    if (target.Hidden || (actor.Status7c & 0xc002) != 0 || target.Mounted != arguments.Mounted || !arguments.AllowProtected && (actor.Status84 & 0x20) != 0) continue;
                    if (arguments.TargetRow == TargetRow.Same && target.Row != row || arguments.TargetRow == TargetRow.Other && target.Row == row) continue;
                    eligible |= 1 << slot;
                }
                uint seed = world.RandomSeed;
                for (int draws = 0; ; draws++)
                {
                    if (draws >= 4096) return new(false, "Enemy target selection exceeds its draw bound.");
                    seed = world.NextSeed(); int bit = 1 << ((int)((seed >> 16) & 255) % 3);
                    if ((eligible & bit) != 0) { selected = bit; break; }
                    tested |= bit; if (tested == 7) break;
                }
                memory.Words[arguments.Variable] = unchecked((ushort)selected); return CommandResult.Success;
            }
            if (arguments.Operation is CombatOperation.ChooseHiddenEnemy or CombatOperation.ChooseMatchingLoadout)
            {
                if ((uint)arguments.Variable >= memory.Words.Length) return new(false, "Invalid enemy word variable.");
                bool matching=arguments.Operation==CombatOperation.ChooseMatchingLoadout;
                Span<int> candidates = stackalloc int[11]; int candidateCount = 0;
                for (int slot = matching?0:3; slot < BattleState.SlotCount; slot++)
                {
                    // 8007d1dc (54) rejects any non-zero placement byte; 8007d3d0 (56) requires its bit 0x80.
                    var target = battle[slot]; if (!target.Filled || (matching ? target.Hidden : !target.Reserve)) continue;
                    var actor = target.Character;
                    if(matching) {if((actor.Status7c&0xc000)!=0 || actor.CommandLoadout!=arguments.Group)continue;}
                    else if ((actor.Status7c & 0xc002) != 0 || !arguments.AllowProtected && (actor.Status84 & 0x20) != 0) continue;
                    candidates[candidateCount++] = slot;
                }
                // The source range RNG returns zero without drawing for a singleton.
                int pick = 0;
                if (candidateCount > 1)
                {
                    world.NextSeed();
                    pick = (int)((world.RandomSeed >> 16) & 255) % candidateCount;
                }
                memory.Words[arguments.Variable] = candidateCount == 0 ? (ushort)0 : (ushort)(1 << candidates[pick]);
                return CommandResult.Success;
            }
            if(arguments.Operation==CombatOperation.SelectPartyRow)
            {
                if((uint)arguments.Variable>=memory.Words.Length || (uint)arguments.WordVariable>=memory.Words.Length)return new(false,"Invalid enemy row-mask operands.");
                int sourceMask=memory.Words[arguments.WordVariable],anchor=11,selected=0;
                for(int slot=0;slot<BattleState.SlotCount;slot++)if((sourceMask&(1<<slot))!=0){anchor=slot;break;}
                int row=anchor==11?battle.SentinelRow:battle[anchor].Row;
                for(int slot=0;slot<3;slot++)
                {
                    var target=battle[slot];
                    if(target.Filled && !target.Hidden && (target.Character.Status7c&0xc000)==0 && target.Row==row)selected|=1<<slot;
                }
                memory.Words[arguments.Variable]=(ushort)selected;return CommandResult.Success;
            }
            // CountRow reads a word mask and writes a byte. Their source addresses are distinct.
            if ((uint)arguments.WordVariable >= memory.Words.Length || (uint)arguments.Variable >= memory.Bytes.Length) return new(false, "Invalid enemy variable.");
            int mask = memory.Words[arguments.WordVariable], first = 11, count = 0;
            for (int slot = 0; slot < BattleState.SlotCount; slot++) if ((mask & (1 << slot)) != 0) { first = slot; break; }
            int selectedRow = first == 11 ? battle.SentinelRow : battle[first].Row;
            // 8007cfb8 (50) tests enemy slots 3..10; its twin 8007cea4 (4f) tests party slots 0..2.
            // Both use 8007a628(slot,0) and the row byte 800c3eb4.
            for (int slot = arguments.Party ? 0 : 3; slot < (arguments.Party ? 3 : BattleState.SlotCount); slot++)
            {
                var target = battle[slot]; if (!target.Filled) continue; var actor = target.Character;
                if (!target.Hidden && (actor.Status7c & 0xc002) == 0 && (actor.Status84 & 0x20) == 0 && target.Row == selectedRow) count++;
            }
            memory.Bytes[arguments.Variable] = unchecked((byte)count); return CommandResult.Success;
        }
        if (arguments.Operation == CombatOperation.NavigateTarget)
        {
            var state = battle.Navigation;
            if ((uint)state.Current >= BattleState.SlotCount || (uint)state.Direction > 3) return new(false, "Invalid target navigation input.");
            int selected = Navigate(battle, state.Order, state.Current, state.Direction);
            if (selected < 0) return new(false, "Invalid target navigation participant.");
            state.Selected = selected; state.Completed = state.Requested; return CommandResult.Success;
        }
        if (arguments.Operation == CombatOperation.PrioritizeTargets)
        {
            var participant = arguments.Attacker;
            if (participant == null || arguments.Targets == null || arguments.Targets.Length > 12) return new(false, "Invalid priority participants.");
            Span<int> slots = stackalloc int[arguments.Targets.Length];
            for (int index = 0; index < slots.Length; index++)
            {
                var target = arguments.Targets[index];
                if (!ReferenceEquals(battle[target.Slot], target)) return new(false, "Target belongs to another encounter.");
                slots[index] = target.Slot;
            }
            return PrioritizeTargets(battle, participant, slots);
        }
        if (arguments.Operation == CombatOperation.TickReadiness)
        {
            // 8007171c runs inside the HUD tick 8008a9c0 (once per vertical blank, BattleFrameClock.HudTicks) only in HUD
            // mode 1 (800c3e4c, 8008a9c8..8008aa18 -> 8008a274), and steps only while 800d3298 is set.
            if (battle.Timing.Enabled && battle.Script is not { CameraMode: not 1 })
                for (int slot = 0; slot < BattleState.SlotCount; slot++)
                {
                    var participant = battle[slot]; if (!participant.Filled || participant.ReadinessReady != 0) continue;
                    var actor = participant.Character;
                    // The rebalanced program reads the entity's Gear +82h (+126h) in place of +84h (80071770).
                    int step = (((battle.Program.ReadinessBoosterStatus82 ? actor.Gear.Status82 : actor.Status84) | actor.Status86) & 0x8000) != 0 ? 2 : 1;
                    int status = actor.Status7c;
                    if ((status & 0x1000) != 0)
                    {
                        int half = participant.ReadinessHalf ^ 1; participant.ReadinessHalf = half & 0xffff;
                        if (half != 0) continue;
                    }
                    if ((status & 0x2000) != 0)
                    {
                        int stop = (actor.StopTicks - step) & 255; actor.StopTicks = stop;
                        if (stop == 0) actor.Status7c = status & 0xdfff;
                        continue;
                    }
                    if ((status & 0x80) != 0 || (actor.Status80 & 0x1000) != 0) continue;
                    int remaining = unchecked((short)(participant.Readiness - step));
                    participant.Readiness = Math.Max(0, remaining);
                    if (remaining <= 0) participant.ReadinessReady = 1;
                }
            battle.Timing.Completed = battle.Timing.Requested; return CommandResult.Success;
        }
        if (arguments.Operation == CombatOperation.SelectReady)
        {
            var timing = battle.Timing; int cursor = timing.Cursor;
            if ((uint)cursor >= BattleState.SlotCount) return new(false, "Invalid battle turn cursor.");
            for (int i = 0; i < BattleState.SlotCount; i++) if ((uint)timing.Order[i] >= BattleState.SlotCount) return new(false, "Invalid battle turn participant.");
            if (timing.ForcedActor != 0)
            {
                // Retail 800723f4..80072454: a combatant named through 800d2dc0 becomes the current actor
                // before the order is walked; its ready flag is set, its readiness counter cleared and the
                // order cursor left where it was.
                int forced = timing.ForcedActor - 1;
                if ((uint)forced >= BattleState.SlotCount || !battle[forced].Filled) return new(false, "An enemy decision named a turn for an absent combatant.");
                timing.ForcedActor = 0; battle[forced].ReadinessReady = 1; battle[forced].Readiness = 0; timing.ActiveSlot = forced;
                timing.SelectCompleted = timing.SelectRequested; return CommandResult.Success;
            }
            timing.ActiveSlot = -1;
            for (int offset = 0; offset < BattleState.SlotCount; offset++)
            {
                int index = (cursor + offset) % BattleState.SlotCount, slot = timing.Order[index];
                if (battle[slot].ReadinessReady != 1) continue;
                timing.ActiveSlot = slot; timing.Cursor = (index + 1) % BattleState.SlotCount; break;
            }
            timing.SelectCompleted = timing.SelectRequested; return CommandResult.Success;
        }
        if (arguments.Operation == CombatOperation.ReloadReadiness)
        {
            var participant = arguments.Target;
            if (participant == null || !ReferenceEquals(battle[participant.Slot], participant) || !participant.Filled) return new(false, "Invalid battle turn participant.");
            if (!ReloadValue(world, battle, participant, out int reload, out var reloadError)) return new(false, reloadError);
            battle.Timing.ReloadValue = reload;
            battle.Timing.ReloadCompletedSlot = participant.Slot; battle.Timing.ReloadTarget = null; return CommandResult.Success;
        }
        if (arguments.Operation == CombatOperation.ReloadAllReadiness)
        {
            // Enemy command 74 (8007e934 -> 80078508): the reload loop alone. The turn order, its
            // cursor, the clock and the pending end-of-turn reload request are not touched.
            return ReloadAll(world, battle, out var reloadAllError) ? CommandResult.Success : new(false, reloadAllError);
        }
        if (arguments.Operation == CombatOperation.InitializeReadiness)
        {
            var timing = battle.Timing; timing.Enabled = false; timing.Cursor = 0;
            if (!ReloadAll(world, battle, out var initializeError)) return new(false, initializeError);
            uint seed = world.RandomSeed; int used = 0, draws = 0, count = 0;
            while (count < BattleState.SlotCount)
            {
                if (++draws > 32768) return new(false, "Battle turn permutation exceeds its execution bound.");
                seed = world.NextSeed(); int slot = (int)((seed >> 16) & 255) % BattleState.SlotCount;
                if ((used & (1 << slot)) != 0) continue;
                used |= 1 << slot; timing.Order[count++] = slot;
            }
            world.RandomSeed = seed; int minimum = 65535;
            for (int slot = 0; slot < BattleState.SlotCount; slot++)
            {
                var participant = battle[slot]; if (!participant.Filled) continue;
                if (slot >= 3 && (participant.Character.Status34 & 0x200) != 0) participant.Readiness = participant.ReadinessSaved = 1;
                minimum = Math.Min(minimum, participant.Readiness);
            }
            for (int slot = 0; slot < BattleState.SlotCount; slot++)
                if (battle[slot].Filled) battle[slot].Readiness = (battle[slot].Readiness - minimum + 1) & 0xffff;
            timing.InitializeCompleted = timing.InitializeRequested; return CommandResult.Success;
        }
        if (arguments.Operation == CombatOperation.StatusDuration)
        {
            var caster = arguments.Attacker; var recipient = arguments.Target;
            if (caster == null || recipient == null || !ReferenceEquals(battle[caster.Slot], caster) || !ReferenceEquals(battle[recipient.Slot], recipient) || !caster.Filled || !recipient.Filled)
                return new(false, "Invalid status participant.");
            var modifier = arguments.ModifierTarget;
            if (arguments.Group is 5 or 7 or 9 && StatusTimerIndex(battle.Program, arguments.Group, arguments.Mask) >= 0 && (modifier == null || !ReferenceEquals(battle[modifier.Slot], modifier) || !modifier.Filled)) return new(false, "Invalid status modifier participant.");
            SetStatusDuration(battle.Program, caster, recipient, modifier, arguments.Group, arguments.Mask, arguments.Duration);
            if (arguments.Completion != null) arguments.Completion.Completed = arguments.Completion.Requested;
            return CommandResult.Success;
        }
        if (arguments.Operation == CombatOperation.ExpireStatus)
        {
            var participant = arguments.Target;
            if (participant == null || !ReferenceEquals(battle[participant.Slot], participant) || !participant.Filled) return new(false, "Invalid status participant.");
            var actor = participant.Character; int expired = 0;
            // Retail 800998d0: a mounted participant runs only the Gear routine and reports no notice.
            if (participant.Mounted) { ExpireGearStatus(actor); battle.StatusExpiration.ExpiredMask = 0; battle.StatusExpiration.Completed = battle.StatusExpiration.Requested; return CommandResult.Success; }
            for (int index = 1; index <= 13; index++)
            {
                int active = index == 1 ? actor.Status7c : index <= 3 ? actor.Status80 : index <= 8 ? actor.Status84 : index <= 11 ? actor.Status88 : actor.Status8c;
                int mask = index switch { 1 or 2 or 7 or 11 => 0x1000, 3 or 8 => 0x800, 4 or 9 => 0x8000, 5 or 10 => 0x4000, 6 => 0x2000, 12 => 0xf000, _ => 0xf00 };
                int passive = index <= 3 ? 0 : index <= 8 ? actor.Status86 : index <= 11 ? actor.Status8a : actor.Status8e;
                if ((active & mask) == 0 || (passive & mask) != 0) continue;
                int remaining = (actor.StatusTimers[index - 1] - 1) & 255; actor.StatusTimers[index - 1] = remaining;
                if (remaining != 0) continue;
                active &= 65535 ^ mask;
                if (index == 1) actor.Status7c = active;
                else if (index <= 3) actor.Status80 = active;
                else if (index <= 8) actor.Status84 = active;
                else if (index <= 11) actor.Status88 = active;
                else actor.Status8c = active;
                expired |= 1 << (15 - index);
                if (index == 3) actor.CommandsEnabled &= 0xffdf;
            }
            battle.StatusExpiration.ExpiredMask = expired; battle.StatusExpiration.Completed = battle.StatusExpiration.Requested;
            return CommandResult.Success;
        }
        if(arguments.Operation==CombatOperation.Status)
        {
            // Retail result kind 2 (80095a78): 80097964(accuracy, group, mask), then 800995a0 always stores the
            // duration (5 when record flag 4000h is set, else the power byte). Without flag 4000h a selector that
            // did not apply publishes miss type 6.
            if(!TryParticipants(battle,arguments,out var attacker,out var target))return new(false,"Invalid combat participant.");
            if(((arguments.AttackFlags&~0x4480)!=0 && arguments.AttackFlags is not (0x0101 or 0x8101)) || arguments.Group is < 0 or > 255 || arguments.Mask is < 0 or > 0xffff)return new(false,"Unconverted original status selector.");
            ClearDamage(battle);
            bool applied=ApplyStatusSelector(world,battle,target,arguments.Accuracy,arguments.Group,arguments.Mask);
            // The rebalanced kind 2 (800959b0) takes flags 480h for the fixed duration, read from +12h.
            bool rebalancedStatus=battle.Program.FootEffectsRebalanced;
            bool fixedDuration=(arguments.AttackFlags&(rebalancedStatus?0x480:0x4000))!=0;
            var duration=executor.ExecuteChild(world,new CombatCommand(CombatOperation.StatusDuration,attacker,target,Group:arguments.Group,Mask:arguments.Mask,Duration:fixedDuration?(rebalancedStatus?arguments.Duration&255:5):arguments.Power&255,ModifierTarget:target));
            if(!duration.Succeeded)return duration;
            if(!fixedDuration && !applied)battle.Damage[target.Slot].Type=6;
            return CommandResult.Success;
        }
        if(arguments.Operation==CombatOperation.ClearStatus)
        {
            // Retail result kind 5 (80095bac). The recipient is always the entity record itself
            // (800c3e34), on foot or mounted, and the roll is always drawn.
            if(!TryParticipants(battle,arguments,out _,out var target))return new(false,"Invalid combat participant.");
            ClearDamage(battle);
            uint seed=world.NextSeed();
            if(arguments.Accuracy<(int)((seed>>16)&32767)%100){battle.Damage[target.Slot].Type=6;return CommandResult.Success;}
            var actor=target.Character;int mask=arguments.Mask;
            if((mask&0x80)!=0)actor.Status7c&=0xc000;
            if((mask&0x40)!=0){actor.Status80=0;actor.CommandsEnabled&=0xffdf;}
            if((mask&0x20)!=0)actor.Status84=0;
            if((mask&0x10)!=0)actor.Status88=0;
            if((mask&0x08)!=0)actor.Status8c=0;
            return CommandResult.Success;
        }
        if(arguments.Operation is CombatOperation.Healing or CombatOperation.ResourceDamage or CombatOperation.Recovery or CombatOperation.GearRepair or CombatOperation.GearFrameRepair or CombatOperation.GearEtherRepair)
        {
            if(!TryParticipants(battle,arguments,out var attacker,out var target))return new(false,"Invalid combat participant.");
            ClearDamage(battle);
            ref var packet=ref battle.Damage[target.Slot];var a=attacker.Character;var t=target.Character;
            if(arguments.Operation==CombatOperation.Recovery)
            {
                // Retail 800957d8..80095818: a recipient of command loadout 2 (entity +56h) first gets 8009ac48(slot, 1), which
                // acts only for an ether record (flag 100h, 8009ac5c..8009ac6c): with the recipient's entity +88h bit 400h on
                // foot (8009acb4) the descriptors of its on-foot records 22 and 24..32 become 2000h (8009ad4c..8009ad84, as the
                // item path does) and the bit is cleared; mounted, with entity +124h (Gear +80h) bit 2000h, its Gear records 21
                // and 23..28 get 2000h (8009acfc..8009ad34) and that bit is cleared (8009ad38..8009ad48).
                if(t.CommandLoadout==2 && (arguments.AttackFlags&0x100)!=0)RestoreDescriptors(battle,target);
                // Then clear the five active pilot status banks; the amount uses the pilot maximum even for a mounted target.
                t.Status7c=t.Status80=t.Status84=t.Status88=t.Status8c=0;
                packet.Type=2;packet.Amount=unchecked((ushort)t.CombatMaxHp)*arguments.Power/10;
                battle.RecoveryMask|=1<<target.Slot;
                // Retail 800722cc..800722e0: a revived combatant (800d2c9e) clears its dead ready mark (-1/0xff) and reloads readiness from ReadinessSaved.
                target.ReadinessReady=0;target.Readiness=target.ReadinessSaved;
            }
            else if(arguments.Operation==CombatOperation.GearFrameRepair)
            {
                // Retail 8009e278 (Gear result kind 3, Fix Frame HP): the recipient Gear's special-options byte times its
                // maximum HP, over ten. The records carry the ether flag, which only feeds the driver's cast roll
                // (8009c28c -> 80096824) for a command-loadout-1 attacker; 8009e278 never reads the failed-cast byte.
                packet.Type=2;packet.Amount=GearSpecialOptions.FrameRepairAmount(t.Gear.SpecialOptions,t.Gear.MaxHp);
            }
            else if(arguments.Operation==CombatOperation.GearEtherRepair)
            {
                // Retail 8009e364 (Gear result kind 10): type 2, the attacker entity's Ether byte (+5bh) times the power byte,
                // stored as a word; no failed-cast or status read.
                packet.Type=2;packet.Amount=unchecked((uint)(a.CombatEther&255)*(uint)(arguments.Power&255));
            }
            else if(arguments.Operation==CombatOperation.GearRepair)
            {
                // Retail8009bd94 uses the target Gear maximum even on foot;
                // its multiplication wraps to an unsigned word before division.
                packet.Type=2;packet.Amount=unchecked((uint)(arguments.Power*t.Gear.MaxHp))/20;
            }
            else if(arguments.Operation==CombatOperation.Healing)
            {
                // Retail 80095690: every intermediate is a signed halfword;
                // mounted targets receive the same healing result with zero amount.
                int amount=unchecked((short)(a.CombatEther*arguments.Power));
                if((a.Status8a&0x2000)!=0)amount=unchecked((short)(amount*2));
                int traits=t.Status8c|t.Status8e;
                if((traits&0x100)!=0)amount=unchecked((short)(amount*7/10));
                if((traits&0x200)!=0)amount=unchecked((short)(amount*13/10));
                packet.Type=2;packet.Amount=unchecked((uint)(target.Mounted?0:amount));
            }
            else
            {
                // Retail 80096018 (selector table 800703a0). "Mounted" is the entity flag +15a bit 80;
                // the Gear record is 800d2d6c (attacker) / 800d2dc8 (target). Amounts are unsigned words.
                //  0 current HP / power   1 current HP - 1   2 attacker's missing HP   3 pilot EP * 10
                //  4 one                  5 pilot HP         6 maximum HP, then capped to 9999
                //  7 on foot: set bit 1 of +7c and +80 (amount stays 0); mounted: miss (type 6).
                int accuracy=arguments.AccuracyMode==0?a.SpecialAccuracy:arguments.Accuracy;
                uint seed=world.NextSeed();
                if((int)((seed>>16)&32767)%100>accuracy)packet.Type=6;
                else
                {
                    if(arguments.StatSelector==0 && arguments.Power<=0)return new(false,"Resource damage requires a positive divisor.");
                    if(arguments.StatSelector is < 0 or > 7)return new(false,"Unsupported resource damage selector.");
                    packet.Type=0;
                    switch(arguments.StatSelector)
                    {
                        case 0:packet.Amount=target.Mounted?(long)(unchecked((uint)t.Gear.Hp)/(uint)arguments.Power):unchecked((ushort)t.Hp)/arguments.Power;break;
                        case 1:packet.Amount=unchecked((uint)((target.Mounted?(uint)t.Gear.Hp:(ushort)t.Hp)-1u));break;
                        case 2:packet.Amount=attacker.Mounted?unchecked((uint)a.Gear.MaxHp-(uint)a.Gear.Hp):unchecked((uint)((ushort)a.CombatMaxHp-(ushort)a.Hp));break;
                        case 3:packet.Amount=unchecked((ushort)t.Ep)*10;break;
                        case 4:packet.Amount=1;break;
                        case 5:packet.Amount=unchecked((ushort)t.Hp);break;
                        case 6:
                            packet.Amount=target.Mounted?unchecked((uint)t.Gear.MaxHp):unchecked((ushort)t.CombatMaxHp);
                            if(target.Mounted)t.Gear.MaxHp=Math.Min(t.Gear.MaxHp,9999);else t.CombatMaxHp=Math.Min(t.CombatMaxHp,9999);
                            break;
                        default:
                            if(target.Mounted)packet.Type=6;else{t.Status7c|=1;t.Status80|=1;}
                            break;
                    }
                }
            }
            return CommandResult.Success;
        }
        if (arguments.Operation == CombatOperation.GearDefenceRestore)
        {
            // Retail 8009e268 (Gear result kind 2): the target Gear's armour-loss byte +99h is cleared and no result is stored,
            // so no number is shown and ApplyDamage changes nothing.
            if (!TryParticipants(battle, arguments, out _, out var target)) return new(false, "Invalid combat participant.");
            ClearDamage(battle);
            target.GearDefenceLoss = 0;
            return CommandResult.Success;
        }
        if (arguments.Operation == CombatOperation.GearStatusClear)
        {
            // Retail 8009e508 (Gear result kind 8): the target Gear's conditions +7ch &= f80bh and its pilot entity's command
            // word +7ah (800c3e34) &= ffdfh; like kind 2 it stores no result.
            if (!TryParticipants(battle, arguments, out _, out var target)) return new(false, "Invalid combat participant.");
            ClearDamage(battle);
            target.Character.Gear.Status7c &= 0xf80b; target.Character.CommandsEnabled &= 0xffdf;
            return CommandResult.Success;
        }
        if (arguments.Operation == CombatOperation.GearMode4)
        {
            // Retail 8009e3c8 (Gear result kind 5): the target's attack level (entity +148h, 800c3d60) = 4 and its mode-4 turn
            // count (entity +162h) = 3; like kind 2 it stores no result.
            if (!TryParticipants(battle, arguments, out _, out var target)) return new(false, "Invalid combat participant.");
            ClearDamage(battle);
            target.AttackLevel = 4; target.Mode4Turns = 3;
            return CommandResult.Success;
        }
        if (arguments.Operation == CombatOperation.GearStatus) return ExecuteGearStatus(world, battle, arguments);
        if (arguments.Operation == CombatOperation.GearFuel) return ExecuteGearFuel(battle, arguments);
        if (arguments.Operation is CombatOperation.Physical or CombatOperation.PostAttack && arguments.Attacker is { Mounted: false, Slot: < 3 } shooter
            && shooter.Character.CommandLoadout == 4 && battle.LastAttack.Record is 4 or 5)
        {
            if (!AmmunitionElement(battle, shooter.Character, battle.LastAttack.Record, out int element, out string? ammunitionError)) return new(false, ammunitionError);
            if (element != arguments.Element) return Execute(world, arguments with { Element = element }, executor);
        }
        if (arguments.Operation == CombatOperation.Physical)
        {
            if (!TryParticipants(battle, arguments, out var attacker, out var target)) return new(false, "Invalid combat participant.");
            int actorSlot = attacker.Slot, targetSlot = target.Slot;
            var a = attacker.Character; var t = target.Character;
            ref var packet = ref battle.Damage[targetSlot];
            ClearDamage(battle);
            if (attacker.Mounted) return ExecuteGearPhysical(world, battle, arguments, attacker, target);
            bool ether=(arguments.AttackFlags&0x100)!=0;
            if ((t.Status34 & (ether?0x4000:0x8000)) != 0) { packet.Type = 0; return CommandResult.Success; }
            int aAccuracy = a.Status84 | a.Status86, tAccuracy = t.Status84 | t.Status86;
            int aPower = a.Status88 | a.Status8a, tPower = t.Status88 | t.Status8a;
            int aElement = a.Status8c | a.Status8e, tElement = t.Status8c | t.Status8e;
            int aStatus = a.Status7c, tStatus = t.Status7c;
            uint seed = world.RandomSeed; int hit;
            // 80096aec..80096b38: record flag 40h misses (3) a recipient whose entity flags +15ah hold 80h, before any draw.
            if ((arguments.AttackFlags&0x40)!=0 && (t.EntityFlags & 0x80) != 0) hit = 3;
            else if ((arguments.AttackFlags&0x1000)!=0 || (tAccuracy & 0x100) != 0) hit = 3;
            else if ((tStatus & 0x2000) != 0 || (t.Status80 & 0x1000) != 0 || (arguments.AttackFlags&0x8000)!=0) hit = 1;
            else
            {
                int difference = a.CombatHit + arguments.HitModifier - t.CombatEvade;
                int modifier = ((aStatus & 0x400) != 0 ? -50 : 0) + ((aAccuracy & 0x1000) != 0 ? 30 : 0);
                int avoid = (tAccuracy & 0x800) != 0 ? 50 : 0;
                seed = world.NextSeed();
                int roll = (int)((seed >> 16) & 32767) % 100, delta = unchecked((short)(roll - difference));
                if ((t.EntityFlags & 1) != 0) hit = roll > 94 ? 1 : 2;
                else if ((tAccuracy & 0x20) != 0) hit = delta < 50 ? 1 : 3;
                else if ((tAccuracy & 0x40) != 0) hit = delta < 50 ? 1 : 2;
                else
                {
                    int threshold = unchecked((short)(modifier - avoid + 90));
                    if (delta >= threshold) hit = 3;
                    else
                    {
                        seed = world.NextSeed();
                        roll = (int)((seed >> 16) & 32767) % 100; delta = unchecked((short)(roll - difference));
                        threshold = unchecked((short)(threshold - 5)); hit = delta >= threshold ? 2 : 1;
                    }
                }
            }
            if (!Offence(world, battle, arguments, attacker, target, out int offence, out var offenceError)) return new(false, offenceError!);
            int defence = Defence(battle, arguments, target);
            bool rebalanced = battle.Program.FootPhysicalRebalanced;
            if (!rebalanced && (arguments.AttackFlags & 8) != 0) return new(false, "Retail on-foot record flag 8 has no verified damage step.");
            // The rebalanced routine (80094f98..800953c0) raises the target's defence a tenth by bit 200h and lowers it a tenth
            // by 100h (retail 1 and 2), and also quarters by the target's +80h bit 4000h / the attacker's 8000h.
            if ((aPower & 8) != 0) offence = unchecked((ushort)(offence + offence / 5));
            if ((aPower & 2) != 0) offence = unchecked((ushort)(offence + offence / 10));
            if ((aPower & 4) != 0) offence = unchecked((ushort)(offence - offence / 5));
            if ((aPower & 1) != 0) offence = unchecked((ushort)(offence - offence / 10));
            if ((tPower & 4) != 0) defence = unchecked((ushort)(defence + defence / 5));
            if ((tPower & (rebalanced ? 0x200 : 1)) != 0) defence = unchecked((ushort)(defence + defence / 10));
            if ((tPower & 8) != 0) defence = unchecked((ushort)(defence - defence / 5));
            if ((tPower & (rebalanced ? 0x100 : 2)) != 0) defence = unchecked((ushort)(defence - defence / 10));
            if (rebalanced && (arguments.Element & 0x20) != 0)
                // 800952b0..80095300: after the element 20h write the routine reads +80h through the written value as an
                // address (a0), outside the battle state.
                return new(false, "The rebalanced on-foot physical routine reads an element-20h record's target through a status value.");
            int tStatus80 = t.Status80, aStatus80 = a.Status80;
            if ((tStatus80 & (rebalanced ? 0x4040 : 0x40)) != 0) { defence = unchecked((ushort)(defence - defence / 4)); t.Status80 = tStatus80 & 0xffbf; }
            if ((aStatus80 & (rebalanced ? 0x8080 : 0x80)) != 0) { offence = unchecked((ushort)(offence - offence / 4)); a.Status80 = aStatus80 & 0xff7f; }
            // Rebalanced 8009536c..800953ac: record flag 8 zeroes the defence unless the attacker's +8eh holds bit 1; either
            // (attacker bit 1, or flag 8) sets the power to 20, and flag 400h no longer does.
            bool twenty = (arguments.AttackFlags & 0x400) != 0;
            if (rebalanced)
            {
                twenty = (a.Status8e & 1) != 0 || (arguments.AttackFlags & 8) != 0;
                if ((a.Status8e & 1) == 0 && (arguments.AttackFlags & 8) != 0) defence = 0;
            }
            ElementModifier(battle, arguments, attacker, target, ref offence, ref defence, ref hit);
            int power = twenty ? 20 : arguments.Power, scale = arguments.PowerMode < 2 ? power : 20;
            // Rebalanced 800953c8..80095430: offence * 4 less a quarter of the offence plus the power, less defence * 3, for
            // ether records as well (800953e8 jumps into its own delay slot and falls into the physical factors); the
            // power scale (+1ah below 2) then applies as retail.
            int amount = rebalanced
                ? unchecked((4 * offence - (offence >> 2) + power - 3 * defence) * scale) / 20
                : unchecked((offence * (ether?5:4) - defence * (ether?4:3)) * scale) / 20;
            if (amount < 1) amount = 0;
            else
            {
                int spread = amount < 10 ? 2 : amount / 10 + 2;
                seed = world.NextSeed();
                amount = unchecked(amount + (int)((seed >> 16) & 32767) % spread);
            }
            if (hit == 1) { amount = Math.Max(1, amount); packet.Type = 0; }
            else if (hit == 2) { amount /= 2; packet.Type = 5; }
            else if (hit == 3) { amount = 0; packet.Type = 4; }
            else packet.Type = 2;
            // 800955f0..8009563c: after a failed cast (800d2dc4) an ether record's nonzero amount is divided by three.
            if (battle.EtherCastFailed && ether && amount != 0) amount = rebalanced ? amount * 2 : amount / 3;
            packet.Amount = Math.Min(battle.FootDamageCap, amount);
            return CommandResult.Success;
        }
        if (arguments.Operation is CombatOperation.Drain or CombatOperation.PostAttack)
        {
            if (!TryParticipants(battle, arguments, out var attacker, out var target)) return new(false, "Invalid combat participant.");
            int actorSlot = attacker.Slot, targetSlot = target.Slot;
            var a = attacker.Character; var t = target.Character;
            ref var packet = ref battle.Damage[targetSlot];
            ref var self = ref battle.Damage[actorSlot];
            if (arguments.Operation == CombatOperation.PostAttack && attacker.Mounted) return GearPostAttack(world, battle, attacker, target);
            uint seed = world.RandomSeed;
            if (arguments.Operation == CombatOperation.Drain)
            {
                ClearDamage(battle);
                seed = world.NextSeed();
                int roll = (int)((seed >> 16) & 32767) % 100, mode = arguments.StatSelector;
                int accuracy = arguments.AccuracyMode == 0 ? a.SpecialAccuracy : arguments.Accuracy;
                if (roll > accuracy || mode is 2 or 3 && ((t.Status88 | t.Status8a) & 0x200) != 0) { packet.Type = 6; return CommandResult.Success; }
                uint amount;
                if (mode == 5) amount = unchecked((uint)(t.Hp - 1));
                else
                {
                    var owner = mode is 0 or 2 ? a : t;
                    amount = unchecked((uint)((mode is 2 or 3 ? owner.CombatMaxEp : owner.CombatMaxHp) * arguments.Power)) / 20;
                }
                amount &= 0xffff;
                self.Type = mode is 2 or 3 ? 3 : 2; self.Amount = amount;
                packet.Type = mode is 2 or 3 ? 1 : 0; packet.Amount = amount;
                return CommandResult.Success;
            }
            if (packet.Type == 0)
            {
                uint amount = unchecked((uint)packet.Amount);
                if (arguments.Party && amount == t.Hp)
                {
                    int tracker = (a.KillTracker + 1) & 0xffff;
                    if (tracker <= 65000) a.KillTracker = tracker;
                }
                int status80 = t.Status80 & 0xefff;
                if ((status80 & 0x2000) != 0)
                {
                    seed = world.NextSeed();
                    if (((seed >> 16) & 32767) % 100 < 70) status80 &= 0xdfff;
                }
                t.Status80 = status80;
                // 8009481c..800948d8: an ether record (flag 100h) heals instead (result 2) when the recipient's entity +36h
                // has 4000h, or 2000h and the record's element (+22h) low nibble is 0.
                if ((arguments.AttackFlags & 0x100) != 0 && ((t.Status36 & 0x4000) != 0 || (t.Status36 & 0x2000) != 0 && (arguments.Element & 0xf) == 0)) packet.Type = 2;
                if ((t.Status32 & 0x80) != 0)
                {
                    seed = world.NextSeed();
                    int threshold = t.CommandLoadout == 0 ? 80 : 60;
                    amount = ((seed >> 16) & 32767) % 100 < threshold ? amount / 2 : unchecked(amount + amount / 2);
                    packet.Amount = amount;
                }
                if ((t.Status32 & 0x20) != 0) { self.Type = 0; self.Amount = amount; }
                if (arguments.Party && arguments.Distinct && (t.Status7c & 2) != 0)
                {
                    t.Status7c = t.Status7c & 0xfffd; t.CommandsEnabled = t.CommandsDefault;
                }
                if (t.CommandLoadout == 3 && t.Hp <= amount)
                    for (int slot = 3; slot < BattleState.SlotCount; slot++) if (battle[slot].Filled) battle[slot].Character.Status80 &= 0xffdf;
            }
            int kind = packet.Type;
            if ((t.Status36 & 0x8000) != 0)
            {
                if (kind == 2) packet.Type = 0;
                else if (kind is 0 or 5) packet.Type = 2;
            }
            kind = packet.Type;
            if ((t.Status86 & 0x80) != 0 && kind == 2) packet.Amount = unchecked((uint)(packet.Amount * 2));
            if ((t.Status8a & 0x200) != 0 && kind == 1) packet.Amount = 0;
            // On-foot driver 80094510..80094560: while the recipient's result is still 0, record flag 800h runs
            // 80095b44, the attacker's weapon status selector (80097964: accuracy +02, group +03, mask +00 of its
            // entity), and on success 800995a0 with the record's group/mask and duration 5.
            int effects = arguments.AttackFlags; bool rebalanced = battle.Program.FootEffectsRebalanced;
            if (packet.Type != 0 || (effects & 0x4884) == 0) return CommandResult.Success;
            if ((effects & 0x800) != 0)
            {
                if (ApplyStatusSelector(world, battle, target, a.WeaponTrait2, a.WeaponTrait3, a.WeaponTrait0))
                {
                    var duration = executor.ExecuteChild(world, new CombatCommand(CombatOperation.StatusDuration, attacker, target, Group: arguments.Group, Mask: arguments.Mask, Duration: 5, ModifierTarget: target));
                    if (!duration.Succeeded) return duration;
                }
                // Retail runs one step: 800h, else 4000h, else 4 (80094550..80094588).
                if (!rebalanced) return CommandResult.Success;
            }
            // Rebalanced 80094560: after the weapon status, a hit that is part of a Combo skips the record's own steps
            // ("Deathblow effects cannot be used in Combo"). The patch tests bit 4 of 801ffc8dh, a byte below every caller's
            // stack frame (the main loop restarts the stack at 80200000h before the battle), so the value it reads is left
            // over from earlier calls; the battle's Combo flag (800c4928) stands in for the intent the patch states.
            if (rebalanced && battle.Combo) return CommandResult.Success;
            if ((effects & 0x4000) != 0) return RecordStatus(world, battle, executor, arguments, attacker, target, target, rebalanced);
            if ((effects & 4) != 0)
            {
                // 800958d8: a roll at or below accuracy +1ch, for group 6eh, clears the recipient's +84h..+8eh words the mask
                // bits 8000h..400h name and posts notice 3ah. The rebalanced routine (80095940..8009599c) loads the calculation
                // block pointer only on the 400h path; otherwise its notice store lands at 800c5fc7h, outside the battle state.
                uint draw = world.NextSeed();
                if ((arguments.Accuracy & 255) < (int)((draw >> 16) & 32767) % 100 || (arguments.Group & 255) != 0x6e) return CommandResult.Success;
                int clear = arguments.Mask;
                if ((clear & 0x8000) != 0) t.Status84 = 0;
                if ((clear & 0x4000) != 0) t.Status86 = 0;
                if ((clear & 0x2000) != 0) t.Status88 = 0;
                if ((clear & 0x1000) != 0) t.Status8a = 0;
                if ((clear & 0x800) != 0) t.Status8c = 0;
                if ((clear & 0x400) != 0) t.Status8e = 0;
                if (!rebalanced || (clear & 0x400) != 0) battle.ConditionMessage = 0x3a;
                return CommandResult.Success;
            }
            if (!rebalanced) return new(false, "Retail on-foot record flag 80h has no verified post-hit step.");
            // Rebalanced 80095cb4: flag 80h runs the record's status step with the attacker as the entity (800c3e34) while the
            // recipient slot (800c3e50) stays the target's: the timer and the miss type are the target's.
            return RecordStatus(world, battle, executor, arguments, attacker, target, attacker, rebalanced);
        }
        if (arguments.Operation != CombatOperation.ApplyDamage) return new(false, "Unsupported combat operation.");
        int resultMask = 0;
        bool healBase = battle.HealBaseStats;
        for (int slot = 0; slot < BattleState.SlotCount; slot++)
        {
            var participant = battle[slot]; if (!participant.Filled) continue;
            var actor = participant.Character;
            if ((actor.Status7c & 0x8000) != 0) { resultMask |= 1 << slot; continue; }
            ref var packet = ref battle.Damage[slot];
            int kind = packet.Type; long amount = packet.Amount;
            bool mounted = participant.Mounted, hpChanged = false;
            if (kind is 0 or 5 or 7 or 8)
            {
                long current = mounted ? unchecked((int)actor.Gear.Hp) : unchecked((short)actor.Hp);
                long incoming = mounted ? unchecked((ushort)amount) : unchecked((short)amount);
                long remaining = Math.Max(0, unchecked((int)(current - incoming)));
                if (mounted) actor.Gear.Hp = unchecked((uint)remaining); else actor.Hp = unchecked((ushort)remaining);
                if (remaining == 0)
                {
                    resultMask |= 1 << slot;
                    actor.Status7c = (actor.Status7c | 0x8000) & 0xffff;
                    if (mounted) actor.Gear.Status7c = (actor.Gear.Status7c | 0x8000) & 0xffff;
                    if (slot > 2)
                    {
                        int row = participant.Row + 8 + (mounted ? 16 : 0);
                        ref var formation = ref battle.Formations[row];
                        formation.Count = (formation.Count - 1) & 0xff;
                        formation.MemberMask = formation.MemberMask & ~(1 << (participant.Member & 31)) & 0xff;
                    }
                }
                hpChanged = true;
            }
            else if (kind is 1 or 9)
                actor.Ep = unchecked((ushort)Math.Max(0, unchecked((short)actor.Ep) - unchecked((short)amount)));
            else if (kind == 2)
            {
                if (!mounted || healBase) actor.Hp = Math.Min(unchecked((ushort)(actor.Hp + amount)), actor.CombatMaxHp);
                else actor.Gear.Hp = Math.Min(unchecked((uint)(actor.Gear.Hp + amount)), actor.Gear.MaxHp);
                hpChanged = true;
            }
            else if (kind == 3 && (!mounted || healBase))
                actor.Ep = Math.Min(unchecked((ushort)(actor.Ep + amount)), actor.CombatMaxEp);
            else if (kind == 10) { actor.Gear.Fuel = unchecked((ushort)Math.Max(0, actor.Gear.Fuel - amount)); hpChanged = true; }
            else if (kind == 11) { actor.Gear.Fuel = Math.Min(unchecked((ushort)(actor.Gear.Fuel + amount)), actor.Gear.MaxFuel); hpChanged = true; }
            if (hpChanged) battle.HpChanged[slot] = true;
        }
        battle.DamageResultMask = resultMask;
        return CommandResult.Success;
    }

    /// <summary>
    /// Retail 80098af8(slot): the readiness a combatant reloads with. An enemy scores its agility (+5ah) times 9. A party
    /// member (+15ah bit 80h: the Gear's agility +13ch) subtracts byte 27h (signed) of record 800d2caa of its own bank
    /// (80098b5c..80098b98 on foot from [800c34b0] + 1058h + slot*5f0h, 80098bac..80098bf4 mounted from + 2228h + slot*690h:
    /// <see cref="BattleState.RecordDelays"/>); an agility not above that byte scores 9, any other the difference times 9.
    /// A score above a5h becomes a0h; the reload is a5h - score - (rand() % 8 - 4) (one draw, 8003fa38), as a byte. Then
    /// 80094d24 runs (<see cref="ReleasePartyControl"/>).
    /// </summary>
    private static bool ReloadValue(XenoWorld world, BattleState battle, BattleParticipant participant, out int value, out string? error)
    {
        var actor = participant.Character; int slot = participant.Slot; value = 0; error = null;
        int score;
        if (slot < 3)
        {
            int agility = participant.Mounted ? GearAgility(participant) : actor.CombatAgility, record = battle.LastAttack.Record;
            // The record index is a byte; past the slot's bank the read goes on in the contiguous copy: the later banks, from
            // 35d8h the common bank (enemies' records), and past its 200 records (5518h) the copied item table.
            int index = (participant.Mounted ? 3 * BattleState.FootRecords + slot * BattleState.GearRecords : slot * BattleState.FootRecords) + record;
            if ((uint)index >= BattleState.RecordDelayCount)
            {
                error = $"80098b90/80098be4: slot {slot} {(participant.Mounted ? "Gear" : "on-foot")} reload reads byte 27h of record {record} past the party's and the common attack banks ([800c34b0] + 1058h..5518h).";
                return false;
            }
            int delay = battle.RecordDelays[index];
            if (delay == BattleState.UnknownDelay)
            {
                error = $"80098b90/80098be4: slot {slot} {(participant.Mounted ? "Gear" : "on-foot")} reload reads byte 27h of record {record} (copied bank index {index}), past the unpacked attack bank the loader copied (801e55c4 / 801e55f0): the copy reads on into the heap above the unpack buffer, which no modelled state decides there (no standard entry's piece buffer 800b73ec, its self pointers, the heap header, or an earlier unpack's bytes).";
                return false;
            }
            score = delay < agility ? unchecked((agility - delay) * 9) : 9;
        }
        else score = unchecked(actor.CombatAgility * 9);
        if ((score & 0xffff) > 165) score = 160;
        uint seed = world.NextSeed();
        value = (165 - score - ((int)((seed >> 16) & 7) - 4)) & 255;
        ReleasePartyControl(battle);
        return true;
    }

    /// <summary>
    /// Retail 80094d24, run by every reload: over party slots 0..2 it counts the entities with +7ch &amp; c000h (down) and
    /// with +7ch bit 2 (the status that takes control). When one member is down and two are controlled, or two are down
    /// and one is controlled, every party entity with bit 2 loses it and gets its command word +7ah back from 800c3aa4
    /// (the loader's copy, <see cref="CharacterState.CommandsDefault"/>). An empty slot's entity is the battle BSS's zero.
    /// </summary>
    private static void ReleasePartyControl(BattleState battle)
    {
        int down = 0, controlled = 0;
        for (int slot = 0; slot < 3; slot++)
        {
            if (!battle[slot].Filled) continue;
            int status = battle[slot].Character.Status7c;
            if ((status & 0xc000) != 0) down++;
            if ((status & 2) != 0) controlled++;
        }
        if (!(down == 1 && controlled == 2 || down == 2 && controlled == 1)) return;
        for (int slot = 0; slot < 3; slot++)
        {
            if (!battle[slot].Filled) continue;
            var entity = battle[slot].Character;
            if ((entity.Status7c & 2) == 0) continue;
            entity.Status7c &= 0xfffd; entity.CommandsEnabled = entity.CommandsDefault;
        }
    }

    /// <summary>Retail 80078508: for slots 0..10 in order, a filled slot (800d2dcc) reloads its readiness
    /// (800d2e06) and saved readiness (800d2df0) with one draw each and an empty slot stores 0xff; every
    /// ready byte (800d2de4) and half-step word (800d2e1c) is cleared.</summary>
    private static bool ReloadAll(XenoWorld world, BattleState battle, out string? error)
    {
        error = null;
        for (int slot = 0; slot < BattleState.SlotCount; slot++)
        {
            var participant = battle[slot]; int delay = 255;
            if (participant.Filled && !ReloadValue(world, battle, participant, out delay, out error)) return false;
            participant.Readiness = delay; participant.ReadinessSaved = delay; participant.ReadinessReady = 0; participant.ReadinessHalf = 0;
        }
        return true;
    }

    /// <summary>Retail 80097964: roll and apply one status selector to the calculation target (on foot only).</summary>
    /// <summary>The record's status step on foot: retail 80095a78 with flag 4000h (duration 5); rebalanced 800959b0 (flags 480h
    /// the duration +12h, else the power +11h and a miss, type 6, when the selector did not apply).</summary>
    CommandResult RecordStatus(XenoWorld world,BattleState battle,CommandExecutor<XenoWorld,CombatCommand> executor,in CombatCommand arguments,BattleParticipant attacker,BattleParticipant target,BattleParticipant entity,bool rebalanced)
    {
        bool applied=ApplyStatusSelector(world,battle,entity,arguments.Accuracy,arguments.Group,arguments.Mask);
        bool fixedDuration=!rebalanced || (arguments.AttackFlags&0x480)!=0;
        int duration=!rebalanced?5:fixedDuration?arguments.Duration&255:arguments.Power&255;
        var stored=executor.ExecuteChild(world,new CombatCommand(CombatOperation.StatusDuration,attacker,target,Group:arguments.Group,Mask:arguments.Mask,Duration:duration,ModifierTarget:entity));
        if(!stored.Succeeded)return stored;
        if(!fixedDuration && !applied)battle.Damage[target.Slot].Type=6;
        return CommandResult.Success;
    }

    static bool ApplyStatusSelector(XenoWorld world,BattleState battle,BattleParticipant target,int accuracy,int group,int mask)
    {
        if(target.Mounted)return false;
        // 800979a4: an entity flagged 80h (+15a) refuses every status before the draw.
        if((target.Character.EntityFlags&0x80)!=0)return false;
        uint seed=world.NextSeed();
        if((accuracy&255)<(int)((seed>>16)&32767)%100)return false;
        var t=target.Character;group&=255;mask&=0xffff;
        // First table (800703c0): immunity checks and the conditions a new one replaces.
        switch(group)
        {
            case 0:
                if((t.Status7e&mask&0xfffd)!=0)return false;
                if((mask&0x1000)!=0)t.Status84&=0x7fff;
                break;
            case 2:
                if((mask&t.Status82)!=0)return false;
                break;
            case 5:
                if(((t.Status7c|t.Status7e)&1)!=0)return false;
                if((mask&0x8000)!=0)t.Status7c&=0xefff;
                break;
            case 7:
                if(((t.Status80|t.Status82)&1)!=0)return false;
                // Opposite tiers cancel each other and end the call with success and no new bit or notice.
                if((mask&0xa)!=0){if((t.Status88&5)!=0){t.Status88&=0xfffa;return true;}break;}
                if((mask&5)!=0){if((t.Status88&0xa)!=0){t.Status88&=0xfff5;return true;}break;}
                if(!ClearElementTiers(battle,t,mask))return false;
                break;
            case 9:
                if(!ClearElementTiers(battle,t,mask))return false;
                break;
        }
        // Second table (800703e8): set the bits in the group's word.
        switch(group)
        {
            case 0:
                t.Status7c=(t.Status7c|mask)&0xfffd;
                if((mask&2)!=0)
                {
                    if(PartyCanLoseControl(battle)){t.Status7c|=mask;battle.ConditionMessage=0x31;t.CommandsEnabled=0xffef;}
                    else battle.ConditionMessage=0x32;
                }
                break;
            case 2:
                t.Status80|=mask;
                if((mask&0x800)!=0)t.CommandsEnabled|=0x20;
                break;
            case 5:t.Status84|=mask;break;
            case 7:t.Status88|=mask;break;
            case 9:t.Status8c|=mask;break;
        }
        // The rebalanced switch (8009b684..8009b9d4) adds group 0 mask 40h (notice 28h) and gives group 2 mask 800h notice 0dh.
        int message=battle.Program.StatusNoticesRebalanced && (group,mask) is (0,0x40) ? 0x28 : battle.Program.StatusNoticesRebalanced && (group,mask) is (2,0x800) ? 0xd : StatusMessage(group,mask);
        if(message!=0)battle.ConditionMessage=message;
        return true;
    }

    /// <summary>Retail 80097b40..80097bc8: the element tier nibbles of +8c, unless the passive word +8e holds them.</summary>
    static bool ClearElementTiers(BattleState battle,CharacterState t,int mask)
    {
        if((mask&0xf000)!=0)
        {
            if((t.Status8e&0xf000)!=0){battle.ConditionMessage=0x39;return false;}
            t.Status8c&=0x0fff;
        }
        if((mask&0xf00)!=0)
        {
            if((t.Status8e&0xf00)!=0){battle.ConditionMessage=0x39;return false;}
            t.Status8c&=0xf0ff;
        }
        return true;
    }

    /// <summary>Retail 80099498 over the party count 800c34ad (filled party slots, set by 8009889c).</summary>
    static bool PartyCanLoseControl(BattleState battle)
    {
        int count=0,down=0;
        for(int slot=0;slot<3;slot++)
        {
            if(!battle[slot].Filled)continue;
            count++;
            if((battle[slot].Character.Status7c&0xc002)!=0)down++;
        }
        return count==2?down==0:count==3&&down!=2;
    }

    /// <summary>Retail 8009b684: the condition notice for one (group, mask) pair; zero leaves the message unchanged.</summary>
    static int StatusMessage(int group,int mask)=>(group,mask) switch
    {
        (0,0x2000)=>1,(0,0x1000)=>2,(0,0x800)=>3,(0,0x400)=>4,(0,0x200)=>5,(0,1)=>8,
        (2,0x2000)=>9,(2,0x1000)=>0xa,(2,0x800)=>0xb,(2,0x400)=>0xc,(2,1)=>0xd,(2,0x20)=>7,
        (5,0x8000)=>0xe,(5,0x4000)=>0xf,(5,0x2000)=>0x10,(5,0x1000)=>0x11,(5,0x800)=>0x12,(5,0x1800)=>0x13,
        (7,0x8000)=>0x15,(7,0x4000)=>0x16,(7,0x1000)=>0x18,(7,8 or 2)=>0x19,(7,1 or 4)=>0x1a,
        (9,0x8000)=>0x1b,(9,0x4000)=>0x1c,(9,0x2000)=>0x1d,(9,0x1000)=>0x1e,(9,0x400)=>0x1f,(9,0x800)=>0x20,(9,0x100)=>0x21,(9,0x200)=>0x22,
        _=>0
    };

    /// <summary>Source timer slot of 800995a0 (0 = stop ticks, n = status_timers[n-1]), or -1 when the status keeps none.</summary>
    /// The rebalanced routine (8009962c..80099794) keeps no timer for group 2 mask 800h (Def Up) or group 5 mask 4000h, and
    /// maps group 9 by nibble: any of 0f00h to slot 13, else any of f000h to slot 12.
    static int StatusTimerIndex(Xeno.Disc.BattleProgramVariants program,int group,int mask) => !program.StatusTimersRebalanced ? StatusTimerIndex(group, mask) : (group, mask) switch
    {
        (2,0x800) or (5,0x4000) => -1,
        (9,_) => (mask & 0xf00) != 0 ? 13 : (mask & 0xf000) != 0 ? 12 : -1,
        _ => StatusTimerIndex(group, mask),
    };
    static int StatusTimerIndex(int group,int mask) => (group, mask) switch { (0,0x2000) => 0, (0,0x1000) => 1, (2,0x1000) => 2, (2,0x800) => 3, (5,0x8000) => 4, (5,0x4000) => 5, (7,0x8000) => 9, (7,0x4000) => 10, (7,0x1000) => 11, (9,0x1000 or 0x2000 or 0x4000 or 0x8000) => 12, (9,0x100 or 0x200 or 0x400 or 0x800) => 13, _ => -1 };

    /// <summary>Retail 800995a0, including low-byte truncation between modifiers.</summary>
    static void SetStatusDuration(Xeno.Disc.BattleProgramVariants program,BattleParticipant caster,BattleParticipant recipient,BattleParticipant? modifier,int group,int mask,int duration)
    {
        int index=StatusTimerIndex(program,group,mask);if(index<0)return;
        if ((caster.Character.Status8a & 0x2000) != 0) duration = duration * 2 & 255;
        if (group is 5 or 7 or 9)
        {
            int tiers = modifier!.Character.Status88 | modifier.Character.Status8a;
            if ((tiers & 5) != 0) duration = duration * 2 & 255;
            if ((tiers & 10) != 0) duration /= 2;
            if ((recipient.Character.Status32 & 0x40) != 0) duration = duration * 2 & 255;
        }
        if (index == 0) recipient.Character.StopTicks = duration;
        else recipient.Character.StatusTimers[index - 1] = duration;
    }
    /// <summary>800841e0: the participant's opponents in priority order (same row first, the lowest HP swapped to the front);
    /// <paramref name="slots"/> is the candidate side in its order. Allocation free: the turn end calls it for every slot.</summary>
    private static CommandResult PrioritizeTargets(BattleState battle, BattleParticipant participant, ReadOnlySpan<int> slots)
    {
        if (!ReferenceEquals(battle[participant.Slot], participant) || !participant.Filled) return new(false, "Invalid priority participants.");
        int row = participant.Row; var state = battle.Priority;
        Span<int> order = stackalloc int[12]; Span<int> hp = stackalloc int[12]; Span<bool> same = stackalloc bool[12]; int count = 0;
        order.Fill(-1); same.Clear();
        for (int pass = 0; pass < 2; pass++) foreach (int candidate in slots)
        {
            if ((uint)candidate >= BattleState.SlotCount) return new(false, "Invalid priority participant.");
            var target = battle[candidate];
            int targetRow = target.Row; bool matchesRow = targetRow == row;
            if (matchesRow != (pass == 0) || !target.Filled || target.Hidden || target.Hp <= 0 || ((target.Mounted?target.Character.Gear.Status7c:target.Character.Status7c) & 0xc001) != 0) continue;
            if (!participant.Mounted && !target.Mounted && (row < 0 || row > 7 || targetRow < 0 || targetRow > 7 || !battle.AccessibleRows[row, targetRow])) continue;
            if (count == order.Length) return new(false, "Target priority exceeds the retail slot capacity.");
            order[count] = target.Slot; hp[count] = unchecked((int)target.Hp); same[count++] = matchesRow;
        }
        // Preserve the retail ID swaps without moving the row-priority flags.
        for (int index = 1; index < count; index++)
            if ((!same[0] || same[index]) && hp[index] < hp[0])
            { (order[0], order[index]) = (order[index], order[0]); (hp[0], hp[index]) = (hp[index], hp[0]); }
        order.CopyTo(state.Entries); same.CopyTo(state.SameRows);
        state.Count = count; state.Default = order[0]; state.Completed = state.Requested;
        return CommandResult.Success;
    }
    /// <summary>80084854(current, direction): the nearest candidate of <paramref name="order"/> (slots, -1 none) in the
    /// direction's sector of the floor plane from the current target (0 right, 1 down, 2 left, 3 up), else the current one;
    /// -1 for an order entry that is no slot. Changes nothing (the target move and the HUD's arrows, 8008189c / 80085278,
    /// both read it).</summary>
    public static int Navigate(BattleState battle, ReadOnlySpan<int> order, int current, int direction)
    {
        int selected = current, best = 0xffffff;
        var origin = battle[current].Position;
        int ox = unchecked((ushort)(long)Math.Floor(origin.X * 64)), oz = unchecked((ushort)(long)Math.Floor(origin.Z * 64));
        for (int index = 0; index < Math.Min(order.Length, BattleState.SlotCount); index++)
        {
            int candidate = order[index]; if (candidate < 0 || candidate == current) continue;
            if (candidate >= BattleState.SlotCount) return -1;
            var position = battle[candidate].Position;
            int dx = unchecked((ushort)(long)Math.Floor(position.X * 64)) - ox, dz = unchecked((ushort)(long)Math.Floor(position.Z * 64)) - oz;
            int ax = Math.Abs(dx), az = Math.Abs(dz); bool below = az * 1024 < ax * 1023, above = ax * 1024 < az * 1023, zero = dx == 0 && dz == 0;
            bool sector = direction switch
            {
                0 => zero || dx >= 0 && dz >= 0 && below || dx >= 0 && dz < 0 && !above,
                1 => dx >= 0 && dz < 0 && above || dx < 0 && dz < 0 && !below,
                2 => dx < 0 && dz >= 0 && !above || dx < 0 && dz < 0 && below,
                3 => dx >= 0 && dz >= 0 && !below && !zero || dx < 0 && dz >= 0 && above,
                _ => false
            };
            if (!sector) continue;
            int distance = unchecked(dx * dx + dz * dz);
            if (distance < best) { best = distance; selected = candidate; }
        }
        return selected;
    }

    private static bool TryParticipants(BattleState battle, CombatCommand arguments, out BattleParticipant attacker, out BattleParticipant target)
    {
        attacker = arguments.Attacker!;
        target = arguments.Target!;
        return attacker != null && target != null
            && (uint)attacker.Slot < BattleState.SlotCount && (uint)target.Slot < BattleState.SlotCount
            && ReferenceEquals(battle[attacker.Slot], attacker) && ReferenceEquals(battle[target.Slot], target)
            && attacker.Filled && target.Filled;
    }

    private static void ClearDamage(BattleState battle)
    {
        foreach (ref var damage in battle.Damage.AsSpan()) { damage.Type = -1; damage.Amount = 0; }
    }
}
