// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace Xeno.Battling;

/// <summary>One item of a menu record (0x14 bytes): +0 flags (1 the handler runs every frame, 2 the item takes the
/// widest half width, 4 the cursor skips it), +1 the help message, +4 the text, +8 the handler, +0xc its argument,
/// +0x12 the text's half width (800812bc). Flags and help change at run time (80080848..80080878, 8007fcd0..).</summary>
public sealed class BattlingMenuItem
{
    public uint Address;
    public byte Flags, Help;
    public string Text="";
    public uint Handler;
    public int Argument;
    public short HalfWidth;
}

/// <summary>One menu record of 800915ac (60 bytes): +0 layout (0 centred column, else a left-aligned column that much
/// wider), +4 items, +8 count, +0xa parent record, +0xc draw hook, +0x12 cursor, +0x14 top line, +0x16 left column, and
/// the box tile 800812bc builds at +0x1c (+0x24 x, +0x26 y, +0x28 width, +0x2a height; copied to +0x2c for the
/// second buffer).</summary>
public sealed class BattlingMenuRecord
{
    public uint Address;
    public byte Layout;
    /// <summary>Index of the record's first item in <see cref="BattlingMenu.Items"/> (the item arrays are contiguous).</summary>
    public int First;
    public short Count, Parent;
    public uint Hook;
    public short Cursor, Top, Left, BoxX, BoxY, BoxWidth, BoxHeight;
}

/// <summary>A glyph the text printer 8007e964 put down: character, cursor and the colour bytes 800926f0/f4/f8.</summary>
public readonly record struct BattlingMenuGlyph(char Code, short X, short Y, byte Red, byte Green, byte Blue, int Scale=0x100);

public enum BattlingMenuEventKind
{
    /// <summary>8008eb4c(A): an interface sound.</summary>
    Sound,
    /// <summary>8008509c(A = player, B = Gear): the player's record takes the Gear (+0x909) and its file is loaded.</summary>
    LoadGear,
    /// <summary>80085134(A = player): the player's Gear file is released.</summary>
    ReleaseGear,
    /// <summary>80081100(A = message, B = line): the help line shows message A of the program's text (80081094).</summary>
    Help,
    /// <summary>80080ae8: the captured backdrop is drawn back (fade step).</summary>
    Backdrop,
    /// <summary>80080b58: the fight picture is captured as the menu's backdrop.</summary>
    Capture,
    /// <summary>80039ff8: every sound effect stops.</summary>
    StopSounds,
    /// <summary>8007f258(portraits, 1): the versus screen of the Gear select is drawn.</summary>
    Versus,
    /// <summary>800719f0: the tutorial starts (program state 7, game kind 5).</summary>
    Tutorial,
    /// <summary>800851d4: the program leaves for the field (options saved, module 1, launch byte 1).</summary>
    Exit,
    /// <summary>80083c0c(A): the program state request.</summary>
    ProgramState,
    /// <summary>80080780's first run: the 49 Gear pictures are uploaded (80044894 x 98).</summary>
    Pictures,
    /// <summary>8007f854: both fighter records' +0xd4 take the bits A.</summary>
    Marks,
}

public readonly record struct BattlingMenuEvent(BattlingMenuEventKind Kind, int A=0, int B=0);

/// <summary>The pad as the menu reads it for one frame: per port the held (80059570/4), repeat (800594a4/8) and pressed
/// (8005948c/90) words, the analog stick bytes (x 80059438/c, y 80059430/4), the pad type 80035734 reports, and the
/// vertical-blank counter 80059488 the cursor colour pulses with.</summary>
public struct BattlingMenuPad
{
    public ushort Held0, Repeat0, Pressed0, Held1, Repeat1, Pressed1;
    public byte StickX0, StickY0, StickX1, StickY1, Type0, Type1;
    public int Vsync;
}

/// <summary>
/// The Battling program's own menu (program state 0 and its pause menus), as the program runs it: the state handler
/// 80081d2c, the record engine 8008162c (input) and 8008151c (the text it prints), the eight records of 800915ac and
/// their item handlers and draw hooks, the Gear select 80081a44 / 8007fbec, the pause 80080c48 the fight enters it
/// through and the option word 8006f980. Every handler is the one implementation of its retail routine, keyed by the
/// routine's address as the records name it. Presentation (sounds, Gear files, the help line, the backdrop, the
/// versus screen) leaves as <see cref="Events"/>; the printed text as <see cref="Glyphs"/>.
/// </summary>
public sealed class BattlingMenu
{
    public const uint Records=0x800915ac;
    public const int RecordCount=8, RecordSize=60, ItemSize=0x14;
    public const int PauseMenu=0, OptionsMenu=1, ConfirmMenu=2, Main=3, Versus=4, FirstGear=5, SecondGear=6, PracticeMenu=7;

    readonly BattlingProgram _program;
    readonly Dictionary<char,int> _lookup;
    readonly BattlingGlyph[] _glyphs;
    readonly string[] _levels, _practice, _gearNames;
    readonly int[] _speeds;
    readonly byte[] _rates;
    readonly short[] _unlock;

    /// <summary>Every item of the eight records in address order (the arrays are contiguous, 80091368..800915ab).</summary>
    public readonly List<BattlingMenuItem> Items=new();
    public readonly BattlingMenuRecord[] Menus=new BattlingMenuRecord[RecordCount];

