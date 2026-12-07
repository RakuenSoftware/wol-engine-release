using Godot;
using System;
using System.Collections.Generic;
using GArray = Godot.Collections.Array;
using GDictionary = Godot.Collections.Dictionary;

namespace Wol.Engine.Display;

/// <summary>Shared graphics preferences, verified monitor modes and native HDR output.</summary>
public partial class DisplaySettings : Node
{
    public const string Preferences = "user://settings.cfg";

    /// <summary>A saved preference (a game's own among the engine's), or the fallback when none is saved.</summary>
    public static T Preference<[MustBeVariant] T>(string section, string key, T fallback)
    {
        using var config = new ConfigFile();
        return config.Load(Preferences) == Error.Ok ? config.GetValue(section, key, Variant.From(fallback)).As<T>() : fallback;
    }

    /// <summary>Saves a preference beside the others.</summary>
    public static Error SetPreference<[MustBeVariant] T>(string section, string key, T value)
    {
        using var config = new ConfigFile();
        config.Load(Preferences);
        config.SetValue(section, key, Variant.From(value));
        var result = config.Save(Preferences);
        if (result != Error.Ok) GD.PushWarning($"Could not save the {section} preferences: {result}");
        return result;
    }
    [Signal] public delegate void HdrOutputChangedEventHandler();
    [Signal] public delegate void DisplayResolutionsChangedEventHandler();
    [Signal] public delegate void DisplayRatesChangedEventHandler();
    /// <summary>Sprite or font enlargement changed; owners of loaded 2D textures should reload them.</summary>
    [Signal] public delegate void AssetScalingChangedEventHandler();
    public bool InterpolateFrames = true;
    public bool Fullscreen, SmoothUi, Fxaa, SupportsFxaa, SmoothField;
    public int Msaa = 2, Anisotropy = 3, FrameLimit, DisplayScreen = -1;
    public float RenderScale = 1;
    public const int DefaultSpriteScale = 2, DefaultFontScale = 4;
    /// <summary>Enhanced 2D art and enhanced text are independent. Each has a 2, 4 or 8 factor used while enabled.</summary>
    public bool EnhanceSprites = true, EnhanceText = true;
    /// <summary>Draw straight-segment approximations of round shapes as circles (<see cref="World.FieldScene.RoundCurvedModels"/>); original geometry when disabled.</summary>
    public bool RoundGeometry = true;
    public int SpriteScale = DefaultSpriteScale, FontScale = DefaultFontScale;
    /// <summary>Crisp Scale2x-family enlargement for sprites, portraits and interface tiles; original pixels when disabled.</summary>
    public TextureScaling SpriteScaling => EnhanceSprites ? new(SpriteScale, false) : TextureScaling.Original;
    /// <summary>Anti-aliased enlargement for fonts and pre-rendered text; original pixels when disabled.</summary>
    public TextureScaling FontScaling => EnhanceText ? new(FontScale, true) : TextureScaling.Original;
    public double DisplayRefresh = -1;
    public Vector2I WindowResolution = new(1280, 720);
    public Godot.Collections.Array<Vector2I> AvailableResolutions = new();
    public bool ModesEnumerated, HdrEnabled = true, HdrSupported, HdrActive;
    public double HdrHeadroom = 1;
    private GArray _resolutionSignature = new();
    private int _synchronizedScreen = -2;
    private double _pollElapsed;

