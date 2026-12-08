// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using Wol.Engine.Display;
using Wol.Engine.Flow;
using Wol.Engine.Host;
using Wol.Engine.Install;
using Xeno.Combat;
using Xeno.Disc;
using Xeno.Field;
using Xeno.Media;
using Xeno.Sound;
using Xeno.Battling;
using Xeno.Stages;
using Xeno.Ui;

namespace Xeno;

/// <summary>
/// 100% Godot-free application entry point for Xenogears.
/// Discovered by any backend implementing <see cref="IGameHost"/> via <see cref="WolGameAppAttribute"/>.
/// </summary>
public sealed class XenoApp : IGameApp
{
    public static readonly GameAppDescriptor AppDescriptor = new(
        Title: "Xenogears",
        LegacyAppDataName: "Xeno",
        DefaultInstallSubdir: "xenogears",
        InstallPrompt: "This game runs only from your own copy of Xenogears (US SLUS-00664 / SLUS-00669 or Japan SLPS-01160 / SLPS-01161).\n"
            + "Choose both disc images. Their files are copied and SHA-256 verified on this computer. Nothing from the discs is included with this game.",
        FileFilter: "*.bin,*.cue,*.img ; PlayStation disc images",
        FileDialogTitle: "Choose your Xenogears disc image",
        SettingsOriginalFrameRate: 30,
        SettingsFooterNote: "Fullscreen uses the display's native resolution. The title and movies keep their 4:3.",
        ControlActions: new[] { "ui_up", "ui_down", "ui_left", "ui_right", "ui_accept", "ui_cancel", "field_jump", "battle_medium", "field_camera_left", "field_camera_right", "field_l2", "field_r2", "field_select", "field_start" },
        ControlLabels: new[] { "Up", "Down", "Left", "Right", "Confirm", "Cancel", "Jump", "Menu / Medium" },
        RequiredNativeClass: "NativePs1AudioSandbox",
        VirtualWidth: 320,
        VirtualHeight: 224,
        DiscCount: 2,
        DiscLabels: new[] { "Disc 1", "Disc 2" });

    private IGameHost _host = null!;
    private XenoDiscSet? _discs;
    private XenoSound? _sound;
    private PortableSoundPlayer? _soundPlayer;
    private PortableMoviePlayer? _moviePlayer;
    private IScreenOverlay? _fieldWindowOverlay;
    private IScreenOverlay? _menuOverlay;
    private PortableTitleMenu? _titleMenu;
    private PortableMainMenu? _mainMenu;
    private PortableShopMenu? _shopMenu;
    private PortableGearShopMenu? _gearShopMenu;
    private PortablePartyMenu? _partyMenu;
    private PortableNameEntryMenu? _nameEntryMenu;

    private XenoWorld? _world;
    private PortableFieldStage? _fieldStage;
    private PortableBattleStage? _battleStage;
    private PortableWorldMapStage? _worldMapStage;
    private PortableBattlingStage? _battlingStage;
    private int _discNumber = 1;
    private long _menuReceipt = 1;
    private Action? _onMovieFinished;
    private bool _disposed;

    public GameAppDescriptor Descriptor => AppDescriptor;
    public XenoDiscSet? Discs => _discs;
    public XenoDisc ActiveDisc => (_discs ?? throw new InvalidOperationException("Discs are not open.")).Disc(_discNumber);
    public XenoWorld? World => _world;
    public PortableFieldStage? FieldStage => _fieldStage;
    public PortableBattleStage? BattleStage => _battleStage;
    public PortableWorldMapStage? WorldMapStage => _worldMapStage;
    public PortableBattlingStage? BattlingStage => _battlingStage;
    public PortableTitleMenu? TitleMenu => _titleMenu;
    public PortableMainMenu? MainMenu => _mainMenu;
    public PortableShopMenu? ShopMenu => _shopMenu;
    public PortableGearShopMenu? GearShopMenu => _gearShopMenu;
    public PortablePartyMenu? PartyMenu => _partyMenu;
    public PortableNameEntryMenu? NameEntryMenu => _nameEntryMenu;

