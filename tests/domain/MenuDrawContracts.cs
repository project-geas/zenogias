// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Wol.Engine.Flow;
using Xeno.Disc;
using Xeno.Menu;

namespace Xeno.Tests.Domain;

/// <summary>
/// The menu drawing against the retail menu program run under unicorn (tests/validate_menu_draw_retail.py): for each
/// recorded screen the packets the C# draws for the same state (New Game, the same pad script) must equal the retail order
/// table line for line. Arguments: --menu-draw-cases=FILE --disc-image=&lt;disc1.bin&gt;.
/// </summary>
internal static class MenuDrawContracts
{
    public static void Run(string file, string image)
    {
        using var cases = JsonDocument.Parse(File.ReadAllText(file));
        var disc = XenoDisc.OpenImage(image); var program = MenuProgram.Load(disc);
        int passed = 0, lines = 0; var failures = new List<string>();
        foreach (var screen in cases.RootElement.GetProperty("screens").EnumerateArray())
        {
            string name = screen.GetProperty("name").GetString()!;
            var expected = screen.GetProperty("lines").EnumerateArray().Select(static line => line.GetString()!).ToArray();
            var drawn = Draw(name, disc, program, screen);
            if (drawn == null) { Console.WriteLine($"MENU_DRAW screen={name} not drawn by C# yet"); continue; }
            if (Environment.GetEnvironmentVariable("MENU_DRAW_DUMP") is { Length: > 0 } dump) File.WriteAllLines(Path.Combine(dump, name + ".drawn.txt"), drawn);
            int first = Enumerable.Range(0, Math.Min(drawn.Length, expected.Length)).FirstOrDefault(i => drawn[i] != expected[i], -1);
            var vram = Vram(name, disc, program, screen); int vramFailures = failures.Count;
            var (texels, unshown) = CompareTexels(screen, expected, vram.Vram, name, failures);
            if (name == "title") TitleSettings(program, expected, failures, screen, vram);
            if (first < 0 && drawn.Length == expected.Length)
            {
                passed++; lines += drawn.Length;
                Console.WriteLine($"MENU_DRAW screen={name} lines={drawn.Length} equal texels={texels} texels_shown={(failures.Count == vramFailures ? "equal" : "differ")} words_differing_in_unshown_bits={unshown}");
                continue;
            }
            if (first < 0) first = Math.Min(drawn.Length, expected.Length);
            failures.Add($"screen {name}: {drawn.Length} lines drawn, {expected.Length} retail; first difference at {first}:\n  retail {(first < expected.Length ? expected[first] : "-")}\n  drawn  {(first < drawn.Length ? drawn[first] : "-")}");
        }
        int animatedFrames = 0, animated = 0;
        foreach (var screen in cases.RootElement.GetProperty("screens").EnumerateArray())
        {
            if (!screen.TryGetProperty("frame_lines", out var frames) || frames.ValueKind != JsonValueKind.Array) continue;
            string name = screen.GetProperty("name").GetString()!; int before = failures.Count;
            int from = screen.TryGetProperty("frame_from", out var start) ? start.GetInt32() : 0, frame = from;
            foreach (var retail in frames.EnumerateArray())
            {
                var expected = retail.EnumerateArray().Select(static line => line.GetString()!).ToArray();
                var drawn = Animated(name, disc, program, screen, frame);
                if (drawn == null) { failures.Add($"screen {name}: no frame-by-frame drawing"); break; }
                int first = Enumerable.Range(0, Math.Min(drawn.Length, expected.Length)).FirstOrDefault(i => drawn[i] != expected[i], -1);
                if (first >= 0 || drawn.Length != expected.Length)
                {
                    if (first < 0) first = Math.Min(drawn.Length, expected.Length);
                    if (Environment.GetEnvironmentVariable("MENU_DRAW_DUMP") is { Length: > 0 } dumped) { File.WriteAllLines(Path.Combine(dumped, $"{name}-f{frame}.drawn.txt"), drawn); File.WriteAllLines(Path.Combine(dumped, $"{name}-f{frame}.retail.txt"), expected); }
                    failures.Add($"screen {name} frame {frame}: {drawn.Length} lines drawn, {expected.Length} retail; first difference at {first}:\n  retail {(first < expected.Length ? expected[first] : "-")}\n  drawn  {(first < drawn.Length ? drawn[first] : "-")}");
                    break;
                }
                frame++;
            }
            if (failures.Count == before) { animated++; animatedFrames += frame - from; Console.WriteLine($"MENU_DRAW_FRAMES screen={name} frames={frame - from}{(from > 0 ? $" from={from}" : "")} equal"); }
        }
        if (animated != 0) Console.WriteLine($"XENO_MENU_DRAW_FRAMES_PASS screens={animated} frames={animatedFrames}");
        int cameraScreens = 0, cameraFrames = 0;
        foreach (var screen in cases.RootElement.GetProperty("screens").EnumerateArray())
            if (screen.TryGetProperty("camera", out var camera) && camera.ValueKind == JsonValueKind.Array) { cameraFrames += GearCamera(disc, screen, camera, failures); cameraScreens++; }
        if (cameraScreens != 0) Console.WriteLine($"XENO_GEAR_SHOP_CAMERA_PASS screens={cameraScreens} frames={cameraFrames}");
        foreach (var screen in cases.RootElement.GetProperty("screens").EnumerateArray())
            if (screen.TryGetProperty("light", out var light) && light.ValueKind == JsonValueKind.Array) GearLight(disc, screen, light, failures);
        if (cases.RootElement.TryGetProperty("wearers", out var wearers)) Wearers(disc, wearers, failures);
        foreach (var failure in failures) Console.WriteLine("MENU_DRAW_FAIL " + failure);
        if (failures.Count != 0) throw new Exception($"{failures.Count} menu screens differ from the retail menu program.");
        Console.WriteLine($"XENO_MENU_DRAW_PASS screens={passed} lines={lines}");
    }

    /// <summary>
    /// The Gear's light (GearShopMenu.LightGear through scenes/field/GteLight.cs) against retail's NCS / NCT in the merchant's
    /// last frame: (1) every normal the GTE read is one of the light normals the one model builder gives the pilot's Gear
    /// (<see cref="MeshGroup.LightNormals"/>: Gouraud records' vertex normals, the others' 8002db84 face normals); (2) the engine's per-vertex light (<see cref="Wol.Engine.World.VertexLight"/>
    /// with <see cref="Xeno.Field.GteColourSteps"/>, in single floats as the shader computes it) over retail's normal and light row gives retail's
    /// colour, with the merchant's BK and LCM (<see cref="GearShopGear"/>) equal to the GTE's.
    /// </summary>
    private static void GearLight(XenoDisc disc, JsonElement screen, JsonElement light, List<string> failures)
    {
        var world = Played(disc, screen); var shop = GearMerchant(disc, world, screen); var program = MenuProgram.Load(disc, 8);
        var gear = GearShopGear.For(program, shop.Pilot!.Gear.Id) ?? throw new Exception("The merchant shows no Gear.");
        var ours = new HashSet<(int, int, int)>();
        foreach (var block in GearRigSource.Load(disc, gear.Rig).Geometry.Blocks)
            foreach (var group in block.Groups)
                for (int i = 0; i + 2 < group.LightNormals.Count; i += 3)
                    ours.Add(((int)Math.Round(group.LightNormals[i] * 4096), (int)Math.Round(-group.LightNormals[i + 1] * 4096), (int)Math.Round(group.LightNormals[i + 2] * 4096)));
        ours.Remove((0, 0, 0));
        var read = new HashSet<(int, int, int)>(); int vertices = 0, before = failures.Count;
        float back = GearShopGear.BackColour / (float)GearShopGear.ColourUnit, colour = GearShopGear.LightColour / (float)GearShopGear.ColourUnit;
        foreach (var entry in light.EnumerateArray())
        {
            int[] r = [.. entry.EnumerateArray().Select(static v => v.GetInt32())];
            var normal = (r[0], r[1], r[2]); read.Add(normal);
            if (!ours.Contains(normal)) { failures.Add($"Gear light: retail lit normal {normal} is not one of the Gear's light normals"); break; }
            if (r[6] != GearShopGear.LightColour || r[7] != GearShopGear.LightColour || r[8] != GearShopGear.LightColour || r[9] != GearShopGear.BackColour || r[10] != GearShopGear.BackColour || r[11] != GearShopGear.BackColour)
            { failures.Add($"Gear light: retail LCM {r[6]:x},{r[7]:x},{r[8]:x} BK {r[9]:x},{r[10]:x},{r[11]:x}, the merchant's {GearShopGear.LightColour:x} / {GearShopGear.BackColour:x}"); break; }
            // The shader: ir = max(0, d.n) stepped to 1/1000h, back + colour.ir stepped to 1/80h, at most FFh/80h.
            float ir = Math.Max(0f, r[3] / 4096f * (r[0] / 4096f) + r[4] / 4096f * (r[1] / 4096f) + r[5] / 4096f * (r[2] / 4096f));
            ir = MathF.Floor(ir * Xeno.Field.GteColourSteps.Normal) / Xeno.Field.GteColourSteps.Normal;
            float shade = Math.Clamp(MathF.Floor((back + colour * ir) * Xeno.Field.GteColourSteps.Shade) / Xeno.Field.GteColourSteps.Shade, 0, Xeno.Field.GteColourSteps.Limit);
            int drawn = (int)MathF.Round(shade * 128);
            if (drawn != r[12] || r[12] != r[13] || r[13] != r[14]) { failures.Add($"Gear light: normal {normal} under row ({r[3]},{r[4]},{r[5]}): retail colour {r[12]:x},{r[13]:x},{r[14]:x}, the vertex light {drawn:x}"); break; }
            vertices++;
        }
        // The faces turned away are skipped before their light (NCLIP, 8002f43c): the frame reads part of the Gear's normals.
        if (failures.Count == before) Console.WriteLine($"XENO_GEAR_SHOP_LIGHT_PASS screen={screen.GetProperty("name").GetString()} vertices={vertices} normals={read.Count} of_gear={ours.Count} equal");
    }