    public override void _Ready()
    {
        SupportsFxaa = RenderingServer.GetCurrentRenderingMethod().ToString() is "forward_plus" or "mobile";
        using var config = new ConfigFile();
        if (config.Load(Preferences) == Error.Ok)
        {
            Fullscreen = config.GetValue("display", "fullscreen", false).AsBool();
            SmoothUi = config.GetValue("graphics", "smooth_ui", config.GetValue("display", "smooth_menu", false)).AsBool();
            Msaa = Math.Clamp(config.GetValue("graphics", "msaa", 2).AsInt32(), 0, 3);
            Anisotropy = Math.Clamp(config.GetValue("graphics", "anisotropy", 3).AsInt32(), 0, 4);
            Fxaa = config.GetValue("graphics", "fxaa", false).AsBool();
            InterpolateFrames = config.GetValue("graphics", "interpolate_frames", true).AsBool();
            SmoothField = config.GetValue("graphics", "smooth_field", false).AsBool();
            RenderScale = Math.Clamp(config.GetValue("graphics", "render_scale", 1.0).AsSingle(), .5f, 2);
            EnhanceSprites = config.GetValue("graphics", "enhance_sprites", true).AsBool();
            EnhanceText = config.GetValue("graphics", "enhance_text", true).AsBool();
            RoundGeometry = config.GetValue("graphics", "round_geometry", true).AsBool();
            SpriteScale = EnhancedFactor(config.GetValue("graphics", "sprite_scale", DefaultSpriteScale).AsInt32(), DefaultSpriteScale);
            FontScale = EnhancedFactor(config.GetValue("graphics", "font_scale", DefaultFontScale).AsInt32(), DefaultFontScale);
            FrameLimit = Math.Max(0, config.GetValue("display", "frame_limit", 0).AsInt32());
            var stored = config.GetValue("display", "resolution", WindowResolution);
            if (stored.VariantType == Variant.Type.Vector2I && stored.AsVector2I() is var size && size.X > 0 && size.Y > 0) WindowResolution = size;
            DisplayScreen = config.GetValue("display", "screen", -1).AsInt32();
            HdrEnabled = config.GetValue("graphics", "hdr_enabled", true).AsBool();
        }
        ApplyGraphics();
        var args = OS.GetCmdlineArgs();
        if (System.Array.IndexOf(args, "--resolution") < 0 && System.Array.IndexOf(args, "--fullscreen") < 0) ApplyDisplay();
    }

    private static int EnhancedFactor(int factor, int fallback) => factor is 2 or 4 or 8 ? factor : fallback;

    /// <summary>Change enhanced 2D art and text independently. Factors are 2, 4 or 8; owners reload on the signal.</summary>
    public void SetAssetScaling(bool enhanceSprites, int spriteScale, bool enhanceText, int fontScale)
    {
        if (spriteScale is not (2 or 4 or 8) || fontScale is not (2 or 4 or 8)) throw new ArgumentOutOfRangeException(nameof(spriteScale), "Enhanced scale factors are 2, 4 or 8.");
        if (enhanceSprites == EnhanceSprites && spriteScale == SpriteScale && enhanceText == EnhanceText && fontScale == FontScale) return;
        EnhanceSprites = enhanceSprites; SpriteScale = spriteScale; EnhanceText = enhanceText; FontScale = fontScale;
        EmitSignal(SignalName.AssetScalingChanged);
    }

    public void ApplyGraphics()
    {
        var scenes = GetNodeOrNull<SceneManager>("/root/SceneManager"); if (scenes != null && scenes.PresentationInterpolation != InterpolateFrames) scenes.PresentationInterpolation = InterpolateFrames;
        var viewport = GetTree().Root;
        viewport.Msaa3D = (Viewport.Msaa)Msaa;
        if (SupportsFxaa) viewport.ScreenSpaceAA = Fxaa ? Viewport.ScreenSpaceAAEnum.Fxaa : Viewport.ScreenSpaceAAEnum.Disabled;
        viewport.Scaling3DScale = RenderScale;
        viewport.Set("anisotropic_filtering_level", Anisotropy);
        UpdateDisplayRate();
        UpdateHdrOutput();
        GetTree().SetGroup("wol_ui", "texture_filter", (int)(SmoothUi ? CanvasItem.TextureFilterEnum.Linear : CanvasItem.TextureFilterEnum.Nearest));
        foreach (var node in GetTree().GetNodesInGroup("wol_fields"))
            if (node is World.FieldScene field) { field.TextureFilter = SmoothField ? BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic : BaseMaterial3D.TextureFilterEnum.NearestWithMipmapsAnisotropic; field.RoundCurvedModels = RoundGeometry; }
    }

    private static readonly int[] StandardFrameRates =
        { 30, 40, 45, 50, 60, 72, 75, 90, 100, 120, 144, 165, 175, 180, 200, 240, 280, 300, 360, 480, 500, 540 };

