// SPDX-License-Identifier: AGPL-3.0-only
using Xeno.Battling;
using System;
namespace Xeno.Field;

/// <summary>
/// Trigger quads: c9 (80095734), cb (800958c0), 0a (8009533c) and cc (80095520) test whether the controlled actor
/// (800b226c) stands inside trigger quad n (operand byte +1) of the field's trigger block (archive section 8, 24 bytes a
/// quad: four (x, y, z) s16 corners, kept at 800adbf4 by 8007110c). One test for all four: the point (z &lt;&lt; 16) + x
/// of the actor (+0x2a / +0x22) is inside when 8004a70c (NCLIP) of every edge (corner i, corner i + 1, point) is not
/// negative. cb / cc first require the quad's height (corner 0's y) to lie in the actor's height band: actor y (+0x26)
/// &gt; quad y &gt; actor y - its height (+0x1a, the size 18 writes).
/// c9 / cb branch: inside, the PC moves past the instruction (+4); outside, it jumps to the u16 at +2 (800acdb8(2)) and
/// 800afc7c counts one more instruction. 0a / cc call: inside, unless the call stack (+0x12c bits 6..8) is full (4),
/// PC + 4 is pushed at +0x78 + depth * 2, the depth rises and the PC jumps to the u16 at +2; otherwise the PC moves past
/// the instruction (+4) and 800afc7c counts one more.
/// </summary>
public sealed partial class FieldInterpreter
{
    /// <summary>The size of one trigger quad in the field's trigger block (archive section 8).</summary>
    public const int TriggerQuadSize = 24;

    private void RegisterTriggers()
    {
        Register(0xc9, static vm => vm.TriggerBranch(height: false));   // 80095734
        Register(0xcb, static vm => vm.TriggerBranch(height: true));    // 800958c0
        Register(0x0a, static vm => vm.TriggerCall(height: false));     // 8009533c
        Register(0xcc, static vm => vm.TriggerCall(height: true));      // 80095520
    }

    private void TriggerBranch(bool height)
    {
        if (InsideTrigger(U8(1), height)) { Advance(4); return; }
        JumpTo(U16(2)); Budget++;
    }

    private void TriggerCall(bool height)
    {
        var entity = Entity;
        if (InsideTrigger(U8(1), height) && entity.Depth != FieldScriptEntity.StackDepth)
        {
            entity.Stack[entity.Depth] = (ushort)(entity.Pc + 4);
            entity.Pc = (ushort)U16(2);
            entity.Depth = entity.Depth + 1;
            return;
        }
        Advance(4); Budget++;
    }

    /// <summary>Whether the controlled actor stands inside trigger quad <paramref name="quad"/> (the shared test of
    /// c9 / cb / 0a / cc, without the height band the cb / cc forms add).</summary>
    public bool InsideTriggerQuad(int quad) => InsideTrigger(quad, height: false);

    /// <summary>The trigger test shared by c9 / cb / 0a / cc (see the type summary).</summary>
    private bool InsideTrigger(int quad, bool height)
    {
        var block = Host.TriggerBlock;
        int at = quad * TriggerQuadSize;
        if (at + TriggerQuadSize > block.Length) throw Error($"trigger quad {quad} lies past the field's trigger block ({block.Length} bytes)");
        int controlled = Host.ControlledActor;
        if ((uint)controlled >= (uint)Entities.Length) throw Error($"trigger test without a controlled actor ({controlled})");
        var position = Host.ActorPosition(controlled);
        int x = (short)(position.X >> 16), y = (short)(position.Y >> 16), z = (short)(position.Z >> 16);
        short Word(int offset) => XenoBinary.S16(block, at + offset);
        if (height)
        {
            int top = Word(2);
            if (!(top < y) || !(y - Host.Actor(controlled).Height < top)) return false;   // 80095948 / 80095960
        }
        return PointInQuad(unchecked((z << 16) + x), corner => unchecked((Word(corner * 6 + 4) << 16) + Word(corner * 6)));
    }
}
