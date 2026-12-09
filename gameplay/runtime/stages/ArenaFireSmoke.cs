// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Numerics;
using Wol.Engine.Imaging;
using Wol.Engine.World;
using Xeno.Disc;

namespace Xeno.Stages;

/// <summary>
/// Not retail: a modern look for a burning arena. Its flames and smoke are columns of camera-facing quads blended
/// additively, each drawing a few frames the arena's program steps through VRAM (arena 18, Lahan in flames). Each such
/// column (a model turned about the vertical whose surfaces all add) is drawn instead as the engine's shader fire and
/// smoke, at the column's place, its flames as wide as the column and its smoke rising higher. The column stays when
/// the presentation draws no fire and smoke. Battle rules, timing and the arena's program are untouched.
/// </summary>
public static class ArenaFireSmoke
{
    /// <summary>The arenas drawn this way (arena 18: the burning village).</summary>
    public static readonly IReadOnlySet<int> Arenas = new HashSet<int> { 18 };

    // Warm flames; a smoke dark enough to read against the glowing ground.
    private static readonly Rgba32 Fire = new(255, 146, 58), Smoke = new(128, 118, 112);
    private const float FlameWidth = 0.85f, PlumeHeight = 1.7f;

    /// <summary>The fire and smoke for each column of <paramref name="arena"/>, keyed by its scene object.</summary>
    public static List<(string Object, PortableFireSmoke Effect)> Effects(BattleArenaData arena)
    {
        var effects = new List<(string, PortableFireSmoke)>();
        if (!Arenas.Contains(arena.Arena)) return effects;
        foreach (var placed in arena.Objects)
        {
            if ((uint)placed.Model >= (uint)arena.Models.Count || arena.ModelModes[placed.Model] != 1) continue;
            double minX = double.MaxValue, maxX = double.MinValue, maxY = 0;
            bool additive = true, any = false;
            foreach (var block in arena.Models[placed.Model].Blocks)
            foreach (var group in block.Groups)
            {
                if (group.Blend != "add") additive = false;
                for (int i = 0; i + 2 < group.Vertices.Count; i += 3)
                {
                    any = true;
                    minX = Math.Min(minX, group.Vertices[i]); maxX = Math.Max(maxX, group.Vertices[i]);
                    maxY = Math.Max(maxY, Math.Abs(group.Vertices[i + 1]));
                }
            }
            if (!additive || !any || maxX <= minX || maxY <= 0) continue;
            var at = new Vector3((float)placed.Position[0], (float)placed.Position[1], (float)placed.Position[2]);
            effects.Add((placed.Id.ToString(), new PortableFireSmoke(at, (float)(maxX - minX) * FlameWidth, (float)maxY * PlumeHeight,
                Fire, Smoke, 1f, 0.9f, placed.Id)));
        }
        return effects;
    }

    /// <summary>Draws each column's fire and smoke and hides the column; returns how many were replaced.</summary>
    public static int Apply(IPortableFieldPresentation field, BattleArenaData arena)
    {
        int replaced = 0;
        foreach (var (id, effect) in Effects(arena))
        {
            if (!field.SetFireSmoke(id, effect)) continue;
            field.SetActorVisible(id, false);
            replaced++;
        }
        return replaced;
    }
}
