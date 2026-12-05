// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Xeno.Combat;

namespace Xeno.Tests.Domain;

/// <summary>The battle party window parts against retail 800742a0, 80075168, 80075938, 80073538 and 8007fbe0.</summary>
internal static class PartyWindowContracts
{
    static int[] Ints(JsonElement array) => ContractHelpers.Ints(array);

    public static void Run(string file)
    {
        using var fixture=JsonDocument.Parse(File.ReadAllText(file));var root=fixture.RootElement;
        int[] columns=Ints(root.GetProperty("columns")),offsets=Ints(root.GetProperty("offsets")),rows=Ints(root.GetProperty("mark_rows"));
        var texture=root.GetProperty("texture");int textureU=texture.GetProperty("u").GetInt32(),textureV=texture.GetProperty("v").GetInt32();int[] cluts=Ints(texture.GetProperty("cluts"));
        int cases=0,drawn=0;
        var glyphs=new PartyWindowGlyph[BattlePartyWindow.RowGlyphs];
        foreach(var test in root.GetProperty("rows").EnumerateArray())
        {
            int count=0;
            if(!BattlePartyWindow.AppendRows(glyphs,ref count,columns,offsets,test.GetProperty("layout").GetInt32(),test.GetProperty("slot").GetInt32(),test.GetProperty("mounted").GetInt32()!=0,test.GetProperty("selector").GetInt32(),
                test.GetProperty("hp").GetInt64(),test.GetProperty("max_hp").GetInt64(),test.GetProperty("ap_stock").GetInt64(),test.GetProperty("fuel").GetInt64()))throw new Exception("Native party rows rejected a retail case: "+test);
            var expected=test.GetProperty("glyphs").EnumerateArray().Select(static row=>new PartyWindowGlyph(row[0].GetInt32(),row[1].GetInt32(),row[2].GetInt32(),row[3].GetInt32())).OrderBy(static glyph=>glyph.Y).ThenBy(static glyph=>glyph.X).ToArray();
            var native=glyphs.AsSpan(0,count).ToArray().OrderBy(static glyph=>glyph.Y).ThenBy(static glyph=>glyph.X).ToArray();
            if(!expected.SequenceEqual(native))throw new Exception($"Native party rows differ from retail 800742a0: {test} native=[{string.Join(",",native)}]");
            cases++;drawn+=count;
        }
        foreach(var test in root.GetProperty("bars").EnumerateArray())
        {
            if(!BattlePartyWindow.Bar(offsets,test.GetProperty("layout").GetInt32(),test.GetProperty("slot").GetInt32(),test.GetProperty("selector").GetInt32(),test.GetProperty("ap_stock").GetInt64(),test.GetProperty("fuel").GetInt64(),test.GetProperty("capacity").GetInt64(),out var bar,out bool shown))
                throw new Exception("Native party bar rejected a retail case: "+test);
            var source=test.GetProperty("bar");
            bool match=source.ValueKind==JsonValueKind.Null?!shown:shown && bar==new PartyWindowBar(source[0].GetInt32(),source[1].GetInt32(),source[2].GetInt32(),source[3].GetInt32(),source[4].GetInt32()) && source[5].GetInt32()==bar.Colour;
            if(!match)throw new Exception($"Native party bar differs from retail 80075168: {test} native={(shown?bar.ToString():"none")}");
            cases++;
        }
        foreach(var test in root.GetProperty("gauges").EnumerateArray())
        {
            bool idle=test.GetProperty("state").GetInt32()==0;
            if(!BattlePartyWindow.Gauge(offsets,test.GetProperty("layout").GetInt32(),test.GetProperty("slot").GetInt32(),idle,test.GetProperty("mounted").GetInt32()!=0,test.GetProperty("character").GetInt32(),
                test.GetProperty("readiness").GetInt32(),test.GetProperty("saved").GetInt32(),test.GetProperty("fuel").GetInt64(),test.GetProperty("capacity").GetInt64(),test.GetProperty("status7c").GetInt32(),test.GetProperty("status84").GetInt32(),test.GetProperty("status86").GetInt32(),out var gauge))
                throw new Exception("Native party gauge rejected a retail case: "+test);
            var source=test.GetProperty(idle?"horizontal":"vertical");var other=test.GetProperty(idle?"vertical":"horizontal");
            int u0=(textureU&0x3f)*2&0xff,u1=((textureU&0x3f)+gauge.Width)*2&0xff;
            int[] xy=[gauge.X0,gauge.Y0,gauge.X1,gauge.Y1,gauge.X2,gauge.Y2,gauge.X3,gauge.Y3],uv=[u0,textureV,u1,textureV,u0,textureV+4&0xff,u1,textureV+4&0xff];
            bool match=other.ValueKind==JsonValueKind.Null && source.ValueKind==JsonValueKind.Object && Ints(source.GetProperty("xy")).SequenceEqual(xy) && Ints(source.GetProperty("uv")).SequenceEqual(uv) && source.GetProperty("clut").GetInt32()==cluts[gauge.Clut];
            match&=idle?test.GetProperty("shown").GetInt32()==1:test.GetProperty("command_shown").GetInt32()==test.GetProperty("ready_flag").GetInt32();
            if(!match)throw new Exception($"Native party gauge differs from retail 80075938: {test} native={gauge}");
            cases++;
        }
        var sprites=new PartyWindowSprite[BattlePartyWindow.TimeLabelGlyphs];
        foreach(var test in root.GetProperty("markers").EnumerateArray())
        {
            int count=0;bool draws=test.GetProperty("filled").GetBoolean() && test.GetProperty("state").GetInt32()==0;
            if(draws && !BattlePartyWindow.AppendTimeLabel(sprites,ref count,offsets,test.GetProperty("layout").GetInt32(),test.GetProperty("slot").GetInt32()))throw new Exception("Native time label rejected a retail case: "+test);
            var expected=test.GetProperty("sprites").EnumerateArray().Select(static row=>new PartyWindowSprite(row[0].GetInt32(),row[1].GetInt32(),row[2].GetInt32(),row[3].GetInt32(),row[4].GetInt32()!=0)).ToArray();
            if(!expected.SequenceEqual(sprites.AsSpan(0,count).ToArray()))throw new Exception($"Native time label differs from retail 80073538: {test} native=[{string.Join(",",sprites.AsSpan(0,count).ToArray())}]");
            cases++;drawn+=count;
        }
        var lines=new PartyWindowLine[BattlePartyWindow.Dividers];
        foreach(var test in root.GetProperty("marks").EnumerateArray())
        {
            int count=0;
            if(!BattlePartyWindow.AppendDividers(lines,ref count,rows,test.GetProperty("total").GetInt32(),test.GetProperty("remaining").GetInt32()))throw new Exception("Native AP dividers rejected a retail case: "+test);
            var expected=test.GetProperty("lines").EnumerateArray().Select(static row=>(row[0].GetInt32(),row[1].GetInt32(),row[2].GetInt32(),row[3].GetInt32())).ToArray();
            var native=lines.AsSpan(0,count).ToArray().Select(static line=>(line.X0,line.Y,line.X1,line.Y)).ToArray();
            if(test.GetProperty("count").GetInt32()!=count || !expected.SequenceEqual(native))throw new Exception($"Native AP dividers differ from retail 8007fbe0: {test} native=[{string.Join(",",native)}]");
            cases++;
        }
        // A too-small output, an eighth AP row and a zero fuel capacity are rejected without writing.
        var small=new PartyWindowGlyph[BattlePartyWindow.RowGlyphs-1];int none=0;
        bool accepted=BattlePartyWindow.AppendRows(small,ref none,columns,offsets,0,0,false,1,1,1,1,1) || BattlePartyWindow.AppendDividers(lines,ref none,rows,8,1) || BattlePartyWindow.Bar(offsets,0,0,2,0,1,0,out _,out _);
        if(accepted || none!=0)throw new Exception("Native party window accepted an unrepresentable case.");
        Console.WriteLine($"XENO_NATIVE_PARTY_WINDOW_PASS cases={cases} glyphs={drawn}");
    }
}
