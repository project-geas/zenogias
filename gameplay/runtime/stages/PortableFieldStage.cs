// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using Wol.Engine.Display;
using Wol.Engine.Host;
using Wol.Engine.Imaging;
using Wol.Engine.World;
using Xeno.Battling;
using Xeno.Disc;
using Xeno.Field;
using Xeno.Sound;
using Xeno.Ui;

namespace Xeno.Stages;

/// <summary>
/// Backend-free 3D field stage driving <see cref="FieldInterpreter"/>, <see cref="XenoFieldState"/>,
/// <see cref="PortableVramPictures"/>, <see cref="PortableMenuFramePresenter"/> (for PS1 field dialogue windows),
/// and <see cref="IPortableFieldPresentation"/> with zero Godot references.
/// </summary>
public sealed partial class PortableFieldStage : UnboundFieldHost, IFieldHost, IDisposable
{
    public const int FieldHz = 30;
    public const int VblankHz = 60;

    /// <summary>The vertical blanks one field frame lasts (800b217c's d6 word): 2 + mode blanks, so a field runs at
    /// 30, 20 or 15 frames a second, as the recording runtime paced it (8007554c reads the count at the frame's start
    /// and waits until it reaches s1 + 2 + [800b217c]).</summary>
    public int FrameVblanks => Math.Max(1, 2 + DialogueTransitionMode);

    private readonly IGameHost _host;
    private readonly PortableStageMount _mount;
    private readonly XenoDisc _disc;
    private readonly XenoWorld _world;
    private readonly XenoSound? _sound;
    private readonly PortableVramPictures _vramPictures;
    private readonly PortableScreenPicture _screenPicture;
    private readonly IScreenOverlay _windowOverlay;
    private readonly PortableMenuFramePresenter _windowPresenter;
    private (int Field, int Entry)? _pendingFieldChange;
    private BattleHandoff? _pendingBattle;
    private readonly FieldDialogueWindows _dialogueWindows = new();
    private readonly FieldWindowPackets _windowPackets;
    private readonly FieldWindowFrame _windowFrame = new();
    private readonly FieldSceneData _sceneData;
    private readonly FieldArchive _archive;
    private readonly FieldWalkmesh _walkmesh;
    private readonly FieldTextSource _textSource;
    private readonly BattlingArctangent _arctangent;
    private readonly string[] _kernelNames;
    private readonly byte[] _overlay;
    private readonly bool _invertRunButton;
    private readonly IReadOnlyList<FieldEntrance> _entrances;
    private readonly FieldInterpreter _interpreter;
    private readonly Action<int, int> _onFieldChange;
    private readonly Action<BattleHandoff> _onBattle;
    private readonly Action<int> _onMenu;
    private readonly Action<int> _onWorldMap;
    private readonly Action<BattlingRequest, Action<bool>>? _onBattling;
    private readonly Dictionary<int, string> _actorIds = new();
    private readonly Dictionary<int, FieldActor> _actors = new();
    private readonly Dictionary<int, int> _actorLayers = new();
    private readonly Dictionary<int, int> _tiltAxes = new();
    private readonly IReadOnlyList<ReadOnlyMemory<byte>> _spriteMembers;
    private readonly Dictionary<int, SpriteBank> _spriteBanks = new();
    private readonly Dictionary<int, SpriteBank> _partyBanks = new();
    private readonly Dictionary<(int Member, int ClutX, int ClutY, int Variant), (PortableCharacterBank Bank, Dictionary<string, RasterImage> Images)> _decodedSpriteBanks = new();
    private readonly VramWriteTracker _windowWrites = new();
    private double _vblankAccum;
    private int _vblanks;
    private int _drawBuffer;
    private int _projectionApplied;
    private bool _fieldLoopRunning;
    private bool _disposed;

    public int FieldId => _sceneData.Field;
    public XenoFieldState State { get; }
    public PsxVram Vram => _sceneData.Vram;
    public IPortableFieldPresentation Presentation => _mount.Field;
    public FieldInterpreter Interpreter => _interpreter;
    public bool Paused { get; set; }

