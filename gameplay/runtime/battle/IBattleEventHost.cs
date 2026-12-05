// SPDX-License-Identifier: AGPL-3.0-only
namespace Xeno.Battle;

/// <summary>
/// The engine routines battle event handlers call, one method per retail routine (address in each summary). The
/// battle scene implements it with wol-engine calls; <see cref="BattleEventInterpreter"/> owns everything the
/// handlers keep in the event state ([800d3278]) and the battle's typed owners. Participants are battle slots
/// (801e5a98); gear indices are event actor-state indices (code - 0xf3).
/// </summary>
public interface IBattleEventHost
{
    /// <summary>801e6ce8(message, portrait, flags): opens or drives the battle's one event dialogue window (event state
    /// +0x802) with the style [800d3278]+0x7f6 (<see cref="BattleCinematicState.Dialogue"/>; flags 0 = the style's);
    /// true once it closed, when the routine also copies the defaults 801e9c10 back to the style (801e7160).</summary>
    bool Dialogue(int actor, int message, int portrait, int flags);
    /// <summary>800b39c0(frames, mode, red, green, blue): the battle screen fader (mode 2 = subtractive blend).</summary>
    void Fader(int frames, int mode, int red, int green, int blue);
    /// <summary>800aa384(gear, target mask, action): starts a Gear action; the scene reports its end through
    /// <see cref="BattleEventInterpreter.GearActionFinished"/>.</summary>
    void GearAction(int gear, int targetMask, int action);
    /// <summary>800b8d04 + 800bfba0: retires a finished Gear action's drawing and effect state.</summary>
    void GearActionRetire();
    /// <summary>800aa320(gear, target mask, animation): plays a Gear animation without waiting.</summary>
    void GearAnimation(int gear, int targetMask, int animation);
    /// <summary>8006f94e..8006f954 + 8001ac94: the field the battle returns to (destination, camera yaw, entry, mode).</summary>
    void ReturnDestination(int field, int yaw, int entry, int mode);
    /// <summary>8004fe44..8004fe47, 800d3338 = 1, 80062514: the movie to play (mode | 0x80, file, fade, frames).</summary>
    void Movie(int mode, int file, int fade, int frames);
    /// <summary>800b3658(&amp;{x, y, z}, ticks): scene shake amplitude task.</summary>
    void SceneShake(int x, int y, int z, int ticks);
    /// <summary>801e9958(handle, clip): plays a clip of a bound choreography.</summary>
    void Choreography(int handle, int clip);
    /// <summary>80032e88(resource [801e9c38]+4+asset*4) + 801e9978: binds a choreography to a participant; returns
    /// (resource, handle).</summary>
    (int Resource, int Handle) BindChoreography(int participant, int asset);
    /// <summary>801e9ad4(handle) + 800320e8(resource): removes a bound choreography.</summary>
    void RemoveChoreography(int handle, int resource);
    /// <summary>801e9b2c: restore mode 0 (800bc3f8), camera mode 0 (800bc2f0) and the camera lock 800c37c8 = 1 (the camera
    /// holds its view until a choreography removal 801e9ad4 unlocks it).</summary>
    void ResetCamera();
    /// <summary>801e7de4(volume, ticks): music fade.</summary>
    void MusicFade(int volume, int ticks);
    /// <summary>80039f18(bank &lt;&lt; 16 | sound, volume, pan): bank 0 = the event's own sound bank ([800d3278]+0x818),
    /// otherwise the resident battle bank (80069 19c).</summary>
    void Sound(bool resident, int sound, int volume, int pan);
    /// <summary>8003a2e4(bank &lt;&lt; 16 | sound, volume): changes a playing sound's volume.</summary>
    void SoundVolume(bool resident, int sound, int volume);
    /// <summary>801e80f0: party slot 0 boards its Gear in the middle of the battle (<see cref="Xeno.Combat.BattleEncounter.Mount"/>:
    /// entity, row and drawing state). Retail returns once the boarding's drawing (800baf48) is over, stepping battle frames
    /// itself; false while it still runs (the interpreter holds on the instruction).</summary>
    bool Mount();
    /// <summary>801e9430(participant, animation): plays a sprite animation (negative = ~index in the attack bank).</summary>
    void SpriteAnimation(int participant, int animation);
    /// <summary>801e950c: restarts the sprite's current animation.</summary>
    void SpriteAnimationRestart(int participant);
    /// <summary>801e9550: resets the sprite's animation tick, frame base and flags 2..7.</summary>
    void SpritePlaybackReset(int participant);
    /// <summary>801e95e4 (turn, animation 2, arrival task 800bf73c) or 801e9694 (animation 3): moves a sprite to a point;
    /// its end-of-animation callback reports through <see cref="BattleEventInterpreter.SpriteFinished"/>.</summary>
    void SpriteTravel(int participant, int x, int y, int z, bool turn);
    /// <summary>80085388 ([800c3eac]+0x2da = 0, pending damage records cleared) and 800c4000[target] = damage type:
    /// OP45 does this on every execution, also while it waits.</summary>
    void PrepareScriptedDamage(int target, int damageType);
    /// <summary>801e9894(attacker, target) (face and load the attack drawings, 800286cc loading loop) + 801e9430
    /// (attacker, animation): a scripted attack of a sprite; its end reports through SpriteFinished.</summary>
    void SpriteAttack(int attacker, int target, int animation);
    /// <summary>80085388 + 801e9700(caster, ability) + 801e9760(caster, target): a scripted ability cast.</summary>
    void AbilityCast(int caster, int target, int ability);
    /// <summary>8007ff14(0) / 800800e8(0): the Gear turn setup of slot 0 (cockpit panel and fuel line up) / its close.</summary>
    void PartyStatus(bool open);
    /// <summary>800d3368[slot]+0x35 = 0 for the eleven slots.</summary>
    void ClearSpriteHighlights();
    /// <summary>800b838c(set, clip): plays one clip of a voice set (directory 0x2d).</summary>
    void Voice(int set, int clip);
    /// <summary>8009c0e0(0).</summary>
    void BattleRoutine9c0e0();
}

