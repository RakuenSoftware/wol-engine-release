using Godot;
using System;
using Wol.Engine;

public partial class SceneTransitionContracts : Node
{
    public override async void _Ready()
    {
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        GetTree().CurrentScene = null;
        try
        {
            var manager = GetNode<SceneManager>("/root/SceneManager");
            var field = new Node3D { Name = "RetainedField", Position = new(1, 2, 3) }; GetTree().Root.AddChild(field); GetTree().CurrentScene = field;
            field.SetMeta("script_pc", 2563);
            var visual = new Node3D(); field.AddChild(visual); manager.CapturePresentationPose(visual, 1000, 0);
            visual.Position = Vector3.Right; manager.CapturePresentationPose(visual, 1000, 1);
            await manager.ChangeScene("res://scripts/scene_transition_fixture.tscn", 0, mode: SceneManager.SceneChangeMode.Suspend);
            var battle = (Node3D)GetTree().CurrentScene;
            if (field.IsInsideTree() || field.GetMeta("script_pc").AsInt32() != 2563 || battle == field) throw new InvalidOperationException("Suspension lost the retained field or left it processing.");
            var frozen = manager.SamplePresentationPose(visual); manager.AdvanceRenderFrame(10);
            if (manager.SamplePresentationPose(visual).Fraction != frozen.Fraction || !visual.Position.IsEqualApprox(Vector3.Right)) throw new InvalidOperationException("Detached scenes continued presentation interpolation.");
            battle.Position = new(4, 5, 6); battle.SetMeta("turn", 7);
            await manager.ChangeScene("res://scripts/scene_transition_fixture.tscn", 0, mode: SceneManager.SceneChangeMode.Suspend);
            var modal = GetTree().CurrentScene;
            if (battle.IsInsideTree() || field.IsInsideTree()) throw new InvalidOperationException("Nested suspension left earlier scenes active.");
            await manager.ChangeScene("", 0, mode: SceneManager.SceneChangeMode.Resume);
            if (GetTree().CurrentScene != battle || !battle.Position.IsEqualApprox(new(4, 5, 6)) || battle.GetMeta("turn").AsInt32() != 7 || IsInstanceValid(modal)) throw new InvalidOperationException("Nested resume changed retained state or leaked its outgoing scene.");
            await manager.ChangeScene("", 0, mode: SceneManager.SceneChangeMode.Resume);
            if (GetTree().CurrentScene != field || !field.Position.IsEqualApprox(new(1, 2, 3)) || field.GetMeta("script_pc").AsInt32() != 2563 || IsInstanceValid(battle)) throw new InvalidOperationException("Field resume changed state or leaked battle ownership.");
            if (!manager.SamplePresentationPose(visual).Transform.Origin.IsEqualApprox(visual.GlobalPosition)) throw new InvalidOperationException("Resumed interpolation replayed an obsolete segment.");
            await manager.ChangeScene("res://scripts/scene_transition_fixture.tscn", 0, mode: SceneManager.SceneChangeMode.Suspend);
            var first = GetTree().CurrentScene;
            await manager.ChangeScene("res://scripts/scene_transition_fixture.tscn", 0, mode: SceneManager.SceneChangeMode.ReplaceActive);
            var following = GetTree().CurrentScene;
            for (int frame = 0; frame < 8 && IsInstanceValid(first); frame++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (following == first || IsInstanceValid(first) || field.IsInsideTree() || !IsInstanceValid(field)) throw new InvalidOperationException("Replacing the active scene leaked it or disturbed the retained stack.");
            await manager.ChangeScene("", 0, mode: SceneManager.SceneChangeMode.Resume);
            if (GetTree().CurrentScene != field || field.GetMeta("script_pc").AsInt32() != 2563 || IsInstanceValid(following)) throw new InvalidOperationException("Resume after replacing the active scene lost the retained field.");
            await manager.ChangeScene("res://scripts/scene_transition_fixture.tscn", 0, mode: SceneManager.SceneChangeMode.Suspend);
            using var loadingImage = Image.CreateEmpty(1, 1, false, Image.Format.Rgba8); loadingImage.Fill(Colors.White);
            using var loadingTexture = ImageTexture.CreateFromImage(loadingImage); manager.SetLoadingImage(loadingTexture, new(320, 240));
            if (!manager.HasLoadingImage) throw new InvalidOperationException("Scene transitions lost the consumer loading image.");
            await manager.ChangeScene("res://scripts/scene_transition_fixture.tscn", 0, showLoading: false);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (IsInstanceValid(field)) throw new InvalidOperationException("Replacing a suspended campaign leaked its retained scenes.");
            GD.Print("SCENE_SUSPENSION_CONTRACT_OK nested_suspend=1 resume_identity=1 state_retained=1 interpolation_paused=1 outgoing_retired=1 replace_active_keeps_stack=1 replace_clears_stack=1");
            // Closing the window retires the current scene and quits only once it is freed: a scene still finishing its own
            // work keeps the engine up until it lets go (SCENE_CLOSE_CONTRACT_OK prints before the exit).
            var holding = new CloseHoldingScene { Name = "CloseHoldingScene" }; GetTree().Root.AddChild(holding); GetTree().CurrentScene = holding;
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            GetTree().Root.PropagateNotification((int)NotificationWMCloseRequest);
        }
        catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
    }

    public override void _ExitTree()
    {
        if (!CloseHoldingScene.Holding) return;
        GD.PushError("Closing the window tore the engine down under a retired scene that was still finishing its work.");
        System.Environment.Exit(1);
    }
}
