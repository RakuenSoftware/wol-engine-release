using System;
using Wol.Engine.Imaging;

foreach (var dependency in typeof(RasterImage).Assembly.GetReferencedAssemblies())
    if (dependency.Name is not { } name || !name.StartsWith("System", StringComparison.Ordinal))
        throw new InvalidOperationException("Portable imaging depends on a backend.");
byte[] pixels = [1, 2, 3, 4, 5, 6, 7, 8];
var rgba = new RasterImage(2, 1, RasterFormat.Rgba8, pixels);
if (!ReferenceEquals(rgba.Pixels, pixels) || rgba.Pixel(1, 0) != new Rgba32(5, 6, 7, 8)) throw new InvalidOperationException("Raster buffer ownership changed.");
rgba.SetPixel(0, 0, new(9, 10, 11, 12));
if (!pixels.AsSpan(0, 4).SequenceEqual(new byte[] { 9, 10, 11, 12 })) throw new InvalidOperationException("Raster writes do not reach the owned buffer.");
var luminance = new RasterImage(3, 1, RasterFormat.Luminance8);
luminance.SetPixel(0, 0, new(23, 1, 3)); luminance.SetPixel(1, 0, new(0, 45, 1)); luminance.SetPixel(2, 0, new(1, 2, 67));
if (!luminance.Pixels.AsSpan().SequenceEqual(new byte[] { 23, 45, 67 }) || luminance.Pixel(1, 0) != new Rgba32(45, 45, 45))
    throw new InvalidOperationException("Luminance does not preserve the largest component.");
var plane = new RasterImage(3, 3, RasterFormat.Luminance8, [1, 2, 3, 4, 5, 6, 7, 8, 9]);
var region = plane.Region(1, 1, 2, 2);
if (!region.Pixels.AsSpan().SequenceEqual(new byte[] { 5, 6, 8, 9 })) throw new InvalidOperationException("Authored region changed.");
var clipped = plane.Region(-1, 1, 3, 3);
if (!clipped.Pixels.AsSpan().SequenceEqual(new byte[] { 0, 4, 5, 0, 7, 8, 0, 0, 0 })) throw new InvalidOperationException("Region clipping changed its destination origin.");
plane.CopyFrom(plane, 0, 0, 3, 2, 0, 1);
if (!plane.Pixels.AsSpan().SequenceEqual(new byte[] { 1, 2, 3, 1, 2, 3, 4, 5, 6 })) throw new InvalidOperationException("Overlapping rows changed the source during a copy.");
plane.CopyFrom(plane, 0, 1, 3, 2);
if (!plane.Pixels.AsSpan().SequenceEqual(new byte[] { 1, 2, 3, 4, 5, 6, 4, 5, 6 })) throw new InvalidOperationException("Upward overlapping rows changed.");
plane.CopyFrom(plane, 0, 0, 2, 1, 1, 0);
if (!plane.Pixels.AsSpan(0, 3).SequenceEqual(new byte[] { 1, 1, 2 })) throw new InvalidOperationException("Horizontal overlap changed.");
foreach (var invalid in new (int W, int H, byte[]? Pixels)[] { (0, 1, null), (1, -1, null), (1, 1, [0]) })
{
    bool rejected = false;
    try { _ = new RasterImage(invalid.W, invalid.H, RasterFormat.Rgba8, invalid.Pixels); } catch (ArgumentException) { rejected = true; }
    if (!rejected) throw new InvalidOperationException("Invalid raster dimensions or buffer accepted.");
}
Console.WriteLine("CORE_CONTRACTS_OK: backend-free assembly, owned bytes, palette planes, regions, clipping and overlapping copies");

InstallationContracts.CheckContentPack();
Console.WriteLine("INSTALLATION_CONTRACTS_OK: replacement provenance, pack boundaries, atomic rejection and the enabled pack set without Godot");

Mpeg2Contracts.Check();
Console.WriteLine("MPEG2_CONTRACTS_OK: an MPEG-2 stream written from the standard decodes to the light, the chroma and the television-range colours of its pictures, in the order they are shown, without Godot");

// Verify portable install & 3D presentation contracts live in backend-free WolEngine.Core.
var coreAsm = typeof(RasterImage).Assembly;
if (typeof(Wol.Engine.Install.IInstallHost).Assembly != coreAsm
    || typeof(Wol.Engine.Install.IPs2GraphicsLayout).Assembly != coreAsm
    || typeof(Wol.Engine.Audio.IPs2IopAudioSandbox).Assembly != coreAsm
    || typeof(Wol.Engine.World.IPortableFieldPresentation).Assembly != coreAsm)
    throw new InvalidOperationException("Portable host contracts are not in WolEngine.Core.");
var doc = new Wol.Engine.World.PortableFieldDocument
{
    Models = [new Wol.Engine.World.PortableModel { TexturePrefix = "map/", Surfaces = [new Wol.Engine.World.PortableSurface { TextureName = "t0", Positions = [System.Numerics.Vector3.Zero] }] }],
    Objects = [new Wol.Engine.World.PortableSceneObject("root", 0, System.Numerics.Vector3.Zero, System.Numerics.Vector3.Zero, System.Numerics.Vector3.One)],
};
if (doc.Models.Count != 1 || doc.Objects.Count != 1 || Wol.Engine.World.PortableSurfaceHit.Missing.Ok)
    throw new InvalidOperationException("PortableFieldDocument contract check failed.");
