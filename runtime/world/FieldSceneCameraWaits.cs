using System;
using System.Collections.Generic;
using Godot;
using Wol.Engine.Flow;

namespace Wol.Engine.World;

public partial class FieldScene
{
    private readonly record struct CameraWait(PresentationReceipt Receipt, CameraPart[] Components, double FitTolerance, bool ActorClock, CameraCompletion Completed, int FrameGroup = -1, int Period = 1, int Tick = 0);
    private readonly List<CameraWait> _cameraWaits = new();
    private readonly Dictionary<PresentationReceipt, int> _cameraWaitAddresses = new();
    private readonly Queue<PresentationReceipt> _cameraWaitCompletions = new();
    public int CameraWaitCount => _cameraWaits.Count;

    public void PrepareCameraWaits(int capacity = 32)
    {
        if (capacity is < 1 or > 1024 || _cameraWaits.Count != 0 || _cameraWaitCompletions.Count != 0) throw new InvalidOperationException("Prepare camera waits before starting scene events.");
        _cameraWaits.EnsureCapacity(capacity); _cameraWaitAddresses.EnsureCapacity(capacity); _cameraWaitCompletions.EnsureCapacity(capacity);
    }
    /// <remarks>A non-negative <paramref name="frameGroup"/> also waits for the authored shot's channels and bindings of that group.
    /// The shot is sampled once per <paramref name="period"/> ticks, first one period after this call, so a group with nothing
    /// in motion still takes one period.</remarks>
    public Error WaitForCamera(CameraPart[] components, in PresentationReceipt receipt, CameraCompletion completed, double fitTolerance = -1, bool actorClock = false, int frameGroup = -1, int period = 1)
    {
        ArgumentNullException.ThrowIfNull(completed);
        if (!receipt.Awaited || components == null || _cameraWaitAddresses.ContainsKey(receipt) || period < 1 || frameGroup < -1 ||
            fitTolerance != -1 && (!double.IsFinite(fitTolerance) || fitTolerance <= 0 || fitTolerance > float.MaxValue)) return Error.InvalidData;
        foreach (var component in components) if ((uint)component>(uint)CameraPart.Projection) return Error.InvalidData;
        if (_cameraWaits.Count == _cameraWaits.Capacity) return Error.OutOfMemory;
        _cameraWaitAddresses.Add(receipt, _cameraWaits.Count); _cameraWaits.Add(new(receipt, components, fitTolerance, actorClock, completed, frameGroup, period, PresentationTick));
        return Error.Ok;
    }
    public bool CancelCameraWait(in PresentationReceipt receipt)
    {
        if (!_cameraWaitAddresses.Remove(receipt, out int index)) return false;
        _cameraWaits.RemoveAt(index);
        for (int moved = index; moved < _cameraWaits.Count; moved++) _cameraWaitAddresses[_cameraWaits[moved].Receipt] = moved;
        return true;
    }
    private void AdvanceCameraWaits(bool advanceActors)
    {
        // Only convergence subscriptions are inspected here. Commands and event programs are never scanned or copied.
        foreach (var wait in _cameraWaits)
        {
            if (wait.ActorClock && !advanceActors) continue;
            bool ready = true;
            if (wait.FrameGroup >= 0)
            {
                int elapsed = PresentationTick - wait.Tick;
                if (elapsed <= 0 || elapsed % wait.Period != 0 || CameraFrame.Moving(wait.FrameGroup)) continue;
            }
            foreach (var component in wait.Components)
            {
                if (CameraTracks[(int)component].Active) { ready = false; break; }
                if (wait.FitTolerance > 0 && CameraFit != null && component is CameraPart.Eye or CameraPart.Target)
                {
                    var error = component == CameraPart.Eye ? CameraFitEyeGoal - CameraEye : CameraFitTargetGoal - CameraTarget;
                    double x = error.X, y = error.Y, z = error.Z;
                    if (Math.Sqrt(x * x + y * y + z * z) >= wait.FitTolerance) { ready = false; break; }
                }
            }
            if (ready) _cameraWaitCompletions.Enqueue(wait.Receipt);
        }
        while (_cameraWaitCompletions.TryDequeue(out var receipt))
        {
            if (!_cameraWaitAddresses.TryGetValue(receipt, out int index)) continue;
            var wait = _cameraWaits[index]; CancelCameraWait(receipt); wait.Completed(receipt, false);
        }
    }
}
