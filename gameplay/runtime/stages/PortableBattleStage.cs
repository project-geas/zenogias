// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Numerics;
using Wol.Engine.Display;
using Wol.Engine.Host;
using Wol.Engine.Imaging;
using Wol.Engine.PS1;
using Wol.Engine.World;
using Xeno.Battle;
using Xeno.Combat;
using Xeno.Disc;
using Xeno.Menu;
using Xeno.Sound;
using Xeno.Ui;

namespace Xeno.Stages;

/// <summary>
/// Backend-free 3D battle stage driving <see cref="BattleEncounter"/>, <see cref="BattlePlayback"/>,
/// <see cref="BattleArenaSource"/>, <see cref="BattleHudFrame"/>, <see cref="PortableMenuFramePresenter"/>,
/// <see cref="PortableVramPictures"/>, <see cref="Ps1GteLight"/>, and <see cref="IPortableFieldPresentation"/>
/// with zero Godot references.
/// </summary>
public sealed partial class PortableBattleStage : IDisposable
{
    private readonly IGameHost _host;
    private readonly XenoDisc _disc;
    private readonly PortableStageMount _mount;
    private readonly XenoWorld _world;
    private readonly XenoSound? _sound;
    private readonly BattleArenaData _arena;
    private readonly int _enemySet;
    private readonly PortableVramPictures _vramPictures;
    private readonly BattleHudSource _hudSource;
    private readonly BattleHitTables _hitTables;
    private readonly BattleHudFrame _hud;
    private readonly List<MenuPacket> _hudPackets = new();
    private readonly PortableMenuFramePresenter _hudPresenter;
    private readonly Action<BattleExit> _onFinished;
    private readonly VramWriteTracker _hudWrites = new();
    private int _hudPage = -1;
    private readonly BattleCameraSubject[] _cameraSubjects = new BattleCameraSubject[BattleState.SlotCount];
    private int _framedMask = int.MinValue;
    private double _accum;
    private bool _disposed;
    private readonly bool _battleFlashesDisabled;

    /// <summary>A battle sprite pixel in world units: 1/32 (a PlayStation unit is 1/64, a sprite pixel two of them).</summary>

    public int Formation { get; }
    /// <summary>The request this battle was started with (the starter's field or map, the entry mode, the music owner).</summary>
    public BattleHandoff Request { get; }
    /// <summary>The battle an event queued with OP24 that the main loop starts in place of the field (8001b790..8001b7cc),
    /// once this one has finished.</summary>
    public BattleHandoff? Next { get; private set; }
    private readonly bool _musicContinues;
    public PsxVram Vram { get; } = new();
    public BattleEncounter Encounter { get; }
    public BattlePlayback Playback { get; }
    public IPortableFieldPresentation Presentation => _mount.Field;
    public bool Finished { get; private set; }