    // ---- program globals ---------------------------------------------------------------------------------------
    /// <summary>[80092734] the record shown (-1 none), [80092738] the one before.</summary>
    public int Current=-1, Previous=-1;
    /// <summary>u8 [800928fc]: the port the menu reads (the player who paused).</summary>
    public byte Reader;
    /// <summary>[80091364]: the port of the record engine's current call.</summary>
    public int Port;
    /// <summary>u8 [80099d98] computer level, [80099d9a] frame-rate option, [80099d9b]/[80099d9c] vibration of player
    /// 1/2, [80099d9d]/[80099d9e] computer-driven players, [80099d9f] round wins of a bout, [80099da1] motion-speed
    /// option, [80099da2] the practice behaviour.</summary>
    public byte Level, FrameRate, FirstVibration, SecondVibration, FirstComputer, SecondComputer, Rounds, MotionOption, Practice;
    /// <summary>[8009292c] and the halfword [80099da4]: the motion speed of the option (table 8009130c).</summary>
    public int MotionSpeed=0x100;
    public short MotionSpeedHalf;
    /// <summary>u8 [80092884] the rubber band, [800928c8] the game kind, [80092924] the start request, [80092794] the
    /// program state, [80092940] the Gear pictures uploaded.</summary>
    public byte Tether;
    public int GameKind, Start, ProgramState=-1, PicturesLoaded;
    /// <summary>[80092710]: bit 0 player 1 chose, bit 1 player 2 chose; [80092700]/[80092704] the list cursors;
    /// [80092754] player 2's list active; [80092714..80092728] the cursors as a mode starts.</summary>
    public int Chosen, FirstCursor, SecondCursor=1, SecondActive, StartFirst, StartSecond;
    /// <summary>u8 [8009273c]/[80092740] the help message each line shows, [80092744] the item help pending.</summary>
    public int FirstHelp, SecondHelp, PendingHelp;
    /// <summary>u8 [80092764]: the stick-deflection notice latch.</summary>
    public byte Notice;
    /// <summary>u8 [80092758] backdrop shown, [8009275c] capture pending, [800926fc] fade steps.</summary>
    public byte Backdrop, Capture, Fade;
    /// <summary>[8009272c]/[80092730]: the Gear line of player 1/2 under the cursor (8007fbec).</summary>
    public int FirstOnGear, SecondOnGear;
    /// <summary>[80092950]: rounds started (the round init counts; 8007f8e4 reads and lowers it).</summary>
    public int RoundsStarted;
    /// <summary>[800912f0]: set by CONTINUE BOUT / RETURN TO PRACTICE (8007f854).</summary>
    public int Continued;
    /// <summary>Kernel u16 [8006ef64]: the progress the Gear list of the program's own menu compares with rule record
    /// +4; u8 [8005061c] the launch byte.</summary>
    public ushort Progress;
    public byte Launch;
    /// <summary>[800928ec] / [80092888]: the selectable Gears (8007eee8).</summary>
    public readonly List<int> Gears=new();
    /// <summary>Fighter +0x909 of player 1 and 2 as 8008509c sets them.</summary>
    public readonly int[] PlayerGears=new int[2];
    /// <summary>[800926e8]/[800926ec] the text cursor, [800926f0]/[f4]/[f8] the text colour, [800912dc] the text scale.</summary>
    public short TextX, TextY;
    public byte TextRed=0xff, TextGreen=0xff, TextBlue=0xff;
    public int TextScale;
    /// <summary>u16 [8006f980]: the saved options word (80088a40 / 80088af8).</summary>
    public uint OptionWord;

    public readonly List<BattlingMenuGlyph> Glyphs=new();
    public readonly List<BattlingMenuEvent> Events=new();
    BattlingMenuPad _pad;
    ushort _held, _repeat, _pressed;

    public BattlingMenu(BattlingProgram program)
    {
        _program=program??throw new ArgumentNullException(nameof(program));
        _lookup=program.GlyphLookup(); _glyphs=program.Glyphs();
        // 80081b68 / 8008151c / 8007f9a0 guards: the routines this owner implements are the program's.
        Require(0x8008162c,0x27bdffc0); Require(0x8008151c,0x27bdffd8); Require(0x80081d34,0x27bdffe0); Require(0x80081a44,0x3c028009);
        Require(0x8007ff70,0x27bdffe8); Require(0x80080964,0x340200ff); Require(0x800812bc,0x27bdffc8); Require(0x8007e964,0x3c038009);
        TextScale=(int)program.Word(0x800912dc);
        _levels=Strings(0x800912f4,3); _practice=Strings(0x8009132c,14); _gearNames=program.GearNames();
        _speeds=new int[8]; for (int index=0;index<8;index++) _speeds[index]=(int)program.Word(0x8009130c+(uint)index*4);
        _rates=program.Bytes(0x80091300,5).ToArray();
        var rules=program.RuleRecords(); _unlock=new short[BattlingProgram.GearCount];
        for (int gear=0;gear<_unlock.Length;gear++) _unlock[gear]=BinaryPrimitives.ReadInt16LittleEndian(rules.AsSpan(gear*BattlingProgram.RuleRecordSize+4));
        uint firstItems=uint.MaxValue, lastItem=0;
        for (int index=0;index<RecordCount;index++)
        {
            uint at=Records+(uint)(index*RecordSize), items=program.Word(at+4); short count=program.Half(at+8);
            firstItems=Math.Min(firstItems,items); lastItem=Math.Max(lastItem,items+(uint)(count*ItemSize));
        }
        if (lastItem!=Records) throw new InvalidDataException("The Battling menu items do not end at the records.");
        for (uint at=firstItems;at<lastItem;at+=ItemSize)
        {
            uint text=program.Word(at+4);
            Items.Add(new BattlingMenuItem { Address=at,Flags=program.Bytes(at,1)[0],Help=program.Bytes(at+1,1)[0],Text=String(text),Handler=program.Word(at+8),Argument=(int)program.Word(at+0xc),HalfWidth=program.Half(at+0x12) });
        }
        for (int index=0;index<RecordCount;index++)
        {
            uint at=Records+(uint)(index*RecordSize), items=program.Word(at+4);
            Menus[index]=new BattlingMenuRecord { Address=at,Layout=program.Bytes(at,1)[0],First=(int)((items-firstItems)/ItemSize),Count=program.Half(at+8),Parent=program.Half(at+0xa),
                Hook=program.Word(at+0xc),Cursor=program.Half(at+0x12),Top=program.Half(at+0x14),Left=program.Half(at+0x16) };
        }
    }

