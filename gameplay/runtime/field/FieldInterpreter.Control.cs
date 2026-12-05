// SPDX-License-Identifier: AGPL-3.0-only
namespace Xeno.Field;

/// <summary>
/// Scene and control opcodes: the menu / compass switches and the control lock (fe 4f..fe 54). Each writes the retail
/// words of <see cref="FieldControl"/> or the host's switches, as the handler in its comment does.
/// </summary>
public sealed partial class FieldInterpreter
{
    private void RegisterControl()
    {
        Register(0x14f, static vm => { vm.Host.MenuDisabled = false; vm.Advance(2); });    // fe 4f, 80093bb0
        Register(0x150, static vm => { vm.Host.MenuDisabled = true; vm.Advance(2); });     // fe 50, 80093bd4
        Register(0x151, static vm => { vm.Host.CompassHidden = false; vm.Advance(2); });   // fe 51, 80093bfc
        Register(0x152, static vm => { vm.Host.CompassHidden = true; vm.Advance(2); });    // fe 52, 80093c20
        Register(0x153, static vm =>                                                        // fe 53, 80093ac8
        {
            vm.Host.Control.PlayerHold = 0; vm.Host.MenuDisabled = false; vm.Host.CompassHidden = false;
            vm.Host.Camera.FollowFlags &= 0x3fff;
            vm.Advance(2);
        });
        Register(0x154, static vm => vm.LockControl());                                     // fe 54, 80093b10
        // 14 (80093c48): the player has control: 800b2176 = 0; 1 byte. 15 (80093c6c): once 800adbdc and 800adbe4 are both set
        // (else it waits, PC kept, the frame ends), control is taken: 800b2176 = -1; 1 byte.
        Register(0x14, static vm => { vm.Host.Control.PlayerHold = 0; vm.Advance(1); });
        Register(0x15, static vm =>
        {
            var control = vm.Host.Control;
            if (control.Running == 0 || control.Ready == 0) { vm.Yielded = true; return; }
            control.PlayerHold = -1; vm.Advance(1);
        });
        // 56 field position heading mode flags (80093014): waits (PC kept, the frame ends) until 800adbdc and 800adbe4 are set,
        // nothing is busy (800adb2c, 8004f308 != -1, 800adb90). Then 800a31e8 (the resume words from the running field unless
        // the record is frozen), 800b2176 = -1, 800adbe4 = 0 (the main loop leaves for the world map, 8007954c reason 1), and
        // the save record's resume words: +0x231a = field (8009cf78, flags 0x80), +0x231e = position (0x40), +0x231c =
        // (heading (0x20; -1 / 0xffff: the camera heading 800af9e6) + 0x800) &amp; 0xfff, +0x2320 = mode (0x10); 800b02c8 = 1
        // (the record frozen). The frame ends; 10 bytes.
        Register(0x56, static vm =>
        {
            var control = vm.Host.Control;
            if (control.Running == 0 || control.Ready == 0 || vm.Host.FieldBusy) { vm.Yielded = true; return; }
            var resume = vm.Host.Menus.Resume;
            vm.RecordFrame();                                                                                // 800a31e8
            control.PlayerHold = -1; control.Ready = 0;
            int flags = vm.U8(9);
            resume.Field = vm.Operand(1, flags, 0x80) & 0xffff;
            resume.Position = vm.Operand(3, flags, 0x40) & 0xffff;
            int heading = vm.Operand(5, flags, 0x20);
            resume.Camera = (((heading & 0xffff) == 0xffff ? vm.Host.Camera.Heading & 0xffff : heading) + 0x800) & 0xfff;
            resume.Entry = vm.Operand(7, flags, 0x10) & 0xffff;
            control.RecordFrozen = true;
            vm.Yielded = true; vm.Advance(10);
        });
        // fe 8e x y (8008f348): 800c3a5c = x, 800c3a60 = y (800acdec); 6 bytes.
        Register(0x18e, static vm => { vm.Host.Control.ScreenMarginX = vm.ImmediateOrVariable(2); vm.Host.Control.ScreenMarginY = vm.ImmediateOrVariable(4); vm.Advance(6); });
        // fe 88 row r g b r g b distance flags (80089bf0): distance light row (operand +2, flags 0x80): near colour +4 / +6 / +8
        // (0x40 / 0x20 / 0x10), far colour +10 / +12 / +14 (8 / 4 / 2), distance +16 (1, s32); 19 bytes. fe 89 row x z y
        // flags actor (80089dcc): the anchor point +4 / +6 / +8 (0x40 / 0x20 / 0x10) stored x, z at +4, y at +2, and the
        // anchor actor (8009cdb4 of byte +11; 0xff -1); 12 bytes. Rows are not checked (retail writes past three).
        Register(0x188, static vm =>
        {
            var light = vm.Host.Lighting; int flags = vm.U8(18), row = vm.Operand(2, flags, 0x80);
            if ((uint)row >= 3) throw vm.Error($"fe 88: distance light row {row} (retail writes past the three rows)");
            int[] masks = [0x40, 0x20, 0x10, 0x08, 0x04, 0x02];
            for (int i = 0; i < 3; i++) light.DistanceNear[row * 3 + i] = (short)vm.Operand(4 + 2 * i, flags, masks[i]);
            for (int i = 0; i < 3; i++) light.DistanceFar[row * 3 + i] = (short)vm.Operand(10 + 2 * i, flags, masks[3 + i]);
            light.DistanceRange[row] = vm.Operand(16, flags, 0x01);
            vm.Advance(19);
        });
        Register(0x189, static vm =>
        {
            var light = vm.Host.Lighting; int flags = vm.U8(10), row = vm.Operand(2, flags, 0x80);
            if ((uint)row >= 3) throw vm.Error($"fe 89: distance light row {row} (retail writes past the three rows)");
            light.DistanceAnchor[row * 3] = (short)vm.Operand(4, flags, 0x40);
            light.DistanceAnchor[row * 3 + 2] = (short)vm.Operand(6, flags, 0x20);
            light.DistanceAnchor[row * 3 + 1] = (short)vm.Operand(8, flags, 0x10);
            int actor = vm.ActorOperand(11);
            light.DistanceActor[row] = (short)(actor == 0xff ? -1 : actor);
            vm.Advance(12);
        });
        // fe 74 variable (800985bc): a debug print. Unless 800c268c is set it formats "DEB=%xh %d \n" (8006fd1c) with the
        // variable's number and value through the executable's printf 800379c8 -> 8003700c (the TTY); nothing else changes.
        // 4 bytes.
        Register(0x174, static vm => vm.Advance(4));
        Register(0x5b, static vm => vm.Halt());                                       // 80095284: the PC stays (parks)
        Register(0x5a, static vm => { vm.Halt(); vm.Advance(1); });                   // 8009524c
        Register(0x98, static vm => vm.ChangeField());                                      // 800932d0
        Register(0x12, static vm =>                                                         // 80093200
        {
            var control = vm.Host.Control;
            if (control.Running == 0 || control.Ready == 0 || vm.Host.FieldBusy) { vm.Yielded = true; return; }
            vm.ChangeField();
            // 800acdec(0) / (2) after 98's handler: the operands behind its five bytes (or, when it waited, the
            // instruction's own first bytes; retail reads them either way).
            control.TransitionMode = vm.ImmediateOrVariable(0);
            control.TransitionTicks = vm.ImmediateOrVariable(2);
            vm.Advance(4);
        });
        // fe 3d (8008aec8) / fe 3e (8008afd8): a light direction row / a light colour column; flags byte at +10.
        Register(0x13d, static vm => vm.LightMatrix(0, 3));
        Register(0x13e, static vm => vm.LightMatrix(FieldLighting.ColourMatrix, 1));
        // fe 0c (8008cfec): six u16 into 800b21a0, 21a4, 21a2, 21a6, 21aa, 21a8 (operand order); nothing reads them.
        Register(0x10c, static vm =>
        {
            var words = vm.Host.Lighting.Words21a0;
            words[0] = (short)vm.U16(2); words[2] = (short)vm.U16(4); words[1] = (short)vm.U16(6);
            words[3] = (short)vm.U16(8); words[5] = (short)vm.U16(10); words[4] = (short)vm.U16(12);
            vm.Advance(14);
        });
        Register(0x13f, static vm =>                                                        // fe 3f, 8008b0e8: low bytes of three 800acdec operands
        {
            var lighting = vm.Host.Lighting;
            lighting.AmbientRed = (byte)vm.ImmediateOrVariable(2); lighting.AmbientGreen = (byte)vm.ImmediateOrVariable(4); lighting.AmbientBlue = (byte)vm.ImmediateOrVariable(6);
            vm.Host.LightingChanged(fog: false);
            vm.Advance(8);
        });
        Register(0xe5, static vm =>                                                         // 80091944
        {
            var lighting = vm.Host.Lighting;
            lighting.CueRed = (byte)vm.ImmediateOrVariable(1); lighting.CueGreen = (byte)vm.ImmediateOrVariable(3); lighting.CueBlue = (byte)vm.ImmediateOrVariable(5);
            lighting.FogRed = (byte)vm.ImmediateOrVariable(7); lighting.FogGreen = (byte)vm.ImmediateOrVariable(9); lighting.FogBlue = (byte)vm.ImmediateOrVariable(11);
            lighting.FogNear = (short)vm.ImmediateOrVariable(13); lighting.FogFar = (short)vm.ImmediateOrVariable(15);
            lighting.Fog = 1;
            vm.Host.LightingChanged(fog: true);   // 80073e38: every model draws depth-cued
            vm.Advance(17);
        });
        Register(0x125, static vm =>                                                        // fe 25, 8008d5c8
        {
            vm.Host.Camera.TrackHeight = vm.U8(2);
            vm.Advance(3);
        });
    }

