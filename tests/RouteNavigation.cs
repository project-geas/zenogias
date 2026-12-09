// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Xeno.Battling;
using Xeno.Disc;
using Xeno.Field;

namespace Xeno.Tests;

/// <summary>
/// The recording driver's field navigator, ported unchanged from the disc 1 route driver
/// (tests/ValidateDiscOpening.cs at a5815a14) so the portable verifier walks a route the way the driver that
/// recorded it walked: A* over the walkmesh's body layers, the native crossing and live-walk tests on every leg,
/// the jump onto a surface the walk refuses, and the trigger quad's own goal interiors. The planner owns no
/// runtime state; it answers with the next point to walk to and whether the player has to jump for it.
/// </summary>
internal static class RouteNavigation
{
    internal static string NavNote = "";
    /// <summary>Walkmesh triangles left on the last planned path, -1 when no path was planned.</summary>
    internal static int NavPathTriangles = -1;
    private readonly record struct NavigationPortal(Xeno.Field.IFieldHost Host, int Actor, int From, int To, (double X, double Z) Point, (double X, double Z) Into, int[] Nodes, bool Targeted = false);
    private static NavigationPortal? _navPortal;
    /// <summary>The next steps of the path climb a steep triangle: the player jumps.</summary>
    internal static bool NavJump;
    /// <summary>The triangles the path steps on next are steep: the player crosses them with the jump held.</summary>
    internal static bool NavSteep;
    /// <summary>
    /// The rim the body has to step onto: the shared edge of the path's first triangle and the steep one after it.
    /// The hop onto a face has to start a few units before it: the body's own step is six units and the face rises
    /// about nine units a unit, so a hop from the rim itself lands tens of units up the face, above the apex's
    /// feet, and the airborne landing refuses it (8007c694).
    /// </summary>
    internal static (double X0, double Z0, double X1, double Z1) NavRim;
    internal static bool NavRimValid;
    internal static bool NavWait { get; private set; }
    /// <summary>The last plan reaches the goal itself (not the reachable triangle nearest it).</summary>
    internal static bool NavReached { get; private set; }
    private static Xeno.Disc.FieldWalkmesh? _navMesh;
    private static Dictionary<int, List<int>> _navCross = new();

