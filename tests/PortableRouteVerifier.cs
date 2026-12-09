// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Text.Json;
using Godot;
using Wol.Engine.Host;
using Xeno.Combat;
using Xeno.Disc;
using Xeno.Field;
using Xeno.Stages;

namespace Xeno.Tests;

/// <summary>
/// Continuous pad-driven playthrough verifier running the real portable runtime
/// (<see cref="GodotGameHost"/> + <see cref="XenoApp"/>) along <c>tests/routes/disc1.route</c>,
/// capturing rendered screenshots at field/battle/worldmap transitions and reporting any stalls.
/// </summary>
public partial class PortableRouteVerifier : Node
{
    private GodotGameHost? _host;
    private string[] _steps = [];
    private int _stepIndex;
    private int _routeEnd = 273;
    private int _maxTicks = 120000;
    private int _totalTicks;
    private int _stepTicks, _rawStepTicks;
    /// <summary>Physics frames since the current route step began. The route's tick unit is one 60 Hz driver
    /// frame (the frame the recording driver held a button for), so a step's TICKS count is measured here and not
    /// in the field's 30 Hz frames.</summary>
    private int _stepFrames;
    private int _prevPx = int.MinValue, _prevPz = int.MinValue, _lastPx = int.MinValue, _lastPz = int.MinValue, _stuckTicks, _detourIdx, _talkTicks, _bestDistSq = int.MaxValue, _noProgressTicks, _hopTicks, _wmLastX = int.MinValue, _wmLastZ = int.MinValue, _wmStuck, _wmDetour;
    private bool _talked;
    private bool _navMode;
    /// <summary>The jump button stays down once the step has reached a steep triangle (the slope climb).</summary>
    private readonly RouteFieldInteraction _interaction = new();
    private int _lastField = -1;
    private bool _inBattle;
    private bool _inWorldMap;
    private int _battleCount;
    private int _shotIndex;
    private string? _shotDir;
    /// <summary>Battle frames (counted from the battle's start) to capture as well, from --battle-shots=N,M.</summary>
    private readonly HashSet<int> _battleShotFrames = new();
    private int _battleFrames;
    private string? _saveIn;
    /// <summary>From --play: after loading the save, leave the controls to the player and drive nothing.</summary>
    private bool _play;
    /// <summary>The field entrance a resumed save starts at (0 = the field's first entrance; the retail route enters the caverns at the upper terrace).</summary>
    private int _fieldEntry;
    private string? _saveOut;
    private int _saveOnField = -1;
    private string? _saveOnFieldPath;
    private int _pendingShotDelay;
    private string? _pendingShotName;
    private bool _started;
    private readonly List<string> _probePoints = new();
    private bool _traceWalk;
    private int _walkTraceField = -1;
    /// <summary>The route file to replay (the recorded disc 1 route by default).</summary>
    private string _routeFile = "";
    private int _traceEvery;
    private int _traceCount;
    private int _lastPad;
    /// <summary>The controlled actor's field position at the last step frame, printed with each step.</summary>
    private int _stepPlayerX, _stepPlayerZ;
    /// <summary>The controlled actor's last field position in a heading step, and the frames it stood still.</summary>
    private bool _done;
    private RouteBattlePlayer _battlePlayer = new(msg => GD.Print("BATTLE_AI: " + msg));

    public override void _Ready()
    {
        try
        {
            int routeStart = 0;
            foreach (string arg in OS.GetCmdlineUserArgs())
            {
                if (arg.StartsWith("--route-start=", StringComparison.Ordinal) && int.TryParse(arg["--route-start=".Length..], out int rs))
                    routeStart = rs;
                else if (arg.StartsWith("--route-end=", StringComparison.Ordinal) && int.TryParse(arg["--route-end=".Length..], out int re))
                    _routeEnd = re;
                else if (arg.StartsWith("--max-ticks=", StringComparison.Ordinal) && int.TryParse(arg["--max-ticks=".Length..], out int mt))
                    _maxTicks = mt;
                else if (arg.StartsWith("--trace=", StringComparison.Ordinal))
                    _traceEvery = int.Parse(arg["--trace=".Length..]);
                else if (arg == "--trace-walk")
                    _traceWalk = true;
                else if (arg.StartsWith("--route-file=", StringComparison.Ordinal))
                    _routeFile = arg["--route-file=".Length..];
                else if (arg.StartsWith("--walk-trace-field=", StringComparison.Ordinal))
                    _walkTraceField = int.Parse(arg["--walk-trace-field=".Length..]);
                else if (arg.StartsWith("--probe=", StringComparison.Ordinal))
                    _probePoints.Add(arg["--probe=".Length..]);
                else if (arg.StartsWith("--battle-shots=", StringComparison.Ordinal))
                    foreach (string frame in arg["--battle-shots=".Length..].Split(',', StringSplitOptions.RemoveEmptyEntries)) _battleShotFrames.Add(int.Parse(frame));
                else if (arg.StartsWith("--shot-dir=", StringComparison.Ordinal))
                    _shotDir = arg["--shot-dir=".Length..];
                else if (arg.StartsWith("--field-entry=", StringComparison.Ordinal))
                    _fieldEntry = int.Parse(arg["--field-entry=".Length..]);
                else if (arg == "--play")
                    _play = true;
                else if (arg.StartsWith("--save-in=", StringComparison.Ordinal))
                    _saveIn = arg["--save-in=".Length..];
                else if (arg.StartsWith("--save-out=", StringComparison.Ordinal))
                    _saveOut = arg["--save-out=".Length..];
                else if (arg.StartsWith("--save-on-field=", StringComparison.Ordinal))
                {
                    var spec = arg["--save-on-field=".Length..];
                    int colon = spec.IndexOf(':');
                    if (colon > 0 && int.TryParse(spec[..colon], out int sf)) { _saveOnField = sf; _saveOnFieldPath = spec[(colon + 1)..]; }
                }
            }
            if (!string.IsNullOrEmpty(_shotDir))
                Directory.CreateDirectory(_shotDir);
            if (_battleShotFrames.Count > 0)
                Xeno.Stages.PortableBattleStage.EventTrace = name => GD.Print($"BATTLE_EVENT_HOST t={_battleFrames} {name}");
            if (_traceWalk) { FieldWalkSurface.Trace = m => GD.Print("WALK: " + m); FieldInterpreter.MoveTrace = m => GD.Print("MOVE: " + m); Xeno.Battle.BattleEffectVm.Trace = m => GD.Print("SPRITE: " + m); }
            else if (_walkTraceField >= 0) FieldWalkSurface.Trace = m =>
            {
                if (_lastField != _walkTraceField) return;
                if (!m.Contains("blocked") && !m.Contains("ground step") && !m.Contains("airborne"))
                {
                    if (!m.Contains("why=class") && !m.Contains("why=jumpclass") && !m.Contains("why=steep")) return;
                }
                GD.Print("WALK: " + m);
            };
            if (_walkTraceField >= 0) FieldInterpreter.StepTrace = m =>
            {
                if (_lastField != _walkTraceField) return;
                GD.Print("STEP: " + m);
            };

            string routePath = string.IsNullOrEmpty(_routeFile) ? ProjectSettings.GlobalizePath("res://tests/routes/disc1.route") : ProjectSettings.GlobalizePath(_routeFile);
            string raw = File.ReadAllText(routePath).Replace("\r", "").Replace("\n", "");
            _steps = raw.Split(',', StringSplitOptions.RemoveEmptyEntries);
            _stepIndex = Math.Clamp(routeStart, 0, _steps.Length);
            _routeEnd = Math.Clamp(_routeEnd, _stepIndex, _steps.Length);

            _host = new GodotGameHost { Name = "Host" };
            AddChild(_host);
            GD.Print($"ROUTE_VERIFIER_READY steps={_steps.Length} range={_stepIndex}..{_routeEnd}");
        }
        catch (Exception ex)
        {
            GD.PushError("ROUTE_VERIFIER_INIT_FAIL: " + ex);
            GetTree().Quit(1);
        }
    }

    private void QueueShot(string tag, int delayFrames = 2)
    {
        if (string.IsNullOrEmpty(_shotDir)) return;
        _pendingShotName = $"{_shotIndex++:D3}_{tag}.png";
        _pendingShotDelay = delayFrames;
    }

    private void SavePendingShot()
    {
        if (_pendingShotName == null || string.IsNullOrEmpty(_shotDir)) return;
        var img = GetViewport().GetTexture()?.GetImage();
        if (img != null)
        {
            string path = Path.Combine(_shotDir, _pendingShotName);
            img.SavePng(path);
            GD.Print($"SHOT: {_pendingShotName} step={_stepIndex} ticks={_totalTicks}");
        }
        _pendingShotName = null;
    }

    public override void _PhysicsProcess(double delta)
    {
        if (_done || _host?.App is not XenoApp app) return;
        try
        {
            if (!_started)
            {
                _started = true;
                if (!string.IsNullOrEmpty(_saveIn) && File.Exists(_saveIn))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(_saveIn));
                    int savedField = doc.RootElement.GetProperty("field").GetInt32();
                    var world = XenoWorld.ReadSave(doc.RootElement.GetProperty("world"));
                    GD.Print($"ROUTE_LOAD_SAVE path={_saveIn} field={savedField} prog={world.Variables.Read(0, false)}");
                    app.ResumeSavedWorld(world, savedField, _fieldEntry);
                }
                else
                {
                    app.StartNewGame();
                    // Skip opening movie into Field 4 (Continent of Ignas intro)
                    app.HandleInputAction("ui_accept");
                }
                QueueShot("start", 3);
                return;
            }

            if (_pendingShotName != null)
            {
                if (--_pendingShotDelay <= 0) SavePendingShot();
                return;
            }
            if (_play) return;