    /// <summary>
    /// The merchant's wearer test (801cdba0) and its changes (801ce480) as retail computed them on the New Game records for
    /// every character weapon and accessory id (tests/validate_shop_draw_retail.py): the C# wearers
    /// (<see cref="MenuShopBuyScreen.Wears"/>, the accessories) and <see cref="MenuShopBuyScreen.Changes"/> on the one roster.
    /// </summary>
    private static void Wearers(XenoDisc disc, JsonElement cases, List<string> failures)
    {
        var world = XenoNewGame.Create(disc); var text = MenuText.For(disc); int count = 0, worn = 0, gunner = 0;
        foreach (var entry in cases.EnumerateArray())
        {
            int kind = entry.GetProperty("kind").GetInt32(), id = entry.GetProperty("item").GetInt32(), item = (kind + 1) << 8 | id, mask = 0;
            // Ids past the kernel table read beyond it in retail; the merchants' stock and the records never name them.
            if (id >= (kind == 0 ? text.WeaponRecords : text.AccessoryRecords)) continue;
            for (int character = 0; character < 11; character++)
            {
                var record = world.Roster.Get(character);
                if (kind == 0 ? MenuShopBuyScreen.Wears(record, id) : Array.IndexOf(record.Accessories, id) >= 0) mask |= 1 << character;
                var expected = entry.GetProperty("changes")[character];
                var (attack, attackFalls, defence, defenceFalls) = MenuShopBuyScreen.Changes(text, record, item);
                int[] mine = [attack, attackFalls ? 1 : 0, defence, defenceFalls ? 1 : 0];
                for (int i = 0; i < 4; i++)
                    if (mine[i] != expected[i].GetInt32()) { failures.Add($"801ce480 kind {kind} id {id:x2} character {character}: {string.Join(",", mine)}, retail {string.Join(",", expected.EnumerateArray())}"); return; }
                if (character == 4 && kind == 0) gunner++;
            }
            if (mask != entry.GetProperty("mask").GetInt32()) { failures.Add($"801cdba0 kind {kind} id {id:x2}: mask {mask:x}, retail {entry.GetProperty("mask").GetInt32():x}"); return; }
            if (mask != 0) worn++;
            count++;
        }
        Console.WriteLine($"MENU_DRAW_SHOP_WEARERS cases={count} worn={worn} character4_weapon_changes={gunner} equal");
    }

    /// <summary>
    /// The campaign a screen is drawn over: New Game, then the merchant session the oracle played first (its pad inputs into
    /// the one shop state, merchant 1), whose gold must come out as retail's.
    /// </summary>
    private static XenoWorld Played(XenoDisc disc, JsonElement screen)
    {
        // A route save the oracle wrote into the save block (--save-record): the same campaign.
        if (screen.TryGetProperty("save", out var save) && save.ValueKind == JsonValueKind.String) return SaveWorld(disc, save.GetString()!);
        var world = XenoNewGame.Create(disc);
        if (!screen.TryGetProperty("shop_inputs", out var inputs) || inputs.GetArrayLength() == 0) return world;
        var shop = new ShopState(DiscMenuCatalogs.For(disc).Merchants); var receipt = new PresentationReceipt(-1, 0, 1);
        if (!shop.Request(world, receipt, 1)) throw new Exception("Merchant 1 did not open.");
        foreach (var input in inputs.EnumerateArray()) shop.Press(input.GetInt32(), world.PartyFrameMask);
        if (world.Gold != screen.GetProperty("gold").GetUInt32()) throw new Exception($"The played merchant session left {world.Gold} gold, retail {screen.GetProperty("gold").GetUInt32()}.");
        return world;
    }

    /// <summary>The merchant oracle's session (tests/validate_shop_draw_retail.py, merchant 1): its pad codes (8 is no press)
    /// through the one merchant state.</summary>
    private static ShopState Merchant(XenoDisc disc, XenoWorld world, JsonElement screen)
    {
        var shop = new ShopState(DiscMenuCatalogs.For(disc).Merchants);
        int number = screen.TryGetProperty("merchant", out var m) ? m.GetInt32() : 1;
        if (!shop.Request(world, new PresentationReceipt(-1, 0, 1), number)) throw new Exception($"Merchant {number} did not open.");
        foreach (var code in screen.GetProperty("script").EnumerateArray().Select(static c => c.GetInt32())) if (code != 8) shop.Press(code, world.PartyFrameMask);
        return shop;
    }

    /// <summary>The Gear merchant oracle's session (tests/validate_gear_shop_draw_retail.py): its pad codes through the one
    /// Gear merchant state's first-screen moves.</summary>
    /// <summary>
    /// The Gear merchant's camera on the pilot's Gear (<see cref="GearShopCamera"/>) against the oracle's per-frame record
    /// (moving bits, distance, height, the root's heading): the set-up's values until 801cfc60 / 801cff18, each turn with the
    /// Gear and options of the one merchant state (checked against the ones retail read), one step a frame from the turn's.
    /// </summary>
    private static int GearCamera(XenoDisc disc, JsonElement screen, JsonElement camera, List<string> failures)
    {
        string name = screen.GetProperty("name").GetString()!;
        var world = Played(disc, screen); var shop = GearMerchant(disc, world, screen); var program = MenuProgram.Load(disc, 8);
        int gear = shop.Pilot!.Gear.Id;
        var turns = screen.GetProperty("camera_turns").EnumerateArray().ToDictionary(static t => t.GetProperty("frame").GetInt32());
        var view = new GearShopCamera(); int frame = 0, before = failures.Count;
        foreach (var retail in camera.EnumerateArray())
        {
            if (turns.TryGetValue(frame, out var turn))
            {
                if (turn.GetProperty("gear").GetInt32() != gear || turn.GetProperty("main").GetInt32() != shop.Selection || turn.GetProperty("option").GetInt32() != shop.Option)
                { failures.Add($"camera {name} frame {frame}: retail turns for Gear {turn.GetProperty("gear").GetInt32()} option {turn.GetProperty("main").GetInt32()}/{turn.GetProperty("option").GetInt32()}, the merchant state has Gear {gear} option {shop.Selection}/{shop.Option}"); break; }
                if (turn.GetProperty("kind").GetString() == "turn") view.Turn(program, gear, shop.Selection, shop.Option); else view.Back();
            }
            view.Step();
            int[] r = [.. retail.EnumerateArray().Select(static v => v.GetInt32())];
            if (r[0] != view.Moving || r[1] != view.Distance || r[2] != view.Height || r[3] != view.Heading)
            { failures.Add($"camera {name} frame {frame}: retail moving={r[0]} distance={r[1]} height={r[2]} heading={r[3]}, drawn moving={view.Moving} distance={view.Distance} height={view.Height} heading={view.Heading}"); break; }
            frame++;
        }
        if (failures.Count == before) Console.WriteLine($"GEAR_SHOP_CAMERA screen={name} frames={frame} equal turns={turns.Count} final=({view.Distance},{view.Height},{view.Heading})");
        // The shadow quad (801dcf5c, GearShadow) from each drawn Gear's recorded inputs: its four points as retail wrote
        // them, and the drawing's camera as the merchant's view (801cbda0) of that frame's distance and height.
        if (screen.TryGetProperty("shadows", out var shadows) && shadows.ValueKind == JsonValueKind.Array)
        {
            var arctangent = Xeno.Battling.BattlingArctangent.FromExecutable(disc.Executable()); var frames = camera.EnumerateArray().ToArray(); int quads = 0, start = failures.Count;
            static Xeno.Battling.BattlingMatrix B(JsonElement m) { var v = m.EnumerateArray().Select(static x => x.GetInt32()).ToArray(); return new() { M00 = (short)v[0], M01 = (short)v[1], M02 = (short)v[2], M10 = (short)v[3], M11 = (short)v[4], M12 = (short)v[5], M20 = (short)v[6], M21 = (short)v[7], M22 = (short)v[8], Tx = v[9], Ty = v[10], Tz = v[11] }; }
            foreach (var shadow in shadows.EnumerateArray())
            {
                int at = shadow.GetProperty("frame").GetInt32(); var c = shadow.GetProperty("controller").EnumerateArray().Select(static x => x.GetInt32()).ToArray();
                var cam = B(shadow.GetProperty("camera")); var camMatrix = new Xeno.Field.GteMatrix(cam.M00, cam.M01, cam.M02, cam.M10, cam.M11, cam.M12, cam.M20, cam.M21, cam.M22, cam.Tx, cam.Ty, cam.Tz);
                if (at < frames.Length)
                {
                    var r = frames[at].EnumerateArray().Select(static x => x.GetInt32()).ToArray();
                    var mine = Xeno.Field.PsxGte.RotMatrix(0, 0x400, 0) with { TX = 0, TY = r[2], TZ = r[1] };
                    if (mine != camMatrix) { failures.Add($"shadow {name} frame {at}: the drawing's camera {camMatrix} is not the merchant's view {mine}"); break; }
                }
                var packet = Xeno.Menu.GearShadow.Packet(B(shadow.GetProperty("root")), B(shadow.GetProperty("record1")), shadow.GetProperty("root_y").GetInt32(), c[2], c[3], c[4], c[5], camMatrix, arctangent, 512);
                var points = shadow.GetProperty("points").EnumerateArray().Select(static x => x.GetUInt32()).ToArray();
                uint[] drawn = [packet.Words[1], packet.Words[3], packet.Words[5], packet.Words[7]];
                if (!drawn.SequenceEqual(points)) { failures.Add($"shadow {name} frame {at}: points {string.Join(",", drawn.Select(static p => p.ToString("x8")))}, retail {string.Join(",", points.Select(static p => p.ToString("x8")))}"); break; }
                quads++;
            }
            if (failures.Count == start) Console.WriteLine($"GEAR_SHOP_SHADOW screen={name} quads={quads} equal");
        }
        return frame;
    }

    private static GearShopState GearMerchant(XenoDisc disc, XenoWorld world, JsonElement screen)
    {
        var catalogs = DiscMenuCatalogs.For(disc); var shop = new GearShopState(catalogs.GearEquipment, catalogs.GearMerchants);
        int number = screen.TryGetProperty("merchant", out var m) ? m.GetInt32() : 1;
        if (!shop.Request(world, new PresentationReceipt(-1, 0, 1), number)) throw new Exception($"Gear merchant {number} did not open.");
        foreach (var code in screen.GetProperty("script").EnumerateArray().Select(static c => c.GetInt32()))
        {
            if (code == 8) continue;
            if (shop.Sale != null) { if (!shop.SalePress(code)) throw new Exception($"The Gear merchant's sale does not model pad code {code} here."); continue; }
            if (shop.Refuelling) { shop.QuestionPress(code); continue; }
            if (shop.List != null) { if (!shop.ListPress(code)) throw new Exception($"The Gear merchant's list does not model pad code {code} here."); continue; }
            if (code == 4 && !shop.Options) { if (!shop.OpenOptions(MenuGearShopScreen.OptionCount(MenuProgram.Load(disc, 8), shop.Selection))) throw new Exception("The Gear merchant's options did not open."); continue; }
            if (code == 4) { if (!(shop.Selection == 1 ? shop.OpenSale() : shop.Selection == 3 && shop.Option == 3 ? shop.OpenFuel() : shop.OpenList())) throw new Exception("The Gear merchant's option did not open."); continue; }
            if (!shop.Move(code)) throw new Exception($"The Gear merchant does not model pad code {code} here.");
        }
        return shop;
    }