    public bool IsInstalled(string installRoot, string cliDiscPath, out string failure)
    {
        string root = ResolveDiscRoot(installRoot);
        try
        {
            using var discs = XenoDiscSet.Open(root);
            failure = "";
            return true;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            failure = error.Message;
            return false;
        }
    }

    public string InstallFromDisc(string installRoot, string discPath, IInstallHost host, Action<string> progress) =>
        "Xenogears requires both Disc 1 and Disc 2 images.";

    public string InstallFromDiscs(string installRoot, IReadOnlyList<string> discPaths, IInstallHost host, Action<string> progress)
    {
        if (discPaths.Count < 2 || string.IsNullOrWhiteSpace(discPaths[0]) || string.IsNullOrWhiteSpace(discPaths[1]))
            return "Choose both Xenogears Disc 1 and Disc 2 images.";
        try
        {
            XenoDiscSet.Install(discPaths[0], discPaths[1], installRoot, p =>
            {
                string msg = p.Total == 0
                    ? "Reading your discs..."
                    : $"{(p.Phase == "verify" ? "Verifying" : "Copying")} Disc {p.Disc}... {p.Done >> 20} / {p.Total >> 20} MiB";
                progress(msg);
            });
            return "";
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return error.Message;
        }
    }

    public void Start(IGameHost host, string installRoot, string cliDiscPath)
    {
        _host = host;
        LoadTimings.Log = host.Log;
        XenoSoundDriver.DefaultSandboxFactory = host.Audio.CreatePs1AudioSandbox;

        string root = ResolveDiscRoot(installRoot, host.CommandLineArgs);
        _discs = XenoDiscSet.Open(root);

        try
        {
            _sound = XenoSound.Open(ActiveDisc);
            _soundPlayer = new PortableSoundPlayer { Sound = _sound };
            _soundPlayer.Start(host.Audio);
        }
        catch (Exception error)
        {
            host.Log($"XENO_SOUND_FALLBACK: {error.Message}");
        }

        _moviePlayer = new PortableMoviePlayer(host.Audio);
        _moviePlayer.FramePresented += (w, h, _) => _host.ShowMovieFrame(_moviePlayer.CurrentPicture(w, h));
        _moviePlayer.Finished += OnBootMovieFinished;

        _fieldWindowOverlay = host.CreateScreenOverlay("FieldWindows", 20);
        _menuOverlay = host.CreateScreenOverlay("Menus", 60);
        _titleMenu = new PortableTitleMenu(_menuOverlay);
        _titleMenu.Prepare(ActiveDisc);
        _titleMenu.NewGameRequested += StartNewGame;
        _titleMenu.SettingsRequested += host.OpenSettings;
        _mainMenu = new PortableMainMenu(_menuOverlay);
        _mainMenu.Prepare(DiscMenuCatalogs.For(ActiveDisc).MainMenu, ActiveDisc);
        _shopMenu = new PortableShopMenu(_menuOverlay, () => ActiveDisc, msg => host.LogError(msg));
        _gearShopMenu = new PortableGearShopMenu(_menuOverlay, () => ActiveDisc);
        _partyMenu = new PortablePartyMenu(_menuOverlay, () => ActiveDisc);
        _nameEntryMenu = new PortableNameEntryMenu(_menuOverlay);

        // Optional direct CLI launch (e.g. --field=60) for automated checks
        int? cliField = null;
        int? cliWorldMap = null;
        (int Field, int Formation)? cliBattle = null;
        foreach (string arg in host.CommandLineArgs)
        {
            if (arg.StartsWith("--field=", StringComparison.Ordinal) && int.TryParse(arg["--field=".Length..], out int f))
                cliField = f;
            else if (arg.StartsWith("--worldmap=", StringComparison.Ordinal) && int.TryParse(arg["--worldmap=".Length..], out int w))
                cliWorldMap = w;
            else if (arg.StartsWith("--battle=", StringComparison.Ordinal))
            {
                var parts = arg["--battle=".Length..].Split(',');
                if (parts.Length == 2 && int.TryParse(parts[0], out int bf) && int.TryParse(parts[1], out int bm))
                    cliBattle = (bf, bm);
            }
        }
        if (cliBattle is { } startBattle)
        {
            _world = XenoNewGame.Create(ActiveDisc);
            _host.SetStageLayout(showVideo: false, show2DScreen: false, showNotice: false, showFrame: false, showField: true, showScenePicture: false);
            EnterBattle(new BattleHandoff(startBattle.Field, startBattle.Formation, true, null));
            return;
        }
        if (cliWorldMap is { } startMap)
        {
            _world = XenoNewGame.Create(ActiveDisc);
            EnterWorldMap(startMap);
            return;
        }
        if (cliField is { } startField)
        {
            _world = XenoNewGame.Create(ActiveDisc);
            EnterField(startField, 0);
            return;
        }

        // Start retail boot sequence: game mode 6 boot movie -> game mode 1 Title Field (490)
        var boot = new XenoBootProgram(ActiveDisc);
        if (boot.Plays && _moviePlayer != null)
        {
            _onMovieFinished = EnterTitleField;
            _host.SetStageLayout(showVideo: false, show2DScreen: false, showNotice: false, showFrame: true, showField: false, showScenePicture: false);
            _moviePlayer.Play(ActiveDisc.Movie(boot.MovieFile), XenoMovieSubtitles.TryLoad(ActiveDisc, boot.MovieFile));
            return;
        }
        EnterTitleField();
    }

