// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Xeno.Disc;
using Xeno.Field;

namespace Xeno.Tests.FieldVm;

/// <summary>sprite-parity [--field=N|all]: every sprite drawing the field's startup binds, decoded with its palettes read from
/// VRAM after the 80076ac0 upload (FieldSpritePlacement) and with the bank's own palettes; reports frames that differ.</summary>
internal static class SpriteParity
{
    public static int Run(string image, string which)
    {
        using var disc = XenoDisc.OpenImage(image);
        var shared = new FieldSharedResources(disc);
        int fields = 0, drawings = 0, frames = 0, differ = 0, failed = 0, compassDiffer = 0;
        // The compass pictures as the shared TIMs hold them (their own CLUTs), against the field VRAM's page decode.
        var bundle = disc.DirectoryFile(XenoDisc.FileTableDirectory, FieldVram.SharedFile);
        var pristine = new PsxVram(); FieldVram.UploadShared(pristine, bundle, shared.Placements);
        var art = shared.Compass; var reference = new[] { art.Dial.Decode(pristine), art.Glyphs.Decode(pristine), art.Shadow.Decode(pristine) };
        int first = which == "all" ? 0 : int.Parse(which), last = which == "all" ? 729 : first;
        for (int field = first; field <= last; field++)
        {
            FieldSceneData data;
            try { data = FieldSceneSource.Load(disc, field, shared); } catch (Exception) { continue; }
            var host = new UnboundFieldHost();
            var vm = VramRun.CreateStubbedVm(data.Archive, host);
            try { vm.Start(); } catch (Exception) { failed++; }
            fields++;
            var mine = new[] { art.Dial.Decode(data.Vram), art.Glyphs.Decode(data.Vram), art.Shadow.Decode(data.Vram) };
            for (int i = 0; i < 3; i++) if (!mine[i].Pixels.AsSpan().SequenceEqual(reference[i].Pixels)) { compassDiffer++; Console.WriteLine($"  field={field} compass picture {i} differs from the shared upload"); break; }
            var members = data.Archive.SpriteBanks.Length == 0 ? [] : FieldArchive.Members(data.Archive.SpriteBanks);
            foreach (var (actor, setup) in host.Sprites)
            {
                if ((uint)actor >= (uint)data.Archive.ObjectsCount || !data.Archive.Object(actor).Sprite) continue;
                var placement = FieldSpritePlacement.For(data.Archive, setup);
                if ((uint)placement.Member >= (uint)members.Count) continue;
                var bank = new SpriteBank(members[placement.Member].ToArray());
                placement.UploadPalettes(bank, data.Vram);
                var own = bank.SheetPictures ? new SpriteSheet(data.Vram, placement.Origin) : null;
                drawings++;
                int bad = 0;
                for (int number = 1; number <= bank.FrameCount; number++)
                {
                    SpriteFrame a, b;
                    try { a = bank.Frame(number, own, placement.Variant); } catch (Exception) { continue; }
                    b = bank.Frame(number, placement.Sheet(data.Vram), placement.Variant);
                    frames++;
                    if (!a.Image.Pixels.AsSpan().SequenceEqual(b.Image.Pixels)) bad++;
                }
                if (bad > 0) { differ++; Console.WriteLine($"  field={field} actor={actor} member={placement.Member} slot={placement.Slot} clut=({placement.Clut.X},{placement.Clut.Y}) palettes={bank.PaletteCount} frames_differ={bad}/{bank.FrameCount}"); }
            }
        }
        Console.WriteLine($"SPRITE_PARITY fields={fields} startup_failures={failed} drawings={drawings} frames={frames} drawings_differ={differ} compass_differ={compassDiffer}");
        return differ == 0 ? 0 : 1;
    }
}
