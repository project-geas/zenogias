// SPDX-License-Identifier: AGPL-3.0-only
namespace Xeno.Field;

/// <summary>
/// Everything a field opcode handler reaches outside the interpreter. The interpreter owns only the script state
/// (slots, PCs, call stacks, the per-frame budget); every other word is owned elsewhere and reached through this
/// interface, which the runtime implements by routing to the existing owners:
/// <list type="bullet">
/// <item>engine actors, motion, camera, dialogue windows, sound and the scene lifecycle: the wol-engine field scene
/// (actors and their placement/animation, camera rig, dialogue presenter, sound host, transitions);</item>
/// <item>typed game state (party, roster, items, money, names, gears): <c>XenoWorld</c>, the one campaign state;</item>
/// <item>field-local state of the running field (encounters, triggers, party actor mapping): <c>XenoFieldState</c>.</item>
/// </list>
/// The variable bank is passed separately (<see cref="FieldVariableBank"/>, a router over the same two owners).
/// Opcode families are added by giving their handlers the host members they need; a member is added here only
/// when a retail handler is implemented against it, with the handler address in its comment.
/// </summary>
public interface IFieldHost
{
    /// <summary>800a3074: an unchecked variable store past the variable bank, resolved by the owner of that native address.</summary>
    bool WriteOutsideVariables(int offset, int value);
    /// <summary>800a3018: an unchecked variable read past the variable bank, resolved by the owner of that native address
    /// (<see cref="FieldPartyBufferAlias"/>); <paramref name="unsigned"/> is the script bitmap's bit for the offset.</summary>
    bool ReadOutsideVariables(int offset, bool unsigned, out int value);
    /// <summary>8007a370: restore all nonempty party drawing buffers after a menu module returns.</summary>
    void RestorePartySpriteBanks(bool stageParty = false);
    /// <summary>8001b044 / 8001b3a8: reload the party's drawing buffers when the field word's graphics mode changed.</summary>
    void PreparePartySpriteBanks(bool force = false);
    /// <summary>800adb74 == 1 (a movie in the field): the frame's script loop runs actor 0 only (800a2054).</summary>
    bool FirstActorOnly { get; }

    /// <summary>The field movie words (800c3a20.., 800adb70.., 800b06a0) the movie opcodes write (fe 60, fe a0, fe 67,
    /// fe 61, fe 85, fe cb, fe cc) and the field movie loop (800a7c58) plays. 800adb70 (<see cref="FieldMovie.Request"/>) is also
    /// what 98 waits on and what lets the dialogue opener 8009c5a8 skip its disc check.</summary>
    FieldMovie Movie { get; }

    /// <summary>
    /// 800b21cc: while set, actors that are mapped to a party slot (8005a444..8005a44c) are not run (800a215c).
    /// </summary>
    bool PartyActorsSuspended { get; set; }
    /// <summary>800b2348 (u16): fe b5 counts it up; while set fe 23 / fe 24 place the party actors at once (8009aee0).</summary>
    int PartyPlacing { get; set; }

    /// <summary>
    /// The field actor of party slot 0..2 (8005a444 + 4*slot), 0xff when the slot is empty. Actor operands 0xff, 0xfe
    /// and 0xfd name party slots 0, 1 and 2 (8009cdb4).
    /// </summary>
    int PartyActor(int slot);

    /// <summary>
    /// 80076ac0(actor, vram slot, sprite setup, clut bank, clut x, p6, p7): gives the actor its sprite drawing from
    /// member <see cref="FieldSpriteSetup.BankMember"/> of the archive's sprite-bank section and places it at the
    /// actor's position (800a0c94). Callers: bc (800a0d74), field start for actors whose entry 0 did not set up
    /// graphics (800a2f68), the 0b/16 initialisers.
    /// </summary>
    void ActorSprite(int actor, in FieldSpriteSetup setup);

    /// <summary>The facing pass's last step (80073d58..80073ddc): the actor's drawn object faces <paramref name="facing"/>
    /// (+0x108): a model-like object (+4 bit 0x1000000) by its heading (80021fe0), a sprite by its drawing direction
    /// (800223b0 with the drawn view heading 800af98e added).</summary>
    void ObjectFacing(int actor, int facing, bool model) { }

    /// <summary>The scratch half-word 1f8000aa as the field's model-surface collision last wrote it: 80083288's RotTrans
    /// (8004a54c, swc2 at 8004a564) stores each corner's IR3 as a word, and its block from the scratch allocator 8007cd3c is
    /// 1f800080, so the last primitive's corner 2 z word is 1f8000a8 and its upper half 0 or -1 (the sign). The world map's
    /// ship reads it at its first frame (WorldMapShip.EnterScratch).</summary>
    void SurfaceScratch(int y) { }

    /// <summary>80023290(drawn object, mode) on the actor's drawn object (field entity +4; fe 5e): the kernel sprite routine
    /// the sprite interpreter's ba runs (blend mode +0x3c bits 5..7, +0x2b bit 1, then the drawing applies it).</summary>
    void SpriteBlend(int actor, int mode);

    /// <summary>8002303c(drawn object, count, 0) and the entries after it (fea6 / fea7): the drawn object's page table
    /// (travel record +0x7c, its +0x18) of <paramref name="pages"/>.Length + 1 entries: entry 0 the set record's picture
    /// origin (+0x24 +4 / +6), then each (x, y) given; the sprite's pieces choose their page through it (8001d8b8).</summary>
    void SpritePages(int actor, (int X, int Y)[] pages);

    /// <summary>16 (800a0a3c..800a0ac0): two actors exchange their drawn objects (field entity +4) with everything the
    /// objects carry (their records, programs and drawings).</summary>
    void SwapDrawnObjects(int actor, int other);

    /// <summary>The drawn object's travel record word +0x0c (+0x7c, +0x0c), the signal the actor's sprite program writes with
    /// c6 / c9 (fec1 reads it, 80088578).</summary>
    int SpriteSignal(int actor);
    /// <summary>fec1 (800885b8): the signal word cleared.</summary>
    void ClearSpriteSignal(int actor);
    /// <summary>The landing test's read (800814cc / 800848c0): the drawn object's travel record word +0x0c, or null for an
    /// object that carries no travel record (a model object; only sprites made outside a battle have one, 8002440c).</summary>
    int? TravelSignal(int actor);
    /// <summary>80035db0: the pad driver starts over (the poll queue 8005937c..80059384 and its current words cleared), as the
    /// field frame's gathering does after reading it (80074850); the controlled actor's landing calls it (800848d8).</summary>
    void ResetPad();

    /// <summary>Pad-1 words as the field reads them: the held buttons (800afe9c, read by 31/e2 at 800961a4) and the
    /// buttons pressed since the last 33 (800afc6c, read by 32/e3, cleared by 33 at 80096204).</summary>
    int Buttons { get; }
    /// <summary>80082c24 in the field overlay: true when a patch inverts the run-button branch (bne instead of beq, autorun).</summary>
    bool InvertRunButton => false;
    int AccumulatedButtons { get; set; }

    /// <summary>The dialogue window records (800c26b0) the handlers allocate, find and close.</summary>
    FieldDialogueWindows DialogueWindows { get; }
    /// <summary>8009c5a8 gates: 800adb2c, 800afd04 set or 800adb64 != 0xff (scene changes and menus that hold dialogue).</summary>
    bool DialogueSuppressed { get; }
    /// <summary>Overlay table 800ae1e0: per portrait id two directory-4 file numbers less 0x46 (picture, mirrored picture).</summary>
    byte[] PortraitFiles { get; }
    /// <summary>80070340 for portrait cache slot <paramref name="slot"/>: directory 4 files 0x46 + <paramref name="file"/> and
    /// 0x46 + <paramref name="second"/> (TIMs) go to the slot's VRAM places (800aeae4).</summary>
    void UploadPortrait(int slot, int portrait, int file, int second);
    /// <summary>8007f814(actor, &amp;x, &amp;y, lift) and 80086200 (lift 0): the actor's local point (0, lift, 0) on the 320x224
    /// screen, through the one field projection (<see cref="FieldProjection"/>).</summary>
    (int X, int Y) ActorScreenPoint(int actor, int lift);
    /// <summary>800adbf0: the field's dialogue block (archive section 7) that 8003373c/80033760 size messages from.</summary>
    byte[] DialogueBlock { get; }
    /// <summary>800adbf4: the field's trigger quads (archive section 8, read by c9 / cb / 0a / cc).</summary>
    byte[] TriggerBlock { get; }
    /// <summary>8007f8dc: initialise window <see cref="FieldDialogueRequest.Window"/> and show the message.</summary>
    void OpenDialogueWindow(in FieldDialogueRequest request);
    /// <summary>80062590 + 4*slot: the character identity in party slot 0..2 (0xff empty); fe0d portraits 0xfd..0xff.</summary>
    int PartyCharacter(int slot);
    /// <summary>d6 (800925a0): the dialogue window transition mode (800b217c) and, for modes 0/1/2, its length in frames
    /// (800b21d6 = 8/6/4); <paramref name="ticks"/> is -1 when the mode leaves the length.</summary>
    void DialogueTransition(int mode, int ticks);

