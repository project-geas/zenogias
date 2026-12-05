// SPDX-License-Identifier: AGPL-3.0-only
using System;
namespace Xeno.Field;

/// <summary>
/// Actor family: party binding, placement, direction, heading and the player's control step. Each handler follows the
/// retail handler named in its comment; engine-facing work goes through the host.
/// </summary>
public sealed partial class FieldInterpreter
{
    /// <summary>800aea54: the eight compass directions 5f stands an actor in (overlay halfwords, bit 15 = stand still).</summary>
    public const int StandDirections = unchecked((int)0x800aea54);
    /// <summary>800adf68 / 800adf88: the pad's direction nibble (held word 800afe9c &gt;&gt; 12, xor 0xf) as a walk direction
    /// (bit 15 = no direction), the second table while 800b2354 is set (a7, 8009f910..8009f978).</summary>
    public const int PadDirections = unchecked((int)0x800adf68), AlternatePadDirections = unchecked((int)0x800adf88);
    /// <summary>800aea34: the sixteen directions 69 / 6a stand an actor in.</summary>
    public const int WalkDirections = unchecked((int)0x800aea34);
    /// <summary>800aea44: the eight directions aa turns against the camera heading (8009ad1c).</summary>
    public const int CameraDirections = unchecked((int)0x800aea44);

    /// <summary>fe 9a / fe 5f: flags byte +2 bit 0 sets the actor's script entity +fc..+fe, bit 1 +ff..+101, each from the
    /// low bytes of the three 800acdec operands from <paramref name="operands"/>.</summary>
    private void SetColours(int actor, int operands)
    {
        int flags = U8(2); var colours = Host.Actor(actor).Colours;
        for (int set = 0; set < 2; set++)
            if ((flags >> set & 1) != 0) for (int i = 0; i < 3; i++) colours[set * 3 + i] = (byte)ImmediateOrVariable(operands + 2 * i);
    }