/// <summary>Default no-op <see cref="IBattleEventHost"/> forwarding each call through <see cref="Note"/> for hosts and tests that override a subset.</summary>
public abstract class BattleEventHostBase : IBattleEventHost
{
    protected virtual void Note(string name) { }
    public virtual bool Dialogue(int actor, int message, int portrait, int flags) { Note("Dialogue"); return true; }
    public virtual void Fader(int frames, int mode, int red, int green, int blue) => Note("Fader");
    public virtual void GearAction(int gear, int targetMask, int action) => Note("GearAction");
    public virtual void GearActionRetire() => Note("GearActionRetire");
    public virtual void GearAnimation(int gear, int targetMask, int animation) => Note("GearAnimation");
    public virtual void ReturnDestination(int field, int yaw, int entry, int mode) => Note("ReturnDestination");
    public virtual void Movie(int mode, int file, int fade, int frames) => Note("Movie");
    public virtual void SceneShake(int x, int y, int z, int ticks) => Note("SceneShake");
    public virtual void Choreography(int handle, int clip) => Note("Choreography");
    public virtual (int Resource, int Handle) BindChoreography(int participant, int asset) { Note("BindChoreography"); return (asset, participant); }
    public virtual void RemoveChoreography(int handle, int resource) => Note("RemoveChoreography");
    public virtual void ResetCamera() => Note("ResetCamera");
    public virtual void MusicFade(int volume, int ticks) => Note("MusicFade");
    public virtual void Sound(bool resident, int sound, int volume, int pan) => Note("Sound");
    public virtual void SoundVolume(bool resident, int sound, int volume) => Note("SoundVolume");
    public virtual bool Mount() { Note("Mount"); return true; }
    public virtual void SpriteAnimation(int participant, int animation) => Note("SpriteAnimation");
    public virtual void SpriteAnimationRestart(int participant) => Note("SpriteAnimationRestart");
    public virtual void SpritePlaybackReset(int participant) => Note("SpritePlaybackReset");
    public virtual void SpriteTravel(int participant, int x, int y, int z, bool turn) => Note("SpriteTravel");
    public virtual void PrepareScriptedDamage(int target, int damageType) => Note("PrepareScriptedDamage");
    public virtual void SpriteAttack(int attacker, int target, int animation) => Note("SpriteAttack");
    public virtual void AbilityCast(int caster, int target, int ability) => Note("AbilityCast");
    public virtual void PartyStatus(bool open) => Note("PartyStatus");
    public virtual void ClearSpriteHighlights() => Note("ClearSpriteHighlights");
    public virtual void Voice(int set, int clip) => Note("Voice");
    public virtual void BattleRoutine9c0e0() => Note("BattleRoutine9c0e0");
}
