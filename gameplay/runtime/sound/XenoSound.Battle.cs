// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;

namespace Xeno.Sound;

/// <summary>
/// Battle and menu sound requests on the one sound service: the routines the field overlay, the executable's battle
/// entry and the battle / menu overlays call. A set sound is named as retail names it: the registered set's identifier
/// (its handle +0x14) in the high half and the sound number in the low byte.
/// </summary>
public sealed partial class XenoSound
{
    private const int BattleEntryDirectory = 0xc, ResidentBattleDirectory = Xeno.Battle.BattleSoundFiles.ResidentBattleDirectory, ResidentBattleSetFile = Xeno.Battle.BattleSoundFiles.ResidentBattleSetFile;
    /// <summary>800b2290's field-start value (80070a28): the field's battle piece unless a script changes it.</summary>
    public const int DefaultBattleMusic = 0x1d;

    /// <summary>800b2290: the field's battle piece, 0x1d at field start (80070a28; <see cref="EnterField"/>).</summary>
    public int BattleMusic { get; set; } = DefaultBattleMusic;
    /// <summary>800afc78: the field piece requested when the battle started (800783cc), requested again on return.</summary>
    public int FieldMusicBeforeBattle { get; private set; } = 0xff;
    private uint _entrySet, _eventSet;
    private int _entryIdentifier, _eventIdentifier;
    private byte[]? _entryTable;

    /// <summary>The executable's battle entry sound table (8004f388): three sounds per entry mode, 0xff none.</summary>
    private ReadOnlySpan<byte> EntryTable
    {
        get
        {
            if (_entryTable == null)
            {
                byte[] exe = _disc.Executable();
                _entryTable = exe.AsSpan(Xeno.Disc.XenoExecutable.FileOffset(exe, 0x8004f388u), 3 * 6).ToArray();
            }
            return _entryTable;
        }
    }

    /// <summary>
    /// 800783a0..80078410, a field battle starting: the battle piece (800b2290) is requested unless it already plays
    /// (8004f338); a playing piece is held (8004f348 = 1) for the field's return, released (8001b66c), and the battle
    /// piece requested (8004f324, 8004f308 = -1, 80085b20(music, 1)), then stepped in like a field change.
    /// </summary>
    public void StartBattleMusic(int music)
    {
        FieldMusicBeforeBattle = RequestedMusic;
        if (CurrentMusic == music) return;
        if (CurrentMusic != -1) HoldMusic();
        ReleaseMusic();
        PendingMusic = -1; RequestedMusic = music;
        RequestMusic(music);
        for (int step = 0; step < SynchronousSteps && PendingMusic == -1; step++) FieldFrame();
        if (PendingMusic == -1) throw new InvalidOperationException($"Battle music {music} did not start.");
    }

    /// <summary>
    /// 800790b0..80079104, the field after a battle: unless its piece (8004f324) still plays, the battle piece is released,
    /// a held piece is marked to resume (8004f348 = 1 when 8004f2fc is set) and the field piece requested (80085b20), so the
    /// step resumes the held piece over 0xf0 ticks (80085e74 -> 80039b68) or starts the piece afresh.
    /// </summary>
    public void EndBattleMusic() => EndBattleMusic(FieldMusicBeforeBattle);
    public void EndBattleMusic(int fieldMusic)
    {
        if (CurrentMusic == fieldMusic) return;
        ReleaseMusic();
        PendingMusic = -1;
        if (_held != 0) _holdNext = true;
        RequestedMusic = fieldMusic;
        RequestMusic(fieldMusic);
        for (int step = 0; step < SynchronousSteps && PendingMusic == -1; step++) FieldFrame();
        if (PendingMusic == -1) throw new InvalidOperationException($"Field music {fieldMusic} did not return.");
    }

    /// <summary>
    /// 8001bbac (from the battle transition 800b80b4): directory 0xc file 2 is registered as the entry set (80038428) and
    /// the entry mode's sounds from 8004f388 play on the reserved channel (80039db8); mode 4 plays none (8001bcc0).
    /// </summary>
    public void BattleEntry(int mode)
    {
        if (mode is < 0 or > 5) throw new ArgumentOutOfRangeException(nameof(mode), "Battle entry modes 0..5 (8005954c).");
        if (_entrySet == 0)
        {
            byte[] set = File(BattleEntryDirectory, 2);
            _entrySet = Driver.RegisterSoundSet(set); _entryIdentifier = BinaryPrimitives.ReadUInt16LittleEndian(set.AsSpan(0x14));
        }
        if (mode == 4) return;
        for (int i = 0; i < 3; i++)
        {
            int sound = EntryTable[mode * 3 + i];
            if (sound != 0xff) Driver.PlayReservedSound(_entryIdentifier << 16 | sound);
        }
    }