    public PortableBattleStage(
        IGameHost host,
        XenoDisc disc,
        XenoWorld world,
        XenoSound? sound,
        in BattleHandoff request,
        Action<BattleExit> onFinished,
        bool musicContinues = false)
    {
        Request = request;
        _musicContinues = musicContinues;
        int field = request.Field, formation = request.Formation;
        byte[] encounters = request.EncounterBlock(disc);
        _host = host;
        _disc = disc;
        _world = world;
        _sound = sound;
        Formation = formation;
        _onFinished = onFinished;
        _mount = host.CreateStageMount($"Battle_{field}_{formation}", inSubViewport: false, replaceExisting: false);

        byte[] row = BattleArenaSource.Formation(encounters, formation);
        _arena = BattleArenaSource.Load(disc, row, Vram);
        Encounter = BattleEncounter.FromDisc(world, disc, field, encounters, formation);
        if (Encounter.EventProgram != null) Encounter.AttachEvent(_eventHost = new BattleEventHost(this));
        _enemySet = new BattleFormation(row).EnemySet;
        Playback = new BattlePlayback(Encounter, disc, _enemySet, _arena.Configuration, world.NextRandom, request.Entry, _arena.ModelParts);
        Playback.EventSet = () => _eventSetIdentifier;
        Playback.VramMove += (x, y, w, h, dx, dy) => Vram.Move(x, y, w, h, dx, dy);
        Playback.Fader += OnBattleFade;
        // The effect interpreter's tremor (cb, 800c1410) starts the one scene shake (800b3658), as the event's does.
        Playback.Tremor = Playback.Camera.Shake;
        // The GTE's DQA / DQB (FLAG bit 15 of the battle's entries): InitGeom's, from the battle module's set-up (8001b894),
        // whichever scene launched the battle.
        Playback.Camera.DepthCue = Xeno.Field.GteDepthCue.Battle;
        // 8001f530 takes pictures from the campaign's rotating slots.
        Playback.Vm.PictureSlots = world.PictureSlots;
        Playback.Interface += OnBattleInterface;
        // A Gear's drawing height (+36), which the battle camera's framing (800bc404) reads: the Gear's height 800aa600.
        Playback.GearHeight = slot => Playback.Gears?.Controllers[slot] is { } gear ? (short)gear.Height() : (short)0;

        var (doc, textures) = PortableFieldDiscDocument.BuildArena(_arena);
        var (gridWidth, gridHeight) = ArenaFireSmoke.TextureGrid(_arena);
        _mount.Field.SetAffineTextures(gridWidth, gridHeight);
        if (!_mount.Field.LoadField(doc, textures))
            throw new InvalidOperationException($"Failed to load portable battle arena for {field}.{formation}.");
        _arenaModelCount = _mount.Field.LoadedModels;
        _mount.Field.SetPixelArtModels(ArenaFireSmoke.PixelArtModels(_arena));
        ArenaFireSmoke.Apply(_mount.Field, _arena);
        PortableFieldStage.ConfigurePs1Stage(_mount.Field, 30f, cameraScriptMode: true, whiteAmbient: false, colourBits: ArenaFireSmoke.ColourBits(_arena));

        _vramPictures = new PortableVramPictures(_mount.Field, _arena.Textures);

        var light = ArenaLight(_arena.Configuration);
        _mount.Field.PrepareDirectionalLight("gte0");
        _mount.Field.SetAmbientLight(Ps1GteLight.ToRgba32(light.LinearAmbient), linearColor: true);
        _mount.Field.SetDirectionalLight("gte0", Ps1GteLight.ToRgba32(light.LinearDirectional), light.DirectionNormalized, linearColor: true);
        _mount.Field.SetVertexLight(new PortableVertexLight(
            light.VertexAmbient,
            [light.VertexDirectionScaled],
            [light.VertexColour],
            Ps1GteColourSteps.Normal,
            Ps1GteColourSteps.Shade,
            Ps1GteColourSteps.Limit));

        InitBattleDialogue(disc, _mount.EffectsOverlay, field, formation);
        InitBattleHudExtras(disc);

        Span<int> partyIds = stackalloc int[3];
        for (int i = 0; i < 3; i++) { int id = world.PartyIdentity(i); partyIds[i] = id is >= 0 and < 11 ? id : -1; }
        _hudSource = BattleHudSource.Load(disc, Vram, partyIds);
        var battleOverlay = new BattleOverlayTables(disc);
        _battleFlashesDisabled = battleOverlay.BattleFlashesDisabled;
        _hitTables = new BattleHitTables(battleOverlay);
        _hud = new BattleHudFrame(_hudSource)
        {
            Labels = _hudSource.Labels(),
            Deathblow = _hudSource.DeathblowDisplay(),
        };
        _hudPresenter = new PortableMenuFramePresenter(_mount.EffectsOverlay, $"battle_hud_{field}_{formation}", order: 25)
        {
            Vram = Vram,
        };
        Vram.Written += _hudWrites.Record;
        Vram.Written += LivePicturesWritten;

        BindCombatantSprites();
        // The battle's sound: the entry sounds of the request's mode (8001bbac, 8005954c), the field's battle piece with the
        // field piece held (800783a0) unless the starter plays its own (the world map) or an OP24 chain keeps the current
        // one (800594f8 clear), then the resident battle set.
        if (_sound != null)
        {
            _sound.BattleEntry((int)request.Entry);
            if (!request.StarterMusic && !musicContinues) _sound.StartBattleMusic(_sound.BattleMusic);
            _sound.EnterBattle();
        }
        WirePlayback(disc);
        if (_eventHost != null) RegisterEventSet(disc.DirectoryFile(BattleEncounter.EventDirectory, 4 - 2));
        // 800711a0: battle start leaves the fader black (subtract white); without an event 800711c8 reveals the scene over
        // 0x14 frames, with one the event's own fader (an opening OP1F) does.
        OnBattleFade(2, 0xff, 0xff, 0xff, 1);
        if (Encounter.EventProgram == null) OnBattleFade(2, 0, 0, 0, 0x14 * 2);
        float battleFovDeg = 2f * MathF.Atan(112f / BattleCamera.ScreenDistance) * (180f / MathF.PI);
        _mount.Field.SetCameraPerspective(battleFovDeg, 0.05f, 2000f);
        StartCamera();
        SyncScene();
        PresentHud();
        PresentBattleDialogue();
        _mount.Field.AdvancePresentation();
        _mount.Field.CommitPresentationFrame();
    }

