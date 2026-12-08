// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Numerics;
using Wol.Engine.Imaging;
using Wol.Engine.World;
using Xeno.Disc;
using Xeno.Field;

namespace Xeno.Stages;

public sealed partial class PortableFieldStage
{
    public int TransitionTicks { get; private set; } = 8;

    public new bool FirstActorOnly => State.ScriptMovie.State == 1;
    public new FieldMovie Movie => State.ScriptMovie;
    public new bool PartyActorsSuspended { get => State.PartyActorsSuspended; set => State.PartyActorsSuspended = value; }
    public new int PartyPlacing { get => State.PartyMoveInstant; set => State.PartyMoveInstant = value; }
    public new int PartyActor(int slot) => (uint)slot < (uint)State.PartyActors.Length ? State.PartyActors[slot] : 0xff;
    public new void SetPartyActor(int slot, int actor) { if ((uint)slot < (uint)State.PartyActors.Length) State.PartyActors[slot] = actor; }
    public new int PartyCharacter(int slot) => _world.PartyIdentity(slot);
    public new bool PartySlotInGear(int slot) => _world.PartyRecord(slot) is { Mounted: true };
    public new void BoardGear(int slot) { if (_world.PartyRecord(slot) is { } m) m.Mounted = true; }
    public new void LeaveGear(int slot) { if (_world.PartyRecord(slot) is { } m) m.Mounted = false; }
    public new bool PartyGearGraphics { get => State.GearGraphics; set => State.GearGraphics = value; }
    public new int PartyGearMode { get => State.GearGraphicsMode; set => State.GearGraphicsMode = value; }
    public new int CharacterGear(int character) => _world.Roster.TryGet(character, out var ch) && ch.Gear.Id >= 0 ? ch.Gear.Id : 0xff;
    public new void AssignGear(int character, int gear) { if (_world.Roster.TryGet(character, out var ch)) _world.AssignGear(ch, (sbyte)gear); }
    public new void RestoreCharacters(bool ether)
    {
        for (int id = 0; id < 11; id++)
            if (_world.Roster.TryGet(id, out var ch))
            {
                if (ether) ch.Ep = ch.MaxEp;
                else ch.Hp = ch.MaxHp;
            }
    }
    public new void RestoreCharacter(int character)
    {
        if (_world.Roster.TryGet(character, out var ch)) { ch.Hp = ch.MaxHp; ch.Ep = ch.MaxEp; }
    }
    public new void RestoreGears()
    {
        for (int id = 0; id < _world.Gears.Length; id++)
        {
            var g = _world.Gears[id];
            g.Hp = g.MaxHp;
            g.Fuel = g.MaxFuel;
        }
    }
    public new long GearHp(int gear) => (uint)gear < (uint)_world.Gears.Length ? _world.Gears[gear].Hp : 0;
    public new void SetGearHp(int gear, long hp) { if ((uint)gear < (uint)_world.Gears.Length) _world.Gears[gear].Hp = hp; }
    public new int CharacterHp(int character) => _world.Roster.TryGet(character, out var ch) ? (int)ch.Hp : 0;
    public new void SetCharacterHp(int character, int hp) { if (_world.Roster.TryGet(character, out var ch)) ch.Hp = hp; }
    public new int CharacterEp(int character) => _world.Roster.TryGet(character, out var ch) ? (int)ch.Ep : 0;
    public new int CharacterMaxEp(int character) => _world.Roster.TryGet(character, out var ch) ? (int)ch.MaxEp : 0;
    public new void SetCharacterEp(int character, int ep) { if (_world.Roster.TryGet(character, out var ch)) ch.Ep = ep; }
    public new (int Base, int Extra) CharacterWeight(int character) => _world.Roster.TryGet(character, out var ch) ? (ch.WeightBase, ch.WeightExtra) : (0, 0);
    bool IFieldHost.InvertRunButton => _invertRunButton;
    public new void SetCharacterWeightExtra(int character, int extra) { if (_world.Roster.TryGet(character, out var ch)) ch.WeightExtra = extra & 0xff; }
    public new int GearCommandFlags(int character) => _world.Roster.TryGet(character, out var ch) ? ch.GearCommandFlags : 0;
    public new void SetGearCommandFlags(int character, int flags) { if (_world.Roster.TryGet(character, out var ch)) ch.GearCommandFlags = flags & 0xffff; }
    public new int RecruitedBits
    {
        get
        {
            int bits = _world.GuestRecruited ? (1 << 11) : 0;
            for (int id = 0; id < 11; id++)
                if (_world.Roster.TryGet(id, out var ch) && ch.Available) bits |= 1 << id;
            return bits;
        }
        set
        {
            _world.GuestRecruited = (value & (1 << 11)) != 0;
            for (int id = 0; id < 11; id++)
                if (_world.Roster.TryGet(id, out var ch)) ch.Available = (value & (1 << id)) != 0;
        }
    }
    public new int PartyFrameBits { get => (int)_world.PartyFrameMask; set => _world.PartyFrameMask = (uint)(value & 0xffff); }
    public new int PartyLockBits
    {
        get
        {
            int bits = 0;
            for (int id = 0; id < 11; id++)
                if (_world.Roster.TryGet(id, out var ch) && ch.PartyLocked) bits |= 1 << id;
            return bits;
        }
        set
        {
            for (int id = 0; id < 11; id++)
                if (_world.Roster.TryGet(id, out var ch)) ch.PartyLocked = (value & (1 << id)) != 0;
        }
    }
    public new int ItemSlots(int category) => (uint)category < (uint)_world.Inventory.Categories.Length ? _world.Inventory.Categories[category].Length : 0;
    public new (int Item, int Count) ItemSlot(int category, int index)
    {
        if ((uint)category >= (uint)_world.Inventory.Categories.Length) return (0, 0);
        var bank = _world.Inventory.Categories[category];
        if ((uint)index >= (uint)bank.Length) return (0, 0);
        return (bank[index].Item, bank[index].Quantity);
    }
    public new void SetItemSlot(int category, int index, int item, int count)
    {
        if ((uint)category >= (uint)_world.Inventory.Categories.Length) return;
        var bank = _world.Inventory.Categories[category];
        if ((uint)index >= (uint)bank.Length) return;
        bank[index].Item = item;
        bank[index].Quantity = count;
    }
    public new int SavedYggdrasil(int index) => index switch
    {
        0 => _world.WorldMap.YggdrasilX,
        1 => _world.WorldMap.YggdrasilY,
        2 => _world.WorldMap.YggdrasilZ,
        3 => _world.WorldMap.YggdrasilHeading,
        _ => 0,
    };
    public new void SetSavedYggdrasil(int index, int value)
    {
        ushort v = (ushort)(value & 0xffff);
        switch (index)
        {
            case 0: _world.WorldMap.YggdrasilX = v; break;
            case 1: _world.WorldMap.YggdrasilY = v; break;
            case 2: _world.WorldMap.YggdrasilZ = v; break;
            case 3: _world.WorldMap.YggdrasilHeading = v; break;
        }
    }
    public new void OverwriteCharacter(int source, int destination) => _world.OverwriteCharacter(source, destination);
    public new void OverwriteGear(int source, int destination) => _world.OverwriteGear(source, destination);

