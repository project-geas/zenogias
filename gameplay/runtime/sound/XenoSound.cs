// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using Xeno.Disc;

namespace Xeno.Sound;

/// <summary>
/// Xenogears' sound management as the boot loader and the field overlay perform it, over the original driver
/// (<see cref="XenoSoundDriver"/>) and the original disc files. This is the interface the script interpreters call:
/// music by number, sound effects with channel/volume/pan, stops and fades, and field sample-bank changes. Loads that
/// retail spreads over several frames of CD reading complete at once here; their order and the driver calls are retail's.
/// Disc files are named as the game names them: (directory table index, file number) is entry
/// Directories[index] + number - 2 (80028470 selects table[index] - 1, 800295d8 reads base + number - 1).
/// </summary>
public sealed partial class XenoSound : Xeno.Field.IFieldSound, Xeno.Media.ICdVolume
{
    /// <summary>The field overlay (directory 1, file 14), identical on both discs; it holds the music bank table.</summary>
    private const string FieldOverlaySha256 = "38a1ce829a6f094c";
    private const uint FieldOverlayBase = 0x8006faf0, MusicBankTable = 0x800adfcc, MovieCueTable = 0x800ae060;
    private const int MusicDirectory = 0x1c, BootDirectory = 1, FieldDirectory = 4, ExtraBankDirectory = 0x2d;

    private XenoDisc _disc;
    public XenoSoundDriver Driver { get; }
    private readonly byte[] _musicBanks;
    private readonly byte[] _overlay;

    // Bank handle registers: boot slots 80059560 / 800595ac, field slots 80062518[0..3].
    private int _bootSlot1, _bootSlot3;
    public int[] FieldSlots { get; } = new int[4];
    // Music state (field overlay 80085b20.., exe 8001b5a8..8001b6b8).
    private bool _commonBankLoaded = true, _commonBankFreed;   // 8004f364 == 1, 8004f368
    private int _musicBank;                                    // 8006258c handle of the streamed music bank (0 = none; 8004f360)
    private int _music, _held;                                 // 80062528 open piece, 8004f2fc held piece
    private uint _musicMemory, _heldMemory;
    private bool _holdNext;                                    // 8004f348: the next release holds the piece
    private uint _fieldSet;                                    // 8006259c common field sound-effect set
    public int CurrentMusic { get; private set; } = -1;        // 8004f338
    public int MusicHandle => _music;
    public bool StreamMusicBanks { get; set; } = true;

    public XenoSound(XenoDisc disc, XenoSoundDriver driver)
    {
        _disc = disc; Driver = driver;
        byte[] overlay = XenoDisc.Unpack(File(BootDirectory, 14));
        int cueOffset = FieldVram.OverlayOffset(overlay, MovieCueTable);
        if (overlay.Length < cueOffset + 0x100)
            throw new InvalidDataException("The field overlay is truncated; its music bank table cannot be read.");
        _overlay = overlay;
        _musicBanks = overlay.AsSpan(FieldVram.OverlayOffset(overlay, MusicBankTable), 0x100 * 2).ToArray();
    }

    /// <summary>The disc whose files the service reads (music, banks, sound sets). The driver and the field overlay's
    /// tables are byte-identical on both discs (both verified by hash), so a disc change only re-points the files.</summary>
    public XenoDisc Disc
    {
        get => _disc;
        set
        {
            if (value == _disc) return;
            byte[] other = XenoDisc.Unpack(value.File(value.Directories[BootDirectory] + 14 - 2));
            if (other.Length < FieldVram.OverlayOffset(other, MovieCueTable) + 0x100)
                throw new InvalidDataException("The other disc's field overlay is truncated.");
            _disc = value;
        }
    }

    public static XenoSound Open(XenoDisc disc) { var sound = new XenoSound(disc, new XenoSoundDriver(disc.Executable())); sound.Boot(); return sound; }

