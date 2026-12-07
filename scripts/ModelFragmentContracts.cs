using System;
using Godot;
using Wol.Engine.World;

/// <summary>Model fragments: a model's primitives released with fixed-point launch speeds, angle velocities and gravity
/// keep the model's frame, move once per actor tick, outlive the model's drawing and leave after their lifetime; a
/// box-bounded body is reachable for the action button inside its box widened by InteractionBoxMargin. Headless.</summary>
public static class ModelFragmentContracts
{
    public static void Run(Node host)
    {
        var field = new FieldScene(); host.AddChild(field); field.SetPhysicsProcess(false);
        try
        {
            // One model of two triangles (a quad), each a fragment: centres (0,0,0) and (64,0,0) source units at 1/64.
            using var document = Json.ParseString("""{"schema":1,"presentation_hz":30,"objects":[{"id":0,"position":[0,0,0],"sprite":true},{"id":1,"model":0,"position":[2,0,0]},{"id":2,"position":[0,0,3],"sprite":true}],"walkmeshes":[{"vertices":[[-10,0,-10],[10,0,-10],[10,0,10],[-10,0,10]],"triangles":[{"vertices":[0,2,1]},{"vertices":[0,3,2]}]}],"models":[{"blocks":[{"groups":[{"texture":"","vertices":[[-0.25,0,0],[0.25,0,0],[0,0.5,0],[0.75,0,0],[1.25,0,0],[1,0.5,0]],"uv":[[0,0],[0,0],[0,0],[0,0],[0,0],[0,0]],"colors":[[1,1,1,1],[1,1,1,1],[1,1,1,1],[1,1,1,1],[1,1,1,1],[1,1,1,1]]}]}]}]}""").AsGodotDictionary();
            if (field.LoadField(document, new()) != Error.Ok) throw new InvalidOperationException("Cannot load the fragment fixture.");
            var speeds = new int[256]; var spins = new int[256]; Array.Fill(speeds, 64 << 16); Array.Fill(spins, 1024);
            var burst = new ModelFragmentBurst
            {
                Surfaces = [[0, 0, 0, 1, 1, 1]], Centres = [new(0, 0, 0), new(64, 0, 0)], Directions = [new(4096, 0, 0), new(0, -4096, 0)],
                Unit = new(1 / 64f, -1 / 64f, 1 / 64f), AngleScale = new(0, Mathf.Tau / 4096, 0), Gravity = 8 << 16, Lifetime = 2, Speeds = speeds, Spins = spins,
            };
            if (field.ReleaseModelFragments("0", burst, 1) != Error.Unconfigured) throw new InvalidOperationException("A body without a model released fragments.");
            if (field.ReleaseModelFragments("1", new ModelFragmentBurst { Surfaces = [[0, 0, 0]], Centres = [new(0, 0, 0)], Directions = [new(4096, 0, 0)], Unit = Vector3.One, AngleScale = Vector3.Zero, Speeds = speeds, Spins = spins }, 1) != Error.InvalidData) throw new InvalidOperationException("A burst that does not cover the mesh was accepted.");
            if (field.ReleaseModelFragments("1", burst, 1) != Error.Ok || field.ModelFragmentBursts.Count != 1) throw new InvalidOperationException("Cannot release fragments.");
            var fragments = field.ModelFragmentBursts[0];
            // The first drawing is the model itself, in the model's frame (actor at x = 2).
            var drawn = fragments.Mesh.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            if (!fragments.GlobalTransform.Origin.IsEqualApprox(new(2, 0, 0)) || !drawn[0].IsEqualApprox(new(-.25f, 0, 0)) || !drawn[3].IsEqualApprox(new(.75f, 0, 0))) throw new InvalidOperationException("The released fragments did not start as the model.");
            // One tick: speed 64 along +X for fragment 0 (one unit), along source -Y for fragment 1 (scene +Y); then gravity.
            field.AdvancePresentation();
            if (fragments.FragmentPosition(0) != new Vector3I(64, 0, 0) || fragments.FragmentPosition(1) != new Vector3I(64, -64, 0) || fragments.FragmentAngles(0) != new Vector3I(1024, 1024, 1024)) throw new InvalidOperationException($"Fragment step differs: {fragments.FragmentPosition(0)} {fragments.FragmentPosition(1)}.");
            drawn = fragments.Mesh.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            // A quarter turn about Y moves fragment 0's (-0.25,0,0) corner to (0,0,0.25) around its centre at (1,0,0).
            if (!drawn[0].IsEqualApprox(new(1, 0, .25f)) || !drawn[4].IsEqualApprox(new(1, 1, -.25f))) throw new InvalidOperationException($"Fragment drawing differs: {drawn[0]} {drawn[4]}.");
            field.AdvancePresentation();
            // Gravity 8 (source units) was added after the first step: fragment 1 now falls 64 - 8 = 56 more source units up.
            if (fragments.FragmentPosition(1) != new Vector3I(64, -120, 0)) throw new InvalidOperationException("Fragment gravity differs: " + fragments.FragmentPosition(1));
            field.AdvancePresentation();
            if (field.ModelFragmentBursts.Count != 0) throw new InvalidOperationException("Fragments outlived their lifetime.");
            // Talk reach: a box body 1 x 0.5 (half sizes) with margin 0.25 is reachable 1.22 units away along X, not 0.8 along Z.
            if (field.AttachPlayer("0", field.WalkmeshLayers[0], 0) != Error.Ok) throw new InvalidOperationException("Cannot attach the player.");
            field.ControlEnabled = true; field.InteractionTargets.Add("2", new(false, true, static () => true)); string requested = "";
            field.InteractionRequested += (actor, contact) => { if (!contact) requested = actor; };
            field.SetActorBounds("2", ActorBoundsShape.Box, 1, .5f, 1.5f);
            field.Actors["0"].Position = new(1.22f, 0, 3); field.RequestInteraction();
            if (requested != "") throw new InvalidOperationException("Without a box margin the radial reach applies.");
            field.InteractionBoxMargin = .25f; field.RequestInteraction();
            if (requested != "2") throw new InvalidOperationException("The widened box did not reach its body.");
            requested = ""; field.Actors["0"].Position = new(0, 0, 3.8f); field.RequestInteraction();
            if (requested != "") throw new InvalidOperationException("A point outside the widened box reached the body.");
            GD.Print("WOL_MODEL_FRAGMENT_CONTRACTS_PASS start_as_model=1 fixed_point_steps=1 rotation=1 gravity=1 lifetime=1 box_reach=1");
        }
        finally { field.QueueFree(); }
    }
}