    public void StartNewGame()
    {
        _titleMenu?.Hide();
        _fieldStage?.Dispose(); _fieldStage = null;
        _world = XenoNewGame.Create(ActiveDisc);
        if (_moviePlayer != null)
        {
            _onMovieFinished = () => EnterField(4, 0);
            _host.SetStageLayout(showVideo: false, show2DScreen: false, showNotice: false, showFrame: true, showField: false, showScenePicture: false);
            _moviePlayer.Play(ActiveDisc.Movie(15), XenoMovieSubtitles.TryLoad(ActiveDisc, 15));
            return;
        }
        EnterField(4, 0);
    }

    public void ResumeSavedWorld(XenoWorld world, int fieldWord, int entry = 0)
    {
        _world = world;
        if ((fieldWord & 0x3fff) == 1024) EnterWorldMapFromField(entry > 0 ? entry : 1);
        else EnterField(fieldWord, entry);
    }

    public void EnterField(int fieldWord, int entry)
    {
        _battleStage?.Dispose(); _battleStage = null;
        _battlingStage?.Dispose();
        _worldMapStage?.Dispose(); _worldMapStage = null;
        _battlingStage?.Dispose(); _battlingStage = null;
        _fieldStage?.Dispose(); _fieldStage = null;
        _world ??= XenoNewGame.Create(ActiveDisc);
        _moviePlayer?.Stop();
        _host.ClearMoviePicture();
        _host.SetStageLayout(showVideo: false, show2DScreen: false, showNotice: false, showFrame: false, showField: true, showScenePicture: false);
        _fieldStage = new PortableFieldStage(
            _host, ActiveDisc, _world, _sound, fieldWord & 0x3fff, entry,
            onFieldChange: (nextField, nextEntry) => EnterField(nextField, nextEntry),
            onBattle: request => EnterBattle(request),
            onMenu: mode => OpenMainMenu(mode),
            onWorldMap: mode => EnterWorldMapFromField(mode),
            windowOverlay: _fieldWindowOverlay);
    }

    /// <summary>A battle from a field (71 / fe 84, a random encounter): the field stays paused beneath it.</summary>
    public void EnterBattle(in BattleHandoff request, bool musicContinues = false)
    {
        _world ??= XenoNewGame.Create(ActiveDisc);
        _fieldStage?.SetVisible(false);
        if (_fieldStage != null) _fieldStage.Paused = true;
        if (_worldMapStage != null) { _worldMapStage.Paused = true; _worldMapStage.SetVisible(false); }
        _battleStage?.Dispose();
        _host.SetStageLayout(showVideo: false, show2DScreen: false, showNotice: false, showFrame: false, showField: true, showScenePicture: false);
        _battleStage = new PortableBattleStage(_host, ActiveDisc, _world, _sound, request, BattleReturned, musicContinues);
    }

