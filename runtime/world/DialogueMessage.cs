using Godot;
using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using GDictionary = Godot.Collections.Dictionary;

namespace Wol.Engine.World;

/// <summary>A portable message and its cached Godot font layouts.</summary>
public sealed class DialogueMessage
{
    private readonly DialogueText _content;
    private readonly Dictionary<(ulong Font, Vector2 Size, bool Wrap), DialoguePage[]> _layouts = new();
    public string Text => _content.Text;
    public int AutoCloseTicks => _content.AutoCloseTicks;
    public int Columns => _content.Columns;
    public int Lines => _content.Lines;

    public DialogueMessage(DialogueText content) => _content = content ?? throw new ArgumentNullException(nameof(content));

    public DialogueMessage(string text, ReadOnlySpan<DialogueToken> tokens = default, int autoCloseTicks = 0, int columns = 68, int lines = 4)
        : this(new DialogueText(text, tokens, autoCloseTicks, columns, lines)) { }

    public static DialogueMessage Load(JsonElement source) => new(DialogueText.Load(source));

    /// <summary>Native import boundary. No source containers are retained by the message.</summary>
    public static Error Load(GDictionary source, out DialogueMessage? message)
    {
        message = null;
        try
        {
            using var controls = source.GetValueOrDefault("tokens", new Godot.Collections.Array()).AsGodotArray();
            var tokens = new DialogueToken[controls.Count]; int index = 0;
            foreach (var value in controls)
            {
                using var token = value.AsGodotDictionary();
                foreach (string key in new[] { "offset", "ticks", "confirmed_ticks", "timeout_choice", "value" })
                    if (token.TryGetValue(key, out var number) && (number.VariantType is not (Variant.Type.Int or Variant.Type.Float) || !double.IsFinite(number.AsDouble()) || number.AsDouble() != Math.Truncate(number.AsDouble()) || number.AsDouble() < int.MinValue || number.AsDouble() > int.MaxValue)) return Error.InvalidData;
                var kind = DialogueToken.ParseKind(token.GetValueOrDefault("type", "").AsString());
                tokens[index++] = new(kind, token["offset"].AsInt32(), token.GetValueOrDefault(kind is DialogueTokenKind.Rate or DialogueTokenKind.CharacterDelay ? "value" : "ticks", 0).AsInt32(), token.GetValueOrDefault("confirmed_ticks", 0).AsInt32(), token.GetValueOrDefault("timeout_choice", 0).AsInt32());
            }
            using var size = source.GetValueOrDefault("dimensions", new GDictionary()).AsGodotDictionary();
            message = new(source["text"].AsString(), tokens, source.GetValueOrDefault("auto_close_ticks", 0).AsInt32(), size.GetValueOrDefault("width", 68).AsInt32(), size.GetValueOrDefault("height", 4).AsInt32());
            return Error.Ok;
        }
        catch (ArgumentException) { return Error.InvalidData; }
    }
    /// <summary>Borrow prepared draw pages. Reopening the same layout performs no shaping or text splitting.</summary>
    public DialoguePage[] Layout(Font font, Vector2 size, bool wrap = true)
    {
        var key = (font.GetInstanceId(), size, wrap); if (_layouts.TryGetValue(key, out var prepared)) return prepared;
        if (!size.IsFinite() || size.X <= 0 || size.Y <= 0) throw new ArgumentException("Invalid dialogue text area.");
        var utf16 = _content.Utf16Offsets;
        var tokens = _content.Tokens;
        var boundaries = new List<int> { 0 };
        foreach (var token in tokens) if (token.Kind == DialogueTokenKind.Page) boundaries.Add(token.Offset);
        boundaries.Add(utf16.Length - 1); var pages = new List<DialoguePage>(); var spans = new List<(int Start, int End, int Segment, bool First)>();
        float lineHeight = font.GetHeight(11) + 1; int capacity = Math.Max(1, (int)Math.Floor(size.Y / lineHeight));
        for (int segment = 0; segment < boundaries.Count - 1; segment++)
        {
            int start = boundaries[segment], finish = boundaries[segment + 1];
            if (segment < boundaries.Count - 2 && Text[utf16[start]..utf16[finish]].EndsWith("\n\n", StringComparison.Ordinal)) finish -= 2;
            if (finish <= start) { pages.Add(new() { Text = "" }); spans.Add((start, start, segment, true)); continue; }
            using var paragraph = new TextParagraph { Width = Math.Max(1, size.X), BreakFlags = wrap ? TextServer.LineBreakFlag.Mandatory | TextServer.LineBreakFlag.WordBound | TextServer.LineBreakFlag.Adaptive : TextServer.LineBreakFlag.Mandatory };
            paragraph.AddString(Text[utf16[start]..utf16[finish]], font, 11);
            for (int firstLine = 0; firstLine < Math.Max(1, paragraph.GetLineCount()); firstLine += capacity)
            {
                int first = paragraph.GetLineRange(firstLine).X, last = paragraph.GetLineRange(Math.Min(paragraph.GetLineCount() - 1, firstLine + capacity - 1)).Y;
                string pageText = Text[utf16[start + first]..utf16[start + last]]; if (pageText.EndsWith('\n')) pageText = pageText[..^1];
                var logicalOffsets = new List<int> { 0 }; int scalar = 0;
                foreach (var rune in pageText.EnumerateRunes()) { scalar++; if (rune.Value == '\n') logicalOffsets.Add(scalar); }
                var logicalRows = new int[logicalOffsets.Count]; int nativeRows = Math.Min(capacity, paragraph.GetLineCount() - firstLine);
                for (int line = 0; line < logicalRows.Length; line++)
                    while (logicalRows[line] + 1 < nativeRows && paragraph.GetLineRange(firstLine + logicalRows[line]).Y <= first + logicalOffsets[line]) logicalRows[line]++;
                var lineTexts = new string[logicalRows.Length];
                for (int line = 0; line < lineTexts.Length; line++)
                {
                    int from = start + first + logicalOffsets[line], to = start + first + (line + 1 < logicalOffsets.Count ? logicalOffsets[line + 1] : scalar);
                    string lineText = Text[utf16[from]..utf16[to]]; if (lineText.EndsWith('\n')) lineText = lineText[..^1]; lineTexts[line] = lineText;
                }
                var page = new DialoguePage { Text = pageText, ScalarCount = scalar, LineRows = logicalRows, LineOffsets = logicalOffsets.ToArray(), LineTexts = lineTexts, LineHeight = lineHeight };
                spans.Add((start + first, start + last, segment, firstLine == 0));
                pages.Add(page);
            }
        }
        if (pages.Count == 0) { pages.Add(new() { Text = "" }); spans.Add((0, 0, 0, true)); }
        for (int index = 0; index < pages.Count; index++)
        {
            var page = pages[index]; var span = spans[index]; var controls = new List<DialogueToken>(); int segment = 0;
            foreach (var token in tokens)
            {
                if (token.Kind == DialogueTokenKind.Page) { segment++; continue; }
                if (segment != span.Segment || token.Offset < span.Start || token.Offset == span.Start && !span.First || token.Offset > span.End) continue;
                if (token.Kind == DialogueTokenKind.ConfirmWindow) page.ConfirmWindow = new(token.Ticks, token.ConfirmedTicks, token.TimeoutChoice);
                else controls.Add(token with { Offset = Math.Min(page.ScalarCount, token.Offset - span.Start) });
            }
            // The terminal close following a confirm window is represented by that window's exact timeout/confirm durations.
            if (page.ConfirmWindow.HasValue) controls.RemoveAll(static control => control.Kind == DialogueTokenKind.AutoClose);
            page.Controls = controls.ToArray();
        }
        prepared = pages.ToArray(); _layouts.Add(key, prepared); return prepared;
    }
}

public readonly record struct DialogueStyle(Vector2 Position, Vector2 Size, Vector2 TextPadding, bool Frameless = false, bool ShowPortrait = true, bool PortraitRight = false, string? PortraitActor = null, bool DismissOnConfirm = true, bool Wrap = true, HorizontalAlignment Alignment = HorizontalAlignment.Left, DialogueShape? Shape = null, int ShapeTicks = 1)
{
    public static DialogueStyle Default => new(new(16, 136), new(288, 68), new(8, 8));
}
