// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Numerics;
using System.Text.Json;
using Wol.Engine.Combat;

namespace Xeno.Combat;

/// <summary>One native encounter, its compiled decisions, and commands referencing the campaign's actual party records.</summary>
public sealed partial class BattleEncounter
{
    public XenoWorld World { get; }
    public BattleState State { get; }
    public int Field { get; }
    public int Formation { get; }
    public CommandExecutor<XenoWorld,CombatCommand> Commands { get; }
    private readonly Func<XenoWorld,CommandResult>?[,] _decisions=new Func<XenoWorld,CommandResult>?[3,BattleState.SlotCount];
    private readonly BattleMenuRoute[,] _menuRoutes=new BattleMenuRoute[26,4];
    private readonly int[][][] _menuMappings;
    private readonly int[] _rewardCategories;
    private readonly BattleItem[] _items=new BattleItem[48];
    private readonly BattlePlayerAttack[,,,] _playerAttacks=new BattlePlayerAttack[3,2,8,3];
    private readonly BattleGearAttack[]?[] _gearAttacks=new BattleGearAttack[]?[3];
    /// <summary>Each mounted slot's Gear records 15..17 animation bytes (+2), the ones 8009ca90 substitutes against a recipient on foot.</summary>
    private readonly int[]?[] _gearFootAnimations=new int[]?[3];
    private readonly BattleFootDeathblow[]?[] _footDeathblows=new BattleFootDeathblow[]?[3];
    private readonly FootDeathblowPatterns? _footPatterns;
    private readonly BattleTechnique?[][][] _techniques=[[new BattleTechnique?[16],new BattleTechnique?[16]],[new BattleTechnique?[16],new BattleTechnique?[16]],[new BattleTechnique?[16],new BattleTechnique?[16]]];
    private readonly GearSpecialOption?[]?[] _specialOptions=new GearSpecialOption?[]?[3];
    private readonly CombatCommand[] _calculate=new CombatCommand[BattleState.SlotCount];
    /// <summary>Compiled reaction programs (program 2) by enemy slot; party attack inputs run them before the commit.</summary>
    private readonly Func<XenoWorld,CommandResult>?[] _reactions=new Func<XenoWorld,CommandResult>?[BattleState.SlotCount];
    private readonly BattleParticipant[][] _opponents=new BattleParticipant[BattleState.SlotCount][];

    /// <summary>The enemy set's AI file from the disc (directory 13, file 2s). When present, enemies decide by running
    /// their own programs in <see cref="EnemyAiInterpreter"/>.</summary>
    public EnemyAiScript? EnemyScript { get; }