Console.WriteLine("PORTABLE_HOST_CONTRACTS_OK: IInstallHost, IPs2GraphicsLayout, IPs2IopAudioSandbox, and IPortableFieldPresentation verified in Godot-free WolEngine.Core");

var boneRest = new Wol.Engine.World.PortableBoneRest("root", -1, System.Numerics.Matrix4x4.Identity, System.Numerics.Matrix4x4.Identity);
var bonePose = new Wol.Engine.World.PortableBonePose(System.Numerics.Vector3.Zero, System.Numerics.Quaternion.Identity, System.Numerics.Vector3.One);
var billboard = new Wol.Engine.World.PortableBillboard("fx/0", "add", System.Numerics.Vector3.Zero, 0.01f, System.Numerics.Vector3.One, 0f, System.Numerics.Vector4.One);
var charBank = new Wol.Engine.World.PortableCharacterBank(0.03125f, 30f, true, true,
    [new Wol.Engine.World.PortableCharacterFrame("f0", "img0", System.Numerics.Vector2.Zero, new(16, 16))],
    [new Wol.Engine.World.PortableCharacterClip("animation.0", ["f0"], [1])]);
var spriteStyle = new Wol.Engine.World.PortableSpriteStyle(Tint: System.Numerics.Vector4.One, Blend: "mix");
var actorPhysics = new Wol.Engine.World.PortableActorPhysics(Ground: true, Collision: false);
var modelBound = new Wol.Engine.World.PortableModelScreenBound(System.Numerics.Vector3.Zero, 1f, System.Numerics.Vector2.Zero);
var tintOffset = new Wol.Engine.World.PortableGeometryTintOffset(0, 128, 128, 128);
if (boneRest.Parent != -1 || bonePose.Scale != System.Numerics.Vector3.One || billboard.Blend != "add"
    || charBank.Frames.Count != 1 || spriteStyle.Blend != "mix" || actorPhysics.Collision != false
    || modelBound.HalfSize != 1f || tintOffset.Red != 128)
    throw new InvalidOperationException("Portable rig/billboard/character/style contract check failed.");
// The offset target's integer arithmetic, owned by the core type: (200, 100, 30) with (+16, -8, 0) keeping 16/32 -> own
// (208, 96, 30), half (158, 71, 22), quarter (133, 58, 18), mean (163, 101, 70), black (100, 50, 15); an 8-bit colour the same.
foreach (var (tintBase, expected) in new[] { (0, (208, 96, 30)), (1, (158, 71, 22)), (2, (133, 58, 18)), (3, (163, 101, 70)), (4, (100, 50, 15)) })
{
    var offset = new Wol.Engine.World.PortableGeometryTintOffset(tintBase, 16, -8, 0);
    var shown = offset.Apply(new Wol.Engine.Imaging.Rgba32(200, 100, 30, 7), 16);
    if ((offset.Apply(200, 100, 30, 0, 16), offset.Apply(200, 100, 30, 1, 16), offset.Apply(200, 100, 30, 2, 16)) != expected
        || (shown.Red, shown.Green, shown.Blue) != expected || shown.Alpha != 7)
        throw new InvalidOperationException($"Portable tint offset base {tintBase} differs.");
}
if ((int)Wol.Engine.World.PortableGeometryTintTarget.Black != 0 || (int)Wol.Engine.World.PortableGeometryTintTarget.Grey != 1 || (int)Wol.Engine.World.PortableGeometryTintTarget.Own != 2)
    throw new InvalidOperationException("Portable tint targets are out of order.");

if (typeof(Wol.Engine.Display.IScreenOverlay).Assembly != coreAsm
    || typeof(Wol.Engine.Display.IPs1ScreenHost).Assembly != coreAsm
    || typeof(Wol.Engine.UI.IUIOverlay).Assembly != coreAsm
    || typeof(Wol.Engine.Audio.IAudioHost).Assembly != coreAsm)
    throw new InvalidOperationException("Portable overlay/UI/audio contracts are not in WolEngine.Core.");
var uiDoc = new Wol.Engine.UI.UIPanelDocument("Title", "Body", "Status", [new Wol.Engine.UI.UIPanelButton("ok", "OK")], new Rgba32(0, 0, 0, 128));
if (uiDoc.Buttons.Count != 1 || uiDoc.Buttons[0].Id != "ok")
    throw new InvalidOperationException("UIPanelDocument contract check failed.");

var overlayLayer = new Wol.Engine.Display.OverlayLayer { VirtualWidth = 320f, VirtualHeight = 224f };
overlayLayer.Pin(Wol.Engine.Display.OverlayPin.Left);
overlayLayer.Rect(0, 0, 320, 40, new Rgba32(0, 0, 0, 255));
overlayLayer.Text("system", "OK", 16, 24, 12, new Rgba32(255, 255, 255, 255));
if (overlayLayer.Commands.Count != 3)
    throw new InvalidOperationException("OverlayLayer command recording failed.");