    private byte[] File(int directory, int number)
    {
        int index = _disc.Directories[directory] + number - 2;
        if (_disc.Directories[directory] < 0 || index < 0 || index >= _disc.Entries.Count) throw new InvalidDataException($"No disc file {number} in directory {directory:x}.");
        return _disc.File(index);
    }

    /// <summary>Boot (80019668..80019770): driver initialised, directory 1 files 2..5 (banks 0, 38, 1, 2) loaded; 3 and 5 kept as slots.</summary>
    public void Boot()
    {
        Driver.LoadBank(File(BootDirectory, 2));
        _bootSlot1 = Driver.LoadBank(File(BootDirectory, 3));
        Driver.LoadBank(File(BootDirectory, 4));
        _bootSlot3 = Driver.LoadBank(File(BootDirectory, 5));
    }

    /// <summary>Field start: slots 1 and 3 take the boot banks (80077f18/80077f20); the common field set is registered (80085890).</summary>
    public void EnterField()
    {
        BattleMusic = DefaultBattleMusic; // 80070a28
        FieldSlots[1] = _bootSlot1; FieldSlots[3] = _bootSlot3;
        if (_fieldSet == 0) _fieldSet = Driver.RegisterSoundSet(File(FieldDirectory, 0xa8));
    }

    /// <summary>Field end (80085988): the common field set is unregistered.</summary>
    public void LeaveField()
    {
        if (_fieldSet != 0) { Driver.UnregisterSoundSet(_fieldSet); _fieldSet = 0; }
    }

    /// <summary>
    /// Field sample-bank change (fe b0, 8008aacc): frees slot <paramref name="slot"/>'s bank (80038310) and loads
    /// <paramref name="resource"/> into it: resources below 0x80 are directory 0x1c file resource+2, others directory 0x2d
    /// file (resource &amp; 0x7f)+0x1f. Loading slot 3 also replaces the boot slot 3 bank (8008ab68).
    /// </summary>
    public void ChangeFieldBank(int slot, int resource) { BeginBankChange(slot, resource); FinishBankChange(); }

    private int _bankSlot = -1;
    private byte[]? _bankRead;
    /// <summary>fe b0 phase 0 (8008ab9c): frees the slot's bank and reads the resource (800afd18 slot, 800afd08 data).</summary>
    public void BeginBankChange(int slot, int resource)
    {
        if (slot is < 0 or > 3 || resource is < 0 or > 0xff) throw new ArgumentOutOfRangeException(nameof(slot), "Field bank slot 0..3, resource 0..255.");
        Driver.FreeBank(FieldSlots[slot]);
        FieldSlots[slot] = 0;
        _bankRead = resource < 0x80 ? File(MusicDirectory, resource + 2) : File(ExtraBankDirectory, (resource & 0x7f) + 0x1f);
        _bankSlot = slot;
    }

    /// <summary>fe b0 phase 1 (8008ab10): loads the read bank into the slot; slot 3 also becomes the boot slot 3 (8008ab68).</summary>
    public void FinishBankChange()
    {
        if (_bankRead == null) throw new InvalidOperationException("fe b0 phase 1 without a phase 0 read.");
        FieldSlots[_bankSlot] = Driver.LoadBank(_bankRead);
        if (_bankSlot == 3) _bootSlot3 = FieldSlots[3];
        _bankRead = null;
    }

    /// <summary>The music bank table (field overlay 800adfcc): bank resource and "free the common bank first" flag of piece n.</summary>
    public (int Bank, bool FreesCommonBank) MusicBank(int music) => (_musicBanks[music * 2], _musicBanks[music * 2 + 1] == 1);

    // ---- the field music manager (one owner of the retail words 8004f2fc..8004f36c) -----------------------------