    /// <summary>The one sound service (sound opcodes: 74, fe0e, fe0f, fe5d, fe62..fe66, fe8c, feb0).</summary>
    IFieldSound Sound { get; }
    /// <summary>800adbdc != 0: the field is running (set -1 at field start 80077fe4, cleared on leaving 80079514); the music
    /// opcodes 72/75 wait for it (8008f728).</summary>
    bool FieldRunning { get; }
    /// <summary>8008a558: the disc reader is busy (800adb2c set or 800286cc reading); fe b0 waits (8008aadc).</summary>
    bool DiscBusy { get; }
    // ---- actor family (FieldInterpreter.Actors.cs) ------------------------------------------------------------------

    /// <summary>The script-written words of an actor outside the interpreter (<see cref="FieldActor"/>).</summary>
    FieldActor Actor(int actor);
    /// <summary>An actor opcode changed <paramref name="change"/> in <see cref="Actor"/>; the host presents it.</summary>
    void ActorChanged(int actor, ActorChange change);
    /// <summary>8009e574(x, z): the actor stands at (x, z) on the walk surface (19, 1d).</summary>
    void PlaceActor(int actor, int x, int z);
    /// <summary>8009e810(y): the actor's height (entity +0x24 = y &lt;&lt; 16, +0xec, +0x72) (1d).</summary>
    void SetActorHeight(int actor, int y);
    /// <summary>A halfword of the loaded field overlay (constant tables the handlers index).</summary>
    int OverlayHalf(int address);
    /// <summary>Makes an actor party slot's actor (8005a444 + 4*slot).</summary>
    void SetPartyActor(int slot, int actor);
    /// <summary>The controlled actor (800b226c / 800b233e).</summary>
    int ControlledActor { get; set; }
    /// <summary>800b2268: party members are drawn with their Gear graphics where they sit in their Gears.</summary>
    bool PartyGearGraphics { get; set; }
    /// <summary>800b2268's value (fe 1e byte +2): 16 draws a member in Gear graphics from field sprite member
    /// table[character] + this value (800a09a4..800a09f0).</summary>
    int PartyGearMode { get; set; }
    /// <summary>Campaign +0x22b1 + slot: the slot's member sits in its Gear.</summary>
    bool PartySlotInGear(int slot);
    /// <summary>16's drawing of a present member (80076ac0 from the member's bank, or its Gear's; CLUT bank 1), and fe 21's
    /// (CLUT bank 2).</summary>
    void PartyMemberSprite(int actor, int character, int slot, int clutBank = 1);
    /// <summary>16's drawing of an absent member: 80076ac0(actor, 0, [8005a414], 1, 0, 0, 1).</summary>
    void AbsentPartyMember(int actor);
    /// <summary>fe 18 / fe c6: party slot <paramref name="slot"/> (empty, 8008a790) takes the character (80062590 + 4*slot)
    /// with its in-Gear byte cleared (campaign +0x22b1 + slot).</summary>
    void JoinParty(int slot, int character);
    /// <summary>fe 19: party slot <paramref name="slot"/> empties; the later slots move down one with their characters,
    /// in-Gear bytes and drawings (8005a414 banks, 8006fabc files); the last slot ends empty (0xff, in-Gear byte 0).</summary>
    void LeaveParty(int slot);
    /// <summary>fe 4e (8008aa60): the actor's fe 4a file buffer (+0x120) is freed (800320e8).</summary>
    void FreeActorFile(int actor);
    /// <summary>d7 / d8 / d9: the drawn model turns by <paramref name="angle"/> (+0x70) about axis 1 x / 2 y / 3 z (+0x12c bits
    /// 0..1) after its rotation (the draw pass 80074b04: 8003f738, 80049bdc).</summary>
    void ActorTilt(int actor, int axis, int angle);
    /// <summary>8001acf0: the character's Gear byte (campaign +0x30c + 0xa4*character).</summary>
    int CharacterGear(int character);
    /// <summary>8008a7dc: directory 4 file <paramref name="drawing"/> + 5 is read for party slot <paramref name="slot"/>
    /// (8006fabc + 4*slot = drawing).</summary>
    void ReadPartyDrawing(int slot, int drawing);
    /// <summary>fe 1a: the read drawing is decoded into the slot's bank (80032eb4 into 8005a414 + 4*slot; 800320e8 frees it).</summary>
    void BindPartyDrawing(int slot);
    /// <summary>80080a74's placement of a re-created actor: its object's position (field entity +0x20..+0x28), the triangle
    /// under it on each walk layer (8007b1c4), layer 0, its material (80080968) and the surface normal.</summary>
    void RecreateActor(int actor);
    /// <summary>8008d380: the actor takes the leader's walk-layer triangles, layer, normal, position, held height, ground
    /// (model +0x84), model position and field entity position.</summary>
    void PlaceAtActor(int actor, int leader);
    /// <summary>8009fa54(entry) + 800a0c94: the actor stands at the field's entry point <paramref name="entry"/>. Returns
    /// the row's camera sector and facing bytes (+5, +6), or null when the script has no entrance table.</summary>
    (int Camera, int Facing)? PlaceAtEntry(int actor, int entry);
    /// <summary>800b21ce: actors that are not controlled do not mark themselves idle (a7).</summary>
    bool IdleMarksSuppressed { get; set; }
    /// <summary>800b2176: the player's control is held.</summary>
    bool PlayerControlHeld { get; }
    /// <summary>800b2340 (fe ae): the frames between launches; 800b2342 the frames until the next (a7 sets it from 800b2340 at a
    /// launch and counts it down).</summary>
    int LaunchTicks { get; }
    int LaunchCounter { get; set; }
    /// <summary>fe ae (80096af4): 800b2344 = enabled, 800b2346 = the jump animation, 800b2340 = the frames between launches,
    /// 800b2342 = 0.</summary>
    void SetLaunch(int enabled, int animation, int ticks);
    /// <summary>The field's random encounters (800b2294..800b22e0, weights 80065adc): f7 arms them, a7 steps them (80079288).</summary>
    FieldEncounters Encounters { get; }
    /// <summary>800adb2c == 1: a music bank streams from the disc (80085560 sets it, 80085548 clears it).</summary>
    bool MusicStreaming { get; }
    /// <summary>Byte 800adb04: the field loop runs (set after field init 80078164; clear while the field loads 800708d8).</summary>
    bool FieldLoopRunning { get; }
    /// <summary>80079288 chose <paramref name="formation"/> of the field's encounter section: the battle is requested
    /// (80059508 = formation, 800594f8 = 0, 800adbdc = 0, 800adbd0 = 1; 800199cc(2) and 80281204 preload the battle).</summary>
    void StartEncounter(int formation);
    /// <summary>800b2354: the pad uses the second direction table (800adf88).</summary>
    bool AlternatePadDirections { get; }
    /// <summary>27: the actor's motion words (+0x30..+0x38, +0x40..+0x48) are cleared.</summary>
    void StopMotion(int actor);
    /// <summary>The actor stands at <paramref name="position"/> (script entity +0x20/+0x24/+0x28, 16.16; the field entity
    /// and model take it, 800990e8..80099174).</summary>
    void MoveActorTo(int actor, Fixed3 position);
    /// <summary>80081f80: the model faces <paramref name="direction"/> (+0x104).</summary>
    void FaceDirection(int actor, int direction);
    /// <summary>Kernel ratan2 8004b32c(a, b).</summary>
    int Ratan2(int a, int b);
    /// <summary>8007b1c4(x, z, layer, &amp;point): the triangle of walk layer <paramref name="layer"/> under (x, z) and the surface
    /// height there (point +2, y down). Off the layer the host returns -1 (retail returns triangle 0 with the point and
    /// normal zeroed, 8007b444; callers that use the height take 0).</summary>
    int SurfaceAt(int layer, int x, int z, out int height);
    /// <summary>80 (800924d4): byte <paramref name="part"/> (0..3) of material word <paramref name="material"/> of the walk
    /// surface's table (800afb20) takes <paramref name="value"/> (byte 0: the word's low byte cleared, the value ORed in).</summary>
    void SetSurfaceMaterial(int material, int part, int value);
    /// <summary>800afb54: the field's walk layer count.</summary>
    int WalkLayers { get; }
    /// <summary>Script entity +0x10: the walk layer the actor stands on.</summary>
    void SetActorLayer(int actor, int layer);
    /// <summary>80080968: the material word of the actor's triangle on its layer (0 when +4 marks the layer free).</summary>
    int SurfaceMaterial(int actor);
    /// <summary>The material index (byte +0xc) of the triangle the actor stands on in its walk layer (script entity +8 + 2*layer
    /// into the layer's table 800afb24), read by fe 06 (80095d6c).</summary>
    int SurfaceMaterialIndex(int actor);
    /// <summary>8007b814 / 8007bac0 for a host without a disc walkmesh (<see cref="Walkmesh"/> null: the opcode harness, whose
    /// oracles stub the walk step): false when the step is blocked. With a walkmesh the interpreter walks it itself
    /// (<see cref="FieldWalkSurface.Step"/>).</summary>
    bool WalkActor(int actor, ref Fixed3 step, int? elevation = null);
    /// <summary>80084a40 for a host without a disc walkmesh (the opcode harness, whose oracles stub the move). With a walkmesh
    /// the interpreter moves the actor itself (<see cref="FieldInterpreter.Commit"/>).</summary>
    void CommitActor(int actor, Fixed3 velocity, int? elevation);
    /// <summary>800adb00: the mask the field frame applies to the pad words it gathers (8007480c); the move sets it.</summary>
    int MoveMask { get; set; }
    /// <summary>800c2694: the buttons pressed in this field frame (80074700), read by the talk check (8008399c).</summary>
    int PressedButtons { get; }
    /// <summary>Script entity +0x50..+0x58: the stored surface normal: the move writes its layer's (80084fac), placement its
    /// triangle's (8009e670), the followers their record's (80081a34) and a model surface its polygon's (80084338).</summary>
    (int X, int Y, int Z) SurfaceNormal(int actor);
    /// <summary>80084338: standing on a model surface again writes that polygon's plane normal into the actor's +0x50..+0x58.</summary>
    void SetSurfaceNormal(int actor, (int X, int Y, int Z) normal);
    /// <summary>800b2344 (fe ae; 0 on field entry): nonzero replaces the jump with the launch.</summary>
    int LaunchEnabled { get; }
    /// <summary>800b2346 (fe ae; 3 on field entry): the animation a jumping actor (+0 bit 0x800) plays.</summary>
    int LaunchAnimation { get; }
    /// <summary>800b218c (fe 39; 0x1000 on field entry): the surface push's speed scale (4096 = 1).</summary>
    int SurfacePushScale { get; set; }
    /// <summary>800b2178 (7f; 0 on field entry): the angle added to every pushing material's heading.</summary>
    int SurfacePushHeading { get; set; }
    /// <summary>Script entity +0x10: the actor's walk layer.</summary>
    int ActorLayer(int actor);
    /// <summary>800adb68: the controlled actor had its control step this frame (a7); the script frame clears it first (800a2070).</summary>
    bool PlayerControlTicked { get; set; }
    /// <summary>The menu request words (800adb64, 8004f350, 80059171, 800b236c, 800b234c) the menu opcodes write and the
    /// field main loop serves.</summary>
    FieldMenus Menus { get; }
    /// <summary>Field entity +0x58 bit 0x20 changed (22/24 clear it, 23/25/29 set it): the actor is drawn or not.</summary>
    void ActorVisible(int actor, bool visible);
    /// <summary>e8/e9: the drawn position (field entity +0x20/+0x24/+0x28, whole units) of the axes given; the script
    /// position (entity +0x20..) is left as it is.</summary>
    void SetDrawnPosition(int actor, int? x, int? y, int? z);
    /// <summary>93 (80076ac0 / 800a0c94 with the field's model data): the actor is drawn as rig <paramref name="resource"/>
    /// (directory 4 files 0x6ba+2r / 0x6bb+2r) in mecha slot <paramref name="slot"/>.</summary>
    void ActorRig(int actor, int slot, int resource);
    /// <summary>801e8330(slot, 0, animation): the slot's Gear controller starts the program (the one Gear interpreter).</summary>
    void StartRigAnimation(int slot, int animation);
    /// <summary>fe 4a (800295d8): directory 4 file <paramref name="file"/> is read for the actor.</summary>
    void ReadActorFile(int actor, int file);
    /// <summary>fe 4b (80021bf0): the file read for the actor becomes its drawn object's +0x4c.</summary>
    void BindActorFile(int actor);
    /// <summary>The s32 at <paramref name="offset"/> of Gear slot <paramref name="slot"/>'s controller (801e8670[slot]).</summary>
    int RigWord(int slot, int offset);
    /// <summary>801e72cc(matrix, slot, record): the world frame of rig slot <paramref name="slot"/>'s skeleton record
    /// (record 0: the root's drawing matrix +0c; record n: CompMatrix 8004931c of it with record n's +2c).</summary>
    GteMatrix RigRecordFrame(int slot, int record) => throw new System.InvalidOperationException($"This field host has no rig frames (801e72cc slot {slot} record {record}).");
    /// <summary>801e72cc's output write, or null when the controller is absent and the caller's matrix is unwritten.</summary>
    GteMatrix? RigRecordFrameIfWritten(int slot, int record) => RigRecordFrame(slot, record);
    /// <summary>801e8030: the slot's Gear (801e8670[slot]) is freed.</summary>
    void RemoveRig(int slot);
    /// <summary>fe 5c 0: the slot's controller +0x34 = 0.</summary>
    void PauseRig(int slot);
    /// <summary>fe 41: the slot's member sits in its Gear (campaign +0x22b1 + slot = 1).</summary>
    void BoardGear(int slot);
    /// <summary>fe 42: the slot's member leaves its Gear (campaign +0x22b1 + slot = 0).</summary>
    void LeaveGear(int slot);
    /// <summary>8004f34c: the current field number (fe 41 restarts a Gear record at it).</summary>
    int CurrentField { get; }
    /// <summary>The field camera block (800af880..800afa48, FieldCamera): the one owner of its goals and drawn points.
    /// Camera opcodes change it; <see cref="CameraChanged"/> hands the projection and the shake to the engine, which
    /// draws the drawn eye and target every frame.</summary>
    FieldCamera Camera { get; }
    /// <summary>A camera opcode changed <paramref name="change"/> in <see cref="Camera"/>.</summary>
    void CameraChanged(CameraChange change);
    /// <summary>The field's walkmesh (800afb18..800afb54), read by the follow camera (8007cd80, 8007b1c4).</summary>
    Xeno.Disc.FieldWalkmesh? Walkmesh { get; }
    /// <summary>Script entity +0x72: the integer y the actor's last move or placement left (8007ba8c / 8007bebc store
    /// (+0x24 + step y) &gt;&gt; 16, 8009e82c the placed y); 80072a38 holds the follow height there at a wall.</summary>
    int ActorWalkHeight(int actor);
    /// <summary>The screen colour effects (800b20fc, f1); <see cref="ScreenChanged"/> hands a started layer to the engine.</summary>
    FieldScreen Screen { get; }
    void ScreenChanged(int layer);
    /// <summary>e7 changed the clear colour (<see cref="FieldScreen.BackgroundRed"/>..).</summary>
    void BackgroundChanged();
    /// <summary>fe 26 / fe 27 changed the screen distortion (<see cref="FieldScreen.Warp"/>).</summary>
    void ScreenWarpChanged(ScreenWarpChange change);
    /// <summary>Light and depth-cue words (<see cref="FieldLighting"/>); <see cref="LightingChanged"/> hands them to the engine.</summary>
    FieldLighting Lighting { get; }
    void LightingChanged(bool fog);
    /// <summary>98 / 12 wait while one of 800adb2c (set), 8004f308 (-1) or 800adb90 (set) says the field is busy.</summary>
    bool FieldBusy { get; }
    /// <summary>98 / 12 cleared 800adbec: the field leaves for <see cref="FieldControl.Field"/> at entry variable 2.</summary>
    void FieldChangeRequested();
    /// <summary>Kernel rand() 8003fa38 (seed 8005a1fc): 0..0x7fff.</summary>
    int KernelRandom();
    /// <summary>Field lifecycle and control words (<see cref="FieldControl"/>).</summary>
    FieldControl Control { get; }
    /// <summary>800b21d0: the menu button does not open the main menu (fe 4f clears, fe 50 / fe 54 set, fe 53 clears).</summary>
    bool MenuDisabled { get; set; }
    /// <summary>800b21d1: the compass is not drawn (fe 51 clears, fe 52 / fe 54 set, fe 53 clears).</summary>
    bool CompassHidden { get; set; }
    /// <summary>The position of an actor (its entity +0x20/+0x24/+0x28 through 800afb10 + 0x5c*actor, +0x4c), read by 62/66.</summary>
    Fixed3 ActorPosition(int actor);
    /// <summary>The position of an actor that has one in the scene.</summary>
    bool TryActorPosition(int actor, out Fixed3 position);