    private void RegisterActors()
    {
        Register(0x16, static vm => vm.BindPartyMember());                                   // 800a08b8
        Register(0x121, static vm => vm.DrawPartyMember());                                  // fe 21, 800a06e8
        Register(0x59, static vm => vm.Wander(true));                                         // 8009f4cc
        Register(0x101, static vm => vm.Wander(false));                                       // fe 01, 8009f424
        Register(0x1b6, static vm => vm.TakeControl());                                       // fe b6, 80087e98
        Register(0x14a, static vm => vm.LoadActorFile());                                    // fe 4a, 8008ace8
        Register(0x14b, static vm => vm.BindActorFile());                                    // fe 4b, 8008a9ac
        // fe 9a (8008f0b4): the actor operand (8009cdb4, +3); unless it is absent (ffh) flags byte +2 bit 0 writes its script
        // entity +fc..+fe and bit 1 +ff..+101 from the low bytes of three 800acdec operands (+4, +6, +8); 10 bytes.
        // fe 5f (8008f1c8): the same for the running actor, operands +3, +5, +7; 9 bytes.
        Register(0x19a, static vm =>
        {
            int actor = vm.ActorOperand(3);
            if (actor != 0xff) vm.SetColours(actor, 4);
            vm.Advance(10);
        });
        Register(0x15f, static vm => { vm.SetColours(vm.Actor, 3); vm.Advance(9); });
        Register(0x147, static vm => { vm.TurnRate = (short)vm.ImmediateOrVariable(2); vm.Advance(4); });   // fe 47, 8008b144: 800b21b4
        Register(0x23, static vm => { vm.Entity.ObjectFlags |= 0x20; vm.Host.ActorVisible(vm.Actor, false); vm.Advance(1); }); // 8009e040: field entity +0x58 |= 0x20
        Register(0xa7, static vm => { vm.PlayerControl(); vm.Advance(1); });                 // 8009f5f4
        Register(0x0c, static vm =>                                                          // 8009f5a8: a7, then the frame ends on the same PC
        {
            int pc = vm.Entity.Pc;
            vm.PlayerControl();
            vm.Yielded = true;
            vm.Entity.Pc = (ushort)pc;
        });
        Register(0x19, static vm =>                                                          // 8009e4bc
        {
            int flags = vm.U8(5);
            vm.Place(vm.Operand(1, flags, 0x80), vm.Operand(3, flags, 0x40));                 // 8009cf78, 8009cfbc, 8009e574
            vm.Entity.Flags4 &= ~0x200000u; vm.Entity.Flags0 &= ~0x10000u;
            vm.Advance(6);
        });
        Register(0x1d, static vm =>                                                          // 8009e248
        {
            vm.Place(vm.S16(1), vm.S16(3));                                                   // 800acd7c x2, 8009e574
            vm.SetHeight(vm.S16(5));                                                          // 8009e810
            vm.Entity.Flags0 |= 0x40000;
            vm.Advance(7);
        });
        Register(0x5f, static vm => vm.Stand(vm.Host.OverlayHalf(StandDirections + 2 * vm.U8(1)), 2)); // 8009ad6c
        Register(0x21, static vm =>                                                          // 8009e094
        {
            var actor = vm.Host.Actor(vm.Actor);
            actor.AnimationSpeed = (ushort)vm.ImmediateOrVariable(1);
            actor.ModelRate = actor.AnimationSpeed;                                           // 80021bcc: model +0xac bits 7..18
            vm.Host.ActorChanged(vm.Actor, ActorChange.AnimationSpeed);                       // 80021bcc(model, speed)
            vm.Advance(3);
        });
        Register(0x46, static vm =>                                                          // 80092808
        {
            var actor = vm.Host.Actor(vm.Actor);
            actor.ForwardX = (short)((uint)(Xeno.Battling.BattlingMath.Cos((short)actor.RotationY) * 9) >> 10);       // 8003f8cc, srl
            actor.ForwardZ = (short)(-(Xeno.Battling.BattlingMath.Sin((short)actor.RotationY) * 36) >> 12);          // 8003f8b0, sra
            vm.Entity.Flags4 |= 0x800;
            vm.Host.ActorChanged(vm.Actor, ActorChange.Forward);
            vm.Advance(1);
        });
        Register(0x0b, static vm =>                                                          // 800a1624
        {
            int member = vm.ImmediateOrVariable(1);
            vm.SpriteFromBank(member, new FieldSpriteSetup(member, member, 0, 0, member | 0x80, 0)); // 80076ac0, 800a0c94
            vm.Advance(3);
        });
        Register(0x115, static vm =>                                                         // fe 15, 800a14f0
        {
            int member = vm.ImmediateOrVariable(2);
            vm.SpriteFromBank(member, new FieldSpriteSetup(member, member, 0, vm.ImmediateOrVariable(4), member | 0x80, 1));
            vm.Advance(6);
        });
        Register(0x141, static vm => vm.GearSeat(true));                                    // fe 41, 8009fc48
        Register(0x142, static vm => vm.GearSeat(false));                                   // fe 42, 8009fcac
        // bd/be (80094a5c/80094acc) turn x, bf/c0 (80094b3c/80094bac) y, c1/c2 (80094c1c/80094c8c) z by the operand.
        Register(0xbd, static vm => vm.Rotate(0, 1));
        Register(0xbe, static vm => vm.Rotate(0, -1));
        Register(0xbf, static vm => vm.Rotate(1, 1));
        Register(0xc0, static vm => vm.Rotate(1, -1));
        Register(0xc1, static vm => vm.Rotate(2, 1));
        Register(0xc2, static vm => vm.Rotate(2, -1));
        Register(0x6a, static vm =>                                                          // 8009acb4 -> 8009ab08: against the camera
            vm.Stand((vm.Host.OverlayHalf(WalkDirections + 2 * vm.ImmediateOrVariable(1)) - vm.Host.Camera.ViewHeading) & 0xfff, 3));
        Register(0x27, static vm => vm.StopActor());
        Register(0x2c, static vm =>                                                          // 8009a130
        {
            vm.Entity.Flags4 &= ~0x1000000u;
            vm.Host.Actor(vm.Actor).WalkAnimation = (ushort)vm.U8(1);                        // +0xea
            vm.Host.ActorChanged(vm.Actor, ActorChange.WalkAnimation);
            vm.Advance(2);
        });
        Register(0x5d, static vm =>                                                          // 8009a174: 2c, then +4 loses 0x10000
        {
            vm.Entity.Flags4 &= ~0x1000000u;
            vm.Host.Actor(vm.Actor).WalkAnimation = (ushort)vm.U8(1);
            vm.Host.ActorChanged(vm.Actor, ActorChange.WalkAnimation);
            vm.Entity.Flags4 &= ~0x10000u;
            vm.Advance(2);
        });
        Register(0x5e, static vm =>                                                          // 8009a1ac
        {
            // Waits (without ending the frame) until the drawing's animation cycle ends (+4 0x10000, set by the sprite
            // object's cycle callback 80076a74); then +0xea = 0xff.
            if ((vm.Entity.Flags4 & 0x10000) == 0) return;
            vm.Host.Actor(vm.Actor).WalkAnimation = 0xff;
            vm.Host.ActorChanged(vm.Actor, ActorChange.WalkAnimation);
            vm.Advance(1);
        });
        Register(0x14c, static vm =>                                                         // fe 4c, 8008a974: fe 4d, then +4 loses 0x10000
        {
            vm.Host.Actor(vm.Actor).WalkAnimation = (ushort)~vm.U8(2);
            vm.Host.ActorChanged(vm.Actor, ActorChange.WalkAnimation);
            vm.Entity.Flags4 &= ~0x10000u;
            vm.Advance(3);
        });
        Register(0x2e, static vm => { vm.Set(vm.U16(1), vm.Octant()); vm.Advance(3); });   // 80099fc4: variable = octant of +0x106 (800a3074)
        Register(0x70, static vm =>                                                          // 8009a1e4: face party slot byte's actor
        {
            int slot = vm.U8(1);
            if (slot >= 3) throw vm.Error($"70 names party slot {slot}: retail reads 8005a444 + 4*{slot} past the three slots");
            int target = vm.Host.PartyActor(slot);
            if (target != 0xff) vm.FaceTarget(target, "70");
            vm.Advance(2);
        });
        Register(0x58, static vm =>                                                          // 80094918: rotation (byte +3: 0 x, 1 y, 2 z) = operand
        {
            int axis = vm.U8(3), value = vm.ImmediateOrVariable(1);
            var actor = vm.Host.Actor(vm.Actor);
            if (axis == 0) actor.RotationX = (ushort)value; else if (axis == 1) actor.RotationY = (ushort)value; else if (axis == 2) actor.RotationZ = (ushort)value;
            vm.Advance(4);
            vm.Host.ActorChanged(vm.Actor, ActorChange.Rotation);                             // 80072254
        });
        Register(0xd7, static vm => vm.Tilt(1, false));                                     // 800946bc
        Register(0xd8, static vm => vm.Tilt(2, false));                                     // 80094710
        Register(0xd9, static vm => vm.Tilt(3, true));                                      // 80094764
        Register(0xfa, static vm =>                                                          // 800947b0: turn another actor
        {
            int target = vm.ActorOperand(2);
            if (target != 0xff)
            {
                vm.Target(target, "fa");
                int mode = vm.U8(1);
                if (mode < 6) vm.Turn(target, mode >> 1, (mode & 1) == 0 ? vm.ImmediateOrVariable(3) : -vm.ImmediateOrVariable(3)); // table 8006fca8
                else vm.Host.ActorChanged(target, ActorChange.Rotation);
            }
            vm.Advance(5);
        });
        Register(0x89, static vm =>                                                          // 80095e48: branch unless near another actor
        {
            int target = vm.ActorOperand(1);
            if (target != 0xff)
            {
                vm.Target(target, "89");
                var self = vm.Host.ActorPosition(vm.Actor); var other = vm.Host.ActorPosition(target);
                int dx = (short)(self.X >> 16) - (short)(other.X >> 16), dy = (short)(self.Y >> 16) - (short)(other.Y >> 16), dz = (short)(self.Z >> 16) - (short)(other.Z >> 16);
                int distance = Xeno.Battling.BattlingMath.SquareRoot0(unchecked(dx * dx + dy * dy + dz * dz));   // 80099a04
                if (distance < vm.ImmediateOrVariable(2)) { vm.Advance(6); return; }
            }
            vm.Entity.Pc = (ushort)vm.U16(4);                                                 // 800acdb8(4)
        });
        Register(0xdb, static vm =>                                                          // 80091f84: a model part's word
        {
            int part = vm.ImmediateOrVariable(1), value = vm.ImmediateOrVariable(3);
            if (value >= 0x1000) value = 0xfff;
            if ((vm.Entity.ObjectFlags & 0x2000) != 0)
            {
                var words = vm.Host.Actor(vm.Actor).PartWords;
                if ((uint)part >= (uint)words.Length) throw vm.Error($"db writes part word {part} of the 32 at +0x118 (80081028 gives 0x80 bytes)");
                words[part] = value;
            }
            vm.Advance(5);
        });
        Register(0x145, static vm =>                                                         // fe 45, 8009a0fc: +0xe6 = byte
        {
            vm.Host.Actor(vm.Actor).IdleAnimation = (ushort)vm.U8(2);
            vm.Advance(3);
        });
        Register(0x14d, static vm =>                                                         // fe 4d, 8008a93c: +0xea = ~byte (special animation)
        {
            vm.Host.Actor(vm.Actor).WalkAnimation = (ushort)~vm.U8(2);
            vm.Host.ActorChanged(vm.Actor, ActorChange.WalkAnimation);
            vm.Advance(3);
        });
        Register(0x14e, static vm =>                                                         // fe 4e, 8008aa60: free the fe 4a file, yield
        {
            var actor = vm.Host.Actor(vm.Actor);
            if (actor.File != -1) { vm.Host.FreeActorFile(vm.Actor); actor.File = -1; }        // 800320e8(+0x120), +0x124 = -1
            vm.Yielded = true;
            vm.Advance(2);
        });
        Register(0x6f, static vm =>                                                          // 8009a2a8: face another actor
        {
            int target = vm.ActorOperand(1);
            if (target != 0xff) vm.FaceTarget(target, "6f");
            vm.Advance(2);
        });
        Register(0x117, static vm =>                                                         // fe 17, 8009aa00: actor +2 faces actor +3
        {
            int turned = vm.ActorOperand(2), toward = vm.ActorOperand(3);
            if (turned != 0xff && toward != 0xff)
            {
                vm.Target(turned, "fe 17"); vm.Target(toward, "fe 17");
                ushort direction = vm.DirectionToward(turned, toward);
                var actor = vm.Host.Actor(turned);
                if (!vm.Started) actor.Direction108 = direction;          // 800adb1c
                actor.Direction = direction; actor.Direction106 = direction;
                vm.Host.ActorChanged(turned, ActorChange.Direction);
            }
            vm.Advance(4);
        });
        Register(0x1a, static vm =>                                                          // 8009e428: walk layer, then stand on it
        {
            vm.Host.SetActorLayer(vm.Actor, vm.U8(1));                                       // +0x10
            var at = vm.Host.ActorPosition(vm.Actor);
            vm.Place((short)(at.X >> 16), (short)(at.Z >> 16));                              // 8009e574
            vm.Advance(2);
        });
        Register(0x18, static vm =>                                                          // 8009e83c: collision sizes, nonzero bytes * 2
        {
            var actor = vm.Host.Actor(vm.Actor);
            if (vm.U8(1) != 0) actor.Width = (ushort)(vm.U8(1) * 2);                         // +0x18
            if (vm.U8(2) != 0) actor.Depth = (ushort)(vm.U8(2) * 2);                         // +0x1c
            if (vm.U8(3) != 0) actor.Height = (ushort)(vm.U8(3) * 2);                        // +0x1a
            if (vm.U8(4) != 0) actor.Radius = (ushort)(vm.U8(4) * 2);                        // +0x1e
            vm.Host.ActorChanged(vm.Actor, ActorChange.Bounds);
            vm.Advance(5);
        });
        Register(0x11e, static vm =>                                                         // fe 1e, 8009fb98: the field's Gear graphics mode
        {
            // 8004f34c |= 0xc000; the kernel then waits for the disc and reloads the party's banks for the mode (8009fbb4
            // 8001ad1c, 8009fbbc 8001b044, 8009fbc4 8001b3a8).
            vm.Host.Control.Field |= 0xc000;
            vm.Host.PreparePartySpriteBanks();
            vm.Host.PartyGearGraphics = vm.U8(2) != 0;                                         // 800b2268 = byte +2
            vm.Host.PartyGearMode = vm.U8(2);
            vm.Advance(3);
        });
        Register(0x2d, static vm =>                                                          // 8009a024: an actor's drawn position into variables
        {
            int target = vm.ActorOperand(1);
            if (target != 0xff)
            {
                vm.Target(target, "2d");
                var drawn = vm.Host.Actor(target).Drawn;
                if (drawn == null)
                {
                    var at = vm.Host.ActorPosition(target); drawn = ((short)(at.X >> 16), (short)(at.Y >> 16), (short)(at.Z >> 16));
                }
                vm.Set(vm.U16(2), drawn.Value.X); vm.Set(vm.U16(4), drawn.Value.Z); vm.Set(vm.U16(6), drawn.Value.Y); // +0x40, +0x48, +0x44 (800a3074)
            }
            vm.Advance(8);
        });
        Register(0x24, static vm =>                                                          // 8009ddec: shows an actor still scheduled
        {
            int target = vm.ActorOperand(1);
            if (target != 0xff && (vm.Target(target, "24").Flags4 & 0x100000) == 0)
            {
                var other = vm.Entities[target];
                other.ObjectFlags &= 0xffdf; other.Flags4 &= ~0x2000000u;
                vm.Host.ActorVisible(target, true);
            }
            vm.Advance(2);
        });
        Register(0x25, static vm =>                                                          // 8009de94: hides an actor
        {
            int target = vm.ActorOperand(1);
            if (target != 0xff) { vm.Target(target, "25").ObjectFlags |= 0x20; vm.Host.ActorVisible(target, false); }
            vm.Advance(2);
        });
        Register(0x1b, static vm =>                                                          // 8009e35c: layer +5, stand at x, z
        {
            int flags = vm.U8(6);
            vm.Host.SetActorLayer(vm.Actor, vm.U8(5));                                       // +0x10
            vm.Place(vm.Operand(1, flags, 0x80), vm.Operand(3, flags, 0x40));                 // 8009cf78, 8009cfbc, 8009e574
            vm.Entity.Flags4 &= ~0x200000u; vm.Entity.Flags0 &= ~0x10000u;
            vm.Advance(7);
        });
        Register(0x1c, static vm =>                                                          // 8009e2c8: height only
        {
            vm.SetHeight(vm.Operand(1, vm.U8(3), 0x80));                                      // 8009e810
            vm.Entity.Flags0 |= 0x40000;
            vm.Advance(4);
        });
        Register(0x1e, static vm =>                                                          // 8009e208: back on the walk surface's height
        {
            vm.Host.Actor(vm.Actor).Elevation = 0;                                            // +0xec (+0x72 = +0x26: drawn by the engine)
            vm.Entity.Flags0 = (vm.Entity.Flags0 & ~0x40000u) | 0x400000;
            vm.Advance(1);
        });
        Register(0x11c, static vm =>                                                         // fe 1c, 80098a7c: an exact point off the surface
        {
            int flags = vm.U8(8);
            vm.Entity.Flags0 |= 0x10000; vm.Entity.Flags4 |= 0x200000;
            int x = vm.Operand(2, flags, 0x80), z = vm.Operand(4, flags, 0x40), y = vm.Operand(6, flags, 0x20);
            vm.Host.MoveActorTo(vm.Actor, new Fixed3(x << 16, y << 16, z << 16));            // +0x20/+0x24/+0x28, field entity and model
            vm.Advance(9);
        });
        Register(0x67, static vm => vm.FaceOther(vm.Host.OverlayHalf(WalkDirections + 2 * vm.ImmediateOrVariable(2))));                                    // 8009abfc -> 8009a958
        Register(0x68, static vm => vm.FaceOther((vm.Host.OverlayHalf(WalkDirections + 2 * vm.ImmediateOrVariable(2)) - vm.Host.Camera.ViewHeading) & 0xfff)); // 8009ac34
        Register(0x6b, static vm => vm.Stand(vm.Host.OverlayHalf(WalkDirections + 2 * ((vm.ImmediateOrVariable(1) + vm.Octant()) & 7)), 3)); // 8009ab5c
        Register(0x6c, static vm => vm.Stand(vm.Host.OverlayHalf(WalkDirections + 2 * ((vm.Octant() - vm.ImmediateOrVariable(1)) & 7)), 3)); // 8009abac
        Register(0xaa, static vm => vm.Stand((vm.Host.OverlayHalf(CameraDirections + 2 * vm.U8(1)) - vm.Host.Camera.ViewHeading) & 0xfff, 2)); // 8009acec
        Register(0x28, static vm =>                                                          // 8009dbc8: the actor runs again
        {
            int target = vm.ActorOperand(1);
            if (target != 0xff) vm.Target(target, "28").Flags0 &= ~1u;
            vm.Advance(2);
        });
        Register(0x29, static vm =>                                                          // 8009dac4: the actor is switched off
        {
            int target = vm.ActorOperand(1);
            if (target != 0xff)
            {
                var other = vm.Target(target, "29");
                other.Flags0 |= 1; other.Flags4 |= 0x100000; other.ObjectFlags |= 0x20;   // stops running, leaves scheduling, hidden
                vm.Host.ActorVisible(target, false);
                if (vm.Host.DialogueWindows.Find(vm.Actor) is int window and >= 0) vm.CloseWindow(window); // 8009cd18, window +0x0c = 0
            }
            vm.Advance(2);
        });
        Register(0xc4, static vm => vm.Rise(false));                                       // 80093e30
        Register(0xc5, static vm => vm.Rise(true));                                        // 80093fc0
        Register(0xe8, static vm => vm.Slide(false));                                      // 80094158
        Register(0xe9, static vm => vm.Slide(true));                                       // 800943ac
        Register(0x10, static vm => { vm.Entity.Current.State = 0xffff; vm.MoveTo(false); });      // 80098c00
        Register(0x11, static vm =>                                                                  // 80098c3c
        {
            if (vm.Entity.Current.State == 0xffff) vm.Entity.Current.State = (ushort)vm.ImmediateOrVariable(0xb);
            vm.MoveTo(true);
        });                                        // 8009dc4c
        Register(0x69, static vm => vm.Stand(vm.Host.OverlayHalf(WalkDirections + 2 * vm.ImmediateOrVariable(1)), 3)); // 8009ac7c -> 8009a904
        // fe c3 (8009e014, the running actor) / fe c4 (8009df78, actor byte +2 through 8009cdb4; 0xff: none): +4 |= 0x2000800.
        // 0x800 is fe 09's Gear suppression; 0x2000000 makes the sprite pass (80075b44) skip every draw of a sprite actor
        // (object flags 0x40) until 22 / 24 clear it.
        // fe ae (80096af4): 800b2344 = the launch (nonzero replaces a7's jump), 800b2346 = the jump animation, 800b2340 = the
        // frames between launches (operands 800acdec), 800b2342 = 0.
        Register(0x1ae, static vm => { vm.Host.SetLaunch(vm.ImmediateOrVariable(2), vm.ImmediateOrVariable(4), vm.ImmediateOrVariable(6)); vm.Advance(8); });
        Register(0x106, static vm =>                                                                 // fe 06, 80095d6c
        {
            // The material index of the actor's (byte +2) triangle on its layer equals the operand at +3: next instruction;
            // else (or no actor) jump to u16 +5.
            int target = vm.ActorOperand(2);
            if (target != 0xff && vm.MaterialIndexOf(target) == vm.ImmediateOrVariable(3)) vm.Advance(7);
            else vm.Entity.Pc = (ushort)vm.U16(5);
        });
        Register(0x1c3, static vm => { vm.HideSprite(vm.Actor); vm.Advance(2); });
        Register(0x1c4, static vm =>
        {
            int target = vm.ActorOperand(2);
            if (target != 0xff) { vm.Target(target, "fe c4"); vm.HideSprite(target); }
            vm.Advance(3);
        });
        Register(0x22, static vm =>                                                          // 8009df10
        {
            vm.Entity.ObjectFlags &= 0xffdf;
            vm.Host.ActorVisible(vm.Actor, true);
            vm.Host.Actor(vm.Actor).Animation = 0xff;
            vm.Entity.Flags4 &= ~0x2000000u;
            vm.Advance(1);
        });
    }