    /// <summary>8004f308: -1 while the per-frame step (80078b5c -> 80085c90) still has work; its result otherwise.</summary>
    public int PendingMusic { get; set; } = -1;
    /// <summary>8004f354 (and 800adb2c, the same lifetime): the requested piece's bank is still streaming. 80085560 reads
    /// the bank file through the CD ring buffer (800295d8 mode 0x100) and every music step's poll (80085c3c) takes up to
    /// five sectors (800854d0 -> 80028b14, one per call; the call that finds the ring empty with the drive idle ends the
    /// stream), so a bank of S sectors streams for ceil((S + 1) / 5) steps, the drive's double speed (150 sectors a
    /// second, five per 30 Hz frame). The driver receives the bank at the request (<see cref="XenoSoundDriver.LoadBankStreamed"/>);
    /// only the step's timing waits for the stream.</summary>
    public bool MusicBankLoading => _bankSectors >= 0;
    /// <summary>Sectors of the streaming bank not yet taken by a poll; -1 when no bank streams.</summary>
    private int _bankSectors = -1;
    /// <summary>80085c3c: the polls of one music step.</summary>
    public const int StreamPolls = 5, CdSector = 0x800;
    /// <summary>Synchronous callers (title, battles) step the music this many times at most (a bank of 0x80000 bytes
    /// streams in 52 steps).</summary>
    public const int SynchronousSteps = 256;
    /// <summary>8004f340: 0 makes the next start silent (72, 8008f724); reset to -1 after each step (80085ebc).</summary>
    public int MusicStartVolume { get; set; } = -1;
    private int _currentBank = -1;                    // 8004f33c
    private bool _sequenceRequest, _sequenceRead;     // 800afc54, 8004f358
    private bool _opened;                             // 8004f35c
    private byte[]? _sequence;                        // 80062648 music buffer
    private bool _active;                             // 8004f36c

    /// <summary>
    /// 80085b20(music, 0): releases the piece (8001b66c); 255 only clears the step (8004f308 = 0). A piece flagged in the
    /// bank table first frees the common bank 38 (80086024); its own bank is streamed (80085560 -> 800380d0/8003827c)
    /// unless already current; the sequence read is requested (800afc54) and the step armed (8004f308 = -1).
    /// </summary>
    public void RequestMusic(int music)
    {
        ReleaseMusic();
        if (music == 0xff) { PendingMusic = 0; return; }
        if (music is < 0 or >= 0x100) throw new ArgumentOutOfRangeException(nameof(music));
        var (bank, freesCommon) = MusicBank(music);
        if (freesCommon && !_commonBankFreed) { Driver.FreeBank(FieldSlots[1]); _commonBankFreed = true; _commonBankLoaded = false; }
        if (bank != 0xff && bank != _currentBank)
        {
            var data = File(MusicDirectory, bank * 2 + 0x13);
            _musicBank = StreamMusicBanks ? Driver.LoadBankStreamed(data) : Driver.LoadBank(data);
            _currentBank = bank;                      // 80085d04 at completion
            if (StreamMusicBanks) _bankSectors = (data.Length + CdSector - 1) / CdSector;   // 80085bdc: 8004f354 = 1
        }
        _sequenceRequest = true;
        PendingMusic = -1;
    }

    /// <summary>The field's per-frame music step (80078b5c): while 8004f308 is -1 it becomes 80085c90(80048324).</summary>
    public void FieldFrame()
    {
        if (PendingMusic == -1) PendingMusic = StepMusic(RequestedMusic);
    }

