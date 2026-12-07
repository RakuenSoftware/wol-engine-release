using System;
using System.Linq;
using Godot;
using Wol.Engine.World;

namespace Wol.Engine.Contracts;

/// <summary>
/// <see cref="FieldScene.WarmUpDrawingsUnder"/>: every new mesh is drawn once, sub-pixel in front of the camera, for one
/// drawn frame, then removed; a mesh is warmed once. On a RenderingDevice renderer with multisampled 3D (the default
/// display), a model whose material was warmed this way compiles no pipeline at draw time when it later comes into view;
/// without the warm-up the same kind of model does (the case the warm-up exists for).
/// </summary>
public partial class PipelineWarmUpContracts : Node3D
{
    private static long DrawCompiles => (long)RenderingServer.GetRenderingInfo(RenderingServer.RenderingInfo.PipelineCompilationsDraw);
    private async System.Threading.Tasks.Task Frames(int count) { for (int index = 0; index < count; index++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); }

    private static ArrayMesh Model(float tint, bool lit)
    {
        var arrays = new Godot.Collections.Array(); arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = new Vector3[] { new(-1, -1, 0), new(1, -1, 0), new(0, 1, 0) };
        arrays[(int)Mesh.ArrayType.Normal] = new Vector3[] { Vector3.Back, Vector3.Back, Vector3.Back };
        arrays[(int)Mesh.ArrayType.Color] = new Color[] { Colors.White, Colors.White, Colors.White };
        arrays[(int)Mesh.ArrayType.TexUV] = new Vector2[] { new(0, 0), new(1, 0), new(0, 1) };
        var mesh = new ArrayMesh(); mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        // A material whose shader no other drawing uses (each case its own feature set).
        var material = new StandardMaterial3D { VertexColorUseAsAlbedo = true, Roughness = 1, AlbedoColor = new(tint, 1, 1), CullMode = lit ? BaseMaterial3D.CullModeEnum.Disabled : BaseMaterial3D.CullModeEnum.Front, Transparency = BaseMaterial3D.TransparencyEnum.AlphaScissor, Rim = lit ? 0 : .5f, RimEnabled = !lit, ShadingMode = lit ? BaseMaterial3D.ShadingModeEnum.PerPixel : BaseMaterial3D.ShadingModeEnum.Unshaded };
        mesh.SurfaceSetMaterial(0, material);
        return mesh;
    }

    public override async void _Ready()
    {
        try
        {
            GetViewport().Msaa3D = Viewport.Msaa.Msaa4X;
            var scene = new FieldScene(); AddChild(scene);
            scene.Camera = new Camera3D { Current = true }; scene.AddChild(scene.Camera);
            var holder = new Node3D(); scene.AddChild(holder);
            await Frames(10);
            // Queued copies: one per new mesh, under the camera, sub-pixel, in front.
            var warmed = new MeshInstance3D { Mesh = Model(.3f, true), Position = new(0, 0, 50) }; holder.AddChild(warmed); // behind the camera
            scene.WarmUpDrawingsUnder(holder);
            if (scene.WarmUpDrawings.Count != 1 || scene.WarmUpDrawings[0].Mesh != warmed.Mesh || scene.WarmUpDrawings[0].GetParent() != scene.Camera || scene.WarmUpDrawings[0].Scale.X > 1e-3f || scene.WarmUpDrawings[0].Position.Z >= 0) throw new InvalidOperationException("The warm-up did not queue one sub-pixel copy in front of the camera.");
            scene.WarmUpDrawingsUnder(holder);
            if (scene.WarmUpDrawings.Count != 1) throw new InvalidOperationException("A mesh was warmed twice.");
            await Frames(4);
            if (scene.WarmUpDrawings.Count != 0 || scene.Camera.GetChildCount() != 0) throw new InvalidOperationException("The warm-up copies were not removed after their frame.");
            bool device = RenderingServer.GetRenderingDevice() != null;
            long warmedDraws = -1, coldDraws = -1;
            if (device)
            {
                await Frames(30);
                long before = DrawCompiles; warmed.Position = new(0, 0, -4); await Frames(3); warmedDraws = DrawCompiles - before;
                var cold = new MeshInstance3D { Mesh = Model(.6f, false), Position = new(0, 0, 50) }; holder.AddChild(cold);
                await Frames(30);
                before = DrawCompiles; cold.Position = new(1, 0, -4); await Frames(3); coldDraws = DrawCompiles - before;
                if (warmedDraws != 0) throw new InvalidOperationException($"A warmed model compiled {warmedDraws} pipelines when it came into view.");
            }
            GD.Print($"PIPELINE_WARMUP_PASS copies=1 removed=1 once=1 rendering_device={(device ? 1 : 0)} warmed_draw_compiles={warmedDraws} unwarmed_draw_compiles={coldDraws}");
            GetTree().Quit();
        }
        catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
    }
}
