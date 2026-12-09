using Godot;

namespace Wol.Engine.World;

/// <summary>
/// Textures marked as painted pixel art: the screen polygons and ordered models drawn with one sample it as pixel art
/// (<see cref="FieldScene.PixelArtSampling"/>). Kept off <see cref="FieldScene"/>, whose script methods Godot binds.
/// </summary>
public static class PixelArtTextures
{
    private static readonly StringName Meta = "wol_pixel_art";

    /// <summary>Marks <paramref name="texture"/> as painted pixel art.</summary>
    public static void Mark(Texture2D texture) => texture.SetMeta(Meta, true);

    /// <summary>Whether <paramref name="texture"/> is marked as pixel art.</summary>
    public static bool Marked(Texture2D? texture) => texture != null && texture.HasMeta(Meta);
}