    void Require(uint address, uint word) { if (_program.Word(address)!=word) throw new InvalidDataException($"Unexpected Battling menu code at {address:x8}."); }
    string[] Strings(uint table, int count) { var strings=new string[count]; for (int index=0;index<count;index++) strings[index]=String(_program.Word(table+(uint)index*4)); return strings; }
    string String(uint address)
    {
        var bytes=_program.Bytes(address,1); int length=0;
        while (_program.Bytes(address+(uint)length,1)[0]!=0) length++;
        return System.Text.Encoding.Latin1.GetString(_program.Bytes(address,length));
    }

    public BattlingMenuItem Item(int record, int index)=>ItemAt(Menus[record].First+index);
    /// <summary>The flags byte the engine reads for an item index past the arrays: the bytes of the records that follow.</summary>
    BattlingMenuItem ItemAt(int index)
    {
        if ((uint)index<(uint)Items.Count) return Items[index];
        uint at=Items[0].Address+(uint)(index*ItemSize);
        return new BattlingMenuItem { Address=at,Flags=_program.Bytes(at,1)[0] };
    }
    int RecordIndex(int index)=>index;

    /// <summary>
    /// 800814ac: every record's layout (800812bc): each item's half width (8007eb6c / 2) and the widest; flag-2 items take
    /// the widest; cursor 0; the box tile at x 0x96 - widest, y (0x6d - count * 10) - 10, width widest * 2 + 0x14, height
    /// count * 0x14 + 0x14; top line 0x6d - count * 10; a layout byte widens the box by itself, moves it left by half and
    /// sets the left column 0xa0 - layout / 2 - widest. Then no record shown, list cursors 0 and 1 (800814e8..800814f8).
    /// </summary>
    public void Initialise()
    {
        foreach (var menu in Menus)
        {
            int widest=0;
            for (int index=0;index<menu.Count;index++)
            {
                var item=Item(Array.IndexOf(Menus,menu),index);
                short half=(short)(Width(item.Text)/2); item.HalfWidth=half; widest=Math.Max(widest,half);
            }
            menu.BoxWidth=(short)(widest*2+0x14); menu.BoxX=(short)(0x96-widest); menu.Cursor=0;
            menu.Top=(short)(0x6d-menu.Count*10); menu.BoxHeight=(short)(menu.Count*0x14+0x14); menu.BoxY=(short)(menu.Top-10);
            for (int index=0;index<menu.Count;index++) { var item=Item(Array.IndexOf(Menus,menu),index); if ((item.Flags&2)!=0) item.HalfWidth=(short)widest; }
            if (menu.Layout!=0)
            {
                menu.BoxWidth+=menu.Layout; menu.BoxX-=(short)(menu.Layout>>1);
                menu.Left=(short)(0xa0-(menu.Layout>>1)-widest);
            }
        }
        TextRed=TextGreen=TextBlue=0xff;
        Current=-1; FirstCursor=0; SecondCursor=1;
    }

    /// <summary>8007eee8 / 8007eefc: the selectable Gears: all 49, or for the program's own menu (launch 1) those whose
    /// rule record +4 is not above the progress word 8006ef64.</summary>
    public void BuildGearList()
    {
        Gears.Clear();
        for (int gear=0;gear<BattlingProgram.GearCount;gear++) if (Launch!=1 || _unlock[gear]<=Progress) Gears.Add(gear);
    }

    /// <summary>80088af8: with a launch byte the option word 8006f980 is read: bits 0..3 = 1 valid (bit 4 / 5 the
    /// vibrations, 6..12 the rounds, 13..15 the level; bit 16 clears the 8 bytes before the word); else the defaults
    /// (rounds 2) are saved.</summary>
    public void LoadOptions()
    {
        if (Launch==0) return;
        if ((OptionWord&0xf)==1)
        {
            FirstVibration=(byte)(OptionWord>>4&1); SecondVibration=(byte)(OptionWord>>5&1); Rounds=(byte)(OptionWord>>6&0x7f); Level=(byte)(OptionWord>>13&7);
        }
        else { FirstVibration=0; SecondVibration=0; Rounds=2; Level=0; SaveOptions(); }
    }

    /// <summary>80088a40: with a launch byte the options go into the word 8006f980.</summary>
    public void SaveOptions()
    {
        if (Launch==0) return;
        uint word=OptionWord&0xfffffff0|1;
        word=word&~0x10u|(uint)(FirstVibration&1)<<4;
        word=word&~0x20u|(uint)(SecondVibration&1)<<5;
        word=word&~0x1fc0u|(uint)(Rounds&0x7f)<<6;
        word=word&0xffff1fffu|(uint)(Level&7)<<13;
        OptionWord=word;
    }

    // ---- text ----------------------------------------------------------------------------------------------------