    private int MaterialIndexOf(int index) { Target(index, "fe 06"); return Host.SurfaceMaterialIndex(index); }

    private void HideSprite(int index)
    {
        var entity = Entities[index];
        entity.Flags4 |= 0x2000800;
        if ((entity.ObjectFlags & 0x40) != 0) Host.ActorVisible(index, false);
    }

    /// <summary>
    /// 80098cac: a straight move to a point. The start form (byte +1 = 0: x, z, y operands at +2/+4/+6 with literal flags
    /// 0x80/0x40/0x20 at +8) aims the actor: frames = distance (80099a04: SquareRoot0 of the squared delta) / speed (0x4000000,
    /// or 0x8000000 with +4 bit 0x2000, divided by +0x76, &gt;&gt; 16, at least 1), a per-frame step, the walk direction
    /// -ratan2(step z, step x) unless the point is the current x/z cell, and continues with the next instruction. The
    /// continuation (byte +1 nonzero, 10 two bytes, 11 four with its frame count) steps once a frame and yields until
    /// the frames run out (or 11's count, the slot's state word), then the start form's point is set exactly (unless 11's
    /// count ran out first) and the script goes on past the continuation. Every form ends with the walk / end animation
    /// (+0xea if set, else 1 / +0xe6) and the model facing +0x104.
    /// </summary>
    private void MoveTo(bool counted)
    {
        var entity = Entity; var actor = Host.Actor(Actor); var slot = entity.Current;
        if (actor.AnimationSpeed == 0) throw Error("10/11 divide by the animation speed +0x76, which is 0");
        int speed = (((entity.Flags4 & 0x2000) != 0 ? 0x8000000 : 0x4000000) / actor.AnimationSpeed) >> 16;
        if (speed == 0) speed = 1;
        entity.Flags0 |= 0x10000;
        int animation = 1;
        var position = Host.ActorPosition(Actor);
        if (U8(1) == 0)
        {
            int flags = U8(8);
            int x = Operand(2, flags, 0x80), z = Operand(4, flags, 0x40), y = Operand(6, flags, 0x20);
            int dx = unchecked((x << 16) - position.X) >> 16, dy = unchecked((y << 16) - position.Y) >> 16, dz = unchecked((z << 16) - position.Z) >> 16;
            int distance = Xeno.Battling.BattlingMath.SquareRoot0(unchecked(dx * dx + dy * dy + dz * dz));
            actor.Frames = (short)(distance / speed);
            if (actor.Frames == 0) actor.Frames = (short)(distance / speed + 1);
            actor.Step = new(unchecked((x << 16) - position.X) / actor.Frames, unchecked((y << 16) - position.Y) / actor.Frames, unchecked((z << 16) - position.Z) / actor.Frames);
            if ((short)x != (short)(position.X >> 16) || (short)z != (short)(position.Z >> 16))
            {
                ushort direction = (ushort)-Host.Ratan2(actor.Step.Z >> 16, (short)(actor.Step.X >> 16));
                actor.Direction = direction; actor.Direction106 = direction;
            }
            Advance(9);
        }
        else
        {
            if (actor.Frames <= 0 || slot.State == 0)
            {
                Entity.Pc = (ushort)(Entity.Pc - 9);
                if (slot.State != 0)
                {
                    int flags = U8(8);
                    var exact = new Fixed3(Operand(2, flags, 0x80) << 16, Operand(6, flags, 0x20) << 16, Operand(4, flags, 0x40) << 16);
                    actor.Velocity = new(unchecked(exact.X - position.X), unchecked(exact.Y - position.Y), unchecked(exact.Z - position.Z));
                    position = exact;
                }
                animation = (short)actor.IdleAnimation;
                Advance(counted ? 0xd : 0xb);
                slot.State = 0xffff;
            }
            else
            {
                position = new(unchecked(position.X + actor.Step.X), unchecked(position.Y + actor.Step.Y), unchecked(position.Z + actor.Step.Z));
                actor.Velocity = actor.Step;
                Yielded = true;
                slot.State = (ushort)(slot.State - 1);
            }
            actor.Frames--;
            Host.MoveActorTo(Actor, position);
        }
        // 80099178: the walk animation +0xea overrides; the model takes it unless +0 bit 0x2000000 holds it.
        ApplyWalkAnimation(Actor, actor, entity.Flags0, animation);
        Host.FaceDirection(Actor, (short)actor.Direction);                   // 80081f80
    }