    /// <summary>
    /// The resident battle sound set 8005919c: the battle loader overlay (directory 0xc file 4, run at 801e4000) selects
    /// directory 0x2c (80028470(0x2c, 0), 801e6f20) and loads its files 1..3 (801e6f38..801e6fbc); once loaded, 801e6ebc
    /// registers file 3 (80038428) and stores it at 8005919c (801e6ee0). The battle overlay's sound helper 8008aa40, the
    /// effect programs' resident sounds (800b4248 / 800b42fc) and the event's nonzero-bank sounds (801e7fb8 / 801e803c) play
    /// from it; battle end unregisters and frees it (800b87e0..800b87f0). The battle event's own set (directory 0x20 file 4,
    /// 801e5588..801e55dc) is a different set (identifier 0x7ff against this one's 1), registered by the event start.
    /// </summary>
    public void EnterBattle()
    {
        if (_eventSet != 0) return;
        // 800b81e4..800b81ec, the battle start: the boot slot 3 bank (800595ac, SPU 0x68000) is freed; that region holds the
        // battle's effect bank (800c3a6c) while the battle runs.
        if (_bootSlot3 != 0) { Driver.FreeBank(_bootSlot3); if (FieldSlots[3] == _bootSlot3) FieldSlots[3] = 0; _bootSlot3 = 0; }
        byte[] set = File(ResidentBattleDirectory, ResidentBattleSetFile);
        _eventSet = Driver.RegisterSoundSet(set); _eventIdentifier = BinaryPrimitives.ReadUInt16LittleEndian(set.AsSpan(0x14));
    }

    /// <summary>8008aa40: battle event sound <paramref name="sound"/> on the reserved channel (80039db8).</summary>
    public void PlayBattleSound(int sound)
    {
        if (_eventSet == 0) throw new InvalidOperationException("Battle sound before the battle set was registered (EnterBattle).");
        Driver.PlayReservedSound(_eventIdentifier << 16 | sound & 0xff);
    }

    /// <summary>
    /// A sound set an overlay loads for itself (a battle event program's bank, a battle effect's set, the menu's set,
    /// registered by 80038428): returns its handle and the identifier (+0x14) its sounds are named by.
    /// </summary>
    public (uint Handle, int Identifier) RegisterSet(byte[] seds) => (Driver.RegisterSoundSet(seds), BinaryPrimitives.ReadUInt16LittleEndian(seds.AsSpan(0x14)));
    /// <summary>8003864c(seds, 0): whether a set with <paramref name="seds"/>'s identifier (+0x14) is already registered.</summary>
    public bool HasSet(byte[] seds) => seds.Length >= 0x16 && Driver.HasSoundSet(BinaryPrimitives.ReadUInt16LittleEndian(seds.AsSpan(0x14)));
    /// <summary>8003852c: releases a set from <see cref="RegisterSet"/>.</summary>
    public void UnregisterSet(uint handle) => Driver.UnregisterSoundSet(handle);
    /// <summary>8003a094: stops the channels playing any sound of a set from <see cref="RegisterSet"/>.</summary>
    public void StopSetSounds(uint handle) => Driver.StopSetSounds(handle);
    /// <summary>800b4260 / 801cb038: a set sound on a free channel (80039e60), as the battle effect programs and the menu play them.</summary>
    public void PlaySetSound(int identifier, int sound) => Driver.PlaySetSound(identifier << 16 | sound & 0xffff);
    /// <summary>80039e18 (the map's cutscenes): the set's sound started without the free-channel search.</summary>
    public void PlayFixedSetSound(int identifier, int sound) => Driver.PlayFixedSetSound(identifier << 16 | sound & 0xffff);
    /// <summary>801e7f70 (battle event OP31): 80039f18(identifier &lt;&lt; 16 | sound, volume, pan) on a free channel.</summary>
    public void PlaySetSound(int identifier, int sound, int volume, int pan) => Driver.PlaySound(identifier << 16 | sound & 0xffff, volume, pan);
    /// <summary>800b429c / 8008aa40: 80039db8, the reserved last channel.</summary>
    public void PlayReservedSetSound(int identifier, int sound) => Driver.PlayReservedSound(identifier << 16 | sound & 0xffff);
    /// <summary>800b42cc: 80039ec4 on driver channel (channel &amp; 0xfe) ^ 8.</summary>
    public void PlaySetSoundOn(int identifier, int sound, int channel) => Driver.PlayCue(identifier << 16 | sound & 0xffff, channel);
    /// <summary>800b4318: 8003a14c stops the channels playing the sound.</summary>
    public void StopSetSound(int identifier, int sound) => Driver.StopSound(identifier << 16 | sound & 0xffff);
    /// <summary>8003a3b8(identifier &lt;&lt; 16 | sound, volume, ticks): the set sound's channels move to the volume (Gear 3c fades
    /// out with 0).</summary>
    public void SetSetSoundVolume(int identifier, int sound, int volume, int ticks) => Driver.SetSoundVolume(identifier << 16 | sound & 0xffff, volume, ticks);
    /// <summary>801e7ff4 (battle event OP41): 8003a2e4(identifier &lt;&lt; 16 | sound, value) on the channels playing it.</summary>
    public void SetSetSoundLevel(int identifier, int sound, int value) => Driver.SetSoundLevel(identifier << 16 | sound & 0xffff, value);
    /// <summary>The resident battle set's (8005919c) identifier (after <see cref="EnterBattle"/>), for OP31/OP41 with a nonzero bank operand.</summary>
    public int BattleSetIdentifier => _eventSet != 0 ? _eventIdentifier : throw new InvalidOperationException("No battle set registered (EnterBattle).");

