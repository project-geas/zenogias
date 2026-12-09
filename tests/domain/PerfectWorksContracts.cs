// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xeno.Combat;
using Xeno.Disc;
using Xeno.Field;
using Xeno.Media;
using Xeno.Menu;
using Xeno.Sound;

namespace Xeno.Tests.Domain;

internal static class PerfectWorksContracts
{
    public static void Run()
    {
        CheckNameGlyphRoundTrip();
        CheckTextSpeedOverride();
        CheckMetricWeights();
        CheckMovieSubtitleComposite();
        Console.WriteLine("PERFECT_WORKS_CONTRACTS_PASS names=1 speed=1 metric=1 softsubs=1");
    }

    private static void CheckNameGlyphRoundTrip()
    {
        var slot = new byte[XenoNames.SlotBytes];
        foreach (string expected in new[] { "Weltall 2", "[]Regulus", "[]Stier", "A=B", "Fei" })
        {
            XenoSaveRecord.EncodeName(expected, slot);
            string actual = XenoNames.Name(slot);
            if (actual != expected) throw new InvalidOperationException($"Name round-trip mismatch: expected '{expected}', got '{actual}'.");
        }
        // Arbitrary single-byte glyph preserves code through private-use area U+E000..U+E0FF.
        slot.AsSpan().Clear();
        slot[0] = 0x7f;
        string pua = XenoNames.Name(slot);
        if (pua.Length != 1 || pua[0] != '\ue07f') throw new InvalidOperationException($"Unexpected private-use decode: {pua}.");
        var reencoded = new byte[XenoNames.SlotBytes];
        XenoSaveRecord.EncodeName(pua, reencoded);
        if (reencoded[0] != 0x7f) throw new InvalidOperationException($"Unexpected private-use encode: 0x{reencoded[0]:x2}.");
    }

    private static void CheckTextSpeedOverride()
    {
        var exe = new byte[0x30000];
        BinaryPrimitives.WriteUInt32LittleEndian(exe.AsSpan(0x18), 0x80010000u);
        int at = 0x25164;
        BinaryPrimitives.WriteUInt32LittleEndian(exe.AsSpan(at), 0x92020068u); // retail lbu $v0, 0x68($s0)
        if (FieldTextWindow.ReadSpeedOverride(exe) != null) throw new InvalidOperationException("Retail executable should not override text speed.");
        BinaryPrimitives.WriteUInt32LittleEndian(exe.AsSpan(at), 0x34020005u); // PW fast text
        if (FieldTextWindow.ReadSpeedOverride(exe) != 5) throw new InvalidOperationException("Fast text executable should return speed 5.");
        BinaryPrimitives.WriteUInt32LittleEndian(exe.AsSpan(at), 0x340200ffu); // PW instant text
        if (FieldTextWindow.ReadSpeedOverride(exe) != 255) throw new InvalidOperationException("Instant text executable should return speed 255.");
    }

    private static void CheckMetricWeights()
    {
        var fei = new CharacterState(0) { WeightBase = 67, WeightExtra = 0, WeightTenths = 0 };
        var imperial = CharacterEquipmentCatalog.Weight(fei, metric: false);
        var metric = CharacterEquipmentCatalog.Weight(fei, metric: true);
        if (imperial != (147, 4)) throw new InvalidOperationException($"Expected imperial 147.4, got {imperial}.");
        if (metric != (67, 0)) throw new InvalidOperationException($"Expected metric 67.0, got {metric}.");
    }

