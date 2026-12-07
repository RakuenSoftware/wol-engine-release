using System;
using Godot;

namespace Wol.Engine.World;

/// <summary>
/// How a screen picture is laid on: over the frame; added while its brightness is below full and over the frame at
/// full; added at a quarter; or wiped on and off row by row (its scale then the wipe's progress, 0 to 1 wiping on and
/// 1 to 2 off, each row by its own width; a brightness of 0 wipes from the left, any other from the right), whole and
/// at full brightness.
/// </summary>

/// <summary>
/// Full-screen pictures (location cards, a distant view, credits) in the field's reference screen (320 by 224, the
/// dialogue layer's): up to three layers, each a picture and a fill for its cells without one, a place about the
/// screen's centre, a scale and a brightness (1 full), easing to new values over ticks. A layer stands in front of
/// everything or behind the room (the field's background then being that canvas). While one in front covers the
/// room, the render layers of <see cref="ScreenPicturesOverMask"/> (effects, weather) are drawn over it, added.
/// </summary>
public partial class FieldScene
{
    private sealed class ScreenPictureLayer
    {
        public Texture2D? Texture;
        public Color? Fill;
        public Vector2 Position, StartPosition, EndPosition;
        public float Scale = 1, StartScale, EndScale;
        public float Brightness, StartBrightness, EndBrightness;
        public int Tick, Ticks;
        public CameraEase Ease;
        public ScreenPictureBlend Blend;
        public int[] Rows = new int[240];
        public Control Canvas = null!;
    }

    private readonly ScreenPictureLayer[] _pictures = { new(), new(), new() };
    private CanvasLayer? _picturesFront, _picturesBehind;
    private SubViewport? _overView;
    private Camera3D? _overCamera;
    private TextureRect? _overPicture;

    /// <summary>The canvas layers pictures stand on in front of everything and behind the room.</summary>
    public int ScreenPicturesFrontLayer = 9, ScreenPicturesBehindLayer = -10;
    /// <summary>Render layers drawn over a picture in front of the room (added), rather than under it.</summary>
    public uint ScreenPicturesOverMask;

    private void PrepareScreenPictures()
    {
        if (_picturesFront != null) return;
        _picturesFront = new CanvasLayer { Layer = ScreenPicturesFrontLayer, Name = "Pictures" };
        _picturesBehind = new CanvasLayer { Layer = ScreenPicturesBehindLayer, Name = "PicturesBehind" };
        AddChild(_picturesBehind); AddChild(_picturesFront);
        for (int i = 0; i < _pictures.Length; i++)
        {
            var layer = _pictures[i];
            var canvas = new Control { MouseFilter = Control.MouseFilterEnum.Ignore, TextureFilter = CanvasItem.TextureFilterEnum.Nearest, AnchorRight = 1, AnchorBottom = 1 };
            canvas.Draw += () => DrawPicture(canvas, layer);
            _picturesFront.AddChild(canvas);
            layer.Canvas = canvas;
        }
        _overView = new SubViewport { Name = "PicturesOver", TransparentBg = true, RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled };
        _overCamera = new Camera3D();
        _overView.AddChild(_overCamera);
        AddChild(_overView);
        _overPicture = new TextureRect { Texture = _overView.GetTexture(), AnchorRight = 1, AnchorBottom = 1, StretchMode = TextureRect.StretchModeEnum.Scale, MouseFilter = Control.MouseFilterEnum.Ignore, Visible = false,
            Material = new ShaderMaterial { Shader = new Shader { Code = "shader_type canvas_item;\nrender_mode blend_add;\nvoid fragment() { COLOR = vec4(texture(TEXTURE, UV).rgb, 1.0); }\n" } } };
        _picturesFront.AddChild(_overPicture);
    }

