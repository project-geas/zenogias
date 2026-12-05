// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Xeno.Disc;
using Xeno.Field;
using Xeno.Media;

namespace Xeno.Stages;

public sealed partial class PortableFieldStage
{
    private FieldMovieLoop? _movies;
    private PortableFieldMovieScreen? _movieScreen;

    private FieldMovieLoop Movies => _movies ??= new FieldMovieLoop(
        State.ScriptMovie,
        Sound,
        _movieScreen ??= new PortableFieldMovieScreen(this),
        State.Pictures,
        () => FieldVram.UploadStream(Vram, _archive.TextureStream));

    private sealed class PortableFieldMovieScreen(PortableFieldStage stage) : IFieldMovieScreen
    {
        private PortableMoviePlayer? _player;
        private bool _intoVram;
        private int _x0, _y0, _w, _h;

        public void Play(int file, int sector, int firstFrame, int audioChannel, FieldMovie request)
        {
            var stream = new StrStream(stage._disc.Movie(file), sector, firstFrame, audioChannel) { LastFrame = request.LastFrame };
            _intoVram = request.State == 2;
            if (_player == null)
            {
                _player = new PortableMoviePlayer(stage._host.Audio) { CdVolume = stage._sound };
                _player.FramePresented += OnFramePresented;
            }
            if (_intoVram)
            {
                _x0 = request.X0;
                _y0 = request.Y0;
                _w = request.Width;
                _h = request.Height;
            }
            else
            {
                stage._host.SetStageLayout(showVideo: false, show2DScreen: false, showNotice: false, showFrame: true, showField: false, showScenePicture: false);
            }
            _player.Play(stream, _intoVram ? null : XenoMovieSubtitles.TryLoad(stage._disc, file));
        }

        private void OnFramePresented(int width, int height, byte[] rgb)
        {
            if (_player == null) return;
            if (_intoVram)
            {
                int w = Math.Min(width, _w), h = Math.Min(height, _h);
                if (w <= 0 || h <= 0) return;
                var words = new ushort[w * h];
                for (int row = 0; row < h; row++)
                    for (int col = 0; col < w; col++)
                    {
                        int at = (row * width + col) * 3;
                        words[row * w + col] = PsxVram.MdecWord(rgb[at], rgb[at + 1], rgb[at + 2]);
                    }
                stage.Vram.Write(_x0, _y0, w, h, words);
                return;
            }
            stage._host.ShowMovieFrame(_player.CurrentPicture(width, height));
        }

        public int ShownFrame => _player?.CurrentFrame ?? -1;
        public bool Ended => _player is not { Playing: true };

        public void Tick(double delta) => _player?.Process(delta);

        public void Stop()
        {
            if (_player != null)
            {
                _player.FramePresented -= OnFramePresented;
                _player.Stop();
                _player.Dispose();
                _player = null;
            }
            if (!_intoVram)
            {
                stage._host.ClearMoviePicture();
                stage._host.SetStageLayout(showVideo: false, show2DScreen: false, showNotice: false, showFrame: false, showField: true, showScenePicture: false);
            }
        }
    }
}