    /// <summary>
    /// The way to (gx, gz) as a player who knows the room walks it: A* over the walkmesh's body layers (all but the last,
    /// the camera's) as one graph of (layer, triangle) nodes. A triangle leads to its neighbours on its layer and to the
    /// triangles of the other layers over its centre within 12 units of its height (the move takes the layer whose surface
    /// meets the feet, 80084f18..). The walk's stops are kept: the body's movement classes (+0 bits 8..10) against the
    /// material's bits 5..7 and 0x800000 (the move refuses both on any layer, 80084eb0), and a steep triangle (0x400000) more than 10 units above (the slide
    /// 80082620 takes the body back down). The aim is the farthest of the next points (edge midpoints on the actor's layer,
    /// up to the first change of layer) in a straight line inside the path's triangles, the body's width either side.
    /// Null when the goal is under the actor or no path is known (the walk then heads straight).
    /// </summary>
    internal static (double X, double Z)? NavigateAim(Xeno.Disc.FieldWalkmesh? mesh, Xeno.Field.IFieldHost host, Xeno.Field.FieldInterpreter interpreter, Fixed3 me, int gx, int gz, int quad, out RouteFieldTrigger.Goal? resolvedQuad, int boxTarget = -1, int roundTarget = -1)
    {
        int approachTarget = boxTarget >= 0 ? boxTarget : roundTarget;
        NavNote = "no walkmesh"; NavPathTriangles = -1; NavJump = NavWait = NavReached = false; NavSteep = false; NavRimValid = false; _navPortal = null; resolvedQuad = null;
        (double X, double Z)? Wait(string reason) { NavWait = true; NavNote += " " + reason; return null; }
        int controlled = host.ControlledActor, layer = host.ActorLayer(controlled);
        if (mesh == null || mesh.Layers.Length < 2 || (uint)layer >= (uint)mesh.Layers.Length - 1) return Wait("no navigation surface");
        int bodies = mesh.Layers.Length - 1;
        (double X, double Y, double Z) Vertex(int l, int index) { var v = mesh.Layers[l].Vertices; return (v[index * 3], v[index * 3 + 1], v[index * 3 + 2]); }
        Xeno.Disc.WalkmeshTriangle Tri(int node) => mesh.Layers[node >> 16].Triangles[node & 0xffff];
        (double X, double Y, double Z) Centroid(int node)
        {
            var w = Tri(node); int l = node >> 16; var a = Vertex(l, w.A); var b = Vertex(l, w.B); var c = Vertex(l, w.C);
            return ((a.X + b.X + c.X) / 3, (a.Y + b.Y + c.Y) / 3, (a.Z + b.Z + c.Z) / 3);
        }
        bool Inside(int node, double px, double pz)
        {
            var w = Tri(node); int l = node >> 16;
            double Side(int i, int j) { var p = Vertex(l, i); var q = Vertex(l, j); return (q.X - p.X) * (pz - p.Z) - (q.Z - p.Z) * (px - p.X); }
            double s1 = Side(w.A, w.B), s2 = Side(w.B, w.C), s3 = Side(w.C, w.A);
            return (s1 >= 0 && s2 >= 0 && s3 >= 0) || (s1 <= 0 && s2 <= 0 && s3 <= 0);
        }
        double HeightAt(int node, double px, double pz) => mesh.Layers[node >> 16].Height(node & 0xffff, (int)px, (int)pz);
        if (_navMesh != mesh)
        {
            _navMesh = mesh; _navCross = new();
            for (int l = 0; l < bodies; l++)
                for (int t = 0; t < mesh.Layers[l].Triangles.Length; t++)
                {
                    int node = l << 16 | t; var c = Centroid(node); var list = new List<int>();
                    // A step-on triangle (material 4) lifts the body to the next surface above, at any height (80084e44).
                    int material = mesh.Layers[l].Triangles[t].Material;
                    bool stepOn = material < mesh.Materials.Length && (mesh.Materials[material] & 4) != 0;
                    int lift = -1; double liftRise = double.MaxValue;
                    for (int l2 = 0; l2 < bodies; l2++)
                        if (l2 != l)
                            for (int t2 = 0; t2 < mesh.Layers[l2].Triangles.Length; t2++)
                            {
                                int other = l2 << 16 | t2;
                                if (!Inside(other, c.X, c.Z)) continue;
                                double rise = HeightAt(other, c.X, c.Z) - c.Y;
                                if (rise is >= -12 and <= 40) list.Add(other);
                                else if (stepOn && rise < -12 && -rise < liftRise) { lift = other; liftRise = -rise; }
                            }
                    if (lift >= 0) list.Add(lift);
                    if (list.Count > 0) _navCross[node] = list;
                }
        }
        double x = me.X >> 16, z = me.Z >> 16;
        var held = host.Actor(controlled).Triangles;
        int startTri = layer < held.Length ? held[layer] : -1, start = layer << 16 | (startTri & 0xffff);
        if ((uint)startTri >= (uint)mesh.Layers[layer].Triangles.Length || !Inside(start, x, z))
        {
            startTri = mesh.Layers[layer].Surface((int)x, (int)z, out _);
            if (startTri < 0) return Wait("actor off navigation surface");
            start = layer << 16 | startTri;
        }
        int actorStart = start;
        var goals = new HashSet<int>();
        Dictionary<int, RouteFieldTrigger.Goal>? quadGoals = null;
        var mode = RouteFieldTrigger.HeightMode.Unknown;
        if (quad >= 0)
        {
            mode = RouteFieldTrigger.Mode(interpreter.Script, quad);
            quadGoals = RouteFieldTrigger.Candidates(mesh.Layers, host.TriggerBlock, quad, host.Actor(controlled).Height, mode);
            // Preserve the old center whenever it is valid and reachable; other interiors are fallback goals.
            foreach (var pair in quadGoals) if (pair.Value.X == gx && pair.Value.Z == gz) goals.Add(pair.Key);
            if (goals.Count == 0) goals.UnionWith(quadGoals.Keys);
        }
        else if (approachTarget >= 0)
        {
            quadGoals = RouteFieldTalk.Candidates(mesh.Layers, host, approachTarget, roundTarget >= 0);
            foreach (var pair in quadGoals) if (pair.Value.X == gx && pair.Value.Z == gz) goals.Add(pair.Key);
            if (goals.Count == 0) goals.UnionWith(quadGoals.Keys);
        }
        else for (int l = 0; l < bodies; l++) for (int t = 0; t < mesh.Layers[l].Triangles.Length; t++) if (Inside(l << 16 | t, gx, gz)) goals.Add(l << 16 | t);
        NavNote = $"layer={layer}/{mesh.Layers.Length} start={start & 0xffff} goals={goals.Count}";
        if (quad >= 0) NavNote += $" quad={quad} height={mode} interiors={quadGoals!.Count}";
        if (approachTarget >= 0) NavNote += $" {(roundTarget >= 0 ? "round" : "box")}={approachTarget} interiors={quadGoals!.Count}";
        var body = interpreter.Entities[controlled]; uint walkFlags = body.Flags0;
        for (int slot = 1; slot <= 2; slot++)
        {
            int member = host.PartyActor(slot);
            if (member != 0xff && (uint)member < (uint)interpreter.Entities.Length) walkFlags |= interpreter.Entities[member].Flags0 & 0x600;
        }
        uint classes = (walkFlags >> 8) & 7;
        uint Word(int node) { int index = Tri(node).Material; return index < mesh.Materials.Length ? mesh.Materials[index] : 0x800000; }
        bool Free(int l) => host.PartyActorsSuspended || ((body.Flags4 >> ((l + 3) & 31)) & 1) != 0;
        var surface = interpreter.WalkSurface ?? new Xeno.Field.FieldWalkSurface(mesh, host.Ratan2);
        var crossingBody = new Xeno.Field.FieldWalkSurface.Body { Flags0 = walkFlags, Flags4 = body.Flags4 };
        // The plan is walked, so the crossings are the grounded ones (8007bac0) whatever the actor's own jump state
        // is when the plan is made: a plan that changed with every hop would aim the body at a different place each
        // time it landed. Where the walk has to jump onto a face, the edge is a jump edge (the airborne crossing,
        // 8007c694, which has no slope test) and the plan asks for the jump.
        bool ground = true;
        bool Crossing(int from, double fx, double fz, (double X, double Z) to, int? feet = null, bool? walkGround = null)
        {
            int l = from >> 16, sx = (int)(fx * 65536), sz = (int)(fz * 65536);
            crossingBody.Layer = l; crossingBody.Triangles[l] = (short)from;
            int y = feet ?? mesh.Layers[l].Height(from & 0xffff, sx >> 16, sz >> 16);
            crossingBody.Position = new(sx, y << 16, sz);
            var step = new Fixed3(unchecked((int)(to.X * 65536) - sx), 0, unchecked((int)(to.Z * 65536) - sz));
            int direction = step.X != 0 || step.Z != 0 ? -(short)host.Ratan2(step.Z, step.X) & 0xfff : host.Actor(controlled).Direction106 & 0xfff;
            return surface.CheckStep(crossingBody, step, direction, walkGround ?? ground, host.PartyActorsSuspended) == 0;
        }
        (double X, double Z)? AlignOrWait()
        {
            var c = Centroid(actorStart);
            if ((c.X != x || c.Z != z) && Crossing(actorStart, x, z, (c.X, c.Z), me.Y >> 16))
            { NavNote += $" align=({c.X:0},{c.Z:0})"; return (c.X, c.Z); }
            return Wait("no admitted walking segment");
        }
        // The live walk itself where the one-chord admission refuses: the native ground step (8007bac0 with its probes and
        // 8007b6c4's wall slide) frame by frame at a walking stride, on the body's layer, its triangle followed by the move's
        // surface walk (8007d3d4) and refused where the move refuses (80084eb0: the classes or 0x800000). Stairs, ramps and
        // bends the live walk climbs along their walls are admitted; a slip or steep surface (0x420000, 80082620 pushes the
        // body back) is not, nor a walk that stops gaining on the point.
        bool Walked(int from, double fx, double fz, (double X, double Z) to, int? feet = null, int goal = -1)
        {
            const int Stride = 4;
            int l = from >> 16; var t = (short)(from & 0xffff);
            var walker = new Xeno.Field.FieldWalkSurface.Body { Flags0 = walkFlags & ~0x4000000u, Flags4 = body.Flags4, Layer = l };
            walker.Triangles[l] = t;
            int px = (int)(fx * 65536), pz = (int)(fz * 65536), py = feet ?? mesh.Layers[l].Height(t, px >> 16, pz >> 16);
            walker.Position = new(px, py << 16, pz); walker.WalkHeight = (short)py; walker.Material = (int)surface.MaterialOf(l, t);
            double Left() { double dx = to.X - walker.Position.X / 65536.0, dz = to.Z - walker.Position.Z / 65536.0; return Math.Sqrt(dx * dx + dz * dz); }
            bool diag = System.Environment.GetEnvironmentVariable("XENO_NAVDIAG") == "1";
            bool No(string why) { if (diag) GD.Print($"NAVDIAG walked {from >> 16}:{from & 0xffff} -> ({to.X:0},{to.Z:0}) goal={goal & 0xffff} fail {why} at=({walker.Position.X >> 16},{walker.Position.Y >> 16},{walker.Position.Z >> 16}) tri={walker.Triangles[l]}"); return false; }
            double best = Left(); int limit = (int)(best / Stride * 3) + 16, idle = 0;
            for (int frame = 0; frame < limit; frame++)
            {
                double left = Left();
                if (goal >= 0 ? (l << 16 | (ushort)walker.Triangles[l]) == goal && left <= 2 * Stride || left < 1 : left <= Stride) return true;
                int aim = -(short)host.Ratan2((int)((to.Z * 65536 - walker.Position.Z) / 16), (int)((to.X * 65536 - walker.Position.X) / 16)) & 0xfff;
                double stride = Math.Min(Stride, left);
                // As a player steers along a wall: the heading at the point, else the nearest of up to 45 degrees either side
                // whose native step goes on (the walk refuses a step whose probes and slide all meet the wall).
                Fixed3 step = default; int heading = aim; bool stepped = false;
                foreach (int turn in new[] { 0, -0x100, 0x100, -0x200, 0x200 })
                {
                    heading = (aim + turn) & 0xfff;
                    step = new Fixed3((int)(Xeno.Battling.BattlingMath.Cos(heading) * stride * 16) & ~0xfff, 0, (int)(-Xeno.Battling.BattlingMath.Sin(heading) * stride * 16) & ~0xfff);
                    var edge = default(Xeno.Field.FieldWalkSurface.Edge);
                    walker.Flags0 = walkFlags & ~0x4000000u;
                    if (surface.Step(walker, ref step, heading, true, host.PartyActorsSuspended, ref edge) == 0 && (step.X != 0 || step.Z != 0)) { stepped = true; break; }
                }
                if (!stepped) return No($"step h={aim:x}");
                walker.Velocity = step;
                if (surface.LayerSurface(walker, l, host.PartyActorsSuspended, out _, out _, out short next, out _) != 0) return No("surface");
                uint m = surface.MaterialOf(l, next);
                if (!Free(l) && ((classes & (m >> 5)) != 0 || (m & 0x800000) != 0)) return No($"material {next}:{m:x}");
                if ((m & 0x420000) != 0 && !Free(l)) return No($"slope {next}:{m:x}");
                walker.Position = new(unchecked(walker.Position.X + step.X), walker.WalkHeight << 16, unchecked(walker.Position.Z + step.Z));
                walker.Triangles[l] = next; walker.Material = (int)m;
                double now = Left();
                if (now < best - 0.5) { best = now; idle = 0; } else if (++idle > 12) return No("stalled");
            }
            return No("limit");
        }
        // A change of layer by walking, as the move chooses it (80084a40..80084e44): the body steps on its own layer toward
        // the other triangle (8007bac0); every body layer gives its surface under the step (8007d3d4; a layer +4 bits 0..2
        // free has none, one the walk leaves keeps the layer); the heights sorted from the highest (two bubble passes over
        // three); a body above its own surface takes the highest surface not above its feet, else keeps its layer; a
        // step-on triangle (material 4) lifts it one surface; a refused material (classes, 0x800000) refuses the move.
        // Surfaces of equal height never trade a standing body (feet on its own layer keep it).
        bool LayerWalked(int from, int to)
        {
            const int Stride = 4;
            int la = from >> 16, lb = to >> 16;
            var a = Centroid(from); var b = Centroid(to);
            var walker = new Xeno.Field.FieldWalkSurface.Body { Flags0 = walkFlags & ~0x4000000u, Flags4 = body.Flags4, Layer = la };
            for (int l = 0; l < bodies && l < 4; l++) walker.Triangles[l] = (short)Math.Max(0, mesh.Layers[l].Surface((int)a.X, (int)a.Z, out _));
            walker.Triangles[la] = (short)(from & 0xffff);
            int feet = (int)HeightAt(from, a.X, a.Z);
            walker.Position = new((int)(a.X * 65536), feet << 16, (int)(a.Z * 65536)); walker.WalkHeight = (short)feet;
            double length = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Z - a.Z) * (b.Z - a.Z));
            int limit = (int)(length / Stride) + 8;
            Span<int> top = stackalloc int[4], order = stackalloc int[4];
            var found = new short[4];
            for (int frame = 0; frame < limit; frame++)
            {
                double dx = b.X - walker.Position.X / 65536.0, dz = b.Z - walker.Position.Z / 65536.0, left = Math.Sqrt(dx * dx + dz * dz);
                int aim = -(short)host.Ratan2((int)(dz * 4096), (int)(dx * 4096)) & 0xfff;
                double stride = Math.Max(1, Math.Min(Stride, left));
                Fixed3 step = default; bool stepped = false;
                foreach (int turn in new[] { 0, -0x100, 0x100 })
                {
                    int heading = (aim + turn) & 0xfff;
                    step = new Fixed3((int)(Xeno.Battling.BattlingMath.Cos(heading) * stride * 16) & ~0xfff, 0, (int)(-Xeno.Battling.BattlingMath.Sin(heading) * stride * 16) & ~0xfff);
                    var edge = default(Xeno.Field.FieldWalkSurface.Edge);
                    walker.Layer = la; walker.Flags0 = walkFlags & ~0x4000000u;
                    if (surface.Step(walker, ref step, heading, true, host.PartyActorsSuspended, ref edge) == 0 && (step.X != 0 || step.Z != 0)) { stepped = true; break; }
                }
                if (!stepped) return false;
                walker.Velocity = step;
                int scanned = 0;
                for (int l = 0; l < 4; l++) { top[l] = 0x7fffffff; order[l] = l; }
                for (; scanned < bodies && scanned < 4; scanned++)
                {
                    if (surface.LayerSurface(walker, scanned, host.PartyActorsSuspended, out int t, out _, out short tri, out _) != 0) break;
                    top[scanned] = t; found[scanned] = tri;
                }
                for (int l = 0; l < 3; l++) if ((body.Flags4 & (1u << l)) != 0) top[l] = 0x7fffffff;
                int layer = la;
                if (scanned == bodies)
                {
                    int own = top[la];
                    for (int pass = 0; pass < 2; pass++)
                        for (int i = 0; i < 2; i++)
                            if (top[i + 1] < top[i]) { (top[i], top[i + 1]) = (top[i + 1], top[i]); (order[i], order[i + 1]) = (order[i + 1], order[i]); }
                    int s0 = 0;
                    if (feet < own) { while (s0 < bodies && top[s0] < feet) s0++; if (s0 < bodies) layer = order[s0]; }
                    else while (s0 < bodies && order[s0] != layer) s0++;
                    for (int l = 0; l < bodies && l < 4; l++) walker.Triangles[l] = found[l];
                    uint stand = surface.MaterialOf(layer, walker.Triangles[layer]);
                    if (!Free(layer) && (stand & 4) != 0 && s0 != 0 && s0 <= bodies) { layer = order[s0 - 1]; stand = surface.MaterialOf(layer, walker.Triangles[layer]); }
                    if (!Free(layer) && ((classes & (stand >> 5)) != 0 || (stand & 0x800000) != 0)) return false;
                    for (int i = 0; i < 3; i++) if (order[i] == layer && top[i] != 0x7fffffff) feet = top[i];
                }
                walker.Position = new(unchecked(walker.Position.X + step.X), feet << 16, unchecked(walker.Position.Z + step.Z));
                walker.WalkHeight = (short)feet;
                if (layer == lb) return true;
                la = layer; walker.Layer = la;
            }
            return false;
        }
        bool walkEdges = false;
        bool Blocked(int node)
        {
            // Native Commit masks movement-class layers even when their material checks are free.
            if (approachTarget >= 0 && (body.Flags4 & (1u << (node >> 16))) != 0) return true;
            if (Free(node >> 16)) return false;
            uint m = Word(node); return (classes & (m >> 5)) != 0 || (m & 0x800000) != 0;
        }
        if (approachTarget >= 0)
        {
            foreach (int node in System.Linq.Enumerable.ToArray(quadGoals!.Keys))
                if (Blocked(node)) { quadGoals.Remove(node); goals.Remove(node); }
            if (goals.Count == 0) goals.UnionWith(quadGoals.Keys);
        }
        if (goals.Count == 0) { if (quad >= 0) NavNote += " no grounded trigger interior"; return Wait("no admitted goal"); }
        if (goals.Contains(start))
        {
            if (approachTarget >= 0 && Blocked(start)) return Wait("blocked actor approach");
            RouteFieldTrigger.Goal? currentGoal = quadGoals != null ? quadGoals[start] : null;
            var end = currentGoal is { } goal ? ((double)goal.X, (double)goal.Z) : ((double)gx, (double)gz);
            if (Crossing(actorStart, x, z, end, me.Y >> 16)) { resolvedQuad = currentGoal; return end; }
            // Being inside a goal triangle does not prove that its chosen interior is reachable from the actual feet.
            // Search the other native interiors instead of repeatedly aligning to this triangle's centre.
            if (quadGoals == null || quadGoals.Count == 1) { resolvedQuad = currentGoal; return AlignOrWait(); }
            quadGoals.Remove(start); goals.Remove(start);
            if (goals.Count == 0) goals.UnionWith(quadGoals.Keys);
            NavNote += " rejected-current-goal";
        }
        // A change of layer (80084a40): the body keeps its layer while its feet stand on it; it takes a lower surface when it
        // is above its own (walking off), the one above when its triangle steps on (material bit 4), and the highest not
        // above its feet in the air (a jump, 0x80). 0 free, 1 a jump (up to 48 units), -1 not taken.
        // Walking only: a steep climb or a higher surface is not taken (the retail jumps that join regions are the route's
        // own ":j" steps, found with the retail jump oracle: route8-work/tools/jumpexplore.py).
        var portalEdges = new Dictionary<(int From, int To), (double X, double Z)>();
        bool SharedPortal(int from, int to, out (double X, double Z) portal)
        {
            portal = default;
            if (from >> 16 != to >> 16) return false;
            var w = Tri(from); int next = to & 0xffff, l = from >> 16;
            (int a, int b) = w.AB == next ? (w.A, w.B) : w.BC == next ? (w.B, w.C) : w.CA == next ? (w.C, w.A) : (-1, -1);
            if (a < 0) return false;
            var p = Vertex(l, a); var q = Vertex(l, b);
            portal = ((p.X + q.X) / 2, (p.Z + q.Z) / 2);
            return true;
        }
        bool recoverPortals = false;

        // The first pass plans the walkable route; a later pass allows the slope when no walkable
        // one exists.
        bool allowSteep = false;
        int climbTrace = 0;
        // The path's edges the body has to jump (onto a steep face the grounded walk refuses).
        var jumpEdges = new HashSet<(int From, int To)>();
        int traceMode = System.Environment.GetEnvironmentVariable("XENO_CLIMB_TRACE") == "2" ? 2 : System.Environment.GetEnvironmentVariable("XENO_CLIMB_TRACE") == "1" ? 1 : 0;
        int Climb(int from, int to)
        {
            if (from >> 16 == to >> 16)
            {
                var a = Centroid(from); var b = Centroid(to);
                double fx = from == actorStart ? x : (int)a.X, fz = from == actorStart ? z : (int)a.Z;
                int? feet = from == actorStart ? me.Y >> 16 : null;
                var end = ((double)(int)b.X, (double)(int)b.Z);
                // A steep triangle (material bit 0x400000) is a way down: the grounded crossing (8007bef4) refuses a
                // step onto a steep triangle whose surface lies above the feet, so a wall stops the body, and the
                // slide (80082620, whose gate 0x41000 is the held height or the falling flag and not the controlled
                // actor's 0x4000) carries the body down the face it stands on. The walk from a steep triangle has no
                // slope test (the start steep bypasses it, 8007bef4), so the rim of a cliff, where the slope's
                // surface stands level with the feet, is admitted. The first pass keeps off the slopes; a later pass
                // allows them.
                bool steepTarget = (Word(to) & 0x400000) != 0;
                bool trace = traceMode > 0 && climbTrace < (traceMode > 1 ? 4000 : 60) && (traceMode > 1 || from == actorStart || to == actorStart || steepTarget);
                if (!allowSteep && steepTarget) { if (trace) { climbTrace++; GD.Print($"CLIMB refuse steep from={from & 0xffff} to={to & 0xffff} pass={(allowSteep ? 1 : 0)}"); } return -1; }
                if (Crossing(from, fx, fz, end, feet)) { if (trace) { climbTrace++; GD.Print($"CLIMB ok from={from & 0xffff} to={to & 0xffff} steep={steepTarget} feet={(feet.HasValue ? feet.Value : mesh.Layers[from >> 16].Height(from & 0xffff, (int)fx, (int)fz))} end=({end.Item1:0},{end.Item2:0})"); } return 0; }
                // A steep face the grounded walk refuses (8007bef4 stops at a steep triangle whose surface is above
                // the feet): the player jumps onto it instead. The airborne walk has no slope test (8007c694), so the
                // hop carries the body over the rim the grounded walk stops at, and the landing admits the face when
                // the hop starts a few units before the rim. The edge is a jump edge: the plan asks for the jump and
                // the rim it starts from is the edge the body steps onto.
                if (steepTarget && Crossing(from, fx, fz, end, feet, walkGround: false)) { jumpEdges.Add((from, to)); if (trace) { climbTrace++; GD.Print($"CLIMB jump-edge from={from & 0xffff} to={to & 0xffff}"); } return 0; }
                // The last pass: the live walk (native step with its wall slide, frame by frame) carries the body across.
                if (walkEdges && Walked(from, fx, fz, end, feet, to)) return 0;
                // Adjacent triangles need not form a convex polygon. A rejected centroid chord does not
                // reject their shared doorway: keep the turn only when both native-probed legs admit it.
                if (!recoverPortals || !SharedPortal(from, to, out var portal) || !Crossing(from, fx, fz, portal, feet)) { if (trace) { climbTrace++; GD.Print($"CLIMB fail from={from & 0xffff} to={to & 0xffff} steep={steepTarget} allowSteep={allowSteep} walkEdges={walkEdges}"); } return -1; }
                crossingBody.Velocity = new(unchecked((int)(portal.X * 65536) - crossingBody.Position.X), 0,
                    unchecked((int)(portal.Z * 65536) - crossingBody.Position.Z));
                if (surface.LayerSurface(crossingBody, from >> 16, host.PartyActorsSuspended,
                    out _, out _, out short atPortal, out _) != 0 || atPortal != (from & 0xffff) && atPortal != (to & 0xffff)) return -1;
                int portalNode = (from & unchecked((int)0xffff0000)) | (ushort)atPortal;
                if (!Crossing(portalNode, portal.X, portal.Z, end)) return -1;
                portalEdges[(from, to)] = portal;
                return 0;
            }
            double rise = Centroid(from).Y - Centroid(to).Y;
            if (rise > 2 && (Word(from) & 4) == 0) return -1;
            // The move takes the other layer only by its own choice (80084a40): the walk must carry the body there.
            return LayerWalked(from, to) ? 0 : -1;
        }
        IEnumerable<int> Next(int node)
        {
            var w = Tri(node); int l = node >> 16, count = mesh.Layers[l].Triangles.Length;
            foreach (int n in new int[] { w.AB, w.BC, w.CA }) if (n >= 0 && n < count) yield return l << 16 | n;
            if (_navCross.TryGetValue(node, out var cross)) foreach (int other in cross) yield return other;
        }
        var cost = new Dictionary<int, double> { [start] = 0 }; var from = new Dictionary<int, int>(); var open = new PriorityQueue<int, double>();
        int reached = -1;
        for (int pass = 0; pass < 4; pass++)
        {
            open.Enqueue(start, 0);
            while (open.TryDequeue(out int node, out _))
            {
                if (goals.Contains(node)) { reached = node; break; }
                var c = Centroid(node);
                foreach (int n in Next(node))
                {
                    if (Blocked(n)) { if (traceMode > 1 && climbTrace < 4000) { climbTrace++;  GD.Print($"CLIMB blocked from={node & 0xffff} to={n & 0xffff} mat={Word(n):x8} idx={Tri(n).Material} classes={classes}"); } continue; }
                    int climb = Climb(node, n); if (climb < 0) continue;
                    var cn = Centroid(n);
                    double length = Math.Sqrt((cn.X - c.X) * (cn.X - c.X) + (cn.Z - c.Z) * (cn.Z - c.Z));
                    if (portalEdges.TryGetValue((node, n), out var portal))
                    {
                        double sx = node == actorStart ? x : (int)c.X, sz = node == actorStart ? z : (int)c.Z;
                        length = Math.Sqrt((portal.X - sx) * (portal.X - sx) + (portal.Z - sz) * (portal.Z - sz))
                            + Math.Sqrt((cn.X - portal.X) * (cn.X - portal.X) + (cn.Z - portal.Z) * (cn.Z - portal.Z));
                    }
                    double step = cost[node] + length + 1 + climb * 60;
                    if (cost.TryGetValue(n, out double known) && known <= step) continue;
                    cost[n] = step; from[n] = node;
                    open.Enqueue(n, step + Math.Sqrt((cn.X - gx) * (cn.X - gx) + (cn.Z - gz) * (cn.Z - gz)));
                }
            }
            if (reached >= 0 || quadGoals != null && RouteFieldTrigger.ReachableFallback(quadGoals, cost) >= 0) break;
            // Preserve a route already admitted by the direct graph. Shared portals repair a disconnected goal;
            // they must not replace a known route with a shorter boundary-sensitive turn.
            if (pass == 0) allowSteep = true;
            if (pass == 1) recoverPortals = true;
            // Then the live walk admits what the one-chord probes refuse (stairs, ramps, walls the walk slides along).
            if (pass == 2) walkEdges = true;
            if (pass < 3) { cost.Clear(); cost[start] = 0; from.Clear(); open.Clear(); portalEdges.Clear(); }
        }
        NavNote += $" classes={classes} f0={body.Flags0:x} f4={body.Flags4:x}{(walkEdges ? " walk-pass" : "")} searched={cost.Count} reached={(reached < 0 ? "-" : $"{reached >> 16}:{reached & 0xffff}")}";
        if (quadGoals != null)
        {
            if (reached < 0)
            {
                reached = RouteFieldTrigger.ReachableFallback(quadGoals, cost);
            }
            if (reached < 0) { NavNote += " no reachable grounded trigger interior"; return AlignOrWait(); }
            resolvedQuad = quadGoals[reached]; gx = resolvedQuad.Value.X; gz = resolvedQuad.Value.Z;
            goals.Add(reached);
            NavNote += $" trigger-goal=({gx},{gz}) height-test={resolvedQuad.Value.Height}";
        }
        NavReached = reached >= 0;
        if (reached < 0)
        {
            // The goal is not on the walk (an actor standing on a closed surface, a quad over a wall): the player walks to
            // the reachable triangle nearest it, then straight at it.
            double nearest = double.MaxValue;
            foreach (int node in cost.Keys) { var c = Centroid(node); double d = (c.X - gx) * (c.X - gx) + (c.Z - gz) * (c.Z - gz); if (d < nearest) { nearest = d; reached = node; } }
            NavNote += $" nearest={reached >> 16}:{reached & 0xffff}";
            if (reached < 0 || reached == start) return AlignOrWait();
        }
        var path = new List<int> { reached };
        while (path[^1] != start) path.Add(from[path[^1]]);
        path.Reverse();
        // The points: each shared edge's midpoint on the actor's layer; a change of layer ends them with the centre of the
        // triangle it starts from; the goal when it is reached first.
        var points = new List<(double X, double Z)>(); var onPath = new HashSet<int>(); bool changes = false;
        NavigationPortal? firstPortal = null;
        // The index of the point where the body has to step onto a steep triangle (-1 when there is none).
        int steepPoint = -1;
        // Layer changes under the actor (it already stands where the other surface meets its feet): the path goes on from
        // the last of them, on that layer.
        int first = 0;
        // The path's first jump edge (onto a face the grounded walk refuses): the body has to hop onto it, so the
        // look-ahead stops at the rim it starts from and the rim is the edge the body steps onto.
        int jumpIndex = -1;
        for (int k = first; k + 1 < path.Count; k++) if (jumpEdges.Contains((path[k], path[k + 1]))) { jumpIndex = k; break; }
        while (first + 1 < path.Count && path[first + 1] >> 16 != path[first] >> 16 && Inside(path[first + 1], x, z))
        {
            if (Climb(path[first], path[first + 1]) == 1)
            {
                // Under the surface it jumps to: jump while walking on toward the far side of that triangle.
                NavJump = true; var onto = Centroid(path[Math.Min(first + 2, path.Count - 1)]);
                NavNote += $" path={path.Count} jump-onto={path[first + 1] >> 16}:{path[first + 1] & 0xffff}";
                return (onto.X, onto.Z);
            }
            first++;
        }
        // The triangles the path steps on next decide the input: a steep one is crossed with the jump held,
        // because the grounded walk refuses a step whose surface lies above the feet (8007bef4) while the airborne
        // walk does not test it (8007c694): the jump carries the body over the wall the grounded walk refuses.
        NavSteep = (Word(path[first]) & 0x400000) != 0 || (first + 1 < path.Count && (Word(path[first + 1]) & 0x400000) != 0);
        // The body's next step onto a steep triangle: the grounded walk refuses a surface above the feet (8007bef4)
        // and admits one below them, so a slope the body descends into is walked while a slope it has to climb is
        // taken at its rim, where the slope's surface stands level with the feet. The look-ahead stops at that rim:
        // the body has to step onto the slope before it can walk on it, and an aim beyond the wall sends it the
        // wrong way.
        void SetRim(int from, int to)
        {
            NavRimValid = false;
            if (from >> 16 != to >> 16) return;
            var w = Tri(from); int next = to & 0xffff, l = from >> 16;
            (int a, int b) = w.AB == next ? (w.A, w.B) : w.BC == next ? (w.B, w.C) : w.CA == next ? (w.C, w.A) : (-1, -1);
            if (a < 0) return;
            var va = Vertex(l, a); var vb = Vertex(l, b);
            NavRim = (va.X, va.Z, vb.X, vb.Z); NavRimValid = true;
        }
        bool Climbs(int from, int to)
        {
            if ((Word(to) & 0x400000) == 0 || (Word(from) & 0x400000) != 0) return false;
            if (from >> 16 != to >> 16) return false;
            var w = Tri(from); int next = to & 0xffff, l = from >> 16;
            (int a, int b) = w.AB == next ? (w.A, w.B) : w.BC == next ? (w.B, w.C) : w.CA == next ? (w.C, w.A) : (-1, -1);
            if (a < 0) return true;
            var va = Vertex(l, a); var vb = Vertex(l, b);
            int edge = (int)((va.Y + vb.Y) / 2);
            return edge <= (int)(me.Y >> 16);
        }
        start = path[first]; layer = start >> 16;
        for (int k = first; k + 1 < path.Count && points.Count < 12; k++)
        {
            onPath.Add(path[k]);
            if (path[k + 1] >> 16 != path[k] >> 16)
            {
                var c = Centroid(path[k]); points.Add((c.X, c.Z)); changes = true;
                // A jump up to the other surface: pressed once the actor is near the triangle it jumps from.
                if (Climb(path[k], path[k + 1]) == 1 && Math.Sqrt((c.X - x) * (c.X - x) + (c.Z - z) * (c.Z - z)) < 48) NavJump = true;
                break;
            }
            if (portalEdges.TryGetValue((path[k], path[k + 1]), out var portal))
            {
                // Do not smooth past a recovered turn until native movement crosses its shared edge.
                points.Add(portal); onPath.Add(path[k + 1]); changes = true;
                if (k == first && Climbs(path[k], path[k + 1])) { steepPoint = points.Count - 1; SetRim(path[k], path[k + 1]); }
                if (k == first) { var portalCenter = Centroid(path[k + 1]); firstPortal = new(host, controlled, path[k], path[k + 1], portal, (portalCenter.X, portalCenter.Z), path.Skip(first).Take(13).ToArray()); }
                NavNote += $" portal={path[k] >> 16}:{path[k] & 0xffff}->{path[k + 1] & 0xffff}";
                break;
            }
            var w = Tri(path[k]); int next = path[k + 1] & 0xffff, l = path[k] >> 16;
            (int a, int b) = w.AB == next ? (w.A, w.B) : w.BC == next ? (w.B, w.C) : (w.C, w.A);
            var pa = Vertex(l, a); var pb = Vertex(l, b);
            var rim = ((pa.X + pb.X) / 2, (pa.Z + pb.Z) / 2);
            bool hop = k == jumpIndex;
            points.Add(rim);
            if (hop) { steepPoint = points.Count - 1; SetRim(path[k], path[k + 1]); }
            if (k == first && !hop && Climbs(path[k], path[k + 1])) { steepPoint = points.Count - 1; SetRim(path[k], path[k + 1]); }
            if (k == first) { var portalCenter = Centroid(path[k + 1]); firstPortal = new(host, controlled, path[k], path[k + 1], points[^1], (portalCenter.X, portalCenter.Z), path.Skip(first).Take(13).ToArray()); }
        }
        if (!changes && points.Count < 12) { onPath.Add(path[^1]); var end = goals.Contains(path[^1]) ? (X: (double)gx, Z: (double)gz) : (Centroid(path[^1]).X, Centroid(path[^1]).Z); points.Add(end); }
        // A jump edge the look-ahead does not reach still names the rim the body hops from.
        if (jumpIndex >= 0 && steepPoint < 0) SetRim(path[jumpIndex], path[jumpIndex + 1]);
        // The look-ahead stops at the cliff the body still has to step onto.
        int pointLimit = steepPoint >= 0 ? steepPoint : points.Count - 1;
        NavPathTriangles = path.Count;
        NavNote += $" path={path.Count}{(NavJump ? " jump" : "")} next=[{string.Join(",", System.Linq.Enumerable.Select(System.Linq.Enumerable.Take(path, 4), n => $"{n >> 16}:{n & 0xffff}"))}]";
        bool Line(double fx, double fz, (double X, double Z) to, bool hop = false)
        {
            int t = start, previous = -1;
            if (!Inside(t, fx, fz))
            {
                if (!Crossing(start, x, z, (fx, fz), me.Y >> 16)) return false;
                t = -1; foreach (int n in Next(start)) if (n >> 16 == layer && onPath.Contains(n) && Inside(n, fx, fz)) t = n;
                if (t < 0) return false;
            }
            // A hop point (the rim of a face) is reached by the jump, not by the walk: the airborne crossing has no
            // slope test (8007c694), while the ground step onto the face is refused (8007bef4).
            if (!Crossing(t, fx, fz, to, fx == x && fz == z ? me.Y >> 16 : null, hop ? (bool?)false : null)) return false;
            for (int steps = 0; steps < 256; steps++)
            {
                if (Inside(t, to.X, to.Z)) return true;
                var w = Tri(t); int next = -2;
                foreach (var (i, j, n) in new[] { (w.A, w.B, (int)w.AB), (w.B, w.C, (int)w.BC), (w.C, w.A, (int)w.CA) })
                {
                    int node = n < 0 ? -1 : layer << 16 | n;
                    if (node == previous) continue;
                    var p = Vertex(layer, i); var q = Vertex(layer, j);
                    double d1 = (q.X - p.X) * (fz - p.Z) - (q.Z - p.Z) * (fx - p.X), d2 = (q.X - p.X) * (to.Z - p.Z) - (q.Z - p.Z) * (to.X - p.X);
                    double d3 = (to.X - fx) * (p.Z - fz) - (to.Z - fz) * (p.X - fx), d4 = (to.X - fx) * (q.Z - fz) - (to.Z - fz) * (q.X - fx);
                    if ((d1 >= 0) != (d2 >= 0) && (d3 >= 0) != (d4 >= 0)) { next = node; break; }
                }
                if (next < 0 || !onPath.Contains(next)) return false;
                previous = t; t = next;
            }
            return false;
        }
        bool Clear((double X, double Z) to, bool hop = false)
        {
            double dx = to.X - x, dz = to.Z - z, length = Math.Sqrt(dx * dx + dz * dz);
            if (length < 1) return true;
            double ox = -dz / length * 12, oz = dx / length * 12;
            return Line(x, z, to, hop) && Line(x + ox, z + oz, (to.X + ox, to.Z + oz), hop) && Line(x - ox, z - oz, (to.X - ox, to.Z - oz), hop);
        }
        // At a point already (a stair or ramp's foot, where the one-chord probes admit nothing farther), the live walk
        // reaches on toward a farther point along its walls.
        (double X, double Z)? WalkedAhead(int chosen)
        {
            double cx = points[chosen].X - x, cz = points[chosen].Z - z;
            if (cx * cx + cz * cz > 64) return null;
            for (int k = pointLimit; k > chosen; k--)
                if (Walked(actorStart, x, z, points[k], me.Y >> 16)) { _navPortal = null; NavNote += $" walked-ahead={k}:({points[k].X:0},{points[k].Z:0})"; return points[k]; }
            return null;
        }
        for (int k = pointLimit; k >= 0; k--) if (Clear(points[k], k == steepPoint)) { if (WalkedAhead(k) is { } ahead) return ahead; _navPortal = firstPortal is { } selectedPortal ? selectedPortal with { Targeted = k == 0 } : null; NavNote += $" aim={k}:({points[k].X:0},{points[k].Z:0})"; return points[k]; }
        for (int k = pointLimit; k >= 0; k--) if (Line(x, z, points[k], k == steepPoint)) { if (WalkedAhead(k) is { } ahead) return ahead; _navPortal = firstPortal is { } selectedPortal ? selectedPortal with { Targeted = k == 0 } : null; NavNote += $" narrow={k}:({points[k].X:0},{points[k].Z:0})"; return points[k]; }
        var into = Centroid(path[Math.Min(1, path.Count - 1)]);
        if (Crossing(actorStart, x, z, (into.X, into.Z), me.Y >> 16))
        { NavNote += $" centroid=({into.X:0},{into.Z:0})"; return (into.X, into.Z); }
        // The live walk reaches a next point along its walls (a stair or ramp the probes refuse as one chord).
        for (int k = pointLimit; k >= 0; k--)
            if (Walked(actorStart, x, z, points[k], me.Y >> 16))
            { NavNote += $" walked={k}:({points[k].X:0},{points[k].Z:0})"; return points[k]; }
        if (path.Count > 1 && Walked(actorStart, x, z, (into.X, into.Z), me.Y >> 16, path[1]))
        { NavNote += $" walked-centroid=({into.X:0},{into.Z:0})"; return (into.X, into.Z); }
        return AlignOrWait();
    }


    /// <summary>The direction buttons and their pairs as the pad table names them (800adf68 / 800adf88).</summary>
    private static readonly (string Name, int Pad)[] PadButtons =
    [
        ("ui_up", 0x1000), ("ui_right", 0x2000), ("ui_down", 0x4000), ("ui_left", 0x8000),
        ("ui_up+ui_right", 0x3000), ("ui_right+ui_down", 0x6000), ("ui_down+ui_left", 0xc000), ("ui_left+ui_up", 0x9000),
    ];

    /// <summary>The pad mask of a direction button name, 0 when the name is not a direction button.</summary>
    internal static int PadMask(string? button)
    {
        if (button == null) return 0;
        foreach (var (name, pad) in PadButtons) if (name == button) return pad;
        return 0;
    }

    /// <summary>
    /// The walk of each direction button and pair as the screen shows it: a7's direction (the pad table entry less the
    /// view heading, 8009f6a4..), as the vector the learning formula reads a heading with.
    /// </summary>
    internal static Dictionary<string, (double X, double Z)> CameraWays(Xeno.Field.IFieldHost host)
    {
        var ways = new Dictionary<string, (double X, double Z)>();
        int table = host.AlternatePadDirections ? FieldInterpreter.AlternatePadDirections : FieldInterpreter.PadDirections;
        foreach (var (name, pad) in PadButtons)
        {
            int direction = host.OverlayHalf(table + 2 * ((pad >> 12) ^ 0xf));
            if ((direction & 0x8000) != 0) continue;
            int heading = (direction - host.Camera.ViewHeading) & 0xfff;
            ways[name] = (10 * Math.Cos(heading * Math.PI / 2048), -10 * Math.Sin(heading * Math.PI / 2048));
        }
        return ways;
    }

    /// <summary>The direction button whose walk points nearest the aim (the recording driver's AimButton).</summary>
    internal static string? AimButton(IReadOnlyDictionary<string, (double X, double Z)> ways, double aimX, double aimZ)
    {
        string? selected = null; double best = double.MinValue;
        foreach (var (button, way) in ways)
        {
            double length = Math.Sqrt(way.X * way.X + way.Z * way.Z); if (length < 1e-6) continue;
            double score = (way.X * aimX + way.Z * aimZ) / length;
            if (score > best) { best = score; selected = button; }
        }
        return selected;
    }

    /// <summary>
    /// Ordinary steering after the graph query (the recording driver's NavigationDirection): the direction button whose
    /// walk the field's walk surface admits. A portal is a crossing, not a point to oscillate around; a stuck detour must
    /// pass the native finite-step query before it can replace the preferred direction.
    /// </summary>
    internal static string? NavigationDirection(Xeno.Disc.FieldWalkmesh? mesh, Xeno.Field.IFieldHost host,
        Xeno.Field.FieldInterpreter vm, Fixed3 position, IReadOnlyDictionary<string, (double X, double Z)> ways,
        double aimX, double aimZ, int stuck, int targetActor = -1)
    {
        string? selected = AimButton(ways, aimX, aimZ);
        if (selected == null || mesh == null) return selected;
        int actor = host.ControlledActor, layer = host.ActorLayer(actor); var entity = vm.Entities[actor]; var words = host.Actor(actor);
        if ((uint)layer >= (uint)mesh.Layers.Length - 1 || (entity.Flags0 & 0x41800) != 0 || words.Carrier != 0xff) return selected;
        uint flags = entity.Flags0;
        for (int slot = 1; slot <= 2; slot++) { int member = host.PartyActor(slot); if (member != 0xff && (uint)member < (uint)vm.Entities.Length) flags |= vm.Entities[member].Flags0 & 0x600; }
        var surface = vm.WalkSurface ?? new Xeno.Field.FieldWalkSurface(mesh, host.Ratan2);
        bool StepFor(string button, out Fixed3 step, out int heading)
        {
            step = default; heading = 0;
            if (!ways.TryGetValue(button, out var way) || words.Motion40 != default || (words.Material & 0x42c000) != 0) return false;
            // Invert CameraWays' integer heading, then project 80081f80's velocity without its model writes.
            heading = (int)Math.Round(Math.Atan2(-way.Z, way.X) * 2048 / Math.PI) & 0xfff;
            int rate;
            if ((entity.ObjectFlags & 0x40) == 0) rate = 0x40000;
            else if ((entity.Flags4 & 0x2000) != 0) { if ((entity.Flags4 & 0x20000) != 0) return false; rate = 0x80000; }
            else if ((entity.Flags4 & 0x80000) != 0) rate = 0x40000;
            else
            {
                if (words.ModelRate == 0) return false;
                int speed = (words.ModelSpeed >> 4 << 8) / words.ModelRate;
                int x = unchecked((BattlingMath.Cos(heading) >> 2) * speed) >> 6;
                int z = unchecked(-((BattlingMath.Sin(heading) >> 2) * speed)) >> 6;
                step = new(x & ~0xfff, 0, z & ~0xfff); return true;
            }
            if (words.AnimationSpeed == 0) return false;
            int stride = ((rate / words.AnimationSpeed) >> 8) << 5;
            step = new(unchecked((BattlingMath.Cos(heading) * stride >> 12) * words.ScaleX) & ~0xfff, 0,
                unchecked((-(BattlingMath.Sin(heading) * stride) >> 12) * words.ScaleZ) & ~0xfff);
            return true;
        }
        bool allowSliding = false;
        bool Admitted(string button, bool stable, out int next, out Fixed3 resolved)
        {
            next = -1; resolved = default;
            if (!StepFor(button, out var step, out int heading)) return false;
            if ((words.Material & 0x100) != 0) step = new(step.X >> 1, step.Y, step.Z >> 1);
            var body = new Xeno.Field.FieldWalkSurface.Body { Flags0 = flags, Flags4 = entity.Flags4, Layer = layer,
                Position = position, Velocity = step, WalkHeight = words.WalkHeight, Material = words.Material, Triangles = (short[])words.Triangles.Clone() };
            // 8007b814 (in the air) and 8007bac0 (on the ground) are two crossings: the airborne one has no steep test,
            // so a jumping body may take the slope the grounded walk refuses. The body's own state picks the one
            // (80084a40 and the flags at +0: 0x800 jumping, 0x1000 falling, 0x40000 held).
            bool grounded = (flags & 0x41800) == 0 && words.Carrier == 0xff;
            if (surface.CheckStep(body, step, heading, grounded, host.PartyActorsSuspended) != 0)
            {
                if (!allowSliding) return false;
                var edge = default(Xeno.Field.FieldWalkSurface.Edge);
                var requested = step;
                if (surface.Step(body, ref step, heading, grounded, host.PartyActorsSuspended, ref edge) != 0 ||
                    (step.X == 0 && step.Z == 0) || (double)step.X * requested.X + (double)step.Z * requested.Z <= 0) return false;
            }
            // Geometry-query outputs only: commit neither flags nor walk height to the actor.
            body.Velocity = resolved = step;
            if (surface.LayerSurface(body, layer, host.PartyActorsSuspended, out _, out _, out short triangle, out _) != 0) return false;
            next = layer << 16 | (ushort)triangle;
            // A slope is not refused here. The grounded crossing already refuses the step onto a slope whose
            // surface lies above the feet (8007bef4). 80082620 adds the down-slope motion to the step and
            // stands the actor (+0x104 | 0x8000), so on a slope the pad does not steer the body: the direction
            // is only a request, and what the body may take is decided by the crossing test.
            return !stable || host.PartyActorsSuspended || (entity.Flags4 & (1u << (layer + 3))) != 0;
        }
        // Per-direction admission detail for the portal WAIT note: stride, pre-slide check, slide result and landing.
        string DiagnoseStep(string button)
        {
            if (!StepFor(button, out var step, out int heading)) return $"{button}:nostride(mat={words.Material:x})";
            if ((words.Material & 0x100) != 0) step = new(step.X >> 1, step.Y, step.Z >> 1);
            var body = new Xeno.Field.FieldWalkSurface.Body { Flags0 = flags, Flags4 = entity.Flags4, Layer = layer,
                Position = position, Velocity = step, WalkHeight = words.WalkHeight, Material = words.Material, Triangles = (short[])words.Triangles.Clone() };
            int check = surface.CheckStep(body, step, heading, true, host.PartyActorsSuspended);
            var slid = step; var edge = default(Xeno.Field.FieldWalkSurface.Edge);
            int slide = surface.Step(body, ref slid, heading, true, host.PartyActorsSuspended, ref edge);
            body.Velocity = check == 0 ? step : slid;
            int layerResult = surface.LayerSurface(body, layer, host.PartyActorsSuspended, out _, out _, out short triangle, out _);
            uint material = layerResult == 0 ? surface.MaterialOf(layer, triangle) : 0;
            return $"{button}:h{heading:x}/step({step.X >> 12},{step.Z >> 12})/check{check}/slide{slide}({slid.X >> 12},{slid.Z >> 12})/layer{layerResult}/tri{triangle}/mat{material:x}";
        }
        if (_navPortal is { } portal && ReferenceEquals(portal.Host, host) && portal.Actor == actor && portal.From >> 16 == layer)
        {
            int current = layer << 16 | (ushort)words.Triangles[layer];
            bool Owned(int node) => Array.IndexOf(portal.Nodes, node) >= 0;
            if (!Owned(current) || portal.Targeted && current != portal.From && current != portal.To)
            { NavNote += " portal ownership advanced; pause until the next graph query"; return null; }
            if (!StepFor(selected, out var strideStep, out _))
            { NavWait = true; NavNote += " portal pad motion is not known; WAIT"; return null; }
            double px = portal.Point.X - position.X / 65536.0, pz = portal.Point.Z - position.Z / 65536.0;
            double length2 = (double)strideStep.X * strideStep.X + (double)strideStep.Z * strideStep.Z;
            // Native 80082bb8 starts the requested walk animation after its current-velocity step;
            // the sprite VM later supplies speed. This issues an ordinary pad only, not a crossing proof.
            if (length2 == 0 && current == portal.From)
            { NavNote += " portal animation-start pad"; return selected; }
            bool across = portal.Targeted && current == portal.To;
            bool near = portal.Targeted && length2 > 0 && (px * px + pz * pz) * 65536 * 65536 <= length2;
            bool admitted = Admitted(selected, true, out int preferredNext, out _) && Owned(preferredNext);
            if (near || across || !admitted)
            {
                string? continuation = null; double score = double.MinValue;
                double dx = near || across ? portal.Into.X - position.X / 65536.0 : aimX;
                double dz = near || across ? portal.Into.Z - position.Z / 65536.0 : aimZ;
                bool advance = near || across || preferredNext >= 0 && Owned(preferredNext) && preferredNext != current;
                // Keep every existing strictly admitted direction unchanged. Native wall sliding repairs only
                // the case where the original finite-pad search found no owned continuation. A last pass accepts an
                // admitted stride that stays in the current triangle: near a portal one stride (about five units) can
                // fall short of the shared edge, and the next stride crosses it.
                for (int pass = 0; pass < 3 && continuation == null; pass++)
                {
                    allowSliding = pass != 0; bool requireAdvance = pass < 2;
                    foreach (var pair in ways)
                    {
                        if (!Admitted(pair.Key, true, out int next, out var resolved)) continue;
                        double rx = pass == 0 || resolved == default ? pair.Value.X : resolved.X;
                        double rz = pass == 0 || resolved == default ? pair.Value.Z : resolved.Z;
                        double length = Math.Sqrt(rx * rx + rz * rz);
                        if (length == 0) continue;
                        double dot = (rx * dx + rz * dz) / length;
                        if (dot <= 0 || dot <= score || !Owned(next) ||
                            requireAdvance && advance && next == current || across && next == portal.From) continue;
                        continuation = pair.Key; score = dot;
                    }
                }
                if (continuation == null)
                {
                    if (across) { NavNote += " portal crossed; pause until the next graph query"; return null; }
                    NavWait = true; NavNote += " portal has no admitted controlled pad continuation; WAIT";
                    NavNote += $" current={current & 0xffff} near={near} owned=[{string.Join(",", portal.Nodes.Select(n => n & 0xffff))}] into=({portal.Into.X:0},{portal.Into.Z:0})";
                    foreach (var pair in ways) NavNote += " " + DiagnoseStep(pair.Key);
                    return null;
                }
                NavNote += $" portal-continuation={continuation}"; return continuation;
            }
        }
        if (stuck >= 240 && stuck % 240 < 40)
        {
            int side = (stuck / 240) % 2 == 1 ? 1 : -1;
            string? detour = AimButton(ways, -aimZ * side + aimX * 0.2, aimX * side + aimZ * 0.2);
            if (detour != null && Admitted(detour, true, out _, out _)) { selected = detour; NavNote += $" admitted-detour={detour}"; }
        }
        string? around = RouteFieldAvoidance.Alternative(host, vm, mesh, position, ways, selected, aimX, aimZ, targetActor, out _);
        if (around != null && Admitted(around, true, out _, out _)) { selected = around; NavNote += $" admitted-avoidance={around}"; }
        return selected;
    }
}