    /// <summary>Loads the pictures of each layer (with its fill); every layer starts hidden, in front.</summary>
    public void LoadScreenPictures(ReadOnlySpan<(Texture2D Texture, Color? Fill)> layers)
    {
        PrepareScreenPictures();
        for (int i = 0; i < _pictures.Length; i++)
        {
            var layer = _pictures[i];
            PlacePicture(i, false);
            layer.Texture = i < layers.Length ? layers[i].Texture : null; layer.Fill = i < layers.Length ? layers[i].Fill : null;
            layer.Position = default; layer.Scale = 1; layer.Brightness = 0; layer.Tick = layer.Ticks = 0; layer.Blend = ScreenPictureBlend.Over;
        }
        RedrawPictures();
    }

    /// <summary>Takes over another field's pictures as they stand (a picture laid over the screen outlasts a room change).</summary>
    public void CarryScreenPictures(FieldScene previous)
    {
        if (previous._picturesFront == null) return;
        PrepareScreenPictures();
        for (int i = 0; i < _pictures.Length; i++)
        {
            var from = previous._pictures[i]; var to = _pictures[i];
            (to.Texture, to.Fill, to.Position, to.StartPosition, to.EndPosition) = (from.Texture, from.Fill, from.Position, from.StartPosition, from.EndPosition);
            (to.Scale, to.StartScale, to.EndScale, to.Brightness, to.StartBrightness, to.EndBrightness) = (from.Scale, from.StartScale, from.EndScale, from.Brightness, from.StartBrightness, from.EndBrightness);
            (to.Tick, to.Ticks, to.Ease, to.Blend) = (from.Tick, from.Ticks, from.Ease, from.Blend);
            Array.Copy(from.Rows, to.Rows, to.Rows.Length);
            PlacePicture(i, from.Canvas.GetParent() == previous._picturesBehind);
        }
        RedrawPictures();
    }

    /// <summary>Clears every layer.</summary>
    public void ClearScreenPictures() => LoadScreenPictures(ReadOnlySpan<(Texture2D, Color?)>.Empty);

    /// <summary>Sets a layer at once: how it is laid on, its place, scale and brightness, in front or behind the room, and for a wipe each row's width.</summary>
    public Error SetScreenPicture(int index, ScreenPictureBlend blend, Vector2 position, float scale, float brightness, bool behind = false, ReadOnlySpan<int> rows = default)
    {
        if ((uint)index >= _pictures.Length || !position.IsFinite() || !float.IsFinite(scale) || !float.IsFinite(brightness)) return Error.InvalidParameter;
        PrepareScreenPictures();
        var layer = _pictures[index];
        PlacePicture(index, behind);
        layer.Blend = blend; layer.Position = position; layer.Scale = scale; layer.Brightness = brightness; layer.Tick = layer.Ticks = 0;
        for (int y = 0; y < layer.Rows.Length; y++) layer.Rows[y] = y < rows.Length ? rows[y] : 320;
        RedrawPictures();
        return Error.Ok;
    }

    /// <summary>Eases a layer's place, scale and brightness to new values over the ticks.</summary>
    public Error EaseScreenPicture(int index, Vector2 position, float scale, float brightness, CameraEase ease, int ticks)
    {
        if ((uint)index >= _pictures.Length || !position.IsFinite() || !float.IsFinite(scale) || !float.IsFinite(brightness)) return Error.InvalidParameter;
        PrepareScreenPictures();
        var layer = _pictures[index];
        (layer.StartPosition, layer.StartScale, layer.StartBrightness) = (layer.Position, layer.Scale, layer.Brightness);
        (layer.EndPosition, layer.EndScale, layer.EndBrightness) = (position, scale, brightness);
        layer.Ease = ease; layer.Tick = 0; layer.Ticks = ticks;
        return Error.Ok;
    }

    /// <summary>Whether no layer is still easing.</summary>
    public bool ScreenPicturesIdle
    {
        get { foreach (var layer in _pictures) if (layer.Tick < layer.Ticks) return false; return true; }
    }