    private static void CheckMovieSubtitleComposite()
    {
        // 64-byte BGRA palette + 16 pixels (8 bytes) for a single 16x1 row at (col=1, y=2) -> x=16..31, y=2.
        var data = new byte[64 + 8];
        // Palette index 1: opaque red (B=0, G=0, R=255, A=0x80)
        data[4] = 0; data[5] = 0; data[6] = 255; data[7] = 0x80;
        // Palette index 2: 50% green (B=0, G=200, R=0, A=0x40)
        data[8] = 0; data[9] = 200; data[10] = 0; data[11] = 0x40;
        // First two pixels: low nibble = 1 (opaque red), high nibble = 2 (50% green)
        data[64] = 0x21;
        var cue = new XenoMovieSubtitles.Cue(Offset: 64, RowBytes: 8, XByteOffset: (ushort)(2 * 16 * 3), ColumnStart: 1, ColumnEnd: 2, FrameStart: 10, FrameEnd: 20);
        var subs = new XenoMovieSubtitles(data, [cue]);

        int w = 64, h = 8;
        var rgb = new byte[w * h * 3];
        Array.Fill(rgb, (byte)100);
        // Outside frame range: untouched
        subs.Composite(9, w, h, rgb);
        if (rgb[(2 * w + 16) * 3] != 100) throw new InvalidOperationException("Subtitle drew before FrameStart.");
        // Inside frame range
        subs.Composite(10, w, h, rgb);
        int p0 = (2 * w + 16) * 3;
        if (rgb[p0] != 255 || rgb[p0 + 1] != 0 || rgb[p0 + 2] != 0)
            throw new InvalidOperationException($"Opaque subtitle pixel wrong: ({rgb[p0]},{rgb[p0 + 1]},{rgb[p0 + 2]}).");
        int p1 = (2 * w + 17) * 3;
        if (rgb[p1] != 50 || rgb[p1 + 1] != 150 || rgb[p1 + 2] != 50)
            throw new InvalidOperationException($"Blended subtitle pixel wrong: ({rgb[p1]},{rgb[p1 + 1]},{rgb[p1 + 2]}).");
    }

    /// <summary>Real-disc + real Perfect Works Build file integration check (--pw-check=disc1.bin|pw_repo_dir).</summary>
    /// <summary>
    /// A patched disc pair as the installer copies it (e.g. a Perfect Works Build xdelta applied to both discs): every catalogue
    /// the game builds before its first frame (XenoApp.Start) must come up from the patched tables.
    /// </summary>
    public static void RunInstalledCheck(string root)
    {
        // An installed pair of discs, or (a .bin path) one disc image of a build variant as disc 1.
        if (File.Exists(root))
        {
            using var image = XenoDisc.OpenImage(root);
            CheckDisc(image, 1);
        }
        else
        {
            using var discs = XenoDiscSet.Open(root);
            for (int number = 1; number <= XenoDiscSet.DiscCount; number++) CheckDisc(discs.Disc(number), number);
        }
        Console.WriteLine("PERFECT_WORKS_INSTALLED_CHECK_PASS");
    }

