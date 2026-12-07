using System;
using Godot;
using Wol.Engine.Flow;

namespace Wol.Engine.World;

/// <summary>
/// How a camera move takes its time: a base shape, after the fraction is squared <see cref="Power"/> times (for a
/// negative power, its complement squared and mirrored).
/// </summary>
public readonly record struct CameraEase(CameraEaseShape Shape = CameraEaseShape.Linear, int Power = 0)
{
    public float Apply(float t)
    {
        for (int i = 0; i < Math.Abs(Power); i++) t = Power > 0 ? t * t : 1 - (1 - t) * (1 - t);
        return Shape switch
        {
            CameraEaseShape.Out => Mathf.Sin(t * Mathf.Pi / 2),
            CameraEaseShape.InOut => (1 - Mathf.Cos(t * Mathf.Pi)) / 2,
            CameraEaseShape.In => 1 - Mathf.Cos(t * Mathf.Pi / 2),
            _ => t,
        };
    }
}

/// <summary>A camera point's path. <see cref="Direction"/> forces an orbit's way round: 1 up the headings, -1 down, 0 the shorter.</summary>
public readonly record struct CameraPath(CameraPathKind Kind = CameraPathKind.Line, Vector3 Other = default, CameraEase Heading = default, CameraEase Distance = default,
    CameraEase Height = default, int Direction = 0, float Turn = 0, float DistanceScale = 1, float EndHeight = 0, string Actor = "", Node3D? Anchor = null, Vector3 Offset = default);
public enum CameraTrackKind : byte { Position, Scalar, Motion }
public record struct CameraPoint(Vector3 Start, Vector3 End);
public delegate void CameraCompletion(in PresentationReceipt receipt, bool interrupted);

/// <summary>One camera channel's actual transition state. Updated in place, with no command/property bag.</summary>
public struct CameraTrack
{
    public bool Active;
    public PresentationReceipt? Receipt;
    public CameraCompletion? Completed;
    public readonly CameraTrackKind Kind;
    private readonly Vector3 _start, _velocity;
    private Vector3 _end;
    /// <summary>Whether the track's end is the part's staged point as it stands each tick (a move a new stage retargets).</summary>
    public readonly bool FollowsStaged;
    private readonly float _scalarStart, _scalarEnd, _stopDistance;
    private readonly int _startTick, _duration;
    private readonly bool _angle;
    private float _distance;
    private readonly CameraEase _ease;
    public readonly CameraPath Path;

    public CameraTrack(Vector3 start, Vector3 end, int tick, int duration, CameraEase ease = default, CameraPath path = default, bool followsStaged = false)
    {
        Kind = CameraTrackKind.Position; _start = start; _end = end; _startTick = tick;
        _duration = Math.Max(1, duration); _ease = ease; Path = path; FollowsStaged = followsStaged; Active = true;
    }
    /// <summary>Moves a position track's end, keeping its start and its time.</summary>
    public void Retarget(Vector3 end) => _end = end;
    public CameraTrack(float start, float end, int tick, int duration, bool angle = false, CameraEase ease = default)
    {
        Kind = CameraTrackKind.Scalar; _scalarStart = start; _scalarEnd = end; _startTick = tick;
        _duration = Math.Max(1, duration); _angle = angle; _ease = ease; Active = true;
    }
    /// <summary>How far along the track is, 0 to 1, before its ease.</summary>
    public float Progress(int tick) => Math.Min(1, (float)(tick - _startTick) / _duration);
    public CameraTrack(Vector3 goal, Vector3 velocity, float distance, float stopDistance, int tick, int duration)
    {
        Kind = CameraTrackKind.Motion; _end = goal; _velocity = velocity; _distance = distance;
        _stopDistance = Math.Max(0, stopDistance); _startTick = tick; _duration = Math.Max(1, duration); Active = true;
    }
    public bool Advance(ref Vector3 point, int tick, double hz)
    {
        if (!Active) return false;
        if (Kind == CameraTrackKind.Scalar) throw new InvalidOperationException("A scalar camera track cannot change a position.");
        bool completed;
        if (Kind == CameraTrackKind.Motion)
        {
            if (!double.IsFinite(hz) || hz <= 0) throw new ArgumentOutOfRangeException(nameof(hz));
            completed = _distance <= _stopDistance;
            if (!completed) point += _velocity / (float)hz;
            float distance = point.DistanceTo(_end);
            completed |= distance <= _stopDistance || distance > _distance || tick - _startTick >= _duration;
            _distance = distance;
        }
        else
        {
            float ratio = Math.Min(1, (float)(tick - _startTick) / _duration);
            point = Place(ratio, point, default, default); completed = ratio >= 1;
        }
        if (completed) Active = false; return completed;
    }