    BattlingGlyph Glyph(char code)=>_lookup.TryGetValue(code,out int glyph)?_glyphs[glyph]
        : throw new InvalidDataException($"The Battling menu text has '{code}' without a glyph (8007eb6c reads through a null record).");

    /// <summary>8007eb6c: the printed width: every character's glyph width times the scale >> 8, plus 2.</summary>
    public int Width(string text)
    {
        int width=0;
        foreach (char code in text) width+=2+(Glyph(code).Width*TextScale>>8);
        return width;
    }

    /// <summary>8007e964 for each character (no glyph: nothing, no advance; '(' advances only), the cursor kept.</summary>
    void Print(string text)
    {
        foreach (char code in text)
        {
            if (!_lookup.TryGetValue(code,out int index)) continue;
            var glyph=_glyphs[index];
            if (code!='(') Glyphs.Add(new BattlingMenuGlyph(code,TextX,TextY,TextRed,TextGreen,TextBlue,TextScale));
            TextX=(short)(TextX+2+(glyph.Width*TextScale>>8));
        }
    }

    /// <summary>8007ebe0 (left), 8007ec54 (centred), 8007ecf0 (right), 8007ed84 (shifted left): the column returns, the
    /// line moves down 0x14.</summary>
    void Left(string text) { short x=TextX; Print(text); TextX=x; TextY+=0x14; }
    void Centred(string text) { short x=TextX; TextX=(short)(TextX-Width(text)/2); Print(text); TextX=x; TextY+=0x14; }
    void Right(string text) { short x=TextX; TextX=(short)(TextX-Width(text)); Print(text); TextX=x; TextY+=0x14; }
    void Shifted(string text, int offset) { short x=TextX; TextX=(short)(TextX-offset); Print(text); TextX=x; TextY+=0x14; }

    /// <summary>8007e894(x, y), then 8007ec54 for each line: text the fight prints through the same printer (the
    /// announcer of 800751c8, the victory text of 8007ae10).</summary>
    public void PrintCentred(short x, short y, params string[] lines) { TextX=x; TextY=y; foreach (var line in lines) Centred(line); }

    /// <summary>8007e894(x, y), then 8007ebe0 for each line.</summary>
    public void PrintLeft(short x, short y, params string[] lines) { TextX=x; TextY=y; foreach (var line in lines) Left(line); }

    /// <summary>
    /// 8007661c(fighter): the practice read-out of the player's last combo (80096fb8 + 20 * player): at (0x14, 0x0a)
    /// (player 2: x 0xb4; outside practice y 0xb2) its name (the combo name table 80091198, ETHER for the shot (8009112c)
    /// at scale 0xe7, nothing for the rest), at x + 0x34 "STR:" and its damage, a line down "FRAME:" and the start and
    /// last animation clocks in frames (>> 4).
    /// </summary>
    public void Readout(in BattlingComboReadout readout, bool secondPlayer, bool practice)
    {
        short x=(short)(secondPlayer?0xb4:0x14), y=(short)(practice?0xa:0xb2);
        uint name=readout.ComboState switch { BattlingComboReadout.Shot=>_program.Word(0x8009112c), BattlingComboReadout.Rest=>0x8006fc74, var state=>_program.Word(0x80091198+(uint)state*4) };
        TextScale=readout.ComboState==BattlingComboReadout.Shot?0xe7:0x100;
        PrintLeft(x,y,String(name));
        TextScale=0x100;
        var invariant=System.Globalization.CultureInfo.InvariantCulture;
        PrintLeft((short)(x+0x34),y,"STR:"+readout.Damage.ToString(invariant));
        PrintLeft(x,(short)(y+0x14),string.Format(invariant,"FRAME:{0}-{1}",readout.StartClock>>4,readout.LastClock>>4));
    }

    /// <summary>The level names 800912f4 (8007f97c).</summary>
    public string LevelName(int level)=>_levels[level];

    /// <summary>80080d10: the printer's glyph count back to 0 (after 80080d20 linked them).</summary>
    public void ClearGlyphs() => Glyphs.Clear();

    /// <summary>8007ee08: the selected line pulses red (vertical blanks * 20) on green, else white.</summary>
    void Highlight(bool selected)
    {
        if (selected) { TextGreen=0xff; TextBlue=0; TextRed=(byte)(_pad.Vsync*20); }
        else TextRed=TextGreen=TextBlue=0xff;
    }
    /// <summary>8007f948(record, line).</summary>
    void Line(BattlingMenuRecord menu, int line)=>Highlight(menu.Cursor==line);

    void Sound(int id)=>Events.Add(new(BattlingMenuEventKind.Sound,id));
    void State(int state) { ProgramState=state; Events.Add(new(BattlingMenuEventKind.ProgramState,state)); }

    // ---- frame ---------------------------------------------------------------------------------------------------

    /// <summary>80081d2c: one frame of program state 0.</summary>
    public void Frame(in BattlingMenuPad pad)
    {
        _pad=pad; Glyphs.Clear(); Events.Clear(); Portraits.Clear();
        if (Capture!=0) { Events.Add(new(BattlingMenuEventKind.Backdrop)); Capture=0; }
        int menu=Current;
        if (menu==FirstGear) { GearSelect(); return; }
        if (menu>=0)
        {
            if ((pad.Pressed0&1)!=0 && Fade<5) { Fade++; Events.Add(new(BattlingMenuEventKind.Backdrop)); }
            Input(menu,Reader);
        }
        Draw(Current);
    }

