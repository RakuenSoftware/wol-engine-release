using Godot;
using System;

namespace Wol.Engine.World;

public readonly record struct DialogueConfirmWindow(int Ticks, int ConfirmedTicks, int TimeoutChoice);
public sealed class DialoguePage
{
    public required string Text;
    public DialogueToken[] Controls = [];
    public int ScalarCount;
    public DialogueConfirmWindow? ConfirmWindow;
    public int[] LineRows = [], LineOffsets = [];
    public string[] LineTexts = [];
    public float LineHeight;
}
/// <summary>A dialogue as a game's own window renderer shows it (<see cref="FieldScene.SetDialogueView"/>).</summary>
/// <summary>What a dialogue shows: a <see cref="Fill"/> draws the box in that colour instead of the scene's own frame,
/// edged in <see cref="Edge"/> when one is given and unedged otherwise.</summary>
public readonly record struct DialogueView(string Text, Rect2 Box, Color Tint, int HighlightLine = -1, Color? HighlightTint = null, Vector2? Marker = null, Color? Fill = null, Color? Edge = null, bool DisplayBlend = false, Color? Lines = null, Vector2? TextPadding = null, int FontSize = 0, float LineHeight = 0f, bool MarkerAfterText = false, Color? MarkerTint = null, Vector2? MarkerSize = null);

public sealed class DialogueState
{
    /// <summary>The continue marker a given view places (created on first use).</summary>
    public Polygon2D? ContinueMarker;
    public required Panel Panel;
    /// <summary>The box's own display-blend material when its view gives it lines (made when first needed).</summary>
    public ShaderMaterial? LinedFill;
    public required Label Label;
    public required TextureRect Portrait;
    public required Label ChoiceMarker;
    public int ChoiceLine = -1;
    public Color? ChoiceTint;
    private string _choiceDrawing = ">";
    public bool Frameless;
    /// <summary>The box's own frame, made when a view first gives the box a fill.</summary>
    public StyleBoxFlat? Frame;
    public Font? Font;
    public required DialoguePage[] Pages;
    public int Page, Pause, AutoClose, Speed = 1, ConfirmRemaining = -1;
    public bool ConfirmSettling, AwaitingConfirm, DismissOnConfirm = true;
    public int NextControl, SavedSpeed, CharacterDelay, CharacterRemaining;
    public int? ChoiceOverride;
    public string? ChoiceText;
    public DialoguePage Current => Pages[Page];
    public void Begin(DialoguePage[] pages, int autoClose, bool dismissOnConfirm)
    {
        Pages = pages;
        Page = Pause = NextControl = SavedSpeed = CharacterDelay = CharacterRemaining = 0; AwaitingConfirm = false; AutoClose = autoClose; Speed = 1; ConfirmRemaining = -1; ConfirmSettling = false;
        DismissOnConfirm = dismissOnConfirm; ChoiceOverride = null; ChoiceText = null; ChoiceLine = -1; ChoiceMarker.Hide();
        Label.Text = pages[0].Text; Label.VisibleCharacters = 0;
    }
    public bool ConfirmPauseDue => NextControl < Current.Controls.Length && Current.Controls[NextControl].Kind == DialogueTokenKind.ConfirmPause && Current.Controls[NextControl].Offset <= Label.VisibleCharacters;
    public bool HasRevealWork => Label.VisibleCharacters < Current.ScalarCount || NextControl < Current.Controls.Length;
    public void RevealTo(int count)
    {
        count = Math.Clamp(count, 0, Current.ScalarCount);
        while (NextControl < Current.Controls.Length && Current.Controls[NextControl].Offset <= count)
        {
            var control = Current.Controls[NextControl++];
            if (control.Kind == DialogueTokenKind.ConfirmPause) { count = control.Offset; AwaitingConfirm = true; break; }
            if (control.Kind == DialogueTokenKind.Rate)
            {
                if (control.Ticks == 0) { Speed = SavedSpeed; SavedSpeed = 0; } else { SavedSpeed = Speed; Speed = control.Ticks; }
            }
            else if (control.Kind == DialogueTokenKind.CharacterDelay) { SavedSpeed = Speed; Speed = 1; CharacterDelay = control.Ticks; }
            else if (control.Kind == DialogueTokenKind.AutoClose) AutoClose = control.Ticks;
        }
        CharacterRemaining = 0; Label.VisibleCharacters = count; UpdateChoice();
    }
    public void AdvanceReveal()
    {
        if (CharacterRemaining > 0) { CharacterRemaining--; return; }
        CharacterRemaining = CharacterDelay; int budget = Speed, visible = Label.VisibleCharacters;
        try
        {
            while (budget > 0)
            {
                if (NextControl < Current.Controls.Length && Current.Controls[NextControl].Offset <= visible)
                {
                    var control = Current.Controls[NextControl++];
                    switch (control.Kind)
                    {
                        case DialogueTokenKind.Pause: Pause = control.Ticks; return;
                        case DialogueTokenKind.ConfirmPause: AwaitingConfirm = true; return;
                        case DialogueTokenKind.CharacterDelay: SavedSpeed = Speed; Speed = 1; CharacterRemaining = CharacterDelay = control.Ticks; return;
                        case DialogueTokenKind.AutoClose: AutoClose = control.Ticks; return;
                        case DialogueTokenKind.Rate:
                            if (control.Ticks == 0) { Speed = SavedSpeed; SavedSpeed = 0; }
                            else { SavedSpeed = Speed; Speed = control.Ticks; budget += control.Ticks; }
                            budget--; continue;
                        default: throw new InvalidOperationException("Unexpected prepared reveal control.");
                    }
                }
                if (visible >= Current.ScalarCount) return;
                visible++; budget--;
                if (Array.BinarySearch(Current.LineOffsets, visible) > 0) return;
            }
        }
        finally { Label.VisibleCharacters = visible; UpdateChoice(); }
    }
    public bool AcknowledgePause()
    {
        if (!AwaitingConfirm) return false; AwaitingConfirm = false; Pause = 0; return true;
    }
    public void SelectChoice(int line, Color? tint = null)
    {
        ChoiceLine = line; ChoiceTint = tint; UpdateChoice();
    }
    public void UpdateChoice()
    {
        bool visible = ChoiceLine >= 0 && ChoiceLine < Current.LineRows.Length && (Label.VisibleCharacters < 0 || Label.VisibleCharacters > Current.LineOffsets[ChoiceLine]);
        ChoiceMarker.Visible = visible;
        if (visible)
        {
            string drawing = ChoiceTint.HasValue ? Current.LineTexts[ChoiceLine] : ">";
            if (_choiceDrawing != drawing) { ChoiceMarker.Text = drawing; _choiceDrawing = drawing; }
            ChoiceMarker.Position = Label.Position + new Vector2(ChoiceTint.HasValue ? 0 : -8, Current.LineRows[ChoiceLine] * Current.LineHeight);
            ChoiceMarker.Size = Label.Size; ChoiceMarker.Modulate = ChoiceTint ?? Colors.White;
            ChoiceMarker.VisibleCharacters = ChoiceTint.HasValue && Label.VisibleCharacters >= 0 ? Label.VisibleCharacters - Current.LineOffsets[ChoiceLine] : -1;
        }
    }
    public void NextPage()
    {
        Page++; Label.Text = Current.Text; Label.VisibleCharacters = 0; Pause = NextControl = 0; AwaitingConfirm = false;
        UpdateChoice();
    }
}
public sealed class DialogueChoice(int first, int last)
{
    public int First = first, Last = last, Selected = first;
    public bool Wrap;
    public Color? Highlight;
}