    /// <summary>Whether a layer with a picture stands in front of the room.</summary>
    public bool ScreenPicturesCoverRoom
    {
        get
        {
            foreach (var layer in _pictures)
                if (layer.Canvas?.GetParent() == _picturesFront && (layer.Texture != null || layer.Fill != null) && (layer.Brightness > 0 || layer.Blend == ScreenPictureBlend.Wipe)) return true;
            return false;
        }
    }

    private bool PicturesBehind
    {
        get { foreach (var layer in _pictures) if (layer.Canvas != null && layer.Canvas.GetParent() == _picturesBehind) return true; return false; }
    }

    /// <summary>Puts a layer in front or behind the room, keeping the layers stacked by number, 0 at the back.</summary>
    private void PlacePicture(int index, bool behind)
    {
        var canvas = _pictures[index].Canvas;
        Node parent = behind ? _picturesBehind! : _picturesFront!;
        if (canvas.GetParent() != parent) canvas.Reparent(parent, false);
        int below = 0;
        for (int i = 0; i < index; i++) if (_pictures[i].Canvas.GetParent() == parent) below++;
        parent.MoveChild(canvas, Math.Min(below, parent.GetChildCount() - 1));
        // While a layer is behind the room, the field's background is that canvas.
        bool anyBehind = PicturesBehind;
        if (FieldEnvironment == null && !anyBehind) return;
        PrepareEnvironment();
        FieldEnvironment!.Environment.BackgroundMode = anyBehind ? Godot.Environment.BGMode.Canvas : Godot.Environment.BGMode.ClearColor;
        FieldEnvironment.Environment.BackgroundCanvasMaxLayer = ScreenPicturesBehindLayer;
    }

    private void AdvanceScreenPictures()
    {
        bool moved = false;
        foreach (var layer in _pictures)
        {
            if (layer.Tick >= layer.Ticks) continue;
            layer.Tick++; moved = true;
            float t = layer.Ease.Apply(layer.Tick / (float)layer.Ticks);
            layer.Position = layer.StartPosition.Lerp(layer.EndPosition, t);
            layer.Scale = Mathf.Lerp(layer.StartScale, layer.EndScale, t);
            layer.Brightness = Mathf.Lerp(layer.StartBrightness, layer.EndBrightness, t);
        }
        if (moved) RedrawPictures();
        // What is drawn over a picture covering the room is seen through a second camera that follows the field's.
        bool over = ScreenPicturesCoverRoom && ScreenPicturesOverMask != 0;
        Camera.CullMask = over ? Camera.CullMask & ~ScreenPicturesOverMask : Camera.CullMask | ScreenPicturesOverMask;
        _overPicture!.Visible = over;
        _overView!.RenderTargetUpdateMode = over ? SubViewport.UpdateMode.Always : SubViewport.UpdateMode.Disabled;
        if (!over) return;
        _overView.World3D = Camera.GetViewport().World3D;
        _overView.Size = (Vector2I)GetViewport().GetVisibleRect().Size;
        _overCamera!.CullMask = ScreenPicturesOverMask;
        _overCamera.GlobalTransform = Camera.GlobalTransform;
        _overCamera.KeepAspect = Camera.KeepAspect; _overCamera.Fov = Camera.Fov; _overCamera.Near = Camera.Near; _overCamera.Far = Camera.Far;
        _overCamera.HOffset = Camera.HOffset; _overCamera.VOffset = Camera.VOffset;
        _overCamera.Projection = Camera.Projection; _overCamera.Size = Camera.Size; _overCamera.FrustumOffset = Camera.FrustumOffset;
    }

    private void RedrawPictures()
    {
        foreach (var layer in _pictures)
        {
            if (layer.Canvas == null) continue;
            bool add = layer.Blend == ScreenPictureBlend.QuarterAdd || layer.Blend == ScreenPictureBlend.AddUntilFull && layer.Brightness != 1;
            if (add != layer.Canvas.Material is CanvasItemMaterial) layer.Canvas.Material = add ? new CanvasItemMaterial { BlendMode = CanvasItemMaterial.BlendModeEnum.Add } : null;
            layer.Canvas.QueueRedraw();
        }
    }