    /// <summary>
    /// 98 (800932d0): waits (yield, PC kept) until the field runs and is idle, then holds the player (800b2176 = -1)
    /// and, unless a change is already pending (800adbec 0), records it as 80092f44 does: variable 4 the field it
    /// leaves, 6 the controlled actor's direction sector (((+0x106 + 0x100) &gt;&gt; 9) + 2) &amp; 7, 8 the camera sector
    /// (7 - ((800af98c - 0x100) &gt;&gt; 9)) &amp; 7, variable 0x12 + 1; then 800adbec = 0, variable 2 = entry (operand 3),
    /// 8004f34c = field (operand 1). Yields and advances 5.
    /// </summary>
    private void ChangeField()
    {
        var control = Host.Control;
        if (control.Running == 0 || control.Ready == 0 || Host.FieldBusy || Host.Movie.Request != 0) { Yielded = true; return; }
        control.PlayerHold = -1;
        if (control.Exit != 0)
            RequestFieldChange(ImmediateOrVariable(1), ImmediateOrVariable(3));
        Yielded = true;
        Advance(5);
    }

    private void RequestFieldChange(int field, int entry)
    {
        FieldChangeBookkeeping();                                                    // 80092f44
        Host.Control.Exit = 0;
        Set(2, entry);
        Host.Control.Field = field;
        Host.FieldChangeRequested();
    }

