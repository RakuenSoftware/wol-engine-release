// SPDX-License-Identifier: AGPL-3.0-only
using System;
using Wol.Engine.Imaging;

namespace Wol.Engine.SNES;

/// <summary>
/// The Super NES picture: video memory (VRAM, 64 KiB), colour memory (CGRAM, 256 BGR555 colours) and sprite memory
/// (OAM, 128 sprites and their high table) with the registers that choose how they are drawn, rendered as the PPU
/// would to the 256 × 224 visible screen. A game fills the memories and sets the registers as its own code does;
/// <see cref="Render"/> gives the screen.
/// </summary>
/// <remarks>
/// <para>Backgrounds: modes 0–4 (2, 4 or 8 bits per pixel per layer as the mode gives), 8×8 or 16×16 tiles, tilemaps
/// of one to four 32×32 screens, scrolling, and each mode's priority order between layers and sprites.</para>
/// <para>Sprites: the eight size pairs, two name tables, flips, four priorities, the 9-bit X, wrapping at Y 256, and
/// the hardware's limits of 32 sprites and 34 8-pixel slivers on a line.</para>
/// <para>The visible screen's line 0 is the console's line 1: it shows background line <c>scroll + 1</c>, and a sprite
/// whose OAM Y is <c>y</c> begins on visible line <c>y</c>.</para>
/// <para>Not drawn yet: modes 5–7, mosaic, windows, colour math and the sub screen, offset-per-tile; a register naming
/// one of these is rejected rather than drawn wrongly.</para>
/// </remarks>
public sealed class SnesVideo
{
    public const int ScreenWidth = 256, ScreenHeight = 224;

    public byte[] Vram { get; } = new byte[0x10000];
    public byte[] Cgram { get; } = new byte[0x200];
    public byte[] Oam { get; } = new byte[0x220];

    /// <summary>$2105 BGMODE: bits 0–2 mode, bit 3 background 3's high priority (mode 1), bits 4–7 16×16 tiles per layer.</summary>
    public byte BackgroundMode { get; set; }

    /// <summary>$2107–$210A BGnSC per layer: bits 2–7 the tilemap's address in 1 Ki-word units, bits 0–1 its size.</summary>
    public byte[] ScreenBase { get; } = new byte[4];

    /// <summary>$210B–$210C per layer: the characters' address in 4 Ki-word units (0–15).</summary>
    public byte[] CharacterBase { get; } = new byte[4];

    /// <summary>$210D–$2114 per layer (10 bits each).</summary>
    public int[] HorizontalScroll { get; } = new int[4];
    public int[] VerticalScroll { get; } = new int[4];

    /// <summary>$2101 OBSEL: bits 0–2 the sprite characters' address in 8 Ki-word units, bits 3–4 the second table's gap, bits 5–7 the sizes.</summary>
    public byte ObjectSelect { get; set; }

    /// <summary>$212C TM: the main screen's layers (bits 0–3 backgrounds 1–4, bit 4 sprites).</summary>
    public byte MainScreen { get; set; }

    private static readonly int[][] BitsPerPixel =
    {
        new[] { 2, 2, 2, 2 }, new[] { 4, 4, 2, 0 }, new[] { 4, 4, 0, 0 }, new[] { 8, 4, 0, 0 }, new[] { 8, 2, 0, 0 },
    };

    private static readonly (int Width, int Height)[][] SpriteSizes =
    {
        new[] { (8, 8), (16, 16) }, new[] { (8, 8), (32, 32) }, new[] { (8, 8), (64, 64) }, new[] { (16, 16), (32, 32) },
        new[] { (16, 16), (64, 64) }, new[] { (32, 32), (64, 64) }, new[] { (16, 32), (32, 64) }, new[] { (16, 32), (32, 32) },
    };

    // Layers front to back: 0–3 a background (with H for its high-priority tiles), 4 sprites at a priority.
    private readonly record struct Slot(int Layer, int Priority);
    private const int Sprites = 4;

    private static Slot[] Order(int mode, bool background3High) => mode switch
    {
        0 => new Slot[] { new(Sprites, 3), new(0, 1), new(1, 1), new(Sprites, 2), new(0, 0), new(1, 0), new(Sprites, 1), new(2, 1), new(3, 1), new(Sprites, 0), new(2, 0), new(3, 0) },
        1 when background3High => new Slot[] { new(2, 1), new(Sprites, 3), new(0, 1), new(1, 1), new(Sprites, 2), new(0, 0), new(1, 0), new(Sprites, 1), new(Sprites, 0), new(2, 0) },
        1 => new Slot[] { new(Sprites, 3), new(0, 1), new(1, 1), new(Sprites, 2), new(0, 0), new(1, 0), new(Sprites, 1), new(2, 1), new(Sprites, 0), new(2, 0) },
        _ => new Slot[] { new(Sprites, 3), new(0, 1), new(Sprites, 2), new(1, 1), new(Sprites, 1), new(0, 0), new(Sprites, 0), new(1, 0) },
    };

