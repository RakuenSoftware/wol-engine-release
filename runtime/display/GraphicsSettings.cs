using Godot;
using System;

namespace Wol.Engine.Display;

/// <summary>Shared settings controls; the game owns dialog lifetime and save timing.</summary>
public partial class GraphicsSettings : GridContainer
{
    [Export] public NodePath SettingsPath { get; set; } = new("/root/DisplaySettings");
    [Export] public int OriginalFrameRate { get; set; }
    private DisplaySettings _settings = null!;

    public override void _Ready()
    {
        _settings = GetNode<DisplaySettings>(SettingsPath);
        GetNode<CheckButton>("Interpolation").Toggled += value => { _settings.InterpolateFrames = value; _settings.ApplyGraphics(); };
        GetNode<OptionButton>("MSAA").ItemSelected += value => { _settings.Msaa = (int)value; _settings.ApplyGraphics(); };
        GetNode<OptionButton>("Anisotropy").ItemSelected += value => { _settings.Anisotropy = (int)value; _settings.ApplyGraphics(); };
        GetNode<CheckButton>("FXAA").Toggled += value => { _settings.Fxaa = value; _settings.ApplyGraphics(); };
        GetNode<OptionButton>("TextureFilter").ItemSelected += value => { _settings.SmoothField = value == 1; _settings.ApplyGraphics(); };
        GetNode<Godot.Range>("RenderScale").ValueChanged += value => { _settings.RenderScale = (float)value / 100; _settings.ApplyGraphics(); };
        GetNode<CheckButton>("UISmoothing").Toggled += value => { _settings.SmoothUi = value; _settings.ApplyGraphics(); };
        GetNode<CheckButton>("RoundGeometry").Toggled += value => { _settings.RoundGeometry = value; _settings.ApplyGraphics(); };
        GetNode<CheckButton>("EnhanceSprites").Toggled += value => { _settings.SetAssetScaling(value, _settings.SpriteScale, _settings.EnhanceText, _settings.FontScale); RefreshAssetScaling(); };
        GetNode<OptionButton>("SpriteScale").ItemSelected += index => _settings.SetAssetScaling(_settings.EnhanceSprites, GetNode<OptionButton>("SpriteScale").GetItemId((int)index), _settings.EnhanceText, _settings.FontScale);
        GetNode<CheckButton>("EnhanceText").Toggled += value => { _settings.SetAssetScaling(_settings.EnhanceSprites, _settings.SpriteScale, value, _settings.FontScale); RefreshAssetScaling(); };
        GetNode<OptionButton>("FontScale").ItemSelected += index => _settings.SetAssetScaling(_settings.EnhanceSprites, _settings.SpriteScale, _settings.EnhanceText, GetNode<OptionButton>("FontScale").GetItemId((int)index));
        GetNode<OptionButton>("FrameLimit").ItemSelected += index => { _settings.FrameLimit = GetNode<OptionButton>("FrameLimit").GetItemId((int)index); _settings.UpdateDisplayRate(); };
        GetNode<CheckButton>("Fullscreen").Toggled += value => { _settings.Fullscreen = value; _settings.ApplyDisplay(); Refresh(); };
        GetNode<OptionButton>("Screen").ItemSelected += value => { _settings.DisplayScreen = (int)value; _settings.ApplyDisplay(); Refresh(); };
        GetNode<OptionButton>("Resolution").ItemSelected += index =>
        {
            if (index < 0 || index >= _settings.AvailableResolutions.Count) return;
            _settings.WindowResolution = _settings.AvailableResolutions[(int)index]; _settings.ApplyDisplay();
        };
        GetNode<CheckButton>("HDR").Toggled += value => { _settings.HdrEnabled = value; _settings.UpdateHdrOutput(); RefreshHdr(); };
        _settings.DisplayResolutionsChanged += RefreshResolutions;
        _settings.DisplayRatesChanged += RefreshFrameRates;
        _settings.HdrOutputChanged += RefreshHdr;
        Refresh();
    }

    public override void _ExitTree()
    {
        if (!IsInstanceValid(_settings)) return;
        _settings.DisplayResolutionsChanged -= RefreshResolutions;
        _settings.DisplayRatesChanged -= RefreshFrameRates;
        _settings.HdrOutputChanged -= RefreshHdr;
    }