    private void DrawPicture(Control canvas, ScreenPictureLayer layer)
    {
        if (layer.Texture == null || layer.Brightness <= 0 && layer.Blend != ScreenPictureBlend.Wipe) return;
        // The reference screen (320 by 224) kept centred in the window, its pixels as wide as the dialogue layer's.
        var size = canvas.GetRect().Size;
        float aspect = DialoguePixelAspect, fit = Math.Min(size.X / (320 * aspect), size.Y / 224);
        var unit = new Vector2(fit * aspect, fit);
        var origin = (size - new Vector2(320, 224) * unit) / 2;
        // A picture drawn over the room in a window wider (or taller) stands between black bars; one behind the room,
        // or added over it, leaves the room to show at the sides.
        if (layer.Blend == ScreenPictureBlend.Over && canvas.GetParent() == _picturesFront && (origin.X > 0 || origin.Y > 0))
        {
            canvas.DrawRect(new Rect2(0, 0, origin.X, size.Y), Colors.Black);
            canvas.DrawRect(new Rect2(size.X - origin.X, 0, origin.X, size.Y), Colors.Black);
            canvas.DrawRect(new Rect2(0, 0, size.X, origin.Y), Colors.Black);
            canvas.DrawRect(new Rect2(0, size.Y - origin.Y, size.X, origin.Y), Colors.Black);
        }
        if (layer.Blend == ScreenPictureBlend.Wipe)
        {
            float progress = layer.Scale;
            bool fromRight = layer.Brightness != 0;
            var image = layer.Texture.GetSize();
            for (int y = 0; y < layer.Rows.Length; y++)
            {
                int left = 0, right = 320;
                if (progress < 1) { int column = (int)(layer.Rows[y] * progress); if (fromRight) left = 320 - column; else right = column; }
                else if (progress > 1) { int column = (int)(layer.Rows[y] * (progress - 1)); if (fromRight) right = 320 - column; else left = column; }
                left = Math.Clamp(left, 0, 320); right = Math.Clamp(right, 0, 320);
                if (right <= left) continue;
                // The wipe crosses the whole window; the picture keeps its place and shows where the wipe has passed.
                float windowLeft = left / 320f * size.X, windowRight = right / 320f * size.X, top = origin.Y + y * unit.Y;
                if (layer.Fill is { } fill) canvas.DrawRect(new Rect2(windowLeft, top, windowRight - windowLeft, unit.Y), fill);
                if (y >= image.Y) continue;
                float from = Math.Max(0, (windowLeft - origin.X) / unit.X), to = Math.Min(image.X, (windowRight - origin.X) / unit.X);
                if (to <= from) continue;
                canvas.DrawTextureRectRegion(layer.Texture, new Rect2(origin.X + from * unit.X, top, (to - from) * unit.X, unit.Y), new Rect2(from, y, to - from, 1));
            }
            return;
        }
        var extent = layer.Texture.GetSize() * layer.Scale;
        var centre = new Vector2(160, 120) + layer.Position;
        float level = Math.Min(2f, layer.Brightness) * (layer.Blend == ScreenPictureBlend.QuarterAdd ? 0.25f : 1f);
        var area = new Rect2(origin + (centre - extent / 2) * unit, extent * unit);
        // Cells without a tile take the fill; a picture covering the whole screen covers the whole window.
        var screen = new Rect2(origin, new Vector2(320, 224) * unit);
        if (layer.Fill is { } cells) canvas.DrawRect(area.Encloses(screen) ? new Rect2(Vector2.Zero, size) : area, new Color(cells.R * level, cells.G * level, cells.B * level));
        canvas.DrawTextureRect(layer.Texture, area, false, new Color(level, level, level));
    }
}
