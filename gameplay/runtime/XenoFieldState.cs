// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Globalization;
using System.Numerics;
using System.Text.Json;
using Wol.Engine.Flow;
using Wol.Engine.World;

namespace Xeno;

public record struct FieldDialogueStyle
{
    public double X, Y, Width, Height; public uint Flags;
    /// <param name="columnDialogue">The battle event dialogue counts its width in text columns and keeps the script's line
    /// count without a portrait (<see cref="Xeno.Disc.EventOverlayVariants.ColumnDialogue"/>); the count stays within the
    /// field window's 1..13 lines.</param>
    public FieldDialogueMeasure Measure(int messageColumns,int messageLines,bool battle,bool portrait,bool columnDialogue=false)
    {
        if (battle && columnDialogue)
        {
            int shown=portrait?4:Math.Clamp((int)Height,1,13);
            return new(Math.Clamp((int)Width*4+(portrait?88:24),24,296),shown*13+20,shown);
        }
        if (battle) return new(Math.Clamp((int)Width*12+(portrait?88:24),24,296),Math.Clamp((int)Height,1,4)*13+20,Math.Clamp((int)Height,1,4));
        int columns=Width==0?messageColumns:(int)Width,lines=Height==0?messageLines:(int)Height;
        if (portrait) { columns=Math.Max(24,columns)+17; lines=4; }
        lines=Math.Clamp(lines,1,13); return new(Math.Clamp(columns*4+16,24,296),lines*14+16,lines);
    }
    public static FieldDialogueStyle Load(JsonElement source)
    {
        foreach (var property in source.EnumerateObject()) if (property.Name is not ("x" or "y" or "width" or "height" or "flags")) throw new ArgumentException("Unknown dialogue-style component: " + property.Name);
        var style = new FieldDialogueStyle { X = source.GetProperty("x").GetDouble(), Y = source.GetProperty("y").GetDouble(), Width = source.GetProperty("width").GetDouble(), Height = source.GetProperty("height").GetDouble(), Flags = source.GetProperty("flags").GetUInt32() };
        if (!double.IsFinite(style.X) || !double.IsFinite(style.Y) || !double.IsFinite(style.Width) || !double.IsFinite(style.Height)) throw new ArgumentException("Dialogue style contains a nonfinite component.");
        return style;
    }
}
public readonly record struct FieldDialogueMeasure(int Width,int Height,int Lines);
public sealed class ScriptEntityState : ActorPhysicsState
{
    public override bool? Collision
    {
        get => (Flags0&0x81)==0;
        set { if (value.HasValue) Flags0=value.Value?Flags0&~0x80u:Flags0|0x80u; }
    }
    public override bool FollowPlayer
    {
        get => PartyIdentity!=XenoWorld.EmptyPartySlot && (Flags0&0x01000001)==0x01000000;
        set => Flags0=value?Flags0|0x01000000u:Flags0&~0x01000000u;
    }
    /// <summary>Retail 80081234 runs the surface push (80082620) for a body whose flags0 has neither 0x1 (disabled)
    /// nor 0x10000 and whose flags4 & 0x600 is not 0x200.</summary>
    public override bool SurfacePushed => (Flags0&0x10001)==0 && (Flags4&0x600)!=0x200;
    /// <summary>Retail 80084158 skips only a disabled entity (flags0 bit 0) and tests the model surface (flags4 0x80, 800842ac)
    /// before the body-collision bit 0x80 (80084480): a surface does not need its body to collide.</summary>
    public override bool SurfaceEnabled => (Flags0&1)==0;
    private float _fixedFacing;
    public override float? FixedFacing
    {
        get => (Flags0&0x8000)!=0?_fixedFacing:null;
        set { if (value.HasValue) { _fixedFacing=value.Value; Flags0|=0x8000; } else Flags0&=~0x8000u; }
    }
    public bool Initialized, SurfaceContact, QueryVisible;
    public bool Enabled
    {
        get => (Flags0&1)==0;
        set => Flags0=value?Flags0&~1u:Flags0|1u;
    }
    public long UpdateTick;
    public int ScriptGeneration;
    public int InventorySlot, InventoryFree, ItemQuery, ItemCount, GoldOperand, PartySlotIndex;
    public Vector3 QueryColor;
    public int QueryMaterial;
    public int QueryCoordinate, QueryTargetCoordinate, QueryValue;
    /// <summary>Scratch registers for the original turn-toward-angle step (fe 72).</summary>
    public int TurnAngle, TurnDirection, TurnClamp;
    private uint _flags0;
    public uint Flags0
    {
        get => (_flags0&~0x800u)|(Jump.Active?0x800u:0);
        set { _flags0=value&~0x800u; Jump.Active=(value&0x800)!=0; }
    }
    public uint Flags4;
    public double ForcedElevation, BaseHeight;
    public CharacterState? Character;
    /// <summary>The party identity opcode 16 bound to this actor (entity +0xe4); 255 while it is no party actor.
    /// The field guest (11) has an identity and no <see cref="Character"/> record.</summary>
    public int PartyIdentity=XenoWorld.EmptyPartySlot;
    public Vector3 Destination;
    public int DestinationTicks;
    public FieldDialogueStyle Dialogue;
    /// <summary>The unobserved registers of the original entity reset (80080a74), used when a party actor is
    /// reinitialized after field load. Flags, the initialization word and the script generation are authored
    /// flow effects so that their observers are notified; installed physics configuration is not script state.</summary>
    public void ResetScriptRegisters()
    {
        Jump=default; FollowSpacing=10; _fixedFacing=0; SurfaceContact=false; QueryVisible=false; Character=null; PartyIdentity=XenoWorld.EmptyPartySlot;
        Destination=default; DestinationTicks=0; ForcedElevation=0; BaseHeight=0;
        InventorySlot=InventoryFree=ItemQuery=ItemCount=GoldOperand=PartySlotIndex=0;
        QueryColor=default; QueryMaterial=QueryCoordinate=QueryTargetCoordinate=QueryValue=0; TurnAngle=TurnDirection=TurnClamp=0;
    }
}
/// <summary>The script's own manual-rotation request (76/77 and their kin). The scene's switch is this request
/// gated by the d5 button mask, because retail rotates from the masked pad word.</summary>
public sealed class FieldCameraOrbitControl
{
    public bool Enabled; public float Step=MathF.PI/4; public int Ticks=8;
}
public sealed class FieldInputState
{
    public int Buttons, Accumulated, Pressed;
    /// <summary>Opcode d5 / 800b217a: enabled pad-1 buttons, 0xffff on field entry. Retail 80074754 ANDs the
    /// held, pressed and repeat words with it; runtime source bits use the same layout as that logical pad word.</summary>
    public int EnabledMask=0xffff;
    /// <summary>The unmasked source word. Press edges come from it, so re-enabling a held button does not fabricate a press.</summary>
    public int Raw;
    public long Serial;
    public void SetButtons(int raw)
    {
        int buttons=raw&EnabledMask;
        Pressed|=raw&~Raw&EnabledMask; Raw=raw; // 800afc6c gathers in the record step (FieldInterpreter.RecordFrame)
        if (Buttons!=buttons) { Buttons=buttons; Serial++; }
    }
    /// <summary>The pad driver's vsync step (8003634c -> 800358bc): poll count 80059488 + 1; new presses 8005948c =
    /// (raw ^ previous) &amp; raw restart the repeat delay 8005022c; the repeat word 800594a4 is the new presses for 0x20
    /// polls after the last one, then the held buttons on every fourth poll (count &amp; 3 == 0) and the new presses
    /// otherwise. The field frame (80074700) gathers both, masked by <see cref="EnabledMask"/> (800b217a), into 800c2694
    /// and 800c3900.</summary>
    public void Poll(int raw)
    {
        PollCount++;
        int pressed=(raw^_previousPoll)&raw; _previousPoll=raw;
        if (pressed!=0) _repeatDelay=0;
        int repeat=raw;
        if (_repeatDelay<0x20) { _repeatDelay++; repeat=pressed; }
        else if ((PollCount&3)!=0) repeat=pressed;
        _framePressed|=pressed&EnabledMask; _frameRepeat|=repeat&EnabledMask;
        SetButtons(raw);
    }
    /// <summary>The pad driver's vsync step while another program owns the pad (a menu module over the field): the driver
    /// keeps reading the pad (8003634c every vertical blank), so the previous-poll word follows it and a button still held
    /// when the field resumes is not a new press. Nothing is gathered for the field.</summary>
    public void Track(int raw)
    {
        _previousPoll=raw; Raw=raw; int buttons=raw&EnabledMask;
        if (Buttons!=buttons) { Buttons=buttons; Serial++; }
    }
    /// <summary>80035db0: the pad driver's poll queue (8005937c..80059384, its 16 entries) and current words start over: the
    /// polls queued since the frame's gathering (80074700) are not gathered.</summary>
    public void ResetQueue() { _framePressed=_frameRepeat=0; }
    /// <summary>80074700: the field frame takes the gathered words (800c2694 pressed, 800c3900 repeat) and starts over.</summary>
    public void BeginFrame() { FrameMask=MoveMask; FramePressed=_framePressed&FrameMask; FrameRepeat=_frameRepeat&FrameMask; _framePressed=_frameRepeat=0; }
    /// <summary>800adb00: the field frame's gathering (8007480c) ANDs the held, pressed and repeat words with it. The
    /// controlled actor's move sets it to 0xffff, and to 0xfff (no direction buttons) when a triangle's classes refuse the
    /// move (80084f18); the field start sets 0xffff (80070638). <see cref="FrameMask"/> is the word this frame gathered with.</summary>
    public int MoveMask=0xffff, FrameMask=0xffff;
    /// <summary>800c2694 / 800c3900 for the current field frame.</summary>
    public int FramePressed, FrameRepeat;
    public int PollCount;
    private int _previousPoll, _repeatDelay, _framePressed, _frameRepeat;
}
/// <summary>One question of the menu program's save prompt: its text rows and its two answers, left then right.</summary>
public sealed record SavePromptQuestion(string[] Lines,string Left,string Right);
public enum SavePromptStep { Question, Confirmation, Save, Declined }
/// <summary>Menu request 6 (fe da, menu program 801c57a4): "Save?" then, unless saving, "Are you sure you don't need to save?".</summary>
public sealed record SavePromptPlan(SavePromptQuestion Question,SavePromptQuestion Confirmation)
{
    /// <summary>801caa38 starts on the right answer and returns 1 for the left one; cancel (801ea8fc) returns 0.
    /// 801c57a4: the question's left answer (No) or cancel asks the confirmation; its right answer saves. The
    /// confirmation's left answer (Yes) declines; its right answer (No) or cancel saves.</summary>
    public static SavePromptStep Answer(SavePromptStep step,bool left,bool cancelled) => step switch
    {
        SavePromptStep.Question => left || cancelled ? SavePromptStep.Confirmation : SavePromptStep.Save,
        SavePromptStep.Confirmation => left && !cancelled ? SavePromptStep.Declined : SavePromptStep.Save,
        _ => throw new InvalidOperationException("The save prompt has already been answered.")
    };
}

