// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using Wol.Engine.Imaging;
using Wol.Engine.World;
using Xeno.Disc;

namespace Xeno.Ui;

/// <summary>
/// Converts a decoded Xenogears <see cref="SpriteBank"/> into a typed, Godot-free
/// <see cref="PortableCharacterBank"/> + <see cref="RasterImage"/> dictionary ready for
/// <see cref="IPortableFieldPresentation.SetCharacter"/>.
/// </summary>
public static class PortableCharacterBankBuilder
{
    public const float DefaultPixelSize = 3f / (4f * 64f);

    public static (PortableCharacterBank Bank, Dictionary<string, RasterImage> Images) FromSpriteBank(
        SpriteBank bank,
        SpriteHost host,
        SpriteSheet? sheet,
        int variant,
        string namePrefix,
        float pixelSize = DefaultPixelSize,
        ICollection<(int X, int Y, int Width, int Height)>? reads = null)
    {
        var images = new Dictionary<string, RasterImage>(StringComparer.Ordinal);
        var frames = new List<PortableCharacterFrame>();
        var clips = new List<PortableCharacterClip>();
        var seenFrames = new HashSet<int>();

        int frameCount = bank.FrameCount;
        for (int f = 1; f <= frameCount; f++)
        {
            SpriteFrame? decoded;
            try
            {
                decoded = bank.Frame(f, sheet, variant);
            }
            catch
            {
                continue;
            }
            if (decoded == null || decoded.Image.Width <= 0 || decoded.Image.Height <= 0)
                continue;

            string frameId = f.ToString(CultureInfo.InvariantCulture);
            string imgName = $"{namePrefix}_f{frameId}";
            images[imgName] = new RasterImage(decoded.Image.Width, decoded.Image.Height, RasterFormat.Rgba8, decoded.Image.Pixels);
            if (reads != null) foreach (var read in decoded.Reads) reads.Add(read);
            // The engine centres a frame's picture on its origin (y up, mirrored about the anchor with the picture): the
            // centre of the frame's rectangle (Left, Top, y down) from the sprite's anchor.
            var centre = new Vector2(decoded.Left + decoded.Image.Width / 2f, -(decoded.Top + decoded.Image.Height / 2f));
            frames.Add(new PortableCharacterFrame(
                Id: frameId,
                ImageName: imgName,
                Origin: centre,
                Size: new Vector2(decoded.Image.Width, decoded.Image.Height)));
            string mirrorId = frameId + ".m";
            frames.Add(new PortableCharacterFrame(
                Id: mirrorId,
                ImageName: imgName,
                Origin: centre,
                Size: new Vector2(decoded.Image.Width, decoded.Image.Height),
                FlipH: true));
            clips.Add(new PortableCharacterClip($"frame.{f}", [frameId], [1], Loop: false));
            clips.Add(new PortableCharacterClip($"frame.{f}.m", [mirrorId], [1], Loop: false));
            seenFrames.Add(f);
        }

        var decoder = new SpriteAnimations(bank, host);
        int animCount = bank.AnimationCount;
        for (int anim = 0; anim < animCount; anim++)
        {
            IReadOnlyList<SpriteClip> decodedClips;
            try
            {
                decodedClips = decoder.Decode(anim);
            }
            catch
            {
                continue;
            }
            if (decodedClips.Count == 0) continue;
            var primary = decodedClips[0];
            var clipFrames = new List<string>(primary.Samples.Count);
            var clipDurations = new List<int>(primary.Samples.Count);
            foreach (var sample in primary.Samples)
            {
                if (!seenFrames.Contains(sample.Frame)) continue;
                clipFrames.Add(sample.Frame.ToString(CultureInfo.InvariantCulture));
                clipDurations.Add(Math.Max(1, sample.Ticks));
            }
            if (clipFrames.Count == 0) continue;
            string clipName = anim switch { 0 => "idle", 1 => "walk", _ => $"animation.{anim}" };
            var clip = new PortableCharacterClip(
                Name: clipName,
                Frames: clipFrames,
                Durations: clipDurations,
                Loop: primary.LoopFrom >= 0,
                LoopFrom: primary.LoopFrom >= 0 ? Math.Clamp(primary.LoopFrom, 0, Math.Max(0, clipFrames.Count - 1)) : 0,
                Views: 1,
                Instant: primary.Instant);
            clips.Add(clip);
            if (anim is 0 or 1) clips.Add(clip with { Name = $"animation.{anim}" });
        }

        bool hasIdle = false;
        for (int i = 0; i < clips.Count; i++) if (clips[i].Name == "idle") { hasIdle = true; break; }
        if (!hasIdle && frames.Count > 0)
        {
            clips.Add(new PortableCharacterClip("idle", [frames[0].Id], [1]));
            clips.Add(new PortableCharacterClip("animation.0", [frames[0].Id], [1]));
        }

        var bankDoc = new PortableCharacterBank(
            PixelSize: pixelSize,
            AnimationHz: decoder.MotionHz > 0 ? decoder.MotionHz : 30f,
            // Each frame's origin is its own rectangle's centre, so a frame drawn below its anchor stays there.
            GroundOrigin: false,
            CameraFacing: true,
            Frames: frames,
            Clips: clips,
            AnchorDepthBias: 0.125f);

        return (bankDoc, images);
    }
}
