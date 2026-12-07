// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using Godot;

namespace Wol.Engine.UI;

/// <summary>
/// Godot <see cref="CanvasLayer"/> implementation of <see cref="IUIOverlay"/>: renders declarative
/// <see cref="UIPanelDocument"/> modals with an opaque framed panel and emits button IDs through <see cref="ActionPressed"/>.
/// </summary>
public sealed partial class GodotUIOverlay : CanvasLayer, IUIOverlay
{
    private ColorRect _backdrop = null!;
    private PanelContainer _panel = null!;
    private Label _title = null!, _body = null!, _status = null!;
    private HBoxContainer _actions = null!;
    private readonly List<Button> _buttons = new();

    public event Action<string>? ActionPressed;

    public override void _Ready()
    {
        Layer = 12;
        Visible = false;

        _backdrop = new ColorRect { AnchorRight = 1, AnchorBottom = 1, Color = new Color(0.03f, 0.05f, 0.11f, 0.55f) };
        AddChild(_backdrop);

        var center = new CenterContainer { AnchorRight = 1, AnchorBottom = 1 };
        _panel = new PanelContainer { CustomMinimumSize = new Vector2(540, 0) };
        _panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(0.04f, 0.06f, 0.13f, 0.96f),
            BorderColor = new Color(0.36f, 0.52f, 0.80f, 0.92f),
            BorderWidthLeft = 2,
            BorderWidthTop = 2,
            BorderWidthRight = 2,
            BorderWidthBottom = 2,
            CornerRadiusTopLeft = 4,
            CornerRadiusTopRight = 4,
            CornerRadiusBottomLeft = 4,
            CornerRadiusBottomRight = 4,
            ContentMarginLeft = 18,
            ContentMarginTop = 14,
            ContentMarginRight = 18,
            ContentMarginBottom = 14,
        });

        var box = new VBoxContainer();
        box.AddThemeConstantOverride("separation", 10);

        _title = new Label { HorizontalAlignment = HorizontalAlignment.Center };
        box.AddChild(_title);

        _body = new Label { AutowrapMode = TextServer.AutowrapMode.Word };
        box.AddChild(_body);

        _status = new Label { HorizontalAlignment = HorizontalAlignment.Center, AutowrapMode = TextServer.AutowrapMode.Word };
        box.AddChild(_status);

        _actions = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        _actions.AddThemeConstantOverride("separation", 8);
        box.AddChild(_actions);

        _panel.AddChild(box);
        center.AddChild(_panel);
        AddChild(center);
    }

    public void Present(UIPanelDocument document)
    {
        Visible = true;
        _backdrop.Color = new Color(
            document.BackdropTint.Red / 255f,
            document.BackdropTint.Green / 255f,
            document.BackdropTint.Blue / 255f,
            document.BackdropTint.Alpha / 255f);
        _panel.CustomMinimumSize = new Vector2(document.MinWidth, 0);
        _title.Text = document.Title;
        _body.Text = document.Body;
        _body.Visible = document.Body.Length > 0;
        _status.Text = document.Status;
        _status.Visible = document.Status.Length > 0;

        foreach (var existing in _buttons) existing.QueueFree();
        _buttons.Clear();

        Button? toFocus = null;
        foreach (var spec in document.Buttons)
        {
            string id = spec.Id;
            var button = new Button { Text = spec.Label, Disabled = spec.Disabled };
            button.Pressed += () => ActionPressed?.Invoke(id);
            _actions.AddChild(button);
            _buttons.Add(button);
            if (spec.Focused && !spec.Disabled) toFocus = button;
        }
        toFocus?.GrabFocus();
    }

    public new void Hide() => Visible = false;
}
