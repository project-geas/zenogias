// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using Xeno.Field;

namespace Xeno.Tests.FieldVm;

/// <summary>Interpreter core: scheduling (800a2030), synchronous startup (800a2e00), budgets, requests, variables, errors.</summary>
internal static class UnitTests
{
    private static int _failures, _passes;

    private sealed class PlainText : IFieldTextSource
    {
        public int FontLead => 0xff; public int FontNarrow => 0x80; public int FontTrail => 0; public int FontBase => 0x20;
        public TextCursor SystemMember(int member) => throw new NotSupportedException();
        public TextCursor Name(int slot) => throw new NotSupportedException();
        public int PartyName(int code) => throw new NotSupportedException();
        public int ItemName(int code) => throw new NotSupportedException();
        public ReadOnlySpan<byte> Glyph(int lead, int code) => throw new NotSupportedException();
    }

    /// <summary>The player's fill (not retail): a confirm while the page types writes the rest of it in one frame, through a
    /// 0f 00 pause, up to the page's key wait; after that confirm the text types one character a frame again.</summary>
    private static void ConfirmFillsThePage()
    {
        byte[] message = [0x41, 0x42, 0x43, 0x0f, 0x00, 0x20, 0x44, 0x45, 0x03, 0x46, 0x47, 0x00];
        var source = new PlainText(); var text = new FieldTextWindow();
        text.Initialise(0, 0, 0, 40, 3);
        text.Enqueue(new TextCursor(message, 0));
        text.Frame(source);
        Check(text.LineColumns[0] == 2 && (text.Flags & 8) == 0, "fill: one character in the first frame");
        text.FillPage(); text.Frame(source);
        Check(text.LineColumns[0] == 10 && text.Stop == 3 && (text.Flags & 8) != 0 && !text.Filling, "fill: the page up to its key wait in one frame, through the pause");
        text.Confirm(); text.Frame(source);
        Check(text.LineColumns[0] == 12 && !text.Filling, "fill: one character a frame after the key wait");
        var plain = new FieldTextWindow(); plain.Initialise(0, 0, 0, 40, 3); plain.Enqueue(new TextCursor(message, 0));
        plain.Frame(source); plain.Frame(source);
        Check(plain.LineColumns[0] == 4, "fill: without it the text types one character a frame");
    }

    private static void Check(bool condition, string what)
    {
        if (condition) _passes++;
        else { _failures++; Console.WriteLine($"FAIL {what}"); }
    }