    /// <summary>The decorations of the Gear merchant oracle's session: started by the option's Confirm (801cfc60), then the
    /// recorded frames of 801cf33c run with the values 8001bd40 returned to them in retail (the oracle's "decoration_random").</summary>
    private static MenuGearShopDecorations GearDecorations(MenuProgram program, GearShopState shop, JsonElement screen)
    {
        var decorations = new MenuGearShopDecorations(); decorations.Start();
        var values = screen.GetProperty("decoration_random").EnumerateArray().Select(static v => v.GetInt32()).ToArray(); int next = 0;
        int frames = screen.GetProperty("decoration_frames").GetInt32();
        for (int frame = 0; frame < frames; frame++)
            decorations.Tick(program, shop.Selection * 4 + shop.Option, (lo, hi) => next < values.Length ? values[next++] : throw new Exception("The decorations drew more random values than retail."));
        if (next != values.Length) throw new Exception($"The decorations drew {next} random values, retail {values.Length}.");
        return decorations;
    }

    private static int Step(PartyOrganizationState state, int rows) { state.Move(rows); return 0; }

    /// <summary>A route save (earned by play) as a campaign whose save record is New Game's image under its typed fields.</summary>
    internal static XenoWorld SaveWorld(XenoDisc disc, string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var world = XenoWorld.ReadSave(document.RootElement); world.RecordCarried ??= XenoNewGame.Create(disc).RecordCarried;
        return world;
    }

    /// <summary>--save-record=SAVE.json:OUT: the save block of <see cref="SaveWorld"/> (<see cref="XenoSaveRecord.Write"/>).</summary>
    public static void SaveRecord(string argument, string image)
    {
        int split = argument.LastIndexOf(':'); var disc = XenoDisc.OpenImage(image);
        var record = XenoSaveRecord.Write(SaveWorld(disc, argument[..split]));
        File.WriteAllBytes(argument[(split + 1)..], record);
        Console.WriteLine($"MENU_SAVE_RECORD bytes={record.Length} out={argument[(split + 1)..]}");
        // An export, not a contract run: nothing else runs.
        Environment.Exit(0);
    }

    /// <summary>The menu parameter byte 80059171 the oracle set (nonzero: a save point).</summary>
    private static int RequestMode(JsonElement screen) => screen.TryGetProperty("request_mode", out var mode) ? mode.GetInt32() : 0;

    /// <summary>
    /// The File entry over the oracle's cards (port 1 formatted, port 2 empty), the oracle's pad codes replayed through the
    /// port's states: the main menu (at a save point its cursor starts on File), File's options (<see cref="FileScreenState"/>)
    /// and, once Save is chosen, the block choice and its question (<see cref="FileSaveChoice"/>). A Yes writes the campaign
    /// through the one card codec (<see cref="XenoMemoryCard.Save"/>) into the first free name (801cb9e8); the file must equal
    /// the one retail wrote, byte for byte. "Finished" closes on a press and ends the entry; a later Confirm opens File again
    /// over the written card. The highlight and icon steps are retail's calls of 801d01d0 up to the drawn frame.
    /// </summary>
    private static MenuFileView FileView(XenoDisc disc, XenoWorld world, JsonElement screen, bool print = false, int upTo = int.MaxValue)
    {
        // Each code is one frame's pad; an idle frame (8) is a shown frame for the save's message window (FileSaveChoice.Frame).
        var codes = screen.GetProperty("script").EnumerateArray().Select(static c => c.GetInt32()).Take(upTo).ToArray();
        var cards = screen.TryGetProperty("card", out var card) ? card.EnumerateObject().ToDictionary(static f => f.Name, static f => Convert.FromHexString(f.Value.GetString()!)) : [];
        int ticks = screen.TryGetProperty("card_calls", out var calls) ? calls.GetInt32() : 1;
        var menu = new MainMenuState(); menu.Open(world, RequestMode(screen));
        if (!codes.Any(static c => c != 8)) throw new Exception("The File script has no input.");
        var files = new List<byte[]>(); FileScreenState? options = null; FileSaveChoice? save = null; (int, byte[])? written = null;
        foreach (int code in codes)
        {
            if (code == 8) { save?.Frame(); continue; }
            if (options == null)
            {
                if (code is 1 or 3) { menu.Press(code == 1 ? MainMenuInput.Down : MainMenuInput.Up); continue; }
                if (code != 4 || menu.Cursor != (int)MainMenuEntry.File) throw new Exception($"Pad code {code} at the top level (cursor {menu.Cursor}) does not open File.");
                options = new FileScreenState(); if (!options.Open(menu)) throw new Exception("File did not open.");
                continue;
            }
            if (save == null)
            {
                if (options.IsOpen)
                {
                    if (options.Press(code) == FileScreenResult.Chosen)
                    {
                        if (options.Option != FileOption.Save) throw new Exception($"File / {options.Option} is not replayed.");
                        save = MenuFileView.SaveChoice(files.Count); if (!save.Open()) throw new Exception("The block choice found no card.");
                    }
                    continue;
                }
                throw new Exception("File closed before the script ended.");
            }
            var result = save.Press(code);
            if (result == FileSaveResult.Write)
            {
                int slot = save.ChosenFile == FileSaveChoice.Free ? files.Count : save.ChosenFile;
                int[] party = [.. menu.Party.ToArray().Select(static p => p < 0 ? 0xff : p)];
                var file = XenoMemoryCard.Save(disc, world, party, slot, 1, out _);
                string name = XenoMemoryCard.FileName(slot)[5..];
                if (!cards.TryGetValue(name, out var retail)) throw new Exception($"Retail wrote no {name}.");
                int differs = Enumerable.Range(0, XenoMemoryCard.FileSize).FirstOrDefault(i => file[i] != retail[i], -1);
                if (differs >= 0) throw new Exception($"The port's card file differs from retail's at +{differs:x}: {file[differs]:x2}, retail {retail[differs]:x2}.");
                written = (slot, file);
                if (Environment.GetEnvironmentVariable("MENU_DRAW_DUMP") is { Length: > 0 } dumpTo) { File.WriteAllBytes(Path.Combine(dumpTo, "port-" + name), file); File.WriteAllBytes(Path.Combine(dumpTo, "retail-" + name), retail); }
                if (print) Console.WriteLine($"MENU_DRAW_FILE_SAVE screen={screen.GetProperty("name").GetString()} file={name} bytes={file.Length} equal_to_retail");
                // The write's frames follow as idle frames (FileSaveChoice.Frame) until "Finished".
            }
            // "Finished" closed or the choice cancelled: the entry ends (back at the top level). The cards' map is the scan's
            // at File's start (801d9c84): the written file shows from the next File.
            if (save.Stage == FileSaveStage.Done)
            {
                if (written is var (at, bytes)) { if (at == files.Count) files.Add(bytes); else files[at] = bytes; written = null; }
                save = null; options = null;
            }
        }
        if (options == null) throw new Exception("The File script ends outside File.");
        if (save == null && options.IsOpen == false) throw new Exception("File's options are not shown at the script's end.");
        return MenuFileView.Of(menu, options, [.. files], ticks, save);
    }

    private static MenuItemsView ItemsView(XenoDisc disc, MenuProgram program, XenoWorld world, MainMenuState state, JsonElement screen)
    {
        state.Press(MainMenuInput.Down); state.Press(MainMenuInput.Down); state.Press(MainMenuInput.Down);
        var items = new ItemsScreenState(DiscMenuCatalogs.For(disc).MainMenu.Items);
        if (!items.Open(state)) throw new Exception("Items did not open.");
        // The script's presses after the Confirm that opened the entry, each one frame of the list (an entry closed and opened
        // again: after the Confirm that reopened it).
        var codes = screen.GetProperty("script").EnumerateArray().Select(static c => c.GetInt32()).ToArray();
        int closedAt = Array.IndexOf(codes, 5), from = Array.IndexOf(codes, 4, Math.Max(0, closedAt)) + 1;
        foreach (var code in codes[from..]) if (code != 8) items.Frame(code);
        return MenuItemsScreen.View(disc, program, items, state.Cursor, screen.GetProperty("list_cursor_calls").GetInt32(), 0);
    }

    /// <summary>The oracle's script: Up three times (Exit -> File -> Gear -> Abilities), Confirm: the first listed member's
    /// list, the list cursor's ticks retail's calls of 801db0a8 up to the recorded frame.</summary>
    private static MenuAbilitiesView AbilitiesView(XenoDisc disc, MenuProgram program, XenoWorld world, MainMenuState state, JsonElement screen)
    {
        state.Press(MainMenuInput.Up); state.Press(MainMenuInput.Up); state.Press(MainMenuInput.Up);
        var abilities = new AbilitiesScreenState(DiscMenuCatalogs.For(disc).MainMenu.Abilities!);
        if (!abilities.Open(state, state.Member)) throw new Exception("Abilities did not open.");
        bool open = false;
        foreach (var code in screen.GetProperty("script").EnumerateArray().Select(static c => c.GetInt32()))
        {
            if (open && code != 8) abilities.Frame(code);
            open |= code == 4;
        }
        int listed = 0; foreach (int member in state.Party) if (member >= 0) listed++;
        return MenuAbilitiesScreen.View(disc, program, abilities, state.Cursor, listed, screen.GetProperty("list_cursor_calls").GetInt32());
    }

    /// <summary>The oracle's Equip script: Down twice (Exit -> Status -> Equip), Confirm: Equip on the first listed member;
    /// then each press after that Confirm is one frame of the screen, each change shown on the frames after it.</summary>
    private static EquipScreenState EquipPlayed(XenoDisc disc, MainMenuState state, JsonElement screen)
    {
        state.Press(MainMenuInput.Down); state.Press(MainMenuInput.Down);
        var equip = new EquipScreenState(DiscMenuCatalogs.For(disc).MainMenu.Equipment);
        if (!equip.Open(state, state.Member)) throw new Exception("Equip did not open.");
        while (equip.Settling) equip.Frame(EquipScreenState.NoInput);
        bool open = false;
        foreach (var code in screen.GetProperty("script").EnumerateArray().Select(static c => c.GetInt32()))
        {
            if (open && code != 8) { if (!equip.Frame(code)) throw new Exception("Equip closed before the script ended."); while (equip.Settling) equip.Frame(EquipScreenState.NoInput); }
            open |= code == 4;
        }
        return equip;
    }

    /// <summary>The oracle's Gear script: Up twice (Exit -> File -> Gear), Confirm: the first member with a Gear; then each press
    /// after that Confirm into the one Gear screen state.</summary>
    private static GearScreenState GearPlayed(XenoDisc disc, MainMenuState state, JsonElement screen)
    {
        state.Press(MainMenuInput.Up); state.Press(MainMenuInput.Up);
        var gear = new GearScreenState(DiscMenuCatalogs.For(disc).MainMenu.Gear!);
        if (!gear.Open(state)) throw new Exception("Gear did not open.");
        bool open = false;
        foreach (var code in screen.GetProperty("script").EnumerateArray().Select(static c => c.GetInt32()))
        {
            if (open && code != 8) gear.Press(code);
            open |= code == 4;
        }
        return gear;
    }

