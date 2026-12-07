using System;
using Godot;
using Wol.Engine.World;

/// <summary>Model depth cue: opted-in model surfaces ("depth_cue" groups) draw texel x lerp(near, far, clamp(bias + scale /
/// depth)) once <see cref="FieldScene.SetModelDepthCue"/> sets a cue (vertex colours replaced, albedo, blend kept); a
/// model's prepared material copies take it too, and clearing it gives every surface its standard material back.</summary>
public static class DepthCueContracts
{
    public static void Run(Node host)
    {
        var field = new FieldScene(); host.AddChild(field); field.SetPhysicsProcess(false);
        try
        {
            using var document = Json.ParseString("""
                {"schema":1,"presentation_hz":30,"walkmeshes":[],
                 "models":[{"blocks":[{"groups":[
                   {"texture":"t","depth_cue":true,"vertices":[0,0,0, 1,0,0, 0,1,0],"uv":[0,0, 1,0, 0,1],"colors":[1,1,1,1, 1,1,1,1, 1,1,1,1]},
                   {"texture":"t","blend":"add","opacity":0.25,"depth_cue":true,"vertices":[0,0,1, 1,0,1, 0,1,1],"uv":[0,0, 1,0, 0,1],"colors":[1,1,1,1, 1,1,1,1, 1,1,1,1]},
                   {"texture":"t","vertices":[0,0,2, 1,0,2, 0,1,2],"uv":[0,0, 1,0, 0,1],"colors":[1,1,1,1, 1,1,1,1, 1,1,1,1]}]}]}],
                 "objects":[{"id":0,"model":0,"position":[0,0,0]},{"id":1,"model":0,"position":[2,0,0]}]}
                """).AsGodotDictionary();
            using var image = Image.CreateEmpty(1, 1, false, Image.Format.Rgba8); image.Fill(Colors.White);
            var textures = new Godot.Collections.Dictionary { ["t"] = ImageTexture.CreateFromImage(image) };
            if (field.LoadField(document, textures) != Error.Ok) throw new InvalidOperationException("The depth cue fixture did not load.");
            var cue = new ModelDepthCue(new Color(.5f, .25f, 1), new Color(1.5f, 0, 2), -.25f, 3);
            if (field.SetModelDepthCue(new ModelDepthCue(new Color(float.NaN, 0, 0), Colors.White, 0, 0)) != Error.InvalidParameter) throw new InvalidOperationException("A cue with a non-finite colour was taken.");
            if (field.SetModelDepthCue(cue) != Error.Ok) throw new InvalidOperationException("The cue was refused.");
            // Two objects x two opted-in surfaces; the third surface keeps its standard material.
            if (field.DepthCuedSurfaces != 4) throw new InvalidOperationException($"{field.DepthCuedSurfaces} surfaces cued, not 4.");
            var view = (MeshInstance3D)field.Actors["0"].GetChild(0);
            if (view.GetSurfaceOverrideMaterial(0) is not ShaderMaterial cued || view.GetSurfaceOverrideMaterial(2) != null) throw new InvalidOperationException("The opted-in surface is not drawn by the cue, or the other one is.");
            if ((Vector3)cued.GetShaderParameter("cue_near") != new Vector3(.5f, .25f, 1) || (Vector3)cued.GetShaderParameter("cue_far") != new Vector3(1.5f, 0, 2) || (float)cued.GetShaderParameter("cue_bias") != -.25f || (float)cued.GetShaderParameter("cue_scale") != 3)
                throw new InvalidOperationException("The cue's colours, bias or scale did not reach the surface.");
            if (cued.Shader.GetShaderUniformList().Count < 9) throw new InvalidOperationException($"The cue shader did not compile ({cued.Shader.GetShaderUniformList().Count} uniforms).");
            if (!cued.Shader.Code.Contains("floor(texel5*colour/128.0)") || cued.Shader.Code.Contains("COLOR")) throw new InvalidOperationException("The cue does not multiply the texel, or keeps the vertex colours.");
            var added = (ShaderMaterial)view.GetSurfaceOverrideMaterial(1);
            if (!added.Shader.Code.Contains("blend_add") || ((Color)added.GetShaderParameter("albedo")).A != .25f) throw new InvalidOperationException("The cued add surface lost its blend or its opacity.");
            // A model style prepared under the cue: its own copies take the cue again.
            if (field.PrepareModelStyle("1", out var styled) != Error.Ok || styled == null) throw new InvalidOperationException("The model style did not prepare under the cue.");
            field._Process(0);
            if (styled.GetSurfaceOverrideMaterial(0) is not ShaderMaterial || field.DepthCuedSurfaces != 4) throw new InvalidOperationException("The prepared copies are not cued.");
            if (field.SetModelDepthCue(null) != Error.Ok || field.DepthCuedSurfaces != 0 || view.GetSurfaceOverrideMaterial(0) != null || styled.GetSurfaceOverrideMaterial(0) is not StandardMaterial3D)
                throw new InvalidOperationException("Clearing the cue did not give the surfaces their materials back.");
            GD.Print("WOL_DEPTH_CUE_CONTRACTS_PASS cued=4 multiplicative=1 vertex_colours_replaced=1 blend_kept=1 copies_cued=1 cleared=1");
        }
        finally { field.QueueFree(); }
    }
}