    // Presentation caps never change the source simulation clock or OS mode.
    public Godot.Collections.Array<int> AvailableFrameRates(double refresh)
    {
        var rates = new Godot.Collections.Array<int> { 0 };
        if (refresh <= 0 || !double.IsFinite(refresh)) return rates;
        int ceiling = Math.Max(1, (int)Math.Ceiling(refresh));
        int native = Math.Max(1, (int)Math.Round(refresh));
        var sorted = new SortedSet<int>();
        foreach (int rate in StandardFrameRates)
            if (rate <= ceiling) sorted.Add(rate);
        sorted.Add(native);
        foreach (int rate in sorted) rates.Add(rate);
        return rates;
    }

    public void UpdateDisplayRate()
    {
        double refresh = -1;
        if (DisplayServer.GetName() != "headless")
        {
            int screen = DisplayServer.WindowGetCurrentScreen();
            refresh = DisplayServer.ScreenGetRefreshRate(screen);
            var signature = new GArray { screen, DisplayServer.ScreenGetPosition(screen), DisplayServer.ScreenGetSize(screen) };
            if (!signature.RecursiveEqual(_resolutionSignature)) RefreshResolutions();
            if (_synchronizedScreen != screen || DisplayServer.WindowGetVsyncMode() is DisplayServer.VSyncMode.Disabled or DisplayServer.VSyncMode.Adaptive)
            {
                DisplayServer.WindowSetVsyncMode(DisplayServer.VSyncMode.Mailbox);
                _synchronizedScreen = screen;
            }
        }
        bool changed = !Mathf.IsEqualApprox(refresh, DisplayRefresh);
        DisplayRefresh = refresh;
        if (!AvailableFrameRates(refresh).Contains(FrameLimit)) FrameLimit = 0;
        Godot.Engine.MaxFps = FrameLimit > 0 ? FrameLimit : refresh > 0 ? Math.Max(1, (int)Math.Ceiling(refresh)) : 0;
        if (changed) EmitSignal(SignalName.DisplayRatesChanged);
    }

    public override void _Process(double delta)
    {
        _pollElapsed += delta;
        if (_pollElapsed < .5) return;
        _pollElapsed = 0;
        UpdateDisplayRate();
        UpdateHdrOutput();
    }

    public void RefreshResolutions()
    {
        var modes = new Godot.Collections.Array<Vector2I>();
        ModesEnumerated = false;
        if (DisplayServer.GetName() != "headless")
        {
            int screen = DisplayServer.WindowGetCurrentScreen();
            var position = DisplayServer.ScreenGetPosition(screen);
            var desktop = DisplayServer.ScreenGetSize(screen);
            _resolutionSignature = new GArray { screen, position, desktop };
            if (ClassDB.ClassExists("NativeDisplayModes"))
            {
                using var inventory = ClassDB.Instantiate("NativeDisplayModes").AsGodotObject();
                var report = inventory.Call("supported_resolutions", DisplayServer.GetName(), position, desktop).AsGodotDictionary();
                foreach (var value in report.GetValueOrDefault("resolutions", new GArray()).AsGodotArray())
                    if (value.VariantType == Variant.Type.Vector2I && value.AsVector2I() is var dimensions && dimensions.X > 0 && dimensions.Y > 0 && !modes.Contains(dimensions)) modes.Add(dimensions);
                ModesEnumerated = report.GetValueOrDefault("enumerated", false).AsBool();
            }
            if (desktop.X > 0 && desktop.Y > 0 && !modes.Contains(desktop)) modes.Add(desktop);
            if (!modes.Contains(WindowResolution)) WindowResolution = desktop;
        }
        bool changed = !modes.RecursiveEqual(AvailableResolutions);
        AvailableResolutions = modes;
        if (changed) EmitSignal(SignalName.DisplayResolutionsChanged);
    }

