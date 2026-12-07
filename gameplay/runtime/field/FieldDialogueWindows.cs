// SPDX-License-Identifier: AGPL-3.0-only
using System;
namespace Xeno.Field;

/// <summary>
/// One of the four retail dialogue window records (800c26b0 + 0x498*i) as the script side reads and writes them:
/// +0x3f4 flags, +0x3f6 closing, +0x3f8 age (0xffff = free), +0x3fc state (0 = closing), +0x3fe owner actor,
/// +0x400 window actor (the anchor 8007f8dc stores).
/// </summary>
public sealed class FieldDialogueWindow
{
    public ushort Flags;
    /// <summary>+0x3f6: 0 while the record is in use, -1 once freed (8007f788; field entry 8007e02c).</summary>
    public short Closing = -1;
    public ushort Age = 0xffff;
    /// <summary>+0x3fc: 0 asks the frame (800805f4) to free the record; -1 otherwise.</summary>
    public short State = -1;
    /// <summary>+0x3fe owner actor (0xff when free), +0x400 the anchor actor (0xff at field entry).</summary>
    public short Owner = 0xff;
    public short Actor = 0xff;
    /// <summary>+0x3f0: frames of the opening transition left (800b21d6 at 8007fdc4); the text waits for 0.</summary>
    public short Transition;
    /// <summary>+0x3fa: 1 when the style flags had 0x800 (8007fdd0): the window takes input outside the age order.</summary>
    public short Independent;
    /// <summary>+0x3ac: 0 while the text is stopped and no choice runs (the continue marker), else -1.</summary>
    public short Prompt = -1;
    /// <summary>+0x366 first choice line, +0x368 choice count, +0x36a cursor (a9 8009bdd8..8009be10, 8007dcf8).</summary>
    public short ChoiceFirst, ChoiceCount, ChoiceCursor;
    /// <summary>+0x90: the window's message (8007fd78); queued again whenever the text queue is empty (80080274).</summary>
    public TextCursor Message;
    /// <summary>+0x94..+0x9a: the window rectangle (8007e114: x, y - 8, width*4 + 16, height*14 + 16).</summary>
    public short BoxX, BoxY, BoxWidth, BoxHeight;
    /// <summary>+0x404 / +0x408: the opening offset from the anchor point (16.16), +0x40c / +0x410 its per-frame step
    /// (8007fe38..8007ff38).</summary>
    public int OffsetX, OffsetY, StepX, StepY;
    /// <summary>+0x3f2: frames before the continue marker shows (2 whenever it may not, 8007e664).</summary>
    public short PromptDelay;
    /// <summary>The rectangle 8007e1c0 drew this frame and the continue marker's point (screen units), for the presenter.</summary>
    public (int X, int Y, int Width, int Height) Drawn;
    public (int X, int Y)? Marker;
    /// <summary>+0x47c: 1 while the window shows a portrait, +0x47d the portrait (0x80 without one; 8007fb98 / 8007fbd8).</summary>
    public byte PortraitShown, Portrait = 0x80;
    /// <summary>8007f5ac's picture k (slot*2 + 1 on the left, slot*2 on the right): texels 800adf34[k], CLUT (0, 0xe0 + k).</summary>
    public int PortraitPicture;
    /// <summary>The screen point the window opens from (8007fa40..8007fac4), kept for logs.</summary>
    public (int X, int Y) OpenPoint;
    /// <summary>The opener's arguments (8007f8dc), kept for the record's owner and its logs.</summary>
    public FieldDialogueRequest Request;
    /// <summary>+0x00..+0x90: the text renderer's part of the record.</summary>
    public readonly FieldTextWindow Text = new();
    /// <summary>+0x364 (800c2a14 + 0x498*i), the raw retail word: -1 when no choice runs (field entry 8007e014, the
    /// initialiser 8007fc3c, a confirm 80080218, the close 8007f77c), 0 while a9 (8009bd84) waits for a choice. a7
    /// (8009f620..8009f658) holds the player while any window's word is 0.</summary>
    public short Choice = -1;
}