    /// <summary>
    /// The light the battle gives its lit models (the Gears): the combat interface program reads it from the arena
    /// configuration ([800658c8]) at battle start (801e74d0..801e7570): light 0's direction (+464h, +466h, +468h, 4096 = 1,
    /// SetLightMatrix), its colour (+46ch, +46eh, +470h, SetColorMatrix; 800h = 1) and the back colour (+474h..+476h,
    /// SetBackColor; 80h = 1). The faces are lit by the GTE's normal-colour operations.
    /// </summary>
    private static Ps1GteLight.ConvertedLight ArenaLight(byte[] configuration)
    {
        short S(int at) => System.Buffers.Binary.BinaryPrimitives.ReadInt16LittleEndian(configuration.AsSpan(at));
        int lx = S(0x464), ly = S(0x466), lz = S(0x468);
        int red = (ushort)S(0x46c), green = (ushort)S(0x46e), blue = (ushort)S(0x470);
        byte backRed = configuration[0x474], backGreen = configuration[0x475], backBlue = configuration[0x476];
        return Ps1GteLight.Convert((backRed / 128.0, backGreen / 128.0, backBlue / 128.0), (red / 2048.0, green / 2048.0, blue / 2048.0), new Vector3(lx, ly, lz));
    }

    private void SyncScene()
    {
        SyncEffectModels();
        SyncGears();
        SyncCamera();
        PresentDrawings();
        PresentArena();
    }

    private void OnBattleFade(int mode, int red, int green, int blue, int duration)
    {
        if (_battleFlashesDisabled && mode is 1 or 3) return;
        var (blend, gain, alpha) = PortableFieldStage.ScreenBlend(mode);
        var color = new Rgba32(
            PsxMath.ClipByte(red),
            PsxMath.ClipByte(green),
            PsxMath.ClipByte(blue),
            PsxMath.ClipByte((int)MathF.Round(alpha * 255f)));
        _mount.Field.SetScreenColorEffect(color, Math.Max(1, duration), blend, false, gain, releaseWhenZero: true);
    }

    /// <summary>The battle's one clock (<see cref="BattleFrameClock"/>): the blanks each drawn frame lasts and its update passes.</summary>
    public BattleFrameClock Clock { get; } = new();

    /// <summary>Runs the drawn battle frames due in <paramref name="delta"/> seconds: each lasts the vertical blanks (60 a
    /// second) its clock gave it.</summary>
    public void Process(double delta, int padWord = 0)
    {
        if (_disposed || Finished) return;
        _accum += delta * 60.0;
        while (!_disposed && !Finished && _accum >= FrameVblanks - 1e-6)
        {
            _accum -= FrameVblanks;
            StepFrame(padWord);
        }
    }

