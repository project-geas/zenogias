// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Xeno.Battle;
using Xeno.Battling;
using Xeno.Combat;
using Xeno.Disc;
using Xeno.Field;
using Xeno.Media;
using Xeno.Menu;
using Xeno.Sound;

namespace Xeno.Tests.Domain;

internal static class JapaneseDiscContracts
{
    public static void Run()
    {
        CheckRegionDetection();
        CheckMemoryCardPrefix();
        CheckWideTextRoundTrip();
        CheckExecutableAddressMapping();
        Console.WriteLine("JAPANESE_DISC_CONTRACTS_PASS region=1 save_prefix=1 wide_text=1 exe_map=1");
    }

    private static void CheckRegionDetection()
    {
        var jp = new byte[0x100];
        Encoding.ASCII.GetBytes("Sony Computer Entertainment Inc. for Japan area").CopyTo(jp.AsSpan(0x4c));
        if (XenoDiscImage.RegionOfExecutable(jp) != XenoDiscRegion.Japan)
            throw new InvalidOperationException("Failed to detect Japan region.");
        if (!XenoExecutable.IsJapanese(jp))
            throw new InvalidOperationException("XenoExecutable.IsJapanese returned false for JP header.");

        var us = new byte[0x100];
        Encoding.ASCII.GetBytes("Sony Computer Entertainment Inc. for North America area").CopyTo(us.AsSpan(0x4c));
        if (XenoDiscImage.RegionOfExecutable(us) != XenoDiscRegion.NorthAmerica)
            throw new InvalidOperationException("Failed to detect North America region.");
        if (XenoExecutable.IsJapanese(us))
            throw new InvalidOperationException("XenoExecutable.IsJapanese returned true for US header.");
    }

    private static void CheckMemoryCardPrefix()
    {
        if (XenoMemoryCard.FileName(0, XenoDiscRegion.NorthAmerica) != "bu00:BASLUS-006640")
            throw new InvalidOperationException("Unexpected US memory card name.");
        if (XenoMemoryCard.FileName(0, XenoDiscRegion.Japan) != "bu00:BISLPS-011600")
            throw new InvalidOperationException("Unexpected Japan memory card name.");
    }

    private static void CheckWideTextRoundTrip()
    {
        const int jpLead = 248;
        // Single-byte + wide lead 0xf8 0x10 + wide lead 0xf9 0x20 + NUL
        byte[] raw = [0x10, 0xf8, 0x10, 0xf9, 0x20, 0x00];
        var decoded = XenoText.Decode(raw, 0, wideLead: jpLead);
        if (decoded.Tokens.Count != 0)
            throw new InvalidOperationException($"Unexpected tokens in JP wide text: {decoded.Tokens.Count}");
        byte[] reencoded = XenoText.Encode(decoded.Text, wideLead: jpLead);
        if (!reencoded.SequenceEqual(raw))
            throw new InvalidOperationException($"JP wide text round-trip mismatch: {Convert.ToHexString(reencoded)} vs {Convert.ToHexString(raw)}");
    }

    private static void CheckExecutableAddressMapping()
    {
        var jp = new byte[0x100];
        Encoding.ASCII.GetBytes("Sony Computer Entertainment Inc. for Japan area").CopyTo(jp.AsSpan(0x4c));
        if (XenoExecutable.Address(jp, 0x80050190u) != 0x8004f834u) throw new InvalidOperationException("TextPalette JP map mismatch.");
        if (XenoExecutable.Address(jp, 0x80050238u) != 0x8004f8d8u) throw new InvalidOperationException("ButtonMap JP map mismatch.");
        if (XenoExecutable.Address(jp, 0x80057030u) != 0x800566d0u) throw new InvalidOperationException("ArctanOctant JP map mismatch.");
        if (XenoExecutable.Address(jp, 0x8004eaa0u) != 0x8004e948u) throw new InvalidOperationException("ModuleTable JP map mismatch.");
        if (XenoExecutable.Address(jp, 0x8001c76cu) != 0x8001c5f8u) throw new InvalidOperationException("TargetMarker JP map mismatch.");
    }