/// <summary>
/// The dialogue window table and its allocation (field overlay 80080720 / 80080760 / 800807b4, lookup 8009cd18, open mask
/// 800b2174 / 8009ccf8). One owner for the window records: the interpreter's handlers allocate and close through it, the
/// runtime host draws each record from its retail packets (FieldWindowPackets).
/// </summary>
public sealed class FieldDialogueWindows
{
    public const int Count = 4;
    public readonly FieldDialogueWindow[] Windows = [new(), new(), new(), new()];
    /// <summary>800b2174: bit i set when window i was opened (8009ccf8).</summary>
    public ushort OpenMask;
    /// <summary>800ade98 (frames the windows' frame ran) and 800ade94 (the marker's and cursor's animation frame, 0..4).</summary>
    public int AnimationTicks, AnimationFrame;

    public FieldDialogueWindow this[int index] => Windows[index];
    /// <summary>Optional constant text speed override from the boot executable (<see cref="FieldTextWindow.ReadSpeedOverride"/>).</summary>
    public byte? SpeedOverride;
    /// <summary>Not retail, the player's option: a confirm while a window's page types fills the page at once
    /// (<see cref="FieldTextWindow.FillPage"/>) instead of acting as retail's confirm. Off for the retail contracts.</summary>
    public bool ConfirmFillsText;
    /// <summary>The portrait cache 8009c154 keeps beside the windows.</summary>
    public readonly FieldPortraits Portraits = new();

    /// <summary>
    /// 8007f8dc, the record's part (window record 800c26b0 + 0x498*i): the text renderer starts (80032f54: origin x + 8,
    /// + 0x44 beside a portrait, y + 8, width, lines, the window's text strip; rate 1 after an 8-frame transition, else 2 at
    /// 8007fd10), the number registers (variables 0x16/0x18/0x1a/0x1c, <paramref name="numbers"/>) and the item selector
    /// the low half of 0x1c (8007f9c8..8007fa3c), the message (8007fd40), frameless bit 2, owner, anchor, transition
    /// 800b21d6, the 0x800 independent input and 0x400 right portrait (+0x3f4 |= 0x20); an anchor off screen (+4 bit 0x200,
    /// <paramref name="anchorFlags4"/>) closes it at once unless the flags keep it (bit 0). <paramref name="anchorPoint"/>
    /// is 8007f814's screen point of the anchor 0x40 up, read for modes other than 2 and 3.
    /// </summary>
    public FieldDialogueWindow Open(in FieldDialogueRequest request, FieldScriptEntity owner, uint anchorFlags4, Func<(int X, int Y)> anchorPoint, int transitionTicks, ReadOnlySpan<int> numbers, byte[] dialogueBlock, FieldWindowPackets packets)
    {
        var window = Windows[request.Window];
        window.Request = request;
        window.Text.SpeedOverride = SpeedOverride;
        // 8007f954..8007f974: the style word the opener tests is the flags with the facing (0x400: the tail side) ORed in.
        int style = request.Flags | request.Facing;
        // 8007faf4..8007fbe4: a portrait shows unless the style has bit 2; the text moves right of it unless 0x402 is set
        // (8007fc90). Slot (+0x12c bits 2..4, 8009c37c) and side pick the picture (8007f5ac: k = slot*2 + 1, or slot*2 with
        // 0x402, the mirrored second file).
        bool shown = owner.DialoguePortrait != 0xff && (style & 2) == 0, right = (style & 0x400) != 0;
        window.PortraitShown = (byte)(shown ? 1 : 0); window.Portrait = (byte)(shown ? owner.DialoguePortrait : 0x80);
        if (owner.DialoguePortrait != 0xff && (style & 2) == 0) window.PortraitPicture = (int)(owner.Flags12C >> 1 & 0xe) | ((style & 0x402) == 0 ? 1 : 0);
        window.Choice = -1;
        // 8007f900: the window's top is y - 8; the text starts 8 inside it (8007fcac..8007fcd4), in the strip of the window's
        // index (800adf54, 80032f54's VRAM origin; 8007f9c4 keeps the window index whichever strip 800b068c marks).
        var strip = packets.TextStrips[request.Window];
        bool beside = owner.DialoguePortrait != 0xff && (style & 0x402) == 0;
        window.Text.Initialise(strip.Y, request.X + 8 + (beside ? 0x44 : 0), request.Y, request.Width, request.Height, strip.X, FieldWindowPackets.TextClutEven, FieldWindowPackets.TextClutOdd, rasterized: true);
        window.BoxX = (short)request.X; window.BoxY = (short)(request.Y - 8); window.BoxWidth = (short)(request.Width * 4 + 16); window.BoxHeight = (short)(request.Height * 14 + 16);
        if (right) window.Flags |= 0x20;
        window.Text.Speed = (byte)(transitionTicks == 8 ? 1 : 2);
        for (int index = 0; index < 4; index++) window.Text.Numbers[index] = numbers[index];
        window.Text.Selector = (short)window.Text.Numbers[3];
        window.Message = new TextCursor(dialogueBlock, 0).Message(request.Message);
        window.Closing = 0; window.Text.Flags |= 2;
        window.Owner = (short)request.Owner; window.Actor = (short)request.Anchor; window.Transition = (short)transitionTicks;
        window.Independent = (short)((request.Flags & 0x800) != 0 ? 1 : 0);
        if ((anchorFlags4 & 0x200) != 0 && (request.Flags & 1) == 0) window.State = 0;
        // 8007fa40..8007fac4: the point the window opens from (mode 2 the top centre, mode 3 the window centre, else the
        // anchor's screen point 0x40 up); 8007fe38..8007ff38: the offset from it and its step over the transition.
        var (pointX, pointY) = request.Mode switch
        {
            2 => (0xa0, window.BoxY + 0x20),
            3 => (request.X + 8 + request.Width * 2, window.BoxY + 8 + request.Height * 7),
            _ => anchorPoint(),
        };
        window.OpenPoint = (pointX, pointY);
        window.OffsetX = (pointX - (request.Width * 2 + 8) - request.X) << 16; window.OffsetY = (pointY - (request.Height * 7 + 8) - window.BoxY) << 16;
        if ((request.Flags & 0x100) != 0) { window.Transition = 1; window.StepX = -window.OffsetX; window.StepY = -window.OffsetY; }
        else { window.StepX = -(window.OffsetX / (short)transitionTicks); window.StepY = -(window.OffsetY / (short)transitionTicks); }
        window.PromptDelay = 2;
        return window;
    }

