// SPDX-License-Identifier: AGPL-3.0-only
using System;

namespace Xeno.Combat;

/// <summary>One glyph of the party window's "Time" label (80073538): Scale 1000h is full size (80076a10), 800h half
/// size (80076a6c). Shadow marks the glyph 80076c34 recolours to grey 40h, semi-transparent with tpage bit 40h.</summary>
public readonly record struct PartyWindowSprite(int Glyph,int X,int Y,int Scale,bool Shadow);

/// <summary>The AP stock / fuel bar of one slot (80075168): a POLY_G4 from (X0,Y0) to (X1,Y1); Colour is the
/// 0xRRGGBB of its two top vertices (the bottom vertices keep colours set elsewhere, not established).</summary>
public readonly record struct PartyWindowBar(int X0,int Y0,int X1,int Y1,int Colour);

/// <summary>A gauge POLY_GT4 of 80075938, vertices in retail order (0 and 1 share the texture row v, 2 and 3 row v+4;
/// 0 and 2 sit at texture column 2*u, 1 and 3 at 2*(u+Width), byte-wrapped). Clut picks the colour row of the loaded
/// battle interface data: 0 work+a2ach (normal), 1 +a2b0h (status 7c bit 1000h), 2 +a2b2h (status 84h|86h bit 8000h; the rebalanced program adds a mounted Gear's +82h),
/// 3 +a2aeh (the command-area gauge).</summary>
public readonly record struct PartyWindowGauge(int X0,int Y0,int X1,int Y1,int X2,int Y2,int X3,int Y3,int Width,int Clut);

/// <summary>One AP divider of the attack page (8007fbe0): a LINE_F2 from (X0,Y) to (X1,Y).</summary>
public readonly record struct PartyWindowLine(int X0,int X1,int Y);

/// <summary>
/// The rest of the original party window, drawn every frame by the HUD 80076418 (only while 800c3e4c is 1 and
/// 800c492a is 0). Positions come from the overlay at install time: 800c3068 (HP digit columns, 24 halfwords per slot;
/// on foot uses entries 0..6, mounted 7..11, the same data <see cref="GearPartyWindow"/> reads from 800c3076),
/// 800c3254 (three slot offsets per layout, layout = filled party slots - 1) and 800c3202 (AP divider rows).
/// <list type="bullet">
/// <item>800742a0, for each slot whose dirty byte work2+7ch+slot is set and whose type byte 800c3eb6+slot*1ch is not
/// 7fh: <see cref="AppendRows"/>.</item>
/// <item>80075938 (+80075168) every frame: <see cref="Bar"/> and <see cref="Gauge"/>.</item>
/// <item>80073538 for each filled slot in state 0: <see cref="AppendTimeLabel"/>.</item>
/// <item>8007fbe0 each frame of an on-foot attack page (800806e8): <see cref="AppendDividers"/>.</item>
/// </list>
/// The slot selector byte (work+853dh+slot*1e4h, work = *800c3ea4) chooses what the AP stock / fuel parts show:
/// 1 the AP stock (800d32a0+slot*8, capped at 1ch by 80080a0c), 2 the fuel (entity +dch / capacity +deh). The only
/// write inside the battle overlay is 80082784, which stores 2 when a member boards (800d32a1 = 2), skipped for
/// character 7; the initial value comes from outside the overlay and is not established here.
/// </summary>
public static class BattlePartyWindow
{
    public const int Columns=72,LayoutOffsets=9,DividerRows=48,RowGlyphs=11,TimeLabelGlyphs=3,Dividers=6;
    public const int ClutNormal=0,ClutStatus1000=1,ClutStatus8000=2,ClutCommand=3;