    public new int Buttons => State.Input.Buttons & State.Input.FrameMask;
    public new int AccumulatedButtons { get => State.Input.Accumulated; set => State.Input.Accumulated = value; }
    public new int PressedButtons => State.Input.FramePressed;
    public new int MoveMask { get => State.Input.MoveMask; set => State.Input.MoveMask = value & 0xffff; }
    public new bool FieldRunning => State.Control.Running != 0;
    public new bool FieldLoopRunning => _fieldLoopRunning;
    public new int CurrentField => FieldId;
    public override FieldControl Control => State.Control;
    public new FieldCamera Camera => State.Camera;
    public new FieldScreen Screen => State.Screen;
    public new FieldPictures Pictures => State.Pictures;
    public new FieldWalkmesh? Walkmesh => _walkmesh;
    public new FieldMenus Menus => State.Menus;
    public new FieldEncounters Encounters => State.RandomEncounters;
    public new FieldDialogueWindows DialogueWindows => _dialogueWindows;
    public new byte[] DialogueBlock => _archive.Dialogue;
    public new byte[] TriggerBlock => _archive.Triggers;
    public new IFieldSound Sound => _sound ?? base.Sound;
    public new ScriptVariables RecordVariables => _world.Variables;
    public new (int Hours, int Minutes, int Seconds) PlayClock => _world.PlayClock();
    public new int ClockMode { get => _world.ClockMode; set => _world.ClockMode = value; }
    public new int ClockTicks { get => _world.ClockTicks; set => _world.ClockTicks = value; }
    public new int ResultByte { get => _world.ResultByte; set => _world.ResultByte = value & 0xff; }
    public new int BattleCounter => _world.BattleCounter;
    public new int Gold { get => (int)_world.Gold; set => _world.Gold = (uint)Math.Max(0, value); }
    public new int TravelFlags { get => _world.WorldMap.Flags; set => _world.WorldMap.Flags = (ushort)value; }
    public new bool AdvancedDeathblows { get => _world.AdvancedDeathblows; set => _world.AdvancedDeathblows = value; }
    public new int ThamesX => _world.WorldMap.ThamesX;
    public new int ThamesZ => _world.WorldMap.ThamesZ;
    public new int DriftX => _world.WorldMap.DriftX;
    public new int DriftZ => _world.WorldMap.DriftZ;
    public new int ControlsReversed { get => State.ControlsReversed; set => State.ControlsReversed = value & 0xff; }
    public new bool PlayerControlTicked { get => State.PlayerControlTick; set => State.PlayerControlTick = value; }
    public new int LaunchEnabled => State.Launch.Enabled;
    public new int LaunchAnimation => State.Launch.Animation;
    public new int LaunchTicks => State.Launch.Ticks;
    public new int LaunchCounter { get => State.Launch.Counter; set => State.Launch.Counter = (short)value; }
    public new int SurfacePushScale { get => State.SurfacePushScale; set => State.SurfacePushScale = value; }
    public new int SurfacePushHeading { get => State.SurfacePushHeading; set => State.SurfacePushHeading = value; }

