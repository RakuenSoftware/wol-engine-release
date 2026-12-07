using Godot;
using System.Collections.Generic;

namespace Wol.Engine.World;

/// <summary>
/// The scene's own answer to the contract a game drives it through. The scene keeps its own members; the contract
/// names them as the game sees them.
/// </summary>
public partial class FieldScene
{
    Node3D IFieldPresentation.Node => this;
    Camera3D IFieldPresentation.Camera => Camera;
    IReadOnlyDictionary<string, Node3D> IFieldPresentation.Actors => Actors;
    int IFieldPresentation.LoadedModels => ModelMeshes.Count;
    WalkSurface[] IFieldPresentation.WalkmeshLayers => WalkmeshLayers;

    string IFieldPresentation.PlayerId
    {
        get => PlayerId;
        set => PlayerId = value;
    }

    bool IFieldPresentation.ControlEnabled
    {
        get => ControlEnabled;
        set => ControlEnabled = value;
    }

    int IFieldPresentation.PlayerTriangle => PlayerTriangle;

    bool IFieldPresentation.CameraScriptMode
    {
        get => CameraScriptMode;
        set => CameraScriptMode = value;
    }

    bool IFieldPresentation.MirrorView
    {
        get => MirrorView;
        set => MirrorView = value;
    }

    Vector3 IFieldPresentation.CameraEye
    {
        get => CameraEye;
        set => CameraEye = value;
    }

    Vector3 IFieldPresentation.CameraTarget
    {
        get => CameraTarget;
        set => CameraTarget = value;
    }
}
