using System;
using Godot;
using Wol.Engine.World;

/// <summary>A mirrored view draws the scene as the left-right mirror image of its coordinates: the camera basis
/// gains a final x reflection, screen projection and camera-relative input follow it, and the view rotation still
/// applies in camera space before the mirror.</summary>
public static class MirrorViewContracts
{
    public static void Run(Node host)
    {
        var field = new FieldScene(); host.AddChild(field); field.SetPhysicsProcess(false);
        using (var geometry = Json.ParseString("""{"schema":1,"presentation_hz":60,"models":[],"objects":[{"id":0,"position":[0,0,0],"sprite":true}],"walkmeshes":[],"entries":[{"position":[0,0,0],"layer":0,"camera":0,"facing":0}],"textures":{}}""").AsGodotDictionary())
        using (var textures = new Godot.Collections.Dictionary())
            if (field.LoadField(geometry, textures) != Error.Ok) throw new InvalidOperationException("Mirror view geometry did not load.");
        field.CameraScriptMode = true; field.CameraEye = new(0, 0, 8); field.CameraTarget = Vector3.Zero; field.CommitPresentationFrame();
        var plain = field.Camera.Basis;
        if (plain.Determinant() < 0 || !plain.X.IsEqualApprox(Vector3.Right)) throw new InvalidOperationException("A plain view is not a rotation.");
        field.MirrorView = true; field.CommitPresentationFrame(); var mirrored = field.Camera.Basis;
        if (!Mathf.IsEqualApprox(mirrored.Determinant(), -1) || !mirrored.X.IsEqualApprox(Vector3.Left) || !mirrored.Y.IsEqualApprox(plain.Y) || !mirrored.Z.IsEqualApprox(plain.Z)) throw new InvalidOperationException("The mirrored view did not reflect only the camera x axis.");
        // Projection follows the camera: a point on +x lands left of centre in the mirrored view.
        var size = field.GetViewport().GetVisibleRect().Size; var right = field.Camera.UnprojectPosition(new Vector3(1, 0, 0));
        if (right.X >= size.X / 2) throw new InvalidOperationException("Screen projection ignored the mirrored view.");
        // The view rotation stays in camera space and the mirror is applied after it.
        var roll = new Quaternion(Vector3.Back, .5f); field.SetCameraViewRotation(roll); field.CommitPresentationFrame();
        if (!field.Camera.Basis.IsEqualApprox(Basis.LookingAt(-Vector3.Back * 8, Vector3.Up) * new Basis(roll) * new Basis(Vector3.Left, Vector3.Up, Vector3.Back))) throw new InvalidOperationException("The mirror was not the final view factor.");
        field.SetCameraViewRotation(Quaternion.Identity); field.MirrorView = false; field.CommitPresentationFrame();
        if (!field.Camera.Basis.IsEqualApprox(plain)) throw new InvalidOperationException("Clearing the mirrored view did not restore the plain camera.");
        GD.Print("FIELD_MIRROR_VIEW_CONTRACT_OK reflection=1 projection=1 view_rotation=1 restore=1");
        host.RemoveChild(field); field.QueueFree();
        // A y-axis billboard (FixedY builds x = up x camera-back) keeps local +x toward screen right under the mirror,
        // as a full billboard does: its surfaces carry negated x while the view is mirrored, and get it back after.
        var board = new FieldScene(); host.AddChild(board); board.SetPhysicsProcess(false);
        using (var geometry = Json.ParseString("""{"schema":1,"presentation_hz":60,"models":[{"blocks":[{"groups":[{"texture":"","billboard":"y","vertices":[[0,0,0],[1,0,0],[0,1,0]],"uv":[[0,0],[1,0],[0,1]],"colors":[[1,1,1,1],[1,1,1,1],[1,1,1,1]]},{"texture":"","vertices":[[0,0,0],[1,0,0],[0,1,0]],"uv":[[0,0],[1,0],[0,1]],"colors":[[1,1,1,1],[1,1,1,1],[1,1,1,1]]}]}]}],"objects":[{"id":0,"model":0,"position":[0,0,0]}],"walkmeshes":[],"entries":[{"position":[0,0,0],"layer":0,"camera":0,"facing":0}],"textures":{}}""").AsGodotDictionary())
        using (var textures = new Godot.Collections.Dictionary())
            if (board.LoadField(geometry, textures) != Error.Ok) throw new InvalidOperationException("Billboard geometry did not load.");
        float FarX(int surface) { float best = 0; foreach (var vertex in board.ModelMeshes[0].SurfaceGetArrays(surface)[(int)Mesh.ArrayType.Vertex].AsVector3Array()) if (Math.Abs(vertex.X) > Math.Abs(best)) best = vertex.X; return best; }
        board.CameraScriptMode = true; board.CameraEye = new(0, 0, 8); board.CameraTarget = Vector3.Zero; board.MirrorView = true; board.CommitPresentationFrame();
        // FixedY's x column is normalize(up x camera Z); the stored vertex x along it must land right of the anchor.
        var fixedX = Vector3.Up.Cross(board.Camera.GlobalBasis.Z).Normalized();
        float anchorX = board.Camera.UnprojectPosition(Vector3.Zero).X, cardX = board.Camera.UnprojectPosition(fixedX * FarX(0)).X;
        if (FarX(0) != -1 || FarX(1) != 1 || cardX <= anchorX) throw new InvalidOperationException("A y-axis billboard did not keep local +x toward screen right under the mirror.");
        board.MirrorView = false; board.CommitPresentationFrame();
        if (FarX(0) != 1 || FarX(1) != 1 || board.ModelMeshes[0].GetSurfaceCount() != 2 || board.ModelMeshes[0].SurfaceGetMaterial(0) is not BaseMaterial3D { BillboardMode: BaseMaterial3D.BillboardModeEnum.FixedY }) throw new InvalidOperationException("Clearing the mirror did not restore the billboard surfaces.");
        host.RemoveChild(board); board.QueueFree();
        GD.Print("FIELD_MIRROR_BILLBOARD_CONTRACT_OK fixed_y_right=1 other_surfaces=1 restore=1");
    }
}