    /// <summary>
    /// 80085c90: a piece whose table flag is clear needs the common bank (reloaded into slot 1: 80085fb8/80085f30);
    /// a requested sequence is read (returning -1); a read sequence is opened and started at 0x7f (or silent: started at
    /// 0 and ramped to 0), or the held piece resumes over 0xf0 ticks (80039b68). Every completed step marks the music
    /// started (8004f36c) and resets the start volume; it returns 0.
    /// </summary>
    private int StepMusic(int music)
    {
        // 80085ca4..80085ce8: while the bank streams, the step polls it (80085c3c) and stays pending (-1).
        if (_bankSectors >= 0)
        {
            for (int poll = 0; poll < StreamPolls; poll++)
            {
                if (_bankSectors > 0) { _bankSectors--; continue; }
                _bankSectors = -1; break;             // 80085548: the ring is freed, 800adb2c cleared
            }
            if (_bankSectors >= 0) return -1;
        }
        if (_musicBanks[(music & 0xff) * 2 + 1] == 0 && !_commonBankLoaded)
        {
            FieldSlots[1] = _bootSlot1 = Driver.LoadBank(File(MusicDirectory, 3));
            _commonBankLoaded = true; _commonBankFreed = false;
        }
        if (_sequenceRequest)
        {
            if (CurrentMusic != music) { _sequence = File(MusicDirectory, music * 2 + 0x14); _sequenceRead = true; }
            _sequenceRequest = false;
            return -1;
        }
        if (_sequenceRead)
        {
            if (!_holdNext)
            {
                (_music, _musicMemory) = Driver.OpenMusic(_sequence!);
                // A pack's replacement plays in the piece's place; the driver runs the sequence silent (its timing words stay).
                _replaced = music != 0xff && Replacement?.Has(music) == true;
                if (MusicStartVolume == -1 && !_replaced) Driver.StartMusic(_music, 0x7f, 0);
                else { Driver.StartMusic(_music, 0, 0); Driver.SetMusicVolume(_music, 0, 0); }
                if (_replaced) Replacement!.Start(music, MusicStartVolume == -1 ? 1 : 0);
            }
            else
            {
                _music = _held; _musicMemory = _heldMemory; _held = 0; _heldMemory = 0; _holdNext = false;
                ResumeHeld();
            }
            _sequenceRead = false; _opened = true; CurrentMusic = music;
        }
        MusicStartVolume = -1; _active = true;
        return 0;
    }

    /// <summary>
    /// Plays music <paramref name="music"/> the way a field change does (80085b20, then the per-frame steps until
    /// done); 255 stops. For callers outside the field script (title, battles).
    /// </summary>
    public void PlayMusic(int music, bool silent = false)
    {
        RequestedMusic = music;
        if (silent) MusicStartVolume = 0;
        RequestMusic(music);
        for (int step = 0; step < SynchronousSteps && PendingMusic == -1; step++) FieldFrame();
        if (PendingMusic == -1) throw new InvalidOperationException($"Music {music} did not start.");
    }

    /// <summary>
    /// The same release, bank and start for a piece whose files another program names (the world map's program loads its
    /// own sequence and bank): <paramref name="bank"/> is streamed as the music bank (null: none).
    /// </summary>
    public void PlayMusic(byte[] sequence, byte[]? bank, bool silent = false)
    {
        ReleaseMusic();
        if (bank != null) { _musicBank = StreamMusicBanks ? Driver.LoadBankStreamed(bank) : Driver.LoadBank(bank); _currentBank = -1; }
        _sequence = sequence; _sequenceRead = true; MusicStartVolume = silent ? 0 : -1;
        StepMusic(0xff);
        CurrentMusic = -1;
    }

    /// <summary>The next release holds the piece instead of closing it, and the next start resumes it (8004f348; 800783e4).</summary>
    public void HoldMusic() => _holdNext = _music != 0;
    public bool HasHeldMusic => _held != 0;

    /// <summary>Stops the playing piece and resumes the held one from its position, rising from silence over 0xf0 ticks (80039b68).</summary>
    public void ResumeHeldMusic()
    {
        ReleaseMusic();
        if (_held == 0) return;
        _music = _held; _musicMemory = _heldMemory; _held = 0; _heldMemory = 0;
        ResumeHeld(); _opened = true; _active = true;
    }

    /// <summary>80085eec: closes a held piece (8004f2fc).</summary>
    public void CloseHeldMusic()
    {
        if (_held == 0) return;
        Driver.StopMusic(_held); Driver.CloseMusic(_held, _heldMemory); _held = 0; _heldMemory = 0;
        if (_heldReplaced) { Replacement!.CloseHeld(); _heldReplaced = false; }
    }