    /// <summary>8009c538: a window in use shows <paramref name="portrait"/>.</summary>
    public bool Showing(int portrait)
    {
        foreach (var window in Windows) if (window.Closing == 0 && window.PortraitShown == 1 && window.Portrait == portrait) return true;
        return false;
    }

    /// <summary>8007f6f8: free window <paramref name="index"/> (its text ends, choice/closing/state -1, age 0xffff, its open
    /// bit and the whole high byte of the mask cleared, owner 0xff).</summary>
    public void Free(int index)
    {
        var window = Windows[index];
        if (window.Closing != 0) return;
        window.Text.EndIfIdle(); window.Text.Confirm(); window.Text.Abort();
        window.Choice = -1; window.Closing = -1; window.State = -1; window.Age = 0xffff;
        OpenMask &= (ushort)((1 << index) ^ 0xff);
        window.Owner = 0xff; window.Independent = 0;
    }

    /// <summary>
    /// The windows' frame: 800805f4 (free finished or closed records, count the transition down) then 8008004c without its
    /// drawing: independent windows first, then the rest by age; the newest takes the confirm (800c2694 bit 0x20: choice off,
    /// the owner's +0x81 = cursor + first line, 800345e0), the message is queued again while the queue is empty and the text
    /// runs (80034888); 8007dcf8 moves the choice cursor (800c3900 0x4000 down, 0x1000 up) on the newest window; ages close up.
    /// </summary>
    public void Frame(int pressed, int repeated, IFieldTextSource source, System.Action<int, byte> setChoice, int transitionTicks) =>
        Frame(pressed, repeated, source, setChoice, transitionTicks, null, null);