    /// <summary>8008162c(record, port).</summary>
    void Input(int record, int port)
    {
        var menu=Menus[record]; var item=ItemAt(menu.First+menu.Cursor);
        if (port==0 || record==PracticeMenu)
        {
            Help(PendingHelp,0);
            PendingHelp=ItemAt(menu.First+menu.Cursor).Help;
        }
        Port=port;
        int type;
        int x, y;
        if (port==1) { _held=_pad.Held1; _repeat=_pad.Repeat1; _pressed=_pad.Pressed1; type=_pad.Type1; x=_pad.StickX1-0x80; y=_pad.StickY1-0x80; }
        else if (port==0) { _held=_pad.Held0; _repeat=_pad.Repeat0; _pressed=_pad.Pressed0; type=_pad.Type0; x=_pad.StickX0-0x80; y=_pad.StickY0-0x80; }
        else throw new InvalidOperationException($"The Battling menu reads port {port}.");
        if ((uint)(type-3)<2 && BattlingMath.SquareRoot0(x*x+y*y)>=0x41)
        {
            if (Notice==0) { Sound(0x24); Notice=1; }
        }
        else Notice=0;
        if (item.Handler!=0)
        {
            if ((item.Flags&1)!=0) Handle(item.Handler,item.Argument);
            else if ((_pressed&0x20)!=0) { Sound(0x21); Handle(item.Handler,item.Argument); }
        }
        if (Current<0) return;
        if ((_pressed&0x40)!=0 && !(port==1 && record==SecondGear))
        {
            int parent=menu.Parent;
            if (Current!=parent) { Go(parent); Sound(0x22); }
            else if ((ushort)(parent-5)<2) { Go(parent); Sound(0x22); }
            else Sound(0x24);
        }
        if ((_repeat&0x1000)!=0)
        {
            Sound(0x1e);
            menu.Cursor--;
            if (menu.Cursor<0) menu.Cursor=(short)(menu.Count-1);
            if ((ItemAt(menu.First+menu.Cursor).Flags&4)!=0) menu.Cursor--;
        }
        if ((_repeat&0x4000)!=0)
        {
            Sound(0x1e);
            short before=menu.Cursor; menu.Cursor++;
            if ((ItemAt(menu.First+menu.Cursor).Flags&4)!=0) menu.Cursor=(short)(before+2);
        }
        if (menu.Cursor<0) menu.Cursor=(short)(menu.Count-1);
        if (menu.Cursor>=menu.Count) menu.Cursor=0;
        if ((ItemAt(menu.First+menu.Cursor).Flags&4)!=0) menu.Cursor--;
    }

    /// <summary>80080964(n): 0xff returns to the previous record; else the record n is shown and the current one kept.</summary>
    public void Go(int record)
    {
        if (record==0xff) { Current=Previous; return; }
        Previous=Current; Current=record;
    }

    /// <summary>80081100(message, line): the help line takes a message once it changes (80081094 renders it).</summary>
    void Help(int message, int line)
    {
        if (line==0) { if ((byte)message==FirstHelp) return; FirstHelp=(byte)message; }
        else { if ((byte)message==SecondHelp) return; SecondHelp=(byte)message; }
        Events.Add(new(BattlingMenuEventKind.Help,(byte)message,line));
    }

    /// <summary>8008151c(record): the record's lines (centred on 0xa0 by half widths, or left-aligned at the left column),
    /// each in the selection colour, then its hook.</summary>
    void Draw(int record)
    {
        if (record<0 || record==FirstGear) return;
        var menu=Menus[record];
        TextX=menu.Layout!=0?menu.Left:(short)0xa0; TextY=menu.Top;
        for (int index=0;index<menu.Count;index++)
        {
            Line(menu,index); var item=ItemAt(menu.First+index);
            if (menu.Layout!=0) Left(item.Text); else Shifted(item.Text,item.HalfWidth);
        }
        if (menu.Hook!=0) Hook(menu.Hook,menu);
    }

    void Hook(uint hook, BattlingMenuRecord menu)
    {
        switch (hook)
        {
            case 0x8007f9a0:
                // The options' values, right-aligned at the box's right edge less 10.
                TextX=(short)(menu.BoxX+menu.BoxWidth-10); TextY=menu.Top; Highlight(false);
                Line(menu,0); Right(_levels[Level]);
                Line(menu,1); Right((MotionOption+1).ToString());
                MotionSpeed=_speeds[MotionOption]; MotionSpeedHalf=(short)MotionSpeed;
                Line(menu,2); Right(_rates[FrameRate]+"FPS");
                Line(menu,3); Right(FirstComputer!=0?"COM":"USER1");
                Line(menu,4); Right(SecondComputer!=0?"COM":"USER2");
                Highlight(false); break;
            case 0x8007fb0c:
                TextX=(short)(menu.BoxX+menu.BoxWidth-10); TextY=menu.Top; Highlight(false);
                Right("");
                Line(menu,1); Right(_practice[Practice]);
                Help(Practice+0x15,1);
                Line(menu,2); Right(_rates[FrameRate]+"FPS");
                Highlight(false); break;
            case 0x8007fe48:
                Highlight(false); TextX=(short)(menu.BoxX+menu.BoxWidth-10); TextY=menu.Top;
                Right(""); Right(""); Right(""); Right("");
                Line(menu,4); Right(Rounds!=0?Rounds.ToString():"#");
                Line(menu,5); Right(_levels[Level]);
                Line(menu,6); Right(Tether!=0?"ON":"OFF");
                Highlight(false); break;
            default: throw new NotSupportedException($"Battling menu hook {hook:x8} is not ported.");
        }
    }

    // ---- handlers ------------------------------------------------------------------------------------------------