    private void ApplyWalkAnimation(int index, FieldActor actor, uint flags0, int animation)
    {
        if ((short)actor.WalkAnimation != 0xff) animation = (short)actor.WalkAnimation;
        if ((short)actor.Animation != animation && (flags0 & 0x2000000) == 0)
        {
            actor.Animation = (ushort)animation;
            PlayAnimation(index);                                            // 800821f4
        }
    }

    /// <summary>
    /// c4 / c5 (80093e30 / 80093fc0): a 31-step turn of rotation y (field entity +0x52) by 0x20 (c4: + for byte +1 = 0, else
    /// -; c5 the other way). c4 runs while +0 bit 0x100000 is clear and sets it when done, c5 runs while it is set and
    /// clears it. The first execution marks +0x12c bit 0x20, zeroes the counter +0xe2 and plays sound 8 on channel 3
    /// (80085634); each later one counts and turns; the 31st ends (counter 0, mark cleared) and moves on two bytes.
    /// None yields, so a run repeats it within its instruction budget. Every execution rebuilds the model (80072254).
    /// </summary>
    private void Rise(bool back)
    {
        var entity = Entity; var actor = Host.Actor(Actor);
        if (((entity.Flags0 & 0x100000) != 0) != back) Advance(2);
        else if ((entity.Flags12C & 0x20) == 0)
        {
            entity.Flags12C |= 0x20; actor.Counter = 0;
            Host.Sound.PlayOrStopSound(8, 3);
        }
        else if (++actor.Counter < 0x1f)
        {
            int turn = (U8(1) == 0) != back ? 0x20 : -0x20;
            actor.RotationY = (ushort)(actor.RotationY + turn);
        }
        else
        {
            actor.Counter = 0;
            entity.Flags0 = back ? entity.Flags0 & ~0x100000u : entity.Flags0 | 0x100000;
            entity.Flags12C &= ~0x20u;
            Advance(2);
        }
        Host.ActorChanged(Actor, ActorChange.Rotation);                      // 80072254
    }