    /// <param name="enemyScript">The disc AI file of the formation's enemy set; null for a formation with no AI programs
    /// (a test fixture), whose enemies then make no decisions.</param>
    public BattleEncounter(XenoWorld world,JsonElement source,CommandExecutor<XenoWorld,CombatCommand> commands,EnemyAiScript? enemyScript=null)
    {
        EnemyScript=enemyScript;
        if (source.GetProperty("schema").GetInt32()!=1) throw new ArgumentException("Unsupported native encounter schema.");
        if (world.Battle!=null) throw new InvalidOperationException("An encounter is already active.");
        World=world;Commands=commands;Field=source.GetProperty("field").GetInt32();Formation=source.GetProperty("formation").GetInt32();
        var controls=source.GetProperty("controls");var mappings=controls.GetProperty("loadouts");
        byte[] markerColors=[];
        if (controls.TryGetProperty("marker_colors",out var colors))
        {
            if (colors.GetArrayLength()!=64) throw new ArgumentException("Invalid original cursor color cycle.");
            markerColors=new byte[64];for (int index=0;index<64;index++) { byte color=colors[index].GetByte();if (color<128) throw new ArgumentException("Invalid original cursor color.");markerColors[index]=color; }
        }
        if (mappings.GetArrayLength()!=Xeno.Disc.BattleOverlayTables.PartyCharacters) throw new ArgumentException("Invalid original command loadout character count.");
        _menuMappings=new int[Xeno.Disc.BattleOverlayTables.PartyCharacters][][];
        for (int character=0;character<Xeno.Disc.BattleOverlayTables.PartyCharacters;character++)
        {
            var rows=mappings[character];if (rows.GetArrayLength()!=16) throw new ArgumentException("Invalid original command loadout count.");
            _menuMappings[character]=new int[16][];
            for (int index=0;index<16;index++)
            {
                var table=rows[index];if (table.GetArrayLength()!=28) throw new ArgumentException("Invalid original command mapping size.");
                _menuMappings[character][index]=new int[28];for (int entry=0;entry<28;entry++) _menuMappings[character][index][entry]=table[entry].GetByte();
            }
        }
        foreach (var menu in controls.GetProperty("routes").EnumerateObject())
        {
            int page=int.Parse(menu.Name,System.Globalization.CultureInfo.InvariantCulture);if ((uint)page>=26 || menu.Value.GetArrayLength()!=4) throw new ArgumentException("Invalid original menu route.");
            for (int direction=0;direction<4;direction++)
            {
                var route=menu.Value[direction];int count=route.GetArrayLength();if (count is not (2 or 4)) throw new ArgumentException("Invalid original menu route operands.");
                int destination=route[0].GetByte(),mask=route[1].GetUInt16(),alternate=count==4?route[2].GetByte():-1,alternateMask=count==4?route[3].GetUInt16():0;
                if (destination>=26 || alternate>=26) throw new ArgumentException("Invalid original menu destination.");
                _menuRoutes[page,direction]=new(destination,mask,alternate,alternateMask);
            }
        }
        if(source.TryGetProperty("deathblow_patterns",out var footPatterns))_footPatterns=FootDeathblowPatterns.Import(footPatterns);
        int[] ammunitionElements=[];
        if(source.TryGetProperty("ammunition_elements",out var ammunition)){ammunitionElements=new int[ammunition.GetArrayLength()];for(int row=0;row<ammunitionElements.Length;row++)ammunitionElements[row]=ammunition[row].GetByte();}
        var items=source.GetProperty("items");if (items.GetArrayLength()!=48) throw new ArgumentException("Invalid original consumable table.");
        for (int index=0;index<48;index++)
        {
            var record=items[index];if (record.GetArrayLength()!=16) throw new ArgumentException("Invalid original consumable definition.");
            _items[index]=new(record[4].GetByte()|(record[5].GetByte()<<8),record[8].GetByte(),record[10].GetByte()|(record[11].GetByte()<<8),record[12].GetByte()|(record[13].GetByte()<<8),record[14].GetByte()|(record[15].GetByte()<<8));
        }
        var results=source.GetProperty("results");var categories=results.GetProperty("categories");
        _rewardCategories=new int[categories.GetArrayLength()];
        for (int index=0;index<_rewardCategories.Length;index++) { int category=categories[index].GetInt32();if ((uint)category>=5) throw new ArgumentException("Invalid original reward category.");_rewardCategories[index]=category; }
        var rewards=BattleRewards.Import(results);
        // 801e4048 (battle setup stage 1, 801e5840(1) from 800b7a54): 8005941c = 0.
        world.BattleCounter=0;
        // Escort formations select their final leader and guests before any party admission effects.
        bool escort=source.TryGetProperty("escort",out var escortSource);
        State=world.BeginBattle(fieldParty: !escort);State.Controls.MarkerColors=markerColors;State.Rewards=rewards;State.AmmunitionElements=ammunitionElements;State.Navigation.Order=State.Priority.Entries;
        try
        {
            var positions=source.GetProperty("positions");var routes=source.GetProperty("routes");var accessible=source.GetProperty("accessible");
            if (positions.GetArrayLength()!=8 || routes.GetArrayLength()!=8 || accessible.GetArrayLength()!=8) throw new ArgumentException("Invalid original formation row count.");
            State.RowPositions=new Vector3[8][];State.Routes=new BattleWaypoint[8][][];
            for (int row=0;row<8;row++)
            {
                if (positions[row].GetArrayLength()!=8 || routes[row].GetArrayLength()!=8 || accessible[row].GetArrayLength()!=8) throw new ArgumentException("Invalid original formation layout.");
                State.RowPositions[row]=new Vector3[8];State.Routes[row]=new BattleWaypoint[8][];
                for (int member=0;member<8;member++)
                {
                    var point=positions[row][member];State.RowPositions[row][member]=new(point.GetProperty("x").GetSingle(),point.GetProperty("y").GetSingle(),point.GetProperty("z").GetSingle());
                }
                for (int target=0;target<8;target++)
                {
                    State.AccessibleRows[row,target]=accessible[row][target].GetBoolean();var path=routes[row][target];
                    var waypoints=new BattleWaypoint[path.GetArrayLength()];int index=0;
                    foreach (var waypoint in path.EnumerateArray())
                    {
                        var point=waypoint.GetProperty("position");int animation=waypoint.GetProperty("animation").GetInt32();
                        if (animation is not (2 or 3)) throw new ArgumentException("Unsupported source approach animation.");
                        waypoints[index++]=new(new(point.GetProperty("x").GetSingle(),point.GetProperty("y").GetSingle(),point.GetProperty("z").GetSingle()),animation);
                    }
                    State.Routes[row][target]=waypoints;
                }
            }
            if(source.TryGetProperty("gear_positions",out var gearPositions))
            {
                if(gearPositions.GetArrayLength()!=8)throw new ArgumentException("Invalid original Gear formation count.");
                for(int row=0;row<8;row++)
                {
                    if(gearPositions[row].GetArrayLength()!=2)throw new ArgumentException("Invalid original Gear formation sides.");
                    for(int side=0;side<2;side++)
                    {
                        var point=gearPositions[row][side];State.GearPositions[row,side]=new(point.GetProperty("x").GetSingle(),point.GetProperty("y").GetSingle(),point.GetProperty("z").GetSingle());
                    }
                }
            }
            if (escort)
            {
                var slots=escortSource.GetProperty("slots");int character=escortSource.GetProperty("character").GetInt32(),gear=escortSource.GetProperty("gear").GetInt32();
                if (slots.GetArrayLength()!=2 || slots[0].GetInt32()!=1 || slots[1].GetInt32()!=2 || (uint)character>=11 || (uint)gear>=20) throw new ArgumentException("Invalid original guest Gear slots.");
                var live=world.Roster.Get(character);var record=escortSource.GetProperty("gear_record");
                State.FieldEscort(world,CharacterState.EscortGuest(live,gear,record),CharacterState.EscortGuest(live,gear,record));
            }
            // The formation row's flags byte (8006f9dd); documents made without a formation row have none.
            int formationFlags=source.TryGetProperty("formation_flags",out var flagsSource)?flagsSource.GetInt32():0;
            var partyRows=source.GetProperty("party_rows");if (partyRows.GetArrayLength()!=3) throw new ArgumentException("Invalid party row count.");
            for (int slot=0;slot<3 && State[slot].Filled;slot++)
            {
                if(State[slot].Mounted && !source.TryGetProperty("gear_positions",out _))throw new ArgumentException("Mounted party has no original Gear formation positions.");
                // 801e4258..: the row byte & 7Fh (a Gear formation's party bytes carry 80h); a member on foot stands in it.
                int partyRow=partyRows[slot].GetInt32()&0x7f;
                State[slot].Row=State[slot].Mounted?slot:partyRow;
                State[slot].FootRow=partyRow;
                State[slot].Character.CommandsDefault=State[slot].Character.CommandsEnabled;
                // 801e51e8..801e52d8: the slot's command table copies +7ah; no Gear (entity +a0h = ffh) or formation flag 40h
                // disables the Gear command (+2ah = 100h, +7ah |= 100h), formation flag 80h the Escape (+2ch = 80h, +7ah |= 80h).
                var entity=State[slot].Character;State[slot].GearCommandHalfword=entity.CommandsEnabled&0x100;
                if(entity.Gear.Id<0 || (formationFlags&0x40)!=0){State[slot].GearCommandHalfword=0x100;entity.CommandsEnabled|=0x100;}
                if((formationFlags&0x80)!=0)entity.CommandsEnabled|=0x80;
                // Retail 8009823c..8009845c: the level starts at zero; its ceiling is the highest tier
                // holding any learned Gear Deathblow (bits 1c00h, 380h, 70h of the character's third ability word).
                int learned=State[slot].Character.Abilities2;
                State[slot].AttackLevel=0;State[slot].MaxAttackLevel=(learned&0x70)!=0?3:(learned&0x380)!=0?2:(learned&0x1c00)!=0?1:0;
                // 800986d8..800987b8: the same pass rebuilds a command-loadout-7 entity's Gear from the entity.
                if(entity.CommandLoadout==7)XenogearsCombatRules.RebuildLoadoutSevenGear(entity);
            }
            if (escort)
            {
                // 8009b098 runs after the entity setup (801e4ac8) and overwrites both guest entities.
                var record=escortSource.GetProperty("record");
                for (int slot=1;slot<3;slot++)
                {
                    var guest=State[slot];if (!guest.Guest) throw new InvalidOperationException("A guest Gear slot lost its guest.");var actor=guest.Character;
                    actor.Hp=record.GetProperty("hp").GetInt64();actor.CombatMaxHp=record.GetProperty("max_hp").GetInt64();
                    actor.CombatHit=record.GetProperty("hit").GetInt32();actor.CombatEvade=record.GetProperty("evade").GetInt32();
                    actor.CommandsEnabled=record.GetProperty("commands_enabled").GetInt32();guest.MaxAttackLevel=record.GetProperty("max_attack_level").GetInt32();
                }
            }
            foreach (var enemy in source.GetProperty("enemies").EnumerateArray())
            {
                int slot=enemy.GetProperty("slot").GetInt32(),type=enemy.GetProperty("type").GetInt32();
                if (slot is <3 or >10 || (uint)type>=8) throw new ArgumentException("Invalid source enemy identity.");
                var actor=State[slot];var record=CharacterState.ReadDisc(type,enemy.GetProperty("character"));
                record.Mounted=enemy.TryGetProperty("mounted",out var mountedEnemy) && mountedEnemy.GetBoolean();
                record.EntityFlags=enemy.GetProperty("entity_flags").GetInt32();record.StopTicks=enemy.GetProperty("stop_ticks").GetInt32();record.CommandsDefault=record.CommandsEnabled;
                var timers=enemy.GetProperty("status_timers");if (timers.GetArrayLength()!=13) throw new ArgumentException("Invalid enemy status timer count.");
                for (int timer=0;timer<13;timer++) record.StatusTimers[timer]=timers[timer].GetByte();
                actor.SetEnemy(record);actor.EnemyType=type;actor.Row=enemy.GetProperty("row").GetInt32();actor.Hidden=enemy.GetProperty("hidden").GetBoolean();
                actor.ExpReward=enemy.GetProperty("exp").GetUInt32();actor.GoldReward=enemy.GetProperty("gold").GetUInt32();actor.PhysicalExpWeight=actor.EtherExpWeight=1;
                var drops=enemy.GetProperty("drops");if (drops.GetArrayLength()!=2) throw new ArgumentException("Invalid source drop count.");
                actor.PrimaryDrop=new(drops[0].GetProperty("category").GetInt32(),drops[0].GetProperty("item").GetInt32(),drops[0].GetProperty("chance").GetInt32());
                actor.SecondaryDrop=new(drops[1].GetProperty("category").GetInt32(),drops[1].GetProperty("item").GetInt32(),drops[1].GetProperty("chance").GetInt32());
            }
            for (int slot=0;slot<BattleState.SlotCount;slot++)
            {
                var actor=State[slot];if (!actor.Filled) continue;
                // Retail 801e4258..801e4628 takes each row byte as it is (formation +4/+18h, & 7Fh) and counts the actor into
                // 800d301c + (row [+8 enemy] [+10h Gear])*4; the arena configuration has eight rows of spots for both kinds
                // (+4 + row*20h, +100h + row*8), so an on-foot enemy may stand in rows 4..7 (formation 423.10's troops).
                if ((uint)actor.Row>=8) throw new ArgumentException("Invalid original formation row.");
                if(actor.Mounted && !source.TryGetProperty("gear_positions",out _))throw new ArgumentException("Mounted enemy has no original Gear formation positions.");
                ref var row=ref State.Formations[actor.Row+(slot<3?0:8)+(actor.Mounted?16:0)];
                int member=actor.Mounted?0:row.Count;if (member>=(slot<3?3:5)) throw new ArgumentException("The source formation exceeds its row capacity.");
                actor.Member=member;row.Count=actor.Mounted?1:row.Count+1;row.MemberMask|=1<<member;
                actor.Home=actor.Position=actor.Mounted?State.GearPositions[actor.Row,slot<3?0:1]:State.RowPositions[actor.Row][member+(slot<3?0:3)];
            }
            if (enemyScript!=null) BindEnemyPrograms(enemyScript);
            // An enemy acts by its AI program from the disc (BattleEncounterSource); there is no other decision source.
            else if (source.TryGetProperty("decisions",out var decisions) && decisions.GetArrayLength()!=0) throw new ArgumentException("Enemy decisions come from the disc's AI programs, not from a document.");
            for(int slot=3;slot<BattleState.SlotCount;slot++)
            {
                _reactions[slot]=_decisions[1,slot];
                if (enemyScript==null && State[slot].Filled) { State[slot].ReactionProgram=_decisions[1,slot]!=null;State[slot].EndTurnProgram=_decisions[2,slot]!=null; }
            }
            int partyCount=0,enemyCount=0;
            while(partyCount<3 && State[partyCount].Filled)partyCount++;
            for (int slot=3;slot<11;slot++) if (State[slot].Filled) enemyCount++;
            var party=new BattleParticipant[partyCount];var enemies=new BattleParticipant[enemyCount];
            int next=0;for (int slot=3;slot<11;slot++) if (State[slot].Filled) enemies[next++]=State[slot];
            for (int slot=0;slot<partyCount;slot++) party[slot]=State[slot];
            var recipients=new BattleParticipant[partyCount+enemyCount];
            for(int index=0;index<partyCount;index++)recipients[index]=party[index];
            for(int index=0;index<enemyCount;index++)recipients[partyCount+index]=enemies[index];
            var partySlots=new int[partyCount];var enemySlots=new int[enemyCount];for (int index=0;index<partyCount;index++) partySlots[index]=party[index].Slot;for (int index=0;index<enemyCount;index++) enemySlots[index]=enemies[index].Slot;
            State.Cycle=new() { Party=partySlots,Enemies=enemySlots };
            var partyProfiles=source.GetProperty("party_attacks");
            // Byte 27h of the party's copied attack banks (BattleEncounterSource.WriteRecordDelays), for the reload 80098af8.
            if(source.TryGetProperty("record_delays",out var recordDelays))
            {
                if(recordDelays.GetArrayLength()!=BattleState.RecordDelayCount)throw new ArgumentException("Invalid original attack record delay count.");
                for(int index=0;index<BattleState.RecordDelayCount;index++)
                    State.RecordDelays[index]=recordDelays[index].ValueKind==JsonValueKind.Null?BattleState.UnknownDelay:recordDelays[index].GetSByte();
            }
            for (int slot=0;slot<11;slot++)
            {
                var actor=State[slot];if (!actor.Filled) continue;
                AttackProfile[] profiles;
                if (slot<3)
                {
                    profiles=new AttackProfile[partyProfiles.GetArrayLength()];int index=0;bool supported=false;
                    foreach (var profile in partyProfiles.EnumerateArray())
                    {
                        int character=profile.GetProperty("character").GetInt32(),gear=profile.TryGetProperty("gear",out var sourceGear)?sourceGear.GetInt32():-1;
                        supported|=character==actor.Character.Id && gear==(actor.Mounted?actor.Character.Gear.Id:-1);
                        if(character==actor.Character.Id && (gear<0 || gear==actor.Character.Gear.Id))
                        {
                            if(State.PlayerForms[slot,gear<0?0:1])throw new ArgumentException("Duplicate party attack profile for one body.");
                            State.PlayerForms[slot,gear<0?0:1]=true;
                            if(profile.TryGetProperty("techniques",out var techniques))foreach(var technique in techniques.EnumerateArray())
                            {
                                // The descriptor is record +0 (a halfword); a targeting mode the rules do not model is refused when the
                                // technique is selected (SelectAbilityTargets), not here, so the encounter loads every learned ability.
                                int ability=technique.GetProperty("ability").GetInt32(),record=technique.GetProperty("record").GetInt32(),cost=technique.GetProperty("cost").GetInt32(),animation=technique.GetProperty("animation").GetInt32(),descriptor=technique.GetProperty("descriptor").GetInt32();
                                if((uint)ability>=16 || (uint)record>=profile.GetProperty("records").GetArrayLength() || profile.GetProperty("records")[record].ValueKind==JsonValueKind.Null || cost<0 || animation<0 || (descriptor&~0xffff)!=0 || _techniques[slot][gear<0?0:1][ability]!=null)throw new ArgumentException("Invalid original technique definition.");
                                var recordDescriptors=gear<0?actor.RecordDescriptors:actor.GearRecordDescriptors;
                                if((uint)record>=(uint)recordDescriptors.Length)throw new ArgumentException($"Ability {ability} names record {record}, past the {recordDescriptors.Length} records of a slot's block.");
                                recordDescriptors[record]=descriptor;
                                _techniques[slot][gear<0?0:1][ability]=new(record,animation,cost,descriptor,technique.TryGetProperty("prepare",out var prepare)?prepare.GetInt32():-1);
                            }
                            if(gear>=0 && profile.TryGetProperty("gear_attacks",out var gearAttacks))
                            {
                                if(gearAttacks.GetArrayLength()!=15)throw new ArgumentException("Invalid original Gear attack table.");
                                var table=new BattleGearAttack[15];
                                for(int entryIndex=0;entryIndex<15;entryIndex++)
                                {
                                    var entry=gearAttacks[entryIndex];int entryRecord=entry.GetProperty("record").GetInt32(),entryAnimation=entry.GetProperty("animation").GetInt32(),entryFuel=entry.GetProperty("fuel").GetInt32();
                                    if(entryRecord!=entryIndex || entryRecord>=profile.GetProperty("records").GetArrayLength() || profile.GetProperty("records")[entryRecord].ValueKind==JsonValueKind.Null || entryAnimation<0 || (uint)entryFuel>65535)throw new ArgumentException("Invalid original Gear attack definition.");
                                    table[entryIndex]=new(entryRecord,entryAnimation,entryFuel,!entry.TryGetProperty("installed",out var installed) || installed.GetBoolean());
                                }
                                _gearAttacks[slot]=table;
                                if(profile.TryGetProperty("gear_foot_animations",out var footAnimations))
                                {
                                    if(footAnimations.GetArrayLength()!=3)throw new ArgumentException("Invalid original Gear foot-recipient animations.");
                                    var animations=new int[3];for(int foot=0;foot<3;foot++)animations[foot]=footAnimations[foot].GetInt32();
                                    _gearFootAnimations[slot]=animations;
                                }
                            }
                            if(gear>=0 && profile.TryGetProperty("special_options",out var specialOptions))LoadSpecialOptions(slot,actor,profile.GetProperty("records"),specialOptions);
                            if(gear<0 && profile.TryGetProperty("foot_deathblows",out var footDeathblows))
                            {
                                if(footDeathblows.GetArrayLength()!=7 || _footPatterns==null)throw new ArgumentException("Invalid original on-foot Deathblow table.");
                                var table=new BattleFootDeathblow[7];
                                for(int row=0;row<7;row++)
                                {
                                    var entry=footDeathblows[row];int entryRecord=entry.GetProperty("record").GetInt32(),entryAnimation=entry.GetProperty("animation").GetInt32();bool installed=entry.GetProperty("installed").GetBoolean();
                                    if(entryRecord!=7+row || entryAnimation!=7+row || installed && (entryRecord>=profile.GetProperty("records").GetArrayLength() || profile.GetProperty("records")[entryRecord].ValueKind==JsonValueKind.Null))throw new ArgumentException("Invalid original on-foot Deathblow definition.");
                                    int comboCost=entry.TryGetProperty("combo_cost",out var cost)?cost.GetInt32():-1;
                                    if(comboCost is < -1 or > 255)throw new ArgumentException("Invalid original Combo cost.");
                                    table[row]=new(entryRecord,entryAnimation,installed,comboCost);
                                }
                                _footDeathblows[slot]=table;
                            }
                            var inputs=profile.GetProperty("inputs");if(inputs.GetArrayLength()!=8)throw new ArgumentException("Missing original attack input choices.");
                            for(int step=0;step<8;step++)
                            {
                                if(inputs[step].GetArrayLength()!=3)throw new ArgumentException("Invalid attack input count.");
                                for(int input=0;input<3;input++)
                                {
                                    var choice=inputs[step][input];int record=choice.GetProperty("record").GetInt32(),animation=choice.GetProperty("animation").GetInt32(),points=choice.GetProperty("action_points").GetInt32(),fuel=choice.GetProperty("fuel").GetInt32(),nextChain=choice.GetProperty("next_chain").GetInt32();
                                    if((uint)record>=profile.GetProperty("records").GetArrayLength() || animation<0 || points< -1 || fuel<0 || (uint)nextChain>=8)throw new ArgumentException("Invalid attack input definition.");
                                    _playerAttacks[slot,gear<0?0:1,step,input]=new(record,animation,points,fuel,nextChain,choice.GetProperty("relocate").GetBoolean());
                                }
                            }
                        }
                        profiles[index++]=AttackProfile.Import(profile.GetProperty("records"),actor,recipients,character,gear,profile.TryGetProperty("descriptors",out var descriptors)?descriptors:default);
                    }
                    if (!supported) throw new ArgumentException($"The active character has no imported attack records: character={actor.Character.Id}, mounted={actor.Mounted}, gear={actor.Character.Gear.Id}.");
                }
                else
                {
                    bool gearRecords=actor.Mounted && source.TryGetProperty("enemy_gear_attacks",out _);
                    profiles=[AttackProfile.Import(source.GetProperty(gearRecords?"enemy_gear_attacks":"enemy_attacks"),actor,recipients,descriptors:source.TryGetProperty(gearRecords?"enemy_gear_attack_descriptors":"enemy_attack_descriptors",out var enemyDescriptors)?enemyDescriptors:default)];
                }
                _calculate[slot]=new(CombatOperation.CalculatePlan,actor,Targets:recipients,Profiles:profiles,Reactions:slot<3?_reactions:null);
                _opponents[slot]=slot<3?enemies:party;
            }
            for(int slot=0;slot<BattleState.SlotCount;slot++)
            {
                var actor=State[slot];if(!actor.Filled)continue;
                var selected=commands.ExecuteImmediate(world,new CombatCommand(CombatOperation.PrioritizeTargets,actor,Targets:_opponents[slot]));
                if(!selected.Succeeded)throw new ArgumentException(selected.Error);
                actor.CurrentTarget=State.Priority.Default;
            }
        }
        catch { world.EndBattle();throw; }
    }
    public CommandResult Decide(int slot,BattleProgram program)
    {
        if (!ReferenceEquals(World.Battle,State)) return new(false,"The encounter has retired.");
        int phase=program switch { BattleProgram.Turn=>0,BattleProgram.Reaction=>1,BattleProgram.EndTurn=>2,_=>-1 };
        if (slot is <3 or >10 || phase<0 || _decisions[phase,slot] is not { } execute) return new(false,"No imported decision exists for this enemy phase.");
        var ai=State.Decisions;ai.ReadySlot=-1;ai.ReadyProgram=BattleProgram.None;
        switch (phase) { case 0:ai.TurnSlot=slot;break;case 1:ai.ReactionSlot=slot;break;case 2:ai.EndTurnSlot=slot;break; }
        return execute(World);
    }
    /// <summary>Each filled enemy slot decides through the interpreter for every program its type has in the file
    /// (801e4870: turn, reaction, end of turn); a missing program (0xffff) leaves the phase without a decision.</summary>
    private void BindEnemyPrograms(EnemyAiScript script)
    {
        BattleProgram[] phases=[BattleProgram.Turn,BattleProgram.Reaction,BattleProgram.EndTurn];
        for (int slot=3;slot<BattleState.SlotCount;slot++)
        {
            var enemy=State[slot];if (!enemy.Filled) continue;
            // 801e4994 / 801e49c0: the flags say whether the type has the program; the program run is the one of the
            // slot's type when it runs (a CopyEnemy changes the type and the flags, 80078e24).
            enemy.ReactionProgram=script.Start(enemy.EnemyType,EnemyAiScript.Reaction)>=0;enemy.EndTurnProgram=script.Start(enemy.EnemyType,EnemyAiScript.EndTurn)>=0;
            for (int index=0;index<phases.Length;index++)
            {
                var phase=phases[index];int selected=slot;var commands=Commands;
                _decisions[index,slot]=world=>EnemyAiInterpreter.Decide(world,commands,script,selected,phase);
            }
        }
    }
    public CommandResult Calculate(int slot)
    {
        if (!ReferenceEquals(World.Battle,State) || (uint)slot>=11 || !State[slot].Filled) return new(false,"No current actor owns this calculation.");
        return Commands.ExecuteImmediate(World,_calculate[slot]);
    }
}