    /// <summary>8007ff70(value, maximum, mode): right (0x2000) adds and left (0x8000) subtracts one (mode 4 the other
    /// way) on the pressed word (mode 2: the repeat word); mode 1 wraps, else clamps (a clamp is no change). A change
    /// sounds 0x20.</summary>
    int Step(int value, int maximum, int mode)
    {
        int step=(mode&4)!=0?-1:1; ushort word=(mode&2)!=0?_repeat:_pressed; bool changed=false;
        if ((word&0x2000)!=0) value+=step;
        if ((word&0x8000)!=0) value-=step;
        if ((word&0xa000)!=0) changed=true;
        if ((mode&1)!=0) { if (value==-1) value=maximum; if (maximum<value) value=0; }
        else
        {
            if (value==-1) { changed=false; value=0; }
            if (maximum<value) { changed=false; value=maximum; }
        }
        if (changed) Sound(0x20);
        return value;
    }

    void Handle(uint handler, int argument)
    {
        switch (handler)
        {
            case 0x8007f854: // CONTINUE BOUT / RETURN TO PRACTICE
                Continued=1; State(1); Current=-1; ClearHelp();
                // Both fighters' +0xd4 take bits 2 and 3 (80098800, 800970e4).
                Events.Add(new(BattlingMenuEventKind.Marks,0xc)); break;
            case 0x8007f8e4: // YES (give up) / EXIT PRACTICE MODE
                Resume(0);
                if (Rounds!=0 || RoundsStarted==1) State(3);
                else { RoundsStarted--; State(6); }
                break;
            case 0x80080964: Go(argument); break;
            case 0x80080054: Level=(byte)Step(Level,2,0); break;
            case 0x80080090: MotionOption=(byte)Step(MotionOption,7,2); break;
            case 0x800800cc: FrameRate=(byte)Step(FrameRate,4,2); break;
            case 0x80080108: FirstVibration=(byte)Step(FirstVibration,1,1); break;
            case 0x80080144: SecondVibration=(byte)Step(SecondVibration,1,1); break;
            case 0x80080180: FirstComputer=(byte)Step(FirstComputer,1,1); break;
            case 0x800801bc: SecondComputer=(byte)Step(SecondComputer,1,1); break;
            case 0x800801f8: Rounds=(byte)Step(Rounds,3,2); break;
            case 0x80080234: Tether=(byte)Step(Tether,1,1); break;
            case 0x80080268: Practice=(byte)Step(Practice,0xd,3); break;
            case 0x800802a4: FirstGearItem(); break;
            case 0x8008040c: SecondGearItem(); break;
            case 0x80080780: StartMode(argument); break;
            case 0x80080920: Start=1; Events.Add(new(BattlingMenuEventKind.Tutorial)); LoadGear(0,0); LoadGear(1,1); break;
            case 0x800851d4: SaveOptions(); Events.Add(new(BattlingMenuEventKind.Exit)); Launch=1; break;
            default: throw new NotSupportedException($"Battling menu handler {handler:x8} is not ported.");
        }
    }

    /// <summary>8007f834: both help lines and the pending help cleared.</summary>
    void ClearHelp() { SecondHelp=0; FirstHelp=0; PendingHelp=0; }

    void LoadGear(int player, int gear) { PlayerGears[player]=gear; Events.Add(new(BattlingMenuEventKind.LoadGear,player,gear)); }

    /// <summary>80080780(kind): the Gear pictures once; the game kind; the Gear select's records (player 2's line help 0x27/0x28
    /// for two computers, else 0x25/0x26; parents 3 or 4 for practice, 5); program state 1; choices cleared, the cursors
    /// kept as the mode's start; the first Gear record.</summary>
    void StartMode(int kind)
    {
        if (PicturesLoaded==0) { Events.Add(new(BattlingMenuEventKind.Pictures)); PicturesLoaded=1; }
        GameKind=kind;
        Menus[FirstGear].Parent=(short)(kind==4?3:4); Menus[SecondGear].Parent=5;
        if (kind==3) { Item(FirstGear,0).Help=0x27; Item(SecondGear,0).Help=0x28; }
        else { Item(FirstGear,0).Help=0x25; Item(SecondGear,0).Help=0x26; }
        State(1);
        Chosen=0; StartFirst=FirstCursor; StartSecond=SecondCursor;
        Go(FirstGear);
    }

    /// <summary>80080c48(n): every sound stops, sound 0x1f; n 1 pauses a bout (record 0, its cursor 0, the confirmation's on
    /// NO), n 2 pauses practice (record 7, cursor on AI); both: program state 0, backdrop on, fade 0, capture pending and
    /// the fight picture captured. Any other n resumes the fight (8007f8b4: state 1, no record, help cleared).</summary>
    public void Pause(int mode)
    {
        Events.Clear();
        Resume(mode);
    }

    void Resume(int mode)
    {
        Events.Add(new(BattlingMenuEventKind.StopSounds)); Sound(0x1f);
        if (mode==1) { Current=-1; Go(PauseMenu); Menus[PauseMenu].Cursor=0; Menus[ConfirmMenu].Cursor=1; }
        else if (mode==2) { Current=-1; Go(PracticeMenu); Menus[PracticeMenu].Cursor=1; }
        else { State(1); Current=-1; ClearHelp(); return; }
        State(0); Backdrop=1; Fade=0; Capture=1; Events.Add(new(BattlingMenuEventKind.Capture));
    }

