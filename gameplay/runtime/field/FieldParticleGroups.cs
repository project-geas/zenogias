// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;

namespace Xeno.Field;

/// <summary>What the particle pass reads outside its groups: the kernel generator and the field's actors.</summary>
public interface IFieldParticleSource
{
    /// <summary>8003fa38 rand() (0..0x7fff) on the campaign's one seed.</summary>
    int Random();
    /// <summary>Script entity +0x20 / +0x24 / +0x28 (16.16) of field actor <paramref name="actor"/> (800afb10 + 0x5c a, +0x4c).</summary>
    Fixed3 EntityPosition(int actor);
    /// <summary>Script entity +0x108, the facing.</summary>
    int EntityFacing(int actor);
    /// <summary>Script entity +0xf4 (lhu), the x scale.</summary>
    int EntityScale(int actor);
    /// <summary>Field actor +0x2c, the draw pass's whole matrix.</summary>
    GteMatrix WholeMatrix(int actor);
    /// <summary>801e72cc: the world frame of rig slot <paramref name="slot"/>'s skeleton record <paramref name="record"/>.</summary>
    GteMatrix RigRecordFrame(int slot, int record);
    /// <summary>801e72cc's matrix write; null means the caller's stack rotation remains unwritten.</summary>
    GteMatrix? RigRecordFrameIfWritten(int slot, int record) => RigRecordFrame(slot, record);
}

/// <summary>The words of one frame's particle pass besides the groups: the view matrix 800afa64 (copied at 800a96b4), the
/// drawn view heading 800af98e, the drawn pitch 800b00b4, the GTE screen (H, OFX, OFY), the ordering-table shift 80050100
/// and the draw buffer 800adb08.</summary>
public readonly record struct FieldParticleView(GteMatrix View, int ViewHeading, int Pitch, int H, int OffsetX, int OffsetY, int Buffer, int OtShift = 2);

/// <summary>One particle's packet (POLY_FT4 at record +0x50 / +0x78): colour and the four screen corners.</summary>
public struct FieldParticlePacket
{
    public byte R, G, B;
    public short X0, Y0, X1, Y1, X2, Y2, X3, Y3;
}

/// <summary>
/// One particle record (0xc0 bytes, 800a99a8 allocates count of them per bank): +0 live, +2 frames to birth, +4 frames to
/// live, +6 angle, +8.. position (words; 1/4096 field unit after birth), +0x18.. velocity, +0x28.. gravity, +0x38.. size,
/// +0x40.. its change, +0x48.. colour, +0x4c.. its change (signed), +0x50 / +0x78 the two packets (POLY_FT4), +0xa0.. the
/// four corners (SVECTOR, z 0) 800a8eac builds from the shape.
/// </summary>
public sealed class FieldParticle
{
    /// <summary>A stopped Life=1 particle whose birth met an empty rig. Its native stack rotation, hence spatial words,
    /// are unknown. It still completes the ordinary birth/life/group schedule, but must never become drawable.</summary>
    public bool RetiringUnwrittenFrame { get; internal set; }
    public ushort Live, Birth, Life;
    public short Angle;
    public int X, Y, Z, Vx, Vy, Vz, Gx, Gy, Gz;
    public short Width, Height, Depth, WidthDelta, HeightDelta, DepthDelta;
    public byte R, G, B, RedDelta, GreenDelta, BlueDelta;
    public readonly FieldParticlePacket[] Packets = new FieldParticlePacket[2];
    /// <summary>+0xa0..+0xb8: corners 0..3 (x, y; z 0).</summary>
    public readonly short[] Corners = new short[8];
    /// <summary>Packet texels (u, v of corners 0..3), CLUT and page word (800a8eac: shape table, CLUT (256, 247), page (960, 256)
    /// 4-bit with the blend rate).</summary>
    public readonly byte[] Texels = new byte[8];
    public ushort Clut, Page;
}