    public new int ControlledActor
    {
        get => State.ControlledEntity;
        set
        {
            State.ControlledEntity = value;
            string id = Id(value);
            if (_mount.Field.HasActor(id) && _mount.Field.PlayerId != id && _mount.Field.WalkmeshLayerCount > 0)
                _mount.Field.AttachPlayer(id, ActorLayer(value), requireSurface: false);
        }
    }

    public new FieldActor Actor(int actor) =>
        _actors.TryGetValue(actor, out var found) ? found : _actors[actor] = new FieldActor();

    public new int ActorLayer(int actor) => _actorLayers.GetValueOrDefault(actor);
    public new void SetActorLayer(int actor, int layer) => _actorLayers[actor] = layer;
    public new int ActorWalkHeight(int actor) => Actor(actor).WalkHeight;
    public new int WalkLayers => Math.Max(0, _walkmesh.Layers.Length - 1);

    public new int SurfaceAt(int layer, int x, int z, out int height)
    {
        height = 0;
        if ((uint)layer >= (uint)_walkmesh.Layers.Length) return -1;
        return _walkmesh.Layers[layer].Surface(x, z, out height);
    }

    public new void SetSurfaceMaterial(int material, int part, int value)
    {
        if ((uint)material < (uint)_walkmesh.Materials.Length)
            _walkmesh.Materials[material] = MaterialWord(_walkmesh.Materials[material], part, value);
    }

    private bool TrySurfaceMaterialIndex(int actor, out int material)
    {
        int layer = ActorLayer(actor);
        if ((uint)layer < (uint)_walkmesh.Layers.Length - 1)
        {
            int tri = Actor(actor).Triangles[layer & 3];
            var tris = _walkmesh.Layers[layer].Triangles;
            if ((uint)tri < (uint)tris.Length)
            {
                material = tris[tri].Material;
                return true;
            }
        }
        material = 0;
        return false;
    }

