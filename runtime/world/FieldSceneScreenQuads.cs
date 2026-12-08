using Godot;
using System.Collections.Generic;

namespace Wol.Engine.World;

public partial class FieldScene
{
    private readonly Dictionary<CanvasItemMaterial.BlendModeEnum, CanvasItemMaterial> _screenBlendMaterials = new();

    private ImageTexture? _screenWhiteTexture;
    public Error PrepareScreenQuads(string key,int count)
    {
        if (key.Length==0 || count<0) return Error.InvalidParameter;
        if (ScreenLayer==null) CreateScreenLayer();
        if (!ScreenQuads.TryGetValue(key,out var display))
        {
            var control=new Control { MouseFilter=Control.MouseFilterEnum.Ignore,Visible=false };DialogueLayer.AddChild(control);
            var anchor=new Node3D();Geometry.AddChild(anchor);_presentation?.PreparePresentationPose(anchor,applyVisual:false);display=new(){Control=control,Anchor=anchor};ScreenQuads.Add(key,display);
        }
        if (_screenWhiteTexture==null)
        {
            using var white=Image.CreateEmpty(1,1,false,Image.Format.Rgba8);white.Fill(Colors.White);_screenWhiteTexture=ImageTexture.CreateFromImage(white);
        }
        if (_screenBlendMaterials.Count==0)
        {
            _screenBlendMaterials.Add(CanvasItemMaterial.BlendModeEnum.Mix,new(){BlendMode=CanvasItemMaterial.BlendModeEnum.Mix});
            _screenBlendMaterials.Add(CanvasItemMaterial.BlendModeEnum.Add,new(){BlendMode=CanvasItemMaterial.BlendModeEnum.Add});
            _screenBlendMaterials.Add(CanvasItemMaterial.BlendModeEnum.Sub,new(){BlendMode=CanvasItemMaterial.BlendModeEnum.Sub});
        }
        display.Drawings.EnsureCapacity(count);
        while (display.Drawings.Count<count)
        {
            var copy=new BackBufferCopy { CopyMode=BackBufferCopy.CopyModeEnum.Viewport,Visible=false };
            display.Control.AddChild(copy);display.Copies.Add(copy);
            var drawing=new TextureRect { ExpandMode=TextureRect.ExpandModeEnum.IgnoreSize,StretchMode=TextureRect.StretchModeEnum.Scale,TextureFilter=CanvasItem.TextureFilterEnum.ParentNode,MouseFilter=Control.MouseFilterEnum.Ignore,Visible=false };
            display.Control.AddChild(drawing);display.Drawings.Add(drawing);
        }
        return Error.Ok;
    }

