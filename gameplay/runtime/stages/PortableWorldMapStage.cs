// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Numerics;
using Wol.Engine.Host;
using Wol.Engine.Imaging;
using Wol.Engine.World;
using Xeno.Battle;
using Xeno.Combat;
using Xeno.Disc;
using Xeno.Field;
using Xeno.Menu;
using Xeno.Sound;
using Xeno.Ui;

namespace Xeno.Stages;

/// <summary>
/// Backend-free 3D world map stage driving <see cref="WorldMapProgram"/>, <see cref="WorldMapPackage"/>,
/// <see cref="WorldMapScene"/>, <see cref="WorldMapEncounters"/>, <see cref="PortableWorldMapMinimap"/>,
/// <see cref="PortableVramPictures"/>, and <see cref="IPortableFieldPresentation"/> with zero Godot references.
/// </summary>
public sealed class PortableWorldMapStage : IDisposable
{
    private readonly IGameHost _host;
    private readonly PortableStageMount _mount;
    private readonly PortableWorldMapMinimap _minimap;
    private readonly XenoDisc _disc;
    private readonly XenoFont _font;
    private readonly byte[] _nameSection;
    private readonly PsxVram _bannerVram = new();
    private readonly PortableMenuFramePresenter _bannerPresenter;
    private readonly List<MenuPacket> _bannerPackets = new();
    private int _shownLocation = -1;
    private readonly PortableVramPictures _vramPictures;
    private readonly WorldMapProgram _program;
    private readonly WorldMapPackage _package;
    private readonly WorldMapScene _scene;
    private readonly WorldMapEncounters _encounters;
    private readonly XenoWorld _world;
    private readonly XenoSound? _sound;
    private readonly Action<int, int> _onExitToField;
    private readonly Action<byte[], int, int> _onBattle;
    private readonly Action<int>? _onMenu;
    private BattleEffectVm? _playerSpriteVm;
    private BattleEffectTask? _playerSpriteTask;
    private int _playerPose = -1;
    private string? _playerClip;
    private double _accum;
    private int _heldPad;
    private bool _minimapVisible = true;
    private bool _disposed;

    public int Configuration { get; }
    public WorldMapPackage Package => _package;
    public WorldMapScene Scene => _scene;
    public WorldMapEncounters Encounters => _encounters;
    public PsxVram Vram => _scene.Vram;
    public IPortableFieldPresentation Presentation => _mount.Field;
    public bool Paused { get; set; }

    public PortableWorldMapStage(
        IGameHost host,
        XenoDisc disc,
        XenoWorld world,
        XenoSound? sound,
        int configuration,
        Action<int, int> onExitToField,
        Action<byte[], int, int> onBattle,
        Action<int>? onMenu = null)
    {
        _host = host;
        _world = world;
        _sound = sound;
        Configuration = configuration;
        _onExitToField = onExitToField;
        _onBattle = onBattle;
        _onMenu = onMenu;

        _program = WorldMapProgram.Load(disc);
        _package = WorldMapPackage.Load(disc, configuration, _program);
        _scene = WorldMapScene.Load(disc, _package);
        _encounters = new WorldMapEncounters(_package, armed: true);
        _encounters.Enter();

        _mount = host.CreateStageMount($"WorldMap_{configuration}", inSubViewport: false, replaceExisting: false);
        _disc = disc;
        _font = XenoFont.Load(disc);
        _nameSection = _package.Section("names").ToArray();
        FieldWindowPackets.UploadTextPalette(_bannerVram, disc.Executable(), 0, 0x1f0);
        _bannerPresenter = new PortableMenuFramePresenter(_mount.EffectsOverlay, $"wm_banner_{configuration}", order: 25) { Vram = _bannerVram };
        _minimap = new PortableWorldMapMinimap(_mount.EffectsOverlay);
        _mount.Field.SetAffineTextures(320, 224);
        var (wmDoc, wmTextures) = PortableFieldDiscDocument.BuildWorldMap(_scene);
        _mount.Field.LoadField(wmDoc, wmTextures);
        PortableFieldStage.ConfigurePs1Stage(_mount.Field, 30f, cameraScriptMode: true);
        float fovY = 2f * MathF.Atan(112f / Math.Max(1, _program.Projection)) * (180f / MathF.PI);
        _mount.Field.SetCameraPerspective(fovY, 0.5f, 8192f);
        _vramPictures = new PortableVramPictures(_mount.Field, _scene.Pictures);

        int entry = _world.Variables.Read(2, false);
        bool entryValid = false;
        foreach (var e in _package.Entries) { if (e.Id == entry) { entryValid = true; break; } }
        if (!entryValid && _package.Entries.Length > 0) entry = _package.Entries[0].Id;
        var arrival = WorldMapArrivalRoutine.Resolve(_world.WorldMap, _package, entry, 0, battleReturn: false, travelMode: 1);
        _encounters.BeginFoot(_world, arrival);
        _encounters.StartCamera(_encounters.TravelMode, arrival.Heading);
        BindPlayerSprite(disc);
        StartMusic();
        SyncCamera();
        _mount.Field.AdvancePresentation();
        _mount.Field.CommitPresentationFrame();
    }

