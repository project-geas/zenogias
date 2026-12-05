// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Text.Json;

namespace Xeno;

/// <summary>Names the player entered for the 31 original name slots ([8005a39c]+n*20): 0..10 characters, 11..30 Gears. An unset slot keeps its installed name.</summary>
public sealed class NameTable
{
    public const int Slots=31;
    private readonly string?[] _entered=new string?[Slots];
    public string? Entered(int slot) => _entered[slot];
    public string Resolve(int slot,string installed) => _entered[slot]??installed;
    public string ResolveCharacter(int slot,string[] kernelNames)
    {
        if((uint)slot<Slots && _entered[slot] is { Length: >0 } entered)return entered;
        if((uint)slot<(uint)kernelNames.Length && !string.IsNullOrEmpty(kernelNames[slot]))return kernelNames[slot];
        return $"CHAR{slot}";
    }
    public void Enter(int slot,string name)
    {
        if((uint)slot>=Slots)throw new ArgumentOutOfRangeException(nameof(slot));
        if(name.Length is <1 or >10)throw new ArgumentException("An original name slot holds one to ten glyphs.",nameof(name));
        _entered[slot]=name;
    }
    public void WriteSave(Utf8JsonWriter writer)
    {
        writer.WriteStartArray();foreach(string? name in _entered)if(name==null)writer.WriteNullValue();else writer.WriteStringValue(name);writer.WriteEndArray();
    }
    public void ReadSave(JsonElement source)
    {
        if(source.GetArrayLength()!=Slots)throw new ArgumentException("A save has the wrong name slot count.");
        int slot=0;foreach(var name in source.EnumerateArray()){if(name.ValueKind==JsonValueKind.Null)_entered[slot]=null;else Enter(slot,name.GetString()!);slot++;}
    }
}

public sealed partial class XenoWorld
{
    public NameTable Names { get; } = new();
}
