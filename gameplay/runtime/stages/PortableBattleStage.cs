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
    private readonly Action<BattlePhase> _onFinished;
    private readonly List<(int X, int Y, int W, int H)> _hudWrites = new();
    private bool _hudWritesOverflow;
    private int _hudPage = -1;
    private readonly BattleCameraSubject[] _cameraSubjects = new BattleCameraSubject[BattleState.SlotCount];
    private int _framedMask = int.MinValue;
    private double _accum;
    private bool _disposed;
    private readonly bool _battleFlashesDisabled;

    public int Formation { get; }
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
        int field,
        byte[] encounters,
        int formation,
        Action<BattlePhase> onFinished,
        IScreenOverlay? windowOverlay = null)
    {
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
        if (Encounter.EventProgram != null) Encounter.AttachEvent(new BattleEventHost(this));
        _enemySet = new BattleFormation(row).EnemySet;
        Playback = new BattlePlayback(Encounter, disc, _enemySet, _arena.Configuration, world.NextRandom, BattleEntryMode.Encounter);
        Playback.VramMove += (x, y, w, h, dx, dy) => Vram.Move(x, y, w, h, dx, dy);
        Playback.Fader += OnBattleFade;
        Playback.Interface += OnBattleInterface;
        CollectGearRigs();

        var (doc, textures) = PortableFieldDiscDocument.BuildArena(_arena, _gearRigs);
        _mount.Field.SetAffineTextures(320, 224);
        if (!_mount.Field.LoadField(doc, textures))
            throw new InvalidOperationException($"Failed to load portable battle arena for {field}.{formation}.");
        _mount.Field.PresentationHz = 30f;
        _mount.Field.SetColourDepth(5);
        _mount.Field.PrepareEnvironment();
        _mount.Field.MirrorView = XenoHandedness.MirrorView;
        _mount.Field.CameraScriptMode = true;

        _vramPictures = new PortableVramPictures(_mount.Field, _arena.Textures);

        var light = Ps1GteLight.Convert((0.45, 0.45, 0.45), (0.55, 0.55, 0.55), new Vector3(504, 4033, -504));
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

        InitBattleDialogue(disc, windowOverlay ?? _mount.EffectsOverlay, field, formation);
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
        _hudPresenter = new PortableMenuFramePresenter(windowOverlay ?? _mount.EffectsOverlay, $"battle_hud_{field}_{formation}", order: 25)
        {
            Vram = Vram,
        };
        Vram.Written += OnVramWrittenForHud;

        BindCombatantSprites();
        _sound?.EnterBattle();
        float battleFovDeg = 2f * MathF.Atan(112f / BattleCamera.ScreenDistance) * (180f / MathF.PI);
        _mount.Field.SetCameraPerspective(battleFovDeg, 0.05f, 2000f);
        StartCamera();
        SyncCombatants();
        SyncEffectTasks();
        SyncGears();
        SyncCamera();
        PresentHud();
        PresentBattleDialogue();
        _mount.Field.AdvancePresentation();
        _mount.Field.CommitPresentationFrame();
    }

    private void OnVramWrittenForHud(int x, int y, int width, int height)
    {
        if (_hudWrites.Count < 64) _hudWrites.Add((x, y, width, height));
        else _hudWritesOverflow = true;
    }

    private void OnBattleFade(int mode, int red, int green, int blue, int duration)
    {
        if (_battleFlashesDisabled && mode is 1 or 3) return;
        var (blend, gain, alpha) = mode switch
        {
            0 => (PortableScreenBlend.Mix, 1f, 0.5f),
            1 => (PortableScreenBlend.Add, 1f, 1f),
            2 => (PortableScreenBlend.Subtract, 1f, 1f),
            3 => (PortableScreenBlend.Add, 0.25f, 1f),
            _ => (PortableScreenBlend.Mix, 1f, 1f),
        };
        var color = new Rgba32(
            (byte)Math.Clamp(red, 0, 255),
            (byte)Math.Clamp(green, 0, 255),
            (byte)Math.Clamp(blue, 0, 255),
            (byte)Math.Clamp((int)MathF.Round(alpha * 255f), 0, 255));
        _mount.Field.SetScreenColorEffect(color, Math.Max(1, duration), blend, false, gain, releaseWhenZero: true);
    }

    public void Process(double delta, int padWord = 0)
    {
        if (_disposed || Finished) return;
        _accum += delta * 30.0;
        while (!_disposed && !Finished && _accum >= 1.0 - 1e-6)
        {
            _accum -= 1.0;
            StepFrame(padWord);
        }
    }

    public void StepFrame(int padWord = 0)
    {
        if (_disposed || Finished) return;
        _pressedPad = padWord & ~_heldPad;
        _heldPad = padWord;
        if (StepVictoryResults()) return;
        if (Encounter.AdvanceEvent())
        {
            Playback.Frame();
        }
        else if (Encounter.State.Cycle.Stage == TurnStage.Finished)
        {
            Playback.Frame();
            var fin = Encounter.State;
            if (fin.Queue.Requested == fin.Queue.Completed && !fin.Queue.Playback.AwaitingPlayback)
            {
                if (fin.Phase == BattlePhase.Victory && !fin.Rewards.SilentResult)
                {
                    BeginVictoryResults();
                    return;
                }
                if (fin.Phase == BattlePhase.Victory)
                {
                    Encounter.PrepareResults();
                    Encounter.DeliverResults();
                }
                Encounter.FinalizeResults();
                FinishBattle();
                return;
            }
        }
        else
        {
            Encounter.SetButtons(padWord);
            Encounter.AdvanceTick(1);
            Playback.Frame();
        }
        SyncCombatants();
        SyncEffectTasks();
        SyncGears();
        SyncCamera();
        _vramPictures.Flush();
        PresentHud();
        PresentBattleDialogue();
        _mount.Field.AdvancePresentation();
        _mount.Field.CommitPresentationFrame();
        var st = Encounter.State;
        bool queueDone = st.Queue.Requested == st.Queue.Completed && !st.Queue.Playback.AwaitingPlayback;
        if (st.Cycle.Stage == TurnStage.Finished && queueDone
            && st.Phase is BattlePhase.Victory or BattlePhase.Defeat or BattlePhase.Escaped)
        {
            if (st.Phase == BattlePhase.Victory && !st.Rewards.SilentResult)
            {
                BeginVictoryResults();
                return;
            }
            if (st.Phase == BattlePhase.Victory)
            {
                Encounter.PrepareResults();
                Encounter.DeliverResults();
            }
            Encounter.FinalizeResults();
            FinishBattle();
        }
    }

    private void FinishBattle()
    {
        if (Finished) return;
        Finished = true;
        if (_world.Battle != null) _world.EndBattle();
        _sound?.LeaveBattle();
        _onFinished(Encounter.State.Phase);
    }


    private void BindCombatantSprites()
    {
        bool hasOnFootEnemy = false;
        for (int slot = 3; slot < Playback.Sprites.Length; slot++)
            if (Playback.Sprites[slot] != null) { hasOnFootEnemy = true; break; }
        if (hasOnFootEnemy) EnemySpriteRoster.Load(_disc, _enemySet, Vram);
        for (int slot = 0; slot < Playback.Sprites.Length; slot++)
        {
            var task = Playback.Sprites[slot];
            if (task == null) continue;
            string id = $"slot_{slot}";
            var pos = new Vector3(task.S32(0) / (64f * 65536f), -task.S32(4) / (64f * 65536f), task.S32(8) / (64f * 65536f));
            _mount.Field.AddActor(id, -1, pos);
            if (task.Primary is { } bank)
            {
                var words = bank.PaletteWords(0);
                if (words.Length > 0)
                    Vram.Write(task.SetRecord.Clut.X, task.SetRecord.Clut.Y, words.Length, 1, words);
                var sheet = slot < 3
                    ? new SpriteSheet(Vram, task.SetOrigin, null, task.SetRecord.Clut)
                    : new SpriteSheet(Vram, task.SetOrigin);
                var (charBank, images) = PortableCharacterBankBuilder.FromSpriteBank(bank, SpriteHost.Battle, sheet, 0, $"b{Formation}_s{slot}", pixelSize: 0.032f);
                if (charBank.Frames.Count > 0)
                {
                    _mount.Field.SetCharacter(id, charBank, images);
                    _mount.Field.SetCharacterVisibility(id, true);
                }
            }
        }
    }

    private void SyncCombatants()
    {
        for (int slot = 0; slot < Playback.Sprites.Length; slot++)
        {
            var task = Playback.Sprites[slot];
            if (task == null) continue;
            string id = $"slot_{slot}";
            if (!_mount.Field.HasActor(id)) continue;
            var pos = new Vector3(task.S32(0) / (64f * 65536f), -task.S32(4) / (64f * 65536f), task.S32(8) / (64f * 65536f));
            _mount.Field.SetActorPosition(id, pos);
            bool visible = !task.Released && task.Frame != 0;
            _mount.Field.SetActorVisible(id, visible);
            _mount.Field.SetCharacterVisibility(id, visible);
            if (task.Frame != 0)
                _mount.Field.SetActorAnimation(id, $"frame.{task.Frame}{((task.U32(0x3c) & 8) != 0 ? ".m" : "")}");
        }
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
                State: ringOpen ? 1 : 0,
                Commanding: ringOpen);
        }
        if (_hudWritesOverflow) _hudPresenter.Invalidate();
        else foreach (var (x, y, w, h) in _hudWrites) _hudPresenter.Invalidate(x, y, w, h);
        _hudWrites.Clear();
        _hudWritesOverflow = false;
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
        Vram.Written -= OnVramWrittenForHud;
        _dialogueVram.Written -= OnDialogueVramWritten;
        _dialoguePresenter.Dispose();
        _hudPresenter.Dispose();
        _vramPictures.Dispose();
        _mount.Dispose();
    }
}