    private void StartMusic()
    {
        if (_sound == null) return;
        try
        {
            var bank = _disc.File(_program.FileIndex(_disc, Configuration, 4));
            var seq = _disc.File(_program.FileIndex(_disc, Configuration, 5));
            if (seq.Length > 0) _sound.PlayMusic(seq, bank.Length > 0 ? bank : null);
        }
        catch { }
    }

    public void SetVisible(bool visible) => _mount.SetVisible(visible);

    public void ResumeAfterBattle()
    {
        _encounters.Enter();
        _encounters.Leader?.Resume();
        Paused = false;
        SetVisible(true);
        StartMusic();
    }

    public void Process(double delta, int padWord = 0)
    {
        if (_disposed || Paused) return;
        _accum += delta * 30.0;
        while (!_disposed && !Paused && _accum >= 1.0 - 1e-6)
        {
            _accum -= 1.0;
            StepFrame(padWord);
        }
    }

    public void StepFrame(int padWord = 0)
    {
        if (_disposed || Paused) return;
        int pressed = padWord & ~_heldPad;
        _heldPad = padWord;
        int heading = _encounters.Leader?.Heading ?? 0;
        int camYaw = _encounters.Camera?.Yaw ?? 0;
        _encounters.CameraFrame(padWord, heading);
        if (_encounters.Leader != null)
        {
            _encounters.AdvanceFoot(_world, padWord, pressed, camYaw, busy: false);
            UpdatePlayerSprite(_encounters.Leader.Pose, _encounters.Leader.Heading, camYaw);
            if (_encounters.Leader.Confirmed && (uint)_encounters.Leader.Record < (uint)_package.ExitGroups[0].Length)
            {
                var exit = _package.ExitGroups[0][_encounters.Leader.Record];
                _onExitToField(exit.Field, exit.Entry);
                return;
            }
        }
        else if (_encounters.Ship != null || _encounters.Gear != null)
            _encounters.AdvanceControl(_world, padWord, pressed, camYaw, busy: false);
        if ((pressed & 0x0100) != 0)
        {
            _minimapVisible = !_minimapVisible;
            if (!_minimapVisible) _minimap.Clear();
        }
        if ((pressed & 0x0010) != 0 && _onMenu != null)
        {
            Paused = true;
            _onMenu(FieldMenus.MainMenu);
            return;
        }
        if (_encounters.Formation >= 0)
        {
            int formation = _encounters.Formation;
            int region = _encounters.Region;
            int source = _encounters.Source >= 0 ? _encounters.Source : 0x800 + Configuration * 16 + Math.Max(0, region);
            _encounters.Formation = -1;
            byte[] block = region >= 0 ? _package.Section($"region.{region}").ToArray() : Array.Empty<byte>();
            _onBattle(block, source, formation);
            return;
        }
        SyncCamera();
        _vramPictures.Flush();
        _mount.Field.AdvancePresentation();
        _mount.Field.CommitPresentationFrame();
    }

