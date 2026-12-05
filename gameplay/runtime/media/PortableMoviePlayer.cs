// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using Wol.Engine.Audio;
using Wol.Engine.Media;

namespace Xeno.Media;

/// <summary>
/// Backend-free STR movie player (MDEC video + XA ADPCM audio) driving <see cref="IPcmAudioOutput"/>
/// and emitting RGB24 frames via <see cref="FramePresented"/>.
/// </summary>
public sealed class PortableMoviePlayer : IDisposable
{
    private const double ReadAhead = 0.3;
    public ICdVolume? CdVolume { get; set; }
    private readonly IAudioHost? _audioHost;
    private bool _fadeIn, _fadeOut;
    private StrStream? _stream;
    private XenoMovieSubtitles? _subtitles;
    private readonly List<short> _audio = new();
    private int _audioRead;
    private readonly Queue<StrFrame> _frames = new();
    private byte[] _planes = [], _rgb = [], _pcmScratch = [];
    private IPcmAudioOutput? _audioOutput;
    private double _clock;

    public event Action? Finished;
    public event Action<int, int, byte[]>? FramePresented;
    public int CurrentFrame { get; private set; } = -1;
    public bool Playing => _stream != null;
    public int FramesShown { get; private set; }
    public long AudioFramesPushed { get; private set; }
    public string Bus { get; set; } = "Master";
    public float VolumeLinear { get; set; } = 1f;

    public PortableMoviePlayer(IAudioHost? audioHost = null) => _audioHost = audioHost;

    public void Play(byte[] rawSectors, XenoMovieSubtitles? subtitles = null) => Play(new StrStream(rawSectors), subtitles);

    public void Play(StrStream stream, XenoMovieSubtitles? subtitles = null)
    {
        Stop();
        CdVolume?.RampCdVolume(0, 0);
        _fadeIn = _fadeOut = true;
        _stream = stream;
        _subtitles = subtitles;
        _clock = 0;
        FramesShown = 0;
        AudioFramesPushed = 0;
        CurrentFrame = -1;
        _audio.Clear();
        _audioRead = 0;
        Fill();
        if (_stream.AudioRate != 0 && _audioHost != null)
        {
            _audioOutput = _audioHost.CreatePcmOutput(_stream.AudioRate, 1f, Bus);
            StepCdVolume();
            PushAudio();
        }
        Present();
    }

    public void Stop()
    {
        if (_stream != null) CdVolume?.RampCdVolume(0, 0);
        _stream = null;
        _subtitles = null;
        _frames.Clear();
        _audioOutput?.Dispose();
        _audioOutput = null;
    }

    public void Process(double delta)
    {
        if (_stream == null) return;
        _clock += delta;
        Fill();
        PushAudio();
        Present();
        StepCdVolume();
        if (_stream.Finished && _frames.Count == 0 && _clock * StrStream.SectorsPerSecond >= _stream.Length)
        {
            Stop();
            Finished?.Invoke();
        }
    }

    private void StepCdVolume()
    {
        if (_stream == null || CdVolume == null) return;
        if (_fadeIn && CurrentFrame > _stream.FirstFrame) { _fadeIn = false; CdVolume.RampCdVolume(0x7fff, 0x28); }
        if (_fadeOut && CurrentFrame >= _stream.LastFrame - 3) { _fadeOut = false; CdVolume.RampCdVolume(0, 0x28); }
        if (_audioOutput != null)
        {
            float linear = VolumeLinear * Math.Clamp(CdVolume.CdVolume, 0, 0x7fff) / 32767f;
            _audioOutput.SetVolumeDb(linear <= 0.0001f ? -80f : 20f * MathF.Log10(linear));
        }
    }

    private void Fill()
    {
        while (_stream != null && !_stream.Finished && _stream.Position < (_clock + ReadAhead) * StrStream.SectorsPerSecond)
            if (_stream.Next(_audio) is { } frame) _frames.Enqueue(frame);
    }

    private void PushAudio()
    {
        if (_audioOutput == null) return;
        int frames = Math.Min(_audioOutput.FramesAvailable, (_audio.Count - _audioRead) / 2);
        if (frames <= 0) return;
        int bytes = frames * 4;
        if (_pcmScratch.Length < bytes) _pcmScratch = new byte[bytes];
        for (int i = 0; i < frames; i++, _audioRead += 2)
        {
            BinaryPrimitives.WriteInt16LittleEndian(_pcmScratch.AsSpan(i * 4), _audio[_audioRead]);
            BinaryPrimitives.WriteInt16LittleEndian(_pcmScratch.AsSpan(i * 4 + 2), _audio[_audioRead + 1]);
        }
        _audioOutput.PushFrames(_pcmScratch.AsSpan(0, bytes));
        AudioFramesPushed += frames;
        if (_audioRead > 1 << 20) { _audio.RemoveRange(0, _audioRead); _audioRead = 0; }
    }

    private void Present()
    {
        StrFrame? shown = null;
        while (_frames.Count > 0 && (_frames.Peek().Time <= _clock || shown == null && CurrentFrame < 0)) shown = _frames.Dequeue();
        if (shown == null) return;
        int w = shown.Width, h = shown.Height;
        if (_planes.Length != w * h * 3 / 2) { _planes = new byte[w * h * 3 / 2]; _rgb = new byte[w * h * 3]; }
        Mdec.Decode(shown.Bitstream, w, h, _planes.AsSpan(0, w * h), _planes.AsSpan(w * h, w * h / 4), _planes.AsSpan(w * h * 5 / 4, w * h / 4));
        Mdec.ToRgb(_planes.AsSpan(0, w * h), _planes.AsSpan(w * h, w * h / 4), _planes.AsSpan(w * h * 5 / 4, w * h / 4), w, h, _rgb);
        _subtitles?.Composite(shown.Number, w, h, _rgb);
        CurrentFrame = shown.Number;
        FramesShown++;
        FramePresented?.Invoke(w, h, _rgb);
    }

    public MoviePicture CurrentPicture(int w, int h) => new(w, h, _rgb);
    public void Dispose() => Stop();
}

/// <summary>The SPU's CD-input volume, owned by the sound driver: 80038d18 sets it (at once when ticks is 0, else ramped
/// over that many 240 Hz driver ticks); <see cref="CdVolume"/> is the level the driver hands to the SPU (0..0x7fff).</summary>
public interface ICdVolume
{
    void RampCdVolume(int volume, int ticks);
    int CdVolume { get; }
}