    private static void CheckDisc(XenoDisc disc, int number)
    {
        {
            var catalogs = DiscMenuCatalogs.For(disc);
            if (catalogs.Merchants.Length != MenuTables.Merchants || catalogs.CharacterNames.Length != 11) throw new InvalidOperationException($"Disc {number}: incomplete menu catalogues.");
            foreach (string? error in catalogs.GearMerchantErrors) if (error != null) Console.WriteLine($"  disc {number}: {error}");
            _ = MenuProgram.Load(disc);
            // Everything the build's data feeds a decoder: field dialogue, the menu VRAM, the battle overlay's tables, every
            // world-map package, every Battling Gear, the battle result data and the battle tables.
            var font = XenoFont.Load(disc);
            int fields = 0, messages = 0, battles = 0; var battleErrors = new List<string>();
            for (int index = 0; index < FieldArchive.FieldCount(disc); index++)
            {
                if (!FieldArchive.IsArchive(disc.Field(index))) continue;
                var archive = FieldArchive.Load(disc, index); fields++;
                if (!XenoText.IsEmptyBlock(archive.Dialogue)) messages += XenoText.Messages(archive.Dialogue, wideLead: font.Lead).Count;
                // Every formation row the field holds, loaded as the battle start loads it, with a New Game party.
                if (archive.Encounters.Length < 0x210) continue;
                for (int formation = 0; formation < 16; formation++)
                {
                    if (!BattleArenaSource.Formation(archive.Encounters, formation).AsSpan().ContainsAnyExcept((byte)0)) continue;
                    try { _ = Xeno.Combat.BattleEncounter.FromDisc(XenoNewGame.Create(disc), disc, index, archive.Encounters, formation); battles++; }
                    catch (Exception error) { battleErrors.Add($"{index}:{formation}: {error.GetType().Name}: {error.Message}"); }
                }
            }
            foreach (string error in battleErrors.Take(20)) Console.WriteLine($"  disc {number} battle {error}");
            if (battleErrors.Count > 0) throw new InvalidOperationException($"Disc {number}: {battleErrors.Count} field formations do not load.");
            foreach (int file in new[] { 3, 4, 5, 7, 8 }) _ = MenuProgram.Load(disc, file);
            _ = new MenuVram(MenuProgram.Load(disc, 3), font, disc);
            var overlay = new BattleOverlayTables(disc);
            _ = overlay.SplineWeights(); _ = overlay.BasicChain(); _ = overlay.DeathblowPatterns();
            _ = CommandRingTables.Read(overlay); _ = DeathblowDisplayTables.Read(overlay);
            var worldMap = WorldMapProgram.Load(disc);
            for (int configuration = 0; configuration < worldMap.MapRecords.Length; configuration++) _ = WorldMapPackage.Load(disc, configuration, worldMap);
            var battling = new Xeno.Battling.BattlingContent(new Xeno.Battling.BattlingProgram(disc));
            _ = BattleInterfaceSource.Result(disc, font); _ = BattleResultTables.Load(disc);
            // Every battle sound bank of directory 0x2c, loaded by the disc's own sound driver.
            int banks = 0;
            using (var driver = new XenoSoundDriver(disc.Executable(), new StubAudioSandbox()))
                for (int file = 0; file < Xeno.Battle.BattleEffectBanks.DirectorySize(disc, 0x2c); file++)
                {
                    var data = disc.DirectoryFile(0x2c, file);
                    if (data.Length >= 4 && data.AsSpan(0, 4).SequenceEqual("wds "u8)) { driver.FreeBank(driver.LoadBank(data)); banks++; }
                }
            // The battle HUD's technique and special option lines (directory 35: Gear, on foot, options).
            int lines = 0;
            foreach (int file in new[] { 0, -1, 1 })
            {
                var table = disc.DirectoryFile(35, file);
                for (int index = 0; BattleInterfaceSource.Entry(table, index, font.Lead) is { }; index++) lines++;
            }
            Console.WriteLine($"  disc {number}: {fields} fields, {messages} messages, {battles} field battles, {worldMap.MapRecords.Length} world maps, {lines} technique lines, {banks} battle sound banks, Battling content decoded");
            var program = BattleProgramVariants.Read(new BattleOverlayTables(disc));
            Console.WriteLine($"  disc {number}: menu, {catalogs.Merchants.Length} merchants, {catalogs.GearMerchants.Length} Gear merchants; battle program {program}; menu program {catalogs.MainMenu.Program}; event overlay {EventOverlayVariants.Read(disc)}; executable {ExecutableVariants.Read(disc)}; Battling rebalanced {new Xeno.Battling.BattlingProgram(disc).Rebalanced}");
        }
    }