    /// <summary>A script file: bitmap (all signed unless listed), actors with entry tables, then code.</summary>
    private static (FieldInterpreter Vm, ScriptVariables Campaign, ScriptVariables Field) Build(int actors, Dictionary<(int Actor, int Slot), int> entries, byte[] code, IFieldHost? host = null, int[]? unsignedVars = null)
    {
        var file = new byte[FieldScript.EntryTable + actors * 64 + code.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(FieldScript.ActorCountOffset), (uint)actors);
        foreach (var ((actor, slot), pc) in entries) BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(FieldScript.EntryTable + (actor * 32 + slot) * 2), (ushort)pc);
        foreach (int variable in unsignedVars ?? []) file[(variable >> 6) * 4 + ((variable >> 1) & 31) / 8] |= (byte)(1 << (((variable >> 1) & 31) % 8));
        code.CopyTo(file, FieldScript.EntryTable + actors * 64);
        var campaign = new ScriptVariables(0, 0x400); var field = new ScriptVariables(0x400, 0x400);
        return (new FieldInterpreter(new FieldScript(file), new FieldVariableBank(campaign, field), host ?? new UnboundFieldHost()), campaign, field);
    }

    private static byte[] Code(params object[] parts)
    {
        var bytes = new List<byte>();
        foreach (var part in parts)
            switch (part)
            {
                case byte b: bytes.Add(b); break;
                case int i: bytes.Add((byte)i); break;
                case ushort w: bytes.Add((byte)w); bytes.Add((byte)(w >> 8)); break;
                default: throw new ArgumentException(part.ToString());
            }
        return bytes.ToArray();
    }
    private static ushort W(int value) => (ushort)value;

    public static int Run()
    {
        StartupRunsSynchronously();
        ConfirmFillsThePage();
        FrameBudgetIsEightInstructions();
        WaitEndsTheFrame();
        PriorityPreemptsAndResumes();
        BlockingRequestWaitsForCompletion();
        CallsNestAndReturn();
        RunawayStopsAt0x401();
        ScreenEffectOverZeroFrames();
        UnimplementedOpcodeNamesItself();
        DefaultDrawingOnlyWithoutOne();
        VariablesRouteToTheirOwners();
        SuspendedHostStopsTheFrame();
        MovieLoopPlaysTheRequest();
        MenuRerunSetsTheRerunWord();
        MenuRequestIsServedOnce();
        LoadScreenTailWritesTheRecord();
        MenuRidingFlagsMarkChangedSeats();
        BattlingRoundTrip();
        PartyOrganizationLeavesTheField();
        ParticleBankPastTheEighthWritesTheFollowingWords();
        RigPointOfAnEmptySlotIsTheClearedTranslation();
        Console.WriteLine($"unit tests: {_passes} passed, {_failures} failed");
        return _failures == 0 ? 0 : 1;
    }

    // 800a2f2c: entry 0 runs with budget 0xffff and the slot-ended flag clear: past 8 instructions and through yields.
    private static void StartupRunsSynchronously()
    {
        var code = new List<byte>();
        for (int i = 0; i < 20; i++) code.AddRange(Code(0x3c, W(0x400)));   // var 0x400 += 1
        code.AddRange(Code(0x26, W(0x8000)));                                  // WAIT 0 (yields, ignored at startup)
        code.AddRange(Code(0x3c, W(0x400), 0x00));
        var (vm, _, field) = Build(1, new() { [(0, 0)] = 0, [(0, 1)] = code.Count - 1 }, code.ToArray());
        vm.Start();
        Check(field.Read(0x400, false) == 21, "startup runs entry 0 to its end (21 increments across a yield)");
        Check(vm.Entities[0].Slots[0].IsFree, "startup leaves the slots free");
    }

    // 800a2488: actor 0's entry 3 runs again with 800adb8c set (da sets up no strips), then its record is put back.
    private static void MenuRerunSetsTheRerunWord()
    {
        var code = new List<byte>(Code(0x00));                                                    // entry 0: STOP
        int rerun = code.Count;
        code.AddRange(Code(0xda, W(576), W(128), W(32), W(64), W(4), W(576), W(0), W(0x0101)));   // da: a strip animation
        code.AddRange(Code(0x3c, W(0x400), 0x00));                                                // var 0x400 += 1, STOP
        var host = new UnboundFieldHost();
        var (vm, _, field) = Build(1, new() { [(0, 0)] = 0, [(0, 1)] = 0, [(0, 3)] = rerun }, code.ToArray(), host);
        vm.Start();
        vm.Entities[0].Slots[2].Priority = 3; vm.Entities[0].Pc = 0x1234;
        vm.Rerun();
        Check(field.Read(0x400, false) == 1, "the rerun runs actor 0's entry 3 to its end");
        Check(host.Pictures.Strips.Count == 0 && !host.Pictures.ScriptRerun, "da sets nothing up while 800adb8c is set, and the word is clear afterwards");
        Check(vm.Entities[0].Slots[2].Priority == 3 && vm.Entities[0].Pc == 0x1234, "actor 0's script record is put back (800a242c)");
    }

    // fe 59 raises request 4 and yields; fe 87 waits while 8004f350 is set; the service (800799d4) frees the windows in use,
    // reruns entry 3 and clears the words, after which fe 87 continues.
    private static void LoadScreenTailWritesTheRecord()
    {
        // The title's shape: fe 57, fe 87, then fe 83 8001 and 5b (field 490 0x00a9..0x00e3).
        var code = new List<byte>(Code(0x00));
        int main = code.Count;
        code.AddRange(Code(0xfe, 0x57, 0xfe, 0x87, 0xfe, 0x83, W(0x8001), 0x00));
        int rerun = code.Count; code.AddRange(Code(0x00));
        var host = new UnboundFieldHost();
        var (vm, campaign, _) = Build(1, new() { [(0, 0)] = 0, [(0, 1)] = main, [(0, 3)] = rerun }, code.ToArray(), host);
        vm.Start(); vm.Frame();
        Check(host.Menus.Request == FieldMenus.Load && host.Menus.Pending == 1, "fe 57 raises request 2 (module 7)");
        Check(FieldMenuDispatch.Begin(vm), "the load screen is served");
        host.ResultByte = 0; FieldMenuDispatch.End(vm);
        Check(campaign.Read(0x46, false) == 0 && campaign.Read(4, false) == 4 && host.Control.Field == 4 && host.Menus.ResumeField == 4 && host.Menus.ResumeEntry == 0 && host.Control.RecordFrozen,
            "New Game (80079ec4): variable 0x46 = 0, variable 4 = 4, 8004f34c = 4, +0x231a = 4, +0x2320 = 0, 800b02c8 = 1");
        vm.Frame(); vm.Frame();
        Check(host.Control.ModuleExit == 0 && host.Control.NextMode == 1 && host.Control.PlayerHold == -1, "fe 83 8001 clears 800adbd8 and names game mode 1 (800b0064), holding the player");
        // A loaded save: the record is the loaded campaign; +0x2320 = its variable 0x54 below field 0x400 (80079f88).
        var loaded = new SaveRecordResume { Field = 6, Entry = 9 };
        host.Menus.Resume = loaded; host.Menus.RecordVariable = variable => variable == 0x54 ? 3 : 0; host.Menus.Request = FieldMenus.Load; host.ResultByte = 2;
        FieldMenuDispatch.End(vm);
        Check(campaign.Read(0x46, false) == 2 && campaign.Read(4, false) == 6 && loaded.Entry == 3, "a loaded save (80079f20): variable 0x46 = 2, variable 4 = +0x231a, +0x2320 = the record's variable 0x54");
    }

    private static void MenuRequestIsServedOnce()
    {
        var code = new List<byte>(Code(0x00));                                                    // entry 0: STOP
        int main = code.Count;
        code.AddRange(Code(0xfe, 0x59, W(0x8000 | 7), 0xfe, 0x87, 0x3c, W(0x400), 0x00));          // merchant 7, wait, var 0x400 += 1
        int rerun = code.Count;
        code.AddRange(Code(0x3c, W(0x402), 0x00));                                                 // entry 3: var 0x402 += 1
        var host = new UnboundFieldHost();
        var (vm, _, field) = Build(1, new() { [(0, 0)] = 0, [(0, 1)] = main, [(0, 3)] = rerun }, code.ToArray(), host);
        vm.Start();
        vm.Frame();
        Check(host.Menus.Request == FieldMenus.Shop && host.Menus.Pending == 1 && host.Menus.Parameter == 7, "fe 59 raises request 4 with merchant 7 (800adb64, 8004f350, 80059171)");
        vm.Frame(); vm.Frame();
        Check(field.Read(0x400, false) == 0, "fe 87 waits while 8004f350 is set");
        host.DialogueWindows[1].Closing = 0;
        Check(FieldMenuDispatch.Begin(vm) && host.DialogueWindows[1].Closing == -1, "the service frees the dialogue windows in use (8007ffe8)");
        FieldMenuDispatch.End(vm);
        Check(field.Read(0x402, false) == 1 && host.Menus.Request == FieldMenus.None && host.Menus.Pending == 0, "after the merchant entry 3 reruns and the words are cleared (8007a3ec..8007a414)");
        vm.Frame();
        Check(field.Read(0x400, false) == 0, "fe 87 advances and still ends the frame (800b00c0 = 1)");
        vm.Frame();
        Check(field.Read(0x400, false) == 1, "fe 87 continues once the menu ended");
        host.Menus.Mode = 1; host.MenuDisabled = true;
        Check(!host.Menus.Button(0x10, host.MenuDisabled, true), "fe 50's switch refuses the menu button (800b21d0)");
        host.MenuDisabled = false;
        Check(host.Menus.Button(0x10, false, true) && host.Menus.Parameter == 1, "the button requests 0x80 with the fe 99 word as parameter (80078a90)");
        host.MenuDisabled = true;
        Check(!FieldMenuDispatch.Begin(vm) && host.Menus.Request == FieldMenus.None, "a button request is dropped when fe 50 disabled the menu meanwhile (80079a14)");
    }

    // 800ace24: the in-Gear bytes against the snapshot taken when the menu opened; in a field with party Gear graphics a
    // changed slot's member boards (800ad4d4) or leaves (800acfd0) its Gear, the Gear actor running (800ad978).
    private static void MenuRidingFlagsMarkChangedSeats()
    {
        var code = Code(0x00, 0x00);
        var host = new UnboundFieldHost();
        var (vm, _, _) = Build(2, new() { [(0, 0)] = 0, [(0, 3)] = 1, [(1, 0)] = 0 }, code, host);
        vm.Start();
        host.Menus.Request = FieldMenus.MainMenu; FieldMenuDispatch.Begin(vm);
        host.InGear[1] = true;
        FieldMenuDispatch.End(vm);
        Check(host.Menus.SeatsAtOpen[0] == 0 && host.Menus.SeatsAtOpen[1] == 1, "800ace24 marks the slot whose in-Gear byte changed");
        host.PartyGearGraphics = true; host.SetPartyActor(1, 0); vm.GearActors[1] = 1;
        host.Positions[0] = new(0x10000, 0, 0x20000); host.Positions[1] = default;
        host.Menus.Request = FieldMenus.MainMenu; FieldMenuDispatch.Begin(vm); host.InGear[1] = false;
        host.Calls.Clear(); FieldMenuDispatch.End(vm);
        Check(host.Calls.Contains("leave(1)") && host.DrawnObjects[0] == 1 && host.DrawnObjects[1] == 0, "a Gear field's changed slot leaves its Gear (800acfd0): the drawn objects are exchanged");
        host.Menus.Request = FieldMenus.MainMenu; FieldMenuDispatch.Begin(vm); host.InGear[1] = true;
        host.Calls.Clear(); FieldMenuDispatch.End(vm);
        Check(host.Calls.Contains("board(1)") && host.DrawnObjects[0] == 0 && host.DrawnObjects[1] == 1, "and a slot now riding boards it again (800ad4d4)");
    }

    // fe bf: the script waits behind fe 7f while the main loop leaves with reason 2 (800785e8..80078660); when the program
    // returns, field init's words let fe 7f go on (80077fc8.., 800707e8) and fe c0 reads the result byte 80050622.
    private static void BattlingRoundTrip()
    {
        var code = new List<byte>(Code(0x00));
        int main = code.Count;
        code.AddRange(Code(0xfe, 0xbf, W(0x8000), W(0x8000), W(0x8001), W(0x8002), W(0x8003), W(0x8004)));
        code.AddRange(Code(0xfe, 0x7f));
        code.AddRange(Code(0xfe, 0xc0, W(0x410), 0x00));
        var host = new UnboundFieldHost();
        var (vm, _, field) = Build(1, new() { [(0, 0)] = 0, [(0, 1)] = main }, code.ToArray(), host);
        vm.Start(); vm.Frame(); vm.Frame();
        Check(host.Calls.Contains("battling(0,0,1,2,3,4)") && host.Control.BattlingExit == 0 && host.Control.BattleRequested, "fe bf stores the six bytes, clears 800adbe8 and sets 800adb88");
        Check(host.Control.MainLoopExit(0, false) == 0 && host.Control.MainLoopExit(1, true) == 0, "the main loop stays on draw buffer 0 or while busy");
        Check(host.Control.MainLoopExit(1, false) == 2 && host.Control.BattlingEntries == 1, "and leaves with reason 2 otherwise, counting 8004f310");
        Check(field.Read(0x410, false) == 0, "fe 7f holds the script while the bout runs");
        host.BattlingResult = 0x82; host.Control.Restart(); vm.Frame(); vm.Frame();   // fe 7f ends the actor's frame either way
        Check(field.Read(0x410, false) == 0x82 && host.Control.BattlingExit == -1 && host.Control.MainLoopExit(1, false) == 0, "after the program, fe 7f goes on and fe c0 reads the result");
    }

    // Request 1 (fe 56): no rerun; the field is left for 8004f350's field at the entry fe 56 wrote (800adbec = 0).
    private static void PartyOrganizationLeavesTheField()
    {
        var code = new List<byte>(Code(0x00));
        int main = code.Count;
        code.AddRange(Code(0xfe, 0x56, W(0x8000 | 3), 0x00));
        var host = new UnboundFieldHost();
        var (vm, _, _) = Build(1, new() { [(0, 0)] = 0, [(0, 1)] = main, [(0, 3)] = 0 }, code.ToArray(), host);
        vm.Start(); vm.Frame();
        Check(host.Menus.Request == FieldMenus.PartyOrganization && host.Menus.ResumeEntry == 3 && vm.Get(2) == 3, "fe 56 raises request 1 with entry 3 (variable 2, +0x2320)");
        FieldMenuDispatch.Begin(vm); FieldMenuDispatch.End(vm);
        Check(host.Control.Exit == 0 && host.FieldChanges == 1 && host.Menus.Request == FieldMenus.None, "after party organisation the field leaves (800adbec = 0)");
    }

    // 800a2250: 800a1ec8(8) per actor per frame; entry 1 starts in slot 0 at priority 7.
    private static void FrameBudgetIsEightInstructions()
    {
        var code = Code(0x00, 0x3c, W(0x402), 0x01, W(1));                   // 0: STOP; 1: loop { var 0x402 += 1 }
        var (vm, _, field) = Build(1, new() { [(0, 0)] = 0, [(0, 1)] = 1 }, code);
        vm.Start();
        vm.Frame();
        Check(field.Read(0x402, false) == 4, $"8 instructions per frame (4 inc + 4 jump), got {field.Read(0x402, false)}");
        Check(vm.Entities[0].Slots[0].Priority == 7 && vm.Entities[0].CurrentSlot == 0, "main script runs in slot 0 at priority 7");
        vm.Frame();
        Check(field.Read(0x402, false) == 8, "second frame continues where the first stopped");
    }

    // 8009dd34: WAIT n loads the counter and yields; the instruction completes when the counter reaches zero.
    private static void WaitEndsTheFrame()
    {
        var code = Code(0x00, 0x26, W(0x8002), 0x3c, W(0x404), 0x00);
        var (vm, _, field) = Build(1, new() { [(0, 0)] = 0, [(0, 1)] = 1 }, code);
        vm.Start();
        int frames = 0;
        while (field.Read(0x404, false) == 0 && frames < 10) { vm.Frame(); frames++; }
        Check(frames == 4, $"WAIT 2 holds three frames (counter 2, 1, 0); the next instruction runs on the fourth, took {frames}");
        Check(vm.Entities[0].Slots[0].IsFree, "STOP frees the slot");
    }

    // 800a2198: the lowest priority value runs; a preempted slot keeps its PC (800a2274).
    private static void PriorityPreemptsAndResumes()
    {
        // actor 0: entry 1 = loop inc 0x406; actor 1: entry 1 requests actor 0 script 5 at priority 1 then stops.
        // actor 0 script 5: var 0x408 = 1, stop.
        var code = new List<byte>(Code(0x00));                                // 0: STOP (entry 0s)
        int loop = code.Count; code.AddRange(Code(0x3c, W(0x406), 0x26, W(0x8000), 0x01, W(loop)));
        int requester = code.Count; code.AddRange(Code(0x07, 0, (1 << 5) | 5));
        int idle = code.Count; code.AddRange(Code(0x26, W(0x8000), 0x01, W(idle)));   // an ended entry 1 would restart and request again
        int five = code.Count; code.AddRange(Code(0x36, W(0x408), 0x00));
        var (vm, _, field) = Build(2, new() { [(0, 1)] = loop, [(0, 5)] = five, [(1, 1)] = requester }, code.ToArray());
        vm.Start();
        vm.Frame();                                                            // actor 0 inc (1), actor 1 requests
        Check(vm.Entities[0].Slots[1].Priority == 1 && vm.Entities[0].Slots[1].Script == 5, "07 starts script 5 in the first free slot at priority 1");
        vm.Frame();                                                            // actor 0 runs slot 1 (priority 1)
        Check(field.Read(0x408, false) == 1 && field.Read(0x406, false) == 1, "the priority-1 request preempts the priority-7 loop");
        vm.Frame();
        Check(field.Read(0x406, false) == 2, "the preempted loop resumes at its saved PC");
    }

    // 8009f0a0: 09 waits until the requested slot is free again.
    private static void BlockingRequestWaitsForCompletion()
    {
        var code = new List<byte>(Code(0x00));
        int main0 = code.Count; code.AddRange(Code(0x09, 1, (2 << 5) | 4, 0x36, W(0x40a), 0x00));
        int idle1 = code.Count; code.AddRange(Code(0x26, W(0x8000), 0x01, W(idle1)));
        int four = code.Count; code.AddRange(Code(0x26, W(0x8002), 0x36, W(0x40c), 0x00));
        var (vm, _, field) = Build(2, new() { [(0, 1)] = main0, [(1, 1)] = idle1, [(1, 4)] = four }, code.ToArray());
        vm.Start();
        int frames = 0;
        while (field.Read(0x40a, false) == 0 && frames < 20) { vm.Frame(); frames++; if (field.Read(0x40a, false) != 0) Check(field.Read(0x40c, false) == 1, "the requester continues only after the requested script ended"); }
        Check(field.Read(0x40a, false) == 1, $"09 completes ({frames} frames)");
    }

    // 800a17f4 / 800a18b8: calls push PC+3 on the 4-deep stack; RETURN pops; RETURN on an empty stack ends the slot.
    private static void CallsNestAndReturn()
    {
        var code = new List<byte>(Code(0x00));
        int main = code.Count; code.AddRange(Code(0x05, W(0), 0x36, W(0x40e), 0x0d));
        int sub = code.Count; code.AddRange(Code(0x05, W(0), 0x3c, W(0x410), 0x0d));
        int subsub = code.Count; code.AddRange(Code(0x3c, W(0x410), 0x0d));
        var bytes = code.ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(main + 1), (ushort)sub);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(sub + 1), (ushort)subsub);
        var (vm, _, field) = Build(1, new() { [(0, 1)] = main }, bytes);
        vm.Start();
        vm.Frame();
        Check(field.Read(0x410, false) == 2 && field.Read(0x40e, false) == 1, "nested calls return to their callers");
        Check(vm.Entities[0].Depth == 0 && vm.Entities[0].Slots[0].IsFree, "RETURN with an empty stack ends the slot");
    }

    // 800a1ef8: a run reaching 0x401 instructions is an error.
    // 800a1ef8..800a1f30: at 0x401 instructions the run ends (EVENTLOOP ERROR is printed, 800a2018 returns); the actor keeps
    // its PC, the startup goes on with the next actor, and the next run continues the loop.
    private static void RunawayStopsAt0x401()
    {
        var code = Code(0x3c, W(0x400), 0x01, W(0), 0x3c, W(0x402), 0x00);   // actor 0: var 0x400 += 1 forever; actor 1: var 0x402 += 1
        var (vm, _, field) = Build(2, new() { [(0, 0)] = 0, [(1, 0)] = 6 }, code);
        vm.Start();
        Check(vm.Runaways == 1 && vm.LastRunaway.Actor == 0, $"the endless startup run is cut once ({vm.Runaways}, {vm.LastRunaway})");
        Check(field.Read(0x400, false) == 0x201 && field.Read(0x402, false) == 1, $"0x401 instructions ran (0x201 increments), then actor 1's startup ({field.Read(0x400, false):x}, {field.Read(0x402, false)})");
    }

    // 80071d30 / 80071d4c / 80071d6c divide by the frames with no zero check: the R3000 leaves LO = -1 (dividend >= 0) or 1.
    private static void ScreenEffectOverZeroFrames()
    {
        var screen = new FieldScreen();
        screen.Effects[1].Red = 0x4000; screen.Effects[1].Green = 0; screen.Effects[1].Blue = 0x100;
        screen.Start(1, 0, 0x10, 0x20, 0, 1);
        var e = screen.Effects[1];
        Check(e.RedStep == 1 && e.GreenStep == -1 && e.BlueStep == 1 && e.Ticks == 0 && e.Active == 1, $"a screen effect over 0 frames steps by the R3000 quotient ({e.RedStep}, {e.GreenStep}, {e.BlueStep})");
    }

    // 800a2f10 / 800a2f40: 800afc74 is cleared before each actor's entry 0 and counted by every 80076ac0 (80077164..74);
    // only an actor whose entry 0 made no drawing gets the default one (field bank member 0).
    private static void DefaultDrawingOnlyWithoutOne()
    {
        var host = new UnboundFieldHost();
        var (vm, _, _) = Build(2, new() { [(0, 0)] = 0, [(1, 0)] = 4 }, Code(0x0b, W(0x8002), 0x00, 0x00), host);
        vm.Start();
        var drawn = host.Sprites.ConvertAll(s => (s.Actor, s.Setup.BankMember));
        Check(drawn.Count == 2 && drawn[0] == (0, 2) && drawn[1] == (1, 0), $"drawings: an actor drawn by its entry 0 keeps its member, the other gets the default: {string.Join(",", drawn)}");
    }

    private static void UnimplementedOpcodeNamesItself()
    {
        var (vm, _, _) = Build(1, new() { [(0, 0)] = 0 }, Code(0x96, 0x00, 0x00, 0x00));   // 96: no script on either disc reaches it, not implemented
        try { vm.Start(); Check(false, "unimplemented opcode must throw"); }
        catch (FieldScriptException error)
        {
            Check(error.Code == 0x96 && error.Pc == 0 && error.Operands == "96" && error.Message.Contains("field interpreter") && error.Message.Contains("8009468c"),
                $"unimplemented opcode names interpreter, opcode, operands, address and handler: {error.Message}");
        }
    }

    // 800a3018 / 800a3074: words below 0x400 are the campaign owner's, from 0x400 the field's; bitmap signedness.
    private static void VariablesRouteToTheirOwners()
    {
        var (vm, campaign, field) = Build(1, new() { [(0, 0)] = 0 }, Code(0x00), unsignedVars: [0x10]);
        vm.Set(0x10, -1); vm.Set(0x12, -1); vm.Set(0x7fe, 0x1234);
        Check(campaign.Read(0x10, false) == 0xffff && field.Read(0x7fe, false) == 0x1234, "variables land in their owners");
        Check(vm.Get(0x10) == 0xffff && vm.Get(0x12) == -1, "signedness from the script bitmap");
        Check(vm.Get(0x11) == 0xffff, "an odd offset names the word below it (sra 1)");
        try { vm.Get(0x800); Check(false, "past the bank"); } catch (ArgumentOutOfRangeException) { Check(true, ""); }
    }

    private static void SuspendedHostStopsTheFrame()
    {
        var host = new UnboundFieldHost();
        var (vm, _, field) = Build(1, new() { [(0, 1)] = 1 }, Code(0x00, 0x3c, W(0x412), 0x01, W(1)), host);
        vm.Start();
        Check(vm.Started, "800adb1c is set after the startup run (80071780)");
        host.Control.Exit = 0;   // 98 / 12 cleared 800adbec
        vm.Frame();
        Check(field.Read(0x412, false) == 0, "a field change (800adbec clear) stops the frame's scripts (800a20d4)");
    }

    private sealed class MovieScreen : IFieldMovieScreen
    {
        public int File = -1, Sector, First, Channel, Shown = -1; public bool Stopped, EndOfStream = false;
        public void Play(int file, int sector, int firstFrame, int audioChannel, FieldMovie request) { File = file; Sector = sector; First = firstFrame; Channel = audioChannel; Shown = -1; Stopped = false; }
        public int ShownFrame => Shown;
        public bool Ended => EndOfStream;
        public void Stop() => Stopped = true;
    }

    // fe a0 / fe 60 through the movie loop (800a7c58) as DiscFieldView drives it, with a screen that shows given frames.
    private static void MovieLoopPlaysTheRequest()
    {
        // entry 1: fe a0 (file 4, sector 100, frames 10..20, cue list 3, all literal), fe 61, var 0x414 += 1, stop.
        var host = new UnboundFieldHost();
        var code = Code(0x00, 0xfe, 0xa0, W(4), W(100), W(10), W(20), W(3), 0xf8, 0xfe, 0x61, 0x3c, W(0x414), 0x00);
        var (vm, _, field) = Build(1, new() { [(0, 1)] = 1 }, code, host);
        var screen = new MovieScreen(); var loop = new FieldMovieLoop(host.Movie, host.RecordedSound, screen);
        vm.Start(); vm.Frame();
        Check(host.Movie.Request == 1 && host.Movie.State == 0 && host.Movie.CueList == 3, "fe a0 requests a full-screen movie with its cue list");
        Check(loop.Begin(1) && screen.File == 6 && screen.Sector == 100 && screen.First == 10 && screen.Channel == -2, "the loop starts directory 0x19 file 6 at sector 100 from frame 10, XA off (decoder flags 3)");
        Check(host.RecordedSound.Calls.Contains("cues-start 3") && host.Movie.Started == 1, "80085788 loads cue list 3; 800adb7c set");
        Check(loop.FieldWork == FieldMovieFrame.None && !loop.Frame(() => 0), "before the first frame nothing of the field runs");
        int frames = 0;
        for (screen.Shown = 10; frames < 30 && !loop.Frame(() => 0); frames++) { Check(loop.FieldWork == FieldMovieFrame.None, "state 0 runs no scripts"); screen.Shown++; }
        Check(host.Movie.Frame == 20 && frames == 10 && screen.Stopped, $"the loop ends on the last frame (800a8098), after {frames} passes");
        Check(host.RecordedSound.Calls.Contains("cues 10 15") && host.RecordedSound.Calls[^1] == "cues-end", "80085678 steps the cues each pass; 80085738 releases them");
        Check(host.Movie.State == 0 && host.Movie.Request == 0 && host.Movie.CueList == 0xff, "the loop clears 800adb74, 800adb70 and 800c3a38");
        vm.Frame(); vm.Frame();
        Check(field.Read(0x414, false) == 1 && host.Movie.Started == 0, "fe 61 consumes 800adb7c and the script continues");

        // fe 60 mode 0x80 (skippable, buffers at x 320): actor 0's scripts run during the movie; a pad 0x20 press skips.
        var host2 = new UnboundFieldHost();
        var (vm2, _, field2) = Build(2, new() { [(0, 1)] = 1, [(1, 1)] = 17 },
            Code(0x00, 0xfe, 0x60, W(0x8005), W(0x8000), W(0x8000 | 300), W(0x8080), 0x3c, W(0x416), 0x01, W(11), 0x3c, W(0x418), 0x01, W(17)), host2);
        var screen2 = new MovieScreen(); var loop2 = new FieldMovieLoop(host2.Movie, host2.RecordedSound, screen2);
        vm2.Start(); vm2.Frame();
        Check(host2.Movie.State == 1 && host2.FirstActorOnly && loop2.Begin(1) && screen2.Channel == 1 && screen2.File == 7, "fe 60 mode 0: state 1, XA channel 1 (decoder flags 1)");
        screen2.Shown = 1;
        int before0 = field2.Read(0x416, false), before1 = field2.Read(0x418, false);
        if (loop2.FieldWork == FieldMovieFrame.Scripts) vm2.Frame();
        Check(field2.Read(0x416, false) > before0 && field2.Read(0x418, false) == before1, "state 1 runs actor 0 only (800a2054)");
        int reads = 0;
        Check(!loop2.Frame(() => { reads++; return 0; }) && reads == 1, "mode bit 0x80: each pass reads the pad (80074700)");
        Check(!loop2.Frame(() => { reads++; return 0x20; }) && loop2.Skipped && loop2.Running && host2.RecordedSound.Calls[^1] == "cd-volume 0 10", "a repeat-word 0x20 skips: the CD-input volume fades over 10 ticks (800a8034)");
        Check(loop2.FieldWork == FieldMovieFrame.None && !loop2.Frame(() => { reads++; return 0; }) && !loop2.Frame(() => { reads++; return 0; }) && loop2.Frame(() => { reads++; return 0; }) && reads == 2 && host2.Movie.State == 0, "the loop waits six vertical blanks (800a8040, 800a80b4), three frames, and leaves without reading the pad");

        // A looping movie (fe 67 mode 0xfe) seeks back to its start sector at the last frame; fe cb's stop request ends it (state 2).
        var host3 = new UnboundFieldHost(); var screen3 = new MovieScreen(); var loop3 = new FieldMovieLoop(host3.Movie, host3.RecordedSound, screen3);
        var m = host3.Movie; m.File = 4; m.Sector = 300; m.FirstFrame = 5; m.LastFrame = 8; m.Loop = 1; m.State = 2; m.Request = 1;
        Check(loop3.Begin(1) && loop3.Begin(0) == false, "started");
        screen3.Shown = 8; screen3.File = -1;
        Check(!loop3.Frame(() => 0) && screen3.File == 6 && screen3.Sector == 300 && screen3.Shown == -1, "at the last frame the decoder restarts from the start sector (801d41ac)");
        screen3.Shown = 6; m.StopRequests = 1;
        Check(loop3.Frame(() => 0) && m.State == 0, "state 2 ends on a stop request (800a8074)");
    }

    // Field 442 actor 13 (script 0x74e..0x7ac) fills particle bank 8, past the eight templates (800b02cc + 0x78 * 8 =
    // 800b068c). Retail (particle-fix-work/bank8_oracle.py, the overlay's handlers under unicorn) writes 800b06a0 = 0x07d0fb50
    // and the portrait slots 800b06a4.. (id 0 = 0, second 0 = 0, id 1 = 0, state 1 = 0, id 2 = 4, state 2 = 0x0b, second 2
    // = 0x0b; state 0 and second 1 untouched); fe 96 copies only the eight templates (800a9a24).
    private static void ParticleBankPastTheEighthWritesTheFollowingWords()
    {
        var code = new List<byte>(Convert.FromHexString(
            "fe90088007800080ffff" + "fe9150fbdc05000050fbd0070000fc" + "fe92ff7f0000000000000b000b00fc" + "fe9301800480038001800280" +
            "fe947c039003dfffdffff0" + "fe9561005d005a00fdfffdfffdfffc" + "fea5048000800080" + "febd008000800080"));
        code.AddRange(Code(0xfe, 0x90, W(0x800a), W(0x8004), W(0x8000), W(0xffff)));  // bank 10: no runtime words
        code.AddRange(Code(0xfe, 0x96, 0x00));
        var host = new UnboundFieldHost();
        host.DialogueWindows.Portraits.Reset();
        var (vm, _, _) = Build(1, new() { [(0, 0)] = 0 }, code.ToArray(), host);
        vm.Start();
        var portraits = host.DialogueWindows.Portraits;
        Check(host.Movie.Frame == 0x07d0fb50, "bank 8 +0x14 / +0x16 are the movie frame 800b06a0");
        Check(portraits.Ids[0] == 0 && portraits.States[0] == 0xff && portraits.Seconds[0] == 0, "bank 8 +0x18 / +0x1c are portrait slot 0's id and second picture; its state (+0x1a) stays");
        Check(portraits.Ids[1] == 0 && portraits.States[1] == 0 && portraits.Seconds[1] == 0, "bank 8 +0x1e / +0x20 are portrait slot 1's id and state");
        Check(portraits.Ids[2] == 4 && portraits.States[2] == 0x0b && portraits.Seconds[2] == 0x0b, "bank 8 +0x24..+0x28 are portrait slot 2's words (fe a5's speed scale 4 is its id)");
        Check(host.Particles.Selected == 10 && host.Particles.Spill[0].Count == 7 && host.Particles.Spill[2].Count == 4, "banks 8 and 10 keep their counts past the templates");
        Check(System.Array.TrueForAll(host.Particles.Bank, bank => bank.Count == 0) && host.Calls.Contains("particles(0)"), "the eight templates are untouched and fe 96 starts the group from them");
    }

    /// <summary>A host whose rig slots are all empty: 801e72cc writes nothing (801e72e8 -> 801e7368).</summary>
    private sealed class EmptyRigHost : UnboundFieldHost, IFieldHost
    {
        public GteMatrix? RigRecordFrameIfWritten(int slot, int record) => null;
    }

    // Field 537 actor 5 at entry 0 (pc 0x23e): fe af on rig slot 0 record 0x15, point (0x96, 0x1f4, 0x12c), while actor 14's
    // 93 is skipped. 8008800c clears only the stack translation (80088028..80088030); the rotation is stack residue, which
    // contributes nothing: the result variables get the translation (0, 0, 0).
    private static void RigPointOfAnEmptySlotIsTheClearedTranslation()
    {
        var code = Code(0xfe, 0xaf, W(0), W(0x15), W(0x96), W(0x1f4), W(0x12c), 0xf8, W(0x42c), W(0x430), W(0x42e), 0x00);
        var (vm, _, _) = Build(1, new() { [(0, 0)] = 0 }, code, new EmptyRigHost());
        vm.Set(0x42c, 0x111); vm.Set(0x42e, 0x222); vm.Set(0x430, 0x333);
        vm.Start();
        Check(vm.Get(0x42c) == 0 && vm.Get(0x42e) == 0 && vm.Get(0x430) == 0, "fe af on an empty rig slot stores the cleared translation (0, 0, 0) for any point");
    }
}
