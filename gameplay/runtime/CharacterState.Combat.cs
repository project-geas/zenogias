// SPDX-License-Identifier: AGPL-3.0-only
using System;

namespace Xeno;

public sealed partial class CharacterState
{
    // 80097f64..800980ac folds accessory bytes into a party's battle entity. Keep the saved base stats
    // authoritative; native entity writes change only these encounter deltas, retired with the encounter.
    private bool _foldCombatBonuses;
    private int _combatAttackDelta, _combatDefenceDelta, _combatAgilityDelta, _combatEtherDelta,
        _combatEtherDefenceDelta, _combatHitDelta, _combatEvadeDelta;

    public int CombatAttack
    {
        get => !InEncounter ? Attack : unchecked((byte)(Attack + (_foldCombatBonuses ? AttackBonus + (FoldDrives ? DriveAttack : 0) : 0) + _combatAttackDelta));
        set { if (InEncounter) _combatAttackDelta = unchecked((byte)(_combatAttackDelta + value - CombatAttack)); else Attack = value; }
    }

    public int CombatDefence
    {
        get => !InEncounter ? Defence : unchecked((byte)(Defence + (_foldCombatBonuses ? DefenceBonus + (FoldDrives ? DriveDefence : 0) : 0) + _combatDefenceDelta));
        set { if (InEncounter) _combatDefenceDelta = unchecked((byte)(_combatDefenceDelta + value - CombatDefence)); else Defence = value; }
    }

    public int CombatEther
    {
        get => !InEncounter ? Ether : unchecked((byte)(Ether + (_foldCombatBonuses ? EtherBonus + (FoldDrives ? DriveEther : 0) : 0) + _combatEtherDelta));
        set { if (InEncounter) _combatEtherDelta = unchecked((byte)(_combatEtherDelta + value - CombatEther)); else Ether = value; }
    }

    public int CombatEtherDefence
    {
        get => !InEncounter ? EtherDefence : unchecked((byte)(EtherDefence + (_foldCombatBonuses ? EtherDefenceBonus + (FoldDrives ? DriveEtherDefence : 0) : 0) + _combatEtherDefenceDelta));
        set { if (InEncounter) _combatEtherDefenceDelta = unchecked((byte)(_combatEtherDefenceDelta + value - CombatEtherDefence)); else EtherDefence = value; }
    }

    /// <summary>The initial party byte is capped at 16; later native entity writes are not recapped. The rebalanced setup
    /// reaches the cap (80098044) with $v1 holding entity +2fh instead of the entity, so it reads and writes low RAM; the cap
    /// is kept as its stated intent (the code it jumps back to is the retail cap of entity +5ah).</summary>
    public int CombatAgility
    {
        get => !InEncounter ? Agility : unchecked((byte)((_foldCombatBonuses ? Math.Min(16, (int)unchecked((byte)(Agility + AgilityBonus + (FoldDrives ? DriveAgility : 0)))) : Agility) + _combatAgilityDelta));
        set { if (InEncounter) _combatAgilityDelta = unchecked((byte)(_combatAgilityDelta + value - CombatAgility)); else Agility = value; }
    }

    /// <summary>Initial party byte addition, then the persistent 0100h trait's quarter boost, before native entity writes.</summary>
    public int CombatHit
    {
        get
        {
            if (!InEncounter) return Hit;
            int initial = _foldCombatBonuses ? unchecked((byte)(Hit + HitBonus)) : Hit;
            if (_foldCombatBonuses && (_status32.Current(false) & 0x100) != 0) initial = unchecked((byte)(initial + initial / 4));
            return unchecked((byte)(initial + _combatHitDelta));
        }
        set
        {
            if (!InEncounter) { Hit = value; return; }
            _combatHitDelta = unchecked((byte)(_combatHitDelta + value - CombatHit));
        }
    }

    /// <summary>Initial party byte addition, then the persistent 0100h trait's quarter boost, before native entity writes.</summary>
    public int CombatEvade
    {
        get
        {
            if (!InEncounter) return Evade;
            int initial = _foldCombatBonuses ? unchecked((byte)(Evade + EvadeBonus)) : Evade;
            if (_foldCombatBonuses && (_status32.Current(false) & 0x100) != 0) initial = unchecked((byte)(initial + initial / 4));
            return unchecked((byte)(initial + _combatEvadeDelta));
        }
        set
        {
            if (!InEncounter) { Evade = value; return; }
            _combatEvadeDelta = unchecked((byte)(_combatEvadeDelta + value - CombatEvade));
        }
    }
}
