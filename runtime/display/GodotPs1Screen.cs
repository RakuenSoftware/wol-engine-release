// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Godot;

namespace Wol.Engine.Display;

/// <summary>
/// Godot <see cref="Control"/> presenter for <see cref="IPs1ScreenHost"/>: uploads a PS1 2D GPU's 32-level
/// background transfer buffer and composites it over the viewport with the PlayStation 15-bit transfer shader.
/// </summary>
public sealed partial class GodotPs1Screen : Control, IPs1ScreenHost
{
    private Image? _image;
    private ImageTexture? _picture;
    private BackBufferCopy? _background;
    private int _frameWidth = 320, _frameHeight = 224;

    /// <summary>Horizontal pixel aspect ratio (width / height of a virtual pixel). Defaults to square (1.0).</summary>
    public float PixelAspect { get; set; } = 1f;

    public GodotPs1Screen()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        AnchorRight = 1;
        AnchorBottom = 1;
        TextureFilter = TextureFilterEnum.Nearest;
    }

    public void Present(int width, int height, int levels, ReadOnlySpan<byte> pixels)
    {
        _frameWidth = width;
        _frameHeight = height;
        int imageHeight = height * levels;
        byte[] buffer = pixels.ToArray();
        if (_image == null || _image.GetWidth() != width || _image.GetHeight() != imageHeight)
        {
            _image?.Dispose();
            _picture?.Dispose();
            _image = Image.CreateFromData(width, imageHeight, false, Image.Format.Rgba8, buffer);
            _picture = ImageTexture.CreateFromImage(_image);
        }
        else
        {
            _image.SetData(width, imageHeight, false, Image.Format.Rgba8, buffer);
            _picture!.Update(_image);
        }
        if (Material is not ShaderMaterial)
        {
            Material = new ShaderMaterial { Shader = new Shader { Code = CompositeShader } };
            _background = new BackBufferCopy { CopyMode = BackBufferCopy.CopyModeEnum.Disabled, ShowBehindParent = true };
            AddChild(_background);
        }
        var material = (ShaderMaterial)Material;
        material.SetShaderParameter("transfer", _picture);
        material.SetShaderParameter("levels", levels);
        material.SetShaderParameter("frame_size", new Vector2(width, height));
        material.SetShaderParameter("linear", GetViewport()?.UseHdr2D ?? false);
        _background!.CopyMode = levels == 1 ? BackBufferCopy.CopyModeEnum.Disabled : BackBufferCopy.CopyModeEnum.Viewport;
        QueueRedraw();
    }

    public void Clear()
    {
        if (_picture == null) return;
        _image?.Dispose();
        _picture.Dispose();
        _image = null;
        _picture = null;
        if (_background != null) _background.CopyMode = BackBufferCopy.CopyModeEnum.Disabled;
        QueueRedraw();
    }

    public override void _Draw()
    {
        if (_picture == null) return;
        float down = Mathf.Min(Size.Y / _frameHeight, Size.X / (_frameWidth * PixelAspect));
        var unit = new Vector2(down * PixelAspect, down);
        var drawn = new Vector2(_frameWidth, _frameHeight) * unit;
        var offset = (Size - drawn) * 0.5f;
        DrawTextureRect(_picture, new Rect2(offset, drawn), false);
    }

    public override void _ExitTree()
    {
        _image?.Dispose();
        _picture?.Dispose();
        _image = null;
        _picture = null;
    }

    private const string CompositeShader = @"shader_type canvas_item;
render_mode unshaded, blend_disabled;
uniform sampler2D screen : hint_screen_texture, repeat_disable, filter_nearest;
uniform sampler2D transfer : repeat_disable, filter_nearest;
uniform int levels = 1;
uniform vec2 frame_size = vec2(320.0, 224.0);
uniform bool linear = false;
void fragment() {
    ivec2 max_pixel = ivec2(frame_size) - ivec2(1);
    int frame_h = int(frame_size.y);
    ivec2 pixel = ivec2(clamp(floor(UV * frame_size), vec2(0.0), vec2(max_pixel)));
    ivec3 background = ivec3(0);
    if (levels != 1) {
        vec3 c = textureLod(screen, SCREEN_UV, 0.0).rgb;
        if (linear) c = mix(c * 12.92, 1.055 * pow(max(c, vec3(0.0)), vec3(1.0 / 2.4)) - 0.055, step(vec3(0.0031308), c));
        background = ivec3(floor(clamp(c, vec3(0.0), vec3(1.0)) * 255.0 / 8.0));
    }
    vec3 result = vec3(texelFetch(transfer, pixel + ivec2(0, background.r * frame_h), 0).r,
                       texelFetch(transfer, pixel + ivec2(0, background.g * frame_h), 0).g,
                       texelFetch(transfer, pixel + ivec2(0, background.b * frame_h), 0).b);
    result = floor(result * 255.0 + 0.5);
    result = (result * 8.0 + floor(result / 4.0)) / 255.0;
    if (linear) result = mix(result / 12.92, pow((result + 0.055) / 1.055, vec3(2.4)), step(vec3(0.04045), result));
    COLOR = vec4(result, 1.0);
}";
}
