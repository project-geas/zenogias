// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;

namespace Xeno.Battle;

/// <summary>What a Gear asks of the battle's sound: one request per driver call (80039e60 play, 8003a2e4 level, 8003a3b8
/// volume), with the set's identifier (800ae220) already resolved.</summary>
public readonly record struct GearSoundRequest(uint Routine, int Identifier, int Sound, int Value, int Ticks);

/// <summary>The battle's Gear sounds and timeline records (800ae220, 800ae2a4's types 5 and 8).</summary>
public sealed partial class BattleGears
{
    /// <summary>The one XenoSound's driver calls for Gear sounds (null headless: the requests are counted).</summary>
    public Action<GearSoundRequest>? Sounds;
    /// <summary>800ae220 set 0: the resident battle set's identifier (8005919c +14h; XenoSound.BattleSetIdentifier).</summary>
    public Func<int>? ResidentSet;
    /// <summary>800ae220 set 3: the identifier of the set at 800c4924, the battle event's own set ([800d3278]+0x818, which
    /// the event start stores there at 801e5610), or null before any event stored one.</summary>
    public Func<int?>? EventSet;
    public int SoundRequests { get; private set; }
    private int? _residentIdentifier;

    private void Sound(uint routine, int identifier, int sound, int value = 0, int ticks = 0)
    {
        SoundRequests++;
        Sounds?.Invoke(new GearSoundRequest(routine, identifier, sound & 0xffff, value, ticks));
    }

    /// <summary>800ae220(controller, set): the identifier of the set's seds (+14h): 0 the resident battle set, 1 the Gear's
    /// own (+b0: its animation resource's part after the program table, entry 1; the field copy stores it at 801e7c1c), 2 the loaded bundle's (+b4 = part 1, entry 1), 3 800c4924's
    /// (the battle event's own set, <see cref="EventSet"/>).</summary>
    private int SetIdentifier(GearController controller, int set)
    {
        if (set == 3) return EventSet?.Invoke() ?? throw new GearProgramException($"Gear {controller.Name}: sound set 3 (800c4924) before a battle event stored its set there (801e5610).");
        byte[]? seds = set switch
        {
            0 => null,
            1 => Entry(Rigs[controller.Slot]?.TableEnd, 1),
            2 => controller.Bundle is GearBundle bundle && bundle.Drawing.Length > 1 ? bundle.Drawing[1] : null,
            _ => throw new GearProgramException($"Gear {controller.Name}: sound set {set} (800ae220 knows 0..3; see SetWord)."),
        };
        if (set == 0) return ResidentSet?.Invoke() ?? (_residentIdentifier ??= BinaryPrimitives.ReadUInt16LittleEndian(_disc.DirectoryFile(BattleSoundFiles.ResidentBattleDirectory, BattleSoundFiles.ResidentBattleSetFile - 2).AsSpan(0x14)));
        if (seds == null || seds.Length < 0x16 || !seds.AsSpan().StartsWith("seds"u8)) throw new GearProgramException($"Gear {controller.Name}: sound set {set} has no seds.");
        return BinaryPrimitives.ReadUInt16LittleEndian(seds.AsSpan(0x14));
    }

    /// <summary>800ae220's return word, which every caller adds to the sound number (800aca30, 800ae9ec, 800aea70): the set's
    /// identifier &lt;&lt; 16 for sets 0..3; any other set leaves through the last compare (800ae278 ori v0, zero, 3;
    /// 800ae27c bne) with v0 = 3, so the request names identifier 0 and the sound number plus 3.</summary>
    private int SetWord(GearController controller, int set) => set is >= 0 and <= 3 ? SetIdentifier(controller, set) << 16 : 3;

    /// <summary>A driver call with the caller's sum of 800ae220's word and the sound number (a0 = word + sound).</summary>
    private void SoundWord(uint routine, int word, int sound, int value = 0, int ticks = 0)
    {
        int a0 = unchecked(word + sound);
        Sound(routine, (int)((uint)a0 >> 16), a0 & 0xffff, value, ticks);
    }

    private static byte[]? Entry(byte[]? container, int entry)
    {
        if (container == null || container.Length < 4) return null;
        var parts = Xeno.Disc.ResourceContainer.Split(container, 0);
        return entry < parts.Length && parts[entry].Length > 0 ? parts[entry] : null;
    }

    public void FadeSound(GearController controller, int set, int sound, int ticks) => SoundWord(0x8003a3b8, SetWord(controller, set), sound, 0, ticks);