/// <summary>One scene owns its actual script requests and flags. Campaign stats and source words stay on XenoWorld.</summary>
public sealed class XenoFieldState
{
    public bool GearGraphics;
    /// <summary>800b2268 as fe 1e writes it (byte +2; field init 80070730 clears it).</summary>
    public int GearGraphicsMode;
    /// <summary>The field module's retained party sprite buffers, shared by successive field scenes.</summary>
    public Xeno.Field.FieldPartySpriteBanks PartySpriteBanks { get; set; } = new();
    /// <summary>8006fabc + 4*slot: staged drawing ids (fe 18 reads them, fe 19 shifts them; 0xff none).</summary>
    public int[] PartyDrawings => PartySpriteBanks.Drawings;
    /// <summary>fe b7 override of the main-menu body mode (800b234c, read by 800798bc); 0xff derives it from the controlled body.</summary>
    /// <summary>800b234c (fe b7), in the one menu-word owner <see cref="Menus"/>.</summary>
    public int MenuOverride { get => Menus.Override; set => Menus.Override = value; }
    /// <summary>fe b5 request counter (800b2348): while nonzero fe 23 / fe 24 place party members instead of walking them.</summary>
    public int PartyMoveInstant;
    /// <summary>800b21cc: party actors (8005a444..) are not run (800a215c) while fe 23 / fe 24 walk them into place.</summary>
    public bool PartyActorsSuspended;
    /// <summary>800b21ce: a7 does not idle-mark the actors it does not control (fe 23 sets it; 8009b338 / fe 44 clear it).</summary>
    public bool IdleMarksSuppressed;
    /// <summary>fe 39 surface-push speed scale (800b218c), signed 12-bit fixed; 0x1000 on field entry.</summary>
    public int SurfacePushScale = 0x1000;
    /// <summary>7f surface-push heading offset (800b2178), a 12-bit angle added to each pushing material's direction.</summary>
    public int SurfacePushHeading;
    /// <summary>fe d9 byte (800b2354): nonzero turns every d-pad walk heading by half a turn.</summary>
    public int ControlsReversed;
    /// <summary>fe 9e draw-environment clip rectangle in source pixels; the whole 320x224 frame on field entry.</summary>
    public int ClipX, ClipY, ClipWidth = 320, ClipHeight = 224;
    /// <summary>Battle-entry mode registers written by fe b8 and copied at each battle launch.</summary>
    public readonly BattleEntryRegisters BattleEntry = new();
    public int GearShadowScale;
    public readonly ScriptVariables Variables = new(0x400,0x400);
    /// <summary>8005a444..8005a44c: the field actor standing for party slot 0..2 (0xff while empty); set by 16 (800a08b8)
    /// and read by actor operands 0xff/0xfe/0xfd (8009cdb4).</summary>
    public readonly int[] PartyActors = [0xff, 0xff, 0xff];
    public readonly ScriptEntityState[] Entities;
    public readonly FieldInputState Input = new();
    public readonly FieldLaunchState Launch = new();
    /// <summary>The script-written field camera registers (800af880..800afa10), including the hidden snapshot
    /// 800af930..800af93a that 99 / fe 6d fill and f0 / af / b0 / b1 read or overwrite.</summary>
    public readonly Xeno.Field.FieldCamera Camera = new();
    /// <summary>The screen colour effect layers (800b20fc + 0x58 * layer) that f1 starts.</summary>
    public readonly Xeno.Field.FieldScreen Screen = new();
    /// <summary>Field lifecycle and control words (800b2176, 800adbdc, 800adbe4); -1 lifecycle words on field start.</summary>
    public readonly Xeno.Field.FieldControl Control = new();
    /// <summary>Back colour and depth cue words (fe 3f, e5).</summary>
    public readonly Xeno.Field.FieldLighting Lighting = new();
    public readonly FieldCameraOrbitControl CameraOrbitControl = new();
    public readonly ShopState? Shop;
    public readonly GearShopState? GearShop;
    public readonly PartyOrganizationState PartyOrganization;
    public readonly NameEntryState? NameEntry;
    /// <summary>800b21d0, written by fe 4f/50/53/54 and cleared on field entry: the menu button does not open the main menu while set (80078a5c, 80079a18). Scripted menus ignore it.</summary>
    public bool MenuDisabled;
    /// <summary>800adb68: the controlled body's update (8009f5f4) owned this frame; the script runner clears it first (800a2070).</summary>
    public bool PlayerControlTick;
    /// <summary>The entity that update belongs to (800b226c); -1 until a controlled body has updated.</summary>
    public int ControlledEntity = -1;
    /// <summary>800adb64 == 0x80: the menu button asked for the main menu (80078a90); served by 800789b8.</summary>
    public bool MainMenuRequested { get => Menus.Request == Xeno.Field.FieldMenus.MainMenu; set => Menus.Request = value ? Xeno.Field.FieldMenus.MainMenu : Xeno.Field.FieldMenus.None; }
    /// <summary>800b21d1, written by fe 51/52/53/54 and cleared on field entry: the compass is not drawn while set (80074360, 80074488).</summary>
    public bool CompassHidden;
    /// <summary>Advances when the party organisation screen moved roster records, so party views are observed again.</summary>
    public int PartyRevision;
    /// <summary>The disc path's random encounters (f7 / a7, 80079288): the field's weights from its encounter section.</summary>
    public Xeno.Field.FieldEncounters RandomEncounters { get; set; } = new();
    public readonly FieldTransitionState Transition = new();
    /// <summary>The disc field's movie words (800c3a20.., 800adb70.., 800b06a0): written by the movie opcodes, played by the field movie loop.</summary>
    public readonly Xeno.Field.FieldMovie ScriptMovie = new();
    /// <summary>The disc field's picture words (palette capture, texture strips, screen picture, particle page, background).</summary>
    public readonly Xeno.Field.FieldPictures Pictures = new();
    /// <summary>The disc field's particle templates and selection words (800b02cc.., 800b2374..800b2384).</summary>
    public readonly Xeno.Field.FieldParticles Particles = new();
    public WorldMapArrival? WorldMapArrival { get; internal set; }
    /// <summary>The map scene's random encounters, when this field is an installed world map.</summary>
    public WorldMapEncounters? WorldMap { get; internal set; }
    public readonly BattleHandoffState BattleHandoff = new();
    public readonly BattlingHandoffState Battling = new();
    public readonly int FieldId;
    /// <summary>800b236c (fe 99), in <see cref="Menus"/>.</summary>
    public int MenuMode { get => Menus.Mode; set => Menus.Mode = value; }
    /// <summary>The field's menu request words (800adb64, 8004f350, 80059171, 800b236c, 800b234c): one owner for both paths.</summary>
    public readonly Xeno.Field.FieldMenus Menus = new();
    /// <summary>EncountersEnabled mirrors the control-lock word 800b2176 == 0: opcode 15, fe 54 and every field change set the
    /// word to -1; 14, fe 53 and field entry clear it. While set there are no encounter rolls (80079300), the pad does not
    /// move the controlled body and the menu button is not read (8009f660).</summary>
    public bool MenuOpen, EncountersEnabled = true;

