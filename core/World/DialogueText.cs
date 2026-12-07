using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;

namespace Wol.Engine.World;

public enum DialogueTokenKind : byte { Page, Pause, ConfirmWindow, AutoClose, ConfirmPause, Rate, CharacterDelay }
public readonly record struct DialogueToken(DialogueTokenKind Kind, int Offset, int Ticks = 0, int ConfirmedTicks = 0, int TimeoutChoice = 0)
{
    public static DialogueToken Load(JsonElement source)
    {
        var kind = ParseKind(source.GetProperty("type").GetString());
        return new(kind, source.GetProperty("offset").GetInt32(),
            source.TryGetProperty(kind is DialogueTokenKind.Rate or DialogueTokenKind.CharacterDelay ? "value" : "ticks", out var ticks) ? ticks.GetInt32() : 0,
            source.TryGetProperty("confirmed_ticks", out var confirmed) ? confirmed.GetInt32() : 0,
            source.TryGetProperty("timeout_choice", out var choice) ? choice.GetInt32() : 0);
    }

    public static DialogueTokenKind ParseKind(string? name) => name switch
    {
        "page" => DialogueTokenKind.Page,
        "pause" => DialogueTokenKind.Pause,
        "confirm_window" => DialogueTokenKind.ConfirmWindow,
        "auto_close" => DialogueTokenKind.AutoClose,
        "confirm_pause" => DialogueTokenKind.ConfirmPause,
        "rate" => DialogueTokenKind.Rate,
        "character_delay" => DialogueTokenKind.CharacterDelay,
        _ => throw new ArgumentException("Unbound dialogue control: " + name),
    };
}

/// <summary>Immutable text and control marks. Control offsets count Unicode scalars.</summary>
public sealed class DialogueText
{
    public string Text { get; }
    public int AutoCloseTicks { get; }
    public int Columns { get; }
    public int Lines { get; }
    private readonly DialogueToken[] _tokens;
    private readonly int[] _utf16;
    public ReadOnlySpan<DialogueToken> Tokens => _tokens;
    public ReadOnlySpan<int> Utf16Offsets => _utf16;
    public DialogueText(string text, ReadOnlySpan<DialogueToken> tokens = default, int autoCloseTicks = 0, int columns = 68, int lines = 4)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (autoCloseTicks < 0 || columns < 0 || lines < 0) throw new ArgumentException("Invalid dialogue timing or dimensions.");
        Text = text; AutoCloseTicks = autoCloseTicks; Columns = columns; Lines = lines;
        var offsets = new List<int> { 0 }; int cursor = 0;
        foreach (var rune in text.EnumerateRunes()) { cursor += rune.Utf16SequenceLength; offsets.Add(cursor); }
        _utf16 = offsets.ToArray(); _tokens = tokens.ToArray(); int previousOffset = 0;
        foreach (var token in _tokens)
        {
            if (token.Offset < previousOffset || token.Offset >= _utf16.Length || token.Ticks < 0) throw new ArgumentException("A dialogue control lies outside its text or source clock.");
            previousOffset = token.Offset;
            switch (token.Kind)
            {
                case DialogueTokenKind.Page: break;
                case DialogueTokenKind.Pause: break;
                case DialogueTokenKind.ConfirmWindow: if (token.Ticks < 1 || token.ConfirmedTicks < 1) throw new ArgumentException("A confirmable window needs positive source durations."); break;
                case DialogueTokenKind.Rate:
                case DialogueTokenKind.CharacterDelay: if (token.Ticks > 255) throw new ArgumentException("A text rate or character delay exceeds its source range."); break;
                case DialogueTokenKind.AutoClose:
                case DialogueTokenKind.ConfirmPause: break;
                default: throw new ArgumentException("Unknown dialogue control.");
            }
        }
    }
    public static DialogueText Load(JsonElement source)
    {
        var tokens = source.TryGetProperty("tokens", out var controls) ? new DialogueToken[controls.GetArrayLength()] : [];
        int index = 0;
        if (controls.ValueKind != JsonValueKind.Undefined)
            foreach (var token in controls.EnumerateArray()) tokens[index++] = DialogueToken.Load(token);
        bool sized = source.TryGetProperty("dimensions", out var size);
        return new(source.GetProperty("text").GetString()!, tokens, source.TryGetProperty("auto_close_ticks", out var close) ? close.GetInt32() : 0,
            sized && size.TryGetProperty("width", out var width) ? width.GetInt32() : 68, sized && size.TryGetProperty("height", out var height) ? height.GetInt32() : 4);
    }
}