    /// <summary>One drawn battle frame (800be790 and the battle loop's work before it): the event slice while the battle
    /// loop calls the event, else battle end or one tick of the rules; the action playback with the clock's update passes
    /// (the effect tasks, Gear programs, fader and shake once per vertical blank, a camera update after each catch-up pass);
    /// the view; the event's OP2B counters once per blank in HUD mode 2; the frame's elapsed blanks end it.</summary>
    public void StepFrame(int padWord = 0)
    {
        if (_disposed || Finished) return;
        _pressedPad = padWord & ~_heldPad;
        _heldPad = padWord;
        // c3 54's screen warp runs a VSync loop of its own inside the opcode: the battle frame waits for it.
        if (Playback.Vm.ScreenWarp != null) { HoldWarpFrame(); return; }
        EndWarp();
        if (StepVictoryResults()) return;
        int passes = Clock.Passes, hudTicks = Clock.HudTicks;
        if (Encounter.Event is { } ev) ev.ClockCountsWaits = true;
        // The scene's presentation clock (screen colour effects: the fader task and the scene shake run in the update list)
        // steps once per vertical blank.
        for (int pass = 1; pass < passes; pass++) _mount.Field.AdvancePresentation();
        // The warp ran inside a task's step (c3 54): the battle frame it stopped goes on with the rest of the effect tasks and
        // the frame's other work, then draws.
        if (Playback.Vm.FrameHeld) Playback.Frame(Clock, CatchUpCamera);
        // A host routine that draws frames inside itself (a scripted cast, the voice wait) holds the loop: tasks, camera, view.
        else if (_eventHost is { Holding: true })
        {
            Playback.Frame(Clock, CatchUpCamera);
        }
        else if (Encounter.AdvanceEvent())
        {
            Playback.Frame(Clock, CatchUpCamera);
        }
        else if (Encounter.State.Cycle.Stage == TurnStage.Finished)
        {
            Playback.Frame(Clock, CatchUpCamera);
            var fin = Encounter.State;
            if (fin.Queue.Requested == fin.Queue.Completed && !fin.Queue.Playback.AwaitingPlayback)
            {
                Clock.End(BattleFrameCost.Elapsed(fin));
                CompleteFinishedBattle(fin);
                return;
            }
        }
        else
        {
            Encounter.SetButtons(padWord);
            Encounter.AdvanceTick(hudTicks);
            Playback.Frame(Clock, CatchUpCamera);
        }
        // A c3 54 in this frame: its loop's first frame is what the screen shows next.
        if (Playback.Vm.ScreenWarp != null) { HoldWarpFrame(); return; }
        SyncScene();
        _vramPictures.Flush();
        PresentHud();
        PresentBattleDialogue();
        if (Encounter.Event is { } counted && Encounter.State.Script is { CameraMode: 2 })
            for (int tick = 0; tick < hudTicks; tick++) counted.Tick();
        _mount.Field.AdvancePresentation();
        _mount.Field.CommitPresentationFrame();
        Clock.End(BattleFrameCost.Elapsed(Encounter.State));
        var st = Encounter.State;
        bool queueDone = st.Queue.Requested == st.Queue.Completed && !st.Queue.Playback.AwaitingPlayback;
        if (st.Cycle.Stage == TurnStage.Finished && queueDone
            && st.Phase is BattlePhase.Victory or BattlePhase.Defeat or BattlePhase.Escaped)
            CompleteFinishedBattle(st);
    }

    private void CompleteFinishedBattle(BattleState state)
    {
        if (state.Phase == BattlePhase.Victory && !state.Rewards.SilentResult)
        {
            BeginVictoryResults();
            return;
        }
        if (state.Phase == BattlePhase.Victory)
        {
            Encounter.PrepareResults();
            Encounter.DeliverResults();
        }
        Encounter.FinalizeResults();
        FinishBattle();
    }

