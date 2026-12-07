using Godot;

/// <summary>A scene with work of its own still running when the window closes: it cancels its deletion and frees itself
/// a few frames later. The close must wait for it, so its marker prints before the engine quits.</summary>
public partial class CloseHoldingScene : Node
{
    /// <summary>True from the cancelled deletion until the scene lets go; the engine quitting meanwhile is the failure.</summary>
    public static bool Holding { get; private set; }
    private int _hold = 10;

    public override void _Notification(int what)
    {
        if (what != NotificationPredelete || _hold <= 0) return;
        CancelFree();
        Holding = true;
        Release();
    }

    private async void Release()
    {
        var tree = (SceneTree)Engine.GetMainLoop();
        while (_hold-- > 1) await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        _hold = 0;
        Holding = false;
        GD.Print("SCENE_CLOSE_CONTRACT_OK held_retired_scene=1");
        QueueFree();
    }
}