    // ---- pictures (FieldInterpreter.Pictures.cs) -------------------------------------------------------------------

    /// <summary>The field's picture words (palette capture, strips, screen picture, particle page, background).</summary>
    FieldPictures Pictures { get; }
    /// <summary>MoveImage (libgpu 8004495c) on the one VRAM word store: rectangle (s16 x, y, w, h) to (dx, dy).</summary>
    void MoveImage(int x, int y, int width, int height, int dx, int dy);
    /// <summary>ClearImage (libgpu 80044764): the rectangle filled with the colour.</summary>
    void ClearImage(int x, int y, int width, int height, int red, int green, int blue);
    /// <summary>StoreImage (libgpu 800448f8): the rectangle's words.</summary>
    ushort[] StoreImage(int x, int y, int width, int height);
    /// <summary>LoadImage (libgpu 80044894): words into the rectangle.</summary>
    void LoadImage(int x, int y, int width, int height, ushort[] words);
    /// <summary>80028470(4, 0) + 800295d8: directory-4 file <paramref name="number"/> in the engine's numbering.</summary>
    byte[] ReadFieldFile(int number);
    /// <summary>80028530 and its neighbours: word <paramref name="index"/> of the disc's directory table (sector 40, read
    /// to [8004fdf4] at boot; 61 halfwords). Word 60 (+0x78) is the disc number (1 or 2).</summary>
    int DirectoryWord(int index);
    /// <summary>80070340(tim, x, y, clut x, clut y, clut w, clut h): the TIM's pixels to (x, y); its CLUT to (clut x, clut y)
    /// unless clut y is -1 (its own place), a non-zero clut w / h replacing its size.</summary>
    void UploadTim(byte[] file, int x, int y, int clutX, int clutY, int clutWidth, int clutHeight);
    /// <summary>fe 1b (8008b5d4): every textured triangle and quad of the actor's model, in both primitive buffers, adds
    /// <paramref name="du"/> / <paramref name="dv"/> to its texel u / v bytes (wrapping inside the 256-texel page).</summary>
    void ShiftModelTexture(int actor, int du, int dv);
    /// <summary>fe 80 / fe 81 / fe 82 changed the background words of <see cref="Pictures"/>.</summary>
    void BackgroundPictureChanged(FieldBackgroundChange change);

