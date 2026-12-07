using System;
using Godot;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Wol.Engine;

/// <summary>A scene may prepare its initial presentation beneath the loading overlay.</summary>
public interface IScenePresentation
{
    Task PrepareForPresentation();
}

/// <summary>Owns scene transitions and the lifetime of rendered resources.</summary>
public partial class SceneManager : Node
{
    [Signal] public delegate void TransitionFinishedEventHandler();
    public const double FadeTime = 0.4;
    public enum SceneChangeMode { Replace, Suspend, Resume, ReplaceActive }
    private ColorRect _rect = null!;
    private Label _loading = null!;
    private readonly List<(string Path, double Fade, SceneChangeMode Mode, bool Loading)> _queuedScenes = new();
    private readonly List<Node> _suspendedScenes = new();
    private bool _isTransitioning;
    private bool _isClosing;
    private int _retirements;
    public bool IsTransitioning => _isTransitioning;

    public async Task RetireRenderedNode(Node node, bool exiting = false)
    {
        RestorePresentationPoses();
        _retiredPresentationPoses.Clear();
        foreach (var pair in _presentationPoses) if (!IsInstanceValid(pair.Value.View) || pair.Value.View == node || node.IsAncestorOf(pair.Value.View)) _retiredPresentationPoses.Add(pair.Key);
        foreach (ulong id in _retiredPresentationPoses) _presentationPoses.Remove(id);
        using var resources = new Godot.Collections.Array();
        var instances = new List<Node> { node };
        instances.AddRange(node.FindChildren("*", "GeometryInstance3D", true, false));
        foreach (var instance in instances)
        {
            switch (instance)
            {
                case MeshInstance3D mesh:
                    using (var resource = mesh.Get("mesh"))
                    {
                        if (resource.Equals(default(Variant))) break;
                        resources.Add(resource);
                    }
                    for (int surface = 0; surface < mesh.GetSurfaceOverrideMaterialCount(); surface++)
                    {
                        using var material = mesh.Call("get_active_material", surface);
                        resources.Add(material);
                    }
                    break;
                case MultiMeshInstance3D multi when multi.Multimesh != null:
                    using (var resource = multi.Get("multimesh")) resources.Add(resource);
                    using (var mesh = multi.Multimesh.Get("mesh")) resources.Add(mesh);
                    using (var material = multi.Get("material_override")) resources.Add(material);
                    break;
                case GpuParticles3D particles:
                    using (var material = particles.Get("process_material")) resources.Add(material);
                    for (int pass = 0; pass < particles.DrawPasses; pass++)
                    {
                        using var mesh = particles.Get($"draw_pass_{pass + 1}");
                        resources.Add(mesh);
                    }
                    break;
            }
        }
        var attachments = new List<Node> { node };
        attachments.AddRange(node.FindChildren("*", "BoneAttachment3D", true, false));
        foreach (var candidate in attachments)
        {
            if (candidate is not BoneAttachment3D attachment || attachment.OverridePose)
                continue;
            // Disconnect the registered Callable before releasing follow-only bindings.
            // Overriding attachments must remain untouched: disabling them resets bones.
            foreach (var connection in attachment.GetIncomingConnections())
            {
                var signal = connection["signal"].AsSignal();
                if (signal.Owner is Skeleton3D && signal.Name == Skeleton3D.SignalName.SkeletonUpdated)
                    // Native custom Callables are not necessarily managed delegates.
                    // Preserve their native Variant when disconnecting the binding.
                    signal.Owner.Call("disconnect", signal.Name, connection["callable"]);
            }
            attachment.ExternalSkeleton = new NodePath();
            attachment.UseExternalSkeleton = attachment.GetParent() is Skeleton3D;
        }
        if (!exiting)
        {
            bool wasRendered = node.IsInsideTree();
            node.GetParent()?.RemoveChild(node);
            if (wasRendered) node.QueueFree();
            else node.Free();
        }
        if (resources.Count == 0 || Godot.Engine.GetMainLoop() is not SceneTree tree)
            return;
        _retirements++;
        // Native Variant leases release at the fence independently of managed wrapper collection.
        // Never Dispose shared Resource wrappers: other managed consumers may still use them.
        await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        while (IsInstanceValid(node))
            await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        if (DisplayServer.GetName() != "headless")
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        System.GC.KeepAlive(resources);
        resources.Clear();
        _retirements--;
    }

