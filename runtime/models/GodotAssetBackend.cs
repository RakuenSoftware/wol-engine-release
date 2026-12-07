// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using Wol.Engine.Display;
using Wol.Engine.Imaging;
using Wol.Engine.Models;

namespace Wol.Engine;

/// <summary>
/// Godot's asset backend: compiled rig artifacts, image serialization and owned model templates.
/// Game decoders supply only portable data through IAssetBackend. Node construction and resource
/// lifetime are host implementation details, outside that portable interface.
/// </summary>
public sealed class GodotAssetBackend : IAssetBackend, IDisposable
{
    private const uint ModelMagic = 0x4D4C4F57;
    private const int ModelVersion = 1;
    private readonly Dictionary<string, Node3D> _models = new(StringComparer.Ordinal);

    public string CacheIdentity => "godot-assets-1:" + typeof(GodotAssetBackend).Assembly.ManifestModule.ModuleVersionId.ToString("N");

    public byte[] EncodeImage(RasterImage image) => PixelArtScaler.EncodePng(image);
    public RasterImage DecodeImage(byte[] encoded) => PixelArtScaler.DecodePng(encoded);

    public byte[] CompileModel(RiggedModel model)
    {
        var rig = new RiggedModel3D(model);
        byte[] gltf;
        try { gltf = rig.Export(); }
        finally { rig.Free(); }
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(ModelMagic);
        writer.Write(ModelVersion);
        var looping = model.Animations.Where(clip => clip.Animation.Loop).Select(clip => clip.Name).ToArray();
        writer.Write(looping.Length);
        foreach (string name in looping) writer.Write(name);
        writer.Write(model.Surfaces.Count);
        foreach (var surface in model.Surfaces)
        {
            writer.Write((int)surface.Blend);
            writer.Write(surface.VertexColours); writer.Write(surface.TwoSided);
            writer.Write(surface.ColourMultiplier.X); writer.Write(surface.ColourMultiplier.Y);
            writer.Write(surface.ColourMultiplier.Z); writer.Write(surface.ColourMultiplier.W);
        }
        writer.Write(gltf.Length);
        writer.Write(gltf);
        return stream.ToArray();
    }

    /// <summary>
    /// Instantiates a compiled model. Geometry stays shared; mesh/material resources are independent
    /// so lighting and tinting one actor do not change another. The caller owns and frees the instance.
    /// The backend owns templates until ClearModels or Dispose, on the host's game thread.
    /// </summary>
    public Node3D InstantiateModel(string name, byte[] artifact)
    {
        if (!_models.TryGetValue(name, out var template))
        {
            using var stream = new MemoryStream(artifact, false);
            using var reader = new BinaryReader(stream);
            if (reader.ReadUInt32() != ModelMagic || reader.ReadInt32() != ModelVersion)
                throw new InvalidDataException("The compiled model is not a supported Godot asset.");
            int count = reader.ReadInt32();
            if (count < 0 || count > stream.Length - stream.Position)
                throw new InvalidDataException("The compiled model's animation metadata is damaged.");
            var looping = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < count; i++) looping.Add(reader.ReadString());
            int surfaces = reader.ReadInt32();
            if (surfaces < 0 || surfaces > (stream.Length - stream.Position) / 22)
                throw new InvalidDataException("The compiled model's material metadata is damaged.");
            var styles = new Dictionary<string, (RigBlend Blend, bool VertexColours, bool TwoSided, Color Multiplier)>(StringComparer.Ordinal);
            for (int i = 0; i < surfaces; i++)
            {
                var blend = (RigBlend)reader.ReadInt32();
                if (!Enum.IsDefined(blend)) throw new InvalidDataException("The compiled model's blend mode is damaged.");
                bool vertexColours = reader.ReadBoolean(), twoSided = reader.ReadBoolean();
                var multiplier = new Color(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                styles.Add(blend.ToString().ToLowerInvariant() + i.ToString(System.Globalization.CultureInfo.InvariantCulture), (blend, vertexColours, twoSided, multiplier));
            }
            int length = reader.ReadInt32();
            if (length <= 0 || length != stream.Length - stream.Position)
                throw new InvalidDataException("The compiled model's payload is damaged.");
            using var document = new GltfDocument();
            using var state = new GltfState();
            if (document.AppendFromBuffer(reader.ReadBytes(length), "", state) != Error.Ok || document.GenerateScene(state) is not Node3D scene)
                throw new InvalidDataException("The compiled model could not be read.");
            // glTF does not retain looping, blending or use of vertex colours. These are backend
            // artifact details: restore them here rather than asking games to repair Godot resources.
            foreach (var node in scene.FindChildren("*", "AnimationPlayer", true, false))
                foreach (var clip in ((AnimationPlayer)node).GetAnimationList())
                    ((AnimationPlayer)node).GetAnimation(clip).LoopMode = looping.Contains(clip.ToString())
                        ? Animation.LoopModeEnum.Linear : Animation.LoopModeEnum.None;
            foreach (var node in scene.FindChildren("*", "MeshInstance3D", true, false))
            {
                if (((MeshInstance3D)node).Mesh is not ArrayMesh mesh) continue;
                for (int surface = 0; surface < mesh.GetSurfaceCount(); surface++)
                {
                    if (mesh.SurfaceGetMaterial(surface) is not StandardMaterial3D material) continue;
                    if (!styles.TryGetValue(material.ResourceName, out var style))
                    {
                        scene.Free();
                        throw new InvalidDataException("The compiled model has unbound material metadata.");
                    }
                    material.Transparency = style.Blend == RigBlend.Opaque ? BaseMaterial3D.TransparencyEnum.AlphaScissor : BaseMaterial3D.TransparencyEnum.Alpha;
                    material.AlphaScissorThreshold = 0.5f;
                    material.BlendMode = style.Blend switch { RigBlend.Add => BaseMaterial3D.BlendModeEnum.Add, RigBlend.Subtract => BaseMaterial3D.BlendModeEnum.Sub, _ => BaseMaterial3D.BlendModeEnum.Mix };
                    material.DepthDrawMode = style.Blend == RigBlend.Opaque ? BaseMaterial3D.DepthDrawModeEnum.OpaqueOnly : BaseMaterial3D.DepthDrawModeEnum.Disabled;
                    material.CullMode = style.TwoSided ? BaseMaterial3D.CullModeEnum.Disabled : BaseMaterial3D.CullModeEnum.Back;
                    material.ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded;
                    material.TextureFilter = BaseMaterial3D.TextureFilterEnum.Nearest;
                    material.VertexColorUseAsAlbedo = style.VertexColours;
                    material.VertexColorIsSrgb = style.VertexColours;
                    material.AlbedoColor = style.Multiplier;
                }
            }
            _models[name] = template = scene;
        }
        var copy = (Node3D)template.Duplicate();
        foreach (var node in copy.FindChildren("*", "MeshInstance3D", true, false))
        {
            var instance = (MeshInstance3D)node;
            if (instance.Mesh is not ArrayMesh shared) continue;
            var mesh = (ArrayMesh)shared.Duplicate();
            for (int surface = 0; surface < mesh.GetSurfaceCount(); surface++)
                if (mesh.SurfaceGetMaterial(surface) is Material material) mesh.SurfaceSetMaterial(surface, (Material)material.Duplicate());
            instance.Mesh = mesh;
        }
        return copy;
    }

    public void ClearModels()
    {
        foreach (var model in _models.Values) model.Free();
        _models.Clear();
    }

    public void Dispose() => ClearModels();
}
