// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Xeno.Battle;
using Xeno.Combat;
using Xeno.Disc;
using Xeno.Field;
using Xeno.Ui;

namespace Xeno.Stages;

public sealed partial class PortableBattleStage
{
    private const uint BattleFaceTable = 0x801e9b5c, BattleEventOverlayBase = 0x801e5000;

    public (int Field, int Entry)? ReturnField { get; private set; }
    public int? ReturnMovie { get; private set; }

    private int _heldPad;
    private int _pressedPad;
    private bool _eventDialogueOpen;
    private byte[]? _battleFaces;
    private readonly PsxVram _dialogueVram = new();
    private readonly FieldDialogueWindows _dialogueWindows = new();
    private readonly FieldWindowFrame _dialogueFrame = new();
    private readonly FieldScriptEntity _dialogueOwner = new();
    private readonly VramWriteTracker _dialogueWrites = new();
    private FieldTextSource _textSource = null!;
    private FieldWindowPackets _windowPackets = null!;
    private PortableMenuFramePresenter _dialoguePresenter = null!;
    private byte[] _fieldOverlay = [];
    private string[] _kernelNames = [];

    private void InitBattleDialogue(XenoDisc disc, Wol.Engine.Display.IScreenOverlay overlay, int field, int formation)
    {
        _fieldOverlay = XenoDisc.Unpack(disc.DirectoryFile(FieldVram.OverlayDirectory, FieldVram.OverlayFile));
        _kernelNames = XenoNames.Load(disc);
        _windowPackets = new FieldWindowPackets(_fieldOverlay);
        _dialogueWindows.SpeedOverride = FieldTextWindow.ReadSpeedOverride(disc.Executable());
        var font = XenoFont.Load(disc);
        var systemText = XenoDisc.Unpack(disc.DirectoryFile(1, 5));
        var nameCodes = new XenoNameCodes(ResourceContainer.Split(systemText)[27], font.Lead);
        _textSource = new FieldTextSource(
            font,
            systemText,
            slot => nameCodes.EncodeDialogueName(ResolveBattleCharacterName(slot)),
            _world.PartyIdentity,
            FieldTextSource.ButtonMap(disc.Executable()),
            LabelRaster.Fallback(disc));
        var shared = FieldSharedResources.For(disc);
        FieldVram.UploadShared(_dialogueVram, shared.SharedBundle, shared.Placements);
        FieldWindowPackets.UploadTextPalette(_dialogueVram, disc.Executable());
        _dialoguePresenter = new PortableMenuFramePresenter(overlay, $"battle_dlg_{field}_{formation}", order: 35)
        {
            Vram = _dialogueVram,
        };
        _dialogueVram.Written += _dialogueWrites.Record;
    }

    private string ResolveBattleCharacterName(int slot) => _world.Names.ResolveCharacter(slot, _kernelNames);

    private void PresentBattleDialogue()
    {
        _dialogueFrame.Clear();
        _dialogueWindows.Frame(
            _pressedPad,
            _heldPad,
            _textSource,
            static (_, _) => { },
            8,
            _windowPackets,
            _dialogueFrame);
        foreach (var (x, y, width, height, words) in _dialogueFrame.Uploads)
            _dialogueVram.Write(x, y, width, height, words);

        _dialogueWrites.Flush(_dialoguePresenter);
        _dialoguePresenter.Present(_dialogueFrame.Drawn());
    }