    /// <summary>
    /// e8 / e9 (80094158 / 800943ac): a slide of the drawn position for operand +3 executions at operand +1 * 16 (16.16)
    /// a step, gated on +0 bit 0x100000 as c4 / c5. Mode +5: 0x1000 / 0x1001 move y (+0xd4) up / down in both (the drawn y takes
    /// the whole part of +0xd8), any other value moves x/z along rotation y + mode - 0x400 (e8 +cos/-sin, e9 the opposite).
    /// e8's first execution starts the slide at the script position (+0xd0 = +0x20 ...); e9 continues from where it is.
    /// </summary>
    private void Slide(bool back)
    {
        var entity = Entity; var actor = Host.Actor(Actor);
        if (((entity.Flags0 & 0x100000) != 0) != back) Advance(7);
        else if ((entity.Flags12C & 0x20) == 0)
        {
            entity.Flags12C |= 0x20; actor.Counter = 0;
            Host.Sound.PlayOrStopSound(8, 3);
            if (!back) actor.Step = Host.ActorPosition(Actor);
        }
        else if (++actor.Counter < ImmediateOrVariable(3))
        {
            int mode = ImmediateOrVariable(5);
            var at = actor.Step;
            if (mode is 0x1000 or 0x1001)
            {
                int shift = ImmediateOrVariable(1) << 4;
                at = at with { Y = unchecked(mode == 0x1000 ? at.Y - shift : at.Y + shift) };
                actor.Step = at;
                Host.SetDrawnPosition(Actor, null, (short)(at.Z >> 16), null);
            }
            else
            {
                int angle = (short)actor.RotationY + mode - 0x400;
                int cos = Xeno.Battling.BattlingMath.Cos(angle) * ImmediateOrVariable(1);
                int sin = Xeno.Battling.BattlingMath.Sin(angle) * ImmediateOrVariable(1);
                at = back ? at with { X = unchecked(at.X - cos), Z = unchecked(at.Z + sin) } : at with { X = unchecked(at.X + cos), Z = unchecked(at.Z - sin) };
                actor.Step = at;
                Host.SetDrawnPosition(Actor, (short)(at.X >> 16), null, (short)(at.Z >> 16));
            }
        }
        else
        {
            actor.Counter = 0;
            entity.Flags0 = back ? entity.Flags0 & ~0x100000u : entity.Flags0 | 0x100000;
            entity.Flags12C &= ~0x20u;
            Advance(7);
        }
        Host.ActorChanged(Actor, ActorChange.Rotation);                      // 80072254
    }

    /// <summary>
    /// 27 (8009dc4c): stops the actor named by byte +1 (8009cdb4; none for 0xff): its motion words are cleared, it stops
    /// running (+0 bit 0), and it stands in its walk direction (+0x104 and +0x106 = +0x104 | 0x8000). If the running actor
    /// has an open dialogue window (8009cd18), the window starts closing.
    /// </summary>
    /// <summary>The entity of an actor operand (8009cdb4) that a handler writes; retail indexes past the table unchecked.</summary>
    /// <summary>
    /// 8009e574(x, z): the running actor stands at (x, z) on its walk layer (the host's placement: triangles of every layer,
    /// the height of its own, the drawn and model positions) and starts at rest: motion +0x40..+0x48, velocity +0x30..+0x38,
    /// step +0xd0..+0xd8, +0x60..+0x64, the model's +0x0c..+0x14 and +0xf0 / +0xec cleared (8009e784..8009e7d0); +0 loses
    /// 0x40000 (held height) and gains 0x400000.
    /// </summary>
    private void Place(int x, int z)
    {
        Host.PlaceActor(Actor, x, z);
        var actor = Host.Actor(Actor);
        actor.Material = Material(Actor);                                                // 80080968 -> +0x14
        if (Host.TryActorPosition(Actor, out var at)) actor.Drawn = (x, (short)(at.Y >> 16), z);   // field entity +0x40..+0x48 (8009e6c4..8009e700)
        actor.Motion40 = default; actor.Velocity = default; actor.Step = default;
        actor.ForwardX = 0; actor.ForwardZ = 0;
        actor.ObjectC = 0; actor.Lift = 0; actor.Object14 = 0;
        actor.Fall = 0; actor.Elevation = 0;
        Entity.Flags0 = (Entity.Flags0 & ~0x40000u) | 0x400000;
    }

    /// <summary>8009e810: the running actor's height y (+0x24 = y &lt;&lt; 16 through the host; +0xec and +0x72 = y).</summary>
    private void SetHeight(int y)
    {
        Host.Actor(Actor).Elevation = (short)y;
        Host.SetActorHeight(Actor, y);
    }

    private FieldScriptEntity Target(int target, string opcode)
    {
        if ((uint)target >= (uint)Entities.Length) throw Error($"{opcode} names actor {target} of {Entities.Length}");
        return Entities[target];
    }

    private void StopActor()
    {
        int target = ActorOperand(1);
        if (target != 0xff)
        {
            if ((uint)target >= (uint)Entities.Length) throw Error($"27 stops actor {target} of {Entities.Length}");
            var other = Host.Actor(target);
            other.Velocity = default; other.Motion40 = default;             // +0x30/+0x34/+0x38, +0x40/+0x44/+0x48 = 0
            Host.StopMotion(target);
            Entities[target].Flags0 |= 1;
            ushort direction = (ushort)(other.Direction | 0x8000);
            other.Direction = direction; other.Direction106 = direction;
            Host.ActorChanged(target, ActorChange.Direction);
            if (Host.DialogueWindows.Find(Actor) is int window and >= 0) CloseWindow(window);  // 8009cd18, window +0x0c = 0
        }
        Advance(2);
    }

    /// <summary>5f / 69 (8009ad6c, 8009a904): the actor stands still facing <paramref name="direction"/>: +0x104 and +0x106
    /// take it with bit 15, +0x108 too unless a field change is pending (800adb1c).</summary>
    /// <summary>8009a8dc: the octant of +0x106 ((+0x106 + 0x100) &gt;&gt; 9) + 2, wrapped to 0..7.</summary>
    private int Octant() => ((((short)Host.Actor(Actor).Direction106 + 0x100) >> 9) + 2) & 7;

