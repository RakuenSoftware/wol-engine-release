using System;
using System.Collections.Generic;

namespace Wol.Engine.PS1;

/// <summary>A PlayStation GPU polygon corner: screen position, texture coordinate and 0..255 colour.</summary>
public readonly record struct Ps1Corner(int X, int Y, int U, int V, int R, int G, int B);

/// <summary>
/// Software PlayStation 1 2D GPU canvas: 1024×512 16-bit VRAM, TIM loader, reverse ordering table (ClearOTagR,
/// AddPrim, DrawOTag), textured/plain flat or Gouraud triangles and quads, 4-mode semi-transparency, 4×4 dithering,
/// and 32-level background transfer LUT output in RGBA8.
/// </summary>
public sealed class Ps1GpuCanvas
{
    public const int FrameWidth = 320, FrameHeight = 224;

    /// <summary>The PlayStation's video memory, 1024 by 512 16-bit words.</summary>
    public readonly ushort[] Vram = new ushort[1024 * 512];

    // For each possible 5-bit background level, the GPU's resulting channel value. Keeping the transfer for all
    // 32 levels preserves saturation between primitives, including subtract-then-add over the live field.
    private byte[] _pixels = Array.Empty<byte>();
    private static byte[]? _identity;
    private int _levels;
    private List<Action>[] _order = Array.Empty<List<Action>>();

    private int _pageX, _pageY, _blend, _depth;
    private bool _dither;
    private int _areaLeft, _areaTop, _areaRight = FrameWidth, _areaBottom = FrameHeight;

    private static readonly int[,] Dither = { { -4, 0, -3, 1 }, { 2, -2, 3, -1 }, { -3, 1, -4, 0 }, { 3, -1, 2, -2 } };

    public ReadOnlySpan<byte> Pixels => _pixels;
    public int Levels => _levels;
    public int ImageHeight => FrameHeight * _levels;

    /// <summary>Copies a rectangle of 16-bit words to video memory (libgpu's LoadImage).</summary>
    public void LoadImage(int x, int y, int width, int height, byte[] data, int at)
    {
        for (int row = 0; row < height; row++)
            for (int column = 0; column < width; column++)
                Vram[((y + row) & 511) * 1024 + ((x + column) & 1023)] = BitConverter.ToUInt16(data, at + (row * width + column) * 2);
    }

    /// <summary>Loads a TIM at <paramref name="at"/> of <paramref name="data"/> where its header places it: its palettes, then its picture.</summary>
    public void LoadTim(byte[] data, int at)
    {
        int flags = BitConverter.ToInt32(data, at + 4), block = at + 8;
        if ((flags & 8) != 0)
        {
            LoadImage(BitConverter.ToUInt16(data, block + 4), BitConverter.ToUInt16(data, block + 6), BitConverter.ToUInt16(data, block + 8), BitConverter.ToUInt16(data, block + 10), data, block + 12);
            block += BitConverter.ToInt32(data, block);
        }
        LoadImage(BitConverter.ToUInt16(data, block + 4), BitConverter.ToUInt16(data, block + 6), BitConverter.ToUInt16(data, block + 8), BitConverter.ToUInt16(data, block + 10), data, block + 12);
    }

    /// <summary>Starts a frame with an ordering table of <paramref name="entries"/> and the draw environment's mode.</summary>
    public void BeginFrame(int entries, bool black, int page, bool dither)
    {
        DrawMode(page, dither);
        DrawArea(0, 0, FrameWidth, FrameHeight);
        if (_order.Length != entries)
        {
            _order = new List<Action>[entries];
            for (int i = 0; i < entries; i++) _order[i] = new List<Action>();
        }
        foreach (var entry in _order) entry.Clear();
        _levels = black ? 1 : 32;
        int size = FrameWidth * FrameHeight * _levels * 4;
        if (_pixels.Length != size) _pixels = new byte[size];
        if (black) Array.Clear(_pixels);
        else
        {
            if (_identity == null)
            {
                _identity = new byte[FrameWidth * FrameHeight * 32 * 4];
                for (int level = 0; level < 32; level++)
                    for (int pixel = 0; pixel < FrameWidth * FrameHeight; pixel++)
                    {
                        int at = (level * FrameWidth * FrameHeight + pixel) * 4;
                        _identity[at] = _identity[at + 1] = _identity[at + 2] = (byte)level;
                    }
            }
            Buffer.BlockCopy(_identity, 0, _pixels, 0, size);
        }
    }

