// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Xeno.Field;

namespace Xeno.Tests.FieldVm;

/// <summary>Runs retail_window_cases.py's frames (800805f4 + 8008004c in the sandbox) through FieldDialogueWindows.Frame.</summary>
internal static class WindowCases
{
    public static int Run(string path)
    {
        using var document = JsonDocument.Parse(System.IO.File.ReadAllBytes(path));
        var root = document.RootElement; var source = new TextCases.Source(root.GetProperty("font")); long messageBase = root.GetProperty("message_base").GetInt64();
        int cases = 0, frames = 0, failed = 0;
        foreach (var item in root.GetProperty("cases").EnumerateArray())
        {
            cases++;
            var messages = item.GetProperty("messages").EnumerateArray().Select(m => Convert.FromHexString(m.GetString()!)).ToArray();
            long Address(TextCursor cursor) { int index = Array.IndexOf(messages, cursor.Data); return index >= 0 ? messageBase + 0x100 * index + cursor.At : -1; }
            var model = new FieldDialogueWindows { OpenMask = (ushort)item.GetProperty("mask").GetInt32() };
            var choices = item.GetProperty("owners").EnumerateArray().Select(o => (byte)o.GetInt32()).ToArray();
            for (int index = 0; index < 4; index++)
            {
                var w = item.GetProperty("windows")[index]; var t = item.GetProperty("texts")[index]; var window = model[index];
                int W(string name) => w.GetProperty(name).GetInt32(); int T(string name) => t.GetProperty(name).GetInt32();
                window.Flags = (ushort)W("flags"); window.Closing = (short)W("closing"); window.Age = (ushort)W("age"); window.Independent = (short)W("independent");
                window.State = (short)W("state"); window.Owner = (short)W("owner"); window.Actor = (short)W("actor"); window.Transition = (short)W("transition");
                window.PromptDelay = (short)W("delay"); window.Prompt = (short)W("prompt"); window.Choice = (short)W("choice"); window.ChoiceFirst = (short)W("first");
                window.ChoiceCount = (short)W("count"); window.ChoiceCursor = (short)W("cursor"); window.BoxX = (short)W("box_x"); window.BoxY = (short)W("box_y");
                window.BoxWidth = (short)W("box_w"); window.BoxHeight = (short)W("box_h"); window.OffsetX = W("offset_x"); window.OffsetY = W("offset_y");
                window.StepX = W("step_x"); window.StepY = W("step_y"); window.Message = new TextCursor(messages[index], 0);
                var text = window.Text; text.Initialise(T("row"), T("x"), T("y"), T("width"), T("lines"));
                text.Width = (short)T("width"); text.Flags = (ushort)T("flags"); text.Cursor = text.Return = new TextCursor(messages[index], 0);
                text.Speed = (byte)T("speed"); text.FrameSpeed = (byte)T("frame_speed"); text.Stop = (byte)T("stop"); text.EndPending = (byte)T("end"); text.Timer = (short)T("timer");
            }
            string? error = null; int frame = 0;
            foreach (var after in item.GetProperty("frames").EnumerateArray())
            {
                frames++;
                try { model.Frame(after.GetProperty("pressed").GetInt32(), after.GetProperty("repeat").GetInt32(), source, (owner, choice) => choices[owner] = choice, item.GetProperty("ticks").GetInt32()); }
                catch (Exception exception) { error = $"frame {frame}: runtime threw {exception.Message}"; break; }
                for (int index = 0; index < 4 && error == null; index++)
                {
                    var r = after.GetProperty("windows")[index]; var window = model[index]; var text = window.Text;
                    var actual = new Dictionary<string, long>
                    {
                        ["closing"] = window.Closing, ["age"] = window.Age, ["state"] = window.State, ["owner"] = window.Owner, ["transition"] = window.Transition,
                        ["delay"] = window.PromptDelay, ["prompt"] = window.Prompt, ["choice"] = window.Choice, ["cursor"] = window.ChoiceCursor,
                        ["offset_x"] = window.OffsetX, ["offset_y"] = window.OffsetY, ["independent"] = window.Independent,
                        ["text_flags"] = text.Flags, ["text_highlight"] = text.Highlight, ["text_queued"] = text.Queue.Count, ["text_stop"] = text.Stop, ["text_end"] = text.EndPending,
                        ["text_timer"] = text.Timer, ["text_column"] = text.Column, ["text_line"] = text.Line, ["text_top"] = text.Top, ["text_written"] = text.Written,
                    };
                    if (window.Closing == 0 || (text.Flags & 4) != 0) actual["text_cursor"] = Address(text.Cursor);
                    foreach (var (name, value) in actual)
                        if (r.GetProperty(name).GetInt64() != value) { error = $"frame {frame} window {index}: {name} retail {r.GetProperty(name).GetInt64()}, runtime {value}"; break; }
                    if (error != null) break;
                    var marker = r.GetProperty("marker"); var expectedMarker = window.Marker is { } m ? (m.X, m.Y) : (0, 0);
                    if ((marker[0].GetInt32(), marker[1].GetInt32()) != expectedMarker) error = $"frame {frame} window {index}: marker retail ({marker[0]}, {marker[1]}), runtime {expectedMarker}";
                    var drawn = r.GetProperty("drawn");
                    if (error == null && drawn.ValueKind != JsonValueKind.Null)
                    {
                        var expected = (drawn[0].GetInt32(), drawn[1].GetInt32(), drawn[2].GetInt32(), drawn[3].GetInt32());
                        if (expected != window.Drawn) error = $"frame {frame} window {index}: drawn retail {expected}, runtime {window.Drawn}";
                    }
                }
                if (error == null)
                {
                    var wanted = after.GetProperty("choices").EnumerateArray().Select(c => (byte)c.GetInt32()).ToArray();
                    if (!wanted.SequenceEqual(choices)) error = $"frame {frame}: owner choices retail [{string.Join(",", wanted)}], runtime [{string.Join(",", choices)}]";
                    else if (after.GetProperty("mask").GetInt32() != model.OpenMask) error = $"frame {frame}: open mask retail {after.GetProperty("mask").GetInt32():x}, runtime {model.OpenMask:x}";
                }
                if (error != null) break;
                foreach (var window in model.Windows) window.Marker = null;
                frame++;
            }
            if (error != null && failed++ < 12) Console.WriteLine($"case {cases - 1}: {error}");
        }
        Console.WriteLine($"retail window cases: {cases - failed} match, {failed} differ ({frames} frames)");
        return failed == 0 ? 0 : 1;
    }
}