    /// <summary>800b12d0(slot, mask): the record result of the slot passes unless its kind's bit is in the mask (0/1 bit 0,
    /// 2/3 bit 3, 4 bit 2, 5 bit 1; kinds from 6 pass only with an empty mask).</summary>
    private bool Passes(int slot, int mask)
    {
        int result = ActionResult(slot) & 0xff;
        int bit = result switch { 0 or 1 => 1, 2 or 3 => 8, 4 => 4, 5 => 2, _ => -1 };
        if (bit < 0) return (mask & 0xff) == 0;
        return (mask & bit) == 0;
    }

    /// <summary>800ae2a4's battle records: 5 (800ae93c) a sound, 8 (800aeae0) the targets' reactions; the drawings 1 (an effect,
    /// BattleGears.Effects.cs), 2 a ribbon (BattleGears.Ribbons.cs); 3/4 and 9 are the controller's (GearVm.Screen.cs).</summary>
    public void TimelineEvent(GearController c, int type, byte[] data, int at)
    {
        switch (type)
        {
            case 1: TimelineEffect(c, data, at); break;
            case 2: TimelineRibbon(c, data, at); break;
            case 5: TimelineSound(c, data, at); break;
            case 8: Reactions(c, data, at); break;
            default: throw new GearProgramException($"Gear {c.Name}: timeline record type {type} at 0x{at:x} (800ae2a4 table 8007075c) is a drawing not modelled yet.");
        }
    }

    /// <summary>800ae93c: when the first target's result passes +4: with +7 = 1 and the arena's +35f, sound +35f + 0ah of
    /// the Gear's own set; then sound +3 (and +6 when set) of set +5, 8 further with arena +35f = 3 and +7 = 2; their level
    /// (8003a2e4) is the Gear's +39 (with arena +35f = 3 and +7 not 2: +39 * 60 / 107, 800aea38).</summary>
    private void TimelineSound(GearController c, byte[] data, int at)
    {
        int first = 0; while (first < 13 && ((Targets >> first) & 1) == 0) first++;
        if (!Passes(first, data[at + 4])) return;
        int mode = ArenaWord(0x35e) >> 8, offset = 0;
        if (data[at + 7] == 1 && mode != 0) SoundWord(0x80039e60, SetWord(c, 1), mode + 0xa);
        int set = SetWord(c, data[at + 5]);
        if (mode == 3 && data[at + 7] == 2) offset = 8;
        SoundWord(0x80039e60, set, data[at + 3] + offset);
        if (data[at + 6] != 0) SoundWord(0x80039e60, set, data[at + 6] + offset);
        int level = c.U8(0x39);
        if (mode == 3 && data[at + 7] != 2) level = (int)((long)(level * 60) * 0x4c8f8d29 >> 32 >> 5) - ((level * 60) >> 31);
        level = (short)level;
        SoundWord(0x8003a2e4, set, data[at + 3] + offset, level);
        if (data[at + 6] != 0) SoundWord(0x8003a2e4, set, data[at + 6] + offset, level);
    }

    /// <summary>800aeae0: every target of the program's mask (+10a) that is a Gear reacts to the acting Gear (bit of
    /// 800c3d40) by its result: 0/1 +5 (+6 when its +4a bit 1), 2/3 +9, 4 +8, 5 +7 (none from 6 or when 800b12d0(+3)
    /// stops it, or 0); with +4 (and the target's +4a bit 1 clear) from this Gear's programs (800aa564), else its own
    /// (800aa454). 800c3d40 / 800c3e30 are kept around it.</summary>
    private void Reactions(GearController c, byte[] data, int at)
    {
        var saved = (ActingGear, Target);
        int acting = (short)ActingGear, actingBit = 1 << (acting & 31);
        for (int slot = 0; slot < 13; slot++)
        {
            if (((c.U16(0x10a) >> slot) & 1) == 0) continue;
            var gear = Gear(slot);
            bool shielded = gear != null && (gear.U16(0x4a) & 2) != 0;
            bool fromSource = data[at + 4] != 0 && !shielded;
            int result = ActionResult(slot) & 0xff;
            int animation = result switch { 0 or 1 => shielded ? data[at + 6] : data[at + 5], 2 or 3 => data[at + 9], 4 => data[at + 8], 5 => data[at + 7], _ => -1 };
            if (!Passes(slot, data[at + 3])) animation = -1;
            if (gear == null || animation <= 0) continue;
            if (fromSource)
            {
                // 800aa564(source, slot, mask, animation): 800c3d40 = slot, 800c3e30 = mask, +35 = 0, unless the slot is the
                // first of the mask the slot runs the source's animation.
                ActingGear = slot; Target = actingBit & 0xffff;
                gear.Set8(0x35, 0);
                int first = 0; while (first < 13 && ((Target >> first) & 1) == 0) first++;
                if (slot != first) Vm.Start(gear, animation, Target, c);
            }
            else TargetAnimation(slot, actingBit, animation);
        }
        (ActingGear, Target) = saved;
    }
}
