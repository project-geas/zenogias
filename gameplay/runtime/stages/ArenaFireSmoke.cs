// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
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
/// the presentation draws no fire and smoke. The arena's backdrop (its outer ground, the model drawn in mode 4, which
/// the low battle camera sees rise around the fight like a bowl) is kept and painted from <see cref="SkyMargin"/> past
/// the ground the battle stands on as the smoky land beyond, glowing toward the horizon; the columns standing there go.
/// The arena's panorama, the burning village, stands around it as a ring far past that land
/// (<see cref="BackdropReach"/>, <see cref="BackdropHeight"/>), so it is seen past the battle whichever way the camera
/// turns, and the Gears cast shadows from each fire and onto the ground beneath them. Around the fires the arena gets their
/// flickering light on the ground and the Gears, a smoky haze with distance, heat shimmer above each fire and
/// sharpening, with the brightest fire above white on an HDR display; its textures are drawn at the display's
/// resolution rather than the console's (<see cref="TextureGrid"/>), and the whole picture at the display's colour depth
/// rather than the console's 15 bits. Battle rules, timing and the arena's program are untouched.
/// </summary>
public static class ArenaFireSmoke
{
    /// <summary>The arenas drawn this way (arena 18: the burning village).</summary>
    public static readonly IReadOnlySet<int> Arenas = new HashSet<int> { 18 };

    // Warm flames; a smoke dark enough to read against the glowing ground.
    private static readonly Rgba32 Fire = new(255, 146, 58), Smoke = new(128, 118, 112);
    private const float FlameWidth = 0.85f, PlumeHeight = 1.7f;

    // A night sky, glowing orange at the horizon over the burning village, with its smoke across it, its horizon lowered
    // toward the painted backdrop as the battle camera, looking down, sees it; a warm smoky haze; the fires' light reaching
    // eight flame widths.
    private static readonly PortableAtmosphere Night = new(
        SkyHigh: new Rgba32(10, 12, 30), SkyLow: new Rgba32(160, 64, 26), SkySmoke: new Rgba32(70, 56, 50),
        Haze: new Rgba32(80, 36, 22), HazeNear: 60f, HazeFar: 300f, HazeLimit: 0.3f,
        FireLight: 0.5f, FireReach: 8f, Shimmer: 0.35f, Sharpen: 0.35f, SkyHorizon: -4f, Shadows: 0.9f);

    /// <summary>The pixel grid the PlayStation's texture addressing works on for <paramref name="arena"/>: the console's
    /// 320 x 224, or none (textures sampled at the display's resolution) for an arena drawn this way.</summary>
    public static (int Width, int Height) TextureGrid(BattleArenaData arena) => Arenas.Contains(arena.Arena) ? (0, 0) : (320, 224);

    /// <summary>The bits per colour channel the picture of a battle in <paramref name="arena"/> is drawn with: the
    /// console's 15-bit frame buffer (5), or the display's (8) for an arena drawn this way, whose sky, smoke and haze are
    /// smooth gradients and whose fires rise above white.</summary>
    public static int ColourBits(BattleArenaData arena) => Arenas.Contains(arena.Arena) ? 8 : 5;

    /// <summary>Whether the Gears and effects loaded into a battle in <paramref name="arena"/> (their models and the
    /// texture pages their polygons are drawn with, not the arena's own ground and backdrop) are sampled as painted pixel
    /// art, so the diagonal lines painted into them draw straight and smooth at the display's resolution: an arena drawn
    /// this way.</summary>
    public static bool PixelArtModels(BattleArenaData arena) => Arenas.Contains(arena.Arena);

    /// <summary>Where the night sky starts to be painted over the backdrop, past the edge of the ground the battle stands
    /// on, and how far beyond that it covers the backdrop wholly (scene units).</summary>
    public const float SkyMargin = 0f, SkyFade = 6f;
    /// <summary>The height above the ground (scene units) up to which the sky is painted: the backdrop is flat ground, and
    /// a Gear or effect standing or moving out there is drawn as itself.</summary>
    public const float SkyCeiling = 1f;
    /// <summary>The burning village (the arena's panorama) stands as a ring this many times as far out as where the land
    /// starts to be painted, far past the battle so it stays put as the camera moves, and this tall (scene units).</summary>
    public const float BackdropReach = 4f, BackdropHeight = 48f;

    /// <summary>The ground the battle stands on: the x and z extent of the arena's models that are neither columns (mode
    /// 1) nor its backdrop (mode 4), or null when it has none.</summary>
    public static (float MinX, float MaxX, float MinZ, float MaxZ)? Ground(BattleArenaData arena)
    {
        float minX = float.MaxValue, maxX = float.MinValue, minZ = float.MaxValue, maxZ = float.MinValue;
        foreach (var placed in arena.Objects)
        {
            if ((uint)placed.Model >= (uint)arena.Models.Count || arena.ModelModes[placed.Model] is 1 or 4) continue;
            foreach (var block in arena.Models[placed.Model].Blocks)
            foreach (var group in block.Groups)
                for (int i = 0; i + 2 < group.Vertices.Count; i += 3)
                {
                    float x = (float)(group.Vertices[i] + placed.Position[0]), z = (float)(group.Vertices[i + 2] + placed.Position[2]);
                    minX = Math.Min(minX, x); maxX = Math.Max(maxX, x); minZ = Math.Min(minZ, z); maxZ = Math.Max(maxZ, z);
                }
        }
        return maxX > minX && maxZ > minZ ? (minX, maxX, minZ, maxZ) : null;
    }

    // The night sky's reach for this arena: the centre of its ground and the radius the sky starts at (from the ground's
    // furthest side plus the margin), or null when it has no ground.
    private static (Vector2 Centre, float Inner)? Reach(BattleArenaData arena) =>
        Ground(arena) is { } g ? (new Vector2((g.MinX + g.MaxX) / 2, (g.MinZ + g.MaxZ) / 2), Math.Max(g.MaxX - g.MinX, g.MaxZ - g.MinZ) / 2 + SkyMargin) : null;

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

    /// <summary>Lays the atmosphere over the arena, then draws each column's fire and smoke and hides the column; a
    /// column standing where the night sky is painted over the backdrop is only hidden. Returns how many columns became fire.</summary>
    public static int Apply(IPortableFieldPresentation field, BattleArenaData arena)
    {
        var effects = Effects(arena);
        if (effects.Count == 0) return 0;
        var reach = Reach(arena);
        field.SetAtmosphere(reach is { } r
            ? Night with { SkyCentre = r.Centre, SkyInner = r.Inner, SkyOuter = r.Inner + SkyFade, SkyCeiling = SkyCeiling, BackdropRadius = r.Inner * BackdropReach, BackdropHeight = BackdropHeight }
            : Night);
        int replaced = 0;
        foreach (var (id, effect) in effects)
        {
            if (reach is { } sky && Vector2.Distance(new Vector2(effect.Position.X, effect.Position.Z), sky.Centre) > sky.Inner)
            {
                field.SetActorVisible(id, false);
                continue;
            }
            if (!field.SetFireSmoke(id, effect)) continue;
            field.SetActorVisible(id, false);
            replaced++;
        }
        return replaced;
    }
}
