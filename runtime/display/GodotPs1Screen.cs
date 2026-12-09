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

    // The transfer buffer holds, for each pixel and each of the background's 32 levels, the 5-bit level shown over it. Where
    // each channel's shown level is blended between the two background levels the 3D picture falls between (each level
    // shown as the console's display expands its 5 bits to 8), so a picture drawn finer than 15 bits keeps its gradients
    // under the layer, and a 15-bit one shows as before; where the layer draws nothing over a pixel (each channel shows
    // its background level unchanged) highlights above white stay as drawn.
    private const string CompositeShader = @"shader_type canvas_item;
render_mode unshaded, blend_disabled;
uniform sampler2D screen : hint_screen_texture, repeat_disable, filter_nearest;
uniform sampler2D transfer : repeat_disable, filter_nearest;
uniform int levels = 1;
uniform vec2 frame_size = vec2(320.0, 224.0);
uniform bool linear = false;
// The 5-bit level the transfer buffer shows over background level l of a channel.
float shown(ivec2 pixel, int frame_h, int l, int channel) { return floor(texelFetch(transfer, pixel + ivec2(0, l * frame_h), 0)[channel] * 255.0 + 0.5); }
void fragment() {
    ivec2 max_pixel = ivec2(frame_size) - ivec2(1);
    int frame_h = int(frame_size.y);
    ivec2 pixel = ivec2(clamp(floor(UV * frame_size), vec2(0.0), vec2(max_pixel)));
    vec3 drawn = vec3(0.0);
    vec3 b = vec3(0.0);
    if (levels != 1) {
        drawn = textureLod(screen, SCREEN_UV, 0.0).rgb;
        vec3 c = drawn;
        if (linear) c = mix(c * 12.92, 1.055 * pow(max(c, vec3(0.0)), vec3(1.0 / 2.4)) - 0.055, step(vec3(0.0031308), c));
        b = clamp(c, vec3(0.0), vec3(1.0)) * 255.0 / 8.0;
    }
    ivec3 k = ivec3(min(floor(b), vec3(31.0)));
    vec3 f = levels != 1 ? b - vec3(k) : vec3(0.0);
    vec3 low, high;
    bool untouched = levels != 1;
    for (int ch = 0; ch < 3; ch++) {
        int above = min(k[ch] + 1, levels - 1);
        low[ch] = shown(pixel, frame_h, k[ch], ch);
        high[ch] = shown(pixel, frame_h, above, ch);
        int other = k[ch] < levels - 1 ? above : max(k[ch] - 1, 0);
        if (low[ch] != float(k[ch]) || shown(pixel, frame_h, other, ch) != float(other)) untouched = false;
    }
    low = (low * 8.0 + floor(low / 4.0)) / 255.0;
    high = (high * 8.0 + floor(high / 4.0)) / 255.0;
    vec3 result = mix(low, high, clamp(f, 0.0, 1.0));
    if (linear) result = mix(result / 12.92, pow((result + 0.055) / 1.055, vec3(2.4)), step(vec3(0.04045), result));
    // Highlights above white where the 2D layer draws nothing stay as drawn.
    if (untouched) result = mix(result, drawn, step(vec3(1.0), drawn));
    COLOR = vec4(result, 1.0);
}";
}