    /// <summary>
    /// Frame <paramref name="frame"/> of a Gear merchant session as the program shows it: its opening (the pad is read, not
    /// acted on), then the loop, where the code read in a frame acts on the next (a Confirm on an entry: the options' unfold,
    /// whose frames read the pad without acting on it).
    /// </summary>
    private static void GearFrame(XenoDisc disc, XenoWorld world, JsonElement screen, int frame, MenuOrderTable table)
    {
        var program = MenuProgram.Load(disc, 8); var font = XenoFont.Load(disc); var catalogs = DiscMenuCatalogs.For(disc);
        var shop = new GearShopState(catalogs.GearEquipment, catalogs.GearMerchants);
        if (!shop.Request(world, new PresentationReceipt(-1, 0, 1), screen.TryGetProperty("merchant", out var m) ? m.GetInt32() : 1)) throw new Exception("The Gear merchant did not open.");
        var codes = screen.GetProperty("script").EnumerateArray().Select(static c => c.GetInt32()).ToArray();
        int opening = MenuGearShopScreen.UnfoldSteps * 2 + 1, unfolding = -1, unfoldFrom = 0;
        // A sub-screen's list (801d5a60 -> 801cfc60, 801d498c): the decorations tick once a frame (801cf33c) from 801cfc60 with
        // retail's random values in order; the oracle records the entry through 801d498c's frame (FRAMES_TO).
        var values = screen.TryGetProperty("decoration_random", out var random) ? random.EnumerateArray().Select(static v => v.GetInt32()).ToArray() : [];
        int next = 0; MenuGearShopDecorations? decorations = null; int listFrom = -1, entry = 0, leaveFrom = -1;
        // The camera (801cba2c each frame; 801cfc60 turns it, 801cff18 turns it back) and the marks' flag [33ch]+53h.
        var camera = new GearShopCamera(); bool marks = true, listed = true; int pilots = shop.Listed().Count(), paidFrom = -1; uint paidGold = 0;
        int Random(int lo, int hi) => next < values.Length ? values[next++] : throw new Exception("The decorations drew more random values than retail.");
        for (int k = 0; k <= frame; k++)
        {
            if (decorations != null && k >= listFrom) decorations.Tick(program, entry, Random);
            if (k == listFrom) camera.Turn(program, shop.Pilot!.Gear.Id, shop.Selection, shop.Option);
            if (k == leaveFrom) camera.Back();
            if (k + 1 == leaveFrom && paidFrom >= 0) decorations!.Close();
            camera.Step();
            if (k == frame)
            {
                if (k < opening) MenuGearShopScreen.Opening(program, font, MenuGearShopScreen.View(shop), k, table);
                else if (unfolding >= 0) MenuGearShopScreen.OptionsOpening(program, font, MenuGearShopScreen.View(shop), shop.OptionCount, k - unfoldFrom, table);
                else if (decorations != null && shop.List != null) MenuGearShopListScreen.Entering(program, font, MenuGearShopScreen.View(shop), decorations, () => MenuGearShopListScreen.View(disc, program, shop, decorations, MenuGearShopListScreen.Ticks(program, entry, k - listFrom)), k - listFrom, table, entry);
                else if (decorations != null && shop.Sale != null && shop.Question is { } sold) MenuGearShopListScreen.Question(program, font, shop.Selection, sold, decorations, table);
                else if (decorations != null && shop.Sale != null) MenuGearShopListScreen.Entering(program, MenuGearShopScreen.View(shop), decorations, portraits => MenuGearShopListScreen.Sale(program, shop, decorations, MenuGearShopListScreen.Ticks(program, entry, k - listFrom), disc, table, portraits), k - listFrom, table, entry);
                else if (decorations != null && shop.Refuelling && shop.Question is { } fuel) MenuGearShopListScreen.FuelEntering(program, font, MenuGearShopScreen.View(shop), decorations, fuel, world.Gold, k - listFrom, table, entry);
                else if (decorations != null && paidFrom >= 0 && k < leaveFrom) MenuGearShopListScreen.Paid(program, shop.Selection, decorations, paidGold, table);
                else if (decorations != null && leaveFrom >= 0) MenuGearShopListScreen.Leaving(program, font, MenuGearShopScreen.View(shop), decorations, k - leaveFrom, marks && pilots >= 2, table, listed);
                else MenuGearShopScreen.Main(program, font, MenuGearShopScreen.View(shop), table);
                return;
            }
            if (k < opening - 1) continue;
            if (unfolding >= 0) { if (k - unfoldFrom >= MenuGearShopScreen.OptionFrames(shop.OptionCount)) unfolding = -1; else continue; }
            // The sub-screen's entry and leaving frames read no pad.
            if ((shop.List != null || shop.Sale != null) && k + 1 - listFrom <= MenuGearShopListScreen.EntryFrames(program, entry) + MenuGearShopListScreen.PortraitFrames) continue;
            if (shop.Refuelling && k + 1 - listFrom <= MenuGearShopListScreen.EntryFrames(program, entry) + MenuWindows.OpeningCalls(MenuGearShopListScreen.QuestionWindow) + 2) continue;
            if (leaveFrom >= 0 && k - leaveFrom >= MenuGearShopListScreen.LeavingFrames && camera.Moving == 0) marks = true;
            if (leaveFrom >= 0 && k + 1 - leaveFrom <= MenuGearShopListScreen.LeavingFrames) continue;
            if (paidFrom >= 0 && k + 1 < leaveFrom) continue;
            int code = k < codes.Length ? codes[k] : 8; if (code == 8) continue;
            if (shop.List != null || shop.Sale != null || shop.Refuelling)
            {
                bool wasList = shop.List != null, paying = shop.Refuelling && code == 4 && shop.Question is { Yes: true, Cursor: true };
                if (paying) paidGold = world.Gold;
                if (shop.Sale != null) shop.SalePress(code); else if (shop.List != null) shop.ListPress(code); else shop.QuestionPress(code);
                // A Cancel leaving the list (801d498c returns to 801d5b78): 801cff18 retracts the decorations before the next frame.
                // Fuel's Yes: the paid frames first (801d5398), then the return; the decorations retract with it.
                if (shop.List == null && shop.Sale == null && !shop.Refuelling && paying) { paidFrom = k + 1; leaveFrom = k + 1 + MenuGearShopListScreen.PaidFrames; listed = true; }
                else if (shop.List == null && shop.Sale == null && !shop.Refuelling) { decorations!.Close(); leaveFrom = k + 1; listed = wasList; }
                continue;
            }
            if (code == 4 && !shop.Options) { shop.OpenOptions(MenuGearShopScreen.OptionCount(program, shop.Selection)); unfolding = 0; unfoldFrom = k + 1; continue; }
            if (code == 4 && shop.Options)
            {
                entry = shop.Selection * 4 + shop.Option;
                bool opened = shop.Selection == 1 ? shop.OpenSale() : shop.Selection == 3 && shop.Option == 3 ? shop.OpenFuel() : shop.OpenList();
                if (!opened) throw new Exception("The Gear merchant's sub-screen did not open.");
                decorations = new MenuGearShopDecorations(); decorations.Start(); listFrom = k + 1; marks = false; continue;
            }
            shop.Move(code);
        }
    }

    /// <summary>Frame <paramref name="frame"/> of a merchant session: its opening, then the loop (the pad read in a frame acts on
    /// the next); Confirm on Sell: the categories' unfold.</summary>
    private static void ShopFrame(XenoDisc disc, XenoWorld world, JsonElement screen, int frame, MenuOrderTable table)
    {
        var program = MenuProgram.Load(disc, 7); var font = XenoFont.Load(disc);
        var shop = new ShopState(DiscMenuCatalogs.For(disc).Merchants);
        if (!shop.Request(world, new PresentationReceipt(-1, 0, 1), 1)) throw new Exception("Merchant 1 did not open.");
        var codes = screen.GetProperty("script").EnumerateArray().Select(static c => c.GetInt32()).ToArray();
        int opening = MenuShopScreen.UnfoldSteps * 2 + 1, unfoldFrom = -1, buyFrom = -1, sellFrom = -1, leftAt = -1;
        MenuShopBuyView? leftBuy = null; bool undimmed = false;
        for (int k = 0; k <= frame; k++)
        {
            if (k == frame)
            {
                if (k < opening) MenuShopScreen.Opening(program, font, shop.Selection, k, table);
                else if (k == leftAt && leftBuy != null) MenuShopBuyScreen.Draw(program, leftBuy, table, label: false);
                else if (k == leftAt) MenuShopScreen.SellCategories(program, font, shop.Category, table, item: false);
                else if (shop.Page == ShopPage.Categories) MenuShopScreen.CategoriesOpening(program, font, shop.Category, unfoldFrom < 0 ? int.MaxValue : k - unfoldFrom, table);
                else if (shop.Page == ShopPage.Main) MenuShopScreen.Main(program, font, shop.Selection, table, undimmed);
                else if (shop.Page == ShopPage.Buy) MenuShopBuyScreen.Entering(program, MenuShopBuyScreen.View(disc, program, shop, Math.Max(0, k - buyFrom - MenuShopBuyScreen.EntryFrames + 1)), k - buyFrom, table);
                else if (shop.Page == ShopPage.Sell) MenuShopSellScreen.Entering(program, MenuShopSellScreen.View(disc, shop, Math.Max(0, k - sellFrom - MenuShopBuyScreen.EntryFrames + 1)), k - sellFrom, table);
                else throw new Exception($"The merchant's page {shop.Page} has no frame-by-frame drawing.");
                return;
            }
            if (k < opening - 1) continue;
            if (unfoldFrom >= 0) { if (k - unfoldFrom >= MenuArcs.OptionFrames(MenuShopScreen.Categories)) unfoldFrom = -1; else continue; }
            int code = k < codes.Length ? codes[k] : 8; if (code == 8) continue;
            var before = shop.Page; int selected = shop.Selection;
            var listed = before == ShopPage.Buy ? MenuShopBuyScreen.View(disc, program, shop, Math.Max(0, k - buyFrom - MenuShopBuyScreen.EntryFrames + 1)) : null;
            shop.Press(code, world.PartyFrameMask);
            // A Cancel leaving Buy's list or Sell's: the next frame is the leaving frame.
            if ((before == ShopPage.Buy && shop.Page == ShopPage.Main) || (before == ShopPage.Sell && shop.Page == ShopPage.Categories)) { leftAt = k + 1; leftBuy = listed; }
            // Back on the first screen the arc stays undimmed in place until the cursor moves.
            if (shop.Page == ShopPage.Main) undimmed = before != ShopPage.Main || (undimmed && shop.Selection == selected);
            if (before == ShopPage.Main && shop.Page == ShopPage.Categories) unfoldFrom = k + 1;
            if (before == ShopPage.Main && shop.Page == ShopPage.Buy) buyFrom = k + 1;
            if (before == ShopPage.Categories && shop.Page == ShopPage.Sell) sellFrom = k + 1;
        }
    }

