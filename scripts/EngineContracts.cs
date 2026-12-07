using Godot;
using System;
using System.Collections.Generic;
using Wol.Engine.Install;
using Wol.Engine.World;
using GArray = Godot.Collections.Array;
using GDictionary = Godot.Collections.Dictionary;

namespace Wol.Engine.Contracts;

public partial class EngineContracts : Node
{
    public override async void _Ready()
    {
        try
        {
            if(ClassDB.ClassExists("NativeWorldRules"))throw new InvalidOperationException("The displaced property-bag bridge is still registered in the native library.");
            var holder = new Node3D(); AddChild(holder);
            var model = new Node3D { Position = new Vector3(10, 20, 30) }; holder.AddChild(model);
            var mesh = new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(2, 4, 6) }, Position = new Vector3(1, 2, 3) }; model.AddChild(mesh);
            var lifecycle = GetNode<SceneManager>("/root/SceneManager");
            await lifecycle.RetireRenderedNode(holder);
            if (IsInstanceValid(holder)) throw new InvalidOperationException("The managed scene owner must await native destruction.");
            var fixtureRig = new Skeleton3D();
            fixtureRig.AddBone("FixtureHand");
            AddChild(fixtureRig);
            var socket = new BoneAttachment3D { BoneName = "FixtureHand" };
            fixtureRig.AddChild(socket);
            bool nativeBinding = false;
            foreach (var connection in socket.GetIncomingConnections())
            {
                var signal = connection["signal"].AsSignal();
                if (signal.Owner == fixtureRig && signal.Name == Skeleton3D.SignalName.SkeletonUpdated)
                    nativeBinding = true;
            }
            if (!nativeBinding) throw new InvalidOperationException("The retirement fixture must have a real native skeleton binding.");
            var originalRest = fixtureRig.GetBoneRest(0);
            await lifecycle.RetireRenderedNode(socket);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (IsInstanceValid(socket) || fixtureRig.GetBoneCount() != 1 || fixtureRig.GetBoneRest(0) != originalRest)
                throw new InvalidOperationException("Native socket retirement must preserve the retained rig.");
            await lifecycle.RetireRenderedNode(fixtureRig);
            var media = new MediaTools("Engine contracts");
            string version = media.Run(OS.GetExecutablePath(), "--headless", "--version");
            if (!version.StartsWith("4.7.2", StringComparison.Ordinal)) throw new InvalidOperationException("The media backend did not capture a child process's output.");
            bool missing = false;
            try { media.Executable("missing-media-contract-" + Guid.NewGuid().ToString("N")); } catch (System.IO.FileNotFoundException) { missing = true; }
            if (!missing) throw new InvalidOperationException("A missing media tool resolved unexpectedly.");
            GD.Print("CSHARP_ENGINE_CONTRACTS_OK: rig absence, native spatial calls, renderer retirement, host media process and missing-tool rejection");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }

}