    private const int BattleBankDirectory = 0x2c, VoiceBankFile = 7;   // directory 0x2c: battle sound banks
    /// <summary>The attack bundle's registered sound set (800c0fac's seds), 0 = none, and its identifier.</summary>
    private uint _bundleSet;
    private int _bundleIdentifier;

    /// <summary>800c0fac: an attack bundle's parts from 3 on: its seds is registered (80038428; every bundle's set is named
    /// 7, so one bundle is registered at a time), its wds replaces the battle's effect bank (800c0f70 frees the previous,
    /// 80037fd8 loads it). Returns the set's identifier.</summary>
    public int LoadBattleBundle(System.Collections.Generic.IReadOnlyList<byte[]> parts)
    {
        if (_bundleSet != 0) throw new InvalidOperationException("An attack bundle's sound set is already registered (800d3350); 800bf354 registers one at a time.");
        for (int part = 3; part < parts.Count; part++)
        {
            var data = parts[part];
            if (data.AsSpan().StartsWith("seds"u8)) { _bundleSet = Driver.RegisterSoundSet(data); _bundleIdentifier = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(0x14)); }
            else if (data.AsSpan().StartsWith("wds "u8)) { FreeEffectBank(); EffectBank = Driver.LoadBank(data); }
        }
        if (_bundleSet == 0) throw new InvalidOperationException("The attack bundle has no sound set (seds) from part 3 on.");
        return _bundleIdentifier;
    }

    /// <summary>800c1140: the attack bundle's sound set is unregistered (8003852c); its wds stays the effect bank.</summary>
    public void ReleaseBattleBundle()
    {
        if (_bundleSet == 0) return;
        Driver.UnregisterSoundSet(_bundleSet); _bundleSet = 0;
    }

    /// <summary>800b8b68..800b8c04: the battle voice bank (directory 0x2c file 7) becomes the effect bank (800c0f70, 80037fd8).</summary>
    public void LoadVoiceBank() { FreeEffectBank(); EffectBank = Driver.LoadBank(File(BattleBankDirectory, VoiceBankFile)); }
    /// <summary>800bfba0: the Gear bank (directory 2ch file 5) becomes the effect bank (800c0f70, 80037fd8).</summary>
    public void LoadGearBank() { FreeEffectBank(); EffectBank = Driver.LoadBank(File(BattleBankDirectory, 5)); }

    /// <summary>Directory 0x2d: battle voices (800b838c selects it as 80028470(0x2c, 1)).</summary>
    public const int VoiceDirectory = 0x2d;
    private const uint VoiceTableAddress = 0x800c35dc, BattleOverlayBase = 0x8006faf0;
    private ushort[]? _voiceTable;
    private (uint Set, int Bank, int Sound)? _voice;

    /// <summary>800c35dc in the battle overlay: per voice set {u16 first file, s16 first sound} (sets 0..10).</summary>
    private ushort[] VoiceTable
    {
        get
        {
            if (_voiceTable != null) return _voiceTable;
            var overlay = new Xeno.Disc.BattleOverlayTables(_disc);
            var table = new ushort[22];
            for (int i = 0; i < table.Length; i++) table[i] = (ushort)overlay.Half(VoiceTableAddress + (uint)i * 2);
            return _voiceTable = table;
        }
    }

    /// <summary>
    /// 800b838c(set, clip), up to the wait: the effect bank 800c3a6c is freed (800c0f70); in directory 0x2d the set's first
    /// file (800c35dc[set].file) is its sequence set and file first + 1 + clip the clip's sample bank (set 8: always
    /// 800c35fc + 1); both load (80029afc), the set is registered (80038428), the bank loaded (80037fd8), and sound
    /// first sound + clip of the set plays on a free channel (80039e60). The routine then draws battle frames (800be790)
    /// while <see cref="VoicePlaying"/>, and ends with <see cref="EndVoice"/>.
    /// </summary>
    public void StartVoice(int set, int clip)
    {
        if (_voice != null) throw new InvalidOperationException("A battle voice is already playing (800b838c runs one at a time).");
        FreeEffectBank();
        if ((uint)set > 10) throw new ArgumentOutOfRangeException(nameof(set), $"Battle voice set {set}: the table 800c35dc holds sets 0..10.");
        int first = VoiceTable[set * 2]; short baseSound = unchecked((short)VoiceTable[set * 2 + 1]);
        int bankFile = set == 8 ? VoiceTable[8 * 2] + 1 : first + 1 + clip;
        byte[] seds = File(VoiceDirectory, first), wds = File(VoiceDirectory, bankFile);
        uint registered = Driver.RegisterSoundSet(seds);
        int bank = Driver.LoadBank(wds);
        int sound = BinaryPrimitives.ReadUInt16LittleEndian(seds.AsSpan(0x14)) << 16 | (baseSound + clip) & 0xffff;
        Driver.PlaySetSound(sound);
        _voice = (registered, bank, sound);
    }

    /// <summary>800c3a6c: the battle's effect sample bank (SPU 0x68000; loaded by 800b8bbc, 800bfc20, 800c1058).</summary>
    public int EffectBank { get; set; }
    /// <summary>800c0f70: the effect bank is freed (80038310) and 800c3a6c cleared.</summary>
    public void FreeEffectBank() { if (EffectBank != 0) Driver.FreeBank(EffectBank); EffectBank = 0; }

    /// <summary>800b84d4: 8003a5d0(sound) is nonzero while a channel plays the voice.</summary>
    public bool VoicePlaying => _voice is { } voice && Driver.SoundChannels(voice.Sound) != 0;

    /// <summary>800b84f4..800b8510: the set is unregistered (8003852c), the bank freed (80038310), the files released.</summary>
    public void EndVoice()
    {
        if (_voice is not { } voice) return;
        Driver.UnregisterSoundSet(voice.Set); Driver.FreeBank(voice.Bank); _voice = null;
    }

    /// <summary>Battle end: the battle's sets are unregistered (8003852c) after every sound stops (80039ff8).</summary>
    public void LeaveBattle()
    {
        Driver.StopAllSounds();
        EndVoice(); ReleaseBattleBundle();
        // 800b86a0..800b8700, battle end: the effect bank is freed and directory 0x2c file 5 (bank 2 at SPU 0x68000, the boot
        // slot 3 bank's contents) loads into 800595ac again.
        FreeEffectBank();
        if (_bootSlot3 == 0) { _bootSlot3 = Driver.LoadBank(File(ResidentBattleDirectory, 5)); FieldSlots[3] = _bootSlot3; }
        if (_eventSet != 0) { Driver.UnregisterSoundSet(_eventSet); _eventSet = 0; }
        if (_entrySet != 0) { Driver.UnregisterSoundSet(_entrySet); _entrySet = 0; }
    }
}