    public Error ShowScreenQuads(string key, IReadOnlyList<ScreenQuad> drawings, Vector2? screenPosition = null, string actorId = "")
    {
        if (key.Length == 0 || screenPosition.HasValue && !screenPosition.Value.IsFinite()) return Error.InvalidData;
        Actors.TryGetValue(actorId, out var actor);
        if (!screenPosition.HasValue && actor == null) return Error.InvalidData;
        for (int index = 0; index < drawings.Count; index++)
        {
            var quad = drawings[index];
            if (!quad.Offset.IsFinite() || !quad.Size.IsFinite() || quad.Size.X <= 0 || quad.Size.Y <= 0 || !float.IsFinite(quad.Tint.R) || !float.IsFinite(quad.Tint.G) || !float.IsFinite(quad.Tint.B) || !float.IsFinite(quad.Tint.A) || !float.IsFinite(quad.Rotation) || quad.Blend.HasValue && quad.Blend.Value is not (CanvasItemMaterial.BlendModeEnum.Mix or CanvasItemMaterial.BlendModeEnum.Add or CanvasItemMaterial.BlendModeEnum.Sub)) return Error.InvalidData;
        }
        _presentation?.RestorePresentationPoses(); _presentationDirty = true;
        var prepared=PrepareScreenQuads(key,drawings.Count);if (prepared!=Error.Ok) return prepared;
        var display=ScreenQuads[key];
        display.Active=true;display.Control.Modulate = Colors.White; display.Control.Position = screenPosition ?? Vector2.Zero; display.Control.Visible = true;
        display.ScreenPosition = screenPosition; display.Anchor.GlobalPosition = actor?.GlobalPosition ?? Vector3.Zero;
        if (!screenPosition.HasValue) _presentation?.CapturePresentationPose(display.Anchor, 1 / PresentationHz, (ulong)ActorPresentationTick, "actors", snap: true, applyVisual: false);
        // A display-blended drawing mixes with a copy of the screen: one is taken before it when a plain drawing has come
        // since the last copy, or a display-blended one it overlaps, so it mixes with what lies under it as drawn.
        bool drawnSinceCopy=true;var blendedSinceCopy=display.BlendedSinceCopy;blendedSinceCopy.Clear();
        for (int index = 0; index < drawings.Count; index++)
        {
            var quad=drawings[index];var rectangle=display.Drawings[index];
            var area=new Rect2(quad.Offset,quad.Size).Abs();
            bool copy=quad.DisplayBlend&&(drawnSinceCopy||blendedSinceCopy.Exists(drawn=>drawn.Intersects(area)));
            display.Copies[index].Visible=copy;
            if (copy) { drawnSinceCopy=false;blendedSinceCopy.Clear(); }
            if (quad.DisplayBlend) blendedSinceCopy.Add(area); else drawnSinceCopy=true;
            rectangle.Texture=quad.Texture??_screenWhiteTexture;rectangle.Modulate=quad.Tint;rectangle.FlipH=quad.FlipX;rectangle.FlipV=quad.FlipY;
            rectangle.Position=quad.Offset;rectangle.Size=quad.Size;rectangle.PivotOffset=quad.Size/2f;rectangle.Rotation=quad.Rotation;rectangle.Visible=true;
            rectangle.TextureFilter=quad.Smooth?CanvasItem.TextureFilterEnum.Linear:CanvasItem.TextureFilterEnum.ParentNode;
            rectangle.Material=quad.DisplayBlend?DisplayBlendMaterial:quad.Blend is { } blend?_screenBlendMaterials[blend]:null;
        }
        for (int index=drawings.Count;index<display.Drawings.Count;index++) { display.Drawings[index].Visible=false;display.Copies[index].Visible=false; }
        return Error.Ok;
    }

    public Error ShowScreenQuads(string key)
    {
        if(!ScreenQuads.TryGetValue(key,out var display))return Error.DoesNotExist;
        display.Active=true;display.Control.Visible=true;return Error.Ok;
    }

    public void HideScreenQuads(string key)
    {
        if (ScreenQuads.TryGetValue(key,out var display)) { display.Active=false;display.Control.Visible=false; }
    }

    public void CloseScreenQuads(string key)
    {
        if (!ScreenQuads.Remove(key, out var display)) return;
        display.Control.Visible = false; display.Control.QueueFree(); display.Anchor.Free();
    }
    public Error MoveScreenQuads(string key, Vector2 delta)
    {
        if (!ScreenQuads.TryGetValue(key, out var display)) return Error.DoesNotExist;
        if (!delta.IsFinite() || !display.ScreenPosition.HasValue) return Error.InvalidData;
        display.ScreenPosition += delta; display.Control.Position = display.ScreenPosition.Value; return Error.Ok;
    }
    public Error MoveScreenQuads(string key, Vector3 delta)
    {
        if (!ScreenQuads.TryGetValue(key, out var display)) return Error.DoesNotExist;
        if (!delta.IsFinite() || display.ScreenPosition.HasValue) return Error.InvalidData;
        _presentation?.RestorePresentationPoses(); _presentationDirty = true; display.Anchor.Position += delta; return Error.Ok;
    }
    public Error TintScreenQuads(string key, Color color)
    {
        if (!ScreenQuads.TryGetValue(key, out var display)) return Error.DoesNotExist;
        if (!float.IsFinite(color.R) || !float.IsFinite(color.G) || !float.IsFinite(color.B) || !float.IsFinite(color.A)) return Error.InvalidData;
        display.Control.Modulate = color; return Error.Ok;
    }
}
