using System.Collections.Generic;
using System;
using Godot;
using GDictionary = Godot.Collections.Dictionary;

namespace Wol.Engine.World;

public partial class FieldScene
{
    private readonly record struct MaterialTexture(StandardMaterial3D Material,Texture2D Texture);
    private readonly Dictionary<string,MaterialTexture[]> _texturePatches = new();
    private readonly record struct TextureStripSpan(int Strip,Rect2I Destination,Vector2I Source,int PixelsPerWord,bool Repeat);
    /// <summary>One drawn texture. Every strip animation that writes into it shares its pixels.</summary>
    private sealed class TextureStripSurface { public required string Id; public required ImageTexture Texture; public required Image Canvas; public required byte[] Pixels; public bool Dirty; }
    private readonly record struct TextureStripDrawing(TextureStripSurface Surface,byte[] Source,int SourceWidth,TextureStripSpan[] Spans);
    private readonly Dictionary<string,TextureStripSurface> _textureStripSurfaces=new();
    /// <summary>Maps a strip-drawn texture's composed RGBA8 pixels to the pixels to show, by texture id. The result has the
    /// same length; the input is not to be modified. Call RefreshTextureStripSurface when the mapping changes.</summary>
    public Func<string,byte[],byte[]>? TextureStripFilter;
    /// <summary>The texture materials sample for a strip-drawn picture, if this field draws one for that id.</summary>
    public ImageTexture? TextureStripTexture(string texture)=>_textureStripSurfaces.TryGetValue(texture,out var surface)?surface.Texture:null;
    /// <summary>Replace the picture one animation scrolls into a texture; the next tick of that animation draws from it.</summary>
    public Error SetTextureStripSource(string id,string texture,Texture2D source)
    {
        if(!_textureStrips.TryGetValue(id,out var animation))return Error.FileMissingDependencies;
        foreach(var drawing in animation.Drawings)
        {
            if(drawing.Surface.Id!=texture)continue;
            using var image=source.GetImage();
            if(image.IsCompressed() && image.Decompress()!=Error.Ok)return Error.InvalidData;
            image.Convert(Image.Format.Rgba8);image.ClearMipmaps();
            byte[] pixels=image.GetData();
            if(image.GetWidth()!=drawing.SourceWidth || pixels.Length!=drawing.Source.Length)return Error.InvalidParameter;
            pixels.CopyTo(drawing.Source,0);return Error.Ok;
        }
        return Error.DoesNotExist;
    }
    public Error RefreshTextureStripSurface(string texture)
    {
        if(!_textureStripSurfaces.TryGetValue(texture,out var surface))return Error.DoesNotExist;
        PresentTextureStripSurface(surface);return Error.Ok;
    }
    private void PresentTextureStripSurface(TextureStripSurface surface)
    {
        byte[] shown=TextureStripFilter?.Invoke(surface.Id,surface.Pixels)??surface.Pixels;
        if(shown.Length!=surface.Pixels.Length)throw new InvalidOperationException("A texture strip filter changed the picture size.");
        surface.Canvas.SetData(surface.Canvas.GetWidth(),surface.Canvas.GetHeight(),false,Image.Format.Rgba8,shown);
        surface.Texture.Update(surface.Canvas);surface.Dirty=false;
    }
    private sealed record TextureStripAnimation(int Width,int Shift,sbyte InitialVelocity,short[] Accumulators,sbyte[] Velocities,TextureStripDrawing[] Drawings)
    { public bool Active; }
    private readonly Dictionary<string,TextureStripAnimation> _textureStrips=new();
    public Error StartTextureStripAnimation(string id)
    {
        if(!_textureStrips.TryGetValue(id,out var animation))return Error.FileMissingDependencies;
        Array.Clear(animation.Accumulators);Array.Fill(animation.Velocities,animation.InitialVelocity);animation.Active=true;return Error.Ok;
    }
    public Error SetTextureStripVelocity(string id,int strip,int velocity)
    {
        if(!_textureStrips.TryGetValue(id,out var animation))return Error.FileMissingDependencies;
        if((uint)strip>=animation.Velocities.Length || velocity is <-128 or >127)return Error.InvalidParameter;
        animation.Velocities[strip]=(sbyte)velocity;return Error.Ok;
    }
    public Error PrepareTexturePatch(string id,IReadOnlyDictionary<string,Texture2D> textures)
    {
        if (string.IsNullOrEmpty(id) || _texturePatches.ContainsKey(id)) return Error.InvalidParameter;
        foreach (var texture in textures.Values) if (texture==null || !GodotObject.IsInstanceValid(texture)) return Error.InvalidData;
        var bindings=new List<MaterialTexture>();
        foreach (var material in Materials)
            if (_materialTextures.TryGetValue(material,out var textureId) && textures.TryGetValue(textureId,out var texture)) bindings.Add(new(material,texture));
        _texturePatches.Add(id,bindings.ToArray()); return Error.Ok;
    }
    public Error ApplyTexturePatch(string id)
    {
        if (!_texturePatches.TryGetValue(id,out var bindings)) return Error.FileMissingDependencies;
        foreach (var binding in bindings) binding.Material.AlbedoTexture=binding.Texture;
        return Error.Ok;
    }