    public PortableFieldStage(
        IGameHost host,
        XenoDisc disc,
        XenoWorld world,
        XenoSound? sound,
        int fieldId,
        int entry,
        Action<int, int> onFieldChange,
        Action<BattleHandoff> onBattle,
        Action<int> onMenu,
        Action<int> onWorldMap,
        IScreenOverlay? windowOverlay = null,
        Action<BattlingRequest, Action<bool>>? onBattling = null)
    {
        _host = host;
        _disc = disc;
        _world = world;
        _sound = sound;
        _onFieldChange = onFieldChange;
        _onBattle = onBattle;
        _onMenu = onMenu;
        _onWorldMap = onWorldMap;
        _onBattling = onBattling;

        _mount = host.CreateStageMount($"Field_{fieldId}", inSubViewport: false, replaceExisting: false);
        _screenPicture = new PortableScreenPicture(_mount.EffectsOverlay);

        _sceneData = FieldSceneSource.Load(disc, fieldId, FieldSharedResources.For(disc));
        _archive = _sceneData.Archive;
        _spriteMembers = _archive.SpriteBanks.Length == 0 ? Array.Empty<ReadOnlyMemory<byte>>() : FieldArchive.Members(_archive.SpriteBanks);
        var (doc, textures) = PortableFieldDiscDocument.Build(_sceneData);
        _mount.Field.SetAffineTextures(320, 224);
        if (!_mount.Field.LoadField(doc, textures))
            throw new InvalidOperationException($"Failed to load portable field {fieldId}.");
        ConfigurePs1Stage(_mount.Field, FieldHz, cameraScriptMode: false);

        _vramPictures = new PortableVramPictures(_mount.Field, _sceneData.Textures);
        _walkmesh = new FieldWalkmesh(_archive.Walkmesh);
        base.Walkmesh = _walkmesh;
        _overlay = XenoDisc.Unpack(disc.DirectoryFile(FieldVram.OverlayDirectory, FieldVram.OverlayFile));
        _invertRunButton = !disc.IsJapanese && _overlay.Length >= 0x013138 && BinaryPrimitives.ReadUInt32LittleEndian(_overlay.AsSpan(0x013134)) == 0x14400007u;
        _windowPackets = new FieldWindowPackets(_overlay);
        _entrances = FieldSceneSource.Entrances(_archive.Script);
        _kernelNames = XenoNames.Load(disc);
        _arctangent = BattlingArctangent.FromExecutable(disc.Executable());

        State = new XenoFieldState(fieldId, entry, DiscMenuCatalogs.For(disc));
        State.Control.Field = fieldId;
        State.ControlledEntity = 0;
        State.RandomEncounters = FieldEncounters.ForSection(_archive.Encounters);
        State.Menus.Resume = world.Resume;
        _dialogueWindows.SpeedOverride = FieldTextWindow.ReadSpeedOverride(disc.Executable());
        _dialogueWindows.ConfirmFillsText = true;

        foreach (var obj in _sceneData.Objects)
        {
            string id = obj.Id.ToString(CultureInfo.InvariantCulture);
            _actorIds[obj.Id] = id;
            if ((obj.Flags & 0x20) != 0 && !obj.Sprite && _mount.Field.HasActor(id))
                _mount.Field.SetActorVisible(id, false);
            Positions[obj.Id] = new Fixed3(
                (int)Math.Round(obj.Position[0] * 64.0 * 65536.0),
                (int)Math.Round(-obj.Position[1] * 64.0 * 65536.0),
                (int)Math.Round(obj.Position[2] * 64.0 * 65536.0));
        }

        var font = XenoFont.Load(disc);
        var systemText = XenoDisc.Unpack(disc.DirectoryFile(1, 5));
        var nameCodes = new XenoNameCodes(ResourceContainer.Split(systemText)[27], font.Lead);
        _textSource = new FieldTextSource(
            font,
            systemText,
            slot => nameCodes.EncodeDialogueName(ResolveCharacterName(slot)),
            world.PartyIdentity,
            FieldTextSource.ButtonMap(disc.Executable()),
            LabelRaster.Fallback(disc));
        FieldWindowPackets.UploadTextPalette(Vram, disc.Executable());
        _windowOverlay = windowOverlay ?? host.CreateScreenOverlay($"FieldWindows_{fieldId}", 20);
        _windowPresenter = new PortableMenuFramePresenter(_windowOverlay, $"field_win_{fieldId}", order: 20)
        {
            Vram = Vram,
        };
        Vram.Written += _windowWrites.Record;

        _sound?.EnterField();

        var variables = new FieldVariableBank(new ScriptVariables(0, FieldVariableBank.Split), State.Variables);
        _interpreter = FieldInterpreter.ForArchive(_archive, variables, this);

        world.Variables.Write(2, entry);
        _interpreter.Variables.Load(world.Variables);
        _interpreter.Start();
        _fieldLoopRunning = true;

        if (_sound is { PendingMusic: -1 })
            _sound.RequestMusic(_sound.RequestedMusic);

        _interpreter.RecordFrame();
        SyncActors();
        CameraFrame();
        _mount.Field.AdvancePresentation();
        _mount.Field.CommitPresentationFrame();
    }

