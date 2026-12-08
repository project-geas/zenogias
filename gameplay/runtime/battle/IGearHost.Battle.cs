// SPDX-License-Identifier: AGPL-3.0-only
namespace Xeno.Battle;

/// <summary>
/// The battle state the Gear handlers read and change (battle overlay addresses). A field host answers as the field
/// mecha module's copy does (its table maps these opcodes to the no-op continuation 801e5974 or to its own state).
/// </summary>
public partial interface IGearHost
{
    /// <summary>800bf6f8: 80059464 - (800d2d68 != 0); nonzero while the battle's pending message/event state holds the
    /// Gear (02 03 2f 3a wait on it).</summary>
    int Pending() => throw new GearProgramException("The Gear host does not model Pending (800bf6f8).");
    /// <summary>02/03 tail 800ab1d8: 80059464 = 0, 800591ac = 0, then 80080c6c(slot): the slot's action record (800d3278 + slot*38h) +34 = 1, its playback ends
    /// (the battle host acknowledges the playback receipt of that combatant's action).</summary>
    void EndAction(int slot) => throw new GearProgramException("The Gear host does not model EndAction (800ab1d8/80080c6c).");
    /// <summary>04 800ab1fc: loads the Gear effect bundle directory file 800c3530[index] + argument (800284b4/80028470 save
    /// and set the read mode, 800288ec size, 80031bdc buffer, 800295d8 read); returns the bundle kept at +0c.</summary>
    object LoadBundle(int index, int argument) => throw new GearProgramException("The Gear host does not model LoadBundle (800ab1fc).");
    /// <summary>800286cc: a disc read is still in progress (05 6c wait on it).</summary>
    bool DiscBusy() => throw new GearProgramException("The Gear host does not model DiscBusy (800286cc).");
    /// <summary>05: +18 set: the loaded bundle was prepared (its sprite bank at +18).</summary>
    bool BundlePrepared(GearController controller) => throw new GearProgramException("The Gear host does not model BundlePrepared (+18).");
    /// <summary>05 800ab2c4..800ab41c: prepare the loaded bundle (+0c): part 2 kept at +b4, its seds registered
    /// (8003864c/80038428; +63 = 1 when registered), its wds (8002dde4), its sprite bank to +18 (800445d0, 80031f70),
    /// its texture uploaded at (380h,100h)/(0,1d0h) (80022224).</summary>
    void PrepareBundle(GearController controller) => throw new GearProgramException("The Gear host does not model PrepareBundle (800ab2c4).");
    /// <summary>06 800b0060: releases the bundle: its seds unregistered when +63 (8003852c), the buffer freed, +0c/+18 = 0.</summary>
    void ReleaseBundle(GearController controller) => throw new GearProgramException("The Gear host does not model ReleaseBundle (800b0060).");
    /// <summary>07 800ab45c: 8002a498(0) (the CD stream's stop).</summary>
    void StopEffectSounds() => throw new GearProgramException("The Gear host does not model StopEffectSounds (8002a498).");
    /// <summary>The battle camera (800bb7f8..800bcaf8 and the camera tracks 800c3b84..800c3bcc, 800d3354..800d3361) that
    /// 0f and 65..6a drive; the field mecha module's table maps those opcodes to its loop continuation (801e5974).</summary>
    BattleCamera Camera => throw new GearProgramException("The Gear host has no battle camera (0f, 65..6a: 800c3b84.., 800d3354..).");
    /// <summary>800c3e30 (u16): the current action's target mask (bit n = slot n).</summary>
    int Targets => throw new GearProgramException("The Gear host does not model Targets (800c3e30).");
    /// <summary>800c3d40: the slot of the Gear whose action runs.</summary>
    int ActingGear => throw new GearProgramException("The Gear host does not model ActingGear (800c3d40).");
    /// <summary>800d3368[slot]: the slot's Gear controller, null when none.</summary>
    GearController? Gear(int slot) => throw new GearProgramException("The Gear host does not model Gear (800d3368).");
    /// <summary>800c3eb0 + slot*1ch, +0e/+12/+10 (u16): the combatant's home x, y, z.</summary>
    (int X, int Y, int Z) Home(int slot) => throw new GearProgramException("The Gear host does not model Home (800c3eb0).");
    /// <summary>800c3eb4 + slot*1ch (byte): the combatant's station in the arena (60: its rectangle at +100).</summary>
    int Station(int slot) => throw new GearProgramException("The Gear host does not model Station (800c3eb4).");
    /// <summary>800885d0(slot): 800d301c[(800c3eb4[slot*1ch] + 18h) * 4] (61 jumps when nonzero).</summary>
    int StationFlag(int slot) => throw new GearProgramException("The Gear host does not model StationFlag (800885d0).");
    /// <summary>800c4000 + (800c360c - 1) * 48h + slot: the result kind of the current action record for the slot.</summary>
    int ActionResult(int slot) => throw new GearProgramException("The Gear host does not model ActionResult (800c4000).");
    /// <summary>800aa7dc(kind): the kind byte (+2f) of the next action record not f7h (ffh read as feh).</summary>
    int NextActionKind(int kind) => throw new GearProgramException("The Gear host does not model NextActionKind (800aa7dc).");
    /// <summary>800d36b8 (byte): 33 jumps while it is set.</summary>
    bool JumpFlag => throw new GearProgramException("The Gear host does not model JumpFlag (800d36b8).");
    /// <summary>800c48e8 (u16): 3b jumps when the Gear's slot bit is set.</summary>
    int SlotMask => throw new GearProgramException("The Gear host does not model SlotMask (800c48e8).");
    /// <summary>800bf6cc: while an action runs (800c3610) its hit display / damage publication (800bd2e4); 3f and
    /// timeline record 6.</summary>
    void HitCue() => throw new GearProgramException("The Gear host does not model HitCue (800bf6cc).");
    /// <summary>Perfect Works builds, 800acbd0: 3f clears the enemy AI's camera skip byte 800c2048 after the hit cue. A host
    /// without an encounter has none.</summary>
    void ClearCameraSkip() { }
    /// <summary>Perfect Works builds, 800adbf4: 68 does nothing while 800c2048 is set, and clears it.</summary>
    bool TakeCameraSkip() => false;
    /// <summary>u16 at the arena configuration (800658c8) + offset (5a 59: points +47c/+482 per 12-byte entry).</summary>
    int ArenaWord(int offset) => throw new GearProgramException("The Gear host does not model ArenaWord (800658c8).");
    /// <summary>800d39e4: the ability resource (directory 14 entry) the next 73 casts: 71 sets it, as does a mounted actor's
    /// ability preparation record (800b9eac).</summary>
    int AbilityResource { get => throw new GearProgramException("The Gear host does not model AbilityResource (800d39e4)."); set => throw new GearProgramException("The Gear host does not model AbilityResource (800d39e4)."); }
    /// <summary>73: 800b8054(id): 800591b4 = id, 800591b1 = 0; the battle frame then loads the resource and casts it
    /// (800bea8c -> 800b8068: 800b7c34, 800b7e94, 800591b1 = 1).</summary>
    void RequestAbility(int id) => throw new GearProgramException("The Gear host does not model RequestAbility (800b8054).");
    /// <summary>800591b1 (byte): the resource 73 requested is loaded and cast (72 waits on it).</summary>
    bool AbilityCast => throw new GearProgramException("The Gear host does not model AbilityCast (800591b1).");
    /// <summary>74 800bf998: 800d2d4c and 800d36bc count up; at 800d2d4c == 2 800a9ff0(0bh) releases slot 0bh's Gear.</summary>
    void ProgramEnded() => throw new GearProgramException("The Gear host does not model ProgramEnded (800bf998).");
    /// <summary>Sub-timeline records the battle draws (800ae2a4, table 8007075c): type 1 (14h bytes, 800ae34c effect spawn),
    /// 2 (12h, ribbon slot; 6 when disabled), 3/4 (1ch emitter 800a3484; 6 disabled), 5 (8, sound 8003a2e4),
    /// 8 (0ah, target reactions 800aa564/800aa454), 9 (1ch, 800a3640; 6 disabled). The record starts at
    /// <paramref name="offset"/> of <paramref name="data"/>: s16 frame, type byte, then its fields.</summary>
    void TimelineEvent(GearController controller, int type, byte[] data, int offset) => throw new GearProgramException("The Gear host does not model TimelineEvent (800ae2a4).");
    /// <summary>1b / 1c act on the screen slots (battle 800abccc / 800abefc); the field copy's table maps both to 801e5974,
    /// the loop's continuation (two-byte no-ops).</summary>
    bool HasScreenSlots => throw new GearProgramException("The Gear host does not say whether 1b/1c have screen slots (800abccc).");
    /// <summary>Timeline records 3/4, enabled: the emitter starts (battle 800ae854..800ae928: below +10c, 800a32d8 with the
    /// record's bytes; the field copy 801e5fa8 only passes the record).</summary>
    void StartEmitter(GearController controller, int index, int mode, byte[] data, int offset) => throw new GearProgramException("The Gear host does not model StartEmitter (800a32d8).");
    /// <summary>Timeline records 3/4 with an emitter index at or past +10c: 800a3484 stores the halfword -1 at +110 + 70h *
    /// index (battle 800ae824..800ae840; field copy 801e5f88 -> 801e0844), past the emitter block, into whatever the heap
    /// holds there; nothing reads it as an emitter (the sampling loop 800a032c..800a07fc and the start 800ae860 stop at +10c).</summary>
    void StopEmitterPast(GearController controller, int index) => throw new GearProgramException($"Gear {controller.Name}: timeline emitter {index}, past its {controller.Emitters.Length} (+10c): 800a3484 writes -1 at +110 + 70h * {index}, outside the emitter block, and the host does not model the memory there.");
    /// <summary>1a 800abc08 -> 8004495c MoveImage: the VRAM rectangle (x, y, width, height) is copied to (toX, toY).</summary>
    void MoveImage(int x, int y, int width, int height, int toX, int toY) => throw new GearProgramException("The Gear host does not model MoveImage (8004495c).");
    /// <summary>3c 800aca04: 8003a3b8(800ae220(controller, set) + sound, volume 0, ticks): the sound of the Gear's set fades
    /// out (set 0 the resident battle set 8005919c, 1 the Gear's own (+b0 entry 1), 2 the bundle's (+b4 entry 1), 3
    /// 800c4924's).</summary>
    void FadeSound(GearController controller, int set, int sound, int ticks) => throw new GearProgramException("The Gear host does not model FadeSound (800aca04 -> 8003a3b8).");
    /// <summary>800ab898..800ab8d8: the first free controller slot from 13h below 1fh takes <paramref name="clone"/>
    /// (800d3368[slot]); returns the slot.</summary>
    int AddGear(GearController clone) => throw new GearProgramException("The Gear host does not model controller clones (800ab898).");
    /// <summary>800a9ff0's last step: 800d3368[slot] = 0 (the controller and its buffers are freed).</summary>
    void RemoveGear(int slot) => throw new GearProgramException("The Gear host does not model releasing a controller (800a9ff0).");
}