    public void ApplyDisplay()
    {
        if (DisplayServer.GetName() == "headless") return;
        if (DisplayScreen >= 0 && DisplayScreen < DisplayServer.GetScreenCount()) DisplayServer.WindowSetCurrentScreen(DisplayScreen);
        RefreshResolutions();
        DisplayServer.WindowSetMode(Fullscreen ? DisplayServer.WindowMode.Fullscreen : DisplayServer.WindowMode.Windowed);
        if (!Fullscreen)
        {
            // Through the root Window, not the display server alone: the window's own size is what the root
            // viewport renders at, and a size set only on the display server leaves the picture at its old size,
            // stretched over the larger window.
            var window = GetTree().Root;
            window.Size = WindowResolution;
            var screen = DisplayServer.ScreenGetUsableRect(DisplayServer.WindowGetCurrentScreen());
            window.Position = screen.Position + (screen.Size - window.Size) / 2;
        }
        UpdateDisplayRate();
        UpdateHdrOutput();
    }

    public void UpdateHdrOutput()
    {
        var window = GetTree().Root;
        bool modern = RenderingServer.GetCurrentRenderingMethod().ToString() is "forward_plus" or "mobile";
        // Display-space blending draws canvas colours without an HDR 2D intermediate.
        bool hdr2D = modern && !DisplaySpace.Enabled;
        if (window.UseHdr2D != hdr2D) window.UseHdr2D = hdr2D;
        // Unsupported output requests are rejected by Godot; keep the preference without repeating them.
        bool supported = DisplayServer.GetName() != "headless" && modern && DisplayServer.WindowIsHdrOutputSupported();
        bool requested = HdrEnabled && supported;
        if (window.HdrOutputRequested != requested) window.HdrOutputRequested = requested;
        if (supported)
        {
            // Always follow OS reference white and per-display calibration, including
            // for profiles saved by versions that exposed manual luminance controls.
            if (DisplayServer.WindowGetHdrOutputReferenceLuminance() != -1) DisplayServer.WindowSetHdrOutputReferenceLuminance(-1);
            if (DisplayServer.WindowGetHdrOutputMaxLuminance() != -1) DisplayServer.WindowSetHdrOutputMaxLuminance(-1);
        }
        bool active = supported && DisplayServer.WindowIsHdrOutputEnabled();
        // Above reference white needs an HDR 2D canvas (an 8-bit canvas holds at most reference white).
        double headroom = active && window.UseHdr2D ? window.GetOutputMaxLinearValue() : 1;
        if (supported == HdrSupported && active == HdrActive && Mathf.IsEqualApprox(headroom, HdrHeadroom)) return;
        HdrSupported = supported; HdrActive = active; HdrHeadroom = headroom;
        EmitSignal(SignalName.HdrOutputChanged);
    }

    public void SavePreferences()
    {
        using var config = new ConfigFile(); config.Load(Preferences);
        config.SetValue("display", "fullscreen", Fullscreen);
        config.SetValue("graphics", "smooth_ui", SmoothUi); config.SetValue("graphics", "interpolate_frames", InterpolateFrames);
        config.SetValue("display", "resolution", WindowResolution);
        config.SetValue("display", "screen", DisplayScreen);
        config.SetValue("display", "vsync", true);
        config.SetValue("display", "frame_limit", FrameLimit);
        config.SetValue("graphics", "msaa", Msaa);
        config.SetValue("graphics", "anisotropy", Anisotropy);
        config.SetValue("graphics", "fxaa", Fxaa);
        config.SetValue("graphics", "smooth_field", SmoothField);
        config.SetValue("graphics", "render_scale", RenderScale);
        config.SetValue("graphics", "enhance_sprites", EnhanceSprites);
        config.SetValue("graphics", "enhance_text", EnhanceText);
        config.SetValue("graphics", "round_geometry", RoundGeometry);
        config.SetValue("graphics", "sprite_scale", SpriteScale);
        config.SetValue("graphics", "font_scale", FontScale);
        config.SetValue("graphics", "hdr_enabled", HdrEnabled);
        if (config.HasSectionKey("graphics", "hdr_paper_white")) config.EraseSectionKey("graphics", "hdr_paper_white");
        if (config.HasSectionKey("graphics", "hdr_peak")) config.EraseSectionKey("graphics", "hdr_peak");
        var result = config.Save(Preferences);
        if (result != Error.Ok) GD.PushWarning("Could not save graphics settings: " + result);
    }
}