    private void SyncCamera()
    {
        var cam = _encounters.Camera;
        if (cam == null)
        {
            _mount.Field.SetCameraView(new Vector3(0f, 18f, 28f), Vector3.Zero);
            return;
        }
        int lx = _encounters.Leader != null ? _encounters.Leader.X : cam.Target[0];
        int lz = _encounters.Leader != null ? _encounters.Leader.Z : cam.Target[2];
        float tx = (lx / 4096f) / 64f;
        float ty = -(_package.GroundHeight(lx, lz) / 4096f) / 64f;
        float tz = -(lz / 4096f) / 64f;
        float yaw = cam.Yaw * (MathF.PI * 2f / 4096f);
        float dist = cam.Distance > 0 ? (cam.Distance / 4096f) / 64f : 17.5f;
        float pitch = -cam.Pitch * (MathF.Tau / 4096f);
        float horiz = dist * MathF.Cos(pitch);
        float vert = dist * MathF.Sin(pitch);
        var target = new Vector3(tx, ty, tz);
        if (_mount.Field.HasActor("player"))
            _mount.Field.SetActorPosition("player", target + new Vector3(0f, 0.25f, 0f));
        var rec = _program.MapRecords[Configuration];
        float worldW = Math.Max(1f, rec.ChunksX * 2048f);
        float worldD = Math.Max(1f, rec.ChunksZ * 2048f);
        float mx = ((lx / 4096f) / worldW) * 64f;
        float my = ((lz / 4096f) / worldD) * 64f;
        if (_minimapVisible)
            _minimap.Show(_scene.MinimapPicture, new Vector2(248f, 152f), new Vector2(64f, 64f), new Vector2(Math.Clamp(mx, 0f, 64f), Math.Clamp(my, 0f, 64f)));
        SyncLocationBanner();
        var eye = target + new Vector3(-MathF.Sin(yaw) * horiz, vert, -MathF.Cos(yaw) * horiz);
        _mount.Field.SetCameraView(eye, target);
    }

    private void BindPlayerSprite(XenoDisc disc)
    {
        if (!_mount.Field.HasActor("player")) _mount.Field.AddActor("player", -1, Vector3.Zero);
        int leaderId = _world.PartyIdentity(0);
        if (leaderId < 0 || leaderId >= 11) leaderId = 0;
        var bank = new SpriteBank(XenoDisc.Unpack(disc.DirectoryFile(XenoDisc.FileTableDirectory, leaderId + 3)));
        var sprVram = new PsxVram();
        var words = bank.PaletteWords(0);
        if (words.Length > 0) sprVram.Write(0, 0x1e0, words.Length, 1, words);
        var sheet = new SpriteSheet(sprVram, (0x300, 0), null, (0, 0x1e0));
        var built = PortableCharacterBankBuilder.FromSpriteBank(bank, SpriteHost.Field, sheet, 0, $"wm_p{leaderId}", pixelSize: 0.03f);
        if (built.Bank.Frames.Count > 0)
        {
            _mount.Field.SetCharacter("player", built.Bank, built.Images);
            _mount.Field.SetActorVisible("player", true);
            _mount.Field.SetCharacterVisibility("player", true);
            var vm = new BattleEffectVm(new WorldMapSpriteHost(_world))
            {
                OverlayStep = false,
                KernelStepCallerDuration = 0xff,
                FrameSkip = 1,
                PictureSlots = _world.PictureSlots,
            };
            var task = new BattleEffectTask { Name = "wm_player", Primary = bank, Code = bank.Data };
            task.Initialize();
            task.Animations = animation => (bank.Data, bank.AnimationHeader(Math.Max(0, animation)));
            task.AliasTable = bank.AnimationTable + ((bank.U16(bank.AnimationTable) & 0x3f) + 1) * 2;
            task.Set32(0x3c, (task.U32(0x3c) & ~3u) | 1u | 0x40000000u);
            task.Set32(0x40, (task.U32(0x40) & 0xfffe1fffu) | (3u << 8));
            task.Set16(0x2c, 0xc00);
            task.Set16(0x82, 0x2000);
            task.Travel = new byte[BattleEffectTask.TravelSize];
            task.VmWord |= 1u;
            vm.StartAnimation(task, 0);
            int camYaw = _encounters.Camera?.Yaw ?? 0;
            int heading = _encounters.Leader?.Heading ?? 0;
            short rel = (short)((0xc00 - (heading - camYaw)) & 0xfff);
            vm.Direction(task, rel);
            for (int t = 0; t < 4 && task.Frame == 0; t++)
            {
                vm.Frame();
                vm.Tick(task);
            }
            _playerSpriteVm = vm;
            _playerSpriteTask = task;
            _playerPose = 0;
            PresentPlayerSprite();
        }
    }