    public new int SurfaceMaterial(int actor) =>
        TrySurfaceMaterialIndex(actor, out int mat) && (uint)mat < (uint)_walkmesh.Materials.Length
            ? unchecked((int)_walkmesh.Materials[mat])
            : Actor(actor).Material;

    public new int SurfaceMaterialIndex(int actor) => TrySurfaceMaterialIndex(actor, out int mat) ? mat : 0;
    public new int Ratan2(int a, int b) => _arctangent.Atan2(a, b);

    public new int OverlayHalf(int address)
    {
        long offset = (uint)address - FieldVram.OverlayBase;
        if (offset < 0 || offset + 2 > _overlay.Length) return 0;
        return BinaryPrimitives.ReadUInt16LittleEndian(_overlay.AsSpan((int)offset));
    }

    public new void PlaceActor(int actor, int x, int z)
    {
        int layer = ActorLayer(actor);
        int height = 0;
        if ((uint)layer < (uint)_walkmesh.Layers.Length - 1 && _walkmesh.Layers[layer].Surface(x, z, out int found) >= 0)
            height = found;
        MoveActorTo(actor, new Fixed3(x << 16, height << 16, z << 16));
        Actor(actor).Located = null;
        _interpreter.LocateSurface(actor);
    }

    public new void SetActorHeight(int actor, int y)
    {
        if (Positions.TryGetValue(actor, out var pos))
            Positions[actor] = new Fixed3(pos.X, y << 16, pos.Z);
        string id = Id(actor);
        if (_mount.Field.HasActor(id))
        {
            var at = _mount.Field.ActorPosition(id);
            _mount.Field.SetActorPosition(id, new Vector3(at.X, -y / 64f, at.Z));
        }
    }

    public new void MoveActorTo(int actor, Fixed3 position)
    {
        Positions[actor] = position;
        string id = Id(actor);
        if (_mount.Field.HasActor(id))
            _mount.Field.SetActorPosition(id, ToScene(position));
    }

    public new void ActorVisible(int actor, bool visible)
    {
        base.ActorVisible(actor, visible);
        string id = Id(actor);
        if (_mount.Field.HasActor(id))
            _mount.Field.SetActorVisible(id, visible);
            _mount.Field.SetCharacterVisibility(id, visible);
    }

    public new void ActorChanged(int actor, ActorChange change)
    {
        string id = Id(actor);
        if (!_mount.Field.HasActor(id)) return;
        var w = Actor(actor);
        switch (change)
        {
            case ActorChange.Animation:
                if (!AnimateSprite(actor))
                    _mount.Field.SetActorAnimation(id, "animation." + ((short)w.Animation).ToString(System.Globalization.CultureInfo.InvariantCulture));
                break;
            case ActorChange.Scale:
                static float Factor(short s) => s == 0 ? 1e-4f : s / 4096f;
                _mount.Field.SetActorScale(id, new Vector3(Factor(w.ScaleX), Factor(w.ScaleY), Factor(w.ScaleZ)));
                break;
            case ActorChange.Rotation:
            {
                const float toRad = MathF.Tau / 4096f;
                float rx = -(short)w.RotationX * toRad;
                float ry = (short)w.RotationY * toRad;
                float rz = -(short)w.RotationZ * toRad;
                var rot = Matrix4x4.CreateRotationZ(rz) * Matrix4x4.CreateRotationX(rx) * Matrix4x4.CreateRotationY(ry);
                if (_tiltAxes.TryGetValue(actor, out int axis) && axis != 0)
                {
                    float angle = (short)w.Tilt * toRad;
                    var turn = axis switch
                    {
                        1 => Matrix4x4.CreateRotationX(-angle),
                        2 => Matrix4x4.CreateRotationY(angle),
                        _ => Matrix4x4.CreateRotationZ(-angle),
                    };
                    rot = turn * rot;
                }
                _mount.Field.SetActorBasisTransform(id, _mount.Field.ActorPosition(id), rot);
                break;
            }
        }
    }