    /// <summary>Frame <paramref name="frame"/> of an animated screen (the oracle's recording from the program's start).</summary>
    private static string[]? Animated(string name, XenoDisc disc, MenuProgram program, JsonElement screen, int frame)
    {
        var world = Played(disc, screen); var table = new MenuOrderTable();
        var state = new MainMenuState(); state.Open(world,RequestMode(screen));
        switch (name)
        {
            case "main" or "main-party": MenuMainScreen.Opening(program, MenuViews.Main(world, state.Party, state.Cursor, 0), frame, table); break;
            case "status" or "gear" or "equip" or "items" or "abilities" or "status-close" or "gearpage-close" or "equip-close" or "items-close" or "abilities-close" or "status-again" or "items-again": MainFrame(disc, program, world, state, screen, frame, table); break;
            case "file" or "file-close": FileFrame(disc, program, world, state, screen, frame, table); break;
            // Equip / Abilities opened on Status's options: Status's entry and loop (its option cursor moved), the option's
            // opening frame, then the option's loop (the static drawing, its list cursor counted back from the recorded frame).
            case "status-equip" or "status-abilities":
            {
                var codes = screen.GetProperty("script").EnumerateArray().Select(static c => c.GetInt32()).ToArray();
                int first = Array.IndexOf(codes, 4), second = Array.IndexOf(codes, 4, first + 1);
                if (frame > second + 1)
                {
                    int last = screen.GetProperty("frames").GetInt32() - 1, calls = screen.GetProperty("list_cursor_calls").GetInt32();
                    return Draw(name, disc, program, screen, calls - (last - frame));
                }
                if (frame <= second) { MainFrame(disc, program, world, state, screen, frame, table); break; }
                var status = new StatusScreenState(DiscMenuCatalogs.For(disc).MainMenu.Equipment);
                for (int k = 0; k < first; k++) if (codes[k] is 1 or 3) state.Press(codes[k] == 1 ? MainMenuInput.Down : MainMenuInput.Up);
                if (!status.Open(state)) throw new Exception("Status did not open.");
                for (int k = first + 1; k < second; k++) status.Press(codes[k]);
                int listed = 0; foreach (int member in state.Party) if (member >= 0) listed++;
                MenuStatusScreen.OptionOpening(program, MenuStatusScreen.View(disc, status, state.Cursor, listed, 0), name == "status-abilities", 1, table); break;
            }
            // File / Save's question opening over its block choice (the oracle's frames from frame_from): the File loop's
            // state as the pad left it by the frame (the press read in frame k acts on frame k + 1), 801d01d0's calls counted
            // back from the recorded frame's.
            case "file-ask" or "file-finished":
            {
                int last = screen.GetProperty("frames").GetInt32() - 1, calls = screen.GetProperty("card_calls").GetInt32();
                MenuFileScreen.Draw(program, FileView(disc, world, screen, upTo: frame) with { Ticks = calls - (last - frame) }, table, XenoFont.Load(disc)); break;
            }
            case "shop-main" or "shop-sell-categories" or "shop-buy" or "shop-buy-close" or "shop-sell-close": ShopFrame(disc, world, screen, frame, table); break;
            case "gear-main" or "gear-buy" or "gear-tune" or "gear-buy-parts-back" or "gear-sell-back" or "gear-fuel-yes": GearFrame(disc, world, screen, frame, table); break;
            default: return null;
        }
        return table.Drawn().SelectMany(static packet => packet.Lines()).ToArray();
    }

    private static bool StepTopLevel(MenuProgram program, XenoWorld world, MainMenuState state, JsonElement screen, int frame, MenuOrderTable table, out int[] codes, out int entered, out MainMenuView main)
    {
        codes = ContractHelpers.Ints(screen, "script");
        int opening = MenuMainScreen.OpeningFrames(MenuViews.Main(world, state.Party, state.Cursor, 0));
        entered = -1;
        if (frame < opening) { MenuMainScreen.Opening(program, MenuViews.Main(world, state.Party, state.Cursor, 0), frame, table); main = default!; return false; }
        for (int k = opening; k < frame && entered < 0; k++)
            switch (codes[k])
            {
                case 1: state.Press(MainMenuInput.Down); break;
                case 3: state.Press(MainMenuInput.Up); break;
                case 4: entered = k + 1; break;
            }
        main = MenuViews.Main(world, state.Party, state.Cursor, 0);
        if (entered < 0) { MenuMainScreen.Draw(program, main, table); return false; }
        return true;
    }

    /// <summary>
    /// A main-menu session frame by frame as the oracle plays it: the opening (presses lost), the top level's moves (the pad
    /// read in frame k acts on frame k + 1), then the entry Confirm opens, frame by frame from its first frame.
    /// </summary>
    private static void MainFrame(XenoDisc disc, MenuProgram program, XenoWorld world, MainMenuState state, JsonElement screen, int frame, MenuOrderTable table)
    {
        if (!StepTopLevel(program, world, state, screen, frame, table, out var codes, out int entered, out var main)) return;
        // A Cancel after the entry's Confirm closes it (the scripts press nothing else there).
        int closed = -1;
        for (int k = entered; k < frame && closed < 0; k++) if (codes[k] == 5) closed = k + 1;
        // A Confirm after the close opens the entry again (the cursor kept): its opening from the matrix the close left
        // (801d1d40 stepped it every frame since 801d1eb0).
        MenuScreenMatrix? start = null;
        for (int k = closed; closed >= 0 && k < frame; k++)
            if (codes[k] == 4) { start = MenuEntry.AfterClose(k + 1 - closed); entered = k + 1; closed = -1; break; }
        int listed = 0; foreach (int member in state.Party) if (member >= 0) listed++;
        void Top(MenuOrderTable t) => MenuMainScreen.Draw(program, main, t, undimmed: true);
        int c = frame - closed;
        switch ((MainMenuEntry)state.Cursor)
        {
            case MainMenuEntry.Status:
            {
                var status = new StatusScreenState(DiscMenuCatalogs.For(disc).MainMenu.Equipment);
                if (!status.Open(state)) throw new Exception("Status did not open.");
                // Status's loop moves its option cursor: the press read in frame k shows from frame k + 2 (the oracle's frames:
                // the options are linked as the frame before left them).
                for (int k = entered; closed < 0 && k < frame - 1; k++) if (codes[k] is 1 or 3) status.Press(codes[k]);
                var view = MenuStatusScreen.View(disc, status, state.Cursor, listed, 0);
                if (closed >= 0) MenuStatusScreen.Closing(program, main, view, c, table, Top); else MenuStatusScreen.Entering(program, main, view, frame - entered, table, start); break;
            }
            case MainMenuEntry.Gear:
            {
                var gear = new GearScreenState(DiscMenuCatalogs.For(disc).MainMenu.Gear!);
                if (!gear.Open(state)) throw new Exception("Gear did not open.");
                var view = MenuGearScreen.View(disc, program, gear, state, 0);
                if (closed >= 0) MenuGearScreen.Closing(program, main, view, c, table, Top); else MenuGearScreen.Entering(program, main, view, frame - entered, table, start); break;
            }
            case MainMenuEntry.Equip:
            {
                var equip = new EquipScreenState(DiscMenuCatalogs.For(disc).MainMenu.Equipment);
                if (!equip.Open(state, state.Member)) throw new Exception("Equip did not open.");
                while (equip.Settling) equip.Frame(EquipScreenState.NoInput);
                var view = MenuEquipScreen.View(disc, program, equip, state.Cursor, listed);
                if (closed >= 0) MenuEquipScreen.Closing(program, main, view, c, table, Top); else MenuEquipScreen.Entering(program, main, view, frame - entered, table, start); break;
            }
            case MainMenuEntry.Items:
            {
                var items = new ItemsScreenState(DiscMenuCatalogs.For(disc).MainMenu.Items);
                if (!items.Open(state)) throw new Exception("Items did not open.");
                var view = MenuItemsScreen.View(disc, program, items, state.Cursor, EntryTicks(main, frame - entered), 0);
                if (closed >= 0) MenuItemsScreen.Closing(program, main, view, c, table, Top); else MenuItemsScreen.Entering(program, main, view, frame - entered, table, start); break;
            }
            case MainMenuEntry.Abilities:
            {
                var abilities = new AbilitiesScreenState(DiscMenuCatalogs.For(disc).MainMenu.Abilities!);
                if (!abilities.Open(state, state.Member)) throw new Exception("Abilities did not open.");
                var view = MenuAbilitiesScreen.View(disc, program, abilities, state.Cursor, listed, EntryTicks(main, frame - entered - 1));
                if (closed >= 0) MenuAbilitiesScreen.Closing(program, main, view, c, table, Top); else MenuAbilitiesScreen.Entering(program, main, view, frame - entered, table, start); break;
            }
            default: throw new Exception($"No frame-by-frame entry for main entry {state.Cursor}.");
        }
    }

    /// <summary>The File entry frame by frame as the oracle plays it: the top level's opening and moves, then File's opening
    /// (<see cref="MenuFileScreen.Entering"/>) from the Confirm's next frame.</summary>
    private static void FileFrame(XenoDisc disc, MenuProgram program, XenoWorld world, MainMenuState state, JsonElement screen, int frame, MenuOrderTable table)
    {
        if (!StepTopLevel(program, world, state, screen, frame, table, out var codes, out int entered, out var main)) return;
        // A Cancel once File's loop runs closes it.
        int closed = -1, cancel = Array.IndexOf(codes, 5, entered);
        for (int k = entered; k < frame && closed < 0; k++) if (codes[k] == 5) closed = k + 1;
        var view = FileView(disc, world, screen, upTo: cancel >= 0 ? cancel : int.MaxValue);
        if (closed >= 0) { MenuFileScreen.Closing(program, main, view, frame - closed, table, XenoFont.Load(disc), t => MenuMainScreen.Draw(program, main, t, undimmed: true)); return; }
        MenuFileScreen.Entering(program, main, view, frame - entered, table, XenoFont.Load(disc));
    }

    /// <summary>The list cursor's calls (801db0a8) an entry's loop has made by entry frame <paramref name="frame"/>: none
    /// while it builds and the panels slide out, one a loop frame after (Abilities' loop starts a frame later, after 801de0ec's frame).</summary>
    private static int EntryTicks(MainMenuView main, int frame) => Math.Max(0, frame - 1 - MenuEntry.SlideOutFrames(main));

