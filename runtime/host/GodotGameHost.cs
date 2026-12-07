// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Godot;
using Wol.Engine.Audio;
using Wol.Engine.Controls;
using Wol.Engine.Display;
using Wol.Engine.Imaging;
using Wol.Engine.Install;
using Wol.Engine.Media;
using Wol.Engine.Models;
using Wol.Engine.UI;
using Wol.Engine.World;

namespace Wol.Engine.Host;

/// <summary>
/// Reusable Godot 4.7.2 .NET application host implementing <see cref="IGameHost"/> for any portable
/// <see cref="IGameApp"/>. Owns package verification (<c>--verify-package</c>), headless and interactive
/// disc installation (<c>--install-disc=</c>), settings dialog, viewport/2D/video/movie rendering,
/// 3D stage mounting, and input forwarding so games need zero Godot code.
/// </summary>
/// <summary>Idempotent runtime script registration entry point invoked by game module initializers.</summary>
public static class EngineRuntime
{
    private static bool _initialized;

    public static void Initialize()
    {
        if (_initialized) return;
        _initialized = true;
        try { Godot.Bridge.ScriptManagerBridge.LookupScriptsInAssembly(typeof(SceneManager).Assembly); }
        catch (ArgumentException) { }
    }
}

public partial class GodotGameHost : Control, IGameHost
{
    static GodotGameHost() => EngineRuntime.Initialize();

    private const int KeyConfirm = 64;
    private const int KeyCancel = 65;
    private const int KeyUp = 66;
    private const int KeyDown = 67;
    private const int KeyLeft = 68;
    private const int KeyRight = 69;
    private const int KeyShoot = 70;

    private IGameApp _app = null!;
    private string _installRoot = "";
    private string _cliDiscPath = "";
    private bool _started;

    // Installer UI state
    private Control? _installerRoot;
    private Label? _installerMessage;
    private readonly List<LineEdit> _installerPaths = new();
    private readonly List<Button> _installerChooses = new();
    private int _installerPickingIndex;
    private Button? _installerStart;
    private FileDialog? _installerPicker;
    private Task<string>? _installWorker;
    private AcceptDialog? _fatalDialog;
    private ColorRect? _clipTop, _clipBottom, _clipLeft, _clipRight;
    private CanvasLayer? _clipLayer;

    // Running game visual tree
    private ColorRect _black = null!;
    private Control _frame = null!;
    private VideoStreamPlayer _video = null!;
    private VideoStream? _currentVideo;
    private AudioStreamPlayer? _xaPlayer;
    private SubViewport _viewport = null!;
    private TextureRect _scenePicture = null!;
    private TextureRect _moviePicture = null!;
    private Image? _movieImage;
    private ImageTexture? _movieTexture;
    private GodotScreenOverlay _subtitleOverlay = null!;
    private Control _screen2D = null!;
    private Control _layer2DNormal = null!;
    private Control _layer2DAdditive = null!;
    private Control _layer2DFade = null!;
    private TextureRect _pause = null!;
    private Label _notice = null!;
    private AcceptDialog _settings = null!;
    private DisplaySettings? _displaySettings;
    private GraphicsSettings? _graphicsSettings;
    private TabContainer? _settingsTabs;
    private GodotAudioHost _audio = null!;

    private readonly Dictionary<string, ImageTexture> _textures2D = new(StringComparer.Ordinal);
    private readonly List<Sprite2DCommand> _commandsNormal = new();
    private readonly List<Sprite2DCommand> _commandsAdditive = new();
    private float _fade2D;
    private Node3D? _activeSceneNode;
    private Node3D? _activeFieldNode;
    private GodotAssetBackend? _assetBackend;

