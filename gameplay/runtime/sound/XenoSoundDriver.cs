// SPDX-License-Identifier: AGPL-3.0-only
using Wol.Engine.Audio;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;

namespace Xeno.Sound;

/// <summary>A sound-driver call failed: the driver's own error code (its fatal handler 8003f6b0) or a sandbox fault.</summary>
public sealed class XenoSoundDriverException(string message) : Exception(message);

/// <summary>
/// The original Xenogears sound driver, taken from the disc's boot executable, running at runtime in WoL Engine's
/// PlayStation CPU/SPU sandbox (<c>NativePs1AudioSandbox</c>). One instance is the console's one driver: every bank,
/// sequence, music piece and sound effect shares its SPU, voices and reverb, as on the console.
/// Each method is one retail driver entry point (addresses in the US executable; the driver code is byte-identical on
/// both discs and is verified by hash). Volumes and pans are the driver's 0..127 operands.
/// </summary>
public sealed class XenoSoundDriver : IDisposable
{
    public const int SampleRate = 44100, TickRate = 240;
    /// <summary>SHA-256 of executable bytes 0x80037b88..0x8004e000 (US) or 0x80037a30..0x8004dea8 (Japan).</summary>
    public const string DriverSha256 = "28666b68e17afc6f55d61dc6278429d716e3574a51b1341670bd2533fd650097";
    public const string JapanDriverSha256 = "e9b42f2831d5526ee94204a5881e9fa3cb0cfe26eb7759602f00571633e8b2ad";
    private const uint DriverStart = 0x80037b88, DriverEnd = 0x8004e000, JapanDriverDelta = 0x158;
    private const uint JapanCdVolumeLeft = 0x80059a6c;
    private const long Budget = 2_000_000;

    // Driver entry points (US executable).
    private const uint Initialize = 0x80037b88;         // (mode)
    private const uint BankLoad = 0x80037fd8;           // (wds, 0) -> bank handle; whole bank in memory
    private const uint BankStreamOpen = 0x800380d0;     // (wds header, header bytes, 0) -> handle; refuses a loaded bank id (0x16)
    private const uint BankStreamWrite = 0x8003827c;    // (bytes, length): next sample bytes of the open stream
    private const uint BankFree = 0x80038310;           // (handle)
    private const uint SetRegister = 0x80038428;        // (seds): sound-effect set, kept in memory while registered
    private const uint SetUnregister = 0x8003852c;      // (seds)
    private const uint SetFind = 0x8003864c;            // (seds or 0, identifier) -> registered set handle or 0
    private const uint MusicOpen = 0x80039850;          // (smds) -> music handle (kept in memory while open)
    private const uint MusicStart = 0x80039a80;         // (handle, volume, ticks)
    private const uint MusicResume = 0x80039b68;        // (handle, volume, ticks): from its position
    private const uint MusicStop = 0x80039c4c;          // (handle)
    private const uint MusicClose = 0x800399d4;         // (handle)
    private const uint MusicVolume = 0x8003a89c;        // (handle, volume, ticks)
    private const uint MusicTempo = 0x8003a948;         // (handle, semitones, ticks)
    private const uint MusicSpeed = 0x8003a838;         // (handle, scale (0 = 0x100), ticks): sequence +0x6e, +0x54 = +0x5a * scale
    private const uint SoundPlay = 0x80039f18;          // (sound, volume, pan): free channel
    private const uint SoundPlayOn = 0x80039f9c;        // (sound, channel, volume, pan)
    private const uint SoundPlaySet = 0x80039e60;       // (set id << 16 | sound): a free channel (8003a65c), 0x6000, centre
    private const uint SoundPlayFixed = 0x80039e18;     // (set id << 16 | sound): straight to 8003b644 with 0x600c (no free-channel search)
    private const uint SoundPlayReserved = 0x80039db8;  // (set id << 16 | sound): the reserved last channel ([80059478] - 2), 0x6000
    private const uint SoundStopSound = 0x8003a14c;     // (set id << 16 | sound): stops the channels playing it
    private const uint SoundLevel = 0x8003a2e4;         // (set id << 16 | sound, value): every channel playing it, channel word +0x74 = value << 8
    private const uint SoundPlayCue = 0x80039ec4;       // (set id << 16 | sound, channel): movie cue, driver channel (channel & 0xfe) ^ 8 at 0x6000
    private const uint SoundStopChannel = 0x8003a20c;   // (channel)
    private const uint SoundStopAll = 0x80039ff8;       // ()
    private const uint SoundStopSet = 0x8003a094;       // (set): stops every channel playing a sound of the set (identifier +0x14)
    private const uint SoundChannelVolume = 0x8003a450; // (channel, volume, ticks)
    private const uint SoundChannelPan = 0x8003a55c;    // (channel, pan)
    private const uint SoundChannelLevel = 0x8003a344;  // (channel, volume): at once
    private const uint SoundVolume = 0x8003a3b8;        // (sound, volume, ticks)
    private const uint SoundActive = 0x8003a5d0;        // (sound or -1) -> mask of channels playing it
    private const uint VoicesMute = 0x80037ee4;         // (): status 8005957c |= 0x40, every voice's volume and ADSR cleared (pause)
    private const uint VoicesUnmute = 0x80037e8c;       // (): every live channel marks its voice registers dirty (|= 0x1f5), status &= ~0x40
    private const uint Tick = 0x8003c020;               // timer handler, 240 Hz
    private const uint CdVolumeRamp = 0x80038d18;       // (volume 0..0x7fff, ticks): CD-input volume, at once when ticks is 0
    /// <summary>8005a3c0: the driver's SpuCommonAttr; +0x10 / +0x12 the CD-input volume left / right, which the tick
    /// (8003c0cc..8003c110) ramps and hands to SpuSetCommonAttr (8003c124 -> 8004d988, mask 0xc0).</summary>
    private const uint CdVolumeLeft = 0x8005a3d0;