    public new void ActorTilt(int actor, int axis, int angle)
    {
        Actor(actor).Tilt = (ushort)angle;
        _tiltAxes[actor] = axis;
        ActorChanged(actor, ActorChange.Rotation);
    }

    public new void SetLaunch(int enabled, int animation, int ticks)
    {
        State.Launch.Enabled = (short)enabled;
        State.Launch.Animation = (ushort)animation;
        State.Launch.Ticks = (ushort)ticks;
    }

    public new void OpenDialogueWindow(in FieldDialogueRequest request)
    {
        var owner = _interpreter.Entities[request.Owner];
        var numbers = new int[4];
        for (int i = 0; i < 4; i++) numbers[i] = _interpreter.Get(0x16 + 2 * i);
        int anchor = request.Anchor;
        _dialogueWindows.Open(
            request,
            owner,
            _interpreter.Entities[anchor].Flags4,
            () => ActorScreenPoint(anchor, -0x40),
            TransitionTicks,
            numbers,
            DialogueBlock,
            _windowPackets);
    }

    public new (int X, int Y) ActorScreenPoint(int actor, int yOffset)
    {
        if (!Positions.TryGetValue(actor, out var p)) return (160, 112);
        var cam = State.Camera;
        int h = cam.Projection > 0 ? cam.Projection : (cam.Distance > 0 ? cam.Distance : 0x1a0);
        var view = cam.ViewMatrix(cam.ViewEye, cam.ViewTarget);
        var model = FieldProjection.ActorMatrix(Actor(actor), p);
        return FieldProjection.ActorPoint(view, model, yOffset, h);
    }

    /// <summary>800b217c: the field's frame-rate word (d6), 0 at field init. It paces the field loop: a field frame
    /// lasts 2 + mode vertical blanks (30, 20 or 15 field frames a second).</summary>
    public int DialogueTransitionMode { get; private set; }

    public new void DialogueTransition(int mode, int ticks)
    {
        DialogueTransitionMode = mode;
        if (ticks >= 0) TransitionTicks = ticks;
    }

    public new void UploadPortrait(int slot, int portrait, int file, int second)
    {
        FieldPortraits.Upload(Vram, _overlay, slot, DialoguePortraitPictures.File(_disc, file), DialoguePortraitPictures.File(_disc, second));
    }

    public new void CameraChanged(CameraChange change)
    {
        if (change == CameraChange.Geometry && State.Camera.Projection > 0)
        {
            _projectionApplied = State.Camera.Projection;
            float vFovDeg = 2f * MathF.Atan(112f / State.Camera.Projection) * (180f / MathF.PI);
            _mount.Field.SetCameraPerspective(Math.Clamp(vFovDeg, 5f, 120f), 0.1f, 4096f);
        }
    }

    public new void ScreenChanged(int layer)
    {
        var effect = State.Screen.Effects[layer];
        if (layer == 0)
        {
            if (effect.Active == 0)
            {
                _mount.Field.FadeScreen(fadeIn: true, 1);
            }
            else if ((short)effect.Ticks > 0)
            {
                float level = effect.Red / 65280f;
                float end = effect.RedStep < 0 ? 0f : 1f;
                _mount.Field.SetScreenFade(ScreenFadeMode.Mix, level, (end - level) / effect.Ticks);
            }
            else
            {
                _mount.Field.FadeScreen(fadeIn: effect.Red == 0, 1);
            }
            return;
        }
        float Channel(int value, int step) => Math.Clamp((value + (long)step * effect.Ticks) / 65280f, 0f, 1f);
        var (blend, gain, alpha) = ScreenBlend(effect.Mode);
        var color = new Rgba32(
            PsxMath.ClipByte((int)MathF.Round(Channel(effect.Red, effect.RedStep) * 255f)),
            PsxMath.ClipByte((int)MathF.Round(Channel(effect.Green, effect.GreenStep) * 255f)),
            PsxMath.ClipByte((int)MathF.Round(Channel(effect.Blue, effect.BlueStep) * 255f)),
            PsxMath.ClipByte((int)MathF.Round(alpha * 255f)));
        _mount.Field.SetScreenColorEffect(color, Math.Max(1, (int)effect.Ticks), blend, false, gain, releaseWhenZero: true);
    }