    /// <summary>
    /// 800742a0 for one slot. First 80073380: the AP stock (selector 1) or fuel (any other selector) through 8008aaa0 in
    /// four small digits (glyph 83h + digit, y 37, x = offset + 4ah + 96 * slot + 6 * index), the value modulo 10000
    /// shown from the first non-zero power of ten. Then 80072f38 + 80072da8 (mounted, 800d32a1 != 0): Gear HP (entity
    /// +104h) in five big digits (glyph 67h + digit, y 16, columns 7..11), first digit HP / 10000 kept as a byte;
    /// or 80072f38 + 80072a9c (on foot): HP (entity +4ch, signed halfword) in three digits (columns 0..2, first digit
    /// HP / 100 kept as a byte), glyph 71h at column 3, maximum HP (+4eh) in up to three digits packed left from column 4
    /// (the HP digits stay right-aligned: a blank keeps its column). Leading zero
    /// bytes are blank, a byte of ffh is blank, and zero draws one digit. 80072938 shades every HP-pool glyph of the
    /// call: level 2 (red, 80h,0,0) when HP is at most maximum / 8, level 1 (yellow, 80h,80h,0) when at most maximum / 4,
    /// divisions rounding toward zero. Returns false for an unrepresentable value.
    /// </summary>
    public static bool AppendRows(Span<PartyWindowGlyph> output,ref int count,ReadOnlySpan<int> columns,ReadOnlySpan<int> offsets,int layout,int slot,bool mounted,int selector,long hp,long maxHp,long apStock,long fuel)
    {
        if(columns.Length!=Columns || offsets.Length!=LayoutOffsets || (uint)layout>2 || (uint)slot>2 || (uint)selector>255 || apStock<0 || apStock>255 || fuel<0 || fuel>32767)return false;
        if(mounted?(hp<0 || hp>int.MaxValue || maxHp<0 || maxHp>int.MaxValue):(hp<0 || hp>32767 || maxHp<0 || maxHp>32767))return false; // on foot 80072f38 sign-extends the halfwords.
        if(output.Length-count<RowGlyphs)return false;
        int offset=offsets[layout*3+slot];
        long points=selector==1?apStock:fuel;
        for(int index=0;index<4;index++)
        {
            int power=index switch{0=>1000,1=>100,2=>10,_=>1};
            if(index<3 && points<power)continue;
            output[count++]=new(0x83+(int)(points/power%10),offset+0x4a+96*slot+6*index,37,0);
        }
        int shade=hp<=maxHp/8?2:hp<=maxHp/4?1:0;
        Span<int> digits=stackalloc int[7];int length;
        if(mounted)
        {
            digits[0]=(int)(hp/10000&0xff);digits[1]=(int)(hp/1000%10);digits[2]=(int)(hp/100%10);digits[3]=(int)(hp/10%10);digits[4]=(int)(hp%10);
            Blank(digits[..5],4);length=5;
            for(int index=0;index<length;index++)if(digits[index]!=0xff)output[count++]=new(0x67+digits[index],columns[slot*24+7+index]+offset,16,shade);
            return true;
        }
        digits[0]=(int)(hp/100&0xff);digits[1]=(int)(hp/10%10);digits[2]=(int)(hp%10);
        digits[4]=(int)(maxHp/100&0xff);digits[5]=(int)(maxHp/10%10);digits[6]=(int)(maxHp%10);
        Blank(digits[..3],2);Blank(digits[4..],2);digits[3]=0x71-0x67;
        for(int index=0;index<4;index++)if(digits[index]!=0xff)output[count++]=new(0x67+digits[index],columns[slot*24+index]+offset,16,shade);
        // 80072a9c packs the maximum left: its column index (from 4) advances only when a digit is drawn.
        for(int index=4,column=4;index<7;index++)if(digits[index]!=0xff)output[count++]=new(0x67+digits[index],columns[slot*24+column++]+offset,16,shade);
        return true;
    }

    // 80072f38: leading zero bytes become ffh until the first non-zero byte (the last digit always stays).
    static void Blank(Span<int> digits,int leading){for(int index=0;index<leading && digits[index]==0;index++)digits[index]=0xff;}

    /// <summary>
    /// 80075168: the bar of one slot at (offset + 28h + 60h * slot, 22h)..(+ width, 26h). Selector 1: width 2 * AP stock,
    /// green (0,ffh,0). Selector 2: width = fuel * 100 / capacity (unsigned) * 5600 / 10000 (byte-exact 32-bit wrap);
    /// blue (0,0,ffh) at fuel at least capacity / 4, yellow (ffh,ffh,0) at least capacity / 8, else (ffh,7fh,7fh).
    /// Any other selector builds no bar (shown = false). Returns false for an unrepresentable value.
    /// 80073b64 draws it only after 80073538 has set work2+cch+slot.
    /// </summary>
    public static bool Bar(ReadOnlySpan<int> offsets,int layout,int slot,int selector,long apStock,long fuel,long capacity,out PartyWindowBar bar,out bool shown)
    {
        bar=default;shown=false;
        if(offsets.Length!=LayoutOffsets || (uint)layout>2 || (uint)slot>2 || (uint)selector>255 || apStock<0 || apStock>255 || fuel<0 || fuel>65535 || capacity<=0 || capacity>65535)return false;
        int x0=(short)(offsets[layout*3+slot]+0x28+0x60*slot);
        if(selector==1){bar=new(x0,0x22,(short)(x0+2*apStock),0x26,0x00ff00);shown=true;return true;}
        if(selector!=2)return true;
        uint percent=(uint)fuel*100/(uint)capacity;
        int width=(int)(((ulong)unchecked(percent*5600)*0xd1b71759UL)>>45);
        int colour=fuel>=capacity>>2?0x0000ff:fuel>=capacity>>3?0xffff00:0xff7f7f;
        bar=new(x0,0x22,(short)(x0+width),0x26,colour);shown=true;return true;
    }