    /// <summary>The windows' frame with its drawing: with <paramref name="packets"/> and <paramref name="sink"/> every packet
    /// 8008004c links (text, separator, window, then the closing draw mode) and every strip it loads goes to the sink.</summary>
    public void Frame(int pressed, int repeated, IFieldTextSource source, System.Action<int, byte> setChoice, int transitionTicks, FieldWindowPackets? packets, IFieldWindowSink? sink)
    {
        FieldWindowPackets.Animate(this);
        if (packets == null) sink = null;
        // The continue marker is a primitive of the frame's buffer: 8007e1c0 writes and links it only when it shows, and a
        // later draw of the same window in the frame (an independent window that is not the last one is drawn again in the
        // age pass) leaves it linked. So it is cleared once per frame, not per draw.
        foreach (var window in Windows) window.Marker = null;
        for (int index = 0; index < Count; index++)
        {
            var window = Windows[index];
            if (window.Closing != 0) continue;
            if (window.Transition == 0 && (window.Text.Flags & 4) == 0) Free(index);
            if (window.State == 0) Free(index);
            if (window.Transition != 0) window.Transition--;
        }
        int last = 0xff;
        for (int index = 0; index < Count; index++) if (Windows[index].Independent != 0) last = index;
        void PresentWindow(int index, FieldDialogueWindow window)
        {
            sink?.Link(FieldWindowPackets.Separator());
            Draw(window, transitionTicks);
            if (sink != null) packets!.Window(window, AnimationFrame, sink);
            Cursor(index, repeated);
        }
        for (int index = 0; index < Count; index++)
        {
            var window = Windows[index];
            if (window.Closing != 0 || window.Independent == 0) continue;
            window.Prompt = -1;
            if (window.Transition == 0)
            {
                if (window.Text.Stopped != 0 && window.Choice != 0) window.Prompt = 0;
                if ((pressed & 0x20) != 0) Confirm(window, setChoice, ConfirmFillsText);
                if (window.Text.Queue.Count == 0) window.Text.Enqueue(window.Message);
                window.Text.Frame(source, sink, 0);
            }
            PresentWindow(index, window);
        }
        var ages = new ushort[Count]; System.Array.Fill(ages, (ushort)0xffff); ushort next = 0;
        for (int age = 0; age < Count; age++)
            for (int index = 0; index < Count; index++)
            {
                var window = Windows[index];
                if (window.Age != age) continue;
                ages[index] = next++;
                if (window.Closing != 0 || index == last) continue;
                window.Prompt = -1;
                if (window.Transition == 0)
                {
                    if ((pressed & 0x20) != 0 && window.Age == 0) Confirm(window, setChoice, ConfirmFillsText);
                    if (window.Text.Queue.Count == 0) window.Text.Enqueue(window.Message);
                    window.Text.Frame(source, sink, 0);
                    if (window.Text.Stopped != 0 && window.Choice != 0) window.Prompt = 0;
                }
                PresentWindow(index, window);
            }
        for (int index = 0; index < Count; index++) Windows[index].Age = ages[index];
        sink?.Link(FieldWindowPackets.End());
    }

    /// <summary>
    /// 8007e1c0's geometry: while the opening transition runs (t frames left of T = 800b21d6) the rectangle grows from its
    /// centre (half-size step (size &lt;&lt; 16) / 2T times T - t, at least 16) and the offset from the anchor point closes by
    /// its step; the continue marker (+0x3ac 0, newest, no transition, framed, no choice) shows after +0x3f2 frames at
    /// the text cursor (800347ac: x + column*4; 800347c0: y + row*14, + 4).
    /// </summary>
    private static void Draw(FieldDialogueWindow window, int transitionTicks)
    {
        int x = window.BoxX, y = window.BoxY, width = window.BoxWidth, height = window.BoxHeight, left = window.Transition;
        if (left != 0)
        {
            int total = (short)transitionTicks, steps = total - left;
            int halfWidth = (width << 16) / (total * 2), halfHeight = (height << 16) / (total * 2);
            int spanWidth = halfWidth * steps, spanHeight = halfHeight * steps;
            x = x + width / 2 - (spanWidth >> 16); width = (spanWidth << 1) >> 16;
            y = y + height / 2 - (spanHeight >> 16); height = (spanHeight << 1) >> 16;
            if (width < 0x10) { x -= (0x10 - width) / 2; width = 0x10; }
            if (height < 0x10) { y -= (0x10 - height) / 2; height = 0x10; }
            window.OffsetX += window.StepX; window.OffsetY += window.StepY;
            x += (short)(window.OffsetX >> 16); y += window.OffsetY >> 16;
        }
        window.Drawn = (x, y, width, height);
        if (window.Prompt != 0 || window.Age != 0 || window.Transition != 0 || (window.Flags & 0x40) != 0 || window.Choice == 0) { window.PromptDelay = 2; return; }
        if (window.PromptDelay != 0) { window.PromptDelay--; return; }
        var text = window.Text; int row = text.Line - text.Top; if (row < 0) row = text.Lines - 1;
        window.Marker = (text.X + text.Column * 4, text.Y + row * 14 + 4);
    }