    private static string[]? Draw(string name, XenoDisc disc, MenuProgram program, JsonElement screen, int? listTicks = null)
    {
        var world = Played(disc, screen); var table = new MenuOrderTable();
        var state = new MainMenuState(); state.Open(world,RequestMode(screen));
        switch (name)
        {
            case "main" or "main-party": MenuMainScreen.Draw(program, MenuViews.Main(world, state.Party, state.Cursor, 0), table); break;
            // An entry closed again: the session's last frame (the top level with the arc left undimmed).
            case "status-close" or "equip-close" or "items-close" or "abilities-close" or "gearpage-close" or "status-again" or "items-again":
                MainFrame(disc, program, world, state, screen, screen.GetProperty("frames").GetInt32() - 1, table); break;
            case "status":
            {
                // The oracle's script: Down (Exit -> Status), Confirm.
                state.Press(MainMenuInput.Down); var status = new StatusScreenState(DiscMenuCatalogs.For(disc).MainMenu.Equipment);
                if (!status.Open(state)) throw new Exception("Status did not open.");
                int listed = 0; foreach (int member in state.Party) if (member >= 0) listed++;
                MenuStatusScreen.Draw(program, MenuStatusScreen.View(disc, status, state.Cursor, listed, 0), table); break;
            }
            // The merchant (tests/validate_shop_draw_retail.py, merchant 1): its first screen, cursor on Buy (801cc9xx starts it at 2).
            // The Gear merchant (tests/validate_gear_shop_draw_retail.py, merchant 1): its first screen, the oracle's moves.
            case "gear-main" or "gear-main-up" or "gear-main-down" or "gear-buy" or "gear-sell" or "gear-tune" or "gear-tune-moved" or "gear-buy-back" or "gear-sell-back":
                MenuGearShopScreen.Main(MenuProgram.Load(disc, 8), XenoFont.Load(disc), MenuGearShopScreen.View(GearMerchant(disc, world, screen)), table); break;
            // The Gear merchant's lists (801d498c): Buy's Parts and Weapons, Tune-up's Armor, Frame and Engine.
            case "gear-buy-parts" or "gear-buy-parts-back" or "gear-buy-weapons" or "gear-tune-armor" or "gear-tune-frame" or "gear-tune-engine" or "gear-buy-chosen" or "gear-buy-confirm" or "gear-buy-confirm-yes" or "gear-buy-cancel" or "gear-tune-confirm" or "gear-tune-confirm-no" or "gear-sell-parts" or "gear-sell-chosen" or "gear-sell-confirm" or "gear-sell-cancel" or "gear-fuel" or "gear-fuel-yes" or "gear-fuel-full" or "gear-tune-notice":
            {
                var gearProgram = MenuProgram.Load(disc, 8); var shop = GearMerchant(disc, world, screen);
                if (shop.Question is { } question) { MenuGearShopListScreen.Question(gearProgram, XenoFont.Load(disc), shop.Selection, question, GearDecorations(gearProgram, shop, screen), table, shop.Refuelling ? world.Gold : null); break; }
                if (shop.Sale != null) { MenuGearShopListScreen.Sale(gearProgram, shop, GearDecorations(gearProgram, shop, screen), screen.GetProperty("list_cursor_calls").GetInt32(), disc, table); break; }
                if (shop.List == null) { MenuGearShopScreen.Main(gearProgram, XenoFont.Load(disc), MenuGearShopScreen.View(shop), table); break; }
                MenuGearShopListScreen.Draw(gearProgram, MenuGearShopListScreen.View(disc, gearProgram, shop, GearDecorations(gearProgram, shop, screen), screen.GetProperty("list_cursor_calls").GetInt32()), table); break;
            }
            case "shop-main": MenuShopScreen.Main(MenuProgram.Load(disc, 7), XenoFont.Load(disc), 2, table); break;
            case "shop-buy-close" or "shop-sell-close": MenuShopScreen.Main(MenuProgram.Load(disc, 7), XenoFont.Load(disc), Merchant(disc, world, screen).Selection, table, undimmed: true); break;
            case "shop-sell-categories" or "shop-sell-categories-moved":
            {
                var shop = Merchant(disc, world, screen);
                if (shop.Page != ShopPage.Categories) throw new Exception($"The merchant is on page {shop.Page}, not Sell's categories.");
                MenuShopScreen.SellCategories(MenuProgram.Load(disc, 7), XenoFont.Load(disc), shop.Category, table); break;
            }
            case "shop-sell-equipped" or "shop-sell-equipped-moved":
            {
                var shop = Merchant(disc, world, screen);
                if (shop.Page != ShopPage.Equipped) throw new Exception($"The merchant is on page {shop.Page}, not the equipped selector.");
                int[] shown = [.. Enumerable.Range(0, shop.EquippedCount).Select(i => shop.EquippedChoices[i]!.Id)];
                MenuShopQuestionScreen.Equipped(MenuProgram.Load(disc, 7), XenoFont.Load(disc), shown, shop.EquippedCursor, table); break;
            }
            case "shop-sell-items" or "shop-sell-chosen" or "shop-sell-worn" or "shop-sell-worn-chosen": { var merchant = MenuProgram.Load(disc, 7); MenuShopSellScreen.Draw(merchant, MenuShopSellScreen.View(disc, Merchant(disc, world, screen), screen.GetProperty("list_cursor_calls").GetInt32()), table); break; }
            case "shop-buy-confirm" or "shop-buy-confirm-yes" or "shop-buy-cancel" or "shop-sell-confirm" or "shop-sell-cancel":
            {
                var merchant = MenuProgram.Load(disc, 7); var shop = Merchant(disc, world, screen);
                int message = MenuShopQuestionScreen.Message(shop.Page) ?? throw new Exception($"The merchant is on page {shop.Page}, not a question.");
                uint? total = shop.Page == ShopPage.BuyConfirm ? shop.PurchaseTotal : shop.Page == ShopPage.SellConfirm ? shop.SaleTotal : null;
                MenuShopQuestionScreen.Draw(merchant, XenoFont.Load(disc), message, shop.Confirmation, total, shop.Selection, table); break;
            }
            case "shop-buy" or "shop-buy-chosen" or "shop-buy-weapon" or "shop-buy-scrolled": { var merchant = MenuProgram.Load(disc, 7); MenuShopBuyScreen.Draw(merchant, MenuShopBuyScreen.View(disc, merchant, Merchant(disc, world, screen), screen.GetProperty("list_cursor_calls").GetInt32()), table); break; }
            case "equip" or "equip-list" or "equip-accessory" or "equip-bag" or "equip-bag-moved" or "equip-bag-chosen" or "equip-bag-next" or "equip-bag-third":
            {
                int listed = 0; foreach (int member in state.Party) if (member >= 0) listed++;
                MenuEquipScreen.Draw(program, MenuEquipScreen.View(disc, program, EquipPlayed(disc, state, screen), state.Cursor, listed, screen.GetProperty("list_cursor_calls").GetInt32()), table); break;
            }
            case "items" or "items-bag" or "items-bag-right":
            {
                // The oracle's script: Down three times (Exit -> Status -> Equip -> Items), Confirm; the list cursor's ticks
                // are retail's calls of 801db0a8 up to the recorded frame.
                MenuItemsScreen.Draw(program, ItemsView(disc, program, world, state, screen), table); break;
            }
            case "gear" or "gearpage-mounted" or "gearpage-weapon":
                MenuGearScreen.Draw(program, MenuGearScreen.View(disc, program, GearPlayed(disc, state, screen), state, 0), table); break;
            case "file-close": FileFrame(disc, program, world, state, screen, screen.GetProperty("frames").GetInt32() - 1, table); break;
            case "file" or "file-save" or "file-saved" or "file-block" or "file-block-moved" or "file-ask" or "file-ask-yes" or "file-finished":
                MenuFileScreen.Draw(program, FileView(disc, world, screen, print: true), table, XenoFont.Load(disc)); break;
            // Equip and Abilities chosen on Status's options (the arc stays on Status).
            case "status-equip":
            {
                state.Press(MainMenuInput.Down);
                var equip = new EquipScreenState(DiscMenuCatalogs.For(disc).MainMenu.Equipment);
                if (!equip.Open(state, state.Member)) throw new Exception("Equip did not open.");
                equip.Frame(EquipScreenState.NoInput);
                int listed = 0; foreach (int member in state.Party) if (member >= 0) listed++;
                MenuEquipScreen.Draw(program, MenuEquipScreen.View(disc, program, equip, state.Cursor, listed), table); break;
            }
            case "status-abilities":
            {
                state.Press(MainMenuInput.Down);
                var abilities = new AbilitiesScreenState(DiscMenuCatalogs.For(disc).MainMenu.Abilities!);
                if (!abilities.Open(state, state.Member)) throw new Exception("Abilities did not open.");
                int listed = 0; foreach (int member in state.Party) if (member >= 0) listed++;
                MenuAbilitiesScreen.Draw(program, MenuAbilitiesScreen.View(disc, program, abilities, state.Cursor, listed, listTicks ?? screen.GetProperty("list_cursor_calls").GetInt32()), table, fromStatus: true); break;
            }
            case "abilities" or "abilities-next":
                MenuAbilitiesScreen.Draw(program, AbilitiesView(disc, program, world, state, screen), table); break;
            // Mode 1 (the party order program, 16/4): New Game's party and reserve (the one organisation state), cursor 0.
            case "party":
            {
                var party = MenuProgram.Load(disc, 4); var installed = XenoNames.Load(disc); var organisation = new PartyOrganizationState([.. Enumerable.Range(0, 11).Select(id => installed[id])]);
                if (!organisation.Request(world, new PresentationReceipt(-1, 0, 1))) throw new Exception("The party order did not open.");
                MenuPartyScreen.Draw(party, MenuPartyScreen.View(world, organisation.Party, organisation.Reserve, 0, 0), table); break;
            }
            // Mode 1 over a route save (the oracle's --save-record of gangway-work 45sigurd): its pad codes through the one
            // organisation state (0 right, 1 down, 2 left, 3 up, 4 confirm, 5 cancel).
            case "party-reserve" or "party-picked" or "party-picked-moved":
            {
                var party = MenuProgram.Load(disc, 4); var installed = XenoNames.Load(disc); var organisation = new PartyOrganizationState([.. Enumerable.Range(0, 11).Select(id => installed[id])]);
                if (!organisation.Request(world, new PresentationReceipt(-1, 0, 1))) throw new Exception("The party order did not open.");
                foreach (int code in screen.GetProperty("script").EnumerateArray().Select(static c => c.GetInt32()))
                    _ = code switch { 0 => organisation.Select(PartySide.Reserve) ? 0 : 0, 2 => organisation.Select(PartySide.Party) ? 0 : 0, 1 => Step(organisation, 1), 3 => Step(organisation, -1), 4 => (int)organisation.Confirm(), 5 => (int)organisation.Back(), _ => 0 };
                MenuPartyScreen.Draw(party, MenuPartyScreen.View(world, organisation, 0), table); break;
            }
            // Mode 2 (the title's load screen): 801c6aa0 starts the cursor at 1 (Continue) outside mode 0.
            case "title": MenuTitleScreen.Draw(program, 1, table); break;
            default: return null;
        }
        return table.Drawn().SelectMany(static packet => packet.Lines()).ToArray();
    }