    /// <summary>Puts a primitive at the head of an ordering-table entry (AddPrim): it is drawn before those already there.</summary>
    public void Order(int entry, Action primitive) => _order[entry].Insert(0, primitive);

    /// <summary>Draws the ordering table (DrawOTag), its last entry first, updating <see cref="Pixels"/>.</summary>
    public void EndFrame()
    {
        for (int entry = _order.Length - 1; entry >= 0; entry--)
            foreach (var primitive in _order[entry]) primitive();
    }

    /// <summary>Sets the draw mode (a DR_TPAGE primitive): the texture page and whether polygons are dithered.</summary>
    public void DrawMode(int page, bool dither)
    {
        Page(page);
        _dither = dither;
    }

    /// <summary>Sets the draw area (a DR_AREA primitive): only pixels within the rectangle are drawn.</summary>
    public void DrawArea(int x, int y, int width, int height)
    {
        (_areaLeft, _areaTop) = (Math.Max(0, x), Math.Max(0, y));
        (_areaRight, _areaBottom) = (Math.Min(FrameWidth, x + width), Math.Min(FrameHeight, y + height));
    }

    private void Page(int page)
    {
        _pageX = (page & 15) * 64;
        _pageY = (page & 16) * 16;
        _blend = (page >> 5) & 3;
        _depth = (page >> 7) & 3;
    }

    /// <summary>A sprite (SPRT) of the current texture page: its texels from (u, v) on, modulated by (r, g, b).</summary>
    public void Sprite(int x, int y, int width, int height, int u, int v, int clut, int r, int g, int b, bool semi)
    {
        for (int row = 0; row < height; row++)
        {
            int py = y + row;
            if (py < 0 || py >= FrameHeight) continue;
            for (int column = 0; column < width; column++)
            {
                int px = x + column;
                if (px < 0 || px >= FrameWidth) continue;
                ushort texel = Texel(u + column, v + row, clut);
                if (texel == 0) continue;
                Plot(px, py, Math.Min(31, (texel & 31) * r >> 7), Math.Min(31, (texel >> 5 & 31) * g >> 7), Math.Min(31, (texel >> 10 & 31) * b >> 7), semi && (texel & 0x8000) != 0);
            }
        }
    }

    /// <summary>A plain rectangle (TILE) of one colour.</summary>
    public void Tile(int x, int y, int width, int height, int r, int g, int b, bool semi)
    {
        for (int py = Math.Max(0, y); py < Math.Min(FrameHeight, y + height); py++)
            for (int px = Math.Max(0, x); px < Math.Min(FrameWidth, x + width); px++)
                Plot(px, py, r >> 3, g >> 3, b >> 3, semi);
    }

    /// <summary>A triangle or quad (corners 0, 1, 2 and then 1, 2, 3), textured or plain, Gouraud or flat.</summary>
    public void Polygon(ReadOnlySpan<Ps1Corner> corners, int page, int clut, bool gouraud, bool semi)
    {
        if (page >= 0) Page(page);
        Triangle(corners[0], corners[1], corners[2], page >= 0, clut, gouraud, semi, corners[0]);
        if (corners.Length == 4) Triangle(corners[1], corners[2], corners[3], page >= 0, clut, gouraud, semi, corners[0]);
    }