    /// <summary>The world map's random battle (80071774): the map's region block is the formation buffer, the map plays its
    /// own battle piece, and the map resumes beneath it.</summary>
    public void EnterWorldMapBattle(byte[] encounters, int source, int formation)
    {
        if (_world == null || _discs == null || encounters.Length == 0) return;
        EnterBattle(new BattleHandoff(source, formation, true, null, BattleEntryMode.Encounter, encounters, StarterMusic: true));
    }

    /// <summary>
    /// The battle has ended (its result program finished): the exit becomes the result byte 800594d0, which the field reads
    /// as variable 0x46; a plain defeat (game over) goes to the title; event op 27's movie plays and the field mode enters
    /// from the record's resume words (8001b77c..8001b808); an OP24 chain starts its battle in place of the field
    /// (8001b790..8001b7cc); a resuming battle hands control back to its field or map, otherwise the request's field loads.
    /// </summary>
    private void BattleReturned(BattleExit exit)
    {
        var finished = _battleStage ?? throw new InvalidOperationException("A battle returned without its stage.");
        var request = finished.Request;
        var next = finished.Next;
        var movie = finished.MovieRequest;
        var returnMode = finished.Encounter.State.Script?.FieldReturn ?? BattleReturnMode.Reveal;
        finished.Dispose();
        _battleStage = null;
        var world = _world ?? throw new InvalidOperationException("A battle returned without a campaign.");
        world.ResultByte = (int)exit & 0xff;
        if (exit == BattleExit.GameOver)
        {
            _fieldStage?.Dispose(); _fieldStage = null;
            _worldMapStage?.Dispose(); _worldMapStage = null;
            EnterTitleField();
            return;
        }
        if (movie is { } m)
        {
            var program = new XenoBootProgram(ActiveDisc, m.Mode, m.Selector, m.SkipLock, m.LastFrame);
            if (!program.Plays) throw new InvalidOperationException($"Battle movie {m.Selector} is not on the disc.");
            if (world.Resume.Field < 0 || world.Resume.Entry < 0) throw new InvalidOperationException("The save record has no resume field after the battle movie.");
            _worldMapStage?.Dispose(); _worldMapStage = null;
            _onMovieFinished = () => EnterField(world.Resume.Field, world.Resume.Entry);
            if (_moviePlayer == null) { OnBootMovieFinished(); return; }
            _host.SetStageLayout(showVideo: false, show2DScreen: false, showNotice: false, showFrame: true, showField: false, showScenePicture: false);
            _moviePlayer.Play(ActiveDisc.Movie(program.MovieFile), XenoMovieSubtitles.TryLoad(ActiveDisc, program.MovieFile));
            return;
        }
        if (next is { } chained) { EnterBattle(chained, musicContinues: true); return; }
        if (request.Resume)
        {
            if (_worldMapStage != null)
            {
                _host.SetStageLayout(showVideo: false, show2DScreen: false, showNotice: false, showFrame: false, showField: true, showScenePicture: false);
                _worldMapStage.ResumeAfterBattle();
            }
            else _fieldStage?.RestartAfterBattle(returnMode);
            return;
        }
        var destination = request.Return ?? throw new InvalidOperationException($"Battle {request.Field}.{request.Formation} has no field to return to.");
        EnterField(destination.Field, destination.Entry);
    }

    public void EnterWorldMapFromField(int mode)
    {
        _world ??= XenoNewGame.Create(ActiveDisc);
        int config = WorldMapProgram.Load(ActiveDisc).MapRecord(mode, _world.Variables.Read(0, false));
        EnterWorldMap(config);
    }

    public void EnterWorldMap(int config)
    {
        _fieldStage?.Dispose(); _fieldStage = null;
        _battlingStage?.Dispose();
        _worldMapStage?.Dispose();
        _world ??= XenoNewGame.Create(ActiveDisc);
        _host.SetStageLayout(showVideo: false, show2DScreen: false, showNotice: false, showFrame: false, showField: true, showScenePicture: false);
        _worldMapStage = new PortableWorldMapStage(_host, ActiveDisc, _world, _sound, config,
            onExitToField: (f, e) => EnterField(f, e),
            onBattle: (block, source, formation) => EnterWorldMapBattle(block, source, formation),
            onMenu: req => OpenMainMenu(req));
    }