    /// <summary>A scene's state: field <paramref name="field"/> (0x400 the world map) with <paramref name="entities"/> scene-owned
    /// bodies (a disc field's actors are its interpreter's, so none; the map's leader is entity 1). A disc field's menu owners
    /// take the disc's catalogues (<see cref="DiscMenuCatalogs"/>).</summary>
    public XenoFieldState(int field, int entities = 0, DiscMenuCatalogs? menus = null)
    {
        if (entities is < 0 or > 256) throw new ArgumentOutOfRangeException(nameof(entities));
        FieldId = field;
        Entities = new ScriptEntityState[entities];
        for (int actor = 0; actor < entities; actor++) Entities[actor] = new();
        if (menus == null) { PartyOrganization = new(); return; }
        Shop=new(menus.Merchants);GearShop=new(menus.GearEquipment,menus.GearMerchants);NameEntry=new(menus.NameEntry);PartyOrganization=new(menus.CharacterNames);
    }

    /// <summary>A battle from this scene: the formation of a block owner (this field, or a world-map encounter region
    /// 0x800 + configuration*16 + region), resumed here or returning to a destination. <paramref name="returned"/> is a
    /// typed owner's resume (its request has no flow receipt). Null for operands out of range, false while busy.</summary>
    public bool? RequestBattle(XenoWorld world, long owner, long formation, bool resume, long returnField, long entry, in PresentationReceipt receipt, Action? returned = null, byte[]? encounters = null, bool starterMusic = false)
    {
        if (formation is < 0 or > 32767 || returnField is < 0 or > 65535 || entry is < 0 or > 65535 || owner is < 0 or > 65535) return null;
        if (Transition.Phase!=FieldTransitionPhase.Idle || world.Battle!=null) return false;
        return BattleHandoff.Request(new((int)owner,(int)formation,resume,resume?null:new((int)returnField,(int)entry),BattleEntry.Selected,encounters,starterMusic),receipt,returned);
    }
    public bool RequestTransition(XenoWorld world, in FieldDestination destination, in PresentationReceipt receipt,
        int? playerDirection, int cameraDirection, bool approach, ScriptEntityState? body = null)
    {
        if (!Transition.Request(destination, receipt, approach, body)) return false;
        EncountersEnabled = false;
        world.Variables.Write(4, FieldId & 0x3fff);
        if (playerDirection is int facing) world.Variables.Write(6, facing & 7);
        world.Variables.Write(8, cameraDirection);
        world.Variables.Write(0x12, world.Variables.Read(0x12, false) + 1);
        world.Variables.Write(2, destination.Entry);
        return true;
    }
}