    /// <summary>8009a958: the actor of operand +1 (none for 0xff) stands facing <paramref name="direction"/>, as 5f does; 4 bytes.</summary>
    private void FaceOther(int direction)
    {
        int target = ActorOperand(1);
        if (target != 0xff)
        {
            Target(target, $"{U8(0):x2}");
            var actor = Host.Actor(target); ushort word = (ushort)(direction | 0x8000);
            if (!Started) actor.Direction108 = word;                // 800adb1c
            actor.Direction = word; actor.Direction106 = word;
            Host.ActorChanged(target, ActorChange.Direction);
        }
        Advance(4);
    }

    private void Stand(int direction, int length)
    {
        var actor = Host.Actor(Actor);
        ushort word = (ushort)(direction | 0x8000);
        if (!Started) actor.Direction108 = word;
        actor.Direction = word; actor.Direction106 = word;
        Host.ActorChanged(Actor, ActorChange.Direction);
        Advance(length);
    }

    /// <summary>Turns rotation <paramref name="axis"/> (field entity +0x50 + 2*axis) by the operand (800acdec +1).</summary>
    private void Rotate(int axis, int sign) { Turn(Actor, axis, sign * ImmediateOrVariable(1)); Advance(3); }

    /// <summary>Field entity +0x50 + 2*axis of <paramref name="target"/> += turn (u16), then 80072254.</summary>
    private void Turn(int target, int axis, int turn)
    {
        var actor = Host.Actor(target);
        switch (axis)
        {
            case 0: actor.RotationX = (ushort)(actor.RotationX + turn); break;
            case 1: actor.RotationY = (ushort)(actor.RotationY + turn); break;
            default: actor.RotationZ = (ushort)(actor.RotationZ + turn); break;
        }
        Host.ActorChanged(target, ActorChange.Rotation);                       // 80072254
    }

    /// <summary>0b / fe 15 (800a1624 / 800a14f0): the object flags take 0x200 (0xf07f kept), the actor draws bank member
    /// <paramref name="member"/> (80076ac0) at its position (800a0c94); +0 |= 0x100 with 0x80 cleared, +4 loses 0x800 and
    /// the object flags lose 0x20.</summary>
    private void SpriteFromBank(int member, in FieldSpriteSetup setup)
    {
        var entity = Entity;
        entity.ObjectFlags = (ushort)((entity.ObjectFlags & 0xf07f) | 0x200);
        DrawSprite(Actor, setup);
        var words = Host.Actor(Actor); words.Drawing = setup; words.DrawnAsMember = false;
        entity.Flags0 = (entity.Flags0 | 0x100) & ~0x80u;
        entity.Flags4 &= ~0x800u;
        entity.ObjectFlags &= 0xffdf;
    }

    /// <summary>8008cf3c: a character operand; 0xfd/0xfe/0xff name the characters in party slots 0/1/2 (80062590..98),
    /// 0xfc nobody (0xff); any other value is the character itself.</summary>
    private int CharacterOperand(int value) => value switch
    {
        0xff => Host.PartyCharacter(2),
        0xfe => Host.PartyCharacter(1),
        0xfd => Host.PartyCharacter(0),
        0xfc => 0xff,
        _ => value,
    };

    /// <summary>8009fa00: the party slot holding the character, -1 for 0xff or when an empty slot (0xff) comes first.</summary>
    private int PartySlotOf(int character)
    {
        if (character == 0xff) return -1;
        for (int slot = 0; slot < 3; slot++)
        {
            int member = Host.PartyCharacter(slot);
            if (member == 0xff) return -1;
            if (member == character) return slot;
        }
        return -1;
    }

    /// <summary>
    /// 16 (800a08b8): binds this actor to a party character (operand 800acdec +1, 8008cf3c). The object flags take
    /// 0x200 (0xf07f kept). A character not in the party (8009fa00 -1) gets the absent drawing, stops (+0 bit 0, +4 bit
    /// 0x100000) and ends its slot. A present one becomes its slot's actor (8005a444); slot 0 is also the controlled
    /// actor (800b226c / 800b233e, +0 |= 0x4400, bit 0x80 cleared). Its drawing is the member's (or its Gear's while
    /// Gear graphics are on and the slot sits in its Gear, +0x22b1), the actor stands at the field entry (variable 2,
    /// 8009fa54, 800a0c94). Either way +0 |= 0x20000 and +4 |= 0x400.
    /// </summary>
    private void BindPartyMember()
    {
        int character = CharacterOperand(ImmediateOrVariable(1));
        int slot = PartySlotOf(character);
        var entity = Entity; var actor = Host.Actor(Actor);
        actor.Character = (ushort)character;
        entity.ObjectFlags = (ushort)((entity.ObjectFlags & 0xf07f) | 0x200);
        if (slot < 0)
        {
            DrawAbsent(Actor);                                    // 80076ac0(actor, 0, [8005a414], 1, 0, 0, 1)
            actor.Drawing = new FieldSpriteSetup(0, 0, 1, 0, 0, 1); actor.DrawnAsMember = false;
            entity.Flags0 |= 1;
            SlotEnded = true; Yielded = true;                                 // 800affec, 800b00c0
            entity.Flags4 |= 0x100000;
        }
        else
        {
            if (slot == 0)
            {
                Host.ControlledActor = Actor;                                 // 800b226c
                Host.Camera.Actor = Actor;                                    // 800b233e (800a0960)
                entity.Flags0 = (entity.Flags0 | 0x4400) & ~0x80u;
            }
            Host.SetPartyActor(slot, Actor);                                  // 8005a444 + 4*slot
            bool gears = Host.PartyGearGraphics;                              // 800b2268
            if (gears)
            {
                // 800a09a4..800a09fc: 80076ac0(actor, s + mode, table + table[1 + s + mode], 0, 0, (s + mode) | 0x80, 1) with
                // s the character's slot (overlay bytes 800ae294 + character) and mode 800b2268 (a1 is s + mode at 800a09d0):
                // the field's own sprite member s + mode in VRAM slot s + mode (its page origin 800b1f78 + 8 * slot, CLUT row
                // 0x1e0 + slot), CLUT bank 0.
                int at = unchecked((int)0x800ae294u) + character, member = (Host.OverlayHalf(at & ~1) >> (8 * (at & 1)) & 0xff) + Host.PartyGearMode;
                var setup = new FieldSpriteSetup(member, member, 0, 0, member | 0x80, 1);
                Host.ActorSprite(Actor, setup); DrawingsMade++;
                actor.Drawing = setup;
            }
            else
            {
                DrawPartySprite(Actor, character, slot);                   // 80076ac0 (800a0afc)
                actor.Drawing = new FieldSpriteSetup(slot, slot, 1, 0, slot, 1);
            }
            actor.DrawnAsMember = gears;
            entity.Flags0 = (entity.Flags0 | 0x400) & ~0x300u;   // 800a0a04: -0x301 is ~0x300 (bit 0 kept)
            if (gears && Host.PartySlotInGear(slot))                          // +0x22b1 + slot
            {
                // 800a0a3c..800a0ac0: the member and the slot's Gear actor (8006f990 + 4*slot) exchange their drawn objects
                // (field entity +4): the member shows the Gear's drawing, the Gear actor the member's.
                int gear = GearActors[slot];
                if ((uint)gear >= (uint)Entities.Length) throw Error($"16: party slot {slot} rides its Gear and has no Gear actor (8006f990 + 4*{slot} = {gear:x}; 5c sets it)");
                Host.SwapDrawnObjects(Actor, gear);
                entity.Flags0 = (entity.Flags0 | 0x200) & ~0x500u;   // 800a0ac8: -0x501 is ~0x500
            }
            entity.ObjectFlags &= 0xffdf;
            EnterAtEntry(Get(2));                                             // 8009fa54(variable 2), 800a0c94
            entity.Flags4 &= ~0x800u;
        }
        entity.Flags0 |= 0x20000;
        entity.Flags4 |= 0x400;
        Advance(3);
    }

