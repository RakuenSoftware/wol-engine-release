using Godot;
using System;
using System.Collections.Generic;
using Wol.Engine.Flow;

namespace Wol.Engine.World;

public readonly record struct DialogueAnswer(int Choice, bool Interrupted = false, bool Removed = false);
public delegate void DialogueCompletion(in PresentationReceipt receipt, in DialogueAnswer answer);

public partial class FieldScene
{
    private readonly record struct DialogueWait(PresentationReceipt Receipt, DialogueCompletion Completed, long Order);
    private readonly record struct CompletedDialogue(DialogueWait Wait, DialogueAnswer Answer);
    private readonly Dictionary<string, List<DialogueWait>> _dialogueWaits = new();
    private readonly Dictionary<PresentationReceipt, (string Actor, int Index)> _dialogueWaitAddresses = new();
    private readonly PriorityQueue<CompletedDialogue, long> _completedDialogues = new();
    private int _dialogueWaitCapacity;
    private long _dialogueWaitSerial;
    private bool _notifyingDialogues, _advancingDialogues;

    /// <summary>Reserve authored wait storage while installing the scene program.</summary>
    public void PrepareDialogueWaits(string actorId, int capacity = 4)
    {
        if (string.IsNullOrEmpty(actorId) || capacity is < 1 or > 256) throw new ArgumentException("Invalid dialogue wait capacity or channel.");
        if (_notifyingDialogues || _dialogueWaitAddresses.Count != 0) throw new InvalidOperationException("Prepare dialogue waits before starting scene events.");
        if (!_dialogueWaits.TryGetValue(actorId, out var waits)) { waits = new(); _dialogueWaits.Add(actorId, waits); }
        if (waits.Capacity >= capacity) return;
        int previous = waits.Capacity; waits.EnsureCapacity(capacity); _dialogueWaitCapacity += waits.Capacity - previous;
        _dialogueWaitAddresses.EnsureCapacity(_dialogueWaitCapacity); _completedDialogues.EnsureCapacity(_dialogueWaitCapacity + 1);
    }
    public Error WaitForDialogue(string actorId, in PresentationReceipt receipt, DialogueCompletion completed)
    {
        ArgumentNullException.ThrowIfNull(completed);
        if (!receipt.Awaited || !_dialogueWaits.TryGetValue(actorId, out var waits) || _dialogueWaitAddresses.ContainsKey(receipt)) return Error.InvalidParameter;
        if (waits.Count == waits.Capacity) return Error.OutOfMemory;
        var wait = new DialogueWait(receipt, completed, checked(++_dialogueWaitSerial));
        if (!Dialogues.ContainsKey(actorId))
        {
            QueueDialogueCompletion(wait, new(DialogueAnswers.GetValueOrDefault(actorId))); NotifyDialogueCompletions(); return Error.Ok;
        }
        _dialogueWaitAddresses.Add(receipt, (actorId, waits.Count)); waits.Add(wait); return Error.Ok;
    }
    public bool CancelDialogueWait(in PresentationReceipt receipt)
    {
        if (!_dialogueWaitAddresses.Remove(receipt, out var address)) return false;
        var waits = _dialogueWaits[address.Actor]; var wait = waits[address.Index]; var last = waits[^1];
        if (address.Index != waits.Count - 1) { waits[address.Index] = last; _dialogueWaitAddresses[last.Receipt] = (address.Actor, address.Index); }
        waits.RemoveAt(waits.Count - 1);
        QueueDialogueCompletion(wait, new(DialogueAnswers.GetValueOrDefault(address.Actor), Interrupted: true)); NotifyDialogueCompletions(); return true;
    }
    private void QueueDialogueCompletion(in DialogueWait wait, in DialogueAnswer answer)
    {
        if (_completedDialogues.Count >= _dialogueWaitCapacity + 1) throw new InvalidOperationException("Dialogue completion queue capacity exceeded.");
        _completedDialogues.Enqueue(new(wait, answer), wait.Order);
    }
    private void NotifyDialogueCompletions()
    {
        if (_notifyingDialogues || _advancingDialogues) return; _notifyingDialogues = true;
        try { while (_completedDialogues.TryDequeue(out var completion, out _)) completion.Wait.Completed(completion.Wait.Receipt, completion.Answer); }
        finally { _notifyingDialogues = false; }
    }
}