    private void UpdatePlayerSprite(int pose, int heading, int camYaw)
    {
        if (_playerSpriteVm == null || _playerSpriteTask == null) return;
        int anim = pose != 0 ? 1 : 0;
        if (anim != _playerPose)
        {
            _playerPose = anim;
            _playerSpriteVm.StartAnimation(_playerSpriteTask, anim);
        }
        // Camera-relative heading: 0 = away (north), 0x800 = toward (south), 0x400/0xc00 = right/left.
        short rel = (short)((0xc00 - (heading - camYaw)) & 0xfff);
        _playerSpriteVm.Direction(_playerSpriteTask, rel);
        _playerSpriteVm.Frame();
        _playerSpriteVm.Tick(_playerSpriteTask);
        PresentPlayerSprite();
    }

    private void PresentPlayerSprite()
    {
        if (_playerSpriteTask == null || _playerSpriteTask.Frame == 0 || !_mount.Field.HasActor("player")) return;
        string clip = $"frame.{_playerSpriteTask.Frame}{((_playerSpriteTask.U32(0x3c) & 8) != 0 ? ".m" : "")}";
        if (clip == _playerClip) return;
        _playerClip = clip;
        _mount.Field.SetActorAnimation("player", clip);
    }

    private sealed class WorldMapSpriteHost(XenoWorld world) : BattleEffectHostBase(world.NextRandom);

    private void SyncLocationBanner()
    {
        int nameIndex = _encounters.Leader != null ? _encounters.Leader.ShownName : -1;
        if (nameIndex == _shownLocation) return;
        _shownLocation = nameIndex;
        _bannerPackets.Clear();
        if (nameIndex < 0)
        {
            _bannerPresenter.Present(Array.Empty<MenuPacket>());
            return;
        }
        try
        {
            byte[]? text = BattleInterfaceSource.Entry(_nameSection, nameIndex);
            if (text is not { Length: > 0 }) { _bannerPresenter.Present(Array.Empty<MenuPacket>()); return; }

            const int stripX = 0x380, stripY = 0x100, words = 0x3c, rows = LabelRaster.Rows;
            var strip = new ushort[words * rows];
            int width = LabelRaster.Render(_font, text, _disc, strip, words, 0, words * 4 - 8) & 0xff;
            if (width <= 0) { _bannerPresenter.Present(Array.Empty<MenuPacket>()); return; }
            _bannerVram.Write(stripX, stripY, words, rows, strip);
            _bannerPresenter.Invalidate(stripX, stripY, words, rows);

            int padX = 10, bx = 12, by = 12, bw = Math.Max(64, width + padX * 2), bh = 20;
            // Translucent dark blue PS1 location plaque + crisp white border.
            _bannerPackets.Add(MenuPacket.FlatQuad([(bx, by), (bx + bw, by), (bx, by + bh), (bx + bw, by + bh)], 0x30140a, semi: true));
            _bannerPackets.Add(MenuPacket.FlatQuad([(bx, by), (bx + bw, by), (bx, by + 1), (bx + bw, by + 1)], 0xe0d8c8, semi: false));
            _bannerPackets.Add(MenuPacket.FlatQuad([(bx, by + bh - 1), (bx + bw, by + bh - 1), (bx, by + bh), (bx + bw, by + bh)], 0xe0d8c8, semi: false));
            _bannerPackets.Add(MenuPacket.FlatQuad([(bx, by), (bx + 1, by), (bx, by + bh), (bx + 1, by + bh)], 0xe0d8c8, semi: false));
            _bannerPackets.Add(MenuPacket.FlatQuad([(bx + bw - 1, by), (bx + bw, by), (bx + bw - 1, by + bh), (bx + bw, by + bh)], 0xe0d8c8, semi: false));

            int page = MenuPacket.Page(0, 0, stripX, stripY);
            int tx = bx + padX, ty = by + 4;
            _bannerPackets.Add(MenuPacket.TexturedQuad(
                [(tx, ty), (tx + width, ty), (tx, ty + rows), (tx + width, ty + rows)],
                [(0, 0), (width, 0), (0, rows), (width, rows)],
                BattleHudLabels.EvenClut, page, 0x808080, semi: false, raw: true));
            _bannerPresenter.Present(_bannerPackets);
        }
        catch { _bannerPresenter.Present(Array.Empty<MenuPacket>()); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _bannerPresenter.Dispose();
        _vramPictures.Dispose();
        _minimap.Dispose();
        _mount.Dispose();
    }
}