    /// <summary>
    /// A DMA transfer to the VRAM ports ($2118 low, $2119 high) starting at word <paramref name="wordAddress"/>.
    /// <paramref name="increment"/> is VMAIN (bits 0–1 the step: 1, 32 or 128 words; bit 7 step after the high byte
    /// rather than the low); <paramref name="dmaParameters"/> is the channel's DMAP (bits 0–2 pattern 0, one port, or
    /// 1, the two ports in turn; bit 3 a fixed source byte); <paramref name="high"/> starts at $2119. A size of 0
    /// moves 65536 bytes.
    /// </summary>
    public void WriteVram(int wordAddress, byte increment, byte dmaParameters, bool high, ReadOnlySpan<byte> source, int size)
    {
        if ((increment & 0x0C) != 0) throw new NotSupportedException("VRAM address remapping is not drawn yet.");
        if ((dmaParameters & 7) > 1) throw new NotSupportedException($"DMA pattern {dmaParameters & 7} is not one VRAM is written with here.");
        int step = (increment & 3) switch { 0 => 1, 1 => 32, _ => 128 };
        bool afterHigh = (increment & 0x80) != 0, two = (dmaParameters & 7) == 1, fixedSource = (dmaParameters & 8) != 0;
        int count = size == 0 ? 0x10000 : size;
        if (source.Length < (fixedSource ? 1 : count)) throw new ArgumentException("The source is shorter than the transfer.", nameof(source));
        int address = wordAddress & 0x7FFF;
        for (int i = 0; i < count; i++)
        {
            bool port = two ? high ^ ((i & 1) != 0) : high;
            Vram[((address << 1) | (port ? 1 : 0)) & 0xFFFF] = source[fixedSource ? 0 : i];
            if (port == afterHigh) address = (address + step) & 0x7FFF;
        }
    }

    /// <summary>The visible screen as the PPU draws it, at full brightness.</summary>
    public RasterImage Render()
    {
        int mode = BackgroundMode & 7;
        if (mode > 4) throw new NotSupportedException($"Background mode {mode} is not drawn yet.");
        var screen = new RasterImage(ScreenWidth, ScreenHeight);
        var order = Order(mode, (BackgroundMode & 8) != 0);
        // Per layer and line: the colour index (0 transparent) and the priority of each pixel.
        var colour = new int[5][];
        var priority = new int[5][];
        for (int i = 0; i < 5; i++) { colour[i] = new int[ScreenWidth]; priority[i] = new int[ScreenWidth]; }
        var backdrop = SnesColor.ToRgba32(SnesColor.Word(Cgram, 0));
        for (int line = 0; line < ScreenHeight; line++)
        {
            for (int layer = 0; layer < 4; layer++)
            {
                Array.Clear(colour[layer]);
                int bits = BitsPerPixel[mode][layer];
                if (bits != 0 && (MainScreen & (1 << layer)) != 0) BackgroundLine(layer, mode, bits, line, colour[layer], priority[layer]);
            }
            Array.Clear(colour[Sprites]);
            if ((MainScreen & 0x10) != 0) SpriteLine(line, colour[Sprites], priority[Sprites]);
            for (int x = 0; x < ScreenWidth; x++)
            {
                int index = 0;
                foreach (var slot in order)
                {
                    int c = colour[slot.Layer][x];
                    if (c != 0 && priority[slot.Layer][x] == slot.Priority) { index = c; break; }
                }
                screen.SetPixel(x, line, index == 0 ? backdrop : SnesColor.ToRgba32(SnesColor.Word(Cgram, index)));
            }
        }
        return screen;
    }

    /// <summary>The colour index of pixel (<paramref name="x"/>, <paramref name="y"/>) of the character at <paramref name="address"/>.</summary>
    public int CharacterPixel(int address, int bitsPerPixel, int x, int y)
    {
        int index = 0;
        for (int plane = 0; plane < bitsPerPixel; plane++)
            index |= ((Vram[(address + (plane >> 1) * 16 + y * 2 + (plane & 1)) & 0xFFFF] >> (7 - x)) & 1) << plane;
        return index;
    }