    public void EnterBattling(in BattlingRequest request, uint seed = 1, Action<bool>? onFinished = null)
    {
        if (_world == null || _discs == null) return;
        _fieldStage?.SetVisible(false);
        if (_fieldStage != null) _fieldStage.Paused = true;
        _battlingStage?.Dispose();
        _host.SetStageLayout(showVideo: false, show2DScreen: false, showNotice: false, showFrame: false, showField: true, showScenePicture: false);
        _battlingStage = new PortableBattlingStage(_host, ActiveDisc, _sound, request, seed, won =>
        {
            _battlingStage?.Dispose();
            _battlingStage = null;
            onFinished?.Invoke(won);
            if (_fieldStage != null) { _fieldStage.Paused = false; _fieldStage.SetVisible(true); }
        });
    }

    public void OpenMainMenu(int request)
    {
        if (request == FieldMenus.Load && _titleMenu != null)
        {
            if (_fieldStage != null) _fieldStage.Paused = true;
            _titleMenu.Show(0);
            return;
        }
        if (_world == null) return;
        int param = _fieldStage?.State.Menus.Parameter ?? 0;
        var catalogs = DiscMenuCatalogs.For(ActiveDisc);
        var receipt = new PresentationReceipt(_menuReceipt++, 0, _menuReceipt, 0);
        void OnClosed() { _fieldStage?.ResumeAfterMenu(); if (_worldMapStage != null) _worldMapStage.Paused = false; }

        if (request == FieldMenus.Shop && _shopMenu != null)
        {
            var shop = new ShopState(catalogs.Merchants);
            if (shop.Request(_world, receipt, param))
            {
                if (_fieldStage != null) _fieldStage.Paused = true;
                _shopMenu.OpenDisc(shop, receipt, OnClosed);
                return;
            }
        }
        if (request == FieldMenus.GearShop && _gearShopMenu != null)
        {
            var gearShop = new GearShopState(catalogs.GearEquipment, catalogs.GearMerchants);
            if (gearShop.Request(_world, receipt, param))
            {
                if (_fieldStage != null) _fieldStage.Paused = true;
                _gearShopMenu.OpenDisc(gearShop, receipt, OnClosed);
                return;
            }
        }
        if (request == FieldMenus.PartyOrganization && _partyMenu != null)
        {
            var party = new PartyOrganizationState(catalogs.CharacterNames);
            if (party.Request(_world, receipt))
            {
                if (_fieldStage != null) _fieldStage.Paused = true;
                _partyMenu.Present(party, OnClosed);
                return;
            }
        }
        if (request == FieldMenus.NameEntry && _nameEntryMenu != null)
        {
            var name = new NameEntryState(catalogs.NameEntry);
            if (name.Request(_world, receipt, param))
            {
                if (_fieldStage != null) _fieldStage.Paused = true;
                _nameEntryMenu.Present(name, OnClosed);
                return;
            }
        }
        if (_mainMenu == null) return;
        if (_fieldStage != null) _fieldStage.Paused = true;
        int mode = request == FieldMenus.SavePrompt ? 1 : 0;
        _mainMenu.Present(_world, mode, OnClosed);
    }

    private void EnterTitleField()
    {
        _moviePlayer?.Stop();
        _host.ClearMoviePicture();
        _world = XenoNewGame.Create(ActiveDisc);
        EnterField(XenoNewGame.InitialField(ActiveDisc), XenoNewGame.InitialEntry(ActiveDisc));
    }

    private void OnBootMovieFinished()
    {
        var next = _onMovieFinished ?? EnterTitleField;
        _onMovieFinished = null;
        next();
    }

    public void Process(double delta)
    {
        if (_disposed) return;
        _soundPlayer?.Fill();
        _moviePlayer?.Process(delta);
    }