    /// <summary>Advances a point along its path, with where the other camera point and the path's actor stand now.</summary>
    public bool Advance(ref Vector3 point, int tick, Vector3 other, Vector3 actor)
    {
        if (!Active) return false;
        if (Kind != CameraTrackKind.Position) throw new InvalidOperationException("Only a position camera track has a path.");
        float ratio = Math.Min(1, (float)(tick - _startTick) / _duration);
        point = Place(ratio, point, other, actor);
        if (ratio >= 1) { Active = false; return true; }
        return false;
    }

    private Vector3 Place(float t, Vector3 point, Vector3 other, Vector3 actor)
    {
        var path = Path;
        switch (path.Kind)
        {
            case CameraPathKind.Radius:
            {
                var direction = (_start.Lerp(_end, t) - path.Other).Normalized();
                float radius = Mathf.Lerp((_start - path.Other).Length(), (_end - path.Other).Length(), _ease.Apply(t));
                return path.Other + direction * radius;
            }
            case CameraPathKind.Orbit: case CameraPathKind.Turn:
            {
                var from = _start - path.Other;
                float startHeading = Mathf.Atan2(from.X, from.Z), startRadius = new Vector2(from.X, from.Z).Length(), endHeading, endRadius, endHeight;
                if (path.Kind == CameraPathKind.Orbit)
                {
                    var to = _end - path.Other;
                    endRadius = new Vector2(to.X, to.Z).Length(); endHeight = to.Y;
                    float delta = Mathf.PosMod(Mathf.Atan2(to.X, to.Z) - startHeading, Mathf.Tau);
                    if (path.Direction < 0) delta -= Mathf.Tau;
                    else if (path.Direction == 0 && delta > Mathf.Pi) delta -= Mathf.Tau;
                    if (Mathf.IsZeroApprox(delta) && path.Direction != 0) delta = path.Direction > 0 ? Mathf.Tau : -Mathf.Tau;
                    endHeading = startHeading + delta;
                }
                else
                {
                    endHeading = startHeading + path.Turn; endRadius = startRadius * path.DistanceScale; endHeight = path.EndHeight - path.Other.Y;
                }
                float heading = Mathf.Lerp(startHeading, endHeading, path.Heading.Apply(t));
                float distance = Mathf.Lerp(startRadius, endRadius, path.Distance.Apply(t));
                float height = Mathf.Lerp(from.Y, endHeight, path.Height.Apply(t));
                return path.Other + new Vector3(Mathf.Sin(heading) * distance, height, Mathf.Cos(heading) * distance);
            }
            case CameraPathKind.Follow: return other + (_start - path.Other);
            case CameraPathKind.Actor: return actor;
            default: return _start.Lerp(_end, _ease.Apply(t));
        }
    }
    public bool Advance(ref float value, int tick)
    {
        if (!Active) return false;
        if (Kind != CameraTrackKind.Scalar) throw new InvalidOperationException("A position camera track cannot change a scalar.");
        float ratio = Math.Min(1, (float)(tick - _startTick) / _duration), eased = _ease.Apply(ratio);
        value = _angle ? Mathf.LerpAngle(_scalarStart, _scalarEnd, eased) : Mathf.Lerp(_scalarStart, _scalarEnd, eased);
        if (ratio >= 1) { Active = false; return true; }
        return false;
    }
}