/// <summary>A started group: the eight banks as 800a99a8 copied them (with the group's own +0x50 word) and their particles.</summary>
public sealed class FieldParticleGroup
{
    public readonly FieldParticleBank[] Banks = new FieldParticleBank[FieldParticles.Banks];
    public readonly FieldParticle[][] Particles = new FieldParticle[FieldParticles.Banks][];
}

/// <summary>One packet the frame linked: the particle, its group and bank, the ordering-table entry and the packet.</summary>
public readonly record struct FieldParticleDraw(int Group, int Bank, int Index, int Entry, FieldParticlePacket Packet, FieldParticle Particle, int Blend, int Shape);

/// <summary>
/// The field's particle groups as the field overlay runs them: 800a99a8 starts a group of an actor from the eight templates
/// (<see cref="FieldParticles"/>, 800b02cc), 800a98e8 stops an actor's groups, and the pass 800a9688 (from the draw at
/// 80075614) ages, emits (800aa6b4), moves (800a9f18) and draws (800a9b54) every particle: four corners about the particle's
/// place, turned by its angle in the screen plane and scaled by its size, projected (RotTransPers4 8004a7bc) through the
/// view 800afa64 and linked at the ordering-table entry of their average depth (biased by the bank's order).
/// </summary>
public sealed class FieldParticleGroups
{
    public const int Groups = 64, ParticleSize = 0xc0;
    /// <summary>800c3918: the groups (null: free, 800b14b0 0).</summary>
    public readonly FieldParticleGroup?[] Group = new FieldParticleGroup?[Groups];
    /// <summary>800b0108: each group's actor (-1 free; 800a9274 sets all to -1).</summary>
    public readonly short[] Owner = new short[Groups];
    /// <summary>800adb44: the actor of the last start.</summary>
    public int LastActor;
    /// <summary>This frame's linked packets in link order.</summary>
    public readonly List<FieldParticleDraw> Drawn = new();

    private readonly byte[] _overlay;
    /// <summary>
    /// 800a9f18's birth matrix at its sp+0x30: every birth writes its rotation there (RotMatrix 8003f738 for spaces 0 / 3,
    /// the actor's matrix for 2, 801e72cc for 1) after 800a9f64 zeroed the translation words. The particle pass
    /// (800a96f0..800a9828) calls the spawn 800aa6b4 and 800a9f18 from the same depth; the spawn's frame ends above that
    /// slot and its callees (800a987c, 8003fa38, 8003f8cc, 8003f8b0) do not reach it, so the rotation a birth finds there
    /// when 801e72cc writes nothing (the rig slot freed, 801e8030 nulled 801f8670[slot]) is the last birth's of the pass.
    /// Between passes other code runs at that depth, so a slot left over from an earlier frame is that code's word; it is
    /// kept as the last birth's rotation, which moves only that particle's direction about the origin. Null until a birth
    /// has written it.
    /// </summary>
    private GteMatrix? _birthRotation;
    private const int OverlayBase = unchecked((int)0x8006faf0), ShapeTable = unchecked((int)0x800af27c), ViewOctants = unchecked((int)0x800af474);
    /// <summary>800a8eac: 80043a1c(0, rate, 0x3c0, 0x140) and 80043a58(0x100, 0xf7).</summary>
    private static ushort Page(int rate) => (ushort)((rate & 3) << 5 | 0x3c0 >> 6 | (0x140 & 0x100) >> 4);
    public const ushort ParticleClut = 0xf7 << 6 | 0x100 >> 4;

    public FieldParticleGroups(byte[] overlay)
    {
        _overlay = overlay;
        Array.Fill(Owner, (short)-1);
    }

    private short OverlayHalf(int address) => XenoBinary.S16(_overlay, address - OverlayBase);