    /// <summary>
    /// 8009fa54(entry): the actor stands at the entrance row (x, z, walk layer); the row's camera byte (+5; 0xff: variable 8,
    /// 800a3018) turns the camera to sector ((c + 4) &amp; 7) &lt;&lt; 9 (800af9e6, its goal 800afa0c and 800af9f0 = heading
    /// &lt;&lt; 16, 8009fac4..8009fb24) and its facing byte (+6; 0xff: variable 6) gives the actor's directions +0x104, +0x106
    /// and +0x108 (((f - 2) &amp; 7) &lt;&lt; 9 | 0x8000, 8009fb28..8009fb78). A script without the entrance table does nothing.
    /// </summary>
    private void EnterAtEntry(int entry)
    {
        if (Host.PlaceAtEntry(Actor, entry) is not { } row) return;
        int heading = FieldEntranceView.Heading((byte)row.Camera, Get);
        var camera = Host.Camera;
        camera.Heading = (short)heading; camera.HeadingGoal = (short)heading; camera.HeadingFixed = heading << 16;
        ushort direction = FieldEntranceView.Facing((byte)row.Facing, Get);
        var actor = Host.Actor(Actor); actor.Direction = direction; actor.Direction106 = direction; actor.Direction108 = direction;
        Host.ActorChanged(Actor, ActorChange.Direction);
    }

    /// <summary>
    /// fe b6 (80087e98): the actor of operand +1 (8009cdb4; 0xff does nothing) becomes the controlled actor (800b226c,
    /// 800b233e): every actor loses +0 bits 0x1000000 / 0x4000, it gains 0x4000; the followers stand (800b234e = 1) unless it
    /// is party slot 0's actor (8005a444).
    /// </summary>
    private void TakeControl()
    {
        int target = ActorOperand(2);
        if (target != 0xff)
        {
            Target(target, "fe b6");
            Trail.FollowersStand = (short)(target == Host.PartyActor(0) ? 0 : 1);
            Host.ControlledActor = target;
            foreach (var entity in Entities) entity.Flags0 &= 0xfeffbfff;
            Entities[target].Flags0 |= 0x4000;
        }
        Advance(3);
    }

    /// <summary>800adb90: fe 4a's file read is in flight until fe 4b hands it over (98 / 12 wait on it, FieldBusy).</summary>
    public int FileReadPending;

    /// <summary>
    /// fe 4a (8008ace8): while 800adb90 or 800adb2c is set it waits (the PC stays); while the disc reader is busy (8008a558)
    /// it yields. Otherwise the actor's previous file (+0x124 != -1) is freed, directory 4 file 0x77a + operand (800acdec ex
    /// +1) is read into a fresh buffer (+0x120, its number in +0x124; 80028a60 waits for it unless 800adb1c), 800adb90 = 1.
    /// </summary>
    private void LoadActorFile()
    {
        if (FileReadPending != 0 || Host.MusicStreaming) return;
        if (Host.DiscBusy) { Yielded = true; return; }
        int file = ImmediateOrVariable(2) + 0x77a;
        Host.Actor(Actor).File = (short)file;
        Host.ReadActorFile(Actor, file);
        FileReadPending = 1;
        Advance(4);
        Yielded = true;
    }

    /// <summary>fe 4b (8008a9ac): once the disc reader is idle, 800adb90 = 0 and the file fe 4a read goes to the actor's drawn
    /// object (+0x4c, 80021bf0); the frame yields either way.</summary>
    private void BindActorFile()
    {
        Yielded = true;
        if (Host.DiscBusy) return;
        FileReadPending = 0;
        Host.BindActorFile(Actor);
        Advance(2);
    }

    /// <summary>800b21b4 (fe 47; 0x80 at field init 800709d4): the turn rate of the facing pass (80073d20) for actors with
    /// +4 bit 0x2000 (others turn at their +0x11e).</summary>
    public short TurnRate = 0x80;

    /// <summary>
    /// 59 (8009f4cc) / fe 01 (8009f424): a wander step. +0x102 counts the frames; every 16th draws the kernel random
    /// (8003fa38): 59 stands the actor (+0x106 | 0x8000) when the draw has a bit of 0x30, otherwise (and fe 01 always) the
    /// walk direction turns by 0x200 (minus on an odd draw) from +0x106. +0x104 takes that (or +0x106 as it is); the frame
    /// yields.
    /// </summary>
    private void Wander(bool stands)
    {
        var actor = Host.Actor(Actor);
        actor.Frames = (short)(actor.Frames + 1);
        int direction = (short)actor.Direction106;
        if ((actor.Frames & 0xf) == 0)
        {
            int draw = Host.KernelRandom();
            if (stands && (draw & 0x30) != 0) { actor.Direction106 |= 0x8000; direction = (short)actor.Direction106; }
            else direction = ((short)actor.Direction106 + ((draw & 1) != 0 ? -0x200 : 0x200)) & 0xfff;
        }
        actor.Direction = (ushort)direction;
        Host.ActorChanged(Actor, ActorChange.Direction);
        Yielded = true;
        Advance(stands ? 1 : 2);
    }

    /// <summary>
    /// fe 21 (800a06e8): this actor is drawn as a party character (operand 800acdec +1, 8008cf3c) without becoming its
    /// slot's actor. Object flags 0xf07f | 0x200. A character not in the party (8009fa00 -1) gets the absent drawing and
    /// stops (+0 bit 0, +4 bit 0x100000, slot ended and yielded); otherwise the member's drawing with CLUT bank 2
    /// (80076ac0(actor, slot, [8005a414 + 4*slot], 2, 0, slot, 1)) where the actor stands (800a0c94; 800afd20 = -0xc0 has no
    /// reader), +0 |= 0x100 with 0x80 cleared, +0x58 bit 0x20 cleared.
    /// </summary>
    private void DrawPartyMember()
    {
        int character = CharacterOperand(ImmediateOrVariable(2));
        int slot = PartySlotOf(character);
        var entity = Entity;
        entity.ObjectFlags = (ushort)((entity.ObjectFlags & 0xf07f) | 0x200);
        if (slot < 0)
        {
            DrawAbsent(Actor);
            Host.Actor(Actor).Drawing = new FieldSpriteSetup(0, 0, 1, 0, 0, 1); Host.Actor(Actor).DrawnAsMember = false;
            entity.Flags0 |= 1;
            SlotEnded = true; Yielded = true;                                 // 800affec, 800b00c0
            entity.Flags4 |= 0x100000;
        }
        else
        {
            DrawPartySprite(Actor, character, slot, 2);
            Host.Actor(Actor).Drawing = new FieldSpriteSetup(slot, slot, 2, 0, slot, 1); Host.Actor(Actor).DrawnAsMember = false;
            entity.ObjectFlags &= 0xffdf;
            entity.Flags0 = (entity.Flags0 | 0x100) & ~0x80u;
        }
        Advance(4);
    }