    private static void Confirm(FieldDialogueWindow window, System.Action<int, byte> setChoice, bool fills)
    {
        // The fill takes the press: the page finishes and the next confirm advances as retail's does.
        if (fills && (window.Text.Flags & 4) != 0 && (window.Text.Flags & 0x248) == 0) { window.Text.FillPage(); return; }
        window.Choice = -1;
        setChoice(window.Owner, (byte)(window.ChoiceCursor + window.ChoiceFirst));
        window.Text.Confirm();
    }

    /// <summary>8007dcf8: the choice cursor of a window whose choice runs and whose transition is over.</summary>
    private void Cursor(int index, int repeated)
    {
        var window = Windows[index];
        if (window.Choice != 0 || window.Transition != 0) return;
        if (window.Age != 0) { window.Text.SetHighlight(0xff); return; }
        if ((repeated & 0x4000) != 0 && ++window.ChoiceCursor > window.ChoiceCount - 1) window.ChoiceCursor = 0;
        if ((repeated & 0x1000) != 0 && --window.ChoiceCursor < 0) window.ChoiceCursor = (short)(window.ChoiceCount - 1);
        window.Text.SetHighlight(window.ChoiceCursor + window.ChoiceFirst);
    }

    /// <summary>
    /// 8009f620: the player control holds the controlled actor while any window record is in use (its closing word
    /// +0x3f6 is 0; the retail window's m37C). A window showing text without a choice still holds the player: the
    /// choice word (+0x3ac) is only the window's own input state, not the hold.
    /// </summary>
    public bool AnyOpen()
    {
        foreach (var window in Windows) if (window.Closing == 0) return true;
        return false;
    }

    /// <summary>8009f620: some window's +0x364 is 0 (a choice is waiting).</summary>
    public bool AnyChoosing()
    {
        foreach (var window in Windows) if (window.Choice == 0) return true;
        return false;
    }

    /// <summary>8009cd18: the first window whose owner is <paramref name="actor"/> and whose closing word is 0; -1 when none.</summary>
    public int Find(int actor)
    {
        for (int index = 0; index < Count; index++) if (Windows[index].Owner == actor && Windows[index].Closing == 0) return index;
        return -1;
    }

    /// <summary>80080720: a window is free (age 0xffff).</summary>
    public bool AnyFree()
    {
        foreach (var window in Windows) if (window.Age == 0xffff) return true;
        return false;
    }

    /// <summary>80080760: the window with the greatest age (the later one on a tie); 0xffff when every window is free.</summary>
    public int Oldest()
    {
        int age = 0, found = 0xffff;
        for (int index = 0; index < Count; index++)
        {
            int value = Windows[index].Age;
            if (value == 0xffff || value < age) continue;
            age = value; found = index;
        }
        return found;
    }

    /// <summary>800807b4: every used window ages by one; the first free window gets age 0 and is returned (0xffff when none).</summary>
    public int Allocate()
    {
        foreach (var window in Windows) if (window.Age != 0xffff) window.Age++;
        for (int index = 0; index < Count; index++)
            if (Windows[index].Age == 0xffff) { Windows[index].Age = 0; return index; }
        return 0xffff;
    }
}

/// <summary>
/// The arguments of 8007f8dc, the window initialiser 8009c5a8 calls: position (x, y), message, window record, size in
/// font cells (width in 4-pixel units, height in 14-pixel lines), owner and anchor actors, opener mode (0 d2/d4/fc, 3 f5),
/// facing (0 or 0x400: the tail side) and the style flags word.
/// </summary>
public readonly record struct FieldDialogueRequest(int X, int Y, int Message, int Window, int Width, int Height, int Owner, int Anchor, int Mode, int Facing, int Flags);