    /// <summary>
    /// 80092f44, run before a field is left (98, fe 84): variable 4 = the current field (8004f34c &amp; 0x3fff), variable 6
    /// = the controlled actor's facing octant (8009744c: ((+0x106 + 0x100) &gt;&gt; 9) + 2 &amp; 7 of actor 800b226c), variable
    /// 8 = the camera octant (8009a514: 7 - ((800af98c - 0x100) &gt;&gt; 9) &amp; 7), variable 0x12 += 1.
    /// </summary>
    public void FieldChangeBookkeeping()
    {
        Set(4, Host.Control.Field & 0x3fff);
        Set(6, ((((short)Host.Actor(Host.ControlledActor).Direction106 + 0x100) >> 9) + 2) & 7);
        Set(8, CameraOctant());
        Set(0x12, (short)(Get(0x12) + 1));
    }

    /// <summary>5b (80095284): stops the running actor and ends its frame (yield): script entity +0x30..+0x38 and
    /// +0x40..+0x48 = 0, +0x104 |= 0x8000 and copied to +0x106, the drawn object's +0x0c / +0x14 = 0. 5b leaves the PC on
    /// itself, so the slot parks there; 5a (8009524c) runs it and advances.</summary>
    private void Halt()
    {
        var actor = Host.Actor(Actor);
        Yielded = true;
        actor.Velocity = default; actor.Motion40 = default;
        ushort direction = (ushort)(actor.Direction | 0x8000);
        actor.Direction106 = direction; actor.Direction = direction;
        actor.ObjectC = 0; actor.Object14 = 0;
        Host.ActorChanged(Actor, ActorChange.Direction);
        Host.StopMotion(Actor);
    }

    /// <summary>fe 54 (80093b10): holds the player (800b2176 = -1), disables the menu and hides the compass, sets 0xc000
    /// in the camera follow flags; then waits (yielding, PC kept) until the field runs (800adbdc and 800adbe4 set).</summary>
    private void LockControl()
    {
        var control = Host.Control;
        control.PlayerHold = -1; Host.MenuDisabled = true; Host.CompassHidden = true;
        Host.Camera.FollowFlags |= 0xc000;
        if (control.Running != 0 && control.Ready != 0) Advance(2);
        else Yielded = true;
    }

    /// <summary>fe 3d / fe 3e: the row operand (flag 0x80), then three values (0x40, 0x20, 0x10) into
    /// <see cref="FieldLighting.Matrices"/>: fe 3d at 3*row, +1, +2 (800b221c + row*6), fe 3e at 16+row, +3, +6
    /// (800b223c + row*2, +6, +12). Retail writes any row; the runtime rejects rows outside the two matrices. Their one
    /// reader is a Gear field's mecha draw: 8007520c, only while 800b2264 is set, hands 800b221c to 801e7d14 (the mecha
    /// module), which lights the Gears with it and the back colour 800b225c (fe 3f); the colour matrix reaches the GTE
    /// through 801f8644, which only 80077b34 (behind the same flag) points at 800b223c. The field's own models are lit by
    /// the view setup's lights (Xeno.Disc.FieldLighting, 8006fdec; XenoFieldHost.ModelLightFrame), so the engine's model
    /// light does not change.</summary>
    private void LightMatrix(int first, int rowStep)
    {
        int flags = U8(10), row = Operand(2, flags, 0x80);
        int x = Operand(4, flags, 0x40), y = Operand(6, flags, 0x20), z = Operand(8, flags, 0x10);
        var words = Host.Lighting.Matrices; int step = rowStep == 3 ? 1 : 3, at = first + row * rowStep;
        if (row < 0 || at + 2 * step >= words.Length) throw Error($"Light matrix row {row} lands outside 800b221c..800b225b");
        words[at] = (short)x; words[at + step] = (short)y; words[at + 2 * step] = (short)z;
        Advance(11);
    }
}
