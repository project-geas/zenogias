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

    /// <summary>Battle event op 27's request (801e77e4: 8004fe44..8004fe47, 80062514; 800d3338 = 1): with it the battle
    /// mode leaves for game mode 6, the movie, which then enters the field mode from the record's resume words.</summary>
    public (int Mode, int Selector, int SkipLock, int LastFrame)? MovieRequest { get; private set; }

    private int _heldPad;
    private int _pressedPad;
    private bool _eventDialogueOpen;
    private byte[]? _battleFaces;
    private EventOverlayVariants? _eventOverlay;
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
        _dialogueWindows.ConfirmFillsText = true;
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

    private BattleEventHost? _eventHost;
    /// <summary>The event's own sound set ([800d3278]+0x818: directory 0x20 file 4, registered by the event start
    /// 801e5588..801e55dc) while the battle runs.</summary>
    private (uint Handle, int Identifier) _eventSet;
    /// <summary>800c4924: the identifier (+14h) of the set the event start stored there (801e5610), kept after the set is
    /// released as retail keeps the pointer; null before any event stored one.</summary>
    private int? _eventSetIdentifier;

    private int EventSetIdentifier(bool resident) => resident ? _sound!.BattleSetIdentifier
        : _eventSet.Handle != 0 ? _eventSet.Identifier : throw new InvalidOperationException("Battle event sound with bank 0 before the event's set was registered (801e55dc).");

    /// <summary>801e5588..801e55dc: the event start loads directory 0x20 file 4 and registers it (80038428).</summary>
    private void RegisterEventSet(byte[] seds)
    {
        if (seds.Length < 0x16 || !seds.AsSpan(0, 4).SequenceEqual("seds"u8)) throw new InvalidOperationException("The battle event's sound set (directory 0x20 file 4) is not a seds set.");
        // 801e5610: the event start also stores the set at 800c4924, where a Gear's sound set 3 is read (800ae288).
        _eventSetIdentifier = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(seds.AsSpan(0x14));
        if (_sound == null) return;
        _eventSet = _sound.RegisterSet(seds);
    }

    /// <summary>801e56e0..801e574c: the set's sounds stop (8003a094) and it is unregistered (8003852c).</summary>
    private void ReleaseEventSet()
    {
        if (_eventSet.Handle == 0 || _sound == null) return;
        _sound.StopSetSounds(_eventSet.Handle); _sound.UnregisterSet(_eventSet.Handle); _eventSet = default;
    }

    /// <summary>Receives the name of each battle event host routine as the event calls it (diagnostics).</summary>
    public static Action<string>? EventTrace;

    private sealed class BattleEventHost(PortableBattleStage stage) : BattleEventHostBase
    {
        protected override void Note(string name) => EventTrace?.Invoke(name);

        public override bool Dialogue(int actor, int message, int portrait, int flags)
        {
            if (!stage._eventDialogueOpen)
            {
                Note($"Dialogue actor={actor} message={message} portrait={portrait} flags={flags}");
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

                // 801e6ce8: width 12 per column + 18h (+40h with a portrait), 13 per line + 14h; x 7fffh centres it
                // (a0h - width / 2), y 7fffh puts it at 10h, or 8ch with flag 4. Perfect Works Build's overlay counts the
                // width in text columns and keeps the line count, which it writes back to the style.
                var (cols, messageLines) = XenoText.WindowCells(stage.Encounter.EventMessages, message);
                bool columnDialogue = (stage._eventOverlay ??= EventOverlayVariants.Read(stage._disc)).ColumnDialogue;
                var measure = style.Measure(cols, messageLines, true, face, columnDialogue);
                if (columnDialogue) stage.Encounter.State.Script!.Dialogue = style with { Height = measure.Lines };
                int boxW = measure.Width, lines = measure.Lines;
                int cellW = Math.Max(1, (boxW - 16) / 4);
                int x = style.X == 32767 ? 160 - boxW / 2 : (int)style.X;
                int y = style.Y == 32767 ? ((shown & 4) != 0 ? 140 : 16) : (int)style.Y;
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
            Note($"GearAction gear={gear} targets={targetMask:x} action={action}");
            if (stage.Playback.Gears is { } gears && (uint)gear < (uint)gears.Controllers.Length && gears.Controllers[gear] != null)
                stage.Playback.StartEventGearAction(gear, targetMask, action, () => stage.Encounter.Event?.GearActionFinished(gear));
            else
                stage.Encounter.Event?.GearActionFinished(gear);
        }

        public override void GearActionRetire() => stage.Playback.RetireEventGearAction();
        public override void GearAnimation(int gear, int targetMask, int animation) =>
            stage.Playback.GearAnimation(gear, targetMask, animation);

        /// <summary>801e7770 writes 8006f94e..8006f954, the save record's resume words +0x231a (field), +0x231c (camera),
        /// +0x231e and +0x2320 (variable 2 of the field mode's start), which game mode 1 after a battle movie enters from.</summary>
        public override void ReturnDestination(int field, int yaw, int entry, int mode)
        {
            var resume = stage._world.Resume;
            resume.Field = field & 0xffff; resume.Camera = yaw & 0xffff; resume.Position = entry & 0xffff; resume.Entry = mode & 0xffff;
        }

        /// <summary>801e77e4: the movie game mode 6 plays when the battle ends; <paramref name="fade"/> is 8004fe47, the
        /// pad lock.</summary>
        public override void Movie(int mode, int file, int fade, int frames) =>
            stage.MovieRequest = (mode, file, fade, frames);

        /// <summary>800b3658 (from 801e78f8): the battle's one scene shake task moves its amplitude to (x, y, z) over ticks * 2
        /// steps; the camera adds its alternating offset (800c354c) to the view.</summary>
        public override void SceneShake(int x, int y, int z, int ticks) => stage.Playback.Camera.Shake(x, y, z, ticks);

        /// <summary>801e9958 / 801e7914 (80032e88 + 801e9978) / 801e9ad4: the event's choreography task on the battle effect
        /// interpreter.</summary>
        public override void Choreography(int handle, int clip) { Note($"Choreography handle={handle} clip={clip}"); stage.Playback.PlayChoreography(handle, clip); }
        public override (int Resource, int Handle) BindChoreography(int participant, int asset) { Note($"BindChoreography participant={participant} asset={asset}"); return stage.Playback.BindChoreography(participant, asset); }
        public override void RemoveChoreography(int handle, int resource) => stage.Playback.RemoveChoreography(handle);

        /// <summary>801e9b2c: 800bc3f8(0) (restore mode 800c367c = 0), 800bc2f0(0) (camera mode 0) and the camera lock 800c37c8 = 1:
        /// the battle camera holds its goals, and framing requests (800bc404) leave it alone.</summary>
        public override void ResetCamera()
        {
            var camera = stage.Playback.Camera;
            camera.RestoreMode = 0; camera.SetMode(0); camera.Locked = true;
        }

        /// <summary>801e7de4: the music's volume moves to <paramref name="volume"/> over <paramref name="ticks"/>.</summary>
        public override void MusicFade(int volume, int ticks) => stage._sound?.FadeMusic(volume, ticks);

        /// <summary>801e7f70 -> 80039f18: a set sound on a free channel; bank 0 is the event's own set ([800d3278]+0x818),
        /// otherwise the resident battle set (8005919c).</summary>
        public override void Sound(bool resident, int sound, int volume, int pan)
        {
            if (stage._sound is { } output) output.PlaySetSound(stage.EventSetIdentifier(resident), sound, volume, pan);
        }

        /// <summary>801e7ff4 -> 8003a2e4: the level of the channels playing the sound.</summary>
        public override void SoundVolume(bool resident, int sound, int volume)
        {
            if (stage._sound is { } output) output.SetSetSoundLevel(stage.EventSetIdentifier(resident), sound, volume);
        }

        /// <summary>801e80f0 on the battle's one combat state and drawing.</summary>
        public override bool Mount() => stage.Encounter.Mount(stage.Playback);

        private void Actor(int participant)
        {
            if ((uint)participant >= BattleState.SlotCount || !stage.Encounter.State[participant].Filled)
                throw new InvalidOperationException($"Battle event: participant {participant} holds no combatant (801e5a98).");
        }

        /// <summary>801e9430: the sprite task plays <paramref name="animation"/> on the battle effect interpreter (800245d8;
        /// negative = ~n from the alternate set) with the end callback 801e93e8 (80021bf8), which clears the participant's
        /// busy byte.</summary>
        public override void SpriteAnimation(int participant, int animation) => Play(participant, animation, -1);

        private void Play(int participant, int animation, int target)
        {
            Actor(participant);
            stage.Playback.StartEventAnimation(participant, animation, target, () => stage.Encounter.Event?.SpriteFinished(participant));
        }

        /// <summary>801e950c: 800245d8 with the sprite task's current animation (+af) again.</summary>
        public override void SpriteAnimationRestart(int participant) => stage.Playback.RestartEventAnimation(participant);

        /// <summary>801e9550: the sprite task's wait (+9e) and frame base (+34) return to 0, +40 bits 2..7 clear.</summary>
        public override void SpritePlaybackReset(int participant) => stage.Playback.ResetEventPlayback(participant);

        /// <summary>801e95e4 (walk: face, animation 2, distance task 800bf7c8 with the arrival 801e95b0) / 801e9694 (jump:
        /// animation 3) on the participant's sprite task; the cycle callback 801e93e8 reports through SpriteFinished.</summary>
        public override void SpriteTravel(int participant, int x, int y, int z, bool turn)
        {
            Actor(participant);
            stage.Playback.StartEventTravel(participant, x, y, z, turn, () => stage.Encounter.Event?.SpriteFinished(participant));
        }

        /// <summary>OP45 each execution: 80085388 and 800c4000[target] = the damage type the attack drawing's f8 reads.</summary>
        public override void PrepareScriptedDamage(int target, int damageType) => stage.Playback.PrepareEventDamage(target, damageType);

        /// <summary>801e9894(attacker, target): the attacker acts on its target (+74); then 801e9430 plays the attack
        /// animation, whose end reports through SpriteFinished.</summary>
        public override void SpriteAttack(int attacker, int target, int animation) => Play(attacker, animation, target);

        /// <summary>801e9700(caster, ability) + 801e9760(caster, target): the scripted cast on the battle playback; both
        /// routines draw frames inside themselves, so the event holds (<see cref="Holding"/>) until the cast's tasks ended.</summary>
        public override void AbilityCast(int caster, int target, int ability)
        {
            Actor(caster);
            stage.Playback.StartEventCast(caster, ability);
        }

        /// <summary>Event ops 42 / 43: 8007ff14(0) and 800800e8(0); the cockpit is the battle HUD's.</summary>
        public override void PartyStatus(bool open) => stage.Encounter.State.EventCockpit = open ? 0 : -1;

        /// <summary>800b838c(set, clip): the voice plays; the routine does not return until the voice ends, drawing whole
        /// battle frames meanwhile (800be790: tasks, camera, view), which the stage runs while <see cref="Holding"/>.</summary>
        public override void Voice(int set, int clip)
        {
            if (stage._sound is not { } output) return;
            output.StartVoice(set, clip); _voice = true;
        }
        private bool _voice;

        /// <summary>A routine that draws frames inside itself (the scripted cast, the voice wait 800b84d4) holds the battle
        /// loop: true while it runs; when the voice ended, its set and bank are released (800b84f4..800b8510).</summary>
        public bool Holding
        {
            get
            {
                if (stage.Playback.EventCastRunning) return true;
                if (!_voice) return false;
                if (stage._sound!.VoicePlaying) return true;
                stage._sound.EndVoice(); _voice = false; return false;
            }
        }

        /// <summary>OP4A -> 8009c0e0(0): party slot 0 enters attack level 4 for 3 command turns (entity +148h = 4, +162h = 3)
        /// and character 0's Gear special-option word gains bit 4000h (System Id).</summary>
        public override void BattleRoutine9c0e0()
        {
            var slot0 = stage.Encounter.State[0];
            slot0.AttackLevel = 4;
            slot0.Mode4Turns = 3;
            stage._world.Roster.Get(0).GearCommandFlags |= 0x4000;
        }
    }
}
