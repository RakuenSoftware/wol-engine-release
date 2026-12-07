using System;
using Godot;

namespace Wol.Engine.Contracts;

/// <summary>
/// The PlayStation 2 Graphics Synthesizer's memory layout: pixels are not held in raster order, so a game that
/// uploads a texture as 32-bit pixels and samples it as 8-bit or 4-bit texels reads its own data rearranged. The
/// native owner packs a rectangle of pixels into the bytes local memory holds and reads that rectangle back out of them.
/// </summary>
public partial class GraphicsLayoutContracts : Node
{
    public override void _Ready()
    {
        try
        {
            int ct32 = (int)ClassDB.ClassGetIntegerConstant("NativePs2GraphicsLayout", "FORMAT_CT32");
            int t8 = (int)ClassDB.ClassGetIntegerConstant("NativePs2GraphicsLayout", "FORMAT_T8");
            int t4 = (int)ClassDB.ClassGetIntegerConstant("NativePs2GraphicsLayout", "FORMAT_T4");
            if (ct32 != 0 || t8 != 19 || t4 != 20)
                throw new InvalidOperationException("The GS layout formats keep the GS's own PSM codes.");

            // One 32-bit pixel holds eight 4-bit texels, spread over the texel column: nibbles 0, 1 and 2 of word 0
            // are the texels at (0, 0), (4, 2) and (8, 0).
            var memory = ClassDB.ClassCallStatic("NativePs2GraphicsLayout", "pack", ct32, 2, 2, 2,
                new byte[] { 0x10, 0x32, 0x54, 0x76, 0, 0, 0, 0, 0, 0, 0, 0, 0xaa, 0xbb, 0xcc, 0xdd }).AsByteArray();
            var texels = ClassDB.ClassCallStatic("NativePs2GraphicsLayout", "unpack", t4, 2, 12, 4, memory).AsByteArray();
            if (texels.Length != 24) throw new InvalidOperationException("A PSMT4 rectangle holds half a byte per texel.");
            int Texel(int x, int y) { int at = y * 12 + x; return texels[at / 2] >> (at % 2 * 4) & 0xf; }
            if (Texel(0, 0) != 0 || Texel(4, 2) != 1 || Texel(8, 0) != 2)
                throw new InvalidOperationException("PSMT4 texels must be read from the GS column layout of PSMCT32 words.");
            if (Texel(1, 1) != 0xa)
                throw new InvalidOperationException("The PSMCT32 pixel at (1, 1) must be word 3 of its column, whose first texel is at (1, 1).");

            // Each format reads back what it holds, anywhere in a buffer.
            var random = new Random(7);
            var pixels = new byte[48 * 40 * 4];
            random.NextBytes(pixels);
            var packed = ClassDB.ClassCallStatic("NativePs2GraphicsLayout", "pack", ct32, 3, 48, 40, pixels).AsByteArray();
            if (!ClassDB.ClassCallStatic("NativePs2GraphicsLayout", "unpack", ct32, 3, 48, 40, packed).AsByteArray().AsSpan().SequenceEqual(pixels))
                throw new InvalidOperationException("PSMCT32 rectangles must read back what they hold.");
            var texelData = new byte[150 * 130 / 2];
            random.NextBytes(texelData);
            packed = ClassDB.ClassCallStatic("NativePs2GraphicsLayout", "pack", t4, 4, 150, 130, texelData).AsByteArray();
            if (!ClassDB.ClassCallStatic("NativePs2GraphicsLayout", "unpack", t4, 4, 150, 130, packed).AsByteArray().AsSpan().SequenceEqual(texelData))
                throw new InvalidOperationException("PSMT4 rectangles must read back what they hold.");
            var indices = new byte[128 * 64];
            random.NextBytes(indices);
            packed = ClassDB.ClassCallStatic("NativePs2GraphicsLayout", "pack", t8, 2, 128, 64, indices).AsByteArray();
            if (!ClassDB.ClassCallStatic("NativePs2GraphicsLayout", "unpack", t8, 2, 128, 64, packed).AsByteArray().AsSpan().SequenceEqual(indices))
                throw new InvalidOperationException("PSMT8 rectangles must read back what they hold.");

            // A PSMCT32 page holds 64 x 32 pixels and a PSMT8 page 128 x 64 texels: the same 8 KiB of local memory,
            // which is how a texture uploaded as 32-bit pixels is read back as 8-bit texels.
            var page = ClassDB.ClassCallStatic("NativePs2GraphicsLayout", "pack", ct32, 1, 64, 32, new byte[64 * 32 * 4]).AsByteArray();
            if (page.Length != 8192) throw new InvalidOperationException("A GS page holds 8 KiB of local memory.");
            if (ClassDB.ClassCallStatic("NativePs2GraphicsLayout", "unpack", t8, 2, 128, 64, page).AsByteArray().Length != 128 * 64)
                throw new InvalidOperationException("A PSMT8 page holds 128 x 64 texels.");

            // A host transfer writes the pixels of its rectangle and nothing else: a rectangle that is narrower than
            // its buffer leaves the rest of the page as it was, and a rectangle that reaches past the memory grows it.
            var memoryPage = ClassDB.ClassCallStatic("NativePs2GraphicsLayout", "pack", ct32, 1, 64, 32, new byte[64 * 32 * 4]).AsByteArray();
            var narrow = new byte[16 * 32 * 4];
            random.NextBytes(narrow);
            var uploaded = ClassDB.ClassCallStatic("NativePs2GraphicsLayout", "upload", ct32, 1, 16, 32, narrow, memoryPage, 0).AsByteArray();
            if (uploaded.Length != 8192) throw new InvalidOperationException("An upload that fits in local memory keeps its size.");
            var kept = ClassDB.ClassCallStatic("NativePs2GraphicsLayout", "unpack", ct32, 1, 64, 32, uploaded).AsByteArray();
            for (int row = 0; row < 32; row++)
                for (int column = 0; column < 64; column++)
                {
                    int at = (row * 64 + column) * 4;
                    int from = column < 16 ? narrow[(row * 16 + column) * 4] : 0;
                    if (kept[at] != from)
                        throw new InvalidOperationException("An upload writes the pixels of its rectangle and nothing else.");
                }
            var whole = new byte[64 * 32 * 4];
            random.NextBytes(whole);
            var grown = ClassDB.ClassCallStatic("NativePs2GraphicsLayout", "upload", ct32, 1, 64, 32, whole, memoryPage, 8192).AsByteArray();
            if (grown.Length != 16384) throw new InvalidOperationException("An upload past the end of local memory grows it.");
            var first = ClassDB.ClassCallStatic("NativePs2GraphicsLayout", "unpack", ct32, 1, 64, 32, grown.AsSpan(0, 8192).ToArray()).AsByteArray();
            var keptFirst = ClassDB.ClassCallStatic("NativePs2GraphicsLayout", "unpack", ct32, 1, 64, 32, memoryPage).AsByteArray();
            if (!first.AsSpan().SequenceEqual(keptFirst))
                throw new InvalidOperationException("An upload past the end of local memory keeps what the memory held.");
            if (ClassDB.ClassCallStatic("NativePs2GraphicsLayout", "upload", ct32, 1, 65, 1, new byte[65 * 4], memoryPage, 0).AsByteArray().Length != 0)
                throw new InvalidOperationException("An upload of a rectangle wider than its buffer is refused.");

            // A request the layout does not serve is refused rather than half-done.
            if (ClassDB.ClassCallStatic("NativePs2GraphicsLayout", "pack", 1, 2, 2, 2, new byte[16]).AsByteArray().Length != 0)
                throw new InvalidOperationException("A pixel format this layout does not hold is refused.");
            if (ClassDB.ClassCallStatic("NativePs2GraphicsLayout", "pack", ct32, 1, 65, 1, new byte[65 * 4]).AsByteArray().Length != 0)
                throw new InvalidOperationException("A rectangle wider than its buffer is refused.");
            if (ClassDB.ClassCallStatic("NativePs2GraphicsLayout", "pack", t4, 3, 2, 2, new byte[2]).AsByteArray().Length != 0)
                throw new InvalidOperationException("A PSMT4 buffer that is not a whole number of pages wide is refused.");
            if (ClassDB.ClassCallStatic("NativePs2GraphicsLayout", "pack", t8, 3, 2, 2, new byte[2]).AsByteArray().Length != 0)
                throw new InvalidOperationException("A PSMT8 buffer that is not a whole number of pages wide is refused.");
            if (ClassDB.ClassCallStatic("NativePs2GraphicsLayout", "unpack", ct32, 2, 64, 32, new byte[16]).AsByteArray().Length != 0)
                throw new InvalidOperationException("A rectangle whose pages are not in local memory is refused.");
            GD.Print("GS_LAYOUT_CONTRACT_OK cases=16");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }
}