    // ---- particles (FieldInterpreter.Particles.cs) -----------------------------------------------------------------

    /// <summary>The emitter templates and selection words (800b02cc.., 800b2374..800b2384).</summary>
    FieldParticles Particles { get; }
    /// <summary>fe 96 (800a99a8): a group owned by <paramref name="actor"/> starts from the eight templates (retail
    /// copies them; nothing starts when all 64 groups run).</summary>
    void StartParticles(int actor);
    /// <summary>fe 97 (800a98e8): the actor's groups stop emitting; a non-zero <paramref name="mode"/> also ends their
    /// live particles.</summary>
    void StopParticles(int actor, int mode);

    // ---- battle requests (FieldInterpreter.Battle.cs) ---------------------------------------------------------------

    /// <summary>A battle launch (71 / fe 84): 8005954c = the scripted entry mode (800b2356), 80059508 = <paramref name="formation"/>,
    /// 800594f8 = 0, 800adb88 = 1; with <paramref name="destination"/> (fe 84, 800adb18 = 1) the battle returns to that field.</summary>
    void RequestBattle(int formation, FieldBattleReturn? destination);
    /// <summary>fe b8: the encounter (800b2355) or scripted (800b2356) battle entry mode.</summary>
    void SetBattleEntryMode(bool scripted, int mode);
    // ---- campaign words ([8005a39c] + offset), the one campaign state ----
    /// <summary>+0x1924 (s32): the gold 8f / 90 change.</summary>
    int Gold { get; set; }
    /// <summary>79 / 7a: each of the eleven character records gets its HP (+0x4c = +0x4e) or EP (+0x50 = +0x52) back.</summary>
    void RestoreCharacters(bool ether);
    /// <summary>fe a4: each of the 20 Gear records gets its HP (+0x60 = +0x64, u32) and fuel (+0x38 = +0x3a, u16) back.</summary>
    void RestoreGears();
    /// <summary>Gear record +0x60 (u32): the Gear's HP (feac takes damage from it).</summary>
    long GearHp(int gear);
    void SetGearHp(int gear, long hp);
    /// <summary>+0x1d30 (u16): the recruited bits (bits 0..10 the characters, 11 the field guest) ba / bb set and clear.</summary>
    int RecruitedBits { get; set; }
    /// <summary>+0x1d32 (u16): the party frame bits fe 3a / fe 3b set and clear (XenoWorld.PartyFrameMask).</summary>
    int PartyFrameBits { get; set; }
    /// <summary>+0x2318 (u16): one bit per character that may not leave the party (fe 9f sets and clears them; party
    /// organisation refuses to move a locked one, 801cab48).</summary>
    int PartyLockBits { get; set; }
    /// <summary>800b217a (u16): the pad buttons the field reads (d5 writes it raw; 80074754 masks the held, pressed and
    /// repeat words with it). 0xffff at field entry.</summary>
    int ButtonMask { get; set; }
    /// <summary>Campaign +0x1834 (u16): the world map's travel flags (fe bc writes them; XenoWorld.WorldMap.Flags).</summary>
    int TravelFlags { get; set; }
    /// <summary>Campaign +0x182c + 2 * index (u16, index 0..3): the saved Yggdrasil x, y, z and heading the world map
    /// arrives at (fe ba writes them; XenoWorld.WorldMap.YggdrasilX..YggdrasilHeading).</summary>
    int SavedYggdrasil(int index);
    void SetSavedYggdrasil(int index, int value);
    /// <summary>Campaign +0x16da + 0x20 * character (u16): the character's Gear command flags (fe de sets bits; the battle
    /// command menu reads them; CharacterState.GearCommandFlags).</summary>
    int GearCommandFlags(int character);
    void SetGearCommandFlags(int character, int flags);
    /// <summary>fe a1: character record +0xa0 (s8), the character's Gear.</summary>
    void AssignGear(int character, int gear);
    /// <summary>The inventory banks (category 0..4: ids / counts at +0x2026 / +0x1f90 (150), +0x1d9c / +0x1d38 (100), +0x1ec8 /
    /// +0x1e00 (200), +0x2120 / +0x20bc (100), +0x221a / +0x2184 (150)): the slot count, one slot's (id, count), a slot written.</summary>
    /// <summary>Character record +0x4c (u16): the character's HP (7b lowers it).</summary>
    int CharacterHp(int character);
    void SetCharacterHp(int character, int hp);
    /// <summary>Character record +0x77 / +0x78 (bytes): the body weight and the weight added to it (fe 69 reads, fe 6b writes +0x78).</summary>
    (int Base, int Extra) CharacterWeight(int character);
    void SetCharacterWeightExtra(int character, int extra);
    int ItemSlots(int category);
    (int Item, int Count) ItemSlot(int category, int index);
    void SetItemSlot(int category, int index, int item, int count);
    /// <summary>Character record +0x50 / +0x52 (u16): the character's EP and maximum EP (7c / 7e add, fe b4 reads).</summary>
    int CharacterEp(int character);
    int CharacterMaxEp(int character);
    void SetCharacterEp(int character, int ep);
    /// <summary>fe db (80097200): the one character's HP (+0x4c = +0x4e) and EP (+0x50 = +0x52) are restored.</summary>
    void RestoreCharacter(int character);
    /// <summary>fe d0 (8008764c): character record <paramref name="destination"/> (0xa4 bytes at +0x26c, and its 0x20-byte
    /// record at +0x16c0) becomes a copy of <paramref name="source"/>'s; for destination 9 / 10 +0x22b6 gains 0x2000 / 0x1000
    /// (XenoWorld.OverwriteCharacter).</summary>
    void OverwriteCharacter(int source, int destination);
    /// <summary>fe e1 (80087580): Gear record <paramref name="destination"/> (0xa4 bytes at +0x978) becomes a copy of
    /// <paramref name="source"/>'s.</summary>
    void OverwriteGear(int source, int destination);
    /// <summary>+0x22b6 bit 0x4000 (fe d1 sets it): the advanced deathblow rules (XenoWorld.AdvancedDeathblows).</summary>
    bool AdvancedDeathblows { get; set; }
    /// <summary>The executable's game clock (94 / 95): the mode word 8004f328 and the field-frame counter 8004f318
    /// (XenoWorld.ClockMode / ClockTicks).</summary>
    int ClockMode { get; set; }
    int ClockTicks { get; set; }
    /// <summary>800b2354 (byte, fe d9): nonzero makes the pad use the second direction table (<see cref="AlternatePadDirections"/>).</summary>
    int ControlsReversed { get; set; }
    /// <summary>Campaign +0x1844 / +0x1846: the Thames position (fe d5 reads it); +0x184e / +0x1852: the second drifting map
    /// object's position (fe d6 reads it). XenoWorld.WorldMap.</summary>
    int ThamesX { get; }
    int ThamesZ { get; }
    int DriftX { get; }
    int DriftZ { get; }
    /// <summary>fe bf (80087848): the six bytes 8005061c..80050621 for the Battling program (kernel module 4); the field
    /// main loop leaves for it (800adbe8 = 0).</summary>
    void RequestBattling(int launch, int rule, int playerGear, int opponentGear, int rounds, int level);
    /// <summary>80050622: the Battling program's result byte (fe c0 reads it).</summary>
    int BattlingResult { get; }
    /// <summary>800a0524 (8007409c / 80074078): <paramref name="actor"/>'s drawing matrix (field entity +0xc..+0x1c) becomes
    /// a copy of <paramref name="from"/>'s.</summary>
    void CopyActorMatrix(int actor, int from);
    /// <summary>fe 9e changed the draw environments' clip rectangle (<see cref="FieldScreen.ClipX"/>..).</summary>
    void ScreenClipChanged();
    /// <summary>800594d0, the result byte: a battle's result, the load screen's (0 New Game, 2 a save was loaded; read by
    /// 800799d4 after module 7), 0 when a menu module starts (80079e30). 800a314c publishes it as variable 0x46 every
    /// record step (XenoWorld.ResultByte).</summary>
    int ResultByte { get; set; }
    /// <summary>8005941c (u16): the battle overlay adds one to it (800720c8); 800a3100 publishes it as variable 0x44
    /// (XenoWorld.BattleCounter).</summary>
    int BattleCounter { get; }
    /// <summary>[8005a39c]+0x1930: the save record's 0x200 campaign words (XenoWorld.Variables). The field runs on its own bank
    /// (<see cref="FieldVariableBank"/>, 800c3a68), loaded from these at field init (80070b94) and copied into them by
    /// the record step (800a31a8); fe 56 and 800a30fc read and write +0x1932 / +0x1938 (variables 2 and 8) here.</summary>
    ScriptVariables RecordVariables { get; }
    /// <summary>The play-time bytes the vertical-blank step 80035e44 counts: hours 80059484, minutes 80059420, seconds
    /// 80059418 (XenoWorld.PlayClock); 800a336c publishes them as variables 0xc and 0xe.</summary>
    (int Hours, int Minutes, int Seconds) PlayClock { get; }
}

