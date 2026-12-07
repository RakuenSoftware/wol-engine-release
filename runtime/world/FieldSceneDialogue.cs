using Godot;
using System;
using System.Collections.Generic;

namespace Wol.Engine.World;

public partial class FieldScene
{
    public void CreateScreenLayer()
    {
        ScreenLayer = new CanvasLayer { Layer = 10 }; AddChild(ScreenLayer);
        ScreenWarp = new MeshInstance2D { Visible = false, Material = new ShaderMaterial { Shader = new Shader { Code = "shader_type canvas_item;render_mode unshaded;uniform sampler2D original:hint_screen_texture,repeat_disable,filter_linear;uniform sampler2D original_texels:hint_screen_texture,repeat_disable,filter_nearest;uniform vec2 amplitude;uniform vec2 frequency;uniform vec2 phase;uniform vec2 display_size;uniform vec2 offset;uniform vec2 quantum;uniform bool pinned;void vertex(){vec2 wave=sin(phase+UV*frequency)*amplitude;if(quantum.x>0.0)wave.x=floor(wave.x/quantum.x+0.001)*quantum.x;if(quantum.y>0.0)wave.y=floor(wave.y/quantum.y+0.001)*quantum.y;if(pinned){if(UV.x<0.0001||UV.x>0.9999)wave.x=0.0;if(UV.y<0.0001||UV.y>0.9999)wave.y=0.0;}VERTEX=(VERTEX+wave+offset)*display_size;}void fragment(){COLOR=quantum.x>0.0?texture(original_texels,UV):texture(original,UV);}" } } }; ScreenLayer.AddChild(ScreenWarp);
        ScreenTwist = new MeshInstance2D { Visible = false, Material = new ShaderMaterial { Shader = new Shader { Code = ScreenTwistShader } } }; ScreenLayer.AddChild(ScreenTwist);
        ScreenEffect = new ColorRect { Color = new(0, 0, 0, 0), MouseFilter = Control.MouseFilterEnum.Ignore }; ScreenEffect.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect); ScreenLayer.AddChild(ScreenEffect);
        _screenEffectMaterials[0]??=new CanvasItemMaterial { BlendMode=CanvasItemMaterial.BlendModeEnum.Mix };
        _screenEffectMaterials[1]??=new CanvasItemMaterial { BlendMode=CanvasItemMaterial.BlendModeEnum.Add };
        _screenEffectMaterials[2]??=new CanvasItemMaterial { BlendMode=CanvasItemMaterial.BlendModeEnum.Sub };
        DialogueLayer = new Control { MouseFilter = Control.MouseFilterEnum.Ignore }; DialogueLayer.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect); ScreenLayer.AddChild(DialogueLayer);
        DialogueLayer.AddToGroup("wol_ui"); DialogueLayer.TextureFilter = GetNodeOrNull<Display.DisplaySettings>("/root/DisplaySettings")?.SmoothUi == true ? CanvasItem.TextureFilterEnum.Linear : CanvasItem.TextureFilterEnum.Nearest;
        InputPrompt = new Label { Position = new(60, 207), Size = new(200, 14), HorizontalAlignment = HorizontalAlignment.Center, MouseFilter = Control.MouseFilterEnum.Ignore, Visible = false };
        InputPrompt.AddThemeFontSizeOverride("font_size", 11); InputPrompt.AddThemeConstantOverride("outline_size", 2);
        if (DialogueFont != null) InputPrompt.AddThemeFontOverride("font", DialogueFont); DialogueLayer.AddChild(InputPrompt);
        DialogueLayer.Resized += ResizeDialogueLayer; ResizeDialogueLayer();
        // The held picture covers the screen pictures and the dialogue as the display last showed them; only the fade
        // lies over it.
        ScreenHold = new ColorRect { Visible = false, MouseFilter = Control.MouseFilterEnum.Ignore, Material = new ShaderMaterial { Shader = new Shader { Code = ScreenHoldShader } } };
        ScreenHold.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect); ScreenLayer.AddChild(ScreenHold);
        ScreenFade = new ColorRect { Color = Colors.White, MouseFilter = Control.MouseFilterEnum.Ignore, Visible = false, Material = new ShaderMaterial { Shader = new Shader { Code = ScreenFadeShader } } };
        ScreenFade.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect); ScreenLayer.AddChild(ScreenFade);
    }

    /// <summary>
    /// How wide a dialogue-layer pixel is shown for its height (1 square). A console whose screen pixels are not
    /// square on its display sets this so the layer's text and boxes keep its shape; the layer stays centred.
    /// </summary>
    public float DialoguePixelAspect
    {
        get => _dialoguePixelAspect;
        set { _dialoguePixelAspect = value; if (DialogueLayer != null) ResizeDialogueLayer(); }
    }
    private float _dialoguePixelAspect = 1;

    public void ResizeDialogueLayer()
    {
        var viewport = GetViewport().GetVisibleRect().Size;
        float shape = 4f / 3 * _dialoguePixelAspect;
        var fitted = new Vector2(Math.Min(viewport.X, viewport.Y * shape), Math.Min(viewport.Y, viewport.X / shape));
        DialogueLayer.Scale = fitted / new Vector2(320, 224); DialogueLayer.Position = (viewport - fitted) / 2;
    }

    private readonly Dictionary<string, DialogueState> _dialogueViews = new();
    private readonly Dictionary<string, DialogueChoice> _dialogueChoiceStates = new();
    private StyleBoxFlat? _dialogueFrame;
    private StyleBoxEmpty? _dialogueFrameless;
    private static readonly StringName DialoguePanelTheme = "panel", DialogueFontTheme = "font", DialogueFontSizeTheme = "font_size", DialogueLineSpacingTheme = "line_spacing";

    public void SetDialoguePortrait(string actorId, in DialoguePortrait portrait)
    {
        if (portrait.Texture == null && portrait.Left == null && portrait.Right == null) DialoguePortraits.Remove(actorId); else DialoguePortraits[actorId] = portrait;
    }
    public void SetDialogueChoices(string actorId, int first, int last, bool wrap = false, Color? highlight = null)
    {
        if (first < 0 || last < first) throw new ArgumentException("Invalid dialogue choice interval.");
        if (!_dialogueChoiceStates.TryGetValue(actorId, out var choices)) { choices = new(first, last); _dialogueChoiceStates.Add(actorId, choices); }
        DialogueChoices[actorId] = choices;
        choices.First = first; choices.Last = last; choices.Selected = first; choices.Wrap = wrap; choices.Highlight = highlight;
        if (Dialogues.TryGetValue(actorId, out var dialogue)) dialogue.SelectChoice(first, highlight);
    }
    /// <summary>Construct a dialogue channel's native controls before its first source instruction.</summary>
    public void PrepareDialogue(string actorId)
    {
        if (string.IsNullOrEmpty(actorId)) throw new ArgumentException("A dialogue needs a channel identity.",nameof(actorId));
        if (_dialogueViews.ContainsKey(actorId)) return;
        int capacity=_dialogueViews.Count+1;
        Dialogues.EnsureCapacity(capacity); DialogueAnswers.EnsureCapacity(capacity); DialoguePortraits.EnsureCapacity(capacity); DialogueChoices.EnsureCapacity(capacity);
        _dialogueChoiceStates.TryAdd(actorId,new(0,0));
        if (ScreenLayer==null) CreateScreenLayer();
        _dialogueFrame ??= new StyleBoxFlat { BgColor = new(.02f, .03f, .11f, .96f), BorderColor = new(.55f, .65f, .8f) }; _dialogueFrame.SetBorderWidthAll(1);
        _dialogueFrameless ??= new StyleBoxEmpty();
        var panel = new Panel { MouseFilter = Control.MouseFilterEnum.Ignore, ClipContents = true };
        panel.AddThemeStyleboxOverride(DialoguePanelTheme, _dialogueFrame); DialogueLayer.AddChild(panel);
        var face = new TextureRect { ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, TextureFilter = CanvasItem.TextureFilterEnum.Nearest, MouseFilter = Control.MouseFilterEnum.Ignore }; panel.AddChild(face);
        var label = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart, ClipText = true, TextureFilter = CanvasItem.TextureFilterEnum.Nearest };
        label.AddThemeFontSizeOverride(DialogueFontSizeTheme, 11); label.AddThemeConstantOverride(DialogueLineSpacingTheme, 1); panel.AddChild(label);
        var marker = new Label { Text = ">", AutowrapMode = TextServer.AutowrapMode.WordSmart, TextureFilter = CanvasItem.TextureFilterEnum.Nearest, MouseFilter = Control.MouseFilterEnum.Ignore, Visible = false }; marker.AddThemeFontSizeOverride(DialogueFontSizeTheme, 11); marker.AddThemeConstantOverride(DialogueLineSpacingTheme, 1); panel.AddChild(marker);
        var dialogue = new DialogueState { Panel = panel, Label = label, Portrait = face, ChoiceMarker = marker, Pages = [] }; _dialogueViews.Add(actorId, dialogue);
        dialogue.Panel.Hide();
        var font=DialogueFont??ThemeDB.FallbackFont;
        dialogue.Label.AddThemeFontOverride(DialogueFontTheme,font); dialogue.ChoiceMarker.AddThemeFontOverride(DialogueFontTheme,font); dialogue.Font=font;
    }
    public Error OpenDialogue(string actorId, DialogueMessage message, DialogueStyle style)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (!style.Position.IsFinite() || !style.Size.IsFinite() || !style.TextPadding.IsFinite() || style.Size.X <= 0 || style.Size.Y <= 0) return Error.InvalidParameter;
        string portraitActor = string.IsNullOrEmpty(style.PortraitActor) ? actorId : style.PortraitActor;
        var portrait = DialoguePortraits.GetValueOrDefault(portraitActor); var texture = style.ShowPortrait ? portrait.Select(style.PortraitRight) : null;
        float portraitWidth = texture != null ? Math.Min(64, style.Size.X - 8) : 0;
        var labelPosition = style.TextPadding + new Vector2(style.PortraitRight ? 0 : portraitWidth, 0);
        var labelSize = style.Size - new Vector2(labelPosition.X + 8 + (style.PortraitRight ? portraitWidth : 0), labelPosition.Y + 4);
        if (labelSize.X <= 0 || labelSize.Y <= 0) return Error.InvalidParameter;
        var font = DialogueFont ?? ThemeDB.FallbackFont; var pages = message.Layout(font, labelSize, style.Wrap);
        PrepareDialogue(actorId); CloseDialogue(actorId);
        var dialogue=_dialogueViews[actorId];
        var box = dialogue.Panel; box.Position = style.Position; box.Size = style.Size;
        if (dialogue.Frameless != style.Frameless) { box.AddThemeStyleboxOverride(DialoguePanelTheme, style.Frameless ? _dialogueFrameless : _dialogueFrame); dialogue.Frameless = style.Frameless; }
        var image = dialogue.Portrait; image.Texture = texture; image.Visible = texture != null;
        image.Size = new(portraitWidth, Math.Min(64, style.Size.Y - 8)); image.Position = new(style.PortraitRight ? style.Size.X - 4 - portraitWidth : 4, 4); image.FlipH = style.PortraitRight ? portrait.MirrorRight : portrait.MirrorLeft;
        // A reused unwrapped label can retain the previous message's minimum width. Clear it
        // before sizing so a shorter centred line uses this box, not the preceding balloon.
        dialogue.Label.Text = "";
        dialogue.Label.Position = labelPosition; dialogue.Label.Size = labelSize;
        dialogue.Label.AutowrapMode = style.Wrap ? TextServer.AutowrapMode.WordSmart : TextServer.AutowrapMode.Off;
        dialogue.Label.AutowrapTrimFlags = 0; dialogue.Label.ClipText = style.Wrap; dialogue.Label.HorizontalAlignment = style.Alignment;
        if (dialogue.Font != font) { dialogue.Label.AddThemeFontOverride(DialogueFontTheme, font); dialogue.ChoiceMarker.AddThemeFontOverride(DialogueFontTheme, font); dialogue.Font = font; }
        dialogue.Begin(pages, message.AutoCloseTicks, style.DismissOnConfirm);
        if (DialogueChoices.TryGetValue(actorId, out var choices)) dialogue.SelectChoice(choices.Selected, choices.Highlight);
        Dialogues[actorId] = dialogue;
        // A shaped frame opens first; the text shows once it is open.
        if (_dialogueShapes.Remove(actorId, out var previousShape)) previousShape.QueueFree();
        if (style.Shape is { } shape)
        {
            var view = new DialogueShapeView { Shape = shape, Box = new Rect2(style.Position, style.Size), Ticks = Math.Max(1, style.ShapeTicks), Position = style.Position, Size = style.Size,
                MouseFilter = Control.MouseFilterEnum.Ignore, TextureRepeat = CanvasItem.TextureRepeatEnum.Enabled, TextureFilter = CanvasItem.TextureFilterEnum.Nearest };
            DialogueLayer.AddChild(view); DialogueLayer.MoveChild(view, box.GetIndex());
            _dialogueShapes[actorId] = view; box.Hide();
            return Error.Ok;
        }
        box.Show(); return Error.Ok;
    }

    public void CloseDialogue(string actorId, bool removed = false)
    {
        if (!Dialogues.TryGetValue(actorId, out var dialogue)) return;
        DialogueAnswers[actorId] = dialogue.ChoiceOverride ?? DialogueChoices.GetValueOrDefault(actorId)?.Selected ?? 0;
        DialogueChoices.Remove(actorId); Dialogues.Remove(actorId); dialogue.Panel.Hide();
        // A shaped frame closes as it opened.
        if (_dialogueShapes.TryGetValue(actorId, out var shape)) shape.Closing = true;
        if (_dialogueWaits.TryGetValue(actorId, out var waits))
        {
            var answer = new DialogueAnswer(DialogueAnswers[actorId], Removed: removed);
            foreach (var wait in waits) { _dialogueWaitAddresses.Remove(wait.Receipt); QueueDialogueCompletion(wait, answer); }
            waits.Clear(); NotifyDialogueCompletions();
        }
    }

    /// <summary>
    /// Show an open dialogue's text exactly as given, for a game whose own text renderer decides what is drawn: one page,
    /// every character visible, no reveal controls, timers or pauses. Lines are the text's line breaks.
    /// </summary>
    public Error SetDialogueText(string actorId, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!Dialogues.TryGetValue(actorId, out var dialogue)) return Error.DoesNotExist;
        ShowGivenText(dialogue, text);
        return Error.Ok;
    }

    /// <summary>
    /// Show an open dialogue exactly as a game's own window renderer has it this frame: the given lines whole (as
    /// <see cref="SetDialogueText"/>), the window rectangle (an opening animation moves and sizes it), a tint over the text,
    /// one highlighted line drawn in its own tint (or none), and a continue marker at a point inside the window (or none).
    /// </summary>
    /// <summary>
    /// A drawing (a window's fill, a screen quad) mixed with what lies under it in display values (the sRGB values shown),
    /// as a console that blends its frame buffer's values does, rather than in the linear light the canvas blends in: over
    /// white, a translucent fill shows less of the white than a linear mix does. Its own alpha is the share it takes.
    /// </summary>
    private const string DisplayBlendShader = "shader_type canvas_item;uniform sampler2D under:hint_screen_texture,filter_nearest;"
        + "vec3 encode(vec3 c){c=max(c,vec3(0.0));return mix(1.055*pow(c,vec3(1.0/2.4))-0.055,c*12.92,lessThan(c,vec3(0.0031308)));}"
        + "vec3 decode(vec3 c){c=max(c,vec3(0.0));return mix(pow((c+0.055)/1.055,vec3(2.4)),c/12.92,lessThan(c,vec3(0.04045)));}"
        + "uniform bool lined;uniform vec4 lines:source_color;uniform float first_line;"
        + "void fragment(){vec3 shown=texture(under,SCREEN_UV).rgb;vec4 c=COLOR;"
        + "if(lined&&mod(floor(SCREEN_UV.y*224.0-first_line),2.0)>=1.0)c=lines;"
        + "COLOR=vec4(decode(mix(encode(shown),encode(c.rgb),c.a)),1.0);}";
    private ShaderMaterial? _displayBlend;
    private static readonly StringName LinedParameter = "lined", LinesParameter = "lines", FirstLineParameter = "first_line";
    private ShaderMaterial DisplayBlendMaterial => _displayBlend ??= new ShaderMaterial { Shader = new Shader { Code = DisplayBlendShader } };

    public Error SetDialogueView(string actorId, in DialogueView view)
    {
        ArgumentNullException.ThrowIfNull(view.Text);
        if (!Dialogues.TryGetValue(actorId, out var dialogue)) return Error.DoesNotExist;
        if (!view.Box.Position.IsFinite() || !view.Box.Size.IsFinite() || view.Box.Size.X < 0 || view.Box.Size.Y < 0) return Error.InvalidParameter;
        // A view that gives its text's place, size and line height lays the text out in its own box: a game's window
        // whose lines stand closer than the dialogue's.
        if (view.TextPadding is { } padding)
        {
            dialogue.Label.Position = padding;
            dialogue.Label.Size = new Vector2(Mathf.Max(1f, view.Box.Size.X - 2f * padding.X), Mathf.Max(1f, view.Box.Size.Y - 2f * padding.Y));
        }
        if (view.FontSize > 0) dialogue.Label.AddThemeFontSizeOverride(DialogueFontSizeTheme, view.FontSize);
        if (view.LineHeight > 0f)
        {
            var lineFont = dialogue.Font ?? DialogueFont ?? ThemeDB.FallbackFont;
            dialogue.Label.AddThemeConstantOverride(DialogueLineSpacingTheme, Mathf.RoundToInt(view.LineHeight - lineFont.GetHeight(view.FontSize > 0 ? view.FontSize : 11)));
        }
        ShowGivenText(dialogue, view.Text);
        dialogue.Panel.Position = view.Box.Position; dialogue.Panel.Size = view.Box.Size;
        dialogue.Label.Modulate = view.Tint;
        if (!dialogue.Frameless && (view.Fill != null || dialogue.Frame != null))
        {
            if (view.Fill is { } fill)
            {
                dialogue.Frame ??= new StyleBoxFlat();
                dialogue.Frame.BgColor = fill; dialogue.Frame.BorderColor = view.Edge ?? Colors.Transparent; dialogue.Frame.SetBorderWidthAll(view.Edge != null ? 1 : 0);
            }
            dialogue.Panel.AddThemeStyleboxOverride(DialoguePanelTheme, view.Fill != null ? dialogue.Frame! : _dialogueFrame!);
            if (view.Fill == null) dialogue.Frame = null;
        }
        if (view.DisplayBlend && view.Fill != null && view.Lines is { } lines)
        {
            // Its lines count from the window's top on a 224-line screen.
            dialogue.LinedFill ??= new ShaderMaterial { Shader = DisplayBlendMaterial.Shader };
            float top = dialogue.Panel.GetGlobalTransformWithCanvas().Origin.Y / Mathf.Max(1f, GetViewport().GetVisibleRect().Size.Y) * 224f;
            dialogue.LinedFill.SetShaderParameter(LinedParameter, true); dialogue.LinedFill.SetShaderParameter(LinesParameter, lines);
            dialogue.LinedFill.SetShaderParameter(FirstLineParameter, Mathf.Floor(top));
            dialogue.Panel.Material = dialogue.LinedFill;
        }
        else dialogue.Panel.Material = view.DisplayBlend && view.Fill != null ? DisplayBlendMaterial : null;
        dialogue.SelectChoice(view.HighlightLine, view.HighlightLine >= 0 ? view.HighlightTint ?? Colors.White : null);
        if (view.Marker is { } point)
        {
            dialogue.ContinueMarker ??= CreateContinueMarker(dialogue.Panel);
            if (view.MarkerAfterText)
            {
                // From the top-right of the text's last line, as the label lays it out.
                var markerFont = dialogue.Font ?? DialogueFont ?? ThemeDB.FallbackFont;
                int size = view.FontSize > 0 ? view.FontSize : 11;
                var textLines = view.Text.Split('\n');
                float pitch = view.LineHeight > 0f ? view.LineHeight : markerFont.GetHeight(size) + 1f;
                point += dialogue.Label.Position + new Vector2(markerFont.GetStringSize(textLines[^1], HorizontalAlignment.Left, -1, size).X, (textLines.Length - 1) * pitch);
            }
            dialogue.ContinueMarker.Position = point; dialogue.ContinueMarker.Visible = true;
            dialogue.ContinueMarker.Color = view.MarkerTint ?? Colors.White;
            dialogue.ContinueMarker.Scale = view.MarkerSize is { } markerSize ? markerSize / new Vector2(6f, 4f) : Vector2.One;
        }
        else if (dialogue.ContinueMarker != null) dialogue.ContinueMarker.Visible = false;
        return Error.Ok;
    }

    private static Polygon2D CreateContinueMarker(Panel panel)
    {
        var marker = new Polygon2D { Polygon = [new(0, 0), new(6, 0), new(3, 4)], Color = Colors.White, Visible = false };
        panel.AddChild(marker); return marker;
    }

    /// <summary>One page holding the text's lines (no wrap), every character visible; the lines are choice rows.</summary>
    private void ShowGivenText(DialogueState dialogue, string text)
    {
        var lines = text.Split('\n'); var offsets = new int[lines.Length]; var rows = new int[lines.Length]; int count = 0;
        for (int line = 0; line < lines.Length; line++)
        {
            offsets[line] = count; rows[line] = line;
            foreach (var _ in lines[line].EnumerateRunes()) count++;
            if (line + 1 < lines.Length) count++;
        }
        var font = dialogue.Font ?? DialogueFont ?? ThemeDB.FallbackFont;
        dialogue.Pages = [new DialoguePage { Text = text, ScalarCount = count, LineRows = rows, LineOffsets = offsets, LineTexts = lines, LineHeight = font.GetHeight(11) + 1 }];
        dialogue.Page = dialogue.Pause = dialogue.NextControl = dialogue.AutoClose = 0; dialogue.AwaitingConfirm = false; dialogue.ConfirmRemaining = -1;
        dialogue.Label.Text = text; dialogue.Label.VisibleCharacters = count; dialogue.UpdateChoice();
    }

    public void SetDialogueTransition(int ticks) => DialogueTransitionTicks = Math.Max(1, ticks);

    private readonly Dictionary<string, DialogueShapeView> _dialogueShapes = new();

    /// <summary>Shades a dialogue (its frame and text alike) and, when asked, raises it over the others.</summary>
    public void SetDialogueShade(string actorId, Color shade, bool front = false)
    {
        _dialogueShapes.TryGetValue(actorId, out var shape);
        if (shape != null) { shape.Modulate = shade; if (front) DialogueLayer.MoveChild(shape, -1); }
        if (!Dialogues.TryGetValue(actorId, out var dialogue)) return;
        dialogue.Panel.Modulate = shade;
        if (front) DialogueLayer.MoveChild(dialogue.Panel, -1);
    }

    /// <summary>Sets how long a dialogue's shaped frame takes to open or close, keeping how far it has gone.</summary>
    public void RetimeDialogueShape(string actorId, int ticks)
    {
        if (_dialogueShapes.TryGetValue(actorId, out var shape)) shape.Retime(ticks);
    }

    /// <summary>Opens and closes the shaped frames by a tick, showing a dialogue's text once its frame is open.</summary>
    private void AdvanceDialogueShapes()
    {
        foreach (var (actorId, shape) in _dialogueShapes)
        {
            shape.Step();
            if (!shape.Closing && shape.Open && Dialogues.TryGetValue(actorId, out var dialogue)) dialogue.Panel.Visible = true;
            if (shape.Closed) { _dialogueShapes.Remove(actorId); shape.QueueFree(); }
        }
    }

    public void AdvanceDialogue()
    {
        _advancingDialogues=true;
        try
        {
            foreach (var entry in Dialogues)
            {
                string actorId=entry.Key; var dialogue=entry.Value; var label=dialogue.Label;
                if (dialogue.ConfirmSettling || dialogue.AcknowledgePause()) continue;
                if (dialogue.ConfirmPauseDue) { dialogue.RevealTo(label.VisibleCharacters); continue; }
                if (label.VisibleCharacters < dialogue.Current.ScalarCount) { dialogue.RevealTo(dialogue.Current.ScalarCount); dialogue.Pause = 0; }
                else if (dialogue.Page + 1 < dialogue.Pages.Length) dialogue.NextPage();
                else if (dialogue.Current.ConfirmWindow is { } window)
                {
                    dialogue.ChoiceOverride = DialogueChoices.GetValueOrDefault(actorId)?.Selected ?? 0;
                    dialogue.ConfirmSettling = true; dialogue.AutoClose = window.ConfirmedTicks;
                }
                else if (dialogue.DismissOnConfirm) CloseDialogue(actorId);
            }
        }
        finally { _advancingDialogues=false; }
        NotifyDialogueCompletions();
    }

    public void SelectDialogue(int direction)
    {
        foreach (var entry in DialogueChoices)
        {
            string actor = entry.Key; var choices = entry.Value; int selected = choices.Wrap ? choices.First + Mathf.PosMod(choices.Selected - choices.First + direction, choices.Last - choices.First + 1) : Math.Clamp(choices.Selected + direction, choices.First, choices.Last); choices.Selected = selected;
            if (Dialogues.TryGetValue(actor, out var dialogue)) dialogue.SelectChoice(selected, choices.Highlight);
        }
    }
}