    private string ResolveCharacterName(int slot) => _world.Names.ResolveCharacter(slot, _kernelNames);

    public void SetVisible(bool visible)
    {
        _mount.SetVisible(visible);
        if (!visible)
            _windowPresenter.Clear();
    }

    public void ResumeAfterMenu()
    {
        _interpreter.RecordFrame();
        Paused = false;
    }

    /// <summary>The field main loop starts again after a battle that resumes it (80077fc8..80077fe4, 8004f30c set): the
    /// particle pass waits the main loop's start frames (80078d64 .. 8007923c), which the result byte 800594d0 and the
    /// battle's return byte 8005942c (event OP49) choose; the restarted loop's record step publishes the result byte as
    /// variable 0x46.</summary>
    public void RestartAfterBattle(BattleReturnMode returnMode)
    {
        State.Control.Restart();
        int frames = FieldControl.MainLoopStartFrames(_world.ResultByte, (int)returnMode);
        State.Control.ParticlesSuspended = frames != 0;
        State.Control.ParticleResumeFrames = frames > 0 ? frames : -1;
        _sound?.EnterField();
        _interpreter.RecordFrame();
        Paused = false;
        SetVisible(true);
    }

    public void StepVblank(int padWord)
    {
        if (_disposed || Paused) return;
        State.Input.Poll(padWord);
        _vblanks++;
        if (_vblanks % FrameVblanks != 0) return;
        if (_movies is { Running: true })
        {
            switch (_movies.FieldWork)
            {
                case FieldMovieFrame.Scripts:
                    State.Input.BeginFrame();
                    _drawBuffer ^= 1;
                    State.Pictures.BeginFrame();
                    _interpreter.Frame();
                    DialogueFrame();
                    break;
                case FieldMovieFrame.Field:
                    FieldFrame();
                    break;
            }
            State.Input.Pressed = 0;
            _movies.Frame(() => { State.Input.BeginFrame(); return State.Input.FrameRepeat; });
            return;
        }
        if (_screenPicture.Frozen) { _screenPicture.EndTick(State.Pictures, Vram, _mount.Field); return; }
        FieldFrame();
        if (!_disposed && !Paused) Movies.Begin(_drawBuffer);
    }

    public void Process(double delta, int padWord) => Process(delta, padWord, false);

    /// <summary>Not retail, the player's fast-forward: with <paramref name="fastForward"/> and the confirm held while the
    /// player does not control the field (a scripted scene: no control tick last frame, no movie), each vertical blank runs
    /// <see cref="FastForwardRate"/> of the field's.</summary>
    public const int FastForwardRate = 8, SkipRate = 16, SkipLimit = 3600;
    /// <summary>Not retail: the vertical blanks a skipped narration page may still fast-forward (0 none).</summary>
    private int _skipBlanks;