    /// <summary>8001b66c: when started (8004f36c), stops the piece (closing or holding it, 8001b5e8) and frees its bank (8001b5a8).</summary>
    public void ReleaseMusic()
    {
        if (_active)
        {
            if (_opened)
            {
                Driver.StopMusic(_music);
                if (_holdNext) { if (_held != 0) Driver.CloseMusic(_held, _heldMemory); _held = _music; _heldMemory = _musicMemory; }
                else Driver.CloseMusic(_music, _musicMemory);
                ReleaseReplacement(_holdNext);
                _music = 0; _musicMemory = 0; _opened = false;
                _holdNext = false;                                 // 8001b658: the hold request is consumed
            }
            if (_musicBank != 0) { Driver.FreeBank(_musicBank); _musicBank = 0; }
        }
        _currentBank = -1; CurrentMusic = -1; _active = false;
    }

    /// <summary>Music volume ramp (8003a89c): volume 0..127 over <paramref name="ticks"/> driver ticks (240 Hz).</summary>
    public void FadeMusic(int volume, int ticks)
    {
        if (_music == 0) return;
        if (_replaced) { Replacement!.Fade(Math.Clamp(volume, 0, 0x7f) / 127f, ticks / 240f); return; }
        Driver.SetMusicVolume(_music, volume, ticks);
    }
    /// <summary>The CD-input volume (80038d18): 0..0x7fff, at once (ticks 0) or over <paramref name="ticks"/> driver ticks.</summary>
    public void RampCdVolume(int volume, int ticks) => Driver.SetCdVolume(volume, ticks);
    /// <summary>The CD-input volume the driver hands to the SPU now (0..0x7fff).</summary>
    public int CdVolume => Driver.CdVolume;
    /// <summary>Music pitch/tempo ramp (8008c938 -> 8003a948).</summary>
    public void ShiftMusic(int semitones, int ticks) { if (_music != 0) Driver.SetMusicTempo(_music, semitones, ticks); }
    public void ScaleMusicTempo(int scale, int ticks) { if (_music != 0) Driver.SetMusicSpeed(_music, scale, ticks); }

    /// <summary>Field script sound (800855c8): stops field channel <paramref name="channel"/> &amp; 7 and plays the sound there.</summary>
    public void PlaySound(int sound, int channel, int volume = 0x7f, int pan = 0x40)
    {
        channel &= 7;
        Driver.StopSoundChannel(channel * 2);
        Driver.PlaySoundOn(sound, channel * 2, volume, pan);
    }
    void Xeno.Field.IFieldSound.PlaySound(int sound, int volume, int pan, int channel) => PlaySound(sound, channel, volume, pan);
    /// <summary>800b21b8: the last sound 80085634 played.</summary>
    public int LastSound { get; private set; }
    /// <summary>80085634: sound 0 stops the field channel, any other is recorded and played at 0x7f / 0x40.</summary>
    public void PlayOrStopSound(int sound, int channel)
    {
        if (sound == 0) { StopSound(channel & 7); return; }
        LastSound = sound; PlaySound(sound, channel, 0x7f, 0x40);
    }
    /// <summary>Stops field channel <paramref name="channel"/> (8003a20c).</summary>
    public void StopSound(int channel) => Driver.StopSoundChannel(channel * 2);
    public void StopAllSounds() => Driver.StopAllSounds();
    /// <summary>A pause (80037ee4 / 80037e8c): every voice silent and the driver held, then resumed where it was.</summary>
    public void MuteVoices() => Driver.MuteVoices();
    public void UnmuteVoices() => Driver.UnmuteVoices();
    public void StopChannel(int driverChannel) => Driver.StopSoundChannel(driverChannel);
    public void PlayOnChannel(int sound, int driverChannel, int volume, int pan) => Driver.PlaySoundOn(sound, driverChannel, volume, pan);
    /// <summary>Channel volume ramp (8003a450); field channel c is driver channel 2c.</summary>
    public void FadeChannel(int driverChannel, int volume, int ticks) => Driver.SetSoundChannelVolume(driverChannel, volume, ticks);
    public void SetChannelVolume(int driverChannel, int volume) => Driver.SetSoundChannelLevel(driverChannel, volume);
    public void PanChannel(int driverChannel, int pan) => Driver.SetSoundChannelPan(driverChannel, pan);
    public int PlayingTracks() => Driver.SoundChannels(-1);
    /// <summary>8004f36c: the music step completed since the last release (80085ed0).</summary>
    public bool MusicActive => _active;
    /// <summary>8004f324: the field music scripts requested (0xff none).</summary>
    public int RequestedMusic { get; set; } = 0xff;

