// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.Numerics;
using Wol.Engine.Audio;
using Wol.Engine.Display;
using Wol.Engine.Imaging;
using Wol.Engine.Install;
using Wol.Engine.Media;
using Wol.Engine.Models;
using Wol.Engine.UI;
using Wol.Engine.World;

namespace Wol.Engine.Host;

/// <summary>
/// Declarative metadata describing a portable WoL game so a backend host (such as <c>GodotGameHost</c>)
/// can present its installer, settings dialog, package verification, and viewport without game-specific backend code.
/// With <paramref name="StageSquarePixels"/> a stage mounted in the host's picture is drawn with square pixels in the
/// 4:3 screen's own shape, as wide as the virtual frame, so a camera's field of view holds as the console showed it;
/// without it the picture is the virtual frame's size and is stretched to 4:3, for a game that projects for that.
/// </summary>
public sealed record GameAppDescriptor(
    string Title,
    string LegacyAppDataName,
    string DefaultInstallSubdir,
    string InstallPrompt,
    string FileFilter,
    string FileDialogTitle,
    int SettingsOriginalFrameRate,
    string SettingsFooterNote,
    string[] ControlActions,
    string[] ControlLabels,
    string RequiredNativeClass,
    int VirtualWidth = 512,
    int VirtualHeight = 448,
    int DiscCount = 1,
    string[]? DiscLabels = null,
    string[]? ExtraNativeClasses = null,
    IReadOnlySet<string>? DisallowedExtensions = null,
    IReadOnlySet<string>? DisallowedDigests = null,
    bool StageSquarePixels = false);

/// <summary>A single 2D textured quad draw command in virtual canvas coordinates.</summary>
public readonly record struct Sprite2DCommand(
    string TextureId,
    RasterImage? Image,
    Vector2 DstPos,
    Vector2 DstSize,
    Vector2? SrcPos = null,
    Vector2? SrcSize = null,
    float Alpha = 1f,
    bool Additive = false);

/// <summary>Backend-free toggle option shown inside the engine's settings dialog.</summary>
public sealed record PortableToggleOption(
    string Name,
    string Description,
    string OnLabel,
    string OnDesc,
    string OffLabel,
    string OffDesc,
    bool Value,
    Action<bool> OnChanged);

/// <summary>A mounted portable 3D stage (field or cutscene) paired with its screen-effects overlay.</summary>
public sealed class PortableStageMount : IDisposable
{
    private readonly Action? _dispose;

    public PortableStageMount(IPortableFieldPresentation field, IScreenOverlay effectsOverlay, Action<bool> setVisible, Action? dispose = null)
    {
        Field = field;
        EffectsOverlay = effectsOverlay;
        SetVisible = setVisible;
        _dispose = dispose;
    }

    public IPortableFieldPresentation Field { get; }
    public IScreenOverlay EffectsOverlay { get; }
    public Action<bool> SetVisible { get; }
    public void Dispose() => _dispose?.Invoke();
}

/// <summary>
/// Backend-free application host contract implemented by the engine's platform host (e.g. Godot).
/// Portable games implement <see cref="IGameApp"/> and interact exclusively with this interface.
/// </summary>
public interface IGameHost
{
    string InstallRoot { get; }
    string UserDataRoot { get; }
    IInstallHost InstallHost { get; }
    IAssetBackend AssetBackend { get; }
    IAudioHost Audio { get; }
    IScreenOverlay SubtitleOverlay { get; }
    IScreenOverlay CreateScreenOverlay(string name, int layer, OverlayBlend blend = OverlayBlend.Normal);
    IModelPreviewStage CreateModelPreviewStage(string name, int layer, int width, int height, float fovDegrees, float near, float far, IScreenOverlay targetOverlay, string atlasId);
    IPs1ScreenHost CreatePs1Screen(string name, int layer);
    IPs1AudioSandbox CreatePs1AudioSandbox();
    IPcmAudioOutput CreatePcmAudioOutput(int sampleRate, float bufferSeconds = 0.08f);
    IUIOverlay CreateUIOverlay(string name, int layer);

    bool SettingsOpen { get; }
    void OpenSettings();
    void OpenSettings(IReadOnlyList<PortableToggleOption>? toggles);

    void SetNoticeText(string text);
    void SetPauseVisible(bool visible);
    void SetPauseImage(RasterImage image);
    void SetStageLayout(bool showVideo, bool show2DScreen, bool showNotice, bool showFrame, bool showField, bool showScenePicture);

    void PlayVideoFile(string filePath);
    void PlayPs1StrVideo(string rawSectorPath);
    void StopVideo();
    bool VideoPlaying { get; }
    double VideoPosition { get; }
    event Action? VideoFinished;

    void PlayPs1XaAudio(string rawSectorPath, int interleave);
    void StopPs1XaAudio();
    bool Ps1XaPlaying { get; }

    bool AudioMono { get; set; }
    bool IsActionPressed(string action);
    bool IsActionJustPressed(string action);
    float GetAxis(string negativeAction, string positiveAction);
    Vector2 ViewportSize { get; }
    void SetJoyVibration(float weak, float strong, float seconds);

    void ShowMovieFrame(MoviePicture frame);
    void ClearMoviePicture();

    void Set2DFrame(IReadOnlyList<Sprite2DCommand> commands, float fadeAlpha);
    PortableStageMount CreateStageMount(string name, bool inSubViewport);
    PortableStageMount CreateStageMount(string name, bool inSubViewport, bool replaceExisting) => CreateStageMount(name, inSubViewport);
    RasterImage DecodePng(byte[] pngBytes);
    void ChangeScene(string scenePath, RasterImage? loadingImage = null, bool showLoading = false);

    string[] CommandLineArgs => Array.Empty<string>();
    bool IsHeadless => false;
    void Log(string message) { }
    void LogError(string message) { }
    void ShowFatalDialog(string title, string message, string okLabel, Action onClosed) => onClosed();
    void Quit(int exitCode = 0) { }
    IPs1ScreenHost CreatePs1ScreenHost(string name, int layer) => CreatePs1Screen(name, layer);
    RasterImage? CaptureViewport() => null;
    void SetViewportClip(int x, int y, int width, int height) { }
    void ClearViewportClip() { }
}

/// <summary>
/// Backend-free game entry point hosted by <c>GodotGameHost</c> (or any other backend implementing <see cref="IGameHost"/>).
/// </summary>
public interface IGameApp : IDisposable
{
    GameAppDescriptor Descriptor { get; }
    bool IsInstalled(string installRoot, string cliDiscPath, out string failure);
    string InstallFromDisc(string installRoot, string discPath, IInstallHost host, Action<string> progress);
    string InstallFromDiscs(string installRoot, IReadOnlyList<string> discPaths, IInstallHost host, Action<string> progress) =>
        InstallFromDisc(installRoot, discPaths.Count > 0 ? discPaths[0] : "", host, progress);
    void Start(IGameHost host, string installRoot, string cliDiscPath);
    void Process(double delta);
    void PhysicsProcess(double delta);
    bool HandleInputAction(string action);
    bool HandleRawKey(int key);
}

/// <summary>
/// Assembly-level registration identifying the portable <see cref="IGameApp"/> entry point for any
/// backend host implementing <see cref="IGameHost"/> (Godot, SDL, headless runner, etc.).
/// </summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = false)]
public sealed class WolGameAppAttribute : Attribute
{
    public WolGameAppAttribute(Type appType) => AppType = appType;
    public Type AppType { get; }
}