    public void Process(double delta, int padWord, bool fastForward)
    {
        if (_disposed || Paused) return;
        _movieScreen?.Tick(delta);
        _vblankAccum += delta * VblankHz;
        while (!_disposed && !Paused && _vblankAccum >= 1.0 - 1e-6)
        {
            _vblankAccum -= 1.0;
            bool scripted = !State.PlayerControlTick && _movies is not { Running: true };
            if (!fastForward || !scripted || TextRunning(frameless: false)) _skipBlanks = 0;
            int rate = !fastForward || !scripted ? 1 : _skipBlanks > 0 ? SkipRate : (padWord & 0x20) != 0 ? FastForwardRate : 1;
            for (int blank = 0; blank < rate && !_disposed && !Paused; blank++)
            {
                bool narration = TextRunning(frameless: true);
                // While skipping, the confirm is pressed every other field frame: a script that waits for it between pages
                // (the opening's 31 0020 loop) takes it as the player's next press.
                StepVblank(_skipBlanks > 0 ? padWord & ~0x20 | ((_skipBlanks & 4) != 0 ? 0x20 : 0) : padWord);
                // A confirm that ends a frameless page (narration, as the opening's) skips ahead to the next text instead of
                // leaving the screen empty while the script's own waits run out.
                if (fastForward && narration && (padWord & 0x20) != 0 && !TextRunning(frameless: false)) _skipBlanks = SkipLimit;
                if (_skipBlanks > 0 && (--_skipBlanks == 0 || TextRunning(frameless: false) || State.PlayerControlTick)) { _skipBlanks = 0; break; }
            }
        }
    }

    /// <summary>Some window's message runs (+0x10 bit 2); with <paramref name="frameless"/>, a frameless one (bit 1).</summary>
    private bool TextRunning(bool frameless)
    {
        for (int index = 0; index < FieldDialogueWindows.Count; index++)
        {
            ushort flags = _dialogueWindows[index].Text.Flags;
            if ((flags & 4) != 0 && (!frameless || (flags & 2) != 0)) return true;
        }
        return false;
    }

    private void FieldFrame()
    {
        State.Input.BeginFrame();
        _drawBuffer ^= 1;
        State.Pictures.BeginFrame();
        _interpreter.RecordFrame();
        _interpreter.Frame();
        _interpreter.ActorFrame();
        DrawnViewHeading();
        CameraFrame();
        _interpreter.FacingPass();
        DialogueFrame();
        SyncActors();
        SpriteFrame();
        _interpreter.DrawPass();
        ParticleFrame(_drawBuffer);
        RigFrame();
        State.Pictures.Frame(this);
        _vramPictures.Flush();
        _screenPicture.EndTick(State.Pictures, Vram, _mount.Field);
        _interpreter.SoundSources.Frame(_interpreter);
        MenuFrame();
        _world.NextRandom();
        _sound?.FieldFrame();
        State.Control.CountStartFrame();
        State.Screen.Warp.Frame();
        _mount.Field.AdvancePresentation();
        _mount.Field.CommitPresentationFrame();
        State.Control.CountParticleResume();
        State.Input.Pressed = 0;
        if (_pendingBattle is { } battle)
        {
            _pendingBattle = null;
            _interpreter.StoreRecord();
            _onBattle(battle);
            return;
        }
        if (_pendingFieldChange is { } pending)
        {
            _pendingFieldChange = null;
            _interpreter.StoreRecord();
            int nextField = pending.Field & 0x3fff;
            if (nextField == 1024)
                _onWorldMap(1);
            else
                _onFieldChange(pending.Field, pending.Entry);
            return;
        }
        if (State.Control.Ready == 0)
        {
            var resume = State.Menus.Resume;
            int nextField = resume.Field & 0x3fff;
            _world.Variables.Write(2, resume.Position);
            if (nextField == 1024)
                _onWorldMap(resume.Entry);
            else
                _onFieldChange(resume.Field, resume.Position);
            return;
        }
    }