    /// <summary>800a99a8(actor): a free group (800a98b4: the first of 64 with 800b14b0 clear; none: -1, nothing started)
    /// takes the actor and a copy of the eight templates; each bank with particles gets count records (live 0) built by
    /// 800a8eac from its shape (+0x54) and blend ((+0x2a &gt;&gt; 8) + 1) &amp; 3.</summary>
    public int Start(int actor, FieldParticles templates)
    {
        int group = Array.IndexOf(Group, null);
        if (group < 0) return -1;
        LastActor = actor;
        var started = new FieldParticleGroup();
        Owner[group] = (short)actor;
        for (int bank = 0; bank < FieldParticles.Banks; bank++)
        {
            var copy = started.Banks[bank] = templates.Bank[bank].Copy();
            if (copy.Count == 0) { started.Particles[bank] = []; continue; }
            if (copy.Count < 0) throw new InvalidOperationException($"Particle bank {bank} of actor {actor} has count {copy.Count}: 800a99a8 allocates a negative size (80031bdc).");
            var particles = started.Particles[bank] = new FieldParticle[copy.Count];
            for (int index = 0; index < particles.Length; index++) particles[index] = Build(copy.Shape, (copy.Flags >> 8) + 1 & 3);
        }
        Group[group] = started;
        return group;
    }

    /// <summary>800a8eac(particle, shape, rate): packets with colour 0x80 and the shape's texels (u0, v0 + 0x40; u1 - 1,
    /// v1 + 0x40; u2, v2 + 0x3f; u3 - 1, v3 + 0x3f, each clamped to 0..0xff by 8007a44c), CLUT and page; corners
    /// (cx -/+ hw, cy -/+ hh) x 16 from the shape table 800af27c (0x18 bytes: hw, hh, cx, cy, then the texel corners).</summary>
    private FieldParticle Build(int shape, int rate)
    {
        int at = ShapeTable + 0x18 * shape;
        int hw = (ushort)OverlayHalf(at), hh = (ushort)OverlayHalf(at + 2), cx = (ushort)OverlayHalf(at + 4), cy = (ushort)OverlayHalf(at + 6);
        var particle = new FieldParticle();
        short left = (short)((cx << 4) - (hw << 4)), top = (short)((cy << 4) - (hh << 4)), right = (short)((hw << 4) + (cx << 4)), bottom = (short)((hh << 4) + (cy << 4));
        particle.Corners[0] = left; particle.Corners[1] = top; particle.Corners[2] = right; particle.Corners[3] = top;
        particle.Corners[4] = left; particle.Corners[5] = bottom; particle.Corners[6] = right; particle.Corners[7] = bottom;
        static byte Texel(int value) => (short)value < 0 ? (byte)0 : (short)value >= 0x100 ? (byte)0xff : (byte)value;
        int[] adjust = [0, 0x40, -1, 0x40, 0, 0x3f, -1, 0x3f];
        for (int k = 0; k < 8; k++) particle.Texels[k] = Texel((ushort)OverlayHalf(at + 8 + 2 * k) + adjust[k]);
        particle.Clut = ParticleClut; particle.Page = Page(rate);
        for (int buffer = 0; buffer < 2; buffer++) { particle.Packets[buffer].R = 0x80; particle.Packets[buffer].G = 0x80; particle.Packets[buffer].B = 0x80; }
        return particle;
    }

    /// <summary>800a98e8(actor, mode): every group of the actor stops emitting (bank 0's +4 and +2 cleared, then 800a9374:
    /// each bank with particles +4 = 0); with a mode other than 0 also each particle's life becomes 1 (800a93cc), so it
    /// ends on its next pass without being drawn.</summary>
    public void Stop(int actor, int mode)
    {
        for (int group = 0; group < Groups; group++)
        {
            if (Owner[group] != actor || Group[group] is not { } running) continue;
            running.Banks[0].EmissionTicks = 0; running.Banks[0].Delay = 0;
            for (int bank = 0; bank < FieldParticles.Banks; bank++)
            {
                var b = running.Banks[bank];
                if (b.Count == 0) continue;
                b.EmissionTicks = 0;
                if (mode != 0) foreach (var particle in running.Particles[bank]) particle.Life = 1;
            }
        }
    }

