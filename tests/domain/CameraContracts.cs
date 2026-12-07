using System;
using Godot;
using Wol.Engine.World;

namespace Wol.Engine.DomainContracts;

internal static class CameraContracts
{
    public static void Run()
    {
        var point = Vector3.Zero; var track = new CameraTrack(Vector3.Zero, new Vector3(6, 12, -6), 0, 6);
        for (int tick = 0; tick <= 6; tick++)
        {
            bool completed = track.Advance(ref point, tick, 30);
            if (point.DistanceTo(new(tick, tick * 2, -tick)) > .00001f || completed != (tick == 6)) throw new Exception("A camera key position or completion tick was skipped.");
        }
        var endpoint = point;
        if (track.Advance(ref point, 99, 30) || point != endpoint) throw new Exception("A retired camera track advanced again.");
        foreach (int hz in new[] { 30, 60, 120, 240 })
        {
            point = Vector3.Zero; track = new(new Vector3(30, 0, 0), new Vector3(30, 0, 0), 30, .001f, 0, hz + 1);
            for (int tick = 1; tick <= hz; tick++) track.Advance(ref point, tick, hz);
            if (Math.Abs(point.X - 30) > .001 || track.Active) throw new Exception("Camera velocity depends on presentation frequency.");
        }
        point = Vector3.Zero; track = new(new Vector3(10, 0, 0), Vector3.Zero, 10, 0, 0, 3);
        for (int tick = 1; tick <= 3; tick++) if (track.Advance(ref point, tick, 30) != (tick == 3)) throw new Exception("Motion timeout changed.");
        float angle = 3.1f; track = new(3.1f, -3.1f, 0, 4, true);
        for (int tick = 1; tick <= 4; tick++)
        {
            float previous = angle; track.Advance(ref angle, tick);
            if (angle < previous || angle - previous > .03f) throw new Exception("Camera orbit took the long rotation.");
        }
        for (int i = 0; i < 32; i++)
        {
            point = Vector3.Zero; track = new(Vector3.Zero, Vector3.One, 0, 6); for (int tick = 0; tick <= 6; tick++) track.Advance(ref point, tick, 30);
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10000; i++)
        {
            point = Vector3.Zero; track = new(Vector3.Zero, Vector3.One, 0, 6); for (int tick = 0; tick <= 6; tick++) track.Advance(ref point, tick, 30);
        }
        long bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
        if (bytes != 0) throw new Exception("Camera transition execution allocates.");
        // Independent fixed-point expectations from updateCameraInterpolationSub2:
        // arithmetic shifts for coordinates/differences; truncating division for the step.
        int responseCases = 0;
        foreach (int rate in new[] { 1, 2, 12, 255, 65535 })
        foreach (int start in new[] { -6553600, -65537, -1, 0, 1, 65537, 6553600 })
        foreach (int goal in new[] { -6547047, -65537, -1, 0, 1, 65537, 6547047 })
        {
            int exact = start; var response = new CameraResponse(rate, 1.0 / 64, 16, true);
            point = new(start / 4194304f, -start / 4194304f, start / 4194304f);
            var destination = new Vector3(goal / 4194304f, -goal / 4194304f, goal / 4194304f);
            for (int tick = 0; tick < 16; tick++)
            {
                int delta = unchecked(goal - exact), difference = delta >> 16;
                if ((exact >> 16) != (goal >> 16) && unchecked(difference * difference) >= unchecked(rate * rate)) exact = unchecked(exact + (int)((long)delta / rate));
                response.Advance(ref point, destination);
                var expected = new Vector3(exact / 4194304f, -exact / 4194304f, exact / 4194304f);
                if (point.DistanceTo(expected) > 1f / 1048576) throw new Exception("Quantized source camera response lost its division, sign or dead zone.");
                responseCases++;
            }
        }
        var signedResponse = new CameraResponse(-1,1.0/64); point=Vector3.Zero;
        signedResponse.Advance(ref point,new(3,0,0));
        if (point.X != -3) throw new Exception("A signed source camera divisor was clamped.");
        var settle = new CameraResponse(12, 1.0 / 64); point = Vector3.Zero;
        settle.Advance(ref point, new(11f/64, 0, 0));
        if (point != Vector3.Zero) throw new Exception("Camera response snapped within the source dead zone.");
        settle.Advance(ref point, new(12f/64, 0, 0));
        if (point.X != 1f/64) throw new Exception("Camera response skipped the exact threshold.");
        allocated = GC.GetAllocatedBytesForCurrentThread();
        for (int repeat = 0; repeat < 10000; repeat++) { point = Vector3.Zero; for (int tick = 0; tick < 30; tick++) settle.Advance(ref point, Vector3.One); }
        long responseBytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
        if (responseBytes != 0) throw new Exception("Source camera response allocates.");
        Console.WriteLine($"TYPED_CAMERA_RESPONSE_PASS runtime_bytes={responseBytes} source_cases={responseCases} threshold=1 no_snap=1 inverted_y=1 fixed_point_division=1");
        var fitting = new CameraFitting { Actors = new[] { "fei" }, Response = 1 };
        var framing = new CameraFraming(); framing.Begin(new(0, 0, 16), Vector3.Zero, fitting);
        if (!ReferenceEquals(framing.SavedFit, fitting)) throw new Exception("Shot capture cloned its fitting owner.");
        framing.Tracks[(int)CameraChannel.Distance] = new(0, 1, 0, 4, CameraCurve.Approach, .25f);
        framing.Tracks[(int)CameraChannel.Distance].Advance(ref framing.Distance, 1);
        if (framing.Distance != .25f) throw new Exception("Quantized approach changed its first step.");
        framing.Tracks[(int)CameraChannel.Distance].Advance(ref framing.Distance, 2);
        if (framing.Distance != 1 || framing.Tracks[(int)CameraChannel.Distance].Active) throw new Exception("A quantized approach did not finish at its endpoint.");
        for (int i = 0; i < 32; i++) { framing.Begin(new(0, 0, 16), Vector3.Zero, fitting); framing.Reset(); }
        allocated = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10000; i++)
        {
            framing.Begin(new(0, 0, 16), Vector3.Zero, fitting);
            framing.Tracks[(int)CameraChannel.Heading] = new(0, 1, 0, 4, CameraCurve.Linear, 0);
            for (int tick = 0; tick <= 4; tick++) framing.Tracks[(int)CameraChannel.Heading].Advance(ref framing.Channel(CameraChannel.Heading), tick);
            if (framing.Heading != 1) throw new Exception("A typed channel lost its bound field.");
            framing.Reset();
        }
        long framingBytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
        if (framingBytes != 0 || framing.Active || framing.SavedFit != null) throw new Exception("Shot/channel execution allocates or retains a retired fitting owner.");
        Console.WriteLine($"TYPED_CAMERA_CONTRACTS_PASS runtime_bytes={bytes} exact_keys=1 velocity_30_60_120_240=1 timeout=1 shortest_rotation=1");
        Console.WriteLine($"TYPED_CAMERA_FRAMING_PASS runtime_bytes={framingBytes} captured_owner_reference=1 bound_channels=1 quantized_approach=1 retirement=1");
    }
}