    private void MenuFrame()
    {
        var menus = State.Menus;
        int controlled = ControlledActor;
        uint body = (uint)controlled < (uint)_interpreter.Entities.Length ? _interpreter.Entities[controlled].Flags0 : 0;
        if ((uint)controlled < (uint)_interpreter.Entities.Length &&
            menus.GearButton(ref _world.GearBodyByte, State.Control, (_sound?.PendingMusic ?? 0) != 0, Buttons, PlayerControlTicked, PartyGearGraphics, body, Actor(controlled).Material))
        {
            _interpreter.GearToggle();
        }
        if (menus.Dispatchable(_drawBuffer, body))
        {
            int menuRequest = menus.Request;
            menus.Request = FieldMenus.None;
            menus.Pending = 0;
            _onMenu(menuRequest);
            return;
        }
        menus.Button(State.Input.FrameRepeat, State.MenuDisabled, PlayerControlTicked);
    }

    private void DialogueFrame()
    {
        _windowFrame.Clear();
        _dialogueWindows.Frame(
            State.Input.FramePressed,
            State.Input.FrameRepeat,
            _textSource,
            (owner, choice) => _interpreter.Entities[owner].DialogueChoice = choice,
            TransitionTicks,
            _windowPackets,
            _windowFrame);
        foreach (var (x, y, width, height, words) in _windowFrame.Uploads)
            Vram.Write(x, y, width, height, words);

        _windowWrites.Flush(_windowPresenter);
        _windowPresenter.Present(_windowFrame.Drawn());
    }

    private void CameraFrame()
    {
        var cam = State.Camera;
        cam.ViewHeading = (short)(_arctangent.Atan2(cam.TargetGoal.Z - cam.EyeGoal.Z, cam.TargetGoal.X - cam.EyeGoal.X) - 0x400);
        cam.Frame(this);
        if (State.Screen.Loop == 2)
            for (int layer = 0; layer < FieldScreen.Layers; layer++)
                State.Screen.Frame(layer, hold: State.Screen.Hold == 1);
        State.Control.TurnFrame();
        _mount.Field.CameraScriptMode = true;
        if (cam.Distance > 0 && cam.Distance != _projectionApplied)
        {
            cam.Projection = cam.Distance;
            CameraChanged(CameraChange.Geometry);
        }
        cam.TakeView(State.Control.StartFrames);
        _mount.Field.SetCameraView(ToScene(cam.ViewEye), ToScene(cam.ViewTarget));
        FaceSpritesToView();
    }

    private void SyncActors()
    {
        foreach (var (actor, pos) in Positions)
        {
            if (!_actorIds.TryGetValue(actor, out var id)) continue;
            _mount.Field.SetActorPosition(id, ToScene(pos));
        }
    }

    internal static void ConfigurePs1Stage(IPortableFieldPresentation field, float presentationHz, bool cameraScriptMode, bool whiteAmbient = true, int colourBits = 5)
    {
        field.PresentationHz = presentationHz;
        field.SetColourDepth(colourBits);
        field.PrepareEnvironment();
        field.MirrorView = XenoHandedness.MirrorView;
        if (whiteAmbient) field.SetAmbientLight(new Rgba32(255, 255, 255, 255), linearColor: false);
        if (cameraScriptMode) field.CameraScriptMode = true;
    }

    private static Vector3 ToScene(Fixed3 p) => new(p.X / (64f * 65536f), -p.Y / (64f * 65536f), p.Z / (64f * 65536f));
    private static string Id(int actor) => actor.ToString(CultureInfo.InvariantCulture);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _movieScreen?.Stop();
        Vram.Written -= _windowWrites.Record;
        _windowPresenter.Dispose();
        _vramPictures.Dispose();
        _screenPicture.Dispose();
        _mount.Dispose();
    }
}