    /// <summary>800a92ac: the group is freed (its records too) and its actor cleared.</summary>
    public void Free(int group) { Group[group] = null; Owner[group] = -1; }

    /// <summary>800a9460 / 800a9274: every group freed, every actor cleared.</summary>
    public void Clear() { Array.Clear(Group); Array.Fill(Owner, (short)-1); Drawn.Clear(); }

    public bool Any { get { foreach (var group in Group) if (group != null) return true; return false; } }

    /// <summary>
    /// 800a9688 (once per frame unless 800adb34 suspends it): for each running group and each bank with particles, a bank
    /// still waiting (+2) counts down; otherwise each record runs 800a9f18, a dead one first born (800aa6b4) while the bank
    /// emits (+4; 0x7fff: for ever, else counted down after its records). A group none of whose banks waited, emitted or ran
    /// a record is freed (800a92ac).
    /// </summary>
    public void Frame(IFieldParticleSource source, in FieldParticleView view)
    {
        Drawn.Clear();
        for (int group = 0; group < Groups; group++)
        {
            if (Group[group] is not { } running) continue;
            bool busy = false;
            for (int bank = 0; bank < FieldParticles.Banks; bank++)
            {
                var b = running.Banks[bank];
                if (b.Count == 0) continue;
                int spacing = 0;
                if (b.Delay != 0) { busy = true; b.Delay--; continue; }
                var particles = running.Particles[bank];
                for (int index = 0; index < b.Count; index++)
                {
                    var particle = particles[index];
                    if ((short)particle.Live == 0)
                    {
                        if (b.EmissionTicks == 0) continue;
                        Born(source, b, particle, ref spacing, view);
                    }
                    Update(source, b, particle, view, group, bank, index);
                    busy = true;
                }
                if (b.EmissionTicks == 0) continue;
                if ((ushort)b.EmissionTicks != 0x7fff) b.EmissionTicks--;
                busy = true;
            }
            if (!busy) Free(group);
        }
    }

    /// <summary>800a987c(n): (rand() * n + 1) &gt;&gt; 15.</summary>
    private static int Scaled(IFieldParticleSource source, int n) => unchecked(source.Random() * n + 1) >> 15;

    /// <summary>800aa6b4(bank, particle, spacing): live; birth after the bank's spacing (+0x56) more than the last one;
    /// life +0x58; the angle random (+0x2a bit 0) or +0x76; the start a random point of the start spread (+0x26; all of it
    /// with 0x80, on the x line with 0x40) about the start plus the view offset of the actor's octant (800af474 by
    /// (800af98e + facing) &amp; 0xfff &gt;&gt; 9); the velocity toward a random point of the end spread (+0x28) about the
    /// end; gravity, size, colour and their changes from the bank.</summary>
    private void Born(IFieldParticleSource source, FieldParticleBank b, FieldParticle p, ref int spacing, in FieldParticleView view)
    {
        p.RetiringUnwrittenFrame = false;
        p.Live = 1;
        p.Birth = (ushort)(b.StartDelay + spacing); spacing += (ushort)b.StartDelay;
        p.Life = (ushort)b.EndDelay;
        p.Angle = (b.Flags & 1) != 0 ? (short)(source.Random() & 0xfff) : b.Angle;
        int reach = (b.Flags & 0x80) == 0 ? Scaled(source, (ushort)b.StartRange) : (ushort)b.StartRange;
        int turn = Scaled(source, 0xfff);
        int x = Xeno.Battling.BattlingMath.Cos(turn) * reach >> 12;
        int z = (b.Flags & 0x40) == 0 ? Xeno.Battling.BattlingMath.Sin(turn) * reach >> 12 : 0;
        int octant = _overlay[ViewOctants + ((short)view.ViewHeading + (short)source.EntityFacing(b.Actor) & 0xfff) / 0x200 - OverlayBase];
        x += b.StartX + b.Views[2 * octant]; z += b.StartZ + b.Views[2 * octant + 1];
        int y = b.StartY;
        p.X = x; p.Z = z; p.Y = y;
        int end = Scaled(source, (ushort)b.EndRange);
        int endX = b.EndX + (Xeno.Battling.BattlingMath.Cos(turn) * end >> 12), endZ = b.EndZ + (Xeno.Battling.BattlingMath.Sin(turn) * end >> 12);
        p.Vx = endX - x; p.Vy = b.EndY - y; p.Vz = endZ - z;
        p.Gx = b.GravityX; p.Gy = b.GravityY; p.Gz = b.GravityZ;
        p.Width = b.Width; p.Height = b.Height; p.Depth = b.Depth; p.WidthDelta = b.WidthDelta; p.HeightDelta = b.HeightDelta; p.DepthDelta = b.DepthDelta;
        p.R = b.Red; p.G = b.Green; p.B = b.Blue; p.RedDelta = b.RedDelta; p.GreenDelta = b.GreenDelta; p.BlueDelta = b.BlueDelta;
    }

