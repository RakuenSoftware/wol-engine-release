using System;
using Godot;
using Wol.Engine.World;

/// <summary>Polar placement around the motion destination: the actor sits at the destination plus the rotated radius,
/// recomputed when the destination or the placement changes and every motion tick, without integrating its motion;
/// clearing it restores integration. Fixed point uses round(one * sin) and floored products. Headless.</summary>
public static class PolarPlacementContracts
{
    public static void Run(Node host)
    {
        var field = new FieldScene(); host.AddChild(field); field.SetPhysicsProcess(false);
        try
        {
            using var document = Json.ParseString("""{"schema":1,"presentation_hz":30,"models":[],"objects":[{"id":0,"model":-1,"position":[0,0,0]}],"walkmeshes":[]}""").AsGodotDictionary();
            if (field.LoadField(document, new()) != Error.Ok || field.PrepareActorMotion("0") != Error.Ok) throw new InvalidOperationException("Cannot load the polar fixture.");
            var scale = new Vector3(1 / 64f, -1 / 64f, 1 / 64f);
            if (field.SetActorPolarPlacement("0", new(64, 512, 0, 4096, 4096, scale)) != Error.Unconfigured) throw new InvalidOperationException("A polar placement without a destination was accepted.");
            if (field.SetActorMotion("0", new ActorMotionUpdate(Velocity: new(1, 2, 3), Destination: new Vector3(2, 1, -1), CaptureDestination: true)) != Error.Ok) throw new InvalidOperationException("Cannot set the destination.");
            // Radius 64 at yaw 512/4096 (45 degrees): cos = sin = 2896; x = floor(2896 * 64 / 4096) = 45, z = floor(-2896 * 64 / 4096) = -46.
            if (field.SetActorPolarPlacement("0", new(64, 512, 0, 4096, 4096, scale)) != Error.Ok) throw new InvalidOperationException("Cannot place.");
            var expected = new Vector3(2 + 45 / 64f, 1, -1 - 46 / 64f);
            if (!field.Actors["0"].Position.IsEqualApprox(expected)) throw new InvalidOperationException($"Fixed-point placement differs: {field.Actors["0"].Position} vs {expected}.");
            // Roll 1024 (a quarter turn) points the radius along the source +Y, scene -Y here.
            field.SetActorPolarPlacement("0", new(64, 0, 1024, 4096, 4096, scale));
            if (!field.Actors["0"].Position.IsEqualApprox(new(2, 0, -1))) throw new InvalidOperationException("Roll did not lift the radius: " + field.Actors["0"].Position);
            // Ticks keep the placement (no integration of the velocity) and follow a moved destination.
            field.AdvanceActorMotion("0", 3);
            if (!field.Actors["0"].Position.IsEqualApprox(new(2, 0, -1))) throw new InvalidOperationException("A placed actor integrated its velocity.");
            field.SetActorMotion("0", new ActorMotionUpdate(Destination: new Vector3(0, 0, 0), CaptureDestination: true));
            if (!field.Actors["0"].Position.IsEqualApprox(new(0, -1, 0))) throw new InvalidOperationException("A moved destination did not re-place: " + field.Actors["0"].Position);
            // Floating point: the same placement without quantization.
            field.SetActorPolarPlacement("0", new(1, 2048, 0, 4096, 0, Vector3.One));
            if (!field.Actors["0"].Position.IsEqualApprox(new(-1, 0, 0))) throw new InvalidOperationException("Exact placement differs: " + field.Actors["0"].Position);
            if (field.SetActorPolarPlacement("0", new(1.5, 0, 0, 4096, 4096, Vector3.One)) != Error.InvalidParameter) throw new InvalidOperationException("A fractional fixed-point radius was accepted.");
            // Cleared, the motion integrates again.
            field.SetActorPolarPlacement("0", null); var before = field.Actors["0"].Position; field.AdvanceActorMotion("0", 1);
            if (field.Actors["0"].Position.IsEqualApprox(before)) throw new InvalidOperationException("A cleared placement kept the actor still.");
            GD.Print("WOL_POLAR_PLACEMENT_CONTRACTS_PASS fixed_point=1 roll=1 ticks_hold=1 destination_follow=1 exact=1 cleared=1");
        }
        finally { field.QueueFree(); }
    }
}
