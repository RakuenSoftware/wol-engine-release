using System;
using Godot;
using Wol.Engine.World;

/// <summary>Actor shadows lie on the walk surface below their actor, raised or airborne, and stay at the feet off it.</summary>
public static class ShadowContracts
{
    public static void Run(Node host)
    {
        var field = new FieldScene(); host.AddChild(field); field.SetPhysicsProcess(false);
        using (var geometry = Json.ParseString("""{"schema":1,"presentation_hz":30,"models":[],"objects":[{"id":0,"position":[0,0,0],"sprite":true}],"walkmeshes":[{"vertices":[[-10,1,-10],[10,1,-10],[10,1,10],[-10,1,10]],"triangles":[{"vertices":[0,2,1]},{"vertices":[0,3,2]}]}]}""").AsGodotDictionary())
        using (var textures = new Godot.Collections.Dictionary())
            if (field.LoadField(geometry, textures) != Error.Ok) throw new InvalidOperationException("Shadow geometry did not load.");
        field.ShadowTexture = ImageTexture.CreateFromImage(Image.CreateEmpty(4, 4, false, Image.Format.Rgba8)); field.ShadowSize = new(.75f, .75f);
        if (field.PrepareActorShadow("0") != Error.Ok || field.SetActorShadowVisible("0", true) != Error.Ok) throw new InvalidOperationException("The actor shadow was not prepared.");
        var actor = field.Actors["0"]; var shadow = actor.GetNode<MeshInstance3D>("Shadow"); field.ActorWalkmeshes["0"] = 0;
        actor.Position = new(2, 4, 3); actor.Scale = new(2, 2, 2); field.AdvancePresentation();
        if (!Mathf.IsEqualApprox(actor.Position.Y + shadow.Position.Y * 2, 1.01f, .0001f)) throw new InvalidOperationException("An airborne actor's shadow left the walk surface.");
        actor.Position = new(40, 4, 3); field.AdvancePresentation();
        if (!Mathf.IsEqualApprox(shadow.Position.Y, .005f, .0001f)) throw new InvalidOperationException("A shadow without a surface below left the actor's feet.");
        field.QueueFree();
        GD.Print("WOL_SHADOW_CONTRACTS_PASS");
    }
}