    /// <summary>
    /// 800a9f18(bank, particle, view). Waiting for birth (+2): counted down; on the frame it reaches 0 the particle is placed
    /// (no draw): the emission frame by the bank's space (+0x2a bits 4..5; 0: the actor's place turned by its facing, 1: rig
    /// record +0x74 of slot +0x72 (801e72cc), 2: the actor's whole matrix, 3: as 0 with the actor's scale +0xf4 in the
    /// group's +0x50, else 0x1000); the velocity turned into it, normalised (VectorNormal), times the bank's speed and speed
    /// scale; the position turned into it (space 3: divided by the scale, the offset's height applied upright to the camera,
    /// RotMatrix 8004abbc of (pitch - 0x400, -heading, 0)), x 4096. Alive: velocity += gravity, size += its change, position
    /// += velocity, colour += its change (clamped 0..0xff, 800a9b1c); drawn (800a9b54) unless its life is 1; when the life
    /// counts to 0 it dies.
    /// </summary>
    private void Update(IFieldParticleSource source, FieldParticleBank b, FieldParticle p, in FieldParticleView view, int group, int bank, int index)
    {
        if (p.Birth != 0)
        {
            if (--p.Birth != 0) return;
            int space = b.Flags >> 4 & 3;
            GteMatrix frame; int ox, oy, oz; bool scaled = false;
            if (space is 0 or 3)
            {
                frame = PsxGte.RotMatrix(0, (short)source.EntityFacing(b.Actor), 0);
                var place = source.EntityPosition(b.Actor);
                ox = (short)(place.X >> 16); oy = (short)(place.Y >> 16); oz = (short)(place.Z >> 16);
                if (space == 3) { scaled = true; b.Word50 = (short)source.EntityScale(b.Actor); }
                else b.Word50 = 0x1000;
            }
            else
            {
                if (space == 1)
                {
                    // 800a9f64 clears only the stack translation; 801e72cc writes nothing for an empty rig slot, so the
                    // birth turns by the last birth's rotation (_birthRotation) about the origin. Before any birth has
                    // written it, only a pending birth Stop(1) left (Life 1, emission 0) is admitted: it never draws
                    // (800aa634 skips Draw and the next alive pass retires it), so its spatial words are unobserved.
                    if (source.RigRecordFrameIfWritten(b.Rig, b.Bone) is { } recorded) frame = recorded;
                    else if (_birthRotation is { } stale) frame = stale with { TX = 0, TY = 0, TZ = 0 };
                    else
                    {
                        if (p.Life != 1 || b.EmissionTicks != 0)
                            throw new InvalidOperationException($"800a9f18: group {group} owner {Owner[group]} bank {bank} particle {index} rig {b.Rig} bone {b.Bone} birth 1 life {p.Life} emission {b.EmissionTicks}: 801e72cc left an observable stack rotation unwritten.");
                        b.Word50 = 0x1000;
                        p.RetiringUnwrittenFrame = true;
                        return; // the native birth pass does not decrement Life or draw
                    }
                }
                else frame = source.WholeMatrix(b.Actor);
                (ox, oy, oz) = PsxGte.RotTrans(frame, b.StartX, b.StartY, b.StartZ);
                b.Word50 = 0x1000;
            }
            _birthRotation = frame;
            frame = frame with { TX = 0, TY = 0, TZ = 0 };
            var turned = PsxGte.RotTransShort(frame, p.Vx, p.Vy, p.Vz);
            Xeno.Battling.BattlingMath.Normalize(turned.X, turned.Y, turned.Z, out var unit);
            p.Vx = unchecked((unchecked(unit.X * b.Speed) >> 12) * b.SpeedScale);
            p.Vy = unchecked((unchecked(unit.Y * b.Speed) >> 12) * b.SpeedScale);
            p.Vz = unchecked((unchecked(unit.Z * b.Speed) >> 12) * b.SpeedScale);
            if (scaled) { p.X = unchecked(p.X * b.Word50) >> 12; p.Y = unchecked(p.Y * b.Word50) >> 12; p.Z = unchecked(p.Z * b.Word50) >> 12; }
            var (x, y, z) = PsxGte.RotTrans(frame, p.X, p.Y, p.Z);
            if (scaled)
            {
                var upright = RotMatrixZyx((short)(view.Pitch - 0x400), (short)-view.ViewHeading, 0);
                var lifted = RotLong(upright, 0, y, 0);
                x = unchecked(x + lifted.X); y = lifted.Y; z = unchecked(z + lifted.Z);
                if (b.Word50 == 0) throw new InvalidOperationException($"800a9f18: particle scale (group +0x50, actor {b.Actor} +0xf4) is 0; the division by it (800aa480) has no result.");
                int divisor = 0x1000000 / b.Word50;
                p.X = unchecked((ox + x) * divisor); p.Y = unchecked((oy + y) * divisor); p.Z = unchecked((oz + z) * divisor);
            }
            else { p.X = unchecked(ox + x) << 12; p.Y = unchecked(oy + y) << 12; p.Z = unchecked(oz + z) << 12; }
            return;
        }
        if (p.RetiringUnwrittenFrame)
        {
            if (p.Life != 1 || b.EmissionTicks != 0)
                throw new InvalidOperationException("800a9f18: an unwritten retiring particle cannot become observable.");
        }
        else
        {
            p.Vx = unchecked(p.Vx + p.Gx); p.Vy = unchecked(p.Vy + p.Gy); p.Vz = unchecked(p.Vz + p.Gz);
        }
        p.Width += p.WidthDelta; p.Height += p.HeightDelta; p.Depth += p.DepthDelta;
        if (!p.RetiringUnwrittenFrame) { p.X = unchecked(p.X + p.Vx); p.Y = unchecked(p.Y + p.Vy); p.Z = unchecked(p.Z + p.Vz); }
        p.R = Step(p.R, (sbyte)p.RedDelta); p.G = Step(p.G, (sbyte)p.GreenDelta); p.B = Step(p.B, (sbyte)p.BlueDelta);
        if (p.Life != 1) Draw(p, b, view, group, bank, index);
        if (--p.Life == 0) p.Live = 0;
    }