    private sealed class BattleEventHost(PortableBattleStage stage) : BattleEventHostBase
    {
        public override bool Dialogue(int actor, int message, int portrait, int flags)
        {
            if (!stage._eventDialogueOpen)
            {
                var style = stage.Encounter.State.Script!.Dialogue;
                int shown = flags == 0 ? (int)style.Flags : flags;
                bool face = portrait != 0xff && (shown & 2) == 0;
                int side = shown & 1;
                stage._dialogueOwner.Flags12C = 0;
                if (face)
                {
                    stage._battleFaces ??= stage._disc.DirectoryFile(BattleEncounter.EventDirectory, -1);
                    int at = (int)(BattleFaceTable - BattleEventOverlayBase) + portrait * 2 + side;
                    if ((uint)at < (uint)stage._battleFaces.Length)
                    {
                        byte[] faceFile = DialoguePortraitPictures.File(stage._disc, stage._battleFaces[at]);
                        FieldPortraits.Upload(stage._dialogueVram, stage._fieldOverlay, 0, faceFile, faceFile);
                        stage._dialogueOwner.DialoguePortrait = (byte)portrait;
                    }
                    else
                    {
                        stage._dialogueOwner.DialoguePortrait = 0x80;
                    }
                }
                else
                {
                    stage._dialogueOwner.DialoguePortrait = 0x80;
                }

                var (cols, lines) = XenoText.WindowCells(stage.Encounter.EventMessages, message);
                int cellW = Math.Clamp(cols * 2 + (face ? 17 : 0), 16, 70);
                int boxW = cellW * 4 + 16;
                int boxH = lines * 14 + 16;
                int x = (320 - boxW) / 2;
                int y = 224 - boxH - 8;
                int facing = side != 0 ? 0x400 : 0;
                int reqFlags = (face ? 0 : 2) | 1;
                var win = stage._dialogueWindows[0];
                win.State = 1;
                win.Flags = 0;
                win.Age = 0;
                var req = new FieldDialogueRequest(x, y + 8, message, 0, cellW, lines, 0, 0, 3, facing, reqFlags);
                stage._dialogueWindows.Open(
                    req,
                    stage._dialogueOwner,
                    0,
                    () => (160, y),
                    8,
                    [0, 0, 0, 0],
                    stage.Encounter.EventMessages,
                    stage._windowPackets);
                stage._eventDialogueOpen = true;
                return false;
            }
            if (stage._dialogueWindows[0].State > 0)
                return false;
            stage._eventDialogueOpen = false;
            stage.Encounter.State.Script!.Dialogue = BattleEventInterpreter.DialogueDefaults;
            return true;
        }

        public override void Fader(int frames, int mode, int red, int green, int blue)
        {
            if (stage.Playback.Vm.FaderHeld) return;
            stage.OnBattleFade(mode, red, green, blue, Math.Max(1, frames * 2));
        }

        public override void GearAction(int gear, int targetMask, int action)
        {
            if (stage.Playback.Gears is { } gears && (uint)gear < (uint)gears.Controllers.Length && gears.Controllers[gear] != null)
                stage.Playback.StartEventGearAction(gear, targetMask, action, () => stage.Encounter.Event?.GearActionFinished(gear));
            else
                stage.Encounter.Event?.GearActionFinished(gear);
        }

        public override void GearActionRetire() => stage.Playback.RetireEventGearAction();
        public override void GearAnimation(int gear, int targetMask, int animation) =>
            stage.Playback.GearAnimation(gear, targetMask, animation);

        public override void ReturnDestination(int field, int yaw, int entry, int mode) =>
            stage.ReturnField = (field, entry);

        public override void Movie(int mode, int file, int fade, int frames) =>
            stage.ReturnMovie = file;

        public override (int Resource, int Handle) BindChoreography(int participant, int asset) => (0, 0);
        public override void MusicFade(int volume, int ticks) => stage._sound?.FadeMusic(volume, ticks);
        public override bool Mount() => stage.Encounter.Mount(stage.Playback);

        public override void SpriteTravel(int participant, int x, int y, int z, bool turn) =>
            stage.Encounter.Event?.SpriteFinished(participant);

        public override void SpriteAttack(int attacker, int target, int animation) =>
            stage.Encounter.Event?.SpriteFinished(attacker);

        public override void AbilityCast(int caster, int target, int ability) =>
            stage.Encounter.Event?.SpriteFinished(caster);
    }
}