            int batch = string.IsNullOrEmpty(_shotDir) ? 32 : 8;
            for (int b = 0; b < batch; b++)
            {
                if (_done) return;
                if (_totalTicks >= _maxTicks)
                {
                    GD.PushError($"ROUTE_TIMEOUT step={_stepIndex}/{_routeEnd} token={CurrentToken()} field={app.FieldStage?.FieldId ?? -1} wm={app.WorldMapStage != null} bat={app.BattleStage != null} prog={app.World?.Variables.Read(0, false) ?? -1}");
                    SavePendingShot();
                    QueueShot("timeout", 0);
                    SavePendingShot();
                    _done = true;
                    GetTree().Quit(2);
                    return;
                }
                _totalTicks++;
                _stepFrames++;
                StepOnce(app);
                if (_pendingShotName != null) break;
            }
        }
        catch (Exception ex)
        {
            GD.PushError($"ROUTE_VERIFIER_FAIL step={_stepIndex} token={CurrentToken()}: {ex}");
            _done = true;
            GetTree().Quit(1);
        }
    }

    private string CurrentToken() => _stepIndex < _steps.Length ? _steps[_stepIndex] : "<end>";

    private void AdvanceStep(string reason)
    {
        GD.Print($"STEP_DONE [{_stepIndex}] {CurrentToken()} ({reason}) ticks={_totalTicks} stepTicks={_stepTicks} at=({_stepPlayerX},{_stepPlayerZ})");
        _stepIndex++;
        _interaction.Reset();
        _interaction.Reset(); _stepTicks = 0; _rawStepTicks = 0; _stepFrames = 0; _stuckTicks = 0; _detourIdx = 0; _lastPx = int.MinValue; _wmLastX = int.MinValue; _wmLastZ = int.MinValue; _wmStuck = 0; _wmDetour = 0; _talkTicks = 0; _talked = false; _bestDistSq = int.MaxValue; _noProgressTicks = 0; _hopTicks = 0;
        if (_stepIndex >= _routeEnd)
        {
            Finish(null);
        }
    }

    private void Finish(XenoApp? app)
    {
        if (_done) return;
        _done = true;
        if (app?.World != null && !string.IsNullOrEmpty(_saveOut))
        {
            int saveField = app.FieldStage?.FieldId ?? (app.WorldMapStage != null ? 1024 : _lastField);
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms))
            {
                w.WriteStartObject();
                w.WriteNumber("field", saveField);
                w.WritePropertyName("world");
                app.World.WriteSave(w);
                w.WriteEndObject();
            }
            Directory.CreateDirectory(Path.GetDirectoryName(_saveOut)!);
            File.WriteAllBytes(_saveOut, ms.ToArray());
            GD.Print($"ROUTE_SAVED path={_saveOut} field={saveField}");
            GD.Print($"ROUTE_COMPLETE steps={_stepIndex}/{_routeEnd} battles={_battleCount} ticks={_totalTicks} prog={app.World.Variables.Read(0, false)}");
        }
        else
        {
            GD.Print($"ROUTE_COMPLETE steps={_stepIndex}/{_routeEnd} battles={_battleCount} ticks={_totalTicks}");
        }
        GetTree().Quit(0);
    }

    private void StepOnce(XenoApp app)
    {
        // 1. Handle modal menus (NameEntry, Shop, Party, MainMenu)
        if (app.NameEntryMenu is { IsOpen: true })
        {
            if ((_totalTicks % 6) == 0) app.HandleInputAction("ui_accept");
            return;
        }
        if (app.PartyMenu is { IsOpen: true })
        {
            if ((_totalTicks % 6) == 0) app.HandleInputAction("ui_accept");
            return;
        }
        if (app.ShopMenu is { IsOpen: true } || app.GearShopMenu is { IsOpen: true } || app.MainMenu is { IsOpen: true })
        {
            if ((_totalTicks % 6) == 0) app.HandleInputAction("ui_cancel");
            return;
        }

        // 2. Handle Battle Stage
        if (app.BattleStage is { } battle)
        {
            if (!_inBattle)
            {
                _inBattle = true;
                _battleCount++;
                _battlePlayer = new RouteBattlePlayer(msg => GD.Print("BATTLE_AI: " + msg));
                GD.Print($"BATTLE_START #{_battleCount} step={_stepIndex} field={_lastField} prog={app.World?.Variables.Read(0, false)}");
                QueueShot($"bat{_battleCount}_f{_lastField}", 4);
                _battleFrames = 0;
            }
            if (_battleShotFrames.Contains(++_battleFrames) && _pendingShotName == null)
            {
                QueueShot($"bat{_battleCount}_t{_battleFrames}", 4);
                var st = battle.Encounter.State; var pb = battle.Playback; var cam = pb.Camera;
                var line = new System.Text.StringBuilder($"BATTLE_PROBE t={_battleFrames} phase={st.Phase} stage={st.Cycle.Stage} event={battle.Encounter.Event != null} eye=({cam.Eye.X},{cam.Eye.Y},{cam.Eye.Z}) target=({cam.Target.X},{cam.Target.Y},{cam.Target.Z}) geom=({cam.GeomOffsetX},{cam.GeomOffsetY})");
                if (battle.Encounter.Event is { } ev)
                {
                    line.Append($" ev(actor={ev.Actor} pc={ev.Pc:x} holding={ev.Holding} calling={ev.Calling} combat={st.Script?.CombatActive})");
                    for (int a = 0; a < Math.Min(6, ev.Actors.Length); a++)
                    {
                        var ea = ev.Actors[a]; int pc = ea.Pc[ea.Current];
                        string code = pc + 4 <= ev.Code.Length ? Convert.ToHexString(ev.Code.Slice(pc, 4)) : "";
                        line.Append($" a{a}(pc={pc:x} wait={ea.Waiting}/{ea.WaitTicks} gear={ea.GearPhase} op={code})");
                    }
                }
                for (int slot = 0; slot < BattleState.SlotCount; slot++)
                {
                    var a = st[slot]; if (!a.Filled) continue;
                    line.Append($" | s{slot} mounted={a.Mounted} hidden={a.Hidden} sprite={pb.Sprites[slot] != null} gear={pb.Gears?.Controllers[slot] != null} rig={pb.Gears?.Rigs[slot] != null}");
                }
                GD.Print(line.ToString());
            }
            int pad = 0;
            if (battle.Finished)
                pad = (_totalTicks % 6) < 2 ? 0x0020 : 0;
            else
            {
                string? act = _battlePlayer.Step(battle.Encounter);
                pad = act != null ? RouteBattlePlayer.Mask(act) : 0;
            }
            battle.StepFrame(pad);
            return;
        }
        if (_inBattle)
        {
            _inBattle = false;
            GD.Print($"BATTLE_END #{_battleCount} ticks={_totalTicks}");
            QueueShot($"bat{_battleCount}_end", 2);
        }

        // 3. Handle World Map Stage
        if (app.WorldMapStage is { } wm)
        {
            if (!_inWorldMap)
            {
                _inWorldMap = true;
                _lastField = 1024;
                GD.Print($"ENTER_WORLDMAP config={wm.Configuration} step={_stepIndex} prog={app.World?.Variables.Read(0, false)}");
                SyncStepToField(1024);
                if (_stepIndex >= _routeEnd) { Finish(app); return; }
                QueueShot($"wm_s{_stepIndex}", 6);
            }
            StepWorldMap(wm);
            return;
        }
        _inWorldMap = false;

        // 4. Handle Field Stage
        if (app.FieldStage is { } field)
        {
            if (field.FieldId != _lastField)
            {
                var ep = field.ControlledActor >= 0 && field.ControlledActor < field.Interpreter.Entities.Length ? field.ActorPosition(field.ControlledActor) : default;
                GD.Print($"ENTER_FIELD field={field.FieldId} prev={_lastField} pos=({ep.X >> 16},{ep.Z >> 16}) step={_stepIndex} token={CurrentToken()} prog={app.World?.Variables.Read(0, false)}");
                _lastField = field.FieldId;
                _stepTicks = 0; _rawStepTicks = 0;
                QueueShot($"f{field.FieldId}_s{_stepIndex}", 10);
                if (field.FieldId == _saveOnField && !string.IsNullOrEmpty(_saveOnFieldPath) && app.World != null)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(_saveOnFieldPath)!);
                    using (var ms = new MemoryStream())
                    {
                        using (var w = new Utf8JsonWriter(ms)) { w.WriteStartObject(); w.WriteNumber("field", field.FieldId); w.WritePropertyName("world"); app.World.WriteSave(w); w.WriteEndObject(); }
                        File.WriteAllBytes(_saveOnFieldPath, ms.ToArray());
                    }
                    GD.Print($"ROUTE_CHECKPOINT_SAVED field={field.FieldId} path={_saveOnFieldPath}");
                    _saveOnField = -1;
                }
                // If current step was a 'pass' or exit from previous field, advance to matching field step
                SyncStepToField(field.FieldId);
                if (_stepIndex >= _routeEnd) { Finish(app); return; }
            }
            StepField(app, field);
            return;
        }

        // 5. Movie or transition: advance with ui_accept
        if ((_totalTicks % 10) == 0)
            app.HandleInputAction("ui_accept");
    }

    private void SyncStepToField(int fieldId)
    {
        if (_stepIndex >= _routeEnd) return;
        // Skip past steps belonging to the previous field if we already transitioned into the next field
        for (int look = 0; look < 24 && _stepIndex + look < _steps.Length; look++)
        {
            var parts = _steps[_stepIndex + look].Split(':');
            if (parts.Length >= 2 && int.TryParse(parts[0], out int f) && f == fieldId)
            {
                if (look > 0)
                {
                    GD.Print($"STEP_SYNCED {_stepIndex} -> {_stepIndex + look} for field {fieldId}");
                    _stepIndex += look;
                    _stepTicks = 0; _rawStepTicks = 0; _stuckTicks = 0; _detourIdx = 0; _talkTicks = 0; _talked = false; _bestDistSq = int.MaxValue; _noProgressTicks = 0; _hopTicks = 0;
                }
                return;
            }
        }
    }

    private void StepWorldMap(PortableWorldMapStage wm)
    {
        _stepTicks++;
        while (_stepIndex < _routeEnd)
        {
            var parts = _steps[_stepIndex].Split(':');
            if (parts[0] != "1024")
                break;
            if (parts.Length >= 2 && (parts[1] == "save" || parts[1] == "pass"))
            {
                if (parts[1] == "save") { AdvanceStep("wm-save-skip"); continue; }
                wm.StepFrame((_stepTicks % 4) < 2 ? 0x0020 : 0);
                return;
            }
            if (parts.Length >= 4 && parts[1] == "pad" && int.TryParse(parts[3], out int dur))
            {
                if (_stepTicks > dur) { AdvanceStep("wm-pad-done"); continue; }
                int pad = parts[2] switch
                {
                    "cancel" => 0x0040,
                    "confirm" or "circle" => 0x0020,
                    "l2+r2" => 0x0003,
                    _ => 0,
                };
                wm.StepFrame(pad);
                return;
            }
            if (parts.Length >= 4 && parts[1] == "heading" && int.TryParse(parts[3], out int hDur))
            {
                if (_stepTicks > hDur) { AdvanceStep("wm-heading-done"); continue; }
                wm.StepFrame(0);
                return;
            }
            if (parts.Length >= 3 && parts[1] == "to" && int.TryParse(parts[2], out int toField))
            {
                bool talk = parts.Length >= 4 && parts[3] == "t";
                var exits = wm.Package.ExitGroups[wm.Encounters.ExitGroup >= 0 ? wm.Encounters.ExitGroup : 0];
                int tx = -1, tz = -1;
                foreach (var ex in exits)
                    if (ex.Field == toField) { tx = ex.X + ex.Width / 2; tz = ex.Z + ex.Depth / 2; break; }
                if (tx < 0) { wm.StepFrame(talk && (_stepTicks % 4) < 2 ? 0x0020 : 0); return; }
                StepWorldMapMove(wm, tx, tz, talk);
                return;
            }
            if (parts.Length >= 3 && int.TryParse(parts[1], out int tx2) && int.TryParse(parts[2], out int tz2))
            {
                bool talk = parts.Length >= 4 && parts[3] == "t";
                StepWorldMapMove(wm, tx2, tz2, talk);
                return;
            }
            AdvanceStep("wm-unhandled");
        }
        wm.StepFrame(0);
    }

    private void StepWorldMapMove(PortableWorldMapStage wm, int tx, int tz, bool talk)
    {
        int lx, lz, mover = Math.Max(1, wm.Encounters.TravelMode);
        bool hasShown = false;
        if (wm.Encounters.Leader is { } leader)
        {
            lx = leader.X >> 12; lz = leader.Z >> 12;
            hasShown = leader.ShownName != -1;
        }
        else if (wm.Encounters.Ship is { } ship)
        {
            lx = ship.X >> 12; lz = ship.Z >> 12;
            hasShown = ship.Record >= 0;
        }
        else if (wm.Encounters.Gear is { } gear)
        {
            lx = gear.X >> 12; lz = gear.Z >> 12;
            hasShown = gear.Record >= 0;
        }
        else { wm.StepFrame(0); return; }

        // If target is a talk exit and lies inside an impassable cell (e.g. Dazil wall), aim at nearest passable point inside that exit box
        int effTx = tx, effTz = tz;
        if (talk && !wm.Package.MayEnter(mover, wm.Package.TerrainType(tx << 12, tz << 12)))
        {
            int grp = wm.Encounters.ExitGroup >= 0 ? wm.Encounters.ExitGroup : 0;
            int exIdx = wm.Package.ExitAt(grp, tx << 12, tz << 12);
            if (exIdx >= 0)
            {
                var ex = wm.Package.ExitGroups[grp][exIdx];
                long bestD = long.MaxValue;
                for (int sx = ex.X + 8; sx <= ex.X + ex.Width - 8; sx += 16)
                for (int sz = ex.Z + 8; sz <= ex.Z + ex.Depth - 8; sz += 16)
                {
                    if (!wm.Package.MayEnter(mover, wm.Package.TerrainType(sx << 12, sz << 12))) continue;
                    long d = (long)(sx - lx) * (sx - lx) + (long)(sz - lz) * (sz - lz);
                    if (d < bestD) { bestD = d; effTx = sx; effTz = sz; }
                }
            }
        }

        int dx = effTx - lx, dz = effTz - lz;
        if (_stepTicks == 30) QueueShot($"wm_walk_s{_stepIndex}", 0);
        if ((_stepTicks % 120) == 1)
            GD.Print($"WM_POS step={_stepIndex} lx={lx} lz={lz} target=({effTx},{effTz}) dx={dx} dz={dz} shown={hasShown} yaw={wm.Encounters.Camera?.Yaw ?? 0}");

        int confirmBit = (talk && (hasShown || (Math.Abs(dx) <= 200 && Math.Abs(dz) <= 200)) && (_stepTicks % 4) < 2) ? 0x0020 : 0;
        if (Math.Abs(dx) <= 24 && Math.Abs(dz) <= 24)
        {
            wm.StepFrame(confirmBit);
            if (!talk) AdvanceStep("wm-arrived");
            return;
        }

        var (wx, wz) = WorldMapNextWaypoint(wm.Package, mover, lx, lz, effTx, effTz);
        int camYaw = wm.Encounters.Camera?.Yaw ?? 0;
        int dirPad = WorldMapSteerPad(wx - lx, wz - lz, camYaw);
        wm.StepFrame(dirPad | confirmBit);
    }

    private static (int X, int Z) WorldMapNextWaypoint(WorldMapPackage pkg, int mover, int lx, int lz, int tx, int tz)
    {
        // 64-unit sub-cell grid resolves diagonal split-triangle passability inside 128-unit World Map cells.
        int sx = lx >> 6, sz = lz >> 6, gx = tx >> 6, gz = tz >> 6;
        if (sx == gx && sz == gz) return (tx, tz);
        const int R = 64;
        int ox = sx - R, oz = sz - R, W = R * 2 + 1;
        if (Math.Abs(gx - sx) > R || Math.Abs(gz - sz) > R)
        {
            double len = Math.Max(1.0, Math.Sqrt((double)(gx - sx) * (gx - sx) + (double)(gz - sz) * (gz - sz)));
            gx = sx + (int)Math.Round((gx - sx) / len * (R - 2));
            gz = sz + (int)Math.Round((gz - sz) / len * (R - 2));
        }
        int total = W * W;
        var prev = new int[total];
        Array.Fill(prev, -1);
        int startIdx = (sz - oz) * W + (sx - ox);
        int goalIdx = (gz - oz) * W + (gx - ox);
        var q = new Queue<int>();
        prev[startIdx] = startIdx;
        q.Enqueue(startIdx);
        int bestIdx = startIdx, bestDist = (gx - sx) * (gx - sx) + (gz - sz) * (gz - sz);
        ReadOnlySpan<int> dxs = [1, -1, 0, 0];
        ReadOnlySpan<int> dzs = [0, 0, 1, -1];
        while (q.Count > 0)
        {
            int cur = q.Dequeue();
            if (cur == goalIdx) { bestIdx = goalIdx; break; }
            int cx = (cur % W) + ox, cz = (cur / W) + oz;
            for (int d = 0; d < 4; d++)
            {
                int nx = cx + dxs[d], nz = cz + dzs[d];
                int lx2 = nx - ox, lz2 = nz - oz;
                if ((uint)lx2 >= (uint)W || (uint)lz2 >= (uint)W) continue;
                int nIdx = lz2 * W + lx2;
                if (prev[nIdx] != -1) continue;
                int wxC = (nx << 6) + 32, wzC = (nz << 6) + 32;
                bool pass = pkg.MayEnter(mover, pkg.TerrainType(wxC << 12, wzC << 12));
                if (!pass) continue;
                prev[nIdx] = cur;
                int dist = (gx - nx) * (gx - nx) + (gz - nz) * (gz - nz);
                if (dist < bestDist) { bestDist = dist; bestIdx = nIdx; }
                q.Enqueue(nIdx);
            }
        }
        if (bestIdx == startIdx) return (tx, tz);
        int step = bestIdx;
        while (prev[step] != startIdx && prev[step] != step) step = prev[step];
        int wx = ((step % W) + ox) * 64 + 32;
        int wz = ((step / W) + oz) * 64 + 32;
        return (wx, wz);
    }

    private static int WorldMapSteerPad(int dx, int dz, int camYaw)
    {
        // World map north-up when camYaw == 0: +X = Right (0x2000), -X = Left (0x8000), -Z = Up (0x1000), +Z = Down (0x4000)
        double yaw = camYaw * (Math.PI * 2.0 / 4096.0);
        double cos = Math.Cos(yaw), sin = Math.Sin(yaw);
        // Project world (dx, dz) into camera screen space
        double sx = dx * cos + dz * sin;
        double sy = -dx * sin + dz * cos;
        int pad = 0;
        if (Math.Abs(sx) > Math.Abs(sy) * 0.4) pad |= sx > 0 ? 0x2000 : 0x8000;
        if (Math.Abs(sy) > Math.Abs(sx) * 0.4) pad |= sy < 0 ? 0x1000 : 0x4000;
        return pad;
    }

    private static bool AnyDialogueOpen(PortableFieldStage field)
    {
        for (int i = 0; i < 4; i++)
            if (field.DialogueWindows[i].Closing == 0) return true;
        return false;
    }

    private void Process(PortableFieldStage field, int pad)
    {
        _lastPad = pad;
        field.Process(1.0 / 60.0, pad);
    }

    /// <summary>Periodic dump of the controlled actor's walk state (--trace=N prints every N frames).</summary>
    private static string ActiveSlots(PortableFieldStage stage)
    {
        var parts = new List<string>();
        for (int a = 0; a < stage.Interpreter.Entities.Length; a++)
            for (int b = 0; b < stage.Interpreter.Entities[a].Slots.Length; b++)
            {
                if (stage.Interpreter.Entities[a].Slots[b].IsFree) continue;
                parts.Add(a + ":" + stage.Interpreter.Entities[a].Slots[b].Script.ToString() + "@0x" + stage.Interpreter.Entities[a].Slots[b].Pc.ToString("x4") + "/p" + stage.Interpreter.Entities[a].Slots[b].Priority);
            }
        return string.Join(",", parts);
    }
    private int _actTick;
    private void TraceState(PortableFieldStage field, int playerIdx)
    {
        if (_traceEvery <= 0) return;
        if (++_actTick % 120 == 0)
        {
            var acts = new List<string>();
            for (int ei = 0; ei < field.Interpreter.Entities.Length; ei++)
            {
                var ent = field.Interpreter.Entities[ei];
                bool live = false;
                for (int si = 0; si < ent.Slots.Length; si++)
                    if (!ent.Slots[si].IsFree) { live = true; break; }
                if (!live) continue;
                if (field.TryActorPosition(ei, out var epos))
                    acts.Add($"e{ei}=({epos.X >> 16},{epos.Y >> 16},{epos.Z >> 16})");
            }
            GD.Print("  ACT " + string.Join(" ", acts));
        }
        if (++_traceCount < _traceEvery) return;
        _traceCount = 0;
        var a = field.Actor(playerIdx);
        var at = field.ActorPosition(playerIdx);
        int layer = field.ActorLayer(playerIdx);
        int matIdx = -1;
        if (field.Walkmesh != null && (uint)layer < (uint)field.Walkmesh.Layers.Length)
        {
            int tri = a.Triangles[layer];
            if ((uint)tri < (uint)field.Walkmesh.Layers[layer].Triangles.Length) matIdx = field.Walkmesh.Layers[layer].Triangles[tri].Material;
        }
        string SlotOf(int actor)
        {
            if ((uint)actor >= (uint)field.Interpreter.Entities.Length) return "-";
            var e = field.Interpreter.Entities[actor];
            for (int si = 0; si < e.Slots.Length; si++)
                if (!e.Slots[si].IsFree)
                {
                    var where = field.ActorPosition(actor);
                    return e.Slots[si].Script.ToString() + "@0x" + e.Slots[si].Pc.ToString("x4") + "/p" + e.Slots[si].Priority
                        + "(" + (where.X >> 16) + "," + (where.Y >> 16) + "," + (where.Z >> 16) + ")";
                }
            return "-";
        }
        var vars = field.Interpreter.Variables;
        string slot = "";
        var entity = field.Interpreter.Entities[playerIdx];
        for (int si = 0; si < entity.Slots.Length; si++)
            if (!entity.Slots[si].IsFree) { slot = $" slot={entity.Slots[si].Script}@0x{entity.Slots[si].Pc:x4}/p{entity.Slots[si].Priority}"; break; }
        GD.Print($"TRACE step={_stepIndex} ci={playerIdx} tok={CurrentToken()} pos=({at.X >> 16},{at.Y >> 16},{at.Z >> 16}) dir={a.Direction:x4} d106={a.Direction106:x4} vel=({a.Velocity.X},{a.Velocity.Z}) mat={a.Material:x8} tri=L{layer}:T{a.Triangles[layer]} midx={matIdx} cam=0x{field.State.Camera.ViewHeading:x3} pad=0x{_lastPad:x4} ctrl={field.PlayerControlTicked} hold={field.State.Control.PlayerHold}{slot} act={ActiveSlots(field)} v2={vars.Read(2, false)} v40a={vars.Read(0x40a, false)} v40e={vars.Read(0x40e, false)} v412={vars.Read(0x412, false)} v406={vars.Read(0x406, false)} v408={vars.Read(0x408, false)} v40c={vars.Read(0x40c, false)} f0={entity.Flags0:x8} of={entity.ObjectFlags:x4} f4={entity.Flags4:x8} anim={a.Animation} idle={a.IdleAnimation} oC={a.ObjectC} o14={a.Object14} m82={a.Model82} mh={a.ModelHeading} aspd={a.AnimationSpeed} mspd={a.ModelSpeed} mrate={a.ModelRate} sx={a.ScaleX} sz={a.ScaleZ} still={field.Interpreter.StillFrames} fall={a.Fall:x} m40=({a.Motion40.X},{a.Motion40.Z}) lift={a.Lift} grav={a.Gravity} mpos=({a.ModelPosition.X>>16},{a.ModelPosition.Y>>16},{a.ModelPosition.Z>>16})");
    }

    private void StepField(XenoApp app, PortableFieldStage field)
    {
        // Keep RouteFieldInteraction observing the active actor even during open dialogues/cutscenes
        if (_stepIndex < _routeEnd)
        {
            var sp = _steps[_stepIndex].Split(':');
            if (sp.Length >= 2 && int.TryParse(sp[0], out int sf) && sf == field.FieldId && sp[1].StartsWith("a", StringComparison.Ordinal) && int.TryParse(sp[1][1..], out int aid))
            {
                bool done = _interaction.Observe(field.Interpreter, _stepIndex, aid, menuOpen: false, contact: sp.Length >= 3 && sp[2] == "c");
                bool changesField = _stepIndex + 1 < _routeEnd && !_steps[_stepIndex + 1].StartsWith(field.FieldId + ":", StringComparison.Ordinal);
                if (done && !changesField)
                    AdvanceStep($"actor-{aid}-done");
            }
        }
        if (AnyDialogueOpen(field))
        {
            if (_talkTicks > 0) _talked = true;
            int pad = (_totalTicks % 4) < 2 ? 0x0020 : 0;
            Process(field, pad);
            return;
        }
        if (field.PlayerControlHeld)
        {
            Process(field, (_totalTicks % 8) < 2 ? 0x0020 : 0);
            return;
        }
        if (field.PlayerControlTicked) _stepTicks++;
        _rawStepTicks++;
        if (_stepTicks == 7200 || _rawStepTicks == 24000)
        {
            int pi = field.ControlledActor;
            var pp = (pi >= 0 && pi < field.Interpreter.Entities.Length) ? field.ActorPosition(pi) : default;
            string extra = "";
            var tokParts = CurrentToken().Split(':');
            if (tokParts.Length >= 2 && tokParts[1].StartsWith("a") && int.TryParse(tokParts[1][1..], out int ta) && (uint)ta < (uint)field.Interpreter.Entities.Length)
            {
                var tp = field.ActorPosition(ta);
                extra = $" target=({tp.X >> 16},{tp.Y >> 16},{tp.Z >> 16},L{field.ActorLayer(ta)})";
            }
            var spSt = CurrentToken().Split(':');
            var dbgW = (spSt.Length >= 3 && int.TryParse(spSt[1], out int dtx) && int.TryParse(spSt[2], out int dtz)) ? WalkmeshNextWaypoint(field, pp.X >> 16, pp.Z >> 16, dtx, dtz) : (0, 0);
            // A player the field's script holds (a cutscene, a dialogue window, a script-driven walk) is not a player
            // stall: the step waits on the script, so it is reported as a script-driven hold.
            bool scriptDriven = field.PlayerControlHeld || AnyDialogueOpen(field) || !field.PlayerControlTicked;
            GD.PushError($"{(scriptDriven ? "STEP_SCRIPT_HELD" : "STEP_STALL")} step={_stepIndex}/{_routeEnd} token={CurrentToken()} field={field.FieldId} pos=({pp.X >> 16},{pp.Y >> 16},{pp.Z >> 16},L{field.ActorLayer(pi)}) navW=({dbgW.Item1},{dbgW.Item2}) layers={field.Walkmesh?.Layers.Length ?? 0}{extra} held={field.PlayerControlHeld} ctrl={field.PlayerControlTicked} dlg={AnyDialogueOpen(field)} slots={ActiveSlots(field)} prog={app.World?.Variables.Read(0, false)}");
            int curL = field.ActorLayer(pi), curT = field.Actor(pi).Triangles[Math.Max(0, curL)];
            if (field.Walkmesh != null && (uint)curL < (uint)field.Walkmesh.Layers.Length && (uint)curT < (uint)field.Walkmesh.Layers[curL].Triangles.Length)
            {
                var lay = field.Walkmesh.Layers[curL]; var tri = lay.Triangles[curT];
                GD.Print($"STALL_STATE camT={field.State.Camera.Ticks(CameraFocus.Target)} camE={field.State.Camera.Ticks(CameraFocus.Eye)} ctrlR={field.State.Control.Ready} | STALL_TRI L{curL} T{curT} mat={field.Walkmesh.Materials[tri.Material]:x8} nbr=({tri.AB},{tri.BC},{tri.CA}) A=({lay.Vertices[tri.A*3]},{lay.Vertices[tri.A*3+1]},{lay.Vertices[tri.A*3+2]}) B=({lay.Vertices[tri.B*3]},{lay.Vertices[tri.B*3+1]},{lay.Vertices[tri.B*3+2]}) C=({lay.Vertices[tri.C*3]},{lay.Vertices[tri.C*3+1]},{lay.Vertices[tri.C*3+2]})");
                for (int ai = 0; ai < field.Interpreter.Entities.Length; ai++)
                {
                    if (ai == pi) continue;
                    var ap = field.ActorPosition(ai);
                    int ax = ap.X >> 16, az = ap.Z >> 16;
                    if (Math.Abs(ax - (pp.X >> 16)) < 120 && Math.Abs(az - (pp.Z >> 16)) < 120)
                        GD.Print($"STALL_NEAR_ACTOR a{ai} pos=({ax},{ap.Y >> 16},{az}) f0={field.Interpreter.Entities[ai].Flags0:x8} f4={field.Interpreter.Entities[ai].Flags4:x8}");
                }
            }
            var code = field.Interpreter.Script.Code.Span;
            for (int ei = 0; ei < field.Interpreter.Entities.Length; ei++)
            {
                var ent = field.Interpreter.Entities[ei];
                foreach (var sl in ent.Slots)
                    if (!sl.IsFree && sl.Pc < code.Length)
                    {
                if (field.Walkmesh != null)
                {
                    foreach (string spec in _probePoints)
                    {
                        var parts = spec.Split(':');
                        if (parts.Length < 2 || !int.TryParse(parts[0], out int qx) || !int.TryParse(parts[1], out int qz)) continue;
                        for (int l = 0; l < field.Walkmesh.Layers.Length - 1; l++)
                        {
                            int hit = field.Walkmesh.Layers[l].Surface(qx, qz, out int hgt);
                            if (hit < 0) { GD.Print($"  PROBE ({qx},{qz}) L{l} <none>"); continue; }
                            var tt = field.Walkmesh.Layers[l].Triangles[hit];
                            uint mm = field.Walkmesh.Materials[tt.Material];
                            var vv = field.Walkmesh.Layers[l].Vertices;
                            GD.Print($"  PROBE ({qx},{qz}) L{l} T{hit} mat={mm:x8} walkable={tt.Walkable} hgt={hgt} A=({vv[tt.A*3]},{vv[tt.A*3+1]},{vv[tt.A*3+2]}) B=({vv[tt.B*3]},{vv[tt.B*3+1]},{vv[tt.B*3+2]}) C=({vv[tt.C*3]},{vv[tt.C*3+1]},{vv[tt.C*3+2]}) AB={tt.AB} BC={tt.BC} CA={tt.CA}");
                        }
                    }
                }
                var cent = field.Interpreter.Entities[pi];
                GD.Print($"STALL_SLOTS e={pi} objFlags=0x{cent.ObjectFlags:x4} f0=0x{cent.Flags0:x8} f4=0x{cent.Flags4:x8} ctrlR={field.State.Control.Ready} hold={field.State.Control.PlayerHold}");
                for (int si = 0; si < cent.Slots.Length; si++)
                {
                    var sl2 = cent.Slots[si];
                    GD.Print($"  SLOT {si} script={sl2.Script} prio={sl2.Priority} pc=0x{sl2.Pc:x4} cnt={sl2.Counter} reserved={sl2.Reserved} state=0x{sl2.State:x4}");
                }
                if (field.Walkmesh != null)
                {
                    var wl = field.Walkmesh.Layers[curL];
                    var t0 = wl.Triangles[curT];
                    void DumpNbr(string tag, int ti)
                    {
                        if ((uint)ti >= (uint)wl.Triangles.Length) { GD.Print($"  NEIGH {tag}={ti} <none>"); return; }
                        var tt = wl.Triangles[ti];
                        uint mm = field.Walkmesh.Materials[tt.Material];
                        GD.Print($"  NEIGH {tag}={ti} mat={mm:x8} walkable={tt.Walkable} flags={tt.Flags} matIdx={tt.Material} AB={tt.AB} BC={tt.BC} CA={tt.CA}");
                    }
                    GD.Print($"  NEIGH self={curT} mat={field.Walkmesh.Materials[t0.Material]:x8} walkable={t0.Walkable} flags={t0.Flags} matIdx={t0.Material}");
                    DumpNbr("AB", t0.AB); DumpNbr("BC", t0.BC); DumpNbr("CA", t0.CA);
                    for (int oi = 0; oi < field.Walkmesh.Materials.Length && oi < 48; oi++)
                        if (field.Walkmesh.Materials[oi] != 0) GD.Print($"  MATW {oi}={field.Walkmesh.Materials[oi]:x8}");
                }
                {
                    var scr = field.Interpreter.Script;
                    var code2 = scr.Code.Span;
                    foreach (int entry in new[] { 0, 1, 6 })
                    {
                        int at = scr.Entry(pi, entry);
                        if (at < 0 || at >= code2.Length) { GD.Print($"  SCRIPT e={pi} entry={entry} pc={at} <out of range>"); continue; }
                        int len = Math.Min(96, code2.Length - at);
                        GD.Print($"  SCRIPT e={pi} entry={entry} pc=0x{at:x4} bytes={Convert.ToHexString(code2.Slice(at, len))}");
                    }
                    int cur = sl.Pc;
                    int clen = Math.Min(48, code2.Length - cur);
                    GD.Print($"  SCRIPT e={pi} current pc=0x{cur:x4} bytes={Convert.ToHexString(code2.Slice(cur, clen))}");
                }
                        byte op = code[sl.Pc];
                        byte op2 = sl.Pc + 1 < code.Length ? code[sl.Pc + 1] : (byte)0;
                        var ep2 = field.ActorPosition(ei);
                        string hex = Convert.ToHexString(code.Slice(sl.Pc, Math.Min(24, code.Length - sl.Pc)));
                        GD.Print($"  ACTIVE e={ei} s={sl.Script} p={sl.Priority} pc=0x{sl.Pc:x4} cnt={sl.Counter} pos=({ep2.X>>16},{ep2.Y>>16},{ep2.Z>>16}) f0=0x{ent.Flags0:x} f4=0x{ent.Flags4:x} bytes={hex}");
                    }
            }
            for (int ei = 0; ei < field.Interpreter.Entities.Length; ei++)
            {
                var ent = field.Interpreter.Entities[ei];
                var ep2 = field.ActorPosition(ei);
                int live = 0;
                for (int si = 0; si < ent.Slots.Length; si++) if (!ent.Slots[si].IsFree) live++;
                GD.Print($"  ENT e={ei} pos=({ep2.X>>16},{ep2.Y>>16},{ep2.Z>>16}) f0=0x{ent.Flags0:x} f4=0x{ent.Flags4:x} of=0x{ent.ObjectFlags:x} live={live} pc=0x{ent.Pc:x4}");
            }
            {
                var lv = field.Interpreter.Variables;
                string vars30 = "";
                for (int v = 0x30; v <= 0x40; v++) vars30 += v.ToString("x") + "=" + lv.Read(v, false) + " ";
                GD.Print("  VARS " + vars30);
                string vars40 = "";
                for (int v = 0x400; v <= 0x40a; v++) vars40 += v.ToString("x") + "=" + lv.Read(v, false) + " ";
                for (int v = 0x414; v <= 0x446; v++) vars40 += v.ToString("x") + "=" + lv.Read(v, false) + " ";
                GD.Print("  VARS40 " + vars40);
                var fld = field.Interpreter;
                for (int ei = 0; ei < fld.Entities.Length; ei++)
                {
                    var ent = fld.Entities[ei];
                    var live = "";
                    var where = "";
                    if (field.TryActorPosition(ei, out var epos))
                    {
                        var eact = field.Actor(ei);
                        int el = field.ActorLayer(ei);
                        where = $" at=({epos.X >> 16},{epos.Y >> 16},{epos.Z >> 16}) mat={eact.Material:x8} tri=L{el}:T{(el >= 0 && el < eact.Triangles.Length ? eact.Triangles[el] : -1)}";
                    }
                    for (int si = 0; si < ent.Slots.Length; si++)
                        if (!ent.Slots[si].IsFree) live += $" s{si}pc=0x{ent.Slots[si].Pc:x4}s{ent.Slots[si].Script}/p{ent.Slots[si].Priority}";
                    if (live != "" || where != "")
                        GD.Print($"  SLOT e={ei} pc=0x{ent.Pc:x4}{where}{live}");
                }
            }
            QueueShot($"stall_s{_stepIndex}_f{field.FieldId}", 0);
            SavePendingShot();
            _done = true;
            GetTree().Quit(2);
            return;
        }

        // Always advance open dialogue windows with Confirm
        if (AnyDialogueOpen(field))
        {
            int pad = (_totalTicks % 4) < 2 ? 0x0020 : 0;
            Process(field, pad);
            return;
        }

        // Skip meta tokens (nav, direct, dash, ep, save)
        while (_stepIndex < _routeEnd)
        {
            var parts = _steps[_stepIndex].Split(':');
            if (!int.TryParse(parts[0], out int stepField))
            {
                AdvanceStep("non-numeric");
                continue;
            }
            if (stepField != field.FieldId)
            {
                // Waiting for cutscene/script to change field (e.g. Field 4 -> Field 14)
                int pad = (_totalTicks % 8) < 2 ? 0x0020 : 0;
                Process(field, pad);
                return;
            }
            if (parts.Length >= 2 && (parts[1] is "nav" or "direct" or "dash" or "ep" or "save"))
            {
                if (parts[1] == "nav") _navMode = true;
                else if (parts[1] == "direct") _navMode = false;
                AdvanceStep("meta-" + parts[1]);
                continue;
            }
            if (parts.Length >= 2 && parts[1] == "pass")
            {
                int pad = (_totalTicks % 8) < 2 ? 0x0020 : 0;
                Process(field, pad);
                return;
            }

            int playerIdx = field.ControlledActor;
            if (playerIdx < 0 || playerIdx >= field.Interpreter.Entities.Length)
            {
                Process(field, (_totalTicks % 8) < 2 ? 0x0020 : 0);
                return;
            }
            var pPos = field.ActorPosition(playerIdx);
            int px = pPos.X >> 16, pz = pPos.Z >> 16;
            _stepPlayerX = px; _stepPlayerZ = pz;
            TraceState(field, playerIdx);

            // Actor interaction: aN:t or aN:c
            if (parts.Length >= 2 && parts[1].StartsWith("a", StringComparison.Ordinal) && int.TryParse(parts[1][1..], out int actorId))
            {
                bool talk = parts.Length >= 3 && parts[2] == "t";
                bool contact = parts.Length >= 3 && parts[2] == "c";
                bool changesField = _stepIndex + 1 < _routeEnd && !_steps[_stepIndex + 1].StartsWith(field.FieldId + ":", StringComparison.Ordinal);
                if (!changesField && _interaction.Observe(field.Interpreter, _stepIndex, actorId, menuOpen: false, contact: contact))
                {
                    AdvanceStep($"actor-{actorId}-done");
                    continue;
                }
                var aPos = field.ActorPosition(actorId);
                int ax = aPos.X >> 16, az = aPos.Z >> 16;
                var words = field.Actor(actorId);
                // The actor's talk point (its position plus its forward words +0x60 / +0x64, 8008399c): where a player
                // faces a door or a person to talk, and the goal the recording driver's approach plans to.
                int talkX = ax + words.ForwardX, talkZ = az + words.ForwardZ;
                bool isRound = (field.Interpreter.Entities[actorId].Flags0 & 0x2000) == 0;
                // A round body is reached within its own radius and the controlled actor's, plus a margin (the recording
                // driver's arrival), a box at its native rim (RouteFieldTalk.BoxReached).
                int arrival = isRound ? Math.Max(8, (int)(field.Actor(playerIdx).Radius + words.Radius + 24)) : 0;
                double ddx = talkX - px, ddz = talkZ - pz;
                bool inReach = isRound
                    ? ddx * ddx + ddz * ddz < (double)arrival * arrival
                    : RouteFieldTalk.BoxReached(field, actorId, field.ActorPosition(playerIdx));
                if (inReach)
                {
                    _talkTicks++;
                    int fx = talkX - px, fz = talkZ - pz;
                    int steer = FieldSteerPad(field, fx != 0 || fz != 0 ? fx : ax - px, fx != 0 || fz != 0 ? fz : az - pz, false, int.MinValue, 0, run: false);
                    int pad = talk && (_talkTicks % 4) < 2 ? (steer | 0x0020) : steer;
                    Process(field, pad);
                    // Wait for RouteFieldInteraction.Observe to confirm the actor's Talk slot ran and finished
                    return;
                }
                int aDistSq = (ax - px) * (ax - px) + (az - pz) * (az - pz);
                if (aDistSq < _bestDistSq - 64) { _bestDistSq = aDistSq; _noProgressTicks = 0; }
                else if (field.PlayerControlTicked) _noProgressTicks++;
                bool aSteep = (field.Actor(playerIdx).Material & 0x400000) != 0;
                bool aJump = aSteep ? (_stepTicks % 12) < 4 : (_noProgressTicks >= 90 && (_noProgressTicks % 30) < 2);
                // The recording driver's actor approach (ValidateDiscOpening.NavigateAim): the planner's way to the
                // actor, with the actor's kind as the goal so the plan aims at its talk point. The planner keeps the
                // retail's stops (the movement classes, 0x800000, and a steep triangle more than ten units above the
                // body), so the path goes down a steep slope the body slides (80082620) and around the walls the walk
                // refuses; a plain walk into the cliff drops the body into the gap below it.
                var (wx, wz) = _navMode ? ActorPlan(field, playerIdx, actorId, talkX, talkZ, talk) : (talkX, talkZ);
                if ((++_navTrace % 30) == 0)
                    GD.Print($"AVATAR step={_stepIndex} actor={actorId} at=({px},{pz}) aim=({wx},{wz}) goal=({talkX},{talkZ}) note={RouteNavigation.NavNote} path={RouteNavigation.NavPathTriangles}");
                // The recording driver's steering: the direction button whose walk the field's walk surface admits, so a
                // blocked aim does not grind the body into a wall.
                var ways = RouteNavigation.CameraWays(field);
                string? aSteer = RouteNavigation.NavigationDirection(field.Walkmesh, field, field.Interpreter,
                    field.ActorPosition(playerIdx), ways, wx - px, wz - pz, _noProgressTicks);
                int aPad = aSteer != null && !RouteNavigation.NavWait ? RouteNavigation.PadMask(aSteer) : 0;
                if (aPad == 0) aPad = FieldSteerPad(field, wx - px, wz - pz, aJump || RouteNavigation.NavJump, aSteep ? int.MinValue : px, pz);
                else if (aJump || RouteNavigation.NavJump) aPad |= 0x0080;
                Process(field, aPad);
                return;
            }

            // Trigger quad: qN
            if (parts.Length >= 2 && parts[1].StartsWith("q", StringComparison.Ordinal) && int.TryParse(parts[1][1..], out int quad))
            {
                var (qx, qz) = TriggerCenter(field.TriggerBlock, quad);
                if (_stepFrames <= 1)
                {
                    var tb = field.TriggerBlock;
                    string corners = "";
                    for (int c = 0; c < 4; c++)
                    {
                        int at = quad * 24 + c * 6;
                        if (at + 6 > tb.Length) break;
                        corners += $"({BinaryPrimitives.ReadInt16LittleEndian(tb.AsSpan(at))},{BinaryPrimitives.ReadInt16LittleEndian(tb.AsSpan(at + 2))},{BinaryPrimitives.ReadInt16LittleEndian(tb.AsSpan(at + 4))})";
                    }
                    GD.Print($"QSTEP step={_stepIndex} quad={quad} center=({qx},{qz}) corners={corners} player=({px},{pz}) in={field.Interpreter.InsideTriggerQuad(quad)}");
                }
                int qDistSq = (qx - px) * (qx - px) + (qz - pz) * (qz - pz);
                if (qDistSq < _bestDistSq - 64) { _bestDistSq = qDistSq; _noProgressTicks = 0; }
                else if (field.PlayerControlTicked) _noProgressTicks++;
                bool qSteep = (field.Actor(playerIdx).Material & 0x400000) != 0;
                // The recording driver's planner: the next point to walk to, the trigger goal it resolved and
                // whether the player has to jump for it.
                // The triangles the plan steps on next decide the jump: a steep one is crossed with the jump
                // held, because the airborne walk does not test the slope height (8007c694 against 8007bef4)
                // and the jump carries the body over the wall the grounded walk refuses.
                bool qPlanSteep = RouteNavigation.NavSteep;
                var plan = NavigationAim(field, playerIdx, qx, qz, quad);
                if (plan.Goal is { } goal) { qx = goal.X; qz = goal.Z; }
                int wx = plan.Point is { } point ? (int)point.X : qx;
                int wz = plan.Point is { } spot ? (int)spot.Z : qz;
                // The jump is the step ONTO a slope, not the climb up it. The ordinary hop is refused on a
                // 0x400000 material (8009f6a8: the current triangle's flag), so the body leaves the floor with
                // it and the airborne walk (8007c694, no slope test) carries it onto the face. The body does not
                // stay there: retail slides every actor down a steep face (80082620, whose gate 0x41000 is the
                // held height or the falling flag, not the controlled actor's 0x4000), and the stopped bit the
                // slide sets makes the walk take the slide's velocity instead of the direction. A face is a way
                // down, never a way up.
                // The hop onto a slope: the body leaves the floor with the jump and the airborne walk (8007c694,
                // no slope test) carries it over the wall the grounded walk refuses (8007bef4). The button is
                // pressed only while the body stands on the ground: the hop's press edge then starts a fresh
                // jump every time the body lands, so the body hops along the rim until one hop lands it on the
                // face (the airborne landing refuses a surface above the feet, so the hop has to reach the rim
                // from far enough back).
                bool qGrounded = (field.Interpreter.Entities[playerIdx].Flags0 & 0x1800) == 0;
                // The distance from the body to the rim it has to step onto (the planner's shared edge of the
                // path's first triangle and the steep one after it).
                double rimDist = double.MaxValue;
                if (RouteNavigation.NavRimValid)
                {
                    var rim = RouteNavigation.NavRim;
                    double ex = rim.X1 - rim.X0, ez = rim.Z1 - rim.Z0;
                    double len2 = ex * ex + ez * ez;
                    double along = len2 > 0 ? ((px - rim.X0) * ex + (pz - rim.Z0) * ez) / len2 : 0;
                    if (along < 0) along = 0; else if (along > 1) along = 1;
                    double cx = rim.X0 + along * ex, cz = rim.Z0 + along * ez;
                    rimDist = Math.Sqrt((px - cx) * (px - cx) + (pz - cz) * (pz - cz));
                }
                // The hop onto a face has to start a few units before the rim: the body's own step is six units and
                // the face rises about nine units a unit, so a hop from the rim itself lands tens of units up the
                // face, above the apex's feet, and the airborne landing refuses it (8007c694). The body must not hop
                // while it is still far from the rim either: while it jumps, 80082fc0 gives the model the jump's
                // speed (and none at all once it stands on the ground again), so the body cannot walk the last
                // stretch to the rim and only bounces where it stands.
                bool qJump = !qSteep && qGrounded && (RouteNavigation.NavJump || qPlanSteep)
                    && rimDist >= 2 && rimDist <= 6;
                if (!qJump && !qSteep && qGrounded && _noProgressTicks >= 90 && (_noProgressTicks % 30) < 2) qJump = true;
                // The slope jump (800adb02 past 0x20 with 0x80 held, 8009f6a8) is the only jump a body on a steep
                // triangle may make: the ordinary hop is refused there (8009f6a8 tests the material's 0x400000
                // bit) and the slope jump needs the button HELD, because the still counter (800adb02) counts the
                // frames the body stood still on the face. So a body already on a face holds the button down
                // (the held state, not a fresh press edge) while the hop onto the face keeps its press edge.
                bool qSlope = qSteep;
                // The body walks the last stretch to the rim: the run stride is eight units and the hop's own step is
                // six, so a fast approach can step over the window the hop has to start in (two to six units before the
                // rim, the face rising about nine units a unit).
                bool qNearRim = RouteNavigation.NavRimValid && rimDist < 30;
                // The recording driver's steering: the direction button whose walk the field's walk surface admits, so a
                // blocked aim does not grind the body into a wall or an impassable slope. A WAIT (a portal crossing whose
                // stride the runtime cannot predict) must not freeze the body: the recording driver played its recorded
                // input there, and the verifier steers straight on instead.
                var ways = RouteNavigation.CameraWays(field);
                string? steer = RouteNavigation.NavigationDirection(field.Walkmesh, field, field.Interpreter,
                    field.ActorPosition(playerIdx), ways, wx - px, wz - pz, _noProgressTicks);
                int pad = steer != null && !RouteNavigation.NavWait ? RouteNavigation.PadMask(steer) : 0;
                if (pad == 0)
                    pad = FieldSteerPad(field, wx - px, wz - pz, qJump && qGrounded, qSteep ? int.MinValue : px, pz, run: !qSteep && !qNearRim);
                else
                {
                    if (!qSteep && !qPlanSteep && !qNearRim) pad |= 0x0040; // Cross (run): a steep surface refuses the run stride.
                    if ((qJump || qSlope) && qGrounded) pad |= 0x0080; // Square (jump): held on a slope, a press edge elsewhere.
                }
                if ((++_navTrace % 10) == 0)
                    GD.Print($"NAV step={_stepIndex} quad={quad} aim=({wx},{wz}) steer={steer} jump={qJump} slope={qSlope} rim={rimDist:0} at=({px},{pz}) mat={field.Actor(playerIdx).Material:x8} still={field.Interpreter.StillFrames} note={RouteNavigation.NavNote}");
                // The jump is the only control a steep triangle answers: watch its bits (8009f6a8).
                uint jumpFlags = field.Interpreter.Entities[playerIdx].Flags0 & 0x1800;
                if (jumpFlags != _lastJumpFlags)
                {
                    GD.Print($"JUMP step={_stepIndex} flags={jumpFlags:x4} at=({px},{pz}) mat={field.Actor(playerIdx).Material:x8} still={field.Interpreter.StillFrames} launch={field.State.Launch.Enabled} pad=0x{pad:x4}");
                    _lastJumpFlags = jumpFlags;
                }
                Process(field, pad);
                return;
            }

            // Coordinate waypoint: X:Z[:tolN][:j][:t][:hHHH][:dDD][:pPP]
            if (parts.Length >= 3 && int.TryParse(parts[1], out int tx) && int.TryParse(parts[2], out int tz))
            {
                int tol = 10, hopHeading = -1, hopDur = 55, hopPre = 0;
                bool explicitTol = false, explicitDur = false, jump = false, talk = false;
                for (int k = 3; k < parts.Length; k++)
                {
                    if (parts[k] == "j") jump = true;
                    else if (parts[k] == "t") talk = true;
                    else if (parts[k].StartsWith("tol", StringComparison.Ordinal) && int.TryParse(parts[k][3..], out int t)) { tol = t; explicitTol = true; }
                    else if (parts[k].StartsWith("h", StringComparison.Ordinal) && int.TryParse(parts[k][1..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int hh)) hopHeading = hh & 0xfff;
                    else if (parts[k].StartsWith("d", StringComparison.Ordinal) && int.TryParse(parts[k][1..], out int dd)) { hopDur = dd; explicitDur = true; }
                    else if (parts[k].StartsWith("p", StringComparison.Ordinal) && int.TryParse(parts[k][1..], out int pp)) hopPre = pp;
                }
                int effTol = (!explicitTol && hopHeading < 0 && _stepTicks > 600) ? 18 : tol;
                int dx = tx - px, dz = tz - pz;
                int distSq = dx * dx + dz * dz;
                if (hopHeading >= 0 && (_hopTicks > 0 || distSq <= effTol * effTol))
                {
                    _hopTicks++;
                    bool onSteep = (field.Actor(playerIdx).Material & 0x400000) != 0;
                    if (_hopTicks >= (hopPre + hopDur) * 2 && (explicitDur || !onSteep || _hopTicks >= 240)) { AdvanceStep($"coord-hop({tx},{tz})"); continue; }
                    double rad = hopHeading * (Math.PI * 2.0 / 4096.0);
                    int hdx = (int)(Math.Cos(rad) * 100), hdz = (int)(-Math.Sin(rad) * 100);
                    if (explicitDur && _stepIndex + 1 < _routeEnd)
                    {
                        var np = _steps[_stepIndex + 1].Split(':');
                        if (np.Length >= 3 && int.TryParse(np[0], out int nf) && nf == field.FieldId && int.TryParse(np[1], out int ntx) && int.TryParse(np[2], out int ntz))
                        {
                            int ndx = ntx - px, ndz = ntz - pz;
                            if (ndx * hdx + ndz * hdz > 0) { hdx = ndx; hdz = ndz; }
                        }
                    }
                    bool doJump = explicitDur
                        ? (_hopTicks >= hopPre * 2 && _hopTicks < (hopPre + 4) * 2)
                        : (_hopTicks >= hopPre * 2 && ((_hopTicks - hopPre * 2) % 16) < 4);
                    Process(field, FieldSteerPad(field, hdx, hdz, doJump, int.MinValue, 0, run: true));
                    return;
                }
                if (distSq <= effTol * effTol)
                {
                    if (talk)
                    {
                        if (_talked) { AdvanceStep("coord-talk-done"); continue; }
                        _talkTicks++;
                        Process(field, (_talkTicks % 4) < 2 ? 0x0020 : 0);
                        if (_talkTicks > 40) AdvanceStep("coord-talk");
                        return;
                    }
                    AdvanceStep($"coord({tx},{tz})");
                    continue;
                }
                if (distSq < _bestDistSq - 64) { _bestDistSq = distSq; _noProgressTicks = 0; _hopTicks = 0; }
                else if (field.PlayerControlTicked) _noProgressTicks++;
                if (!talk && !jump && _noProgressTicks >= 120 && _stepIndex + 1 < _routeEnd)
                {
                    // The point stands on no body layer (every surface under it refuses the walk): the recording aimed
                    // at it and turned at the wall; the player stopped this near it has done the same.
                    if (distSq <= 48 * 48 && !Standable(field, tx, tz))
                    {
                        AdvanceStep($"skip-blocked({tx},{tz})");
                        continue;
                    }
                    var np = _steps[_stepIndex + 1].Split(':');
                    if (np.Length >= 3 && int.TryParse(np[0], out int nf) && nf == field.FieldId
                        && int.TryParse(np[1], out int ntx) && int.TryParse(np[2], out int ntz))
                    {
                        int ndx = ntx - px, ndz = ntz - pz;
                        if (distSq <= 120 * 120 && ndx * ndx + ndz * ndz <= distSq)
                        {
                            AdvanceStep($"skip-passed({tx},{tz})");
                            continue;
                        }
                    }
                    // The next step talks to an actor whose collision stops the player short of this point: the actor
                    // step approaches it from here.
                    else if (np.Length >= 2 && int.TryParse(np[0], out int af) && af == field.FieldId && np[1].StartsWith("a", StringComparison.Ordinal)
                        && distSq <= 120 * 120)
                    {
                        AdvanceStep($"skip-to-actor({tx},{tz})");
                        continue;
                    }
                }
                uint pMat = (uint)field.Actor(playerIdx).Material;
                bool steep = (pMat & 0x400000) != 0;
                bool wantJump = (jump || steep) ? (_stepTicks % 8) < 2 : (RouteNavigation.NavJump || (_noProgressTicks >= 90 && (_noProgressTicks % 30) < 2));
                bool useNav = !jump && (_navMode || distSq > 120 * 120) && distSq > 32 * 32;
                var (wx, wz) = useNav ? NavigationPoint(field, playerIdx, tx, tz) : (tx, tz);
                // A near point is steered at directly; when that stops gaining (a steep face or a wall between) and the
                // planner knows a way to the point itself, that way is walked.
                if (!useNav && !jump && _noProgressTicks >= 60 && distSq > 32 * 32)
                {
                    var plan = NavigationPoint(field, playerIdx, tx, tz);
                    if (RouteNavigation.NavReached) { (wx, wz) = plan; useNav = true; }
                }
                if (_traceEvery > 0 && useNav && _stepTicks % 30 == 0)
                    GD.Print($"COORD step={_stepIndex} aim=({wx},{wz}) goal=({tx},{tz}) at=({px},{pz}) L{field.ActorLayer(playerIdx)} note={RouteNavigation.NavNote} path={RouteNavigation.NavPathTriangles}");
                int steerDx = wx - px, steerDz = wz - pz;
                if ((pMat & 0x8000) != 0 && field.State.SurfacePushScale != 0 && (steerDx != 0 || steerDz != 0))
                {
                    int pushH = (field.OverlayHalf(unchecked((int)0x800adfa8) + ((int)(pMat >> 10) & 0xe)) + (field.State.SurfacePushHeading & 0xffff)) & 0xfff;
                    double pr = pushH * (Math.PI * 2.0 / 4096.0);
                    double len = Math.Max(1.0, Math.Sqrt((double)steerDx * steerDx + (double)steerDz * steerDz));
                    double nx = steerDx / len * 64.0 - Math.Cos(pr) * 48.0;
                    double nz = steerDz / len * 64.0 + Math.Sin(pr) * 48.0;
                    steerDx = (int)Math.Round(nx); steerDz = (int)Math.Round(nz);
                }
                int pad = FieldSteerPad(field, steerDx, steerDz, wantJump, (steep || (!_navMode && _noProgressTicks < 60)) ? int.MinValue : px, pz, run: !steep);
                Process(field, pad);
                return;
            }

            // Heading step: heading:AAA:TICKS[:run][:jump]
            if (parts.Length >= 4 && parts[1] == "heading" && int.TryParse(parts[3], out int hTicks))
            {
                if (field.PlayerControlTicked) _hopTicks++;
                if (_stepFrames >= hTicks) { AdvanceStep("heading"); continue; }
                int heading = int.Parse(parts[2], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                double rad = heading * (Math.PI * 2.0 / 4096.0);
                int dx = (int)(Math.Cos(rad) * 100);
                int dz = (int)(-Math.Sin(rad) * 100);
                bool run = Array.IndexOf(parts, "run") >= 0;
                bool jump = Array.IndexOf(parts, "jump") >= 0;
                // Break exact 22.5 deg ties by alternating ±1/32 turn so heading walks true instead of veering 22.5 deg off-axis
                int jitter = ((_hopTicks & 2) == 0) ? 16 : -16;
                double rad2 = ((heading + jitter) & 0xfff) * (Math.PI * 2.0 / 4096.0);
                dx = (int)(Math.Cos(rad2) * 100); dz = (int)(-Math.Sin(rad2) * 100);
                // The recording driver held the step's buttons for the whole step, so a :jump step keeps the jump
                // button down (the press edge fires once, and retail jumps again from a steep triangle the actor
                // stands on). A player who runs into a wall does not hop at it: the hop needs a press edge and the
                // body would only bounce where it stands, so a step without :jump keeps its direction.
                Process(field, FieldSteerPad(field, dx, dz, jump, int.MinValue, 0, run: run));
                return;
            }

            // Pad step: pad:BUTTONS:TICKS
            if (parts.Length >= 4 && parts[1] == "pad" && int.TryParse(parts[3], out int pTicks))
            {
                if (_stepFrames >= pTicks) { AdvanceStep("pad"); continue; }
                Process(field, PadMask(parts[2]));
                return;
            }

            AdvanceStep("skip-" + parts[1]);
        }
        Process(field, 0);
    }

    private static (int X, int Z) WalkmeshNextWaypoint(PortableFieldStage field, int px, int pz, int tx, int tz)
    {
        var mesh = field.Walkmesh;
        int playerIdx = field.ControlledActor;
        if (mesh == null || playerIdx < 0 || mesh.Layers.Length == 0) return (tx, tz);
        int layerCount = mesh.Layers.Length;
        int layerIdx = field.ActorLayer(playerIdx);
        if ((uint)layerIdx >= (uint)layerCount) layerIdx = 0;

        uint classes = (field.Interpreter.Entities[playerIdx].Flags0 >> 8) & 7;
        var layerBase = new int[layerCount + 1];
        for (int l = 0; l < layerCount; l++) layerBase[l + 1] = layerBase[l] + mesh.Layers[l].Triangles.Length;
        int totalTris = layerBase[layerCount];
        if (totalTris == 0) return (tx, tz);

        bool Passable(int l, int ti, bool allowSteep = false)
        {
            var lay = mesh.Layers[l];
            var tris = lay.Triangles;
            if ((uint)ti >= (uint)tris.Length) return false;
            uint mat = mesh.Materials[tris[ti].Material];
            if ((mat & 0x800000) != 0 || (classes & (mat >> 5)) != 0) return false;
            if (!allowSteep)
            {
                if ((mat & 0x400000) != 0) return false;
                var t = tris[ti];
                var v = lay.Vertices;
                double ax = v[t.B * 3] - v[t.A * 3], ay = v[t.B * 3 + 1] - v[t.A * 3 + 1], az = v[t.B * 3 + 2] - v[t.A * 3 + 2];
                double bx = v[t.C * 3] - v[t.A * 3], by = v[t.C * 3 + 1] - v[t.A * 3 + 1], bz = v[t.C * 3 + 2] - v[t.A * 3 + 2];
                double nx = ay * bz - az * by, ny = az * bx - ax * bz, nz = ax * by - ay * bx;
                double len = Math.Sqrt(nx * nx + ny * ny + nz * nz);
                if (len > 1e-3 && Math.Abs(ny) / len < 0.85) return false;
            }
            return true;
        }
        (int X, int Y, int Z) Center3(int l, int ti)
        {
            var lay = mesh.Layers[l];
            var t = lay.Triangles[ti];
            var v = lay.Vertices;
            return ((v[t.A * 3] + v[t.B * 3] + v[t.C * 3]) / 3,
                    (v[t.A * 3 + 1] + v[t.B * 3 + 1] + v[t.C * 3 + 1]) / 3,
                    (v[t.A * 3 + 2] + v[t.B * 3 + 2] + v[t.C * 3 + 2]) / 3);
        }
        int NearestPassableOnLayer(int l, int x, int z)
        {
            var tris = mesh.Layers[l].Triangles;
            int best = -1; long bestD = long.MaxValue;
            for (int i = 0; i < tris.Length; i++)
            {
                if (!Passable(l, i, allowSteep: true)) continue;
                var c = Center3(l, i);
                long d = (long)(c.X - x) * (c.X - x) + (long)(c.Z - z) * (c.Z - z);
                if (d < bestD) { bestD = d; best = i; }
            }
            return best;
        }

        int startTri = field.Actor(playerIdx).Triangles[layerIdx];
        if (!Passable(layerIdx, startTri, allowSteep: true)) startTri = mesh.Layers[layerIdx].Surface(px, pz, out _);
        if (!Passable(layerIdx, startTri, allowSteep: true)) startTri = NearestPassableOnLayer(layerIdx, px, pz);
        if (startTri < 0) return (tx, tz);
        int start = layerBase[layerIdx] + startTri;

        var goals = new HashSet<int>();
        int goalL = -1, goalTri = -1;
        for (int l = 0; l < layerCount; l++)
        {
            int hit = mesh.Layers[l].Surface(tx, tz, out _);
            if (hit >= 0 && Passable(l, hit, allowSteep: true))
            {
                goals.Add(layerBase[l] + hit);
                if (goalTri < 0) { goalL = l; goalTri = hit; }
            }
        }
        if (goals.Count == 0)
        {
            long bestD = long.MaxValue;
            for (int l = 0; l < layerCount; l++)
            {
                int cand = NearestPassableOnLayer(l, tx, tz);
                if (cand < 0) continue;
                var c = Center3(l, cand);
                long d = (long)(c.X - tx) * (c.X - tx) + (long)(c.Z - tz) * (c.Z - tz);
                if (d < bestD) { bestD = d; goalL = l; goalTri = cand; }
            }
            if (goalTri >= 0) goals.Add(layerBase[goalL] + goalTri);
        }
        if (goals.Count == 0) return (tx, tz);
        int goal = layerBase[goalL] + goalTri;
        if (goals.Contains(start)) return (tx, tz);

        var obstacles = new List<(int X, int Z, int R)>();
        var pY = (short)(field.ActorPosition(playerIdx).Y >> 16);
        for (int ai = 0; ai < field.Interpreter.Entities.Length; ai++)
        {
            if (ai == playerIdx) continue;
            var ent = field.Interpreter.Entities[ai];
            if ((ent.Flags0 & 0x2081) != 0 || (ent.Flags4 & 0x800000) != 0) continue;
            if (!field.TryActorPosition(ai, out var ap)) continue;
            int ay = (short)(ap.Y >> 16);
            if (Math.Abs(ay - pY) > 96) continue;
            var ab = field.Actor(ai);
            int rad = Math.Max(24, Math.Max((int)ab.Radius, Math.Max((int)ab.Width, (int)ab.Depth)));
            if (rad > 160) continue;
            obstacles.Add(((short)(ap.X >> 16), (short)(ap.Z >> 16), rad + 18));
        }

        var prev = new int[totalTris];
        var gCost = new float[totalTris];
        var pq = new PriorityQueue<int, float>();
        var gc = Center3(goalL, goalTri);
        bool found = false;

        int NodeLayer(int node)
        {
            for (int l = 0; l < layerCount; l++)
                if (node < layerBase[l + 1]) return l;
            return layerCount - 1;
        }

        int bestReached = start;
        float bestH = float.MaxValue;
        for (int pass = 0; pass < 2 && !found; pass++)
        {
            bool allowSteep = pass == 1;
            Array.Fill(prev, -1);
            Array.Fill(gCost, float.MaxValue);
            pq.Clear();
            gCost[start] = 0f;
            pq.Enqueue(start, 0f);
            bestReached = start;
            bestH = float.MaxValue;
            while (pq.Count > 0)
            {
                int cur = pq.Dequeue();
                if (goals.Contains(cur)) { goal = cur; found = true; break; }
                int cl = NodeLayer(cur);
                int cti = cur - layerBase[cl];
                var lay = mesh.Layers[cl];
                var t = lay.Triangles[cti];
                var cc = Center3(cl, cti);
                float curH = (gc.X - cc.X) * (float)(gc.X - cc.X) + (gc.Z - cc.Z) * (float)(gc.Z - cc.Z);
                if (cur != start && curH < bestH) { bestH = curH; bestReached = cur; }

                // Intra-layer neighbors
                ReadOnlySpan<short> nbrs = [t.AB, t.BC, t.CA];
                for (int e = 0; e < 3; e++)
                {
                    int nbTri = nbrs[e];
                    if ((uint)nbTri >= (uint)lay.Triangles.Length) continue;
                    int nb = layerBase[cl] + nbTri;
                    if (!goals.Contains(nb) && !Passable(cl, nbTri, allowSteep)) continue;
                    var nc = Center3(cl, nbTri);
                    if (Math.Abs(nc.Y - cc.Y) > (allowSteep ? 120 : 80)) continue;
                    float step = MathF.Sqrt((nc.X - cc.X) * (float)(nc.X - cc.X) + (nc.Z - cc.Z) * (float)(nc.Z - cc.Z));
                    if (!goals.Contains(nb))
                        foreach (var ob in obstacles)
                            if ((nc.X - ob.X) * (nc.X - ob.X) + (nc.Z - ob.Z) * (nc.Z - ob.Z) < ob.R * ob.R) { step += 500f; break; }
                    float ng = gCost[cur] + step;
                    if (ng < gCost[nb])
                    {
                        gCost[nb] = ng;
                        prev[nb] = cur;
                        pq.Enqueue(nb, ng + MathF.Sqrt((gc.X - nc.X) * (float)(gc.X - nc.X) + (gc.Z - nc.Z) * (float)(gc.Z - nc.Z)));
                    }
                }

                // Inter-layer transitions (bridges / catwalks)
                if (layerCount > 1)
                {
                    for (int ol = 0; ol < layerCount; ol++)
                    {
                        if (ol == cl) continue;
                        int otri = mesh.Layers[ol].Surface(cc.X, cc.Z, out int oy);
                        if (otri < 0) continue;
                        int nb = layerBase[ol] + otri;
                        if (!goals.Contains(nb) && !Passable(ol, otri, allowSteep)) continue;
                        if (Math.Abs(oy - cc.Y) > (allowSteep ? 64 : 16)) continue;
                        var nc = Center3(ol, otri);
                        float step = MathF.Sqrt((nc.X - cc.X) * (float)(nc.X - cc.X) + (nc.Z - cc.Z) * (float)(nc.Z - cc.Z)) + 4f;
                        float ng = gCost[cur] + step;
                        if (ng < gCost[nb])
                        {
                            gCost[nb] = ng;
                            prev[nb] = cur;
                            pq.Enqueue(nb, ng + MathF.Sqrt((gc.X - nc.X) * (float)(gc.X - nc.X) + (gc.Z - nc.Z) * (float)(gc.Z - nc.Z)));
                        }
                    }
                }
            }
        }
        if (!found) { if (bestReached == start) return (tx, tz); goal = bestReached; }

        var path = new List<int>();
        for (int cur = goal; cur != start && cur >= 0; cur = prev[cur]) path.Add(cur);
        if (path.Count == 0) return (tx, tz);
        for (int k = path.Count - 1; k >= 0; k--)
        {
            int node = path[k];
            if (node == goal) return (tx, tz);
            int nl = NodeLayer(node);
            int nTri = node - layerBase[nl];
            if (k == path.Count - 1 && nl == layerIdx)
            {
                var mid = SharedEdgeMidpoint(mesh.Layers[nl], startTri, nTri);
                if ((mid.X - px) * (mid.X - px) + (mid.Z - pz) * (mid.Z - pz) > 20 * 20)
                    return mid;
            }
            var nc = Center3(nl, nTri);
            if ((nc.X - px) * (nc.X - px) + (nc.Z - pz) * (nc.Z - pz) > 20 * 20)
                return (nc.X, nc.Z);
        }
        return (tx, tz);
    }

    private static (int X, int Z) SharedEdgeMidpoint(WalkmeshLayer layer, int from, int to)
    {
        var t = layer.Triangles[from];
        var v = layer.Vertices;
        if (t.AB == to) return ((v[t.A * 3] + v[t.B * 3]) / 2, (v[t.A * 3 + 2] + v[t.B * 3 + 2]) / 2);
        if (t.BC == to) return ((v[t.B * 3] + v[t.C * 3]) / 2, (v[t.B * 3 + 2] + v[t.C * 3 + 2]) / 2);
        if (t.CA == to) return ((v[t.C * 3] + v[t.A * 3]) / 2, (v[t.C * 3 + 2] + v[t.A * 3 + 2]) / 2);
        return TriCenter(layer, to);
    }

    private static (int X, int Z) TriCenter(WalkmeshLayer layer, int idx)
    {
        var t = layer.Triangles[idx];
        var v = layer.Vertices;
        return ((v[t.A * 3] + v[t.B * 3] + v[t.C * 3]) / 3, (v[t.A * 3 + 2] + v[t.B * 3 + 2] + v[t.C * 3 + 2]) / 3);
    }

    private static int NearestWalkableTri(WalkmeshLayer layer, int x, int z)
    {
        int best = -1; long bestD = long.MaxValue;
        for (int i = 0; i < layer.Triangles.Length; i++)
        {
            if (!layer.Triangles[i].Walkable) continue;
            var (cx, cz) = TriCenter(layer, i);
            long dx = cx - x, dz = cz - z;
            long d = dx * dx + dz * dz;
            if (d < bestD) { bestD = d; best = i; }
        }
        return best;
    }

    private static (int X, int Z) TriggerCenter(byte[] block, int quad)
    {
        int at = quad * 24;
        if (at + 24 > block.Length) return (0, 0);
        int x = 0, z = 0;
        for (int c = 0; c < 4; c++) { x += BinaryPrimitives.ReadInt16LittleEndian(block.AsSpan(at + c * 6, 2)); z += BinaryPrimitives.ReadInt16LittleEndian(block.AsSpan(at + c * 6 + 4, 2)); }
        return (x / 4, z / 4);
    }

    private static readonly int[] EightDpads = [0x1000, 0x3000, 0x2000, 0x6000, 0x4000, 0xc000, 0x8000, 0x9000];

    private static readonly int[] DetourBiases = [0, 0x300, -0x300, 0x500, -0x500, 0x700, -0x700, 0x800];


    private int UpdateStuckBias(int px, int pz)
    {
        if (_lastPx == int.MinValue) { _lastPx = px; _lastPz = pz; return 0; }
        _stuckTicks++;
        if (_stuckTicks % 24 == 0)
        {
            if (Math.Abs(px - _lastPx) + Math.Abs(pz - _lastPz) >= 12)
            {
                _lastPx = px; _lastPz = pz; _stuckTicks = 0; _detourIdx = 0;
                return 0;
            }
            _lastPx = px; _lastPz = pz;
            _detourIdx = (_detourIdx + 1) % DetourBiases.Length;
        }
        return DetourBiases[_detourIdx];
    }

    /// <summary>The pad word of a route "pad:BUTTONS" token (the recording driver's journal names).</summary>
    private static int PadMask(string buttons)
    {
        int mask = 0;
        foreach (string button in buttons.Split('+'))
            mask |= button switch
            {
                "none" => 0,
                "up" => 0x1000, "right" => 0x2000, "down" => 0x4000, "left" => 0x8000,
                "accept" => 0x0020, "cancel" => 0x0040, "jump" => 0x0080, "menu" => 0x0010,
                "l2" => 0x0001, "r2" => 0x0002, "start" => 0x0400, "select" => 0x0200,
                _ => 0,
            };
        return mask;
    }

    /// <summary>The last navigation plan: the point to walk to, the trigger goal it resolved and whether the player
    /// has to jump for it. The plan is refreshed every six driver ticks, the recording driver's cadence.</summary>
    private int _planTick = int.MinValue;
    private int _navTrace;
    private uint _lastJumpFlags;
    private (int X, int Z, int Quad) _planKey = (int.MinValue, int.MinValue, int.MinValue);
    private int _planStart = int.MinValue;
    private (double X, double Z)? _planPoint;
    private RouteFieldTrigger.Goal? _planGoal;

    private ((double X, double Z)? Point, RouteFieldTrigger.Goal? Goal) NavigationAim(PortableFieldStage field, int playerIdx, int gx, int gz, int quad)
    {
        // The plan is the body's own path, so it changes with the triangle the body stands on: a body that has just
        // landed on a face must not walk on with the aim of the floor it came from (it would step off the face).
        int start = field.Actor(playerIdx).Triangles[field.ActorLayer(playerIdx)];
        if (_planTick == int.MinValue || _totalTicks - _planTick >= 6 || _planKey != (gx, gz, quad) || _planStart != start)
        {
            _planTick = _totalTicks;
            _planKey = (gx, gz, quad);
            _planStart = start;
            var me = field.ActorPosition(playerIdx);
            _planPoint = RouteNavigation.NavigateAim(field.Walkmesh, field, field.Interpreter, me, gx, gz, quad, out _planGoal);
        }
        return (_planPoint, _planGoal);
    }

    private int _actorPlanTick = int.MinValue;
    private int _actorPlanKey = int.MinValue;
    private (int X, int Z) _actorPlanGoal;
    private (double X, double Z)? _actorPlanPoint;

    /// <summary>The recording driver's actor approach: the planner's way to the actor, with the actor's kind (a box or
    /// a round body) as the goal so the plan aims at its talk point (the actor's position plus its forward words).
    /// The plan is refreshed every six driver ticks, the recording driver's cadence; the goal itself when the planner
    /// knows no path.</summary>
    private (int X, int Z) ActorPlan(PortableFieldStage field, int playerIdx, int actorId, int ax, int az, bool talk)
    {
        if (_actorPlanTick == int.MinValue || _totalTicks - _actorPlanTick >= 6 || _actorPlanKey != actorId || _actorPlanGoal != (ax, az))
        {
            _actorPlanTick = _totalTicks; _actorPlanKey = actorId; _actorPlanGoal = (ax, az);
            var me = field.ActorPosition(playerIdx);
            bool box = (field.Interpreter.Entities[actorId].Flags0 & 0x2000) != 0;
            _actorPlanPoint = RouteNavigation.NavigateAim(field.Walkmesh, field, field.Interpreter, me, ax, az, -1, out _,
                talk && box ? actorId : -1, talk && !box ? actorId : -1);
        }
        return _actorPlanPoint is { } point ? ((int)point.X, (int)point.Z) : (ax, az);
    }

    /// <summary>The next point to walk to on the way to (tx, tz), or the point itself when no plan is known.</summary>
    /// <summary>Some body layer (all but the last, the camera's) has a walkable surface at (x, z).</summary>
    private static bool Standable(PortableFieldStage field, int x, int z)
    {
        if (field.Walkmesh is not { } mesh) return true;
        for (int l = 0; l < mesh.Layers.Length - 1; l++)
        {
            int t = mesh.Layers[l].Surface(x, z, out _);
            if (t >= 0 && mesh.Layers[l].Triangles[t].Walkable) return true;
        }
        return false;
    }

    private (int X, int Z) NavigationPoint(PortableFieldStage field, int playerIdx, int tx, int tz)
    {
        var plan = NavigationAim(field, playerIdx, tx, tz, -1);
        return plan.Point is { } point ? ((int)point.X, (int)point.Z) : (tx, tz);
    }

    private int FieldSteerPad(PortableFieldStage field, int dx, int dz, bool jump, int px = int.MinValue, int pz = int.MinValue, bool run = true)
    {
        int bias = (px != int.MinValue && field.PlayerControlTicked) ? UpdateStuckBias(px, pz) : 0;
        int wantedDir = ((-field.Ratan2(dz, dx)) + bias) & 0xfff;
        int table = field.AlternatePadDirections ? FieldInterpreter.AlternatePadDirections : FieldInterpreter.PadDirections;
        int bestPad = 0, bestErr = int.MaxValue;
        foreach (int dpad in EightDpads)
        {
            int baseDir = field.OverlayHalf(table + 2 * ((dpad >> 12) ^ 0xf));
            if ((baseDir & 0x8000) != 0) continue;
            int dir = (baseDir - field.State.Camera.ViewHeading) & 0xfff;
            int err = Math.Abs(((dir - wantedDir + 0x800) & 0xfff) - 0x800);
            if (err < bestErr) { bestErr = err; bestPad = dpad; }
        }
        int pad = bestPad | (run ? 0x0040 : 0); // Hold Cross (run)
        if (jump) pad |= 0x0080; // Square = jump
        return pad;
    }
}
