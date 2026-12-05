// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Numerics;
using Wol.Engine.Host;
using Wol.Engine.Imaging;
using Wol.Engine.World;
using Xeno.Battling;
using Xeno.Disc;
using Xeno.Sound;
using Xeno.Ui;

namespace Xeno.Stages;

/// <summary>
/// Backend-free 3D Battling Arena stage driving <see cref="BattlingProgram"/>, <see cref="BattlingContent"/>,
/// <see cref="BattlingTerrain"/>, <see cref="BattlingSession"/>, <see cref="PortableMenuFramePresenter"/>,
/// and <see cref="IPortableFieldPresentation"/> with zero Godot references.
/// </summary>
public sealed class PortableBattlingStage : IDisposable
{
    private readonly IGameHost _host;
    private readonly PortableStageMount _mount;
    private readonly BattlingProgram _program;
    private readonly BattlingContent _content;
    private readonly BattlingTerrain _terrain;
    private readonly PortableMenuFramePresenter _overlayPresenter;
    private readonly Action<bool> _onFinished;
    private double _accum;
    private bool _disposed;

    public PsxVram Vram { get; } = new();
    public BattlingSession Session { get; }
    public IPortableFieldPresentation Presentation => _mount.Field;
    public bool Finished => Session.Finished;

    public PortableBattlingStage(
        IGameHost host,
        XenoDisc disc,
        XenoSound? sound,
        in BattlingRequest request,
        uint seed,
        Action<bool> onFinished)
    {
        _host = host;
        _onFinished = onFinished;
        _program = new BattlingProgram(disc);
        _content = new BattlingContent(_program);
        _terrain = _program.Terrain();

        _mount = host.CreateStageMount("BattlingArena", inSubViewport: false, replaceExisting: false);
        _mount.Field.SetAffineTextures(320, 224);
        _mount.Field.LoadField(new PortableFieldDocument(), new Dictionary<string, RasterImage>());
        PortableFieldStage.ConfigurePs1Stage(_mount.Field, 60f, cameraScriptMode: true);

        _overlayPresenter = new PortableMenuFramePresenter(_mount.EffectsOverlay, "battling_hud", order: 25)
        {
            Vram = Vram,
        };

        Session = new BattlingSession(_program, _content, _terrain, Vram, (_, _) => 0, text: null, sound: null);
        Session.Start(request, seed);
        _mount.Field.AddActor("fighter_0", -1, Vector3.Zero);
        _mount.Field.AddActor("fighter_1", -1, Vector3.Zero);
        PresentFrame();
    }

    private void PresentFrame()
    {
        SyncFighters();
        SyncCamera();
        _overlayPresenter.Present(Session.Overlay.Drawn());
        _mount.Field.AdvancePresentation();
        _mount.Field.CommitPresentationFrame();
    }

    public void Process(double delta, ushort pad1, ushort pad2 = 0)
    {
        if (Finished) return;
        _accum += delta * 60.0;
        while (_accum >= 1.0 - 1e-6 && !Finished)
        {
            _accum -= 1.0;
            StepFrame(pad1, pad2);
        }
    }

    public void StepFrame(ushort pad1, ushort pad2 = 0)
    {
        if (Finished) return;
        Session.Step(pad1, pad2);
        PresentFrame();
        if (Session.Finished)
            _onFinished(true);
    }


    private void SyncFighters()
    {
        if (Session.Match == null) return;
        for (int i = 0; i < 2; i++)
        {
            var f = i == 0 ? Session.Match.First : Session.Match.Second;
            if (f == null) continue;
            var pos = new Vector3(f.Position.X / 64f, -f.Position.Y / 64f, f.Position.Z / 64f);
            _mount.Field.SetActorPosition(i == 0 ? "fighter_0" : "fighter_1", pos);
        }
    }

    private void SyncCamera()
    {
        if (Session.Match == null) return;
        var cam = Session.Match.Camera;
        var eye = new Vector3(cam.Eye.X / 64f, -cam.Eye.Y / 64f, cam.Eye.Z / 64f);
        var target = new Vector3(cam.Reference.X / 64f, -cam.Reference.Y / 64f, cam.Reference.Z / 64f);
        if (Vector3.DistanceSquared(eye, target) > 1e-4f)
            _mount.Field.SetCameraView(eye, target);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _overlayPresenter.Dispose();
        _mount.Dispose();
    }
}
