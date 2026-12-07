using System;
using Godot;

namespace Wol.Engine.World;

public enum CameraChannel : byte { Heading, TargetHeading, Pitch, Distance, TargetDistance, TargetHeight, EyeHeight }
public enum CameraCurve : byte { Linear, Approach }

public sealed class CameraFitting
{
    public string[] Actors { get; init; } = [];
    public ulong? SelectionMask { get; set; }
    public bool Includes(int index)=>(uint)index<(uint)Actors.Length && (!SelectionMask.HasValue || (uint)index<64 && (SelectionMask.Value&(1UL<<index))!=0);
    public Vector2 ReferenceSize { get; init; }
    public float ReferenceDistance { get; init; }
    public float MinimumDistance { get; init; }
    public float Radius { get; init; }
    public float Azimuth { get; init; }
    public float Elevation { get; init; }
    public float ProjectionQuantum { get; init; }
    public float Quantum { get; init; }
    public float Response { get; init; }
    public bool VisibleOnly { get; init; } = true;
    public bool AllowEmpty { get; init; }
    public bool Snap;
}

/// <summary>One authored channel of a shot. <paramref name="period"/> is the number of ticks per curve step: an
/// approach closes 1/(duration/period) of the remaining distance per step, spread evenly over the step's ticks.
/// <paramref name="group"/> names the track for a frame-group camera wait.</summary>
public struct CameraChannelTrack(float start, float end, int tick, int duration, CameraCurve curve, float quantum, int period = 1, int group = 0)
{
    private readonly int _duration = Math.Max(1, duration), _period = Math.Max(1, period), _steps = Math.Max(1, duration / Math.Max(1, period));
    private float _step;
    public bool Active = true;
    public readonly int Group => group;
    public void Advance(ref float current, int now, bool paused=false)
    {
        if (!Active) return;
        if(paused) {tick++;return;}
        if (curve == CameraCurve.Approach)
        {
            if ((now - tick - 1) % _period == 0)
            {
                float step = (end - current) / _steps; if (quantum > 0) step = (int)(step / quantum) * quantum;
                Active = !Mathf.IsZeroApprox(step); _step = step / _period;
                if (!Active) { current = end; return; }
            }
            current += _step;
            // A one-step approach lands on its end with its first step.
            if (_steps == 1 && (now - tick) % _period == 0) Active = false;
        }
        else
        {
            float progress = Math.Min(1, (float)(now - tick) / _duration); current = Mathf.Lerp(start, end, progress);
            Active = progress < 1;
        }
    }
}

public struct CameraBinding
{
    public bool Active;
    public string? Actor, Other;
    public Vector3 Position, Start, Current, Step;
    public float Height;
    public int Tick, Duration, Period, Group;
    public bool Settled;
    public CameraCurve Curve;
}

/// <summary>Owns the authored shot's actual channels and bindings. A saved fit is an owner reference, not a cloned graph.</summary>
public sealed class CameraFraming
{
    public bool Active, HoldChannelsOnce;
    public Vector3 SavedEye, SavedTarget;
    public CameraFitting? SavedFit;
    public float Heading, TargetHeading, Pitch, Distance, TargetDistance, TargetHeight, EyeHeight;
    public CameraChannelTrack[] Tracks { get; } = new CameraChannelTrack[7];
    public CameraBinding[] Bindings { get; } = new CameraBinding[2];

    public ref float Channel(CameraChannel channel)
    {
        switch (channel)
        {
            case CameraChannel.Heading: return ref Heading;
            case CameraChannel.TargetHeading: return ref TargetHeading;
            case CameraChannel.Pitch: return ref Pitch;
            case CameraChannel.Distance: return ref Distance;
            case CameraChannel.TargetDistance: return ref TargetDistance;
            case CameraChannel.TargetHeight: return ref TargetHeight;
            case CameraChannel.EyeHeight: return ref EyeHeight;
            default: throw new ArgumentOutOfRangeException(nameof(channel));
        }
    }
    /// <summary>Whether a channel or binding of this group is still short of its goal.</summary>
    public bool Moving(int group)
    {
        if (!Active) return false;
        foreach (ref readonly var track in Tracks.AsSpan()) if (track.Active && track.Group == group) return true;
        foreach (ref readonly var binding in Bindings.AsSpan()) if (binding.Active && !binding.Settled && binding.Group == group) return true;
        return false;
    }
    public void Begin(Vector3 eye, Vector3 target, CameraFitting? fitting)
    {
        Reset(); Active = true; SavedEye = eye; SavedTarget = target; SavedFit = fitting;
        var direction = target - eye; Heading = TargetHeading = Mathf.Atan2(direction.X, direction.Z);
    }
    public void Reset()
    {
        Active = false; HoldChannelsOnce=false; SavedFit = null;
        Heading = TargetHeading = Pitch = Distance = TargetDistance = TargetHeight = EyeHeight = 0;
        Array.Clear(Tracks); Array.Clear(Bindings);
    }
}