/// <summary>Which background words an opcode changed: the panorama (fe 80), its anchor (fe 81) or the gradient (fe 82).</summary>
public enum FieldBackgroundChange { Panorama, Anchor, Gradient }

/// <summary>Where a battle returns to instead of resuming the field that launched it (fe 84: 8004f34c and variable 2).</summary>
public readonly record struct FieldBattleReturn(int Field, int Entry);

/// <summary>The arguments of 80076ac0 after the actor: VRAM slot, sprite-bank member, CLUT bank, CLUT x, and the two
/// trailing words (0x80 and 0/1 at every caller read so far).</summary>
public readonly record struct FieldSpriteSetup(int VramSlot, int BankMember, int ClutBank, int ClutX, int Scale, int Mode);

/// <summary>A minimal host with no engine behind it (every actor scheduled, nothing suspended): for scripts and tests that only use the interpreter's own opcodes.</summary>
public class UnboundFieldHost : IFieldHost
{
    public virtual bool WriteOutsideVariables(int offset, int value) => false;
    public virtual bool ReadOutsideVariables(int offset, bool unsigned, out int value) { value = 0; return false; }
    public virtual void RestorePartySpriteBanks(bool stageParty = false) { }
    public virtual void PreparePartySpriteBanks(bool force = false) { }
    private readonly int[] _party;
    public UnboundFieldHost(params int[] party) { _party = party.Length == 3 ? party : [0xff, 0xff, 0xff]; }
    public FieldMovie Movie { get; } = new();
    /// <summary>The last 1f8000aa the model-surface collision wrote (<see cref="IFieldHost.SurfaceScratch"/>), or null.</summary>
    public int? ScratchY;
    public virtual void SurfaceScratch(int y) => ScratchY = y;
    public virtual bool FirstActorOnly => Movie.State == 1;
    public virtual bool PartyActorsSuspended { get; set; }
    public int PartyPlacing { get; set; }
    public virtual int PartyActor(int slot) => _party[slot];
    public int Buttons { get; set; }
    public int AccumulatedButtons { get; set; }
    public readonly System.Collections.Generic.List<(int Actor, FieldSpriteSetup Setup)> Sprites = new();
    public virtual void ActorSprite(int actor, in FieldSpriteSetup setup) => Sprites.Add((actor, setup));
    public FieldDialogueWindows DialogueWindows { get; } = new();
    public bool DialogueSuppressed { get; set; }
    public byte[] PortraitFiles { get; set; } = new byte[0x200];
    public readonly System.Collections.Generic.List<(int Slot, int Portrait, int File, int Second)> Uploads = new();
    public virtual void UploadPortrait(int slot, int portrait, int file, int second) => Uploads.Add((slot, portrait, file, second));
    public (int X, int Y) ScreenPoint;
    public virtual (int X, int Y) ActorScreenPoint(int actor, int lift) => lift == 0 && ScreenX.TryGetValue(actor, out int x) ? (x, 0) : ScreenPoint;
    public byte[] DialogueBlock { get; set; } = [];
    public byte[] TriggerBlock { get; set; } = [];
    public readonly System.Collections.Generic.List<FieldDialogueRequest> Opened = new();
    public virtual void OpenDialogueWindow(in FieldDialogueRequest request) => Opened.Add(request);
    public (int Mode, int Ticks) Transition = (0, 8);
    public virtual void DialogueTransition(int mode, int ticks) => Transition = (mode, ticks < 0 ? Transition.Ticks : ticks);
    public RecordingFieldSound RecordedSound { get; } = new();
    public virtual IFieldSound Sound => RecordedSound;
    public bool DiscBusy { get; set; }
    /// <summary>Per-actor screen x for lift 0 (the positional-sound oracle supplies it).</summary>
    public readonly System.Collections.Generic.Dictionary<int, int> ScreenX = new();
    /// <summary>800adbdc in <see cref="Control"/> (one word for every family).</summary>
    public bool FieldRunning { get => Control.Running != 0; set => Control.Running = value ? -1 : 0; }