    // ---- movie cues (fe a0's cue list; the field movie loop 800a7c58 calls them) ------------------------------------

    private uint _cueSet;          // 800b235c: the registered cue sound set
    private int _cueIdentifier;    // its handle +0x14
    private int _cueCursor = -1;   // 800c3a64: entry index into the cue table 800ae060

    /// <summary>
    /// 80085788: stops every sound (80039ff8), reads directory 0x1c file 0x115+<paramref name="list"/> and registers it as a
    /// sound set (80038428), and places the cursor after the (list+1)th closing entry (frame 0xffff) of the cue table
    /// 800ae060 ({frame, sound} halfword pairs).
    /// </summary>
    public void StartMovieCues(int list)
    {
        if (list is < 0 or >= 0xff) throw new ArgumentOutOfRangeException(nameof(list), "Movie cue list 0..254 (0xff is none).");
        if (_cueSet != 0) throw new InvalidOperationException("A movie cue set is already registered (80085738 not called).");
        Driver.StopAllSounds();
        byte[] set = File(MusicDirectory, 0x115 + list);
        _cueSet = Driver.RegisterSoundSet(set);
        _cueIdentifier = BinaryPrimitives.ReadUInt16LittleEndian(set.AsSpan(0x14));
        int cursor = 0;
        for (int closed = 0; closed <= list; closed++)
        {
            while (CueEntry(cursor).Frame != 0xffff) cursor++;
            cursor++;
        }
        _cueCursor = cursor;
    }

    /// <summary>80085678: plays every cue whose frame plus the movie's first frame the shown frame has reached, in list
    /// order, through 80039ec4(identifier &lt;&lt; 16 | sound &amp; 0xff, (sound &gt;&gt; 7) &amp; 0xe).</summary>
    public void StepMovieCues(int firstFrame, int frame)
    {
        if (_cueSet == 0) throw new InvalidOperationException("Movie cues stepped without a registered cue set (80085788).");
        while (true)
        {
            var (cueFrame, sound) = CueEntry(_cueCursor);
            if (frame < cueFrame + (firstFrame & 0xffff)) return;
            Driver.PlayCue(_cueIdentifier << 16 | sound & 0xff, sound >> 7 & 0xe);
            _cueCursor++;
        }
    }

    /// <summary>80085738: stops every sound (80039ff8) and unregisters the cue set (8003852c).</summary>
    public void EndMovieCues()
    {
        if (_cueSet == 0) return;
        Driver.StopAllSounds(); Driver.UnregisterSoundSet(_cueSet); _cueSet = 0; _cueCursor = -1;
    }

    private (int Frame, int Sound) CueEntry(int index)
    {
        int at = FieldVram.OverlayOffset(_overlay, MovieCueTable) + index * 4;
        if (index < 0 || at + 4 > _overlay.Length) throw new InvalidDataException($"Movie cue entry {index} lies beyond the field overlay.");
        return (BinaryPrimitives.ReadUInt16LittleEndian(_overlay.AsSpan(at)), BinaryPrimitives.ReadUInt16LittleEndian(_overlay.AsSpan(at + 2)));
    }
}