    /// <summary>
    /// a7 (8009f5f4): the player's control step. An actor that is not the controlled one (+0 bit 0x4000 clear) marks
    /// itself idle (+0 |= 0x1000000) unless 800b21ce is set. The controlled actor stands still (+0x104 = 0x8000) while a
    /// dialogue choice waits (some 800c2a14 + 0x498*i word is 0, set by a9) or 800b2176 holds control; otherwise the host runs
    /// the frame's control from the pad (8009f674..8009f9a4: pad direction against the camera into +0x104, the talk
    /// check 80081f5c, the run counters).
    /// </summary>
    private void PlayerControl()
    {
        var entity = Entity;
        if ((entity.Flags0 & 0x4000) == 0)
        {
            if (!Host.IdleMarksSuppressed) entity.Flags0 |= 0x1000000;
            return;
        }
        var actor = Host.Actor(Actor);
        if (Host.DialogueWindows.AnyOpen() || Host.PlayerControlHeld)
        {
            actor.Direction = 0x8000;
            Host.ActorChanged(Actor, ActorChange.Direction);
            return;
        }
        int pad = Host.Buttons & 0xffff;
        if (pad >> 12 != 0) RandomEncounter();                              // 80079288
        Host.PlayerControlTicked = true;                                     // 8009f6a4: 800adb68 = 1
        JumpControl(entity, actor);                                          // 8009f6a8..8009f90c
        int direction = Host.OverlayHalf((Host.AlternatePadDirections ? AlternatePadDirections : PadDirections) + 2 * ((pad >> 12) ^ 0xf));
        if ((direction & 0x8000) == 0) direction = (direction - Host.Camera.ViewHeading) & 0xfff; // 800af98c
        actor.Direction = (ushort)direction;
        Host.ActorChanged(Actor, ActorChange.Direction);
    }
    /// <summary>800adb02: the frames the controlled actor stood still on a 0x400000 material (a7, 8009f6a8; 0 at field start
    /// 800708a0).</summary>
    public short StillFrames;
    /// <summary>800adb28: the trail head index (800b2360) when the last jump began (a7).</summary>
    public int JumpTrailIndex;

    /// <summary>
    /// 8009f6a8..8009f90c, a7's jump: on a material with 0x400000 the frames the actor stood still (+0x68.. equal to its
    /// position) count in 800adb02 (any other material clears it); past 0x20 they stay 0x20 and, with 0x80 held (800afe9c),
    /// not jumping or falling (+0 &amp; 0x1800) and no menu requested (800adb64 = 0xff), the actor jumps. Without the launch
    /// (800b2344 = 0) 0x80 pressed this frame (800c2694) jumps the same way off any other material. A jump the material's
    /// jump classes do not block (80081f5c: (+0 &gt;&gt; 9 &amp; 3) &amp; (+0x14 &gt;&gt; 3)) sets +0 bit 0x800 and keeps the trail head
    /// (800b2360) in 800adb28. With the launch, 0x80 pressed while 800b2342 is 0 (and no menu) launches the same way, +0xe8 =
    /// 0xff, 800b2342 = 800b2340; 800b2342 then drops by one every frame it is not 0.
    /// </summary>
    private void JumpControl(FieldScriptEntity entity, FieldActor actor)
    {
        var at = Host.ActorPosition(Actor);
        if ((actor.Material & 0x400000) == 0) StillFrames = 0;
        else if ((short)actor.Previous.X == (short)(at.X >> 16) && (short)actor.Previous.Y == (short)(at.Y >> 16) && (short)actor.Previous.Z == (short)(at.Z >> 16))
            StillFrames++;
        bool Blocked() => ((entity.Flags0 >> 9 & 3) & ((uint)actor.Material >> 3)) != 0;      // 80081f5c
        void Jump() { entity.Flags0 |= 0x800; JumpTrailIndex = Trail.Index[0]; }
        if (StillFrames > 0x20)
        {
            StillFrames = 0x20;
            if ((Host.Buttons & 0x80) != 0 && (entity.Flags0 & 0x1800) == 0 && Host.Menus.Request == FieldMenus.None)
            {
                if (!Blocked()) Jump();
                return;
            }
        }
        int pressed = Host.PressedButtons;
        if ((short)Host.LaunchEnabled == 0)
        {
            if ((pressed & 0x80) != 0 && (entity.Flags0 & 0x1800) == 0 && (actor.Material & 0x400000) == 0 && Host.Menus.Request == FieldMenus.None && !Blocked()) Jump();
            return;
        }
        if ((pressed & 0x80) != 0)
        {
            if ((short)Host.LaunchCounter != 0) { Host.LaunchCounter = (short)(Host.LaunchCounter - 1); return; }
            if (Host.Menus.Request == FieldMenus.None && !Blocked())
            {
                Jump();
                actor.Animation = 0xff;
                Host.LaunchCounter = (ushort)Host.LaunchTicks;
            }
        }
        if ((short)Host.LaunchCounter != 0) Host.LaunchCounter = (short)(Host.LaunchCounter - 1);
    }

    /// <summary>fe 41 / fe 42 (8009fc48 / 8009fcac): the party slot's member sits in (1) or leaves (0) its Gear (campaign
    /// +0x22b1 + slot; operands of 3 or more name slot 2), then 8009fd10 restarts the slot's Gear record {field, x, z}
    /// (words 21..29) at the current field (8004f34c).</summary>
    private void GearSeat(bool boarded)
    {
        int slot = ImmediateOrVariable(2);
        if (slot >= 3) slot = 2;
        if (slot < 0) throw Error($"fe {(boarded ? 0x41 : 0x42):x2} seats party slot {slot}: retail writes the campaign byte before +0x22b1");
        if (boarded) Host.BoardGear(slot); else Host.LeaveGear(slot);
        Set(0x2a + slot * 6, Host.CurrentField & 0xfff); Set(0x2c + slot * 6, 0); Set(0x2e + slot * 6, 0);
        Advance(4);
    }

    /// <summary>d7 / d8 / d9 (800946bc / 80094710 / 80094764): +0x12c bits 0..1 = the drawn model's extra rotation axis (1 x,
    /// 2 y, 3 z; d9 ors 3 in), +0x70 = the angle (operand 800acdec +1); the draw pass (80074b04..80074ba4) turns the model
    /// matrix by it (8003f738, 80049bdc).</summary>
    private void Tilt(int axis, bool or)
    {
        Entity.Flags12C = or ? Entity.Flags12C | 3 : (Entity.Flags12C & ~3u) | (uint)axis;
        int angle = (ushort)ImmediateOrVariable(1);
        Host.ActorTilt(Actor, (int)(Entity.Flags12C & 3), angle);
        Advance(3);
    }

    private ushort DirectionToward(int fromActor, int toActor)
    {
        var from = Host.ActorPosition(fromActor);
        var to = Host.ActorPosition(toActor);
        return (ushort)(-Host.Ratan2(unchecked(to.Z - from.Z), unchecked(to.X - from.X)) | 0x8000);
    }

    private void FaceTarget(int target, string opcode)
    {
        Target(target, opcode);
        ushort direction = DirectionToward(Actor, target);
        var actor = Host.Actor(Actor);
        actor.Direction = direction;
        actor.Direction106 = direction;
        Host.ActorChanged(Actor, ActorChange.Direction);
    }
}