    /// <summary>Host calls in order, as "name(arguments)" (tests compare them with the retail routines' calls).</summary>
    public readonly System.Collections.Generic.List<string> Calls = new();
    public readonly System.Collections.Generic.Dictionary<int, FieldActor> Actors = new();
    public virtual FieldActor Actor(int actor) => Actors.TryGetValue(actor, out var found) ? found : Actors[actor] = new FieldActor();
    /// <summary>Each animation start the interpreter hands over (ActorChange.Animation), with the +0xe8 it named.</summary>
    public readonly System.Collections.Generic.List<(int Actor, int Animation)> AnimationStarts = new();
    public virtual void ActorChanged(int actor, ActorChange change) { if (change == ActorChange.Animation) AnimationStarts.Add((actor, Actor(actor).Animation)); }
    /// <summary>The drawn object each actor holds (field entity +4), by the actor that held it first.</summary>
    public readonly int[] DrawnObjects = System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Range(0, 64));
    /// <summary>Field entity +4 exchanged: the actors' object indices and the object words (FieldActor.Model) they reach.</summary>
    public virtual void SwapDrawnObjects(int actor, int other)
    {
        (DrawnObjects[actor], DrawnObjects[other]) = (DrawnObjects[other], DrawnObjects[actor]);
        Actor(actor).SwapDrawnObject(Actor(other));
    }
    public virtual void SpriteBlend(int actor, int mode) => Calls.Add($"blend({actor},{mode})");
    public virtual void SpritePages(int actor, (int X, int Y)[] pages) => Calls.Add($"pages({actor}{string.Concat(System.Linq.Enumerable.Select(pages, page => $",{page.X},{page.Y}"))})");
    /// <summary>The travel record word +0x0c of each actor's drawn object.</summary>
    public readonly System.Collections.Generic.Dictionary<int, int> Signals = new();
    public virtual int SpriteSignal(int actor) => Signals.TryGetValue(actor, out int signal) ? signal : 0;
    public virtual void ClearSpriteSignal(int actor) => Signals[actor] = 0;
    public virtual int? TravelSignal(int actor) => SpriteSignal(actor);
    /// <summary>80035db0 calls (the landing's pad reset).</summary>
    public int PadResets;
    public virtual void ResetPad() => PadResets++;
    /// <summary>8009e574's placement: recorded, and the position becomes (x, the height of the actor's layer, z) from <see cref="Surfaces"/>.</summary>
    public virtual void PlaceActor(int actor, int x, int z)
    {
        Calls.Add($"place({actor},{x},{z})");
        // 8009e574 looks up layers 0..count-2 (800afb54 - 1); an actor on a later layer stands at height 0.
        Positions[actor] = ActorLayer(actor) < WalkLayers - 1 && Surfaces.TryGetValue(ActorLayer(actor), out var surface) ? new(x << 16, surface.Height << 16, z << 16) : new(x << 16, 0, z << 16);
    }
    public virtual void SetActorHeight(int actor, int y)
    {
        Calls.Add($"height({actor},{y})");
        if (Positions.TryGetValue(actor, out var at)) Positions[actor] = at with { Y = y << 16 };   // 8009e810: +0x24 = y << 16
    }
    public System.Func<int, int> Overlay = static _ => throw new System.InvalidOperationException("The test host has no field overlay.");
    public virtual int OverlayHalf(int address) => Overlay(address);
    // The campaign words as plain memory (the retail oracle compares them).
    public int Gold { get; set; }
    public readonly int[] Hp = new int[11], MaxHp = new int[11], Ep = new int[11], MaxEp = new int[11], Gears = new int[11];
    public readonly long[] GearHp = new long[20], GearMaxHp = new long[20]; public readonly int[] GearFuel = new int[20], GearMaxFuel = new int[20];
    long IFieldHost.GearHp(int gear) => GearHp[gear];
    public virtual void SetGearHp(int gear, long hp) => GearHp[gear] = hp;
    public virtual void RestoreGears() { for (int id = 0; id < 20; id++) { GearHp[id] = GearMaxHp[id]; GearFuel[id] = GearMaxFuel[id]; } }
    public virtual void RestoreCharacters(bool ether) { for (int id = 0; id < 11; id++) if (ether) Ep[id] = MaxEp[id]; else Hp[id] = MaxHp[id]; }
    public int RecruitedBits { get; set; }
    public int PartyFrameBits { get; set; }
    public int PartyLockBits { get; set; }
    public int ButtonMask { get; set; } = 0xffff;
    public int TravelFlags { get; set; }
    public readonly int[] Yggdrasil = new int[4];
    public int SavedYggdrasil(int index) => Yggdrasil[index];
    public virtual void SetSavedYggdrasil(int index, int value) => Yggdrasil[index] = value & 0xffff;
    public virtual void AssignGear(int character, int gear) => Gears[character] = (sbyte)gear;
    public readonly int[] CommandFlags = new int[11];
    public int GearCommandFlags(int character) => CommandFlags[character];
    public virtual void SetGearCommandFlags(int character, int flags) => CommandFlags[character] = flags & 0xffff;
    public static readonly int[] BankSizes = [150, 100, 200, 100, 150];
    public readonly (int Item, int Count)[][] Items = System.Array.ConvertAll(BankSizes, size => new (int, int)[size]);
    public int ItemSlots(int category) => Items[category].Length;
    public int CharacterHp(int character) => Hp[character];
    public readonly int[] WeightBase = new int[11], WeightExtra = new int[11];
    public (int Base, int Extra) CharacterWeight(int character) => (WeightBase[character], WeightExtra[character]);
    public virtual void SetCharacterWeightExtra(int character, int extra) => WeightExtra[character] = extra & 0xff;
    public virtual void SetCharacterHp(int character, int hp) => Hp[character] = hp & 0xffff;
    public (int Item, int Count) ItemSlot(int category, int index) => Items[category][index];
    public virtual void SetItemSlot(int category, int index, int item, int count) => Items[category][index] = (item, count);
    public readonly int[] Characters = [0xff, 0xff, 0xff];
    public virtual int PartyCharacter(int slot) => Characters[slot];
    public virtual void SetPartyActor(int slot, int actor) { _party[slot] = actor; Calls.Add($"party({slot},{actor})"); }
    public int ControlledActor { get; set; } = -1;
    public bool PartyGearGraphics { get; set; }
    public int PartyGearMode { get; set; }
    public readonly bool[] InGear = new bool[3];
    public virtual bool PartySlotInGear(int slot) => InGear[slot];
    public virtual void PartyMemberSprite(int actor, int character, int slot, int clutBank = 1) => Calls.Add(clutBank == 1 ? $"member({actor},{character},{slot})" : $"member({actor},{character},{slot},{clutBank})");
    public virtual void AbsentPartyMember(int actor) => Calls.Add($"absent({actor})");
    /// <summary>8006fabc + 4*slot: the drawing file each party slot holds (0xff none).</summary>
    public readonly int[] Drawings = [0xff, 0xff, 0xff];
    public virtual void JoinParty(int slot, int character) { Characters[slot] = character; InGear[slot] = false; }
    public virtual void LeaveParty(int slot)
    {
        for (int index = slot; index < 2; index++) { Characters[index] = Characters[index + 1]; InGear[index] = InGear[index + 1]; Drawings[index] = Drawings[index + 1]; }
        Characters[2] = 0xff; InGear[2] = false; Drawings[2] = 0xff;
    }
    public virtual void FreeActorFile(int actor) => Calls.Add($"free_file({actor})");
    public virtual void ActorTilt(int actor, int axis, int angle) => Actor(actor).Tilt = (ushort)angle;
    public virtual int CharacterGear(int character) => Gears[character] & 0xff;   // the s8 +0xa0 of the eleven records (AssignGear)
    public virtual void ReadPartyDrawing(int slot, int drawing) { Drawings[slot] = drawing; Calls.Add($"read-drawing({slot},{drawing})"); }
    public virtual void BindPartyDrawing(int slot) => Calls.Add($"bind-drawing({slot})");
    /// <summary>Object positions (field entity +0x20..+0x28 &gt;&gt; 16); an object not listed stands at 0.</summary>
    public readonly System.Collections.Generic.Dictionary<int, Fixed3> ObjectPositions = new();
    public virtual void RecreateActor(int actor) { Layers[actor] = 0; Positions[actor] = ObjectPositions.TryGetValue(actor, out var at) ? at : default; Calls.Add($"recreate({actor})"); }
    /// <summary>8008d380: position and layer of the leader.</summary>
    public virtual void PlaceAtActor(int actor, int leader)
    {
        Calls.Add($"place-at({actor},{leader})");
        if (Positions.TryGetValue(leader, out var at)) Positions[actor] = at;
        Layers[actor] = Layers.TryGetValue(leader, out int layer) ? layer : 0;
    }
    public virtual (int Camera, int Facing)? PlaceAtEntry(int actor, int entry) { Calls.Add($"entry({actor},{entry})"); return null; }
    public bool IdleMarksSuppressed { get; set; }
    /// <summary>800b2176 in <see cref="Control"/>.</summary>
    public bool PlayerControlHeld { get => Control.PlayerHold != 0; set => Control.PlayerHold = value ? -1 : 0; }
    public int LaunchTicks { get; set; }
    public int LaunchCounter { get; set; }
    public virtual void SetLaunch(int enabled, int animation, int ticks) { LaunchEnabled = enabled; LaunchAnimation = animation; LaunchTicks = ticks; LaunchCounter = 0; }
    public FieldEncounters Encounters { get; set; } = new();
    public bool MusicStreaming { get; set; }
    public bool FieldLoopRunning { get; set; } = true;
    /// <summary>Records the request; the field no longer runs (800adbdc = 0).</summary>
    public virtual void StartEncounter(int formation) { Control.Running = 0; Calls.Add($"encounter({formation})"); }
    public bool AlternatePadDirections { get => ControlsReversed != 0; set => ControlsReversed = value ? 1 : 0; }
    public int ControlsReversed { get; set; }
    public int CharacterEp(int character) => Ep[character];
    public int CharacterMaxEp(int character) => MaxEp[character];
    public virtual void SetCharacterEp(int character, int ep) => Ep[character] = ep & 0xffff;
    public virtual void RestoreCharacter(int character) { Hp[character] = MaxHp[character]; Ep[character] = MaxEp[character]; }
    /// <summary>The plain-memory campaign: the compared words of a record copy (HP, EP, Gear, weights; the command word).</summary>
    public virtual void OverwriteCharacter(int source, int destination)
    {
        Hp[destination] = Hp[source]; MaxHp[destination] = MaxHp[source]; Ep[destination] = Ep[source]; MaxEp[destination] = MaxEp[source];
        Gears[destination] = Gears[source]; WeightBase[destination] = WeightBase[source]; WeightExtra[destination] = WeightExtra[source]; CommandFlags[destination] = CommandFlags[source];
        Flags22B6 |= destination switch { 9 => 0x2000, 10 => 0x1000, _ => 0 };
    }
    public virtual void OverwriteGear(int source, int destination)
    {
        GearHp[destination] = GearHp[source]; GearMaxHp[destination] = GearMaxHp[source]; GearFuel[destination] = GearFuel[source]; GearMaxFuel[destination] = GearMaxFuel[source];
    }
    /// <summary>Campaign +0x22b6 as plain memory.</summary>
    public int Flags22B6;
    public bool AdvancedDeathblows { get => (Flags22B6 & 0x4000) != 0; set => Flags22B6 = value ? Flags22B6 | 0x4000 : Flags22B6 & ~0x4000; }
    public int ClockMode { get; set; } = 0xff;
    public int ClockTicks { get; set; }
    public int ThamesX { get; set; }
    public int ThamesZ { get; set; }
    public int DriftX { get; set; }
    public int DriftZ { get; set; }
    /// <summary>8005061c..80050621 as the last fe bf stored them.</summary>
    public readonly int[] BattlingBytes = new int[6];
    public virtual void RequestBattling(int launch, int rule, int playerGear, int opponentGear, int rounds, int level)
    {
        BattlingBytes[0] = launch & 0xff; BattlingBytes[1] = rule & 0xff; BattlingBytes[2] = playerGear & 0xff; BattlingBytes[3] = opponentGear & 0xff; BattlingBytes[4] = rounds & 0xff; BattlingBytes[5] = level & 0xff;
        Calls.Add($"battling({string.Join(',', BattlingBytes)})");
    }
    public int BattlingResult { get; set; }
    public virtual void ScreenClipChanged() => Calls.Add("clip");
    public int ResultByte { get; set; }
    public int BattleCounter { get; set; }
    public ScriptVariables RecordVariables { get; set; } = new(0, FieldVariableBank.Split);
    public (int Hours, int Minutes, int Seconds) PlayClock { get; set; }
    public virtual void CopyActorMatrix(int actor, int from) => Calls.Add($"matrix({actor},{from})");
    public virtual void StopMotion(int actor) => Calls.Add($"stop({actor})");
    public virtual void MoveActorTo(int actor, Fixed3 position) => Positions[actor] = position;
    public virtual void FaceDirection(int actor, int direction) => Calls.Add($"face({actor},{direction})");
    public System.Func<int, int, int> Atan2 = static (_, _) => throw new System.InvalidOperationException("The test host has no ratan2 table.");
    public virtual int Ratan2(int a, int b) => Atan2(a, b);
    /// <summary>Surface heights per layer (the jump oracle supplies them); a layer without one is off the surface.</summary>
    public readonly System.Collections.Generic.Dictionary<int, (int Triangle, int Height)> Surfaces = new();
    public virtual int SurfaceAt(int layer, int x, int z, out int height)
    {
        Calls.Add($"surface({layer},{x},{z})");
        var found = Surfaces.TryGetValue(layer, out var surface) ? surface : (-1, 0);
        height = found.Item2; return found.Item1;
    }
    public int WalkLayers { get; set; } = 1;
    /// <summary>The walk surface's material table (800afb20).</summary>
    public readonly System.Collections.Generic.Dictionary<int, uint> MaterialTable = new();
    public virtual void SetSurfaceMaterial(int material, int part, int value) => MaterialTable[material] = MaterialWord(System.Collections.Generic.CollectionExtensions.GetValueOrDefault(MaterialTable, material), part, value);
    /// <summary>800924d4's change of one word.</summary>
    public static uint MaterialWord(uint word, int part, int value) => part switch
    {
        0 => (word & 0xffffff00) | (uint)value,
        1 => (word & 0xffff00ff) | (uint)(value << 8),
        2 => (word & 0xff00ffff) | (uint)(value << 16),
        3 => (word & 0x00ffffff) | (uint)(value << 24),
        _ => word,
    };
    public readonly System.Collections.Generic.Dictionary<int, int> Layers = new();
    public virtual void SetActorLayer(int actor, int layer) => Layers[actor] = layer;
    public readonly System.Collections.Generic.Dictionary<int, bool> Visible = new();
    public readonly System.Collections.Generic.Dictionary<int, int> Materials = new();
    public virtual int SurfaceMaterial(int actor) => System.Collections.Generic.CollectionExtensions.GetValueOrDefault(Materials, actor);
    public readonly System.Collections.Generic.Dictionary<int, int> MaterialIndexes = new();
    public virtual int SurfaceMaterialIndex(int actor) => System.Collections.Generic.CollectionExtensions.GetValueOrDefault(MaterialIndexes, actor);
    /// <summary>Walks recorded as "walk(actor,x,y,z)"; <see cref="Blocked"/> actors cannot move.</summary>
    public readonly System.Collections.Generic.HashSet<int> Blocked = new();
    public readonly System.Collections.Generic.Dictionary<int, (int X, int Y, int Z)> Normals = new();
    public virtual (int X, int Y, int Z) SurfaceNormal(int actor) => System.Collections.Generic.CollectionExtensions.GetValueOrDefault(Normals, actor);
    public virtual void SetSurfaceNormal(int actor, (int X, int Y, int Z) normal) => Normals[actor] = normal;
    public int MoveMask { get; set; } = 0xffff;
    public int LaunchEnabled { get; set; }
    public int LaunchAnimation { get; set; } = 3;
    public int SurfacePushScale { get; set; } = 0x1000;
    public int SurfacePushHeading { get; set; }
    public virtual bool WalkActor(int actor, ref Fixed3 step, int? elevation = null) { Calls.Add($"walk({actor},{step.X},{step.Y},{step.Z})"); return !Blocked.Contains(actor); }
    /// <summary>Records "commit(actor,x,y,z,elevation)"; the position takes the velocity (+0x20 += +0x30) and the elevation.</summary>
    public virtual void CommitActor(int actor, Fixed3 velocity, int? elevation)
    {
        Calls.Add($"commit({actor},{velocity.X},{velocity.Y},{velocity.Z},{elevation?.ToString() ?? "-"})");
        if (!Positions.TryGetValue(actor, out var at)) return;
        at = new(unchecked(at.X + velocity.X), unchecked(at.Y + velocity.Y), unchecked(at.Z + velocity.Z));
        Positions[actor] = elevation is int y ? at with { Y = y << 16 } : at;
    }
    public int PressedButtons { get; set; }
    public virtual int ActorLayer(int actor) => System.Collections.Generic.CollectionExtensions.GetValueOrDefault(Layers, actor);
    public bool PlayerControlTicked { get; set; }
    public FieldMenus Menus { get; } = new();
    public virtual void ActorVisible(int actor, bool visible) => Visible[actor] = visible;
    public virtual void SetDrawnPosition(int actor, int? x, int? y, int? z) => Calls.Add($"drawn({actor},{x?.ToString() ?? "-"},{y?.ToString() ?? "-"},{z?.ToString() ?? "-"})");
    public virtual void ActorRig(int actor, int slot, int resource) => Calls.Add($"rig({actor},{slot},{resource})");
    public virtual void StartRigAnimation(int slot, int animation) => Calls.Add($"rig_animation({slot},{animation})");
    public virtual void RemoveRig(int slot) => Calls.Add($"rig_remove({slot})");
    public readonly System.Collections.Generic.Dictionary<(int Slot, int Offset), int> RigWords = new();
    public virtual int RigWord(int slot, int offset) => RigWords.TryGetValue((slot, offset), out int word) ? word : throw new System.InvalidOperationException($"Gear slot {slot} has no controller word +0x{offset:x}.");
    public virtual void ReadActorFile(int actor, int file) => Calls.Add($"read_file({actor},{file})");
    public virtual void BindActorFile(int actor) => Calls.Add($"bind_file({actor})");
    public virtual void PauseRig(int slot) => Calls.Add($"rig_pause({slot})");
    public virtual void BoardGear(int slot) { InGear[slot] = true; Calls.Add($"board({slot})"); }
    public virtual void LeaveGear(int slot) { InGear[slot] = false; Calls.Add($"leave({slot})"); }
    /// <summary>8004f34c in <see cref="Control"/>.</summary>
    public int CurrentField { get => Control.Field; set => Control.Field = value; }
    public FieldCamera Camera { get; } = new();
    public readonly System.Collections.Generic.List<CameraChange> CameraChanges = new();
    public virtual void CameraChanged(CameraChange change) => CameraChanges.Add(change);
    public Xeno.Disc.FieldWalkmesh? Walkmesh { get; set; }
    /// <summary>Entity +0x72 per actor; an actor without one reads its position's integer y.</summary>
    public readonly System.Collections.Generic.Dictionary<int, int> WalkHeights = new();
    public virtual int ActorWalkHeight(int actor) => WalkHeights.TryGetValue(actor, out int height) ? height : ActorPosition(actor).Y >> 16;
    public FieldScreen Screen { get; } = new();
    public virtual FieldControl Control { get; } = new();
    /// <summary>The kernel generator's seed (8005a1fc).</summary>
    public Xeno.Battling.BattlingRandom Random;
    public virtual int KernelRandom() => Random.Next();
    public bool FieldBusy { get; set; }
    public int FieldChanges;
    public virtual void FieldChangeRequested() => FieldChanges++;
    public FieldLighting Lighting { get; } = new();
    public virtual void LightingChanged(bool fog) { }
    public bool MenuDisabled { get; set; }
    public bool CompassHidden { get; set; }
    public virtual void ScreenChanged(int layer) { }
    public virtual void BackgroundChanged() { }
    public virtual void ScreenWarpChanged(ScreenWarpChange change) { }
    public readonly System.Collections.Generic.Dictionary<int, Fixed3> Positions = new();
    public virtual bool TryActorPosition(int actor, out Fixed3 position) => Positions.TryGetValue(actor, out position);
    public virtual Fixed3 ActorPosition(int actor) => Positions.TryGetValue(actor, out var position) ? position : throw new System.ArgumentOutOfRangeException(nameof(actor), $"Actor {actor} has no position.");
    public FieldPictures Pictures { get; } = new();
    /// <summary>VRAM calls in order, as libgpu receives them (rectangles s16, MoveImage targets u16).</summary>
    public readonly System.Collections.Generic.List<string> VramCalls = new();
    public virtual void MoveImage(int x, int y, int width, int height, int dx, int dy) => VramCalls.Add($"move({(short)x},{(short)y},{(short)width},{(short)height},{dx & 0xffff},{dy & 0xffff})");
    public virtual void ClearImage(int x, int y, int width, int height, int red, int green, int blue) => VramCalls.Add($"clear({(short)x},{(short)y},{(short)width},{(short)height},{red},{green},{blue})");
    /// <summary>StoreImage returns the rectangle's words from <see cref="Stored"/> (zeros when unset).</summary>
    public System.Func<int, int, int, int, ushort[]>? Stored;
    public virtual ushort[] StoreImage(int x, int y, int width, int height) { VramCalls.Add($"store({(short)x},{(short)y},{(short)width},{(short)height})"); return Stored?.Invoke(x, y, width, height) ?? new ushort[System.Math.Max(0, (short)width * (short)height)]; }
    public virtual void LoadImage(int x, int y, int width, int height, ushort[] words) => VramCalls.Add($"load({(short)x},{(short)y},{(short)width},{(short)height})");
    /// <summary>The directory table's words <see cref="DirectoryWord"/> reads (zeros when unset).</summary>
    public short[] Directories = new short[61];
    public virtual int DirectoryWord(int index) => Directories[index] & 0xffff;
    public virtual byte[] ReadFieldFile(int number) { VramCalls.Add($"read({(uint)number})"); return System.BitConverter.GetBytes(number); }
    public virtual void UploadTim(byte[] file, int x, int y, int clutX, int clutY, int clutWidth, int clutHeight) => VramCalls.Add($"tim({System.BitConverter.ToUInt32(file)},{(short)x},{(short)y},{(short)clutX},{(short)clutY},{(short)clutWidth},{(short)clutHeight})");
    public virtual void ShiftModelTexture(int actor, int du, int dv) => VramCalls.Add($"uv({actor},{du & 0xff},{dv & 0xff})");
    public int BackgroundChanges;
    public virtual void BackgroundPictureChanged(FieldBackgroundChange change) => BackgroundChanges++;
    public FieldParticles Particles { get; } = new();
    public virtual void StartParticles(int actor) => Calls.Add($"particles({actor})");
    public virtual void StopParticles(int actor, int mode) => Calls.Add($"particles-stop({actor},{mode})");
    public readonly System.Collections.Generic.List<(int Formation, FieldBattleReturn? Destination)> Battles = new();
    public (int Encounter, int Scripted) EntryModes = (0, 5);
    public virtual void SetBattleEntryMode(bool scripted, int mode) { if (scripted) EntryModes.Scripted = mode & 0xff; else EntryModes.Encounter = mode & 0xff; }
    public virtual void RequestBattle(int formation, FieldBattleReturn? destination) { Battles.Add((formation, destination)); Calls.Add($"battle({formation},{destination?.Field ?? -1},{destination?.Entry ?? -1})"); }
}

/// <summary>What fe 26 / fe 27 did to the screen distortion.</summary>
public enum ScreenWarpChange
{
    /// <summary>fe 26: drawn, its parameters moving to new targets.</summary>
    Started,
    /// <summary>fe 27 0: the parameters run to 0 over the frames, then the distortion ends.</summary>
    Releasing,
    /// <summary>fe 27 2: ends at once.</summary>
    Stopped,
    /// <summary>fe 27 3: ends at once and its buffers are freed (800a47d4).</summary>
    Freed,
}