    internal static (PortableScreenBlend Blend, float Gain, float Alpha) ScreenBlend(int mode) => mode switch
    {
        0 => (PortableScreenBlend.Mix, 1f, 0.5f),
        1 => (PortableScreenBlend.Add, 1f, 1f),
        2 => (PortableScreenBlend.Subtract, 1f, 1f),
        3 => (PortableScreenBlend.Add, 0.25f, 1f),
        _ => (PortableScreenBlend.Mix, 1f, 1f),
    };

    public new void FieldChangeRequested()
    {
        base.FieldChangeRequested();
        _pendingFieldChange = (Control.Field, _interpreter.Get(2));
    }

    public new void RequestBattle(int formation, FieldBattleReturn? destination)
    {
        base.RequestBattle(formation, destination);
        // 71 / fe 84: the scripted entry mode (800b2356) becomes the selected one (8005954c); fe 84 with a destination
        // returns to that field, otherwise this field resumes.
        _pendingBattle = new BattleHandoff(FieldId, formation, destination == null,
            destination is { } leave ? new FieldDestination(leave.Field, leave.Entry) : null, BattleEntryRegisters.Mode(EntryModes.Scripted));
    }

    public new void StartEncounter(int formation)
    {
        base.StartEncounter(formation);
        // 80079288: the random-encounter entry mode (800b2355) and the field resumes beneath the battle.
        _pendingBattle = new BattleHandoff(FieldId, formation, true, null, BattleEntryRegisters.Mode(EntryModes.Encounter));
    }

    public new void MoveImage(int x, int y, int width, int height, int dx, int dy)
    {
        base.MoveImage(x, y, width, height, dx, dy);
        Vram.Move(x, y, width, height, dx, dy);
    }

    public new void ClearImage(int x, int y, int width, int height, int red, int green, int blue)
    {
        base.ClearImage(x, y, width, height, red, green, blue);
        Vram.Fill(x, y, width, height, red, green, blue);
    }

    public new ushort[] StoreImage(int x, int y, int width, int height)
    {
        base.StoreImage(x, y, width, height);
        return Vram.Read(x, y, width, height);
    }

    public new void LoadImage(int x, int y, int width, int height, ushort[] words)
    {
        base.LoadImage(x, y, width, height, words);
        Vram.Write(x, y, width, height, words);
    }

    public new void ActorSprite(int actor, in FieldSpriteSetup setup)
    {
        base.ActorSprite(actor, setup);
        string id = Id(actor);
        if (!_mount.Field.HasActor(id)) return;
        var placement = FieldSpritePlacement.For(_archive, setup);
        int member = placement.Member;
        if ((uint)member >= (uint)_spriteMembers.Count) return;
        if (!_spriteBanks.TryGetValue(member, out var bank))
            _spriteBanks[member] = bank = new SpriteBank(_spriteMembers[member].ToArray());
        BindActorSprite(actor, id, setup, placement, bank, member, $"f{FieldId}_m{member}_v{placement.Variant}");
    }

    public new void PartyMemberSprite(int actor, int character, int slot, int clutBank = 1)
    {
        base.PartyMemberSprite(actor, character, slot, clutBank);
        string id = Id(actor);
        if (!_mount.Field.HasActor(id)) return;
        var setup = new FieldSpriteSetup(slot, slot, clutBank, 0, slot, 1);
        var placement = FieldSpritePlacement.For(_archive, setup);
        int drawing = PartyDrawing(slot, character);
        BindActorSprite(actor, id, setup, placement, PartyBank(drawing), 10000 + drawing, $"party_d{drawing}_s{slot}");
    }