    public void PhysicsProcess(double delta)
    {
        if (_disposed) return;
        if (_mainMenu is { IsOpen: true }) { _mainMenu.PhysicsProcess(delta); return; }
        if (_shopMenu is { IsOpen: true }) { _shopMenu.PhysicsProcess(delta); return; }
        if (_gearShopMenu is { IsOpen: true }) { _gearShopMenu.PhysicsProcess(delta); return; }
        if (_battleStage != null) { _battleStage.Process(delta, PollPadWord()); return; }
        if (_battlingStage != null) { _battlingStage.Process(delta, (ushort)PollPadWord()); return; }
        if (_worldMapStage != null) { _worldMapStage.Process(delta, PollPadWord()); return; }
        if (_fieldStage != null) { _fieldStage.Process(delta, PollPadWord(), fastForward: true); return; }
    }

    public bool HandleInputAction(string action)
    {
        if (_moviePlayer is { Playing: true } && action is "ui_accept" or "ui_cancel")
        {
            _moviePlayer.Stop();
            OnBootMovieFinished();
            return true;
        }
        if (_nameEntryMenu is { IsOpen: true }) return _nameEntryMenu.HandleInputAction(action);
        if (_partyMenu is { IsOpen: true }) return _partyMenu.HandleInputAction(action);
        if (_shopMenu is { IsOpen: true }) return _shopMenu.HandleInputAction(action);
        if (_gearShopMenu is { IsOpen: true }) return _gearShopMenu.HandleInputAction(action);
        if (_mainMenu is { IsOpen: true }) return _mainMenu.HandleInputAction(action);
        if (_titleMenu is { Visible: true }) return _titleMenu.HandleInputAction(action);
        return false;
    }

    public bool HandleRawKey(int key) => false;

    private int PollPadWord()
    {
        int pad = 0;
        if (_host.IsActionPressed("ui_up")) pad |= 0x1000;
        if (_host.IsActionPressed("ui_right")) pad |= 0x2000;
        if (_host.IsActionPressed("ui_down")) pad |= 0x4000;
        if (_host.IsActionPressed("ui_left")) pad |= 0x8000;
        if (_host.IsActionPressed("ui_accept")) pad |= 0x0020;
        if (_host.IsActionPressed("ui_cancel")) pad |= 0x0040;
        if (_host.IsActionPressed("field_jump")) pad |= 0x0080;
        if (_host.IsActionPressed("battle_medium")) pad |= 0x0010;
        if (_host.IsActionPressed("field_l2")) pad |= 0x0001;
        if (_host.IsActionPressed("field_r2")) pad |= 0x0002;
        if (_host.IsActionPressed("field_camera_left")) pad |= 0x0004;
        if (_host.IsActionPressed("field_camera_right")) pad |= 0x0008;
        if (_host.IsActionPressed("field_select")) pad |= 0x0100;
        if (_host.IsActionPressed("field_start")) pad |= 0x0800;
        // The word is built from named actions (accept, cancel, jump), not physical buttons, so the face-button exchange
        // some Perfect Works builds put in the pad driver (ExecutableVariants.SwappedFaceButtons) is not applied: it would
        // make the accept action cancel. Its purpose, a Western layout, is the input map's: confirm is the bottom button.
        return pad;
    }

    private static string ResolveDiscRoot(string installRoot, string[]? args = null)
    {
        if (args != null)
        {
            foreach (string arg in args)
                if (arg.StartsWith("--disc-root=", StringComparison.Ordinal))
                    return arg["--disc-root=".Length..];
        }
        return installRoot;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _battleStage?.Dispose();
        _battlingStage?.Dispose();
        _worldMapStage?.Dispose();
        _fieldStage?.Dispose();
        _nameEntryMenu?.Dispose();
        _partyMenu?.Dispose();
        _gearShopMenu?.Dispose();
        _shopMenu?.Dispose();
        _mainMenu?.Dispose();
        _titleMenu?.Dispose();
        _moviePlayer?.Dispose();
        _soundPlayer?.Dispose();
        _sound?.Driver.Dispose();
        _discs?.Dispose();
    }
}