    public override async void _Notification(int what)
    {
        if (what != NotificationWMCloseRequest || _isClosing) return;
        _isClosing = true;
        var tree = GetTree();
        tree.Paused = true;
        await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        while (_isTransitioning)
            await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        var retiring = new List<Node>(_suspendedScenes);
        if (tree.CurrentScene != null) retiring.Insert(0, tree.CurrentScene);
        foreach (var scene in retiring) await RetireRenderedNode(scene);
        _suspendedScenes.Clear();
        // A scene whose own background work still uses the engine may cancel its deletion (CancelFree in predelete)
        // and free itself once that work is done: the engine is not torn down while any retired scene is alive.
        while (_retirements > 0 || retiring.Exists(IsInstanceValid))
            await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        tree.Quit();
    }

    public override void _Ready()
    {
        ProcessPriority = int.MaxValue;
        GetTree().PhysicsFrame += RestorePresentationPoses; GetTree().ProcessFrame += RestorePresentationPoses;
        var display = GetNodeOrNull<Display.DisplaySettings>("/root/DisplaySettings"); if (display != null) PresentationInterpolation = display.InterpolateFrames;
        GetTree().AutoAcceptQuit = false;
        var layer = new CanvasLayer { Layer = 128 };
        AddChild(layer);
        _rect = new ColorRect { Color = Colors.Black, MouseFilter = Control.MouseFilterEnum.Ignore };
        _rect.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _rect.Modulate = new Color(1, 1, 1, 0);
        layer.AddChild(_rect);
        _loading = new Label { Text = "Loading…", HorizontalAlignment = HorizontalAlignment.Center, MouseFilter = Control.MouseFilterEnum.Ignore, Visible = false };
        _loading.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.Center);
        _loading.OffsetLeft = -120; _loading.OffsetRight = 120; _loading.OffsetTop = -18; _loading.OffsetBottom = 18;
        _loading.AddThemeFontSizeOverride("font_size", 20);
        layer.AddChild(_loading);
        using var pulse = CreateTween().SetPauseMode(Tween.TweenPauseMode.Process).SetLoops();
        using var dim = pulse.TweenProperty(_loading, "modulate:a", .5, .5);
        using var brighten = pulse.TweenProperty(_loading, "modulate:a", 1.0, .5);
    }

    private TextureRect? _loadingImage;
    private Vector2 _loadingReference;
    private float _loadingAspect = 1;

    /// <summary>
    /// Shows <paramref name="image"/> while a scene loads instead of the default label: at its own size on a
    /// <paramref name="reference"/> screen (a console's 320 by 240, say), centred and scaled with the window, unpulsed;
    /// a screen pixel shown <paramref name="pixelAspect"/> as wide as it is high.
    /// </summary>
    public void SetLoadingImage(Texture2D image, Vector2 reference, float pixelAspect = 1)
    {
        bool placed = _loadingImage != null;
        _loadingImage?.QueueFree();
        _loadingReference = reference;
        _loadingAspect = pixelAspect;
        _loadingImage = new TextureRect { Texture = image, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale, TextureFilter = CanvasItem.TextureFilterEnum.Nearest, MouseFilter = Control.MouseFilterEnum.Ignore, Visible = false };
        _loading.GetParent().AddChild(_loadingImage);
        PlaceLoadingImage();
        if (!placed) GetViewport().SizeChanged += PlaceLoadingImage;
    }

    private void PlaceLoadingImage()
    {
        if (_loadingImage?.Texture is not { } image || _loadingReference.X <= 0 || _loadingReference.Y <= 0) return;
        var window = GetViewport().GetVisibleRect().Size;
        float scale = Math.Min(window.X / (_loadingReference.X * _loadingAspect), window.Y / _loadingReference.Y);
        _loadingImage.Size = image.GetSize() * new Vector2(scale * _loadingAspect, scale);
        _loadingImage.Position = (window - _loadingImage.Size) / 2;
    }

    /// <summary>Whether a loading image stands in for the default label.</summary>
    public bool HasLoadingImage => _loadingImage != null;

    private void ShowLoading(bool shown)
    {
        if (_loadingImage != null) { _loadingImage.Visible = shown; _loading.Visible = false; }
        else _loading.Visible = shown;
    }

    /// <summary>Replace the active scene, suspend it beneath a new scene, or resume the most recently suspended scene. Resume uses an empty path; replacement retires the retained stack. ReplaceActive retires only the active scene and keeps the retained stack for a later Resume.</summary>
    public async Task ChangeScene(string path, double fadeTime = FadeTime, bool showLoading = true, SceneChangeMode mode = SceneChangeMode.Replace)
    {
        if (!double.IsFinite(fadeTime) || fadeTime < 0) { GD.PushError("SceneManager: transition duration must be finite and nonnegative."); return; }
        if (_isClosing) return;
        if (_isTransitioning)
        {
            if (_queuedScenes.Count == 0 || _queuedScenes[^1] != (path, fadeTime, mode, showLoading)) _queuedScenes.Add((path, fadeTime, mode, showLoading));
            return;
        }
        _isTransitioning = true;
        var tree = GetTree();
        var viewport = GetViewport();
        bool wasPaused = tree.Paused;
        bool guiWasDisabled = viewport.GuiDisableInput;
        viewport.GuiDisableInput = true;
        tree.Paused = true;
        _rect.MouseFilter = Control.MouseFilterEnum.Stop;
        using var fadeOut = CreateTween().SetPauseMode(Tween.TweenPauseMode.Process);
        using var fadeOutTrack = fadeOut.TweenProperty(_rect, "modulate:a", 1.0, fadeTime);
        await ToSignal(fadeOut, Tween.SignalName.Finished);
        if (_isClosing) { _isTransitioning = false; return; }
        ShowLoading(showLoading);
        await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        var destination = mode == SceneChangeMode.Resume ? null : GD.Load<PackedScene>(path);
        bool valid = mode == SceneChangeMode.Resume ? _suspendedScenes.Count > 0 : destination != null && destination.CanInstantiate();
        if (mode is SceneChangeMode.Suspend or SceneChangeMode.ReplaceActive && tree.CurrentScene == null) valid = false;
        if (!valid)
            GD.PushError($"SceneManager: cannot perform {mode} transition to '{path}'");
        else if (mode == SceneChangeMode.Resume)
        {
            RestorePresentationPoses();
            var outgoing = tree.CurrentScene; tree.CurrentScene = null;
            if (outgoing != null) await RetireRenderedNode(outgoing);
            var restored = _suspendedScenes[^1]; _suspendedScenes.RemoveAt(_suspendedScenes.Count - 1);
            foreach (var pose in _presentationPoses.Values)
                if (IsInstanceValid(pose.View) && (pose.View == restored || restored.IsAncestorOf(pose.View)))
                {
                    pose.Previous = pose.Current; pose.Elapsed = pose.Duration; pose.FirstRender = false;
                    for (int index = 0; index < pose.CurrentBones.Length; index++) pose.CurrentBones[index].CopyTo(pose.PreviousBones[index], 0);
                }
            tree.Root.AddChild(restored); tree.CurrentScene = restored;
            if (restored is Node3D restored3D) restored3D.ResetPhysicsInterpolation();
            await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        }
        else
        {
            if (tree.CurrentScene != null)
            {
                if (mode == SceneChangeMode.Suspend)
                {
                    RestorePresentationPoses(); var retained = tree.CurrentScene; tree.CurrentScene = null;
                    retained.GetParent().RemoveChild(retained); _suspendedScenes.Add(retained);
                }
                else _ = RetireRenderedNode(tree.CurrentScene, true);
            }
            var error = tree.ChangeSceneToPacked(destination!);
            if (error != Error.Ok)
            {
                GD.PushError($"SceneManager: failed to change scene to '{path}' (error {(int)error})");
                if (mode == SceneChangeMode.Suspend)
                {
                    var retained = _suspendedScenes[^1]; _suspendedScenes.RemoveAt(_suspendedScenes.Count - 1);
                    tree.Root.AddChild(retained); tree.CurrentScene = retained;
                }
            }
            else
            {
                if (mode == SceneChangeMode.Replace)
                {
                    foreach (var suspended in _suspendedScenes) await RetireRenderedNode(suspended);
                    _suspendedScenes.Clear();
                }
                await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                if (tree.CurrentScene is IScenePresentation presentation) await presentation.PrepareForPresentation();
            }
        }
        ShowLoading(false);
        using var fadeIn = CreateTween().SetPauseMode(Tween.TweenPauseMode.Process);
        using var fadeInTrack = fadeIn.TweenProperty(_rect, "modulate:a", 0.0, fadeTime);
        await ToSignal(fadeIn, Tween.SignalName.Finished);
        if (_isClosing) { _isTransitioning = false; return; }
        tree.Paused = wasPaused;
        viewport.GuiDisableInput = guiWasDisabled;
        _rect.MouseFilter = Control.MouseFilterEnum.Ignore;
        _isTransitioning = false;
        EmitSignal(SignalName.TransitionFinished);
        if (_queuedScenes.Count > 0 && !_isTransitioning && !_isClosing)
        {
            var next = _queuedScenes[0]; _queuedScenes.RemoveAt(0);
            await ChangeScene(next.Path, next.Fade, next.Loading, next.Mode);
        }
    }
}