/// <summary>
/// The dialogue portrait cache (8009c154): three slots at 800b06a4 (id, state 1 read issued / 2 uploaded / 0 resident,
/// second picture), the round-robin cursor 800adb0c. Field entry (80070c84) sets ids and states to 0xff and the cursor
/// to 0. Disc reads finish within the frame here, so the poll 80028a60(1) always finds the read done.
/// </summary>
public sealed class FieldPortraits
{
    /// <summary>
    /// 8009c1fc / 8009c258: 80070340 loads a slot's two pictures (8-bit TIMs, CLUT 256 x 1) at the rows of the overlay's table
    /// 800aeae4 (per slot: the first picture's pixel x, y and CLUT x, y, then the second's): slot s at (704, 256 + 64s) CLUT
    /// (0, 225 + 2s) and (736, 256 + 64s) CLUT (0, 224 + 2s); the window's portrait polygon samples them (texels 800adf34[k]).
    /// </summary>
    public static void Upload(Xeno.Disc.PsxVram vram, byte[] overlay, int slot, byte[] first, byte[] second)
    {
        int at = checked((int)(0x800aeae4u - Xeno.Disc.FieldVram.OverlayBase)) + slot * 16;
        if ((uint)slot >= 3 || at + 16 > overlay.Length) throw new InvalidOperationException($"Portrait slot {slot} has no row in 800aeae4.");
        short S(int offset) => System.Buffers.Binary.BinaryPrimitives.ReadInt16LittleEndian(overlay.AsSpan(at + offset));
        vram.Upload(Xeno.Disc.PsxTim.Read(first), (S(0), S(2)), (S(4), S(6)), (0x100, 1));
        vram.Upload(Xeno.Disc.PsxTim.Read(second), (S(8), S(10)), (S(12), S(14)), (0x100, 1));
    }

    public readonly short[] Ids = [0xff, 0xff, 0xff], States = [0xff, 0xff, 0xff], Seconds = [0, 0, 0];
    public int Cursor;

    /// <summary>80070c84: every slot's id and state become 0xff (+0 / +2; the second-picture word +4 stays) and the cursor
    /// 800adb0c 0. The field's start runs it (80070c4c), and so does the screen picture's service 800a5924 (800a594c) before it
    /// draws over (704, 256..480), the rows the slots' pictures occupy.</summary>
    public void Reset()
    {
        for (int slot = 0; slot < 3; slot++) { Ids[slot] = 0xff; States[slot] = 0xff; }
        Cursor = 0;
    }

    /// <summary>
    /// 8009c154(portrait): first a slot whose read was issued is uploaded (state 2; 80070340, both pictures) or an uploaded
    /// slot's buffers are freed (state 0), each returning -1; then a resident portrait returns 0 with its slot in the
    /// running entity's +0x12c (<paramref name="flags12C"/>) bits 2..4; otherwise the next slot round-robin that no window shows (8009c538) takes the
    /// portrait: +0x12c gets the slot, the read of overlay table 800ae1e0's file pair is issued (a second file only when
    /// the pair differs) and it returns -1. With every slot shown it returns -1.
    /// </summary>
    public int Request(int portrait, ref uint flags12C, FieldDialogueWindows windows, ReadOnlySpan<byte> files, Action<int, int, int, int> upload)
    {
        for (int slot = 0; slot < 3; slot++)
        {
            if (States[slot] == 1) { States[slot] = 2; upload(slot, Ids[slot], files[2 * Ids[slot]], Seconds[slot] != 0 ? files[2 * Ids[slot] + 1] : files[2 * Ids[slot]]); return -1; }
            if (States[slot] == 2) { States[slot] = 0; return -1; }
        }
        for (int slot = 0; slot < 3; slot++)
            if (Ids[slot] == portrait) { flags12C = flags12C & ~0x1cu | (uint)(slot & 7) << 2; return 0; }
        for (int tries = 0; tries < 3; tries++)
        {
            if (++Cursor >= 3) Cursor = 0;
            if (windows.Showing(Ids[Cursor])) continue;
            flags12C = flags12C & ~0x1cu | (uint)(Cursor & 7) << 2;
            Ids[Cursor] = (short)portrait; States[Cursor] = 1; Seconds[Cursor] = 0;
            if ((uint)(2 * portrait + 1) >= (uint)files.Length) throw new InvalidOperationException($"8009c154: portrait {portrait} is outside the file table 800ae1e0.");
            if (files[2 * portrait + 1] != files[2 * portrait]) Seconds[Cursor] = 1;
            return -1;
        }
        return -1;
    }
}