    /// <summary>800a9b1c: a colour byte plus a signed change, at most 0xff, at least 0.</summary>
    private static byte Step(byte value, int change) => (byte)Math.Clamp(value + change, 0, 0xff);

    /// <summary>
    /// 800a9b54(particle, view, angle, order, scale, space): M = RotMatrix(0, 0, angle) at the particle's place (+8.. &gt;&gt; 12);
    /// C = CompMatrix(view, M) (space 3: the view scaled by the group's +0x50 first) with M's rotation kept and scaled by the
    /// size (+0x38..; space 3: and by the group scale after the translation is set); the corners through RotTransPers4 into
    /// the packet of buffer 800adb08 with the colour; the entry is the average depth (AVSZ4, ZSF4 0x100) &gt;&gt; 80050100,
    /// by the order: 0 entry 1, 1 sixteen nearer, 2 itself, 3 sixteen farther; linked when 1..0xfff.
    /// </summary>
    private void Draw(FieldParticle p, FieldParticleBank b, in FieldParticleView view, int group, int bank, int index)
    {
        int space = b.Flags >> 4 & 3, order = b.Flags >> 1 & 3, scale = b.Word50;
        var m = PsxGte.RotMatrix(0, 0, p.Angle) with { TX = p.X >> 12, TY = p.Y >> 12, TZ = p.Z >> 12 };
        var parent = space == 3 ? PsxGte.ScaleMatrix(view.View, scale, scale, scale) : view.View;
        var c = PsxGte.CompMatrix(parent, m);
        c = PsxGte.ScaleMatrix(m with { TX = c.TX, TY = c.TY, TZ = c.TZ }, p.Width, p.Height, p.Depth);
        if (space == 3) c = PsxGte.ScaleMatrix(c, scale, scale, scale);
        ref var packet = ref p.Packets[view.Buffer & 1];
        packet.R = p.R; packet.G = p.G; packet.B = p.B;
        int sum = 0;
        for (int corner = 0; corner < 4; corner++)
        {
            var point = FieldProjection.Rtps(c, (p.Corners[2 * corner], p.Corners[2 * corner + 1], 0), view.H, view.OffsetX, view.OffsetY);
            short sx = (short)point.X, sy = (short)point.Y;
            switch (corner)
            {
                case 0: packet.X0 = sx; packet.Y0 = sy; break;
                case 1: packet.X1 = sx; packet.Y1 = sy; break;
                case 2: packet.X2 = sx; packet.Y2 = sy; break;
                default: packet.X3 = sx; packet.Y3 = sy; break;
            }
            sum += point.Z;
        }
        int otz = Math.Clamp(0x100 * sum >> 12, 0, 0xffff) >> view.OtShift;
        int entry = order switch { 0 => 1, 1 => otz - 0x10, 2 => otz, _ => otz + 0x10 };
        if ((uint)(entry - 1) >= 0xfff) return;
        Drawn.Add(new(group, bank, index, entry, packet, p, (b.Flags >> 8) + 1 & 3, b.Shape));
    }