    private void Triangle(Ps1Corner a, Ps1Corner b, Ps1Corner c, bool textured, int clut, bool gouraud, bool semi, Ps1Corner flat)
    {
        int left = Math.Min(a.X, Math.Min(b.X, c.X)), right = Math.Max(a.X, Math.Max(b.X, c.X));
        int top = Math.Min(a.Y, Math.Min(b.Y, c.Y)), bottom = Math.Max(a.Y, Math.Max(b.Y, c.Y));
        if (right - left > 1023 || bottom - top > 511) return;
        long area = (long)(b.X - a.X) * (c.Y - a.Y) - (long)(c.X - a.X) * (b.Y - a.Y);
        if (area == 0) return;
        if (area < 0) { (b, c) = (c, b); area = -area; }
        bool dither = _dither && (gouraud || textured);
        for (int y = Math.Max(0, top); y <= Math.Min(FrameHeight - 1, bottom); y++)
            for (int x = Math.Max(0, left); x <= Math.Min(FrameWidth - 1, right); x++)
            {
                long wa = Edge(b, c, x, y), wb = Edge(c, a, x, y), wc = Edge(a, b, x, y);
                if (!Inside(wa, b, c) || !Inside(wb, c, a) || !Inside(wc, a, b)) continue;
                int r = flat.R, g = flat.G, bl = flat.B;
                if (gouraud)
                {
                    r = (int)((a.R * wa + b.R * wb + c.R * wc) / area);
                    g = (int)((a.G * wa + b.G * wb + c.G * wc) / area);
                    bl = (int)((a.B * wa + b.B * wb + c.B * wc) / area);
                }
                int d = dither ? Dither[y & 3, x & 3] : 0;
                if (!textured)
                {
                    Plot(x, y, Cut(r + d), Cut(g + d), Cut(bl + d), semi);
                    continue;
                }
                ushort texel = Texel((int)((a.U * wa + b.U * wb + c.U * wc) / area), (int)((a.V * wa + b.V * wb + c.V * wc) / area), clut);
                if (texel == 0) continue;
                if (dither) Plot(x, y, Cut(((texel & 31) * r >> 4) + d), Cut(((texel >> 5 & 31) * g >> 4) + d), Cut(((texel >> 10 & 31) * bl >> 4) + d), semi && (texel & 0x8000) != 0);
                else Plot(x, y, Math.Min(31, (texel & 31) * r >> 7), Math.Min(31, (texel >> 5 & 31) * g >> 7), Math.Min(31, (texel >> 10 & 31) * bl >> 7), semi && (texel & 0x8000) != 0);
            }

        static long Edge(Ps1Corner p, Ps1Corner q, int x, int y) => (long)(q.X - p.X) * (y - p.Y) - (long)(q.Y - p.Y) * (x - p.X);
        static bool Inside(long weight, Ps1Corner p, Ps1Corner q) => weight > 0 || weight == 0 && (q.Y < p.Y || q.Y == p.Y && q.X > p.X);
        static int Cut(int value) => Math.Clamp(value, 0, 255) >> 3;
    }

    private ushort Texel(int u, int v, int clut)
    {
        u &= 255;
        int row = ((_pageY + (v & 255)) & 511) * 1024, palette = (clut >> 6 & 511) * 1024 + (clut & 63) * 16;
        return _depth switch
        {
            0 => Vram[palette + (Vram[row + ((_pageX + (u >> 2)) & 1023)] >> ((u & 3) * 4) & 15)],
            1 => Vram[palette + (Vram[row + ((_pageX + (u >> 1)) & 1023)] >> ((u & 1) * 8) & 255)],
            _ => Vram[row + ((_pageX + u) & 1023)],
        };
    }

    private void Plot(int x, int y, int r, int g, int b, bool semi)
    {
        if (x < _areaLeft || x >= _areaRight || y < _areaTop || y >= _areaBottom) return;
        for (int level = 0; level < _levels; level++)
        {
            int i = ((level * FrameHeight + y) * FrameWidth + x) * 4;
            if (!semi)
            {
                (_pixels[i], _pixels[i + 1], _pixels[i + 2]) = ((byte)r, (byte)g, (byte)b);
                continue;
            }
            switch (_blend)
            {
                case 0:
                    (_pixels[i], _pixels[i + 1], _pixels[i + 2]) = ((byte)((_pixels[i] + r) >> 1), (byte)((_pixels[i + 1] + g) >> 1), (byte)((_pixels[i + 2] + b) >> 1));
                    break;
                case 1:
                    (_pixels[i], _pixels[i + 1], _pixels[i + 2]) = ((byte)Math.Min(31, _pixels[i] + r), (byte)Math.Min(31, _pixels[i + 1] + g), (byte)Math.Min(31, _pixels[i + 2] + b));
                    break;
                case 2:
                    (_pixels[i], _pixels[i + 1], _pixels[i + 2]) = ((byte)Math.Max(0, _pixels[i] - r), (byte)Math.Max(0, _pixels[i + 1] - g), (byte)Math.Max(0, _pixels[i + 2] - b));
                    break;
                default:
                    (_pixels[i], _pixels[i + 1], _pixels[i + 2]) = ((byte)Math.Min(31, _pixels[i] + (r >> 2)), (byte)Math.Min(31, _pixels[i + 1] + (g >> 2)), (byte)Math.Min(31, _pixels[i + 2] + (b >> 2)));
                    break;
            }
        }
    }
}