    // Sandbox memory for data the driver keeps referencing (sequences, sets, music); banks are staged and copied.
    private const uint HeapStart = 0x80100000, HeapEnd = 0x80180000, Staging = 0x80180000, StagingEnd = 0x801f0000;
    private static bool VerifyDriverRegion(ReadOnlySpan<byte> region, bool japanese)
    {
        string expected = japanese ? JapanDriverSha256 : DriverSha256;
        if (Convert.ToHexStringLower(SHA256.HashData(region)) == expected) return true;
        if (japanese) return false;
        // 0x80046208 is in the MDEC/GPU movie routine (outside the sound driver); softsub executables patch it to j 0x8001085c.
        const int softsubHookOffset = (int)(0x80046208u - DriverStart);
        if (BinaryPrimitives.ReadUInt32LittleEndian(region.Slice(softsubHookOffset, 4)) != 0x08004217u) return false;
        byte[] copy = region.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(softsubHookOffset, 4), 0xac440000u);
        return Convert.ToHexStringLower(SHA256.HashData(copy)) == DriverSha256;
    }

    public static Func<IPs1AudioSandbox>? DefaultSandboxFactory { get; set; }
    private readonly IPs1AudioSandbox _sandbox;
    private readonly SortedDictionary<uint, uint> _used = new();
    private readonly uint _delta, _cdVolumeLeft;
    private long _tick;

    public XenoSoundDriver(byte[] executable, IPs1AudioSandbox? sandbox = null)
    {
        if (executable.Length < 2048 || BinaryPrimitives.ReadUInt32LittleEndian(executable.AsSpan(24)) != 0x80010000) throw new XenoSoundDriverException("The boot executable is not the Xenogears executable.");
        bool japanese = Xeno.Disc.XenoExecutable.IsJapanese(executable);
        _delta = japanese ? JapanDriverDelta : 0u;
        _cdVolumeLeft = japanese ? JapanCdVolumeLeft : CdVolumeLeft;
        int from = (int)(DriverStart - _delta - 0x80010000 + 2048), to = (int)(DriverEnd - _delta - 0x80010000 + 2048);
        if (executable.Length < to || !VerifyDriverRegion(executable.AsSpan(from, to - from), japanese))
            throw new XenoSoundDriverException("The boot executable does not contain the verified Xenogears sound driver.");
        _sandbox = sandbox ?? DefaultSandboxFactory?.Invoke() ?? throw new XenoSoundDriverException("WoL Engine's PlayStation audio sandbox is not configured.");
        if (!_sandbox.LoadExecutable(executable)) throw new XenoSoundDriverException("The sound-driver executable could not be loaded.");
        // Library routines outside the driver (timers, events, critical sections) have no effect in the sandbox.
        long[] stubs = japanese
            ? [0x8004034c, 0x8004035c, 0x8004036c, 0x8004038c, 0x800402ec, 0x8004046c, 0x80040540, 0x8004d4a8]
            : [0x800404d4, 0x800404e4, 0x800404f4, 0x80040514, 0x80040474, 0x800405f4, 0x800406c8, 0x8004d600];
        foreach (long address in stubs) _sandbox.AddReturn(address, 1);
        // 8003f6b0 (US) / 8003f558 (JP) is the driver's fatal error: report it instead.
        _sandbox.AddFailure(0x8003f6b0L - _delta);
        // SpuSetTransferStartAddr / SpuWrite pair, resuming after the transfer wait.
        _sandbox.AddSpuTransfer(0x8004d8d8L - _delta, 0x8004d878L - _delta, unchecked((int)(0x8003bb64u - _delta)));
        Call(Initialize, 0);
        _sandbox.SpuWrite(0x1aa / 2, 0xc000); // SPU control: enabled, unmuted (SpuInit)
    }

    public long Ticks => _tick;

    private int Call(uint address, params int[] arguments)
    {
        uint target = address - _delta;
        int result = _sandbox.Call(target, arguments, Budget);
        string error = _sandbox.GetLastError();
        if (error.Length != 0) throw new XenoSoundDriverException($"Sound driver {target:x8}({string.Join(", ", Array.ConvertAll(arguments, a => a.ToString("x")))}): {error}");
        return result;
    }

    private uint Allocate(byte[] data)
    {
        uint size = (uint)(data.Length + 3) & ~3u, at = HeapStart;
        foreach (var (start, length) in _used) { if (start - at >= size) break; at = start + length; }
        if (at + size > HeapEnd) throw new XenoSoundDriverException($"Sound memory is full ({data.Length} bytes requested).");
        _used[at] = size;
        _sandbox.WriteMemory(at, data);
        return at;
    }

    private void Release(uint address) { if (!_used.Remove(address)) throw new XenoSoundDriverException($"Sound memory {address:x8} is not allocated."); }

    private void Stage(ReadOnlySpan<byte> data)
    {
        if (data.Length > StagingEnd - Staging) throw new XenoSoundDriverException("Sample bank larger than the staging area.");
        _sandbox.WriteMemory(Staging, data.ToArray());
    }

    private static void CheckBank(byte[] wds)
    {
        if (wds.Length < 0x30 || !wds.AsSpan(0, 4).SequenceEqual("wds "u8)) throw new XenoSoundDriverException("Not a sample bank (wds).");
    }

    /// <summary>Bank id (wds +0x20).</summary>
    public static int BankId(byte[] wds) { CheckBank(wds); return BinaryPrimitives.ReadUInt16LittleEndian(wds.AsSpan(0x20)); }

    /// <summary>80037fd8: loads a whole bank (header kept by the driver, samples uploaded to SPU RAM).</summary>
    public int LoadBank(byte[] wds) { CheckBank(wds); Stage(wds); return Call(BankLoad, unchecked((int)Staging), 0); }

    /// <summary>
    /// 800380d0 + 8003827c: the streamed bank load the field uses for music banks: the first <paramref name="headerBytes"/>
    /// open the bank, then the samples arrive in <paramref name="chunk"/>-byte sectors.
    /// </summary>
    public int LoadBankStreamed(byte[] wds, int headerBytes = 0x2000, int chunk = 0x800)
    {
        CheckBank(wds);
        if (wds.Length < headerBytes) throw new XenoSoundDriverException("Streamed bank is shorter than its header.");
        Stage(wds.AsSpan(0, headerBytes));
        int handle = Call(BankStreamOpen, unchecked((int)Staging), headerBytes, 0);
        for (int at = headerBytes; at < wds.Length; at += chunk)
        {
            int length = Math.Min(chunk, wds.Length - at);
            Stage(wds.AsSpan(at, length));
            Call(BankStreamWrite, unchecked((int)Staging), length);
        }
        return handle;
    }

    public void FreeBank(int handle) => Call(BankFree, handle);

    /// <summary>80038428: registers a sound-effect set; the set stays in sandbox memory until unregistered.</summary>
    public uint RegisterSoundSet(byte[] seds)
    {
        if (seds.Length < 24 || !seds.AsSpan(0, 4).SequenceEqual("seds"u8)) throw new XenoSoundDriverException("Not a sound-effect set (seds).");
        uint at = Allocate(seds); Call(SetRegister, unchecked((int)at)); return at;
    }
    public void UnregisterSoundSet(uint set) { Call(SetUnregister, unchecked((int)set)); Release(set); }
    /// <summary>8003864c(0, identifier): whether a sound-effect set with this identifier (+0x14) is currently registered.</summary>
    public bool HasSoundSet(int identifier) => Call(SetFind, 0, identifier & 0xffff) != 0;

    /// <summary>80039850: opens a music sequence; returns (handle, memory) — both are released by <see cref="CloseMusic"/>.</summary>
    public (int Handle, uint Memory) OpenMusic(byte[] smds)
    {
        if (smds.Length < 24 || !smds.AsSpan(0, 4).SequenceEqual("smds"u8)) throw new XenoSoundDriverException("Not a music sequence (smds).");
        uint at = Allocate(smds);
        int handle = Call(MusicOpen, unchecked((int)at));
        if (handle == 0) { Release(at); throw new XenoSoundDriverException("The driver could not open the music sequence."); }
        return (handle, at);
    }
    public void StartMusic(int handle, int volume, int ticks) => Call(MusicStart, handle, volume, ticks);
    public void ResumeMusic(int handle, int volume, int ticks) => Call(MusicResume, handle, volume, ticks);
    public void StopMusic(int handle) => Call(MusicStop, handle);
    public void CloseMusic(int handle, uint memory) { Call(MusicClose, handle); Release(memory); }
    public void SetMusicVolume(int handle, int volume, int ticks) => Call(MusicVolume, handle, volume, ticks);
    public void SetMusicTempo(int handle, int semitones, int ticks) => Call(MusicTempo, handle, semitones, ticks);
    public void SetMusicSpeed(int handle, int scale, int ticks) => Call(MusicSpeed, handle, scale, ticks);

    public void PlaySound(int sound, int volume, int pan) => Call(SoundPlay, sound, volume, pan);
    public void PlaySoundOn(int sound, int channel, int volume, int pan) => Call(SoundPlayOn, sound, channel, volume, pan);
    public void PlaySetSound(int sound) => Call(SoundPlaySet, sound);
    public void PlayReservedSound(int sound) => Call(SoundPlayReserved, sound);
    public void PlayFixedSetSound(int sound) => Call(SoundPlayFixed, sound);
    public void StopSound(int sound) => Call(SoundStopSound, sound);
    public void SetSoundLevel(int sound, int value) => Call(SoundLevel, sound, value);
    public void PlayCue(int sound, int channel) => Call(SoundPlayCue, sound, channel);
    public void StopSoundChannel(int channel) => Call(SoundStopChannel, channel);
    public void StopAllSounds() => Call(SoundStopAll);
    /// <summary>8003a094(set): every active channel whose set identifier is the set's (+0x14) stops.</summary>
    public void StopSetSounds(uint set) => Call(SoundStopSet, unchecked((int)set));
    public void SetSoundChannelVolume(int channel, int volume, int ticks) => Call(SoundChannelVolume, channel, volume, ticks);
    public void SetSoundChannelPan(int channel, int pan) => Call(SoundChannelPan, channel, pan);
    public void SetSoundChannelLevel(int channel, int volume) => Call(SoundChannelLevel, channel, volume);
    public void SetSoundVolume(int sound, int volume, int ticks) => Call(SoundVolume, sound, volume, ticks);
    public int SoundChannels(int sound) => Call(SoundActive, sound);
    /// <summary>80037ee4: the pause loops silence every voice and hold the driver (status bit 0x40).</summary>
    public void MuteVoices() => Call(VoicesMute);
    /// <summary>80037e8c: the voices are written again from their channels and the driver runs on.</summary>
    public void UnmuteVoices() => Call(VoicesUnmute);

    /// <summary>80038d18: the SPU's CD-input volume (it scales the XA audio a movie streams) to <paramref name="volume"/>
    /// (0..0x7fff), at once when <paramref name="ticks"/> is 0, else ramped over that many driver ticks.</summary>
    public void SetCdVolume(int volume, int ticks) => Call(CdVolumeRamp, volume, ticks);
    /// <summary>The CD-input volume the driver last handed to the SPU (left; 0..0x7fff).</summary>
    public int CdVolume => (short)(ReadWord(_cdVolumeLeft) & 0xffff);

    /// <summary>Raw driver memory (for state checks).</summary>
    public byte[] ReadMemory(uint address, int length) => _sandbox.ReadMemory(address, length);
    public uint ReadWord(uint address) => (uint)_sandbox.ReadWord(address);

    /// <summary>Runs one 240 Hz driver tick and renders its share of 44.1 kHz stereo (interleaved int16) into <paramref name="output"/>.</summary>
    public int Step(List<short> output)
    {
        Call(Tick);
        int frames = (int)((_tick + 1) * SampleRate / TickRate - _tick * SampleRate / TickRate);
        _tick++;
        byte[] pcm = _sandbox.Render(frames);
        for (int i = 0; i < pcm.Length; i += 2) output.Add(BinaryPrimitives.ReadInt16LittleEndian(pcm.AsSpan(i)));
        return frames;
    }

    /// <summary>Same as <see cref="Step(List{short})"/> but returns the raw little-endian PCM bytes.</summary>
    public byte[] StepBytes()
    {
        Call(Tick);
        int frames = (int)((_tick + 1) * SampleRate / TickRate - _tick * SampleRate / TickRate);
        _tick++;
        return _sandbox.Render(frames);
    }

    public void Dispose() => _sandbox.Dispose();
}