    private void FinishBattle()
    {
        if (Finished) return;
        Finished = true;
        if (_world.Battle != null) _world.EndBattle();
        ReleaseEventSet();
        var exit = Encounter.Exit;
        Next = ChainedBattle.Next(Request, Encounter.State.Script?.Chain, exit);
        if (_sound != null)
        {
            _sound.LeaveBattle();
            // 800790b0: the field's battle ends its piece; a starter that played its own brings it back itself, and a
            // chained battle keeps the piece playing.
            if (!Request.StarterMusic && Next == null) _sound.EndBattleMusic();
        }
        _onFinished(exit);
    }


    /// <summary>The enemies' sprite sets go to the battle's VRAM (800ba984's loader); the combatants' sprites are drawn as
    /// pieces (<see cref="PresentDrawings"/>).</summary>
    private void BindCombatantSprites()
    {
        for (int slot = 3; slot < Playback.Sprites.Length; slot++)
            if (Playback.Sprites[slot] != null) { EnemySpriteRoster.Load(_disc, _enemySet, Vram); return; }
    }

    private void StartCamera()
    {
        var state = Encounter.State;
        int mask = 0;
        for (int slot = 0; slot < BattleState.SlotCount; slot++)
        {
            var actor = state[slot];
            if (actor.Filled && (actor.Status7c & 0xc000) == 0 && !actor.Hidden) mask |= 1 << slot;
        }
        Playback.CameraSubjects(_cameraSubjects);
        Playback.Camera.Frame(mask, _cameraSubjects);
        _framedMask = mask;
    }

    /// <summary>A catch-up pass's camera update (800be8ec): the scene shake's step and 800bbab8.</summary>
    private void CatchUpCamera()
    {
        Playback.Camera.StepShake();
        Playback.CameraSubjects(_cameraSubjects);
        Playback.UpdateCamera();
    }

    private void SyncCamera()
    {
        var state = Encounter.State;
        var cam = Playback.Camera;
        cam.StepShake();
        if (state.Cycle.Stage != TurnStage.Finished && Encounter.PlayerCanAct && state.Controls.CameraMask != _framedMask)
        {
            Playback.CameraSubjects(_cameraSubjects);
            cam.Frame(state.Controls.CameraMask, _cameraSubjects);
            _framedMask = state.Controls.CameraMask;
        }
        Playback.CameraSubjects(_cameraSubjects);
        Playback.UpdateCamera();
        var (sx, sy, sz) = cam.ShakeWorldOffset();
        var shake = new Vector3(sx / 64f, -sy / 64f, sz / 64f);
        var eye = new Vector3(cam.Eye.X / 64f, -cam.Eye.Y / 64f, cam.Eye.Z / 64f) + shake;
        var target = new Vector3(cam.Target.X / 64f, -cam.Target.Y / 64f, cam.Target.Z / 64f) + shake;
        if (Vector3.DistanceSquared(eye, target) > 1e-4f)
            _mount.Field.SetCameraView(eye, target);
        ShowGeomOffset();
    }

    private (int X, int Y) _shownOffset = (-1, -1);

    /// <summary>The engine camera's projection centre: the GTE geometry offset (the draw context's (a0h, a4h), or what an
    /// effect's SetGeomOffset set), y - 112 lines from the 224-line centre, in halves of the view. x stays at 160.</summary>
    private void ShowGeomOffset()
    {
        var cam = Playback.Camera;
        var offset = (cam.GeomOffsetX, cam.GeomOffsetY);
        if (offset == _shownOffset) return;
        if (offset.Item1 != 160) throw new InvalidOperationException($"The battle view draws the GTE offset x {offset.Item1} only at the screen centre (160).");
        _shownOffset = offset;
        if (!_mount.Field.SetCameraLensShift(new Vector2(0f, (offset.Item2 - 112) / 112f)))
            throw new InvalidOperationException("The battle camera's projection centre was refused.");
    }

