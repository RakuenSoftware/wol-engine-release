using System;
using System.Collections.Generic;
using Godot;
using Wol.Engine.World;

namespace Wol.Engine.Contracts;

public partial class ModelRoundingContracts : Node
{
    public override void _Ready()
    {
        try
        {
            var field=new FieldScene();AddChild(field);field.SetProcess(false);field.SetPhysicsProcess(false);
            var source=new ArrayMesh();var vertices=new List<Vector3>();var uv=new List<Vector2>();
            for(int side=0;side<12;side++)
            {
                float a=side*Mathf.Tau/12,b=((side+1)%12)*Mathf.Tau/12;
                var left=new Vector3(Mathf.Cos(a)*1.5f,0,Mathf.Sin(a)*1.5f);var right=new Vector3(Mathf.Cos(b)*1.5f,0,Mathf.Sin(b)*1.5f);
                vertices.AddRange([new(0,3,0),left,right,Vector3.Zero,right,left]);
                uv.AddRange([new(.5f,0),new(0,1),new(1,1),new(.5f,.5f),new(1,1),new(0,1)]);
            }
            using var arrays=new Godot.Collections.Array();arrays.Resize((int)Mesh.ArrayType.Max);arrays[(int)Mesh.ArrayType.Vertex]=vertices.ToArray();arrays[(int)Mesh.ArrayType.TexUV]=uv.ToArray();
            source.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,arrays);var material=new StandardMaterial3D();source.SurfaceSetMaterial(0,material);field.ModelMeshes.Add(source);
            var actor=new Node3D();field.AddChild(actor);field.Actors.Add("building",actor);
            if(field.SetModel("building",0)!=Error.Ok || field.RoundModel(0)!=Error.Ok)throw new Exception("Static architecture rounding failed.");
            var displayed=(ArrayMesh)actor.GetNode<MeshInstance3D>("Model").Mesh;
            if(displayed==source || field.ModelMeshes[0]!=source || displayed.SurfaceGetMaterial(0)!=material)throw new Exception("Source mesh or original material ownership changed.");
            using var generated=displayed.SurfaceGetArrays(0);var rounded=generated[(int)Mesh.ArrayType.Vertex].AsVector3Array();float peak=float.NegativeInfinity;
            foreach(var point in rounded) {peak=Math.Max(peak,point.Y);if(point.Y<-.00001f || !point.IsFinite())throw new Exception("Rounding moved the ground boundary or produced nonfinite geometry.");}
            if(peak>2.91f || peak<2.79f)throw new Exception("The roof tip was not softened within its total displacement budget: "+peak);
            if(rounded.Length!=vertices.Count*16)throw new Exception("Subdivision lost source faces.");
            using var unchanged=source.SurfaceGetArrays(0);
            if(!unchanged[(int)Mesh.ArrayType.Vertex].AsVector3Array().AsSpan().SequenceEqual(vertices.ToArray()))throw new Exception("Original vertex buffers were modified.");
            var held=displayed.GetInstanceId();field.RoundModel(0);
            if(actor.GetNode<MeshInstance3D>("Model").Mesh.GetInstanceId()!=held || field.RoundModel(0,strength:float.NaN)!=Error.InvalidParameter || actor.GetNode<MeshInstance3D>("Model").Mesh.GetInstanceId()!=held)throw new Exception("Prepared geometry was rebuilt or changed after invalid input.");
            var second=new Node3D();field.AddChild(second);field.Actors.Add("second",second);field.SetModel("second",0);
            if(second.GetNode<MeshInstance3D>("Model").Mesh!=displayed)throw new Exception("Repeated building instances do not share the prepared mesh.");
            field.RoundModel(0,0);
            if(actor.GetNode<MeshInstance3D>("Model").Mesh!=source || second.GetNode<MeshInstance3D>("Model").Mesh!=source)throw new Exception("Original presentation did not restore for every instance.");
            var cylinder=new ArrayMesh();var cylinderVertices=new List<Vector3>();
            for(int side=0;side<6;side++)
            {
                float a=side*Mathf.Tau/6,b=((side+1)%6)*Mathf.Tau/6;
                var left=new Vector3(Mathf.Cos(a),0,Mathf.Sin(a));var right=new Vector3(Mathf.Cos(b),0,Mathf.Sin(b));
                cylinderVertices.AddRange([left,right,left+Vector3.Up*1.5f,right,right+Vector3.Up*1.5f,left+Vector3.Up*1.5f, left+Vector3.Up*1.5f,right+Vector3.Up*1.5f,left, right+Vector3.Up*1.5f,right,left]);
            }
            using var cylinderArrays=new Godot.Collections.Array();cylinderArrays.Resize((int)Mesh.ArrayType.Max);cylinderArrays[(int)Mesh.ArrayType.Vertex]=cylinderVertices.ToArray();cylinder.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,cylinderArrays);
            using var collapsed=new Godot.Collections.Array();collapsed.Resize((int)Mesh.ArrayType.Max);collapsed[(int)Mesh.ArrayType.Vertex]=new Vector3[]{Vector3.Zero,Vector3.Zero,Vector3.Zero};cylinder.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,collapsed);field.ModelMeshes.Add(cylinder);
            var pipe=new Node3D();field.AddChild(pipe);field.Actors.Add("pipe",pipe);field.SetModel("pipe",1);
            if(field.RoundModel(1,subdivisions:3,strength:0,roundCircles:true)!=Error.Ok)throw new Exception("Circular profile refinement failed.");
            var circular=(ArrayMesh)pipe.GetNode<MeshInstance3D>("Model").Mesh;
            if(circular.GetSurfaceCount()!=2)throw new Exception("A collapsed authored material surface was lost.");
            if(circular==cylinder)throw new Exception("The open hexagonal pipe rim was not detected.");
            using var circularArrays=circular.SurfaceGetArrays(0);var rim=new HashSet<Vector3>();
            foreach(var point in circularArrays[(int)Mesh.ArrayType.Vertex].AsVector3Array())
            {
                if(Math.Abs(new Vector2(point.X,point.Z).Length()-1)>.0001f)throw new Exception("A cylinder cross-section shrank or retained hexagonal chords.");
                if(Math.Abs(point.Y)<.00001f || Math.Abs(point.Y-1.5f)<.00001f)rim.Add(point);
            }
            if(rim.Count!=96)throw new Exception("Six-sided rims did not become 48-sided circles: "+rim.Count);
            using var sourceCylinder=cylinder.SurfaceGetArrays(0);if(!sourceCylinder[(int)Mesh.ArrayType.Vertex].AsVector3Array().AsSpan().SequenceEqual(cylinderVertices.ToArray()))throw new Exception("Circular refinement edited source geometry.");
            GD.Print("MODEL_CIRCLE_PASS original_sides=6 display_sides=48 circumradius=1 open_rims=2 circular_sides=1 source_buffers_unchanged=1");
            GD.Print("MODEL_ROUNDING_PASS roof_tip=",peak," bounded=1 ground_boundary=1 original_buffers=1 original_material=1 shared_instances=1 idempotent=1 invalid_preserves=1 reversible=1");GetTree().Quit();
        }
        catch(Exception error){GD.PushError(error.ToString());GetTree().Quit(1);}
    }
}
