// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Xeno.Combat;

namespace Xeno.Battle;

/// <summary>
/// A party member boarding its Gear in the middle of a battle: the drawing 800baf48(slot) that both the battle command
/// 800826cc and battle event 39 (801e80f0) run between the Gear row placement (80088490, <see cref="BattleState.PlaceGear"/>)
/// and the mounted state (<see cref="BattleState.Boarded"/>). Retail runs it as one call that steps battle frames itself
/// (800be790); here it advances one step per battle frame while its caller holds.
/// </summary>
public sealed partial class BattlePlayback
{
    private readonly int _enemySet;
    private readonly byte[] _arenaConfiguration;

    /// <summary>800c4924: the identifier of the set the battle event stored there (its own set, [800d3278]+0x818), or null
    /// before one was.</summary>
    public Func<int?>? EventSet;

    /// <summary>The battle's Gear controllers (800d3368), made when the first combatant is mounted (at the start or by a
    /// boarding).</summary>
    private void CreateGears()
    {
        var gears = new BattleGears(_encounter, _disc, _enemySet, _arenaConfiguration, Vm.Terrain!, Camera, Vm.Arctangent!, _random);
        GearAnimationStart = gears.TargetAnimation; gears.Results = GearResult; gears.RecordKind = RecordKind; gears.HitDisplay = GearHits;
        gears.Effects = Vm; gears.CommonSet = Vm.CommonBank; gears.EntryMode = (int)EntryMode;
        // 1a (800abc08): the Gears' MoveImage on the battle's one VRAM.
        gears.VramMove = MoveImage;
        gears.EventSet = () => EventSet?.Invoke();
        // 800c3b7c counts from the battle's start (800a8b48), each battle frame's 800a9a50 (800be89c) whether or not a Gear
        // exists yet.
        gears.StartPulse(_gearFrames);
        Gears = gears;
    }

    /// <summary>Effect subs 46h / 47h / 51h: the ability Gear in slot 0bh of the battle's Gear interpreter (made here when no
    /// combatant is mounted).</summary>
    public void AbilityGear(int sub, int operand, int actorSlot, int targetMask)
    {
        if (Gears == null) CreateGears();
        var gears = Gears!;
        switch (sub)
        {
            case 0x46: gears.LoadAbilityGear(operand); break;
            case 0x47: gears.StartAbilityGear(operand, actorSlot, targetMask); break;
            case 0x51: gears.FreeAbilityGear(); break;
            default: throw new BattleEffectException($"Effect sub {sub:x2} is not an ability Gear routine.");
        }
    }

    /// <summary>800bb350(slot): unless the slot has one, the record of its Gear body in the sprite table 800ccb3c (place, slot
    /// bits, scale, speed scale); the Gear interpreter moves it (<see cref="ReadBodies"/>). 800bb460 stores the resident speed
    /// scale 800591a8 in +82 and 800bb490..800bb4a0 stores 2000h there again; effect children inherit +82 (80023e98..80023ea0), and
    /// their velocities (a6, a3), speed (a0) and gravity (sub 34) scale by it, so a body without it gives every particle a
    /// Gear's ability spawns no motion (a falling particle's 87 then waits for the ground forever).</summary>
    private BattleEffectTask GearBody(int slot)
    {
        if (Bodies[slot] is { } held) return held;
        var body = new BattleEffectTask { Name = $"gear slot {slot}" }; body.Initialize(); body.Slot = slot; body.Set16(0x2c, 0x1000); body.Set16(0x82, 0x2000);
        return Bodies[slot] = body;
    }

    private int _boardSlot = -1, _boardStep;
    private long _boardFrame;
    private BattleEffectTask? _boardSprite;

    /// <summary>
    /// 800baf48(slot), one step per call; true once it has returned. 800bc404(1 &lt;&lt; slot) and 800bc404(0) frame the
    /// camera; 800b8d7c frees the attack bundle (8002a498(0) stops the CD stream: nothing streams here); the slot's sprite
    /// plays animation 16h (800245d8) and the call waits while its +9e is nonzero and +af still 16h, then for the next frame
    /// (80059188); 800badd4 frees the sprite task (800ccb3c / 800ccb68[slot] = 0); two frames; 800bb760 starts the loader
    /// task (800c35d8 += 1): 800bb6e0 -> 800a9540 reads the Gear's files (800c3508 by the entity's Gear byte), 800bb620 ->
    /// 800bb540 sets the Gear up (800a979c, animation 0) and makes its body record (800bb350); the call waits until
    /// 800c35d8 is 0. The CD time of 800a9540 is not modelled (the files are read at once).
    /// </summary>
    public bool Board(int slot)
    {
        if (_boardSlot != slot)
        {
            if (_boardSlot >= 0) throw new BattleEffectException($"800baf48: slot {slot} boards while slot {_boardSlot} is still boarding.");
            var sprite = (uint)slot < 3 ? Sprites[slot] : null;
            if (sprite == null) throw new BattleEffectException($"800baf48: battle slot {slot} has no sprite task to board from (800ccb68).");
            FrameCamera(1 << slot); FrameCamera(0);
            FreeBundle();
            Vm.StartAnimation(sprite, 0x16);
            _boardSlot = slot; _boardStep = 0; _boardSprite = sprite; _boardFrame = Frames;
            return false;
        }
        switch (_boardStep)
        {
            case 0:
                if (_boardSprite!.Wait != 0 && _boardSprite.Animation == 0x16) return false;
                _boardStep = 1; _boardFrame = Frames; return false;
            case 1:
                if (Frames == _boardFrame) return false;
                // 800badd4: the sprite task (800ccb68[slot]) and its children are freed; both table entries become 0.
                _eventDrawings.Remove(_boardSprite!); Vm.Release(_boardSprite!);
                Sprites[slot] = null; Bodies[slot] = null; _attackSets[slot] = null;
                _boardStep = 2; _boardFrame = Frames; return false;
            case 2:
                if (Frames - _boardFrame < 2) return false;
                // 800bb760 -> 800bb6e0 (800a9540) -> 800bb620 -> 800bb540: the Gear set up and started, its body record made.
                if (Gears == null) CreateGears();
                Gears!.Board(slot);
                GearBody(slot);
                _boardStep = 3; return false;
            default:
                _boardSlot = -1; _boardSprite = null;
                return true;
        }
    }
}