    public static void RunDiscCheck(string spec)
    {
        string[] parts = spec.Split('|', 2);
        if (parts.Length != 2) throw new ArgumentException("--pw-check needs <disc1.bin>|<pw_repo_dir>.");
        string discPath = parts[0], pwDir = parts[1];
        string inGame = Path.Combine(pwDir, "in_game");

        using var baseImage = new XenoDiscImage(discPath);
        var overlay = new OverlaidDiscSource(baseImage);

        // Apply representative PW patches: font, names, items/spells, bug_fix battle overlay, metric menu, softsub exe + fmv1, encounter rate worldmap, autorun field overlay
        overlay.Override(28, File.ReadAllBytes(Path.Combine(inGame, "font", "script", "0028")));
        overlay.Override(29, File.ReadAllBytes(Path.Combine(inGame, "item_spell_files", "0029")));
        overlay.Override(36, File.ReadAllBytes(Path.Combine(inGame, "Autorun", "0036")));
        overlay.Override(37, File.ReadAllBytes(Path.Combine(inGame, "encounter_rate", "cd1", "0037")));
        overlay.Override(38, File.ReadAllBytes(Path.Combine(inGame, "item_spell_files", "0038")));
        overlay.Override(2593, File.ReadAllBytes(Path.Combine(inGame, "item_spell_files", "2593.unk8")));
        overlay.Override(2594, File.ReadAllBytes(Path.Combine(inGame, "item_spell_files", "2594")));
        overlay.Override(2595, File.ReadAllBytes(Path.Combine(inGame, "names", "2595")));
        overlay.Override(2597, File.ReadAllBytes(Path.Combine(inGame, "metrics", "2597")));
        overlay.Override(2605, File.ReadAllBytes(Path.Combine(inGame, "chapters", "2605")));
        overlay.Override(2607, File.ReadAllBytes(Path.Combine(inGame, "exp_data", "2607.unk4")));
        overlay.Override(2614, File.ReadAllBytes(Path.Combine(inGame, "bug_fix", "2614")));
        overlay.OverrideExecutable(File.ReadAllBytes(Path.Combine(inGame, "sub_executable", "disc1", "SLUS_006.64")));
        for (int i = 4150; i <= 4157; i++)
            overlay.Override(i, File.ReadAllBytes(Path.Combine(inGame, "fmv1", $"{i}.str")));

        using var disc = new XenoDisc(overlay);

        // 1. Font & names
        var font = XenoFont.Load(disc);
        if (font.Narrow != 84) throw new InvalidOperationException($"Expected PW font narrow=84, got {font.Narrow}.");
        var names = XenoNames.Load(disc);
        if (names[12] != "Weltall 2") throw new InvalidOperationException($"Expected 'Weltall 2', got '{names[12]}'.");
        if (names[21] != "[]Regulus") throw new InvalidOperationException($"Expected '[]Regulus', got '{names[21]}'.");

        // 2. Metric menu & menu tables
        if (!MenuProgram.IsMetric(disc)) throw new InvalidOperationException("Expected PW metric menu overlay to be detected.");
        var menuProgram = MenuProgram.Load(disc);
        if (!menuProgram.MetricWeights) throw new InvalidOperationException("MenuProgram.MetricWeights should be true.");
        var menuTables = new MenuTables(disc);
        _ = menuTables.Names;

        // 3. World map encounter rate (0x300) and story mode (0)
        var wmHalf = WorldMapProgram.Load(disc);
        if (wmHalf.FootPeriod != 0x300 || wmHalf.EncounterCount != 1)
            throw new InvalidOperationException($"Expected half-encounter FootPeriod=0x300/Count=1, got 0x{wmHalf.FootPeriod:x}/{wmHalf.EncounterCount}.");
        overlay.Override(37, File.ReadAllBytes(Path.Combine(inGame, "storyfiles_cd1", "0037")));
        var wmStory = WorldMapProgram.Load(disc);
        if (wmStory.EncounterCount != 0) throw new InvalidOperationException($"Expected story mode EncounterCount=0, got {wmStory.EncounterCount}.");

        // 4. Battle overlay tables
        var battleOverlay = new BattleOverlayTables(disc);
        if (battleOverlay.FootDamageCap != 9999 || battleOverlay.GearDamageCap != 9999)
            throw new InvalidOperationException("Expected default damage caps before cap removal.");

        // 5. Sound driver + field overlay verification with PW softsub executable and Autorun/0036
        using var driver = new XenoSoundDriver(disc.Executable(), new StubAudioSandbox());
        _ = new XenoSound(disc, driver);

        // 6. FMV softsubs for Eldridge (movie 15)
        var eldridgeSubs = XenoMovieSubtitles.TryLoad(disc, 15) ?? throw new InvalidOperationException("Eldridge softsubs did not load.");
        if (eldridgeSubs.Cues.Count != 36) throw new InvalidOperationException($"Expected 36 Eldridge subtitle cues, got {eldridgeSubs.Cues.Count}.");
        var frame = new byte[320 * 240 * 3];
        eldridgeSubs.Composite(940, 320, 240, frame);
        bool anyNonZero = false;
        foreach (byte b in frame) if (b != 0) { anyNonZero = true; break; }
        if (!anyNonZero) throw new InvalidOperationException("Eldridge subtitle cue at frame 940 drew nothing.");

        // 7. Decode ALL 730 PW field archives & dialogue blocks
        int fieldsChecked = 0;
        string fieldDir = Path.Combine(inGame, "field");
        foreach (string path in Directory.EnumerateFiles(fieldDir))
        {
            string name = Path.GetFileName(path);
            if (!int.TryParse(name, out int entryIdx)) continue;
            int fieldIdx = (entryIdx - (disc.Directories[XenoDisc.FileTableDirectory] + 182)) / 2;
            if (fieldIdx < 0 || entryIdx != disc.Directories[XenoDisc.FileTableDirectory] + fieldIdx * 2 + 182) continue;
            overlay.Override(entryIdx, File.ReadAllBytes(path));
            var archive = FieldArchive.Load(disc, fieldIdx);
            if (archive.Dialogue.Length >= 4 && !XenoText.IsEmptyBlock(archive.Dialogue))
            {
                int count = XenoText.Count(archive.Dialogue);
                for (int m = 0; m < count; m++)
                {
                    int off = BinaryPrimitives.ReadUInt16LittleEndian(archive.Dialogue.AsSpan(4 + m * 2));
                    _ = XenoText.Decode(archive.Dialogue, off);
                }
            }
            fieldsChecked++;
        }

        Console.WriteLine($"PERFECT_WORKS_DISC_CHECK_PASS font_narrow={font.Narrow} names=31 metric=1 wm_half=0x{wmHalf.FootPeriod:x} wm_story_count={wmStory.EncounterCount} eldridge_cues={eldridgeSubs.Cues.Count} fields={fieldsChecked}");
    }