    /// <summary>RotMatrix 8004abbc: rows (cy cz, sx sy cz - sz cx, cx sy cz + sx sz), (sz cy, sx sy sz + cx cz, cx sy sz - sx cz),
    /// (-sy, sx cy, cx cy), each product &gt;&gt; 12 in the routine's order; a negative angle reads the table at its negation's
    /// low 12 bits with the sine negated.</summary>
    public static GteMatrix RotMatrixZyx(short ax, short ay, short az)
    {
        var m = new Xeno.Battling.BattlingMatrix();
        Xeno.Battling.BattlingMath.RotMatrixZyx(ax, ay, az, ref m);
        return new(m.M00, m.M01, m.M02, m.M10, m.M11, m.M12, m.M20, m.M21, m.M22, 0, 0, 0);
    }

    /// <summary>ApplyRotMatrixLV 8004998c on the rotation of <paramref name="m"/> (<see cref="Xeno.Battling.BattlingMath.Apply"/>).</summary>
    private static (int X, int Y, int Z) RotLong(in GteMatrix m, int x, int y, int z)
    {
        var b = new Xeno.Battling.BattlingMatrix { M00 = m.M11, M01 = m.M12, M02 = m.M13, M10 = m.M21, M11 = m.M22, M12 = m.M23, M20 = m.M31, M21 = m.M32, M22 = m.M33 };
        Xeno.Battling.BattlingMath.Apply(b, new Xeno.Battling.BattlingVector(x, y, z), out var r);
        return (r.X, r.Y, r.Z);
    }
}
