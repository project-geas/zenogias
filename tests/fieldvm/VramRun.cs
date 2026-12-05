// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Xeno.Disc;
using Xeno.Field;

namespace Xeno.Tests.FieldVm;

/// <summary>vram --field=N --frames=K: the field's scripts on a host whose VRAM calls write the field's own loaded VRAM
/// (PsxVram); reports the words that changed and the pictures of the field's picture set that read them.</summary>
internal static class VramRun
{
    private sealed class Host : UnboundFieldHost
    {
        public readonly PsxVram Vram;
        public FieldArchive Archive = null!;
        /// <summary>Sprite drawings bound (80076ac0): placement, bank and the frames decoded at bind time.</summary>
        public new readonly List<(int Actor, FieldSpritePlacement Placement, SpriteBank Bank, SpriteFrame[] Frames)> Drawings = new();
        public Host(PsxVram vram) : base(0xff, 0xff, 0xff) { Vram = vram; }
        public override void ActorSprite(int actor, in FieldSpriteSetup setup)
        {
            base.ActorSprite(actor, setup);
            if ((uint)actor >= (uint)Archive.ObjectsCount || !Archive.Object(actor).Sprite) return;
            var placement = FieldSpritePlacement.For(Archive, setup);
            var members = FieldArchive.Members(Archive.SpriteBanks);
            if ((uint)placement.Member >= (uint)members.Count) throw new InvalidOperationException($"Sprite bank member {placement.Member} is outside the field's {members.Count} banks.");
            var bank = new SpriteBank(members[placement.Member].ToArray());
            placement.UploadPalettes(bank, Vram);
            var frames = new SpriteFrame[bank.FrameCount];
            for (int number = 1; number <= bank.FrameCount; number++) frames[number - 1] = bank.Frame(number, placement.Sheet(Vram), placement.Variant);
            Drawings.Add((actor, placement, bank, frames));
        }
        public override void MoveImage(int x, int y, int width, int height, int dx, int dy) { base.MoveImage(x, y, width, height, dx, dy); Vram.Move((short)x, (short)y, (short)width, (short)height, dx, dy); }
        public override void ClearImage(int x, int y, int width, int height, int red, int green, int blue) { base.ClearImage(x, y, width, height, red, green, blue); Vram.Fill(x, y, width, height, red, green, blue); }
        public override ushort[] StoreImage(int x, int y, int width, int height) { base.StoreImage(x, y, width, height); return Vram.Read(x, y, width, height); }
        public override void LoadImage(int x, int y, int width, int height, ushort[] words) { base.LoadImage(x, y, width, height, words); Vram.Write(x, y, width, height, words); }
    }

    public static int Run(string image, int field, int frames)
    {
        using var disc = XenoDisc.OpenImage(image);
        var data = FieldSceneSource.Load(disc, field, new FieldSharedResources(disc));
        var before = (ushort[])data.Vram.Words.Clone();
        var overlay = XenoDisc.Unpack(disc.DirectoryFile(FieldVram.OverlayDirectory, FieldVram.OverlayFile));
        var host = new Host(data.Vram) { Archive = data.Archive, Overlay = address => System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(overlay.AsSpan((int)((uint)address - FieldVram.OverlayBase))), DialogueBlock = data.Archive.Dialogue };
        var vm = CreateStubbedVm(data.Archive, host);
        int ran = 0; string stop = "";
        try { vm.Start(); } catch (FieldScriptException error) { stop = "startup: " + error.Message; frames = 0; }
        var startWords = (ushort[])data.Vram.Words.Clone();
        int changedLow = 0;
        for (int frame = 0; frame < frames; frame++)
        {
            var previous = (ushort[])data.Vram.Words.Clone();
            try { vm.Frame(); } catch (FieldScriptException error) { stop = $"frame {frame}: " + error.Message; break; }
            host.Pictures.Frame(host); ran++;
            for (int i = 0; i < previous.Length; i++) if ((previous[i] ^ data.Vram.Words[i]) != 0) { changedLow++; }
        }
        int changed = 0, left = 1024, top = 512, right = 0, bottom = 0, low15 = 0;
        for (int i = 0; i < startWords.Length; i++)
            if (startWords[i] != data.Vram.Words[i]) { changed++; if (((startWords[i] ^ data.Vram.Words[i]) & 0x7fff) != 0) low15++; int x = i % 1024, y = i / 1024; left = Math.Min(left, x); top = Math.Min(top, y); right = Math.Max(right, x + 1); bottom = Math.Max(bottom, y + 1); }
        int pictures = 0;
        foreach (string key in data.Textures.Order)
        {
            bool reads = false;
            foreach (var (x, y, w, h) in data.Textures.Reads(key)) reads |= x < right && left < x + w && y < bottom && top < y + h;
            if (!reads) continue;
            var a = data.Textures.Pictures[key]; var b = data.Textures.Render(key);
            if (!a.Pixels.AsSpan().SequenceEqual(b.Pixels)) { pictures++; Console.WriteLine($"  changed picture {key}"); }
        }
        int spriteFrames = 0, spritesChanged = 0;
        foreach (var (actor, placement, bank, drawn) in host.Drawings)
        {
            int changedFrames = 0;
            foreach (var frame in drawn)
            {
                bool reads = false;
                foreach (var (x, y, w, h) in frame.Reads) reads |= x < right && left < x + w && y < bottom && top < y + h;
                if (!reads) continue;
                var again = bank.Frame(frame.Number, placement.Sheet(data.Vram), placement.Variant);
                if (!again.Image.Pixels.AsSpan().SequenceEqual(frame.Image.Pixels)) changedFrames++;
            }
            spriteFrames += drawn.Length; if (changedFrames > 0) spritesChanged++;
            if (changedFrames > 0) Console.WriteLine($"  changed sprite actor={actor} member={placement.Member} slot={placement.Slot} clut=({placement.Clut.X},{placement.Clut.Y}) frames={changedFrames}/{drawn.Length}");
        }
        Console.WriteLine($"VRAM_SPRITES field={field} drawings={host.Drawings.Count} frames={spriteFrames} drawings_changed={spritesChanged}");
        Console.WriteLine($"VRAM_RUN field={field} frames={ran} calls={host.VramCalls.Count} changed_words={changed} (low 15 bits {low15}) box=({left},{top})-({right},{bottom}) word_changes_per_frame_total={changedLow} pictures_changed={pictures} palette_rows={(host.Pictures.Capture?.Length ?? 0) / 256} strips={host.Pictures.Strips.Count}{(stop == "" ? "" : " stopped " + stop)}");
        Console.WriteLine($"  palette rect ({host.Pictures.PaletteX},{host.Pictures.PaletteY},{host.Pictures.PaletteWidth},{host.Pictures.PaletteHeight}) strips [{string.Join(" ", host.Pictures.Strips.ConvertAll(t => $"({t.X},{t.Y},{t.Width},{t.Height})->({t.TargetX},{t.TargetY})"))}]");
        return 0;
    }

    internal static FieldInterpreter CreateStubbedVm(FieldArchive archive, IFieldHost host)
    {
        var vm = FieldInterpreter.ForArchive(archive, new FieldVariableBank(new ScriptVariables(0, 0x400), new ScriptVariables(0x400, 0x400)), host);
        foreach (var info in FieldOpcodes.All)
            if (!vm.IsImplemented(info.Code) && info.Flow is OpcodeFlow.Next)
                vm.Register(info.Code, machine => machine.Advance(FieldOpcodes.Decode(machine.Code, machine.Entity.Pc).Length));
        return vm;
    }
}