    /// <summary>The drawing party buffer <paramref name="slot"/> holds (8006fabc), else the one 8001b044 reads for
    /// <paramref name="character"/>: its Gear's (+10h) in a Gear field, its own otherwise.</summary>
    private int PartyDrawing(int slot, int character)
    {
        int drawing = (uint)slot < (uint)State.PartyDrawings.Length ? State.PartyDrawings[slot] : 0xff;
        if (drawing != 0xff) return drawing;
        return (Control.Field & 0xc000) != 0
            ? (CharacterGear(character) is var gear && gear == 0xff ? 0 : gear) + 0x10
            : character;
    }

    private SpriteBank PartyBank(int drawing)
    {
        if (!_partyBanks.TryGetValue(drawing, out var bank))
            _partyBanks[drawing] = bank = new SpriteBank(XenoDisc.Unpack(ReadFieldFile(drawing + 5)));
        return bank;
    }

    /// <summary>Party buffer <paramref name="slot"/>'s bytes (8005a414[slot]), null for an empty slot.</summary>
    private byte[]? PartyBuffer(int slot)
    {
        int character = _world.PartyIdentity(slot);
        if (State.PartyDrawings[slot] == 0xff && character == XenoWorld.EmptyPartySlot) return null;
        return PartyBank(PartyDrawing(slot, character)).Data;
    }
    private int SoundBankLength => _soundBankLength ??= ReadFieldFile(FieldPartyBufferAlias.SoundBankFile).Length;
    private int? _soundBankLength;

    // The alias layout is established for US executables only.
    public override bool ReadOutsideVariables(int offset, bool unsigned, out int value)
    {
        value = 0;
        return !_disc.IsJapanese && FieldPartyBufferAlias.Read(offset, unsigned, SoundBankLength, PartyBuffer, out value);
    }

    /// <summary>The store reaches the buffer's bytes; a drawing already decoded keeps its frames until it is read again.</summary>
    public override bool WriteOutsideVariables(int offset, int value) =>
        !_disc.IsJapanese && FieldPartyBufferAlias.Write(offset, value, SoundBankLength, PartyBuffer);

    private void BindActorSprite(int actor, string id, in FieldSpriteSetup setup, FieldSpritePlacement placement, SpriteBank bank, int cacheKey, string bankName)
    {
        placement.UploadPalettes(bank, Vram);
        var key = (cacheKey, placement.Clut.X, placement.Clut.Y, placement.Variant);
        if (!_decodedSpriteBanks.TryGetValue(key, out var built))
        {
            built = Xeno.Ui.PortableCharacterBankBuilder.FromSpriteBank(
                bank,
                SpriteHost.Field,
                placement.Sheet(Vram),
                placement.Variant,
                bankName,
                SpritePixelSize);
            _decodedSpriteBanks[key] = built;
        }
        if (built.Bank.Frames.Count > 0)
        {
            _mount.Field.SetCharacter(id, built.Bank, built.Images);
            _mount.Field.SetCharacterVisibility(id, true);
        }
        SetUpSpriteTask(actor, setup, bank, placement);
    }

    public new void ReadPartyDrawing(int slot, int drawing)
    {
        if ((uint)slot < (uint)State.PartyDrawings.Length) State.PartyDrawings[slot] = drawing;
    }

    public new void JoinParty(int slot, int character) => _world.JoinParty(character);
    public new void LeaveParty(int slot) => _world.LeaveParty(_world.PartyIdentity(slot));

    public new void RecreateActor(int actor)
    {
        SetActorLayer(actor, 0);
        if (actor >= 0 && actor < _sceneData.Objects.Count)
        {
            var at = _sceneData.Objects[actor].Position;
            PlaceActor(actor, (int)Math.Round(at[0] * 64), (int)Math.Round(at[2] * 64));
        }
    }

    public new void PlaceAtActor(int actor, int leader)
    {
        if (!Positions.TryGetValue(leader, out var pos)) return;
        SetActorLayer(actor, ActorLayer(leader));
        Positions[actor] = pos;
        string id = Id(actor);
        if (_mount.Field.HasActor(id)) _mount.Field.SetActorPosition(id, ToScene(pos));
    }