    /// <summary>
    /// 80079f50..8007a044 in the fight update: a pause is asked when either port pressed start (0x800) after the countdown
    /// fell below 0x14, or when port 1 has no pad, or in a two-player bout (kind 2) when port 2 has none. The reader is
    /// port 1 when it pressed start or has no pad; else port 2, unless player 2 is computer-driven (no pause). The
    /// scripted bout (800928c4) never pauses. Returns the 80080c48 mode (2 in practice, kind 4; else 1) or 0.
    /// </summary>
    public int PauseRequest(ushort pressed0, ushort pressed1, int countdown, int type0, int type1, bool secondComputer, byte hpFloor, int gameKind)
    {
        bool asked=((pressed0|pressed1)&0x800)!=0 && countdown<0x14 || type0==0 || type1==0 && gameKind==2;
        if (!asked) return 0;
        if ((pressed0&0x800)!=0 || type0==0) Reader=0;
        else if (secondComputer) return 0;
        else Reader=1;
        if (hpFloor!=0) return 0;
        return gameKind==4?2:1;
    }

    // ---- Gear select ---------------------------------------------------------------------------------------------

    /// <summary>800802a4: player 1's Gear line (every frame): circle on port 1 takes the choice back; otherwise the list
    /// cursor steps on the repeat word (wrapping, skipping player 2's Gear unless square is held or both were equal) and
    /// cross on port 1 chooses (sound 0x21, 8008509c).</summary>
    void FirstGearItem()
    {
        if (Port==0 && (_pad.Pressed0&0x40)!=0) { Chosen&=~1; Events.Add(new(BattlingMenuEventKind.ReleaseGear,0)); Sound(0x22); }
        if ((Chosen&1)!=0) return;
        // The rebalanced program jumps past the test (80080358): both players may take the same Gear.
        bool same=FirstCursor==SecondCursor || _program.Rebalanced;
        do FirstCursor=Step(FirstCursor,Gears.Count-1,3);
        while (FirstCursor==SecondCursor && (_held&1)==0 && !same);
        if (Port!=0 || (_pad.Pressed0&0x20)==0) return;
        Chosen|=1; Sound(0x21); LoadGear(0,Gears[FirstCursor]);
    }

    /// <summary>8008040c: player 2's Gear line: circle takes back (outside two-player bouts the whole choice and player 2's
    /// file), the cursor steps like player 1's around player 1's Gear, cross chooses.</summary>
    void SecondGearItem()
    {
        if ((_pressed&0x40)!=0)
        {
            if (GameKind!=2) { Chosen=0; Events.Add(new(BattlingMenuEventKind.ReleaseGear,1)); Sound(0x22); return; }
            Chosen&=~2;
        }
        if ((Chosen&2)!=0) return;
        // The rebalanced program jumps past the test (800804d0).
        bool same=FirstCursor==SecondCursor || _program.Rebalanced;
        do SecondCursor=Step(SecondCursor,Gears.Count-1,3);
        while (FirstCursor==SecondCursor && (_held&1)==0 && !same);
        if ((_pressed&0x20)==0) return;
        Chosen|=2; Sound(0x21); LoadGear(1,Gears[SecondCursor]);
    }

    /// <summary>80081a44 by game kind (table 8007019c): player 1 then player 2 choose on port 1 (kinds 1, 3, 4: the
    /// computer's Gear chosen by the player), both ports at once in a two-player bout (kind 2: a chosen line's back
    /// leads to itself, parent 5, else 4); both chosen starts the bout; kind 5 turns player 2's cursor by one each frame
    /// until it is 3. Then the computer flags of the kind and the draw 8007fbec.</summary>
    void GearSelect()
    {
        switch (GameKind)
        {
            case 1: case 4:
                if (Chosen==1) { SecondActive=1; Input(SecondGear,0); }
                else if (Chosen==3) Start=1;
                else if (Chosen==0) { SecondActive=0; Input(FirstGear,0); }
                FirstComputer=0; SecondComputer=1; break;
            case 2:
                SecondActive=1;
                Menus[FirstGear].Parent=(short)((Chosen&1)!=0?5:4); Menus[SecondGear].Parent=(short)((Chosen&2)!=0?5:4);
                Input(FirstGear,0); Input(SecondGear,1);
                if (Chosen==3) Start=1;
                FirstComputer=0; SecondComputer=0; break;
            case 3:
                if (Chosen==1) { SecondActive=1; Input(SecondGear,0); }
                else if (Chosen==0) { SecondActive=0; Input(FirstGear,0); }
                else if (Chosen==3) Start=1;
                FirstComputer=1; SecondComputer=1; break;
            case 5:
                if (Chosen==1)
                {
                    if (SecondCursor==3) Chosen=3;
                    else
                    {
                        SecondCursor++;
                        if (Gears.Count<SecondCursor) SecondCursor-=Gears.Count;
                        if (SecondCursor<0) SecondCursor+=Gears.Count;
                    }
                }
                else if (Chosen==3) Start=1;
                else if (Chosen==0) Input(FirstGear,0);
                FirstComputer=0; SecondComputer=1; break;
        }
        GearSelectDraw();
    }

    // ---- the versus screen 8007f258 ----------------------------------------------------------------------------

    /// <summary>[80092718]/[80092724]: each side's slide of its neighbours (±0x24, eased by 2); [8009271c]/[80092728] the
    /// centre's slide (eased by 4).</summary>
    public int FirstSlide, FirstShift, SecondSlide, SecondShift;

    /// <summary>One portrait 8007f258 draws through 8007f05c(index, side, x, brightness).</summary>
    public readonly record struct Portrait(int Gear, int Side, int X, int Brightness);
    public readonly List<Portrait> Portraits=new();