    private void PresentHud()
    {
        Span<BattleHudMember> members = stackalloc BattleHudMember[3];
        int count = 0;
        for (int i = 0; i < 3; i++)
        {
            int cid = _world.PartyIdentity(i);
            var rec = _world.PartyRecord(i);
            if (cid is < 0 or >= 11 || rec == null)
            {
                members[count++] = default;
                continue;
            }
            var slot = Encounter.State[i];
            bool activeTurn = Encounter.State.Cycle.Slot == i && Encounter.PlayerCanAct;
            bool ringOpen = activeTurn && Encounter.State.Selection.Stage == BattleSelectionStage.Idle;
            members[count++] = new BattleHudMember(
                Filled: true,
                Character: cid,
                Mounted: rec.Mounted,
                Selector: rec.Mounted ? 2 : 1,
                Hp: rec.Mounted ? rec.Gear.Hp : rec.Hp,
                MaxHp: rec.Mounted ? rec.Gear.MaxHp : rec.MaxHp,
                ApStock: rec.ApStock,
                Fuel: rec.Gear.Fuel,
                MaxFuel: rec.Gear.MaxFuel,
                Readiness: slot.Filled ? slot.Readiness : 0,
                SavedReadiness: slot.Filled ? slot.ReadinessSaved : 0,
                // 80075e48..80075e88: the idle gauge's colour row reads the entity's +7ch, +84h and +86h; the rebalanced
                // program also ORs in a mounted entity's Gear +82h (80075e4c -> 8009cc08).
                Status7c: rec.Status7c, Status84: rec.Status84, Status86: rec.Status86,
                GearStatus82: Encounter.State.Program.GaugeReadsGearStatus && rec.Mounted ? rec.Gear.Status82 : 0,
                State: ringOpen ? 1 : 0,
                Commanding: ringOpen);
        }
        _hudWrites.Flush(_hudPresenter);
        var state = Encounter.State;
        BattleCommandArea? area = null;
        int slotTurn = state.Cycle.Slot;
        if ((uint)slotTurn < (uint)count && members[slotTurn].Commanding)
        {
            var actor = state[slotTurn];
            var controls = state.Controls;
            int turnAp = actor.Character.ApPerTurn;
            bool fading = controls.AttackPage && state.RemainingAp != turnAp;
            bool counter = !actor.Mounted && controls.Menu == 5 && _hudPage == 5;
            area = new BattleCommandArea(controls.Menu, Encounter.CommandMapping.ToArray(), actor.CommandTable, fading, state.RemainingAp, turnAp, counter, Ring: true);
            _hudPage = controls.Menu;
        }
        else _hudPage = -1;
        _hud.Command(area);
        int hudMode = state.Script is { CombatActive: false } ? 0 : 1;
        SyncHudSubsystems(state, hudMode);
        if (hudMode != 0) { _hud.Tick(); _hud.Tick(); }
        var ot = _hud.Draw(members[..count], mode: hudMode, hidden: false);
        _hudPackets.Clear();
        _hudPackets.AddRange(ot.Drawn());
        if (state.Displays.ActiveMask != 0 || state.Displays.TotalShown || state.Displays.Copies.Count > 0)
        {
            var camView = Playback.Camera.View();
            BattleHitDrawing.Draw(state.Displays, _hudSource.Glyphs, _hitTables, camView, 160, 112, BattleCamera.ScreenDistance, _hudPackets);
        }
        _hudPresenter.Present(_hudPackets);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_world.Battle != null) _world.EndBattle();
        ReleaseEventSet();
        Vram.Written -= _hudWrites.Record;
        Vram.Written -= LivePicturesWritten;
        _dialogueVram.Written -= _dialogueWrites.Record;
        _dialoguePresenter.Dispose();
        _hudPresenter.Dispose();
        _vramPictures.Dispose();
        _mount.Dispose();
    }
}