    /// <summary>
    /// 80075938 for one filled slot. State byte work2+90h+slot 0 (idle): the Time gauge at (offset + 2dh + 60h * slot,
    /// 1ah)..(+ width, 1eh), width = 56% of (100 - readiness * 100 / saved readiness) (800d2e06 / 800d2df0 + slot*2,
    /// signed halfwords, 32-bit wrap); work2+7fh+slot = 1 lets 80073fb8 draw it. Any other state (the slot's turn,
    /// set to 3 by 8008023c and back to 0 by 800809a0): the command-area gauge (prim 6) from (0ch,ceh) up to
    /// (14h, ceh - 2 * width) with width = 56% of (100 - readiness), or of fuel * 100 / capacity for a mounted member other
    /// than character 7; it is drawn only while work2+cbh is set (work2+82h). Returns false for an unrepresentable value.
    /// </summary>
    public static bool Gauge(ReadOnlySpan<int> offsets,int layout,int slot,bool idle,bool mounted,int character,int readiness,int saved,long fuel,long capacity,int status7c,int status84,int status86,out PartyWindowGauge gauge)
    {
        gauge=default;
        if(offsets.Length!=LayoutOffsets || (uint)layout>2 || (uint)slot>2 || readiness<short.MinValue || readiness>short.MaxValue || saved<short.MinValue || saved>short.MaxValue || fuel<0 || fuel>65535 || capacity<0 || capacity>65535)return false;
        if(idle)
        {
            if(saved==0)return false;
            int width=Scale(100-unchecked(readiness*100)/saved);
            int x0=(short)(offsets[layout*3+slot]+0x2d+0x60*slot),x1=(short)(offsets[layout*3+slot]+0x2c+0x60*slot+width+1);
            int clut=((status84|status86)&0x8000)!=0?ClutStatus8000:(status7c&0x1000)!=0?ClutStatus1000:ClutNormal;
            gauge=new(x0,0x1a,x1,0x1a,x0,0x1e,x1,0x1e,width,clut);return true;
        }
        int fill;
        if(mounted && character!=7){if(capacity==0)return false;fill=Scale((int)(fuel*100/capacity));}
        else fill=Scale(100-readiness);
        int top=(short)(0xce-2*fill); // 800760a8: the quad is twice as tall as the texture span.
        gauge=new(0x0c,0xce,0x0c,top,0x14,0xce,0x14,top,fill,ClutCommand);return true;
    }

    // value * 5600 / 10000 with 32-bit wrap and the signed magic division (68db8badh >> 44) rounding toward zero.
    static int Scale(int percent){int value=unchecked(percent*5600);return (int)(((long)value*0x68db8bad)>>44)-(value>>31);}

    /// <summary>
    /// 80073538 state 0 (idle) for one filled slot: glyph 8fh ("Time") at (offset + 44h + 60h * slot, 1fh) full size,
    /// then glyphs 52h and 53h at (offset + 48h + 60h * slot, 1ch) half size, 53h shadowed. It sets work2+cch+slot, which
    /// lets 80073b64 draw the AP / fuel digits, the selector glyph lists and the bar of the slot. States 1..3 animate the
    /// bar towards (10h,98h) (800765c4, 80076710, 80025fa8) and are not converted; other states draw nothing.
    /// </summary>
    public static bool AppendTimeLabel(Span<PartyWindowSprite> output,ref int count,ReadOnlySpan<int> offsets,int layout,int slot)
    {
        if(offsets.Length!=LayoutOffsets || (uint)layout>2 || (uint)slot>2 || output.Length-count<TimeLabelGlyphs)return false;
        int x=offsets[layout*3+slot]+0x60*slot;
        output[count++]=new(0x8f,(short)(x+0x44),0x1f,0x1000,false);
        output[count++]=new(0x52,(short)(x+0x48),0x1c,0x800,false);
        output[count++]=new(0x53,(short)(x+0x48),0x1c,0x800,true);
        return true;
    }

    /// <summary>
    /// 8007fbe0(total, remaining) with total = state+2d5h (the turn's AP, 800d32a4+slot*8) and remaining = state+2d4h:
    /// it builds total - 1 lines from (0ch, 5eh + row) to (12h, 5eh + row), row = 800c3202[total * 6 + i], and 80073b64
    /// draws the first <c>remaining</c> of them (remaining - 1 when nothing is spent yet). Called only for an on-foot
    /// member (800d32a1 = 0). Totals outside 1..7 or remaining above total are rejected (retail would draw stale prims).
    /// </summary>
    public static bool AppendDividers(Span<PartyWindowLine> output,ref int count,ReadOnlySpan<int> rows,int total,int remaining)
    {
        if(rows.Length!=DividerRows || total<1 || total>7 || remaining<0 || remaining>total)return false;
        int drawn=remaining==total?remaining-1:remaining;
        if(output.Length-count<drawn)return false;
        for(int index=0;index<drawn;index++)output[count++]=new(0x0c,0x12,0x5e+(rows[total*6+index]&0xff));
        return true;
    }
}