    static int Ease(int value, int step)=>value==0?0:value>0?value-step:value+step;

    /// <summary>
    /// 8007f258: a cursor that moved since the last call starts its side's slide (±0x24, the other way when it wrapped by 4
    /// or more); the slides ease to 0 (neighbours by 2, the centre by 4); each side's centre is drawn at its slide's
    /// brightness and, while that side's choice is open, three neighbours from the table 800912e0 (by the slide's sign);
    /// then "VS" centred at (0xa0, 0x78) and the two names at (0x50, 0x78) and (0xf0, 0x78), each in the colour of its
    /// player's Gear line (8007ee08; 8007ee68 for a Gear whose kernel bit 8006f978 is set, which nothing here sets), and
    /// the colour back to white.
    /// </summary>
    public void VersusScreen()
    {
        Portraits.Clear();
        int d=StartFirst-FirstCursor;
        if (d!=0) { if (Math.Abs(d)>=4) d=-d; FirstSlide=FirstShift=d>0?-0x24:0x24; }
        d=StartSecond-SecondCursor;
        if (d!=0) { if (Math.Abs(d)>=4) d=-d; SecondSlide=SecondShift=d>0?-0x24:0x24; }
        FirstSlide=Ease(FirstSlide,2); FirstShift=Ease(FirstShift,4); SecondSlide=Ease(SecondSlide,2); SecondShift=Ease(SecondShift,4);
        StartFirst=FirstCursor; StartSecond=SecondCursor;
        static int Scaled(int value)=>value*64/36;
        var table=_program.Bytes(0x800912e0,16).ToArray();
        short T(int row, int word)=>BinaryPrimitives.ReadInt16LittleEndian(table.AsSpan(row*8+word*2));
        foreach (var (side,cursor,slide,shift,chosenBit) in (ReadOnlySpan<(int,int,int,int,int)>)[(0,FirstCursor,FirstSlide,FirstShift,1),(1,SecondCursor,SecondSlide,SecondShift,2)])
        {
            int row=slide>=0?1:0;
            Portraits.Add(new(GearAt(cursor),side,shift,Scaled(0x24-Math.Abs(shift))));
            if ((Chosen&chosenBit)!=0) continue;
            Portraits.Add(new(GearAt(cursor+T(row,0)),side,T(row,3)+slide,Scaled(Math.Abs(slide))));
            Portraits.Add(new(GearAt(cursor+T(row,1)),side,-0x24,0));
            Portraits.Add(new(GearAt(cursor+T(row,2)),side,0x24,0));
        }
        TextX=0xa0; TextY=0x78; Centred("VS");
        TextX=0x50; TextY=0x78; Highlight(FirstOnGear!=0); Centred(GearName(Gears[Wrap(FirstCursor)]));
        TextX=0xf0; TextY=0x78; Highlight(SecondOnGear!=0); Centred(GearName(Gears[Wrap(SecondCursor)]));
        Highlight(false);
    }

    /// <summary>8007f05c's wrap of a list index (once each way) into the list 800928ec of [80092888] Gears.</summary>
    int Wrap(int index) { int n=Gears.Count; if (index>n-1) index-=n; if (index<0) index+=n; return index; }
    int GearAt(int index)=>Gears[Wrap(index)];
    string GearName(int gear)=>_gearNames[gear];

    /// <summary>8007fbec: the vibration lines under each Gear (only for a type-4 pad of a human player whose choice is
    /// open; otherwise the line is skipped by the cursor), the "on the Gear line" flags, and the versus screen.</summary>
    void GearSelectDraw()
    {
        TextX=0xa0; TextY=0x8c;
        bool open=(Chosen&1)==0;
        FirstOnGear=open && Menus[FirstGear].Cursor==0?1:0;
        TextX=0x50; TextY=0x8c;
        if (_pad.Type0==4 && FirstComputer==0)
        {
            if (open) Line(Menus[FirstGear],1);
            Centred((FirstVibration&1)!=0?"VIBRATION ON":"VIBRATION OFF");
            Item(FirstGear,1).Flags&=0xfb;
        }
        else Item(FirstGear,1).Flags|=4;
        Highlight(false);
        open=(Chosen&2)==0 && SecondActive!=0;
        SecondOnGear=open && Menus[SecondGear].Cursor==0?1:0;
        TextX=0xf0; TextY=0x8c;
        if (_pad.Type1==4 && SecondComputer==0)
        {
            if (open) Line(Menus[SecondGear],1);
            Centred((SecondVibration&1)!=0?"VIBRATION ON":"VIBRATION OFF");
            Item(SecondGear,1).Flags&=0xfb;
        }
        else Item(SecondGear,1).Flags|=4;
        Highlight(false);
        // 8007f258: the versus screen, the owner's (VersusScreen with the portraits it lists).
        Events.Add(new(BattlingMenuEventKind.Versus));
    }

    /// <summary>800809d8: the program's own menu opens: sounds stop, the main record (3), the main and versus records'
    /// cursors 0, game kind 0, backdrop off, help cleared, no start, the Gear pictures to upload again.</summary>
    public void Open()
    {
        Events.Clear(); Events.Add(new(BattlingMenuEventKind.StopSounds));
        // The rebalanced program keeps the versus record's cursor (800916ae is no longer cleared at 80080a04).
        Current=-1; Go(Main); Menus[Main].Cursor=0; if (!_program.Rebalanced) Menus[Versus].Cursor=0;
        GameKind=0; Backdrop=0; ClearHelp(); Start=0; PicturesLoaded=0;
    }
}