    public static void RunDiscCheck(string spec)
    {
        string[] parts = spec.Split('|');
        if (parts.Length < 2) throw new ArgumentException("--jp-check expects disc1_jp.bin|disc2_jp.bin");
        string disc1Path = parts[0], disc2Path = parts[1];

        using var disc1 = XenoDisc.OpenImage(disc1Path);
        using var disc2 = XenoDisc.OpenImage(disc2Path);
        if (!disc1.IsJapanese || disc1.DiscNumber != 1) throw new InvalidOperationException("Expected Japanese Disc 1.");
        if (!disc2.IsJapanese || disc2.DiscNumber != 2) throw new InvalidOperationException("Expected Japanese Disc 2.");

        // 1. Executables & Sound driver hashes
        byte[] exe1 = disc1.Executable(), exe2 = disc2.Executable();
        CheckSoundDriverRegion(exe1, "Disc 1");
        CheckSoundDriverRegion(exe2, "Disc 2");
        if (FieldTextWindow.ReadSpeedOverride(exe1) != null) throw new InvalidOperationException("JP exe should not report US PWB speed override.");
        if (XenoMovieSubtitles.HasHook(exe1)) throw new InvalidOperationException("JP exe should not report US PWB softsub hook.");

        // 2. Font, fallback glyph, kernel names, system[27] name code conversion
        var font = XenoFont.Load(disc1);
        if (font.Lead != 248 || font.Highest != 1800) throw new InvalidOperationException($"Unexpected JP font header: lead={font.Lead}, highest={font.Highest}");
        var fallback = LabelRaster.Fallback(disc1);
        if (fallback.Length != 22) throw new InvalidOperationException("Invalid JP fallback glyph.");
        var atlas = font.Atlas();
        if (atlas.Width != 256 || atlas.Height <= 0) throw new InvalidOperationException("Invalid JP font atlas.");
        string fontJson = font.DefinitionJson();
        if (!fontJson.Contains("\"glyphs\"", StringComparison.Ordinal)) throw new InvalidOperationException("Invalid JP font definition JSON.");
        string[] names = XenoNames.Load(disc1);
        if (names.Length != XenoNames.Slots || string.IsNullOrEmpty(names[0])) throw new InvalidOperationException("Failed to load JP kernel names.");
        var systemText = XenoDisc.Unpack(disc1.DirectoryFile(1, 5));
        var nameCodes = new XenoNameCodes(ResourceContainer.Split(systemText)[27], font.Lead);
        for (int slot = 0; slot < XenoNames.Slots; slot++)
        {
            if (string.IsNullOrEmpty(names[slot])) continue;
            byte[] dialogueBytes = nameCodes.EncodeDialogueName(names[slot]);
            if (dialogueBytes[0] == 0) throw new InvalidOperationException($"Empty JP dialogue bytes for name slot {slot}.");
        }

        // 3. Boot, New Game, Fields (Title 490, Opening 4, Lahan 60)
        var boot = new XenoBootProgram(disc1);
        if (!boot.Plays) throw new InvalidOperationException("JP boot program did not start.");
        var world = XenoNewGame.Create(disc1);
        var fieldOverlay = XenoDisc.Unpack(disc1.DirectoryFile(FieldVram.OverlayDirectory, FieldVram.OverlayFile));
        var placements = FieldVram.ReadPlacements(fieldOverlay);
        if (placements.Length != FieldVram.SharedCount) throw new InvalidOperationException("JP FieldVram placements failed.");
        var windowPackets = new FieldWindowPackets(fieldOverlay);
        var vram = new PsxVram();
        FieldWindowPackets.UploadTextPalette(vram, exe1);
        var buttonMap = FieldTextSource.ButtonMap(exe1);
        if (buttonMap.Length != 0x100) throw new InvalidOperationException("JP ButtonMap failed.");
        foreach (int fieldId in new[] { 490, 4, 60 })
        {
            var archive = FieldArchive.Load(disc1, fieldId);
            if (!XenoText.IsEmptyBlock(archive.Dialogue))
            {
                var msgs = XenoText.Messages(archive.Dialogue, wideLead: font.Lead);
                if (msgs.Count == 0) throw new InvalidOperationException($"JP field {fieldId} decoded 0 messages.");
            }
        }

        // 4. Menus (2597, 2598, 2599, 2601, 2602) & MenuTables / DiscMenuCatalogs
        var menuTables = new MenuTables(disc1);
        var catalogs = DiscMenuCatalogs.For(disc1);
        if (catalogs.CharacterNames.Length != 11 || menuTables.MenuText().Length == 0)
            throw new InvalidOperationException("JP menu catalogs empty.");
        if (!MenuProgram.IsMetric(disc1)) throw new InvalidOperationException("JP disc should report metric weights.");
        foreach (int file in new[] { 3, 4, 5, 7, 8 })
        {
            var prog = MenuProgram.Load(disc1, file);
            if (!prog.IsJapanese || !prog.MetricWeights) throw new InvalidOperationException($"JP MenuProgram file {file} flags invalid.");
        }
        _ = new MenuVram(MenuProgram.Load(disc1, 3), font, disc1);

        // 5. Battle overlay (0038), BattleCommandRing, BattleDeathblowDisplay, TargetMarker, StaticLights, EntryCapture
        var battleOverlay = new BattleOverlayTables(disc1);
        if (!battleOverlay.IsJapanese || battleOverlay.FootDamageCap != 9999 || battleOverlay.GearDamageCap != 9999 || battleOverlay.BattleFlashesDisabled)
            throw new InvalidOperationException("JP BattleOverlayTables flags invalid.");
        var spline = battleOverlay.SplineWeights();
        var chain = battleOverlay.BasicChain();
        var (patterns, rows) = battleOverlay.DeathblowPatterns();
        if (spline.Length != 160 || chain.Length != 24 || patterns.Length != 13 || rows.Length != 13)
            throw new InvalidOperationException("JP BattleOverlayTables tables invalid.");
        var ring = CommandRingTables.Read(battleOverlay);
        var dbDisplay = DeathblowDisplayTables.Read(battleOverlay);
        if (ring.Rows.Length == 0 || dbDisplay.Codes.Length != 13)
            throw new InvalidOperationException("JP CommandRing / DeathblowDisplay failed.");
        var marker = BattleInterfaceSource.TargetMarker(exe1);
        var lights = BattleModelPackets.StaticLights.FromExecutable(exe1);
        var arctan = BattlingArctangent.FromExecutable(exe1);
        if (marker == null || arctan.Octant.Length != BattlingArctangent.OctantEntries)
            throw new InvalidOperationException("JP TargetMarker / Arctangent failed.");
        BattleHudSource.UploadTextPalette(disc1, vram);

        // 6. World map (0037) & package 0 (Disc 1 & Disc 2)
        var wmProg = WorldMapProgram.Load(disc1);
        if (!wmProg.IsJapanese || wmProg.Configurations.Length != 9 || wmProg.Tasks.Length != 15)
            throw new InvalidOperationException("JP WorldMapProgram failed.");
        var wmPkg = WorldMapPackage.Load(disc1, 0, wmProg);
        if (wmPkg.Names.Length == 0) throw new InvalidOperationException("JP WorldMapPackage names empty.");
        var wmProg2 = WorldMapProgram.Load(disc2);
        if (!wmProg2.IsJapanese) throw new InvalidOperationException("JP Disc 2 WorldMapProgram failed.");

        // 7. Battling (module 4)
        var battling = new BattlingProgram(disc1);
        if (battling.Image.Length == 0) throw new InvalidOperationException("JP BattlingProgram failed.");

        // 8. FieldTextWindow rendering JP kanji dialogue + XenoMemoryCard.Save round-trip
        var lahan = FieldArchive.Load(disc1, 60);
        var textSource = new FieldTextSource(
            font, systemText,
            slot => nameCodes.EncodeDialogueName(names[slot]),
            world.PartyIdentity, buttonMap, fallback);
        var textWindow = new FieldTextWindow();
        textWindow.Initialise(0, 0, 0, 12, 4);
        int firstMsg = BinaryPrimitives.ReadUInt16LittleEndian(lahan.Dialogue.AsSpan(4));
        textWindow.Enqueue(new TextCursor(lahan.Dialogue, firstMsg));
        for (int tick = 0; tick < 60 && textWindow.Stopped == 0; tick++)
            textWindow.Frame(textSource);
        if (string.IsNullOrEmpty(textWindow.Shown()))
            throw new InvalidOperationException("JP FieldTextWindow rendered empty text for Lahan.");

        byte[] cardFile = XenoMemoryCard.Save(disc1, world, [0, 0xff, 0xff], 0, 1, out byte[] savedRecord);
        if (cardFile.Length != XenoMemoryCard.FileSize || savedRecord.Length != XenoMemoryCard.RecordSize)
            throw new InvalidOperationException("JP XenoMemoryCard.Save produced invalid size.");

        // 9. BattleInterfaceSource.Result on JP
        var battleResult = BattleInterfaceSource.Result(disc1, font);
        if (battleResult.Textures.Count == 0) throw new InvalidOperationException("JP BattleInterfaceSource.Result failed.");

        Console.WriteLine($"JAPANESE_DISC_CHECK_PASS disc1=SLPS-01160 disc2=SLPS-01161 font_lead={font.Lead} glyphs={font.Highest - font.Base + 1} names={names.Length} menus=5 battle=1 worldmap=2 battling=1 field_window=1 save=1");
    }

    private static void CheckSoundDriverRegion(byte[] executable, string label)
    {
        int from = (int)(0x80037a30u - 0x80010000u + 2048);
        int to = (int)(0x8004dea8u - 0x80010000u + 2048);
        string actual = Convert.ToHexStringLower(SHA256.HashData(executable.AsSpan(from, to - from)));
        if (actual != XenoSoundDriver.JapanDriverSha256)
            throw new InvalidOperationException($"{label} JP sound driver hash mismatch: {actual}");
    }
}