    /// <summary>
    /// The title's added Settings entry underneath Sound (<see cref="MenuTitleScreen"/>, the owner's decision of 2026-11-12):
    /// with it drawn, the retail packets keep their shapes and retail order, moved only up by the block's raise (the screen
    /// with the Settings packets removed equals the retail recording with every vertex raised; the backdrop stays); the raise
    /// is the fewest lines that keep the fourth row inside the 224-line frame; the fourth row is one arc step below Sound (the
    /// step Continue to Sound, on the orbs and the cursor table): its orb is Sound's orb packet (same size, texels, CLUT,
    /// page; selected: the selected form) moved by that step, the label is opaque raw POLY_FT4s (the label glyphs' form) at
    /// Sound's label offset from its orb, each letter's ink one column after the previous one, and the cursor on it is the
    /// cursor's packets at Sound's place moved by the cursor table's step.
    /// </summary>
    private static void TitleSettings(MenuProgram program, string[] retail, List<string> failures, JsonElement screen, MenuVram vram)
    {
        static string[] Lines(System.Collections.Generic.IEnumerable<MenuPacket> packets) => packets.SelectMany(static p => p.Lines()).ToArray();
        static (int X, int Y) Corner(MenuPacket p) => ((short)(p.Words[1] & 0xffff), (short)(p.Words[1] >> 16));
        void Fail(string what) => failures.Add("title Settings: " + what);
        int raise = MenuTitleScreen.Raise(program, vram);
        // A retail line with every vertex raised (textured quads: the four corners; draw modes and the full-frame backdrop
        // are not moved).
        string Raised(string line)
        {
            if (!line.StartsWith("2c", StringComparison.Ordinal) && !line.StartsWith("2d", StringComparison.Ordinal) && !line.StartsWith("2e", StringComparison.Ordinal) && !line.StartsWith("2f", StringComparison.Ordinal)) return line;
            var parts = line.Split(' ');
            var corners = parts[2].Trim('(', ')').Split(")(").Select(static c => c.Split(',').Select(int.Parse).ToArray());
            parts[2] = string.Concat(corners.Select(c => $"({c[0]},{c[1] - raise})"));
            return string.Join(' ', parts);
        }
        var table = new MenuOrderTable(); MenuTitleScreen.Draw(program, MenuTitleScreen.Continue, table, vram);
        var label = new List<MenuPacket>(); MenuTitleScreen.SettingsLabel(program, vram, label.Add, raise);
        var orb = new List<MenuPacket>(); MenuTitleScreen.SettingsOrb(program, orb.Add, false, raise);
        var row = Lines(label.Concat(orb)).ToHashSet();
        var drawn = Lines(table.Drawn());
        var without = drawn.Where(line => !row.Contains(line)).ToArray();
        if (!without.SequenceEqual(retail.Select(Raised))) Fail("the retail rows are not the retail packets raised by " + raise);
        if (drawn.Length != retail.Length + label.Count + orb.Count) Fail($"{drawn.Length - retail.Length} packets added, expected {label.Count + orb.Count}");
        // Inside the frame, and no lower raise would be.
        int bottom = table.Drawn().Where(static p => p.Code is >= 0x2c and <= 0x2f).Max(static p => new[] { 1, 3, 5, 7 }.Max(i => (int)(short)(p.Words[i] >> 16)));
        if (bottom > MenuTitleScreen.FrameHeight) Fail($"the block reaches line {bottom}, past the frame");
        if (raise > 0 && bottom != MenuTitleScreen.FrameHeight) Fail($"raised {raise} lines but the block ends at line {bottom}, not at the frame's last");
        // Sound's (the retail last row's) packets, raised.
        var sound = new List<MenuPacket>(); program.Glyphs.Emit(sound.Add, program.Word(MenuTitleScreen.ArcTable + MenuTitleScreen.Sound * 8), 0xa0, 0x96 - raise);
        var continueOrb = new List<MenuPacket>(); program.Glyphs.Emit(continueOrb.Add, program.Word(MenuTitleScreen.ArcTable + MenuTitleScreen.Continue * 8), 0xa0, 0x96 - raise);
        var soundLabel = new List<MenuPacket>(); program.Glyphs.Emit(soundLabel.Add, program.Word(MenuTitleScreen.ArcTable + MenuTitleScreen.Sound * 8 + 4), 0xa0, 0x96 - raise);
        var step = (X: Corner(orb[0]).X - Corner(sound[0]).X, Y: Corner(orb[0]).Y - Corner(sound[0]).Y);
        var arcStep = (X: Corner(sound[0]).X - Corner(continueOrb[0]).X, Y: Corner(sound[0]).Y - Corner(continueOrb[0]).Y);
        if (step != arcStep) Fail($"the fourth row is {step} from Sound, the arc's last step is {arcStep}");
        if (orb.Count != 1 || sound.Count != 1) Fail("an orb is not one packet");
        else
        {
            for (int i = 0; i < 9; i++)
            {
                uint mine = orb[0].Words[i], theirs = sound[0].Words[i];
                // Corner words (1, 3, 5, 7) move by the step; the rest (code, texels, CLUT, page) are the same.
                if (i % 2 == 1) theirs = (uint)(ushort)((short)(theirs & 0xffff) + step.X) | (uint)(ushort)((short)(theirs >> 16) + step.Y) << 16;
                if (mine != theirs) Fail($"orb word {i} is {mine:x8}, Sound's orb form {theirs:x8}");
            }
            var selected = new List<MenuPacket>(); MenuTitleScreen.SettingsOrb(program, selected.Add, true, raise);
            var soundSelected = new List<MenuPacket>(); program.Glyphs.Emit(soundSelected.Add, program.Word(MenuTitleScreen.ArcTable + MenuTitleScreen.Sound * 8) + 0xd, 0xa0, 0x96 - raise);
            for (int i = 0; i < 9; i += 2) if (i > 0 && selected[0].Words[i] != soundSelected[0].Words[i]) Fail($"selected orb word {i} differs from Sound's selected form");
        }
        var places = MenuTitleScreen.LetterPlaces(program, vram, out _);
        var labelOffset = (X: Corner(label[0]).X - places[0] - Corner(orb[0]).X, Y: Corner(label[0]).Y - Corner(orb[0]).Y);
        var soundOffset = (X: Corner(soundLabel[0]).X - Corner(sound[0]).X, Y: Corner(soundLabel[0]).Y - Corner(sound[0]).Y);
        if (labelOffset != soundOffset) Fail($"label offset {labelOffset} from its orb, Sound's {soundOffset}");
        for (int i = 0; i < label.Count; i++)
        {
            if (label[i].Code != soundLabel[0].Code || label[i].Words.Length != soundLabel[0].Words.Length) Fail($"letter {i} is GPU command {label[i].Code:x2}, Sound's label {soundLabel[0].Code:x2}");
            if (i > 0)
            {
                // Ink one column after the previous letter's ink (the ink read from the VRAM checked against retail below).
                var (first, _) = vram.Ink(program.Glyphs[MenuTitleScreen.Letter(MenuTitleScreen.SettingsWord[i])][0]);
                var (_, previousLast) = vram.Ink(program.Glyphs[MenuTitleScreen.Letter(MenuTitleScreen.SettingsWord[i - 1])][0]);
                if (Corner(label[i]).X + first != Corner(label[i - 1]).X + previousLast + 2 || Corner(label[i]).Y != Corner(label[0]).Y) Fail($"letter {i}'s ink does not start one column after letter {i - 1}'s");
            }
        }
        // The cursor on the fourth row: the cursor's packets at Sound's table place moved by the table's last step, raised.
        var cursorTable = new MenuOrderTable(); MenuTitleScreen.Draw(program, MenuTitleScreen.Settings, cursorTable, vram);
        int X(int e) => program.Word(MenuTitleScreen.CursorX + (uint)e * 4);
        int Y(int e) => program.Word(MenuTitleScreen.CursorY + (uint)e * 4);
        var cursor = new List<MenuPacket>(); MenuMainScreen.CursorAt(program, 2 * X(MenuTitleScreen.Sound) - X(MenuTitleScreen.Continue), 2 * Y(MenuTitleScreen.Sound) - Y(MenuTitleScreen.Continue) - raise, cursor.Add);
        var cursorSound = new List<MenuPacket>(); MenuMainScreen.Cursor(program, MenuTitleScreen.Sound, cursorSound.Add);
        if (!Lines(cursorTable.Drawn()).Contains(Lines(cursor)[^1]) || cursor.Count != cursorSound.Count || cursor[^1].Words[2] != cursorSound[^1].Words[2] || cursor[^1].Words[4] != cursorSound[^1].Words[4]) Fail("the cursor on the fourth row is not the cursor's form one table step below Sound's place");
        if (failures.Any(static f => f.StartsWith("title Settings", StringComparison.Ordinal))) return;
        // The letters' texels against the VRAM the retail load screen has filled (the oracle records the alphabet with it).
        int before = failures.Count; var (texels, _) = CompareTexels(screen, Lines(label), vram.Vram, "title Settings label", failures);
        if (failures.Count != before) return;
        // Each 8 x 8 quad samples its 9 x 9 texel rectangle (the compare takes the corner texels inclusive).
        if (texels != label.Count * 9 * 9) { Fail($"{texels} label texels found in the retail VRAM, {label.Count * 9 * 9} sampled"); return; }
        Console.WriteLine($"MENU_DRAW_TITLE_SETTINGS rows=4 order=new_game,continue,sound,settings fourth=below_sound raise={raise} bottom={bottom} retail_rows=raised_equal added={label.Count + orb.Count} orb=sound_form step=({step.X},{step.Y})=arc_last label=2d x{label.Count} offset=({labelOffset.X},{labelOffset.Y})=sound letters=ink+1 width={MenuTitleScreen.SettingsWidth(program, vram)} letter_texels={texels} equal cursor=sound_place+step");
    }