    private void RefreshAssetScaling()
    {
        GetNode<CheckButton>("EnhanceSprites").SetPressedNoSignal(_settings.EnhanceSprites);
        GetNode<CheckButton>("EnhanceText").SetPressedNoSignal(_settings.EnhanceText);
        GetNode<CheckButton>("RoundGeometry").SetPressedNoSignal(_settings.RoundGeometry);
        var sprites = GetNode<OptionButton>("SpriteScale"); sprites.Select(sprites.GetItemIndex(_settings.SpriteScale)); sprites.Disabled = !_settings.EnhanceSprites;
        var text = GetNode<OptionButton>("FontScale"); text.Select(text.GetItemIndex(_settings.FontScale)); text.Disabled = !_settings.EnhanceText;
    }

    public void Refresh()
    {
        GetNode<CheckButton>("Interpolation").SetPressedNoSignal(_settings.InterpolateFrames);
        GetNode<CheckButton>("Fullscreen").SetPressedNoSignal(_settings.Fullscreen);
        GetNode<OptionButton>("MSAA").Select(_settings.Msaa);
        GetNode<OptionButton>("Anisotropy").Select(_settings.Anisotropy);
        var fxaa = GetNode<CheckButton>("FXAA");
        fxaa.SetPressedNoSignal(_settings.Fxaa); fxaa.Disabled = !_settings.SupportsFxaa; fxaa.Visible = _settings.SupportsFxaa;
        GetNode<Control>("FXAALabel").Visible = _settings.SupportsFxaa;
        GetNode<OptionButton>("TextureFilter").Select(_settings.SmoothField ? 1 : 0);
        GetNode<CheckButton>("UISmoothing").SetPressedNoSignal(_settings.SmoothUi);
        RefreshAssetScaling();
        GetNode<Godot.Range>("RenderScale").SetValueNoSignal(_settings.RenderScale * 100);
        _settings.RefreshResolutions(); RefreshResolutions();
        var screens = GetNode<OptionButton>("Screen"); screens.Clear();
        if (DisplayServer.GetName() != "headless")
        {
            for (int index = 0; index < DisplayServer.GetScreenCount(); index++)
            {
                var size = DisplayServer.ScreenGetSize(index);
                screens.AddItem($"Display {index + 1} — {size.X} × {size.Y}");
            }
            if (screens.ItemCount > 0) screens.Select(DisplayServer.WindowGetCurrentScreen());
        }
        RefreshFrameRates(); RefreshHdr();
    }

    private void RefreshFrameRates()
    {
        var limit = GetNode<OptionButton>("FrameLimit"); limit.Clear();
        double rate = _settings.DisplayRefresh;
        limit.AddItem(rate > 0 ? $"Match display ({rate:F2} Hz)" : "Match display", 0);
        foreach (int cap in _settings.AvailableFrameRates(rate))
            if (cap != 0) limit.AddItem($"{cap} FPS{(cap == OriginalFrameRate ? " (Original)" : "")}", cap);
        limit.Select(Math.Max(0, limit.GetItemIndex(_settings.FrameLimit)));
    }

    private void RefreshHdr()
    {
        var hdr = GetNode<CheckButton>("HDR"); hdr.SetPressedNoSignal(_settings.HdrEnabled); hdr.Disabled = !_settings.HdrSupported;
        GetNode<Label>("HDRStatus").Text = _settings.HdrActive ? "HDR active · Automatic" : _settings.HdrSupported ? "SDR" : "SDR · HDR unavailable";
    }

    private void RefreshResolutions()
    {
        var resolutions = GetNode<OptionButton>("Resolution"); resolutions.Clear();
        var desktop = DisplayServer.GetName() != "headless" ? DisplayServer.ScreenGetSize(DisplayServer.WindowGetCurrentScreen()) : Vector2I.Zero;
        foreach (var size in _settings.AvailableResolutions) resolutions.AddItem($"{size.X} × {size.Y}{(size == desktop ? " (Desktop)" : "")}");
        if (resolutions.ItemCount == 0) resolutions.AddItem("Display modes unavailable");
        else resolutions.Select(Math.Max(0, _settings.AvailableResolutions.IndexOf(_settings.WindowResolution)));
        resolutions.Disabled = _settings.Fullscreen || _settings.AvailableResolutions.Count == 0;
        resolutions.TooltipText = _settings.Fullscreen ? "Fullscreen uses the desktop mode." : _settings.ModesEnumerated ? "Modes reported by the active monitor." : "Only the current desktop mode could be verified.";
    }
}