    public new (int Camera, int Facing)? PlaceAtEntry(int actor, int entry)
    {
        if ((uint)entry >= (uint)_entrances.Count) return null;
        var row = _entrances[entry];
        SetActorLayer(actor, row.Layer);
        PlaceActor(actor, row.X, row.Z);
        return (row.Camera, row.Facing);
    }

    public new int SpriteSignal(int actor) => _spriteTasks.TryGetValue(actor, out var task) ? task.Signal : 0;
    public new void ClearSpriteSignal(int actor) { if (_spriteTasks.TryGetValue(actor, out var task)) task.Signal = 0; }
    public new int? TravelSignal(int actor) => _spriteTasks.TryGetValue(actor, out var task) ? task.Signal : null;
    public new void ResetPad() => State.Input.ResetQueue();

    public new void SpriteBlend(int actor, int mode)
    {
        base.SpriteBlend(actor, mode);
        string id = Id(actor);
        if (!_mount.Field.HasActor(id)) return;
        string blend = mode switch { 1 => "add", 2 => "subtract", _ => "mix" };
        _mount.Field.ApplySpriteStyle(id, new PortableSpriteStyle(Blend: blend));
    }

    public new int DirectoryWord(int index) => _disc.Directories[index] & 0xffff;
    public new byte[] ReadFieldFile(int number) => _disc.DirectoryFile(XenoDisc.FileTableDirectory, number - 2);

    public new void UploadTim(byte[] file, int x, int y, int clutX, int clutY, int clutWidth, int clutHeight)
    {
        var tim = PsxTim.Read(file);
        (int, int)? clutAt = clutY == -1 ? null : (clutX, clutY);
        (int, int)? clutSize = tim.Clut is { } clut && (clutWidth != 0 || clutHeight != 0)
            ? (clutWidth != 0 ? clutWidth : clut.Width, clutHeight != 0 ? clutHeight : clut.Height)
            : null;
        Vram.Upload(tim, (x, y), clutAt, clutSize);
    }

    public new void BackgroundPictureChanged(FieldBackgroundChange change)
    {
        base.BackgroundPictureChanged(change);
        var p = State.Pictures;
        switch (change)
        {
            case FieldBackgroundChange.Panorama:
            {
                if (p.PanoramaHeight == 0) return;
                int x = p.PanoramaX, y = p.PanoramaY, texels = p.PanoramaWidth, height = p.PanoramaHeight, depth = p.PanoramaDepth, clut = p.PanoramaPalette << 6;
                var img = Vram.DecodeSpan(x, y, texels, height, depth, clut);
                _mount.Field.SetBackgroundPanoramaPicture(
                    PortableFieldDiscDocument.PanoramaLayer,
                    PortableFieldDiscDocument.ToRaster(img),
                    new Vector2(texels, height));
                _mount.Field.SetBackgroundPanorama(PortableFieldDiscDocument.PanoramaLayer, (short)p.PanoramaTurns);
                break;
            }
            case FieldBackgroundChange.Anchor:
                _mount.Field.SetBackgroundAnchor(p.Anchor98 / 64f, -p.Anchor94 / 64f);
                break;
            default:
            {
                Vector3 Band(int at) => new(p.Gradient[at] / 255f, p.Gradient[at + 1] / 255f, p.Gradient[at + 2] / 255f);
                _mount.Field.SetBackgroundColors(
                    PortableFieldDiscDocument.GradientLayer,
                    Band(0), Band(4), Band(8), (short)p.GradientAc / 256f);
                break;
            }
        }
    }

    public override void RequestBattling(int launch, int rule, int playerGear, int opponentGear, int rounds, int level)
    {
        if (_onBattling == null) { BattlingResult = 1; return; }
        var req = new BattlingRequest((BattlingLaunch)launch, (BattlingRule)rule, (byte)playerGear, (byte)opponentGear, (byte)rounds, (byte)level);
        _onBattling(req, won => BattlingResult = won ? 1 : 0);
    }
}