    private sealed class OverlaidDiscSource(IXenoDiscSource inner) : IXenoDiscSource
    {
        private readonly Dictionary<int, byte[]> _overrides = new();
        private readonly List<(int Sector, int Size)> _entries = [.. inner.Entries];
        private byte[]? _executable;

        public void Override(int index, byte[] data)
        {
            _overrides[index] = data;
            while (_entries.Count <= index) _entries.Add((0, 0));
            _entries[index] = (1, data.Length);
        }

        public void OverrideExecutable(byte[] data) => _executable = data;
        public string Identifier => inner.Identifier;
        public IReadOnlyList<(int Sector, int Size)> Entries => _entries;
        public IReadOnlyList<short> Directories => inner.Directories;
        public bool IsStream(int index) => !_overrides.ContainsKey(index) && inner.IsStream(index);
        public byte[] File(int index) => _overrides.TryGetValue(index, out var data) ? data : inner.File(index);
        public byte[] RawStream(int index) => inner.RawStream(index);
        public byte[] Executable() => _executable ?? inner.Executable();
        public void Dispose() { }
    }

    private sealed class StubAudioSandbox : Wol.Engine.Audio.IPs1AudioSandbox
    {
        public bool LoadExecutable(byte[] executable) => true;
        public void AddReturn(long address, int value) { }
        public void AddFailure(long address) { }
        public void AddSpuTransfer(long startAddr, long writeAddr, int busyFlag) { }
        public void SpuWrite(int register, int value) { }
        public int Call(long address, int[] arguments, long budget) => 0;
        public string GetLastError() => "";
        public void WriteMemory(long address, byte[] data) { }
        public byte[] ReadMemory(long address, int length) => new byte[length];
        public long ReadWord(long address) => 0;
        public byte[] Render(int frames) => [];
        public void Dispose() { }
    }
}
