using Godot;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using ScreenQuad=Wol.Engine.World.FieldScene.ScreenQuad;

namespace Wol.Engine.Ui;

/// <summary>Native tiled bitmap glyphs and their texture resources. Serialized drawings are released after import.</summary>
public sealed class ScreenGlyphAtlas : IDisposable
{
    public ScreenQuad[][] Glyphs { get; }
    public IReadOnlyDictionary<string,Texture2D> Textures=>_textures;
    private readonly Dictionary<string,Texture2D> _textures=new(StringComparer.Ordinal);

    /// <param name="scaling">Optional load-time enlargement per texture key. Quads keep their authored sizes.</param>
    public ScreenGlyphAtlas(JsonElement source,IReadOnlyDictionary<string,string> assets,IEnumerable<string>? extraTextures=null,Func<string,Display.TextureScaling>? scaling=null)
    {
        try
        {
            var names=new HashSet<string>(StringComparer.Ordinal);
            if (extraTextures!=null) foreach (string name in extraTextures) if (name.Length!=0) names.Add(name);
            var pending=new Stack<JsonElement>();pending.Push(source);
            while (pending.Count!=0)
            {
                var value=pending.Pop();
                if (value.ValueKind==JsonValueKind.Array) foreach (var child in value.EnumerateArray()) pending.Push(child);
                else if (value.ValueKind==JsonValueKind.Object) foreach (var property in value.EnumerateObject())
                {
                    if (property.Name!="texture") { pending.Push(property.Value);continue; }
                    string key=property.Value.GetString()!;if (key.Length!=0) names.Add(key);
                }
            }
            foreach (string key in names)
            {
                if (!assets.TryGetValue(key,out string? path)) throw new ArgumentException("Missing bitmap interface texture: "+key);
                using var image=Image.LoadFromFile(path);if (image==null) throw new ArgumentException("Invalid bitmap interface texture: "+key);
                var scale=scaling?.Invoke(key)??Display.TextureScaling.Original;
                ImageTexture texture;
                if (scale.Enlarges) { using var enlarged=scale.Apply(image);texture=ImageTexture.CreateFromImage(enlarged); }
                else texture=ImageTexture.CreateFromImage(image);
                texture.ResourceName=key;_textures.Add(key,texture);
            }
            var glyphs=source.GetProperty("glyphs");int maximum=-1;
            foreach (var glyph in glyphs.EnumerateObject())
            {
                int id=int.Parse(glyph.Name,NumberStyles.None,CultureInfo.InvariantCulture);
                if (id<0 || id>65535) throw new ArgumentException("Bitmap glyph identity exceeds its source range.");maximum=Math.Max(maximum,id);
            }
            Glyphs=new ScreenQuad[maximum+1][];
            foreach (var glyph in glyphs.EnumerateObject())
            {
                int id=int.Parse(glyph.Name,CultureInfo.InvariantCulture);if (Glyphs[id]!=null) throw new ArgumentException("Duplicate bitmap glyph identity.");
                var drawings=new List<ScreenQuad>();
                foreach (var quad in glyph.Value.GetProperty("quads").EnumerateArray())
                {
                    if (!quad.TryGetProperty("texture",out var texture)) continue;
                    var position=quad.GetProperty("offset");var size=quad.GetProperty("size");
                    var offset=new Vector2(position[0].GetSingle(),position[1].GetSingle());var extent=new Vector2(size[0].GetSingle(),size[1].GetSingle());
                    if (!offset.IsFinite() || !extent.IsFinite() || extent.X<0 || extent.Y<0) throw new ArgumentException("Invalid bitmap glyph drawing geometry.");
                    string name=texture.GetString()!;drawings.Add(new(name.Length==0?null:_textures[name],offset,extent,Colors.White,quad.GetProperty("flip_x").GetBoolean(),quad.GetProperty("flip_y").GetBoolean()));
                }
                Glyphs[id]=drawings.ToArray();
            }
        }
        catch { Dispose();throw; }
    }
    /// <summary>Glyphs prepared by the caller (decoded at load time) over textures it made; the atlas takes ownership of
    /// the textures and disposes them. Every textured quad must use one of <paramref name="textures"/>.</summary>
    public ScreenGlyphAtlas(ScreenQuad[]?[] glyphs,IReadOnlyDictionary<string,Texture2D> textures)
    {
        foreach (var (key,texture) in textures) { if (key.Length==0 || texture==null) throw new ArgumentException("Invalid bitmap interface texture.");_textures.Add(key,texture); }
        Glyphs=new ScreenQuad[glyphs.Length][];
        for (int id=0;id<glyphs.Length;id++)
        {
            if (glyphs[id] is not { } quads) continue;
            foreach (var quad in quads)
            {
                if (!quad.Offset.IsFinite() || !quad.Size.IsFinite() || quad.Size.X<0 || quad.Size.Y<0) { Dispose();throw new ArgumentException("Invalid bitmap glyph drawing geometry."); }
                if (quad.Texture!=null && !_textures.ContainsValue(quad.Texture)) { Dispose();throw new ArgumentException("A bitmap glyph names a texture the atlas does not own."); }
            }
            Glyphs[id]=quads;
        }
    }
    /// <summary>Append the actual prepared glyph drawings, preserving their original tile order.</summary>
    public Error AppendGlyph(List<ScreenQuad> drawings,int id,Vector2 position,Color tint,Vector2? size=null)
    {
        if ((uint)id>=Glyphs.Length || Glyphs[id] is not { } glyph) return Error.FileMissingDependencies;
        foreach (var quad in glyph) drawings.Add(quad with { Offset=position+quad.Offset,Size=size??quad.Size,Tint=tint });
        return Error.Ok;
    }
    /// <summary>Draw an unsigned value with an explicit zero glyph, spacing and right-hand origin.</summary>
    public Error AppendNumber(List<ScreenQuad> drawings,uint value,int zeroGlyph,Vector2 right,float spacing,Color tint,ReadOnlySpan<ScreenQuad?> rasterDigits=default)
    {
        if(!rasterDigits.IsEmpty && rasterDigits.Length!=10)return Error.InvalidParameter;
        uint divisor=1;int digits=1;while (divisor<=value/10) { divisor*=10;digits++; }
        var point=right-new Vector2(spacing*(digits-1),0);
        do
        {
            int digit=(int)(value/divisor);value%=divisor;
            if(rasterDigits.IsEmpty)
            {
                var result=AppendGlyph(drawings,zeroGlyph+digit,point,tint);if(result!=Error.Ok)return result;
            }
            else
            {
                if(rasterDigits[digit] is not { } raster)return Error.FileMissingDependencies;
                drawings.Add(raster with {Offset=point+raster.Offset,Tint=tint});
            }
            point.X+=spacing;divisor/=10;
        } while (divisor!=0);
        return Error.Ok;
    }
    public void Dispose() { foreach (var texture in _textures.Values) texture.Dispose();_textures.Clear(); }
}
