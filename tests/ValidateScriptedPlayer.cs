using System;
using Godot;
using Wol.Engine.World;

namespace Wol.Engine.Validation;

public partial class ValidateScriptedPlayer : Node
{
    public override void _Ready()
    {
        try
        {
            var field=new FieldScene();AddChild(field);field.SetPhysicsProcess(false);field.SetProcess(false);
            var actor=new Node3D { Position=new(20,4,20) };field.AddChild(actor);field.Actors.Add("player",actor);
            var surface=new WalkSurface([new(0,0,0),new(10,0,0),new(0,0,10)],[new([0,1,2],[-1,-1,-1],true,0,false,0,[])]);
            if(field.AttachPlayer("player",surface)!=Error.InvalidData)throw new Exception("Strict attachment accepted an off-mesh position.");
            if(field.AttachPlayer("player",surface,requireSurface:false)!=Error.Ok || field.PlayerId!="player" || field.PlayerTriangle!=-1 || actor.Position!=new Vector3(20,4,20))throw new Exception("Scripted attachment moved or rejected the authored position.");
            field.SetActorPosition("player",new(2,4,2));
            if(field.AttachPlayer("player",surface)!=Error.Ok || field.PlayerTriangle!=0 || actor.Position!=new Vector3(2,0,2))throw new Exception("A subsequent surface placement did not recover normal attachment.");
            GD.Print("WOL_SCRIPTED_PLAYER_PASS strict_rejection=1 authored_offmesh_position=1 surface_reentry=1");
            GetTree().Quit();
        }
        catch(Exception error) {GD.PushError(error.ToString());GetTree().Quit(1);}
    }
}