    protected virtual IGameApp CreateApp()
    {
        var gameAsm = LoadGameAssembly();
        var attr = gameAsm?.GetCustomAttribute<WolGameAppAttribute>();
        if (attr == null)
        {
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                attr = asm.GetCustomAttribute<WolGameAppAttribute>();
                if (attr != null) break;
            }
        }
        if (attr == null)
            throw new InvalidOperationException("No [assembly: WolGameApp(typeof(...))] registration was found for this game.");
        if (Activator.CreateInstance(attr.AppType) is not IGameApp app)
            throw new InvalidOperationException($"Registered WolGameApp type {attr.AppType.FullName} does not implement IGameApp.");
        return app;
    }

    private static Assembly? LoadGameAssembly()
    {
        string name = ProjectSettings.GetSetting("dotnet/project/assembly_name", "").AsString();
        if (name.Length == 0) return null;
        try { return Assembly.Load(name); }
        catch { return null; }
    }

    public IGameApp App => _app;
    public AcceptDialog SettingsDialog => _settings;
    public HSlider VolumeSlider { get; private set; } = null!;

    public string InstallRoot => _installRoot;
    public string UserDataRoot => OS.GetUserDataDir();
    public IInstallHost InstallHost => GodotInstallHost.Instance;
    public IAssetBackend AssetBackend => _assetBackend ??= new GodotAssetBackend();
    public IAudioHost Audio => _audio;
    public IScreenOverlay SubtitleOverlay => _subtitleOverlay;
    public bool SettingsOpen => _settings != null && GodotObject.IsInstanceValid(_settings) && _settings.Visible;
    public bool VideoPlaying => _video != null && _video.IsPlaying();
    public double VideoPosition => _video?.Stream == null ? 0.0 : _video.StreamPosition;
    public bool Ps1XaPlaying => _xaPlayer != null && GodotObject.IsInstanceValid(_xaPlayer) && _xaPlayer.Playing;
    public bool AudioMono
    {
        get => GetNodeOrNull<AudioSettings>("/root/AudioSettings")?.Mono ?? false;
        set { if (GetNodeOrNull<AudioSettings>("/root/AudioSettings") is { } audio) audio.Mono = value; }
    }
    public bool IsActionPressed(string action) => InputMap.HasAction(action) && Input.IsActionPressed(action);
    public bool IsActionJustPressed(string action) => InputMap.HasAction(action) && Input.IsActionJustPressed(action);
    public float GetAxis(string negativeAction, string positiveAction) => Input.GetAxis(negativeAction, positiveAction);
    public System.Numerics.Vector2 ViewportSize
    {
        get { var s = GetViewportRect().Size; return new System.Numerics.Vector2(s.X, s.Y); }
    }
    public void SetJoyVibration(float weak, float strong, float seconds)
    {
        foreach (int device in Input.GetConnectedJoypads()) Input.StartJoyVibration(device, weak, strong, seconds);
    }
    public event Action? VideoFinished;

    public string[] CommandLineArgs => OS.GetCmdlineUserArgs();
    public bool IsHeadless => DisplayServer.GetName() == "headless";
    public void Log(string message) => GD.Print(message);
    public void LogError(string message) => GD.PushError(message);
    public void Quit(int exitCode = 0) => GetTree().Quit(exitCode);

    public void ShowFatalDialog(string title, string message, string okLabel, Action onClosed)
    {
        if (IsHeadless) return;
        if (_fatalDialog == null || !GodotObject.IsInstanceValid(_fatalDialog))
        {
            _fatalDialog = new AcceptDialog { Title = title };
            AddChild(_fatalDialog);
        }
        _fatalDialog.Title = title;
        _fatalDialog.GetOkButton().Text = okLabel;
        _fatalDialog.DialogText = message;
        void Handle()
        {
            _fatalDialog.Confirmed -= Handle;
            _fatalDialog.Canceled -= Handle;
            onClosed();
        }
        _fatalDialog.Confirmed += Handle;
        _fatalDialog.Canceled += Handle;
        _fatalDialog.PopupCentered(new Vector2I(720, 180));
    }

    public IPs1ScreenHost CreatePs1ScreenHost(string name, int layer) => CreatePs1Screen(name, layer);

    public RasterImage? CaptureViewport()
    {
        if (IsHeadless) return null;
        var tex = GetViewport()?.GetTexture();
        using var img = tex?.GetImage();
        if (img == null || img.IsEmpty()) return null;
        // An HDR viewport holds linear colour in floats: encode it as the screen shows it before taking it to bytes (Godot's
        // own LinearToSrgb takes only 8-bit images, whose rounding would band the dark end).
        if (img.GetFormat() is Image.Format.Rgbah or Image.Format.Rgbaf or Image.Format.Rgbh or Image.Format.Rgbf)
        {
            img.Convert(Image.Format.Rgbaf);
            var floats = img.GetData();
            var bytes = new byte[floats.Length / 4];
            for (int at = 0; at < bytes.Length; at++)
            {
                float value = Math.Clamp(BitConverter.ToSingle(floats, at * 4), 0f, 1f);
                if (at % 4 != 3) value = value <= 0.0031308f ? value * 12.92f : 1.055f * MathF.Pow(value, 1f / 2.4f) - 0.055f;
                bytes[at] = (byte)MathF.Round(value * 255f);
            }
            return new RasterImage(img.GetWidth(), img.GetHeight(), RasterFormat.Rgba8, bytes);
        }
        if (img.GetFormat() != Image.Format.Rgba8) img.Convert(Image.Format.Rgba8);
        return new RasterImage(img.GetWidth(), img.GetHeight(), RasterFormat.Rgba8, img.GetData());
    }

    public void SetViewportClip(int x, int y, int width, int height)
    {
        if (_clipLayer == null)
        {
            _clipLayer = new CanvasLayer { Name = "ViewportClip", Layer = 90 };
            _clipTop = new ColorRect { Color = Colors.Black, MouseFilter = MouseFilterEnum.Ignore };
            _clipBottom = new ColorRect { Color = Colors.Black, MouseFilter = MouseFilterEnum.Ignore };
            _clipLeft = new ColorRect { Color = Colors.Black, MouseFilter = MouseFilterEnum.Ignore };
            _clipRight = new ColorRect { Color = Colors.Black, MouseFilter = MouseFilterEnum.Ignore };
            _clipLayer.AddChild(_clipTop);
            _clipLayer.AddChild(_clipBottom);
            _clipLayer.AddChild(_clipLeft);
            _clipLayer.AddChild(_clipRight);
            AddChild(_clipLayer);
        }
        var sz = GetViewportRect().Size;
        float sx = sz.X / _app.Descriptor.VirtualWidth;
        float sy = sz.Y / _app.Descriptor.VirtualHeight;
        float left = x * sx, top = y * sy, right = (x + width) * sx, bottom = (y + height) * sy;
        _clipLayer.Visible = true;
        _clipTop!.Position = Vector2.Zero; _clipTop.Size = new Vector2(sz.X, MathF.Max(0, top));
        _clipBottom!.Position = new Vector2(0, bottom); _clipBottom.Size = new Vector2(sz.X, MathF.Max(0, sz.Y - bottom));
        _clipLeft!.Position = new Vector2(0, top); _clipLeft.Size = new Vector2(MathF.Max(0, left), MathF.Max(0, bottom - top));
        _clipRight!.Position = new Vector2(right, top); _clipRight.Size = new Vector2(MathF.Max(0, sz.X - right), MathF.Max(0, bottom - top));
    }

    public void ClearViewportClip()
    {
        if (_clipLayer != null) _clipLayer.Visible = false;
    }

    public override void _Ready()
    {
        _app = CreateApp();
        var desc = _app.Descriptor;
        string root = $"user://{desc.DefaultInstallSubdir}";
        foreach (string argument in OS.GetCmdlineUserArgs())
        {
            if (argument.StartsWith("--install-root=", StringComparison.Ordinal)) root = argument["--install-root=".Length..];
            else if (argument.StartsWith("--disc-root=", StringComparison.Ordinal)) root = argument["--disc-root=".Length..];
            else if (argument.StartsWith("--disc=", StringComparison.Ordinal)) _cliDiscPath = argument["--disc=".Length..];
        }
        _installRoot = ProjectSettings.GlobalizePath(root);

        if (Array.IndexOf(OS.GetCmdlineUserArgs(), "--verify-package") >= 0)
        {
            RunPackageVerification(desc);
            return;
        }

        foreach (string argument in OS.GetCmdlineUserArgs())
        {
            if (!argument.StartsWith("--install-disc=", StringComparison.Ordinal)) continue;
            string error;
            try
            {
                error = _app.InstallFromDisc(_installRoot, argument["--install-disc=".Length..], GodotInstallHost.Instance, message => GD.Print(message));
            }
            catch (Exception failure)
            {
                GD.PrintErr("INSTALL_FAILED: " + failure);
                GetTree().Quit(1);
                return;
            }
            if (error.Length != 0) GD.PrintErr("INSTALL_REJECTED: " + error);
            else GD.Print("INSTALL_OK: " + _installRoot);
            GetTree().Quit(error.Length == 0 ? 0 : 1);
            return;
        }

        if (_app.IsInstalled(_installRoot, _cliDiscPath, out string failureReason))
        {
            BootGame();
        }
        else
        {
            BuildInstaller(desc, failureReason);
        }
    }

    public override void _Process(double delta)
    {
        if (_installWorker != null && _installWorker.IsCompleted)
        {
            string error = _installWorker.Result;
            _installWorker = null;
            if (error.Length != 0)
            {
                if (_installerMessage != null) _installerMessage.Text = "Installation was not completed.\n\n" + error;
                if (_installerStart != null) _installerStart.Disabled = false;
                foreach (var btn in _installerChooses) btn.Disabled = false;
                return;
            }
            if (!_app.IsInstalled(_installRoot, _cliDiscPath, out string reason))
            {
                if (_installerMessage != null) _installerMessage.Text = reason;
                if (_installerStart != null) _installerStart.Disabled = false;
                foreach (var btn in _installerChooses) btn.Disabled = false;
                return;
            }
            if (_installerRoot != null && GodotObject.IsInstanceValid(_installerRoot))
            {
                RemoveChild(_installerRoot);
                _installerRoot.QueueFree();
                _installerRoot = null;
            }
            BootGame();
            return;
        }
        if (_started) _app.Process(delta);
    }

    public override void _PhysicsProcess(double delta)
    {
        if (_started) _app.PhysicsProcess(delta);
    }

    public override void _UnhandledInput(InputEvent input)
    {
        if (!_started || !input.IsPressed() || input.IsEcho()) return;
        foreach (string action in _app.Descriptor.ControlActions)
        {
            if (input.IsActionPressed(action))
            {
                if (_app.HandleInputAction(action))
                {
                    GetViewport().SetInputAsHandled();
                    return;
                }
            }
        }
        int key = RawKeyOf(input);
        if (key != 0 && _app.HandleRawKey(key))
            GetViewport().SetInputAsHandled();
    }

    public override void _ExitTree()
    {
        if (_started) _app.Dispose();
        StopPs1XaAudio();
        _currentVideo?.Dispose();
        _currentVideo = null;
        if (_moviePicture != null) _moviePicture.Texture = null;
        _movieTexture?.Dispose();
        _movieTexture = null;
        _movieImage?.Dispose();
        _movieImage = null;
        foreach (var tex in _textures2D.Values) tex.Dispose();
        _textures2D.Clear();
        _assetBackend?.Dispose();
        _assetBackend = null;
    }

    public IScreenOverlay CreateScreenOverlay(string name, int layer, OverlayBlend blend = OverlayBlend.Normal)
    {
        var canvas = new CanvasLayer { Name = name + "Layer", Layer = layer };
        var overlay = new GodotScreenOverlay { Name = name };
        if (blend != OverlayBlend.Normal)
            overlay.Material = new CanvasItemMaterial
            {
                BlendMode = blend == OverlayBlend.Add ? CanvasItemMaterial.BlendModeEnum.Add : CanvasItemMaterial.BlendModeEnum.Sub,
            };
        overlay.SetAnchorsPreset(LayoutPreset.FullRect);
        canvas.AddChild(overlay);
        AddChild(canvas);
        return overlay;
    }

    public IModelPreviewStage CreateModelPreviewStage(string name, int layer, int width, int height, float fovDegrees, float near, float far, IScreenOverlay targetOverlay, string atlasId)
    {
        var canvas = new CanvasLayer { Name = $"{name}Layer", Layer = layer };
        var stage = new GodotModelPreviewStage(width, height, fovDegrees, near, far) { Name = name };
        canvas.AddChild(stage);
        AddChild(canvas);
        if (targetOverlay is GodotScreenOverlay godotOverlay)
            godotOverlay.RegisterTexture(atlasId, stage.EnsureTexture());
        return stage;
    }

    public IPs1ScreenHost CreatePs1Screen(string name, int layer)
    {
        var canvas = new CanvasLayer { Name = name + "Layer", Layer = layer };
        var screen = new GodotPs1Screen { Name = name };
        screen.SetAnchorsPreset(LayoutPreset.FullRect);
        canvas.AddChild(screen);
        AddChild(canvas);
        return screen;
    }

    public IPs1AudioSandbox CreatePs1AudioSandbox() => new GodotPs1AudioSandbox();

    public IPcmAudioOutput CreatePcmAudioOutput(int sampleRate, float bufferSeconds = 0.08f) =>
        new PcmStreamOutput(this, sampleRate, bufferSeconds);

    public IUIOverlay CreateUIOverlay(string name, int layer)
    {
        var overlay = new GodotUIOverlay { Name = name, Layer = layer };
        AddChild(overlay);
        return overlay;
    }

    public void OpenSettings() => OpenSettings(null);

    public void OpenSettings(IReadOnlyList<PortableToggleOption>? toggles)
    {
        _graphicsSettings?.Refresh();
        _settings.PopupCentered();
        if (_settingsTabs != null) _settingsTabs.CurrentTab = 0;
        var focus = _settings.GetNodeOrNull<Control>("Tabs/General/Options/Graphics/Fullscreen");
        focus?.GrabFocus();
    }

    public void SetNoticeText(string text) => _notice.Text = text;
    public void SetPauseVisible(bool visible) => _pause.Visible = visible;

    public void SetPauseImage(RasterImage image)
    {
        _pause.Texture = ToImageTexture(image);
    }

    public void SetStageLayout(bool showVideo, bool show2DScreen, bool showNotice, bool showFrame, bool showField, bool showScenePicture)
    {
        _video.Visible = showVideo;
        _screen2D.Visible = show2DScreen;
        _notice.Visible = showNotice;
        _frame.Visible = showFrame;
        _black.Visible = showFrame;
        if (_activeFieldNode != null && GodotObject.IsInstanceValid(_activeFieldNode))
            _activeFieldNode.Visible = showField;
        _scenePicture.Visible = showScenePicture;
        _viewport.RenderTargetUpdateMode = showScenePicture ? SubViewport.UpdateMode.Always : SubViewport.UpdateMode.Disabled;
    }

    public void PlayVideoFile(string filePath)
    {
        StopVideo();
        _currentVideo = new VideoStreamTheora { File = filePath };
        _video.Stream = _currentVideo;
        _video.Play();
    }

    public void PlayPs1StrVideo(string rawSectorPath)
    {
        StopVideo();
        var stream = (VideoStream)ClassDB.Instantiate("VideoStreamSTR");
        stream.Set("file", rawSectorPath);
        _currentVideo = stream;
        _video.Stream = _currentVideo;
        _video.Play();
    }

    public void StopVideo()
    {
        _video.Stop();
        _video.Stream = null;
        _video.Paused = false;
        _currentVideo?.Dispose();
        _currentVideo = null;
    }

    public void PlayPs1XaAudio(string rawSectorPath, int interleave)
    {
        StopPs1XaAudio();
        var stream = (AudioStream)ClassDB.Instantiate("AudioStreamXA");
        stream.Set("file", rawSectorPath);
        stream.Set("interleave", interleave);
        _xaPlayer ??= new AudioStreamPlayer { Name = "Ps1XaAudio" };
        if (_xaPlayer.GetParent() == null) AddChild(_xaPlayer);
        _xaPlayer.Stream = stream;
        _xaPlayer.Play();
    }

    public void StopPs1XaAudio()
    {
        if (_xaPlayer == null || !GodotObject.IsInstanceValid(_xaPlayer)) return;
        _xaPlayer.Stop();
        _xaPlayer.Stream = null;
    }

    public void ShowMovieFrame(MoviePicture frame)
    {
        _moviePicture.Visible = true;
        if (_movieTexture == null || _movieTexture.GetWidth() != frame.Width || _movieTexture.GetHeight() != frame.Height)
        {
            _movieImage = Image.CreateEmpty(frame.Width, frame.Height, false, Image.Format.Rgb8);
            _movieTexture = ImageTexture.CreateFromImage(_movieImage);
            _moviePicture.Texture = _movieTexture;
        }
        _movieImage!.SetData(frame.Width, frame.Height, false, Image.Format.Rgb8, frame.Rgb);
        _movieTexture.Update(_movieImage);
    }

    public void ClearMoviePicture() => _moviePicture.Visible = false;

    public void Set2DFrame(IReadOnlyList<Sprite2DCommand> commands, float fadeAlpha)
    {
        _commandsNormal.Clear();
        _commandsAdditive.Clear();
        for (int i = 0; i < commands.Count; i++)
        {
            var cmd = commands[i];
            if (cmd.Image != null && !_textures2D.ContainsKey(cmd.TextureId))
                _textures2D[cmd.TextureId] = ToImageTexture(cmd.Image);
            if (cmd.Additive) _commandsAdditive.Add(cmd);
            else _commandsNormal.Add(cmd);
        }
        _fade2D = fadeAlpha;
        _layer2DNormal.QueueRedraw();
        _layer2DAdditive.QueueRedraw();
        _layer2DFade.QueueRedraw();
    }

    public PortableStageMount CreateStageMount(string name, bool inSubViewport) =>
        CreateStageMount(name, inSubViewport, replaceExisting: true);

    public PortableStageMount CreateStageMount(string name, bool inSubViewport, bool replaceExisting)
    {
        Node parent = inSubViewport ? _viewport : this;
        if (replaceExisting)
        {
            if (inSubViewport)
            {
                if (_activeSceneNode != null && GodotObject.IsInstanceValid(_activeSceneNode))
                {
                    parent.RemoveChild(_activeSceneNode);
                    _activeSceneNode.QueueFree();
                }
            }
            else
            {
                if (_activeFieldNode != null && GodotObject.IsInstanceValid(_activeFieldNode))
                {
                    parent.RemoveChild(_activeFieldNode);
                    _activeFieldNode.QueueFree();
                }
            }
        }

        var container = new Node3D { Name = name };
        var fieldScene = new FieldScene { Name = name + "Field" };
        var portable = new GodotPortableFieldPresentation(fieldScene);
        container.AddChild(fieldScene);

        var effectsLayer = new CanvasLayer { Layer = 5, Name = name + "Effects" };
        effectsLayer.AddChild(new BackBufferCopy { CopyMode = BackBufferCopy.CopyModeEnum.Viewport });
        var effectsOverlay = new GodotScreenOverlay { Name = "Defocus" };
        effectsLayer.AddChild(effectsOverlay);
        container.AddChild(effectsLayer);

        parent.AddChild(container);
        if (replaceExisting)
        {
            if (inSubViewport) _activeSceneNode = container;
            else _activeFieldNode = container;
        }

        return new PortableStageMount(
            portable,
            effectsOverlay,
            visible =>
            {
                if (!GodotObject.IsInstanceValid(container)) return;
                container.Visible = visible;
                if (visible)
                {
                    if (container.GetParent() == null && GodotObject.IsInstanceValid(parent))
                        parent.AddChild(container);
                    if (fieldScene.Camera != null && GodotObject.IsInstanceValid(fieldScene.Camera))
                        fieldScene.Camera.Current = true;
                }
                else
                {
                    container.GetParent()?.RemoveChild(container);
                }
            },
            () =>
            {
                if (GodotObject.IsInstanceValid(container))
                {
                    container.GetParent()?.RemoveChild(container);
                    container.QueueFree();
                }
                if (_activeSceneNode == container) _activeSceneNode = null;
                if (_activeFieldNode == container) _activeFieldNode = null;
            });
    }

    public RasterImage DecodePng(byte[] pngBytes) => PixelArtScaler.DecodePng(pngBytes);

    public void ChangeScene(string scenePath, RasterImage? loadingImage = null, bool showLoading = false)
    {
        var scenes = GetNodeOrNull<SceneManager>("/root/SceneManager");
        if (scenes != null)
        {
            if (loadingImage != null)
                scenes.SetLoadingImage(ToImageTexture(loadingImage), new Vector2(_app.Descriptor.VirtualWidth, _app.Descriptor.VirtualHeight));
            _ = scenes.ChangeScene(scenePath, showLoading: showLoading);
        }
        else
        {
            GetTree().ChangeSceneToFile(scenePath);
        }
    }

    private void BootGame()
    {
        var desc = _app.Descriptor;
        SetAnchorsPreset(LayoutPreset.FullRect);
        _black = new ColorRect { Color = Colors.Black, AnchorRight = 1, AnchorBottom = 1, MouseFilter = MouseFilterEnum.Ignore };
        AddChild(_black);

        var frame = new AspectRatioContainer { Ratio = 4f / 3f, StretchMode = AspectRatioContainer.StretchModeEnum.Fit, AnchorRight = 1, AnchorBottom = 1 };
        _frame = frame;
        AddChild(frame);

        _video = new VideoStreamPlayer { Expand = true, Visible = false };
        _video.Finished += () => VideoFinished?.Invoke();
        frame.AddChild(_video);

        _viewport = new SubViewport
        {
            // The frame shows the picture at 4:3. A picture of the virtual frame's own shape (the PS2's 512 by 448) is
            // stretched there, and a Godot camera keeps square pixels, so its 3D comes out wider than the console drew it.
            Size = new Vector2I(desc.VirtualWidth, desc.StageSquarePixels ? (int)MathF.Round(desc.VirtualWidth / frame.Ratio) : desc.VirtualHeight),
            OwnWorld3D = true,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled,
        };
        AddChild(_viewport);

        _scenePicture = new TextureRect { Texture = _viewport.GetTexture(), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale, Visible = false, MouseFilter = MouseFilterEnum.Ignore };
        frame.AddChild(_scenePicture);

        _moviePicture = new TextureRect { ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale, Visible = false, MouseFilter = MouseFilterEnum.Ignore };
        frame.AddChild(_moviePicture);

        _subtitleOverlay = new GodotScreenOverlay { Name = "Subtitle", MouseFilter = MouseFilterEnum.Ignore };
        frame.AddChild(_subtitleOverlay);

        _screen2D = new Control { Visible = false, ClipContents = true, MouseFilter = MouseFilterEnum.Ignore };
        frame.AddChild(_screen2D);

        _layer2DNormal = new Control { AnchorRight = 1, AnchorBottom = 1, MouseFilter = MouseFilterEnum.Ignore };
        _layer2DNormal.Draw += () => DrawCommands(_layer2DNormal, _commandsNormal);
        _screen2D.AddChild(_layer2DNormal);

        _layer2DAdditive = new Control { AnchorRight = 1, AnchorBottom = 1, Material = new CanvasItemMaterial { BlendMode = CanvasItemMaterial.BlendModeEnum.Add }, MouseFilter = MouseFilterEnum.Ignore };
        _layer2DAdditive.Draw += () => DrawCommands(_layer2DAdditive, _commandsAdditive);
        _screen2D.AddChild(_layer2DAdditive);

        _layer2DFade = new Control { AnchorRight = 1, AnchorBottom = 1, MouseFilter = MouseFilterEnum.Ignore };
        _layer2DFade.Draw += () =>
        {
            if (_fade2D > 0.0001f)
                _layer2DFade.DrawRect(new Rect2(Vector2.Zero, _layer2DFade.Size), new Color(0f, 0f, 0f, _fade2D));
        };
        _screen2D.AddChild(_layer2DFade);

        _pause = new TextureRect { ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale, Visible = false, MouseFilter = MouseFilterEnum.Ignore };
        frame.AddChild(_pause);

        _notice = new Label { Visible = false, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, AnchorRight = 1, AnchorBottom = 1 };
        AddChild(_notice);

        BuildSettingsDialog(desc);

        _audio = new GodotAudioHost { Name = "AudioHost" };
        AddChild(_audio);

        _started = true;
        _app.Start(this, _installRoot, _cliDiscPath);
    }

    private void DrawCommands(Control canvas, List<Sprite2DCommand> commands)
    {
        var desc = _app.Descriptor;
        var scale = new Vector2(canvas.Size.X / desc.VirtualWidth, canvas.Size.Y / desc.VirtualHeight);
        for (int i = 0; i < commands.Count; i++)
        {
            var cmd = commands[i];
            if (!_textures2D.TryGetValue(cmd.TextureId, out var tex)) continue;
            var dst = new Rect2(cmd.DstPos.X * scale.X, cmd.DstPos.Y * scale.Y, cmd.DstSize.X * scale.X, cmd.DstSize.Y * scale.Y);
            var tint = new Color(1f, 1f, 1f, cmd.Alpha);
            if (cmd.SrcPos is { } sp && cmd.SrcSize is { } ss)
                canvas.DrawTextureRectRegion(tex, dst, new Rect2(sp.X, sp.Y, ss.X, ss.Y), tint);
            else
                canvas.DrawTextureRect(tex, dst, false, tint);
        }
    }

    private void BuildSettingsDialog(GameAppDescriptor desc)
    {
        _displaySettings = GetNodeOrNull<DisplaySettings>("/root/DisplaySettings");
        _settings = new AcceptDialog { Name = "Settings", Title = "Settings", OkButtonText = "Close", Exclusive = true };
        AddChild(_settings);

        _settingsTabs = new TabContainer { Name = "Tabs", CustomMinimumSize = new Vector2(780, 560) };
        _settings.AddChild(_settingsTabs);

        var scroll = new ScrollContainer { Name = "General", HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        _settingsTabs.AddChild(scroll);
        var options = new VBoxContainer { Name = "Options", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        options.AddThemeConstantOverride("separation", 10);
        scroll.AddChild(options);
        options.AddChild(new Label { Text = "Display and graphics" });
        _graphicsSettings = GD.Load<PackedScene>("res://addons/wol_engine/runtime/display/graphics_settings.tscn").Instantiate<GraphicsSettings>();
        _graphicsSettings.Name = "Graphics";
        _graphicsSettings.OriginalFrameRate = desc.SettingsOriginalFrameRate;
        options.AddChild(_graphicsSettings);
        var audio = GetNodeOrNull<AudioSettings>("/root/AudioSettings");
        var volRow = new HBoxContainer { Name = "VolumeRow" };
        volRow.AddChild(new Label { Text = "Master volume" });
        VolumeSlider = new HSlider { Name = "Volume", MinValue = 0, MaxValue = 100, Step = 1, Value = (audio?.Volume ?? 1f) * 100, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        VolumeSlider.ValueChanged += value => { if (audio != null) audio.Volume = (float)(value / 100.0); };
        volRow.AddChild(VolumeSlider);
        options.AddChild(volRow);
        if (desc.SettingsFooterNote.Length > 0)
            options.AddChild(new Label { Text = desc.SettingsFooterNote, AutowrapMode = TextServer.AutowrapMode.WordSmart });

        var controlsScroll = new ScrollContainer { Name = "Controls", HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        _settingsTabs.AddChild(controlsScroll);
        controlsScroll.AddChild(new ControlsSettings
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            Name = "Controls",
            Actions = desc.ControlActions,
            Labels = desc.ControlLabels,
        });

        _settings.VisibilityChanged += () =>
        {
            if (!_settings.Visible) _displaySettings?.SavePreferences();
        };
    }

    private void BuildInstaller(GameAppDescriptor desc, string initialFailure)
    {
        SetAnchorsPreset(LayoutPreset.FullRect);
        _installerRoot = new Control { AnchorRight = 1, AnchorBottom = 1 };
        AddChild(_installerRoot);
        _installerRoot.AddChild(new ColorRect { Color = Colors.Black, AnchorRight = 1, AnchorBottom = 1 });
        var centre = new CenterContainer { AnchorRight = 1, AnchorBottom = 1 };
        _installerRoot.AddChild(centre);
        var column = new VBoxContainer { CustomMinimumSize = new Vector2(760, 0) };
        column.AddThemeConstantOverride("separation", 16);
        centre.AddChild(column);
        column.AddChild(new Label { Text = desc.Title, HorizontalAlignment = HorizontalAlignment.Center });
        column.AddChild(new Label { Text = desc.InstallPrompt, AutowrapMode = TextServer.AutowrapMode.WordSmart });
        _installerPaths.Clear();
        _installerChooses.Clear();
        int discCount = Math.Max(1, desc.DiscCount);
        for (int i = 0; i < discCount; i++)
        {
            int idx = i;
            string label = desc.DiscLabels != null && i < desc.DiscLabels.Length
                ? desc.DiscLabels[i]
                : (discCount == 1 ? desc.FileDialogTitle : $"Disc {i + 1}");
            var row = new HBoxContainer();
            column.AddChild(row);
            var pathEdit = new LineEdit { PlaceholderText = label, SizeFlagsHorizontal = SizeFlags.ExpandFill, Editable = false };
            row.AddChild(pathEdit);
            var chooseBtn = new Button { Text = discCount == 1 ? "Choose disc…" : $"Choose {label}…" };
            row.AddChild(chooseBtn);
            _installerPaths.Add(pathEdit);
            _installerChooses.Add(chooseBtn);
            chooseBtn.Pressed += () =>
            {
                _installerPickingIndex = idx;
                _installerPicker!.Title = discCount == 1 ? desc.FileDialogTitle : $"Choose {label}";
                _installerPicker.PopupCenteredRatio(0.75f);
            };
        }
        _installerStart = new Button { Text = discCount == 1 ? "Install from disc" : "Install from discs", Disabled = true };
        column.AddChild(_installerStart);
        _installerMessage = new Label { Text = initialFailure, AutowrapMode = TextServer.AutowrapMode.WordSmart };
        column.AddChild(_installerMessage);
        _installerPicker = new FileDialog
        {
            FileMode = FileDialog.FileModeEnum.OpenFile,
            Access = FileDialog.AccessEnum.Filesystem,
            Filters = new[] { desc.FileFilter },
            Title = desc.FileDialogTitle,
            UseNativeDialog = true,
        };
        _installerRoot.AddChild(_installerPicker);
        _installerPicker.FileSelected += path =>
        {
            if (_installerPickingIndex >= 0 && _installerPickingIndex < _installerPaths.Count)
                _installerPaths[_installerPickingIndex].Text = path;
            bool allChosen = true;
            foreach (var p in _installerPaths) if (string.IsNullOrEmpty(p.Text)) { allChosen = false; break; }
            _installerStart.Disabled = !allChosen;
        };
        _installerStart.Pressed += () =>
        {
            _installerStart.Disabled = true;
            foreach (var btn in _installerChooses) btn.Disabled = true;
            _installerMessage.Text = discCount == 1 ? "Installing from your disc. This takes a minute…" : "Installing from your discs. This takes a minute…";
            var discs = new List<string>(_installerPaths.Count);
            foreach (var p in _installerPaths) discs.Add(p.Text);
            _installWorker = Task.Run(() => _app.InstallFromDiscs(_installRoot, discs, GodotInstallHost.Instance,
                message => Callable.From(() => { if (_installerMessage != null) _installerMessage.Text = message; }).CallDeferred()));
        };
        _installerChooses[0].GrabFocus();
    }

    private void RunPackageVerification(GameAppDescriptor desc)
    {
        try
        {
            if (OS.HasFeature("editor")) throw new InvalidOperationException("Verify the exported executable, not the editor.");
            string legacyData = Path.Combine(OS.GetDataDir(), OperatingSystem.IsLinux() ? "godot" : "Godot", "app_userdata", desc.LegacyAppDataName);
            if (!Path.GetFullPath(OS.GetUserDataDir()).Equals(Path.GetFullPath(legacyData),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                throw new InvalidOperationException("The renamed player must retain existing installations, saves and preferences.");
            if (desc.RequiredNativeClass.Length > 0 && !ClassDB.ClassExists(desc.RequiredNativeClass))
                throw new InvalidOperationException($"The compiled engine native runtime ({desc.RequiredNativeClass}) is missing.");
            if (desc.ExtraNativeClasses != null)
                foreach (string extraClass in desc.ExtraNativeClasses)
                    if (!ClassDB.ClassExists(extraClass))
                        throw new InvalidOperationException($"The compiled engine lacks its native {extraClass}.");
            var hostAsm = LoadGameAssembly() ?? GetType().Assembly;
            if (typeof(FieldScene).Assembly == hostAsm)
                throw new InvalidOperationException("The engine must be a separately compiled binary dependency.");
            var gameplayAsm = _app.GetType().Assembly;
            if (gameplayAsm == hostAsm)
                throw new InvalidOperationException("Gameplay must be a separately compiled engine-independent assembly.");
            foreach (var reference in gameplayAsm.GetReferencedAssemblies())
                if (reference.Name is not { } name || (!name.StartsWith("System", StringComparison.Ordinal) && name != "WolEngine.Core" && name != "WolEngine.PS1" && name != "WolEngine.PS2" && name != "WolEngine.SNES"))
                    throw new InvalidOperationException("The gameplay assembly depends on a host engine: " + reference.Name);
            foreach (var reference in typeof(RasterImage).Assembly.GetReferencedAssemblies())
                if (reference.Name is not { } name || !name.StartsWith("System", StringComparison.Ordinal))
                    throw new InvalidOperationException("The portable engine core depends on a host backend: " + reference.Name);
            foreach (var type in hostAsm.GetTypes())
                if (type.Namespace != null && type.Namespace.EndsWith(".Tests", StringComparison.Ordinal))
                    throw new InvalidOperationException("Test code was compiled into the player.");
            var directories = new Stack<string>();
            directories.Push("res://");
            while (directories.TryPop(out var directory))
            {
                using var resources = DirAccess.Open(directory) ?? throw new InvalidOperationException("Cannot audit resource directory: " + directory);
                resources.IncludeHidden = true;
                foreach (string child in resources.GetDirectories())
                    if (child is not "." and not "..") directories.Push(directory.PathJoin(child));
                foreach (string file in resources.GetFiles())
                {
                    string path = directory.PathJoin(file), extension = Path.GetExtension(file).ToLowerInvariant();
                    if (path.StartsWith("res://tests/", StringComparison.Ordinal) || path.Contains("/.dependencies/", StringComparison.Ordinal)
                        || path.Contains("/.work/", StringComparison.Ordinal) || path.Contains("/disc/", StringComparison.Ordinal)
                        || path.Contains("/cache/", StringComparison.Ordinal) || path.Contains("/captures/", StringComparison.Ordinal)
                        || path.Contains("/screenshots/", StringComparison.Ordinal)
                        || extension is ".cpp" or ".hpp" or ".h" or ".pdb" or ".cue" or ".iso" or ".pss" or ".xenosaga")
                        throw new InvalidOperationException("Development/disc content in player: " + path);
                    if (extension == ".cs" && !string.IsNullOrWhiteSpace(Godot.FileAccess.GetFileAsString(path)))
                        throw new InvalidOperationException("C# source in player: " + path);
                    if (desc.DisallowedExtensions != null && desc.DisallowedExtensions.Contains(extension) && path != "res://.godot/uid_cache.bin")
                        throw new InvalidOperationException("Retail disc file format in player: " + path);
                    if (desc.DisallowedDigests != null)
                    {
                        byte[] bytes = Godot.FileAccess.GetFileAsBytes(path);
                        bool rawSector = bytes.Length >= 12 && bytes[0] == 0 && bytes[11] == 0;
                        for (int i = 1; i <= 10 && rawSector; i++) rawSector = bytes[i] == 0xFF;
                        if (rawSector || bytes.AsSpan().StartsWith("PS-X EXE"u8)
                            || (bytes.Length >= 32 && desc.DisallowedDigests.Contains(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)))))
                            throw new InvalidOperationException("Retail disc content/signature in player: " + path);
                    }
                }
            }
            const string branding = "res://addons/wol_engine/runtime/branding/";
            if (ProjectSettings.GetSetting("application/config/icon").AsString() != branding + "wol_icon.png"
                || ProjectSettings.GetSetting("application/boot_splash/image").AsString() != branding + "wol_splash.png"
                || !ProjectSettings.GetSetting("application/boot_splash/show_image").AsBool())
                throw new InvalidOperationException("The player must use the shared WoL launch splash and window icon.");
            if (_app.IsInstalled(_installRoot, _cliDiscPath, out _))
                throw new InvalidOperationException("The player started without a verified disc.");
            GD.Print("PACKAGE_VERIFY_OK");
            GetTree().Quit(0);
        }
        catch (Exception failure)
        {
            GD.PrintErr("PACKAGE_VERIFY_FAILED: " + failure);
            GetTree().Quit(1);
        }
    }

    private static ImageTexture ToImageTexture(RasterImage raster)
    {
        var image = Image.CreateFromData(raster.Width, raster.Height, false, Image.Format.Rgba8, raster.Pixels);
        return ImageTexture.CreateFromImage(image);
    }

    private static int RawKeyOf(InputEvent @event)
    {
        switch (@event)
        {
            case InputEventKey { Pressed: true, Echo: false } key:
                return key.Keycode switch
                {
                    Key.Enter or Key.KpEnter or Key.Space or Key.X => KeyConfirm,
                    Key.Escape or Key.Backspace => KeyCancel,
                    Key.C or Key.F => KeyShoot,
                    Key.Up => KeyUp,
                    Key.Down => KeyDown,
                    Key.Left => KeyLeft,
                    Key.Right => KeyRight,
                    _ => 0,
                };
            case InputEventJoypadButton { Pressed: true } button:
                return button.ButtonIndex switch
                {
                    JoyButton.A => KeyConfirm,
                    JoyButton.B => KeyCancel,
                    JoyButton.X => KeyShoot,
                    JoyButton.DpadUp => KeyUp,
                    JoyButton.DpadDown => KeyDown,
                    JoyButton.DpadLeft => KeyLeft,
                    JoyButton.DpadRight => KeyRight,
                    _ => 0,
                };
            default:
                return 0;
        }
    }
}