    /// <summary>The VRAM the menu program has filled when the screen is drawn (same New Game state).</summary>
    private static MenuVram Vram(string name, XenoDisc disc, MenuProgram program, JsonElement screen)
    {
        var world = Played(disc, screen); var state = new MainMenuState(); state.Open(world,RequestMode(screen));
        var vram = new MenuVram(program, XenoFont.Load(disc), disc); var installed = XenoNames.Load(disc);
        if (name.StartsWith("party", StringComparison.Ordinal))
        {
            var party = MenuProgram.Load(disc, 4); var partyVram = new MenuVram(party, XenoFont.Load(disc), disc);
            for (int slot = 0; slot < 3; slot++) if (state.Party[slot] >= 0) partyVram.Portrait(slot, state.Party[slot]);
            partyVram.PartyOrderNames(id => world.Names.Resolve(id, installed[id]));
            return partyVram;
        }
        // The Gear merchant's start: its text items (801cce90, row base 2) and the pilot's Gear name (801cf38c).
        if (name.StartsWith("gear-", StringComparison.Ordinal))
        {
            var gearProgram = MenuProgram.Load(disc, 8); var gearVram = new MenuVram(gearProgram, XenoFont.Load(disc), disc);
            gearVram.MenuTexts(MenuGearShopScreen.ItemTextIds(gearProgram), MenuGearShopScreen.ItemRowBase);
            var shop = GearMerchant(disc, world, screen); int slot = shop.Pilot!.Gear.Id + 0xb;
            // 801d5828: the open entry's option texts over the same strips (801cce90, row base 2).
            if (shop.Options) gearVram.MenuTexts(MenuGearShopScreen.OptionTextIds(gearProgram, shop.Selection), MenuGearShopScreen.ItemRowBase);
            gearVram.GearShopName(world.Names.Resolve(slot, installed[slot]));
            if (shop.Sale is { } sale)
            {
                for (int party = 0; party < 3; party++) if (state.Party[party] >= 0) gearVram.Portrait(party, state.Party[party]);
                gearVram.GearShopSalePage(shop, sale, MenuText.For(disc));
            }
            if ((shop.Refuelling || shop.Sale != null) && shop.Question is { } asked) gearVram.MessageLines(asked.Message);
            if (shop.List != null)
            {
                for (int party = 0; party < 3; party++) if (state.Party[party] >= 0) gearVram.Portrait(party, state.Party[party]);
                gearVram.GearShopListPage(MenuGearShopListScreen.View(disc, gearProgram, shop, new MenuGearShopDecorations(), 0), shop, MenuText.For(disc));
                if (shop.Question is { } question) gearVram.MessageLines(question.Message);
            }
            return gearVram;
        }
        // The merchant's first screen: its text items (801cbc88 -> 801c5cbc, row base 2).
        if (name.StartsWith("shop", StringComparison.Ordinal))
        {
            var merchant = MenuProgram.Load(disc, 7); var shopVram = new MenuVram(merchant, XenoFont.Load(disc), disc);
            shopVram.MenuTexts(MenuShopScreen.ItemTextIds(merchant), MenuShopScreen.ItemRowBase);
            // Sell's categories (801d1ca4): 801cbc88(1, 4, ..., 801d1fd0) over the same strips.
            if (name.StartsWith("shop-sell-categories", StringComparison.Ordinal)) shopVram.MenuTexts(MenuShopScreen.CategoryTextIds(merchant), MenuShopScreen.ItemRowBase);
            // The closings end on the first screen: its text items only.
            if (name is "shop-buy-close" or "shop-sell-close") { }
            else if (name is "shop-buy-confirm" or "shop-buy-confirm-yes" or "shop-buy-cancel" or "shop-sell-confirm" or "shop-sell-cancel")
            {
                var shop = Merchant(disc, world, screen);
                shopVram.MessageLines(MenuShopQuestionScreen.Message(shop.Page)!.Value);
            }
            else if (name.StartsWith("shop-buy", StringComparison.Ordinal))
            {
                for (int slot = 0; slot < 3; slot++) if (state.Party[slot] >= 0) shopVram.Portrait(slot, state.Party[slot]);
                var shop = Merchant(disc, world, screen);
                shopVram.ShopBuyPage(MenuShopBuyScreen.View(disc, merchant, shop, 0), MenuText.For(disc));
            }
            else if (name.StartsWith("shop-sell-equipped", StringComparison.Ordinal))
            {
                for (int slot = 0; slot < 3; slot++) if (state.Party[slot] >= 0) shopVram.Portrait(slot, state.Party[slot]);
                shopVram.MessageLines(MenuShopQuestionScreen.ChooseMember);
            }
            else if (name.StartsWith("shop-sell-", StringComparison.Ordinal) && !name.StartsWith("shop-sell-categories", StringComparison.Ordinal))
            {
                for (int slot = 0; slot < 3; slot++) if (state.Party[slot] >= 0) shopVram.Portrait(slot, state.Party[slot]);
                shopVram.ShopSellPage(MenuShopSellScreen.View(disc, Merchant(disc, world, screen), 0), MenuText.For(disc));
            }
            return shopVram;
        }
        for (int slot = 0; slot < 3; slot++)
        {
            int character = state.Party[slot]; if (character < 0) continue;
            vram.Portrait(slot, character); vram.PartyStrips(slot, character, world.Roster.Get(character).Gear.Id, id => world.Names.Resolve(id, installed[id]));
        }
        // An entry closed again shows the top level: its texels are the top level's (the entry's uploads lie elsewhere).
        if (name.EndsWith("-close", StringComparison.Ordinal)) return vram;
        // An entry opened again shows the entry's own uploads.
        if (name.EndsWith("-again", StringComparison.Ordinal)) name = name[..^"-again".Length];
        if (name.StartsWith("items", StringComparison.Ordinal))
        {
            var text = MenuText.For(disc);
            vram.ItemsPage(ItemsView(disc, program, world, state, screen), text.ItemName, text.ItemDescription, text.Quantity);
        }
        if (name.StartsWith("abilities", StringComparison.Ordinal))
        {
            var text = MenuText.For(disc);
            vram.AbilitiesPage(AbilitiesView(disc, program, world, state, screen), text.EtherName, text.EtherDescription, text.Quantity);
        }
        if (name.StartsWith("file", StringComparison.Ordinal))
        {
            var file = FileView(disc, world, screen); vram.CardIcons(file);
            if (file.Save?.Message is >= 0 and var message) vram.MessageLines(message);
        }
        if (name == "status") { var record = world.Roster.Get(state.Party[0]); vram.StatusPage(record.WeaponId, record.Accessories); }
        if (name is "gear" or "gearpage-mounted" or "gearpage-weapon") { var gear = GearPlayed(disc, state, screen); var g = gear.Gear; vram.GearPage(gear.Mounted, g.WeaponId, g.SecondGunId, g.Accessories); }
        if (name == "equip" || name.StartsWith("equip-", StringComparison.Ordinal))
        {
            var equip = EquipPlayed(disc, state, screen); vram.EquipPage(equip.Named, equip.Page);
            int listed = 0; foreach (int member in state.Party) if (member >= 0) listed++;
            vram.EquipList(MenuEquipScreen.View(disc, program, equip, state.Cursor, listed), MenuText.For(disc));
        }
        // From Status: its page first, then the entry's.
        if (name.StartsWith("status-", StringComparison.Ordinal))
        {
            var record = world.Roster.Get(state.Party[0]); vram.StatusPage(record.WeaponId, record.Accessories);
            state.Press(MainMenuInput.Down);
            if (name == "status-equip") vram.EquipPage([record.WeaponId, .. record.Accessories], 0);
            else
            {
                var abilities = new AbilitiesScreenState(DiscMenuCatalogs.For(disc).MainMenu.Abilities!); abilities.Open(state, state.Member);
                int listed = 0; foreach (int member in state.Party) if (member >= 0) listed++;
                var text = MenuText.For(disc);
                vram.AbilitiesPage(MenuAbilitiesScreen.View(disc, program, abilities, state.Cursor, listed, 0), text.EtherName, text.EtherDescription, text.Quantity);
            }
        }
        return vram;
    }

    /// <summary>
    /// Every texel each textured retail packet samples, as the GPU shows it: its index through the packet's page depth, then
    /// the colour word of its CLUT entry (index and colour from the retail VRAM recorded by the oracle and from the C# menu
    /// VRAM). A 4-bit text strip carries two texts, one per CLUT; bits the packet's CLUT does not show are not compared
    /// (they hold the shared render buffer's leftovers, 801e7e68 reuses work[558h]), only counted.
    /// </summary>
    private static (int Texels, int Unshown) CompareTexels(JsonElement screen, string[] lines, PsxVram mine, string name, List<string> failures)
    {
        var retail = new Dictionary<(int, int), int>();
        foreach (var rect in screen.GetProperty("vram").EnumerateArray())
        {
            int x = rect.GetProperty("x").GetInt32(), y = rect.GetProperty("y").GetInt32(), w = rect.GetProperty("w").GetInt32(), h = rect.GetProperty("h").GetInt32();
            var bytes = Convert.FromHexString(rect.GetProperty("words").GetString()!);
            for (int i = 0; i < w * h; i++) retail[(x + i % w, y + i / w)] = bytes[i * 2] | bytes[i * 2 + 1] << 8;
        }
        int texels = 0; var unshown = new HashSet<(int, int)>();
        foreach (string line in lines)
        {
            if (!line.StartsWith("2c", StringComparison.Ordinal) && !line.StartsWith("2d", StringComparison.Ordinal) && !line.StartsWith("2e", StringComparison.Ordinal) && !line.StartsWith("2f", StringComparison.Ordinal)) continue;
            var parts = line.Split(' '); var uv = parts[3].Trim('(', ')').Split(")(").Select(static p => p.Split(',').Select(int.Parse).ToArray()).ToArray();
            int clut = Convert.ToInt32(parts[4][5..], 16), page = Convert.ToInt32(parts[5][5..], 16), depth = page >> 7 & 3;
            int u0 = uv.Min(static t => t[0]), u1 = uv.Max(static t => t[0]), v0 = uv.Min(static t => t[1]), v1 = uv.Max(static t => t[1]);
            int tx = (page & 15) * 64, ty = (page >> 4 & 1) * 256, cx = (clut & 63) * 16, cy = clut >> 6;
            for (int v = v0; v <= Math.Min(v1, 255); v++)
                for (int u = u0; u <= Math.Min(u1, 255); u++)
                {
                    int perWord = 4 >> depth, x = tx + u / perWord, y = ty + v;
                    if (!retail.TryGetValue((x, y), out int word)) continue;
                    int mineWord = mine[x, y];
                    if (depth == 2) { if (word != mineWord) { failures.Add($"screen {name}: 15-bit texel ({x},{y}) is {mineWord:x4}, retail {word:x4}"); return (texels, unshown.Count); } texels++; continue; }
                    int bits = 16 / perWord, shift = u % perWord * bits, mask = (1 << bits) - 1;
                    int index = word >> shift & mask, mineIndex = mineWord >> shift & mask;
                    int colour = retail.TryGetValue((cx + index, cy), out int c) ? c : -1, mineColour = mine[cx + mineIndex, cy];
                    if (colour != mineColour) { failures.Add($"screen {name}: texel ({x},{y}) u={u} through CLUT {clut:x4} is {mineColour:x4} (index {mineIndex}), retail {colour:x4} (index {index})"); return (texels, unshown.Count); }
                    if (word != mineWord) unshown.Add((x, y));
                    texels++;
                }
        }
        return (texels, unshown.Count);
    }
}