    private void BackgroundLine(int layer, int mode, int bits, int line, int[] colour, int[] priority)
    {
        bool large = (BackgroundMode & (0x10 << layer)) != 0;
        int tile = large ? 16 : 8;
        int sc = ScreenBase[layer];
        int mapBase = (sc & 0xFC) << 9;
        bool wide = (sc & 1) != 0, tall = (sc & 2) != 0;
        int characterBase = CharacterBase[layer] * 0x2000;
        int characterSize = bits * 8;
        int paletteBase = mode == 0 ? layer * 32 : 0;
        int y = (line + 1 + VerticalScroll[layer]) & 0x3FF;
        for (int x = 0; x < ScreenWidth; x++)
        {
            int sx = (x + HorizontalScroll[layer]) & 0x3FF;
            int tx = sx / tile, ty = y / tile;
            // The tilemap's 32×32 screens: one, two across, two down, or two by two.
            int screenX = wide ? (tx >> 5) & 1 : 0, screenY = tall ? (ty >> 5) & 1 : 0;
            int block = screenX + screenY * (wide ? 2 : 1);
            int at = (mapBase + block * 0x800 + ((ty & 31) * 32 + (tx & 31)) * 2) & 0xFFFF;
            int entry = Vram[at] | (Vram[(at + 1) & 0xFFFF] << 8);
            bool flipX = (entry & 0x4000) != 0, flipY = (entry & 0x8000) != 0;
            int px = sx % tile, py = y % tile;
            if (flipX) px = tile - 1 - px;
            if (flipY) py = tile - 1 - py;
            int character = (entry & 0x3FF) + (px >> 3) + (py >> 3) * 16;
            int index = CharacterPixel(characterBase + (character & 0x3FF) * characterSize, bits, px & 7, py & 7);
            if (index == 0) continue;
            colour[x] = bits == 8 ? index : paletteBase + ((entry >> 10) & 7) * (1 << bits) + index;
            priority[x] = (entry >> 13) & 1;
        }
    }

    /// <summary>The sprite size pair's (width, height) for a sprite whose size bit is <paramref name="large"/>.</summary>
    public (int Width, int Height) SpriteSize(bool large) => SpriteSizes[ObjectSelect >> 5][large ? 1 : 0];

    private void SpriteLine(int line, int[] colour, int[] priority)
    {
        int nameBase = (ObjectSelect & 7) * 0x4000;
        int gap = (((ObjectSelect >> 3) & 3) + 1) * 0x2000;
        // Range: the first 32 sprites on the line, in OAM order.
        Span<int> onLine = stackalloc int[32];
        int count = 0;
        for (int sprite = 0; sprite < 128 && count < 32; sprite++)
        {
            var (width, height, x, y) = Placement(sprite);
            if (((line - y) & 0xFF) >= height) continue;
            if (x > -width && x < ScreenWidth || x == -256) onLine[count++] = sprite;
        }
        // Time: 34 slivers of 8 pixels, fetched from the last sprite on the line back; slivers off screen are not fetched.
        int slivers = 0;
        for (int i = count - 1; i >= 0 && slivers < 34; i--)
        {
            int sprite = onLine[i];
            var (width, height, x, y) = Placement(sprite);
            int tile = Oam[sprite * 4 + 2], attributes = Oam[sprite * 4 + 3];
            bool flipX = (attributes & 0x40) != 0, flipY = (attributes & 0x80) != 0;
            int row = (line - y) & 0xFF;
            if (flipY) row = height - 1 - row;
            int table = nameBase + ((attributes & 1) != 0 ? gap : 0);
            int palette = 128 + ((attributes >> 1) & 7) * 16;
            int spritePriority = (attributes >> 4) & 3;
            for (int column = 0; column < width / 8 && slivers < 34; column++)
            {
                int left = x + column * 8;
                if (left <= -8 || left >= ScreenWidth) continue;
                slivers++;
                int cell = flipX ? width / 8 - 1 - column : column;
                int character = (((tile >> 4) + (row >> 3)) & 0xF) << 4 | ((tile + cell) & 0xF);
                int address = (table + character * 32) & 0xFFFF;
                for (int px = 0; px < 8; px++)
                {
                    int sx = left + px;
                    if (sx < 0 || sx >= ScreenWidth) continue;
                    int index = CharacterPixel(address, 4, flipX ? 7 - px : px, row & 7);
                    if (index == 0) continue;
                    // A lower-numbered sprite, fetched later, covers a higher-numbered one.
                    colour[sx] = palette + index;
                    priority[sx] = spritePriority;
                }
            }
        }
    }

    /// <summary>A sprite's size and position from OAM: X is 9-bit signed (the high table's bit), Y wraps at 256.</summary>
    private (int Width, int Height, int X, int Y) Placement(int sprite)
    {
        int high = Oam[0x200 + (sprite >> 2)] >> ((sprite & 3) * 2);
        var (width, height) = SpriteSize((high & 2) != 0);
        int x = Oam[sprite * 4] | ((high & 1) << 8);
        if (x >= 256) x -= 512;
        return (width, height, x, Oam[sprite * 4 + 1]);
    }
}