    /// <summary>A texture area that shows a strip's frames in turn: the texture, its image as drawn, the strip and the pace.</summary>
    private sealed class TextureFlipbook
    {
        public required ImageTexture Texture;
        public required Image Base, Strip;
        public Rect2I Area;
        public int Frames, Ticks, Shown = -1;
    }
    private readonly List<TextureFlipbook> _flipbooks = new();

    /// <summary>
    /// Reads a field document's <c>texture_frames</c>: each names a texture, the area of it {x, y, width, height} to
    /// redraw, a strip texture of the frames stacked down, how many and the presentation ticks each shows for.
    /// </summary>
    private Error LoadFlipbooks(GDictionary document, GDictionary textures)
    {
        _flipbooks.Clear();
        var images = new Dictionary<Texture2D, Image>();
        foreach (var value in document.GetValueOrDefault("texture_frames", new Godot.Collections.Array()).AsGodotArray())
        {
            var record = value.AsGodotDictionary();
            if (textures.GetValueOrDefault(record["texture"]).AsGodotObject() is not ImageTexture texture || textures.GetValueOrDefault(record["strip"]).AsGodotObject() is not Texture2D strip) return Error.InvalidData;
            if (!images.TryGetValue(texture, out var image)) { image = texture.GetImage(); image.ClearMipmaps(); images[texture] = image; }
            var rect = record["rect"].AsGodotArray();
            _flipbooks.Add(new TextureFlipbook
            {
                Texture = texture, Base = image, Strip = strip.GetImage(), Area = new Rect2I(rect[0].AsInt32(), rect[1].AsInt32(), rect[2].AsInt32(), rect[3].AsInt32()),
                Frames = Math.Max(1, record["frames"].AsInt32()), Ticks = Math.Max(1, record["ticks_per_frame"].AsInt32()),
            });
        }
        return Error.Ok;
    }

    /// <summary>Shows each flipbook's frame for the tick, redrawing a texture only when a frame on it changes.</summary>
    private void AdvanceFlipbooks()
    {
        HashSet<ImageTexture>? changed = null;
        foreach (var book in _flipbooks)
        {
            int frame = (int)(PresentationTick / book.Ticks % book.Frames);
            if (frame == book.Shown) continue;
            book.Shown = frame;
            book.Base.BlitRect(book.Strip, new Rect2I(0, book.Area.Size.Y * frame, book.Area.Size.X, book.Area.Size.Y), book.Area.Position);
            (changed ??= new()).Add(book.Texture);
        }
        if (changed == null) return;
        foreach (var texture in changed)
            foreach (var book in _flipbooks)
                if (book.Texture == texture)
                {
                    var image = (Image)book.Base.Duplicate();
                    image.GenerateMipmaps();
                    texture.Update(image);
                    break;
                }
    }
}
