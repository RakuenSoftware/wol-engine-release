// SPDX-License-Identifier: AGPL-3.0-only
using System.Numerics;
using Wol.Engine.World;

namespace Wol.Engine.Display;

/// <summary>
/// Backend-free 3D model preview stage rendered into an offscreen texture for 2D menus/status screens.
/// </summary>
public interface IModelPreviewStage
{
    bool HasSubject { get; }
    void Clear();
    void ShowActorCopy(IPortableFieldPresentation? field, string actorId, string clipName);
    void SetCameraPose(Vector3 eye, Vector3 lookAt);
    Vector2? ProjectBone(string boneName, float virtualWidth, float virtualHeight, float yOffset = 0f);
}
