using System;
using Godot;
using Wol.Engine.World;

/// <summary>Particle emission draws: with <see cref="FieldScene.ParticleRandomSource"/> set every draw comes from it, a
/// particle born takes its rotation (with RandomRotation), start range (not in "circle" mode), angle and end range in that
/// order; <see cref="FieldScene.ParticlesSuspended"/> stops aging, emission and drawing until it is cleared.</summary>
public static class ParticleSourceContracts
{
    public static void Run(Node host)
    {
        var field = new FieldScene(); host.AddChild(field); field.SetPhysicsProcess(false);
        try
        {
            using var document = Json.ParseString("""{"schema":1,"presentation_hz":30,"models":[],"walkmeshes":[],"objects":[{"id":0,"sprite":true,"position":[0,0,0]}]}""").AsGodotDictionary();
            if (field.LoadField(document, new()) != Error.Ok) throw new InvalidOperationException("The particle fixture did not load.");
            using var image = Image.CreateEmpty(1, 1, false, Image.Format.Rgba8); image.Fill(Colors.White);
            field.ParticleShapes["0"] = new(ImageTexture.CreateFromImage(image), Vector2.One, Vector2.Zero, false);
            int draws = 0; field.ParticleRandomSource = () => { draws++; return .25f; };
            if (field.PrepareParticles(new[] { 4, 2, 0, 0, 0, 0, 0, 0 }, groups: 1) != Error.Ok) throw new InvalidOperationException("Particles did not prepare.");
            field.SelectParticleBank(0, 4, 0, 1); field.CurrentParticleBank.Shape = "0"; field.CurrentParticleBank.EndDelay = 100; field.CurrentParticleBank.RandomRotation = true;
            field.SelectParticleBank(1, 2, 0, 1); field.CurrentParticleBank.Shape = "0"; field.CurrentParticleBank.EndDelay = 100; field.CurrentParticleBank.RangeMode = "circle";
            field.ParticlesSuspended = true;
            if (field.StartParticles("0") != Error.Ok) throw new InvalidOperationException("Particles did not start.");
            for (int tick = 0; tick < 3; tick++) field.AdvancePresentation();
            if (draws != 0) throw new InvalidOperationException($"Suspended particles drew {draws} values.");
            field.ParticlesSuspended = false; field.AdvancePresentation();
            // Bank 0: 4 particles x (rotation, start range, angle, end range); bank 1: 2 x (angle, end range).
            if (draws != 4 * 4 + 2 * 2) throw new InvalidOperationException($"Emission drew {draws} values, not 20.");
            field.AdvancePresentation();
            if (draws != 20) throw new InvalidOperationException($"Emission drew again after its one tick ({draws}).");
            GD.Print("WOL_PARTICLE_SOURCE_CONTRACTS_PASS draws_per_particle=4/2 suspended_no_draws=1 one_emission_tick=1");
        }
        finally { field.QueueFree(); }
    }
}
