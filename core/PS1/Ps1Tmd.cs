// SPDX-License-Identifier: AGPL-3.0-only
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace Wol.Engine.PS1;

public enum TmdPrimitiveKind { Polygon = 1, Line = 2, Sprite = 3 }

/// <summary>
/// One TMD primitive, decoded from its packet (olen, ilen, flag, mode). Mode: bits 5-7 the kind; for polygons bit 4
/// Gouraud (IIP), 3 quad, 2 textured (TME), 1 semi-transparent (ABE), 0 texture unmodulated (TGE). Flag: bit 0 no
/// light-source calculation (LGT), 1 two-sided (FCE), 2 per-vertex gradation colours (GRD).
/// </summary>
public sealed class TmdPrimitive
{
    public required TmdPrimitiveKind Kind { get; init; }
    public required int Mode { get; init; }
    public required int Flag { get; init; }
    public required int Corners { get; init; }
    public required ushort[] Vertices { get; init; }
    /// <summary>Normal index per corner (one repeated for flat lit polygons); empty when unlit.</summary>
    public required ushort[] Normals { get; init; }
    /// <summary>RGB per corner (one colour repeated when flat); empty when lit and textured.</summary>
    public required byte[] Colors { get; init; }
    /// <summary>(u, v) per corner when textured.</summary>
    public required byte[] Uv { get; init; }
    public int Clut { get; init; }
    public int TexturePage { get; init; }
    /// <summary>Sprite width and height (free-size sprites store them; fixed sizes are 1, 8 or 16).</summary>
    public int SpriteWidth { get; init; }
    public int SpriteHeight { get; init; }

    public bool Lit => (Flag & 1) == 0;
    public bool DoubleSided => (Flag & 2) != 0;
    public bool Gradation => (Flag & 4) != 0;
    public bool Gouraud => (Mode & 0x10) != 0;
    public bool Quad => (Mode & 8) != 0;
    public bool Textured => Kind == TmdPrimitiveKind.Sprite || Kind == TmdPrimitiveKind.Polygon && (Mode & 4) != 0;
    public bool SemiTransparent => (Mode & 2) != 0;
    public bool RawTexture => (Mode & 1) != 0;
}

public sealed class TmdObject
{
    public required short[] Vertices { get; init; }
    public required short[] Normals { get; init; }
    public required TmdPrimitive[] Primitives { get; init; }
    public required int Scale { get; init; }
}

/// <summary>
/// PlayStation TMD (magic 0x41): u32 flags (bit 0 FIXP: object pointers are memory addresses), u32 object count,
/// 28-byte object entries (vertex top/count, normal top/count, primitive top/count, scale). Pointers are relative
/// to the object table (+12). One decoder for every field, battle and map model in this format.
/// </summary>
public static class Ps1Tmd
{
    public const uint Magic = 0x41;

    public static TmdObject[] Decode(byte[] file, int start = 0)
    {
        var data = file.AsSpan(start);
        if (data.Length < 12) throw new InvalidDataException("TMD: truncated header.");
        uint magic = BinaryPrimitives.ReadUInt32LittleEndian(data), flags = BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
        int count = BinaryPrimitives.ReadInt32LittleEndian(data[8..]);
        if (magic != Magic) throw new InvalidDataException($"TMD: magic {magic:#x} is not 0x41.");
        if ((flags & 1) != 0) throw new InvalidDataException("TMD: FIXP header flag (pointers already relocated to memory addresses) is not decodable from a file.");
        if (flags != 0) throw new InvalidDataException($"TMD: unknown header flags {flags:#x}.");
        if (count < 1 || count > 4096 || 12 + count * 28 > data.Length) throw new InvalidDataException($"TMD: {count} objects do not fit {data.Length} bytes.");
        var objects = new TmdObject[count];
        for (int index = 0; index < count; index++)
        {
            try { objects[index] = DecodeObject(file, start, index, count); }
            catch (InvalidDataException error) { throw new InvalidDataException($"TMD object {index}: {error.Message}", error); }
        }
        return objects;
    }

    private static TmdObject DecodeObject(byte[] file, int start, int index, int count)
    {
        var data = file.AsSpan(start);
        int entry = 12 + index * 28, table = 12;
        int U32(int at) => BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(start + at));
        int verticesAt = U32(entry) + table, vertexCount = U32(entry + 4), normalsAt = U32(entry + 8) + table, normalCount = U32(entry + 12);
        int primitivesAt = U32(entry + 16) + table, primitiveCount = U32(entry + 20), scale = U32(entry + 24);
        int body = 12 + count * 28;
        if (vertexCount is < 0 or > 65535 || verticesAt < body || verticesAt + vertexCount * 8 > data.Length) throw new InvalidDataException($"vertex table ({vertexCount} at {verticesAt:#x}) leaves the file.");
        if (normalCount is < 0 or > 65535 || normalCount != 0 && (normalsAt < body || normalsAt + normalCount * 8 > data.Length)) throw new InvalidDataException($"normal table ({normalCount} at {normalsAt:#x}) leaves the file.");
        if (primitiveCount is < 0 or > 65535 || primitivesAt < body || primitivesAt > data.Length) throw new InvalidDataException($"primitive table ({primitiveCount} at {primitivesAt:#x}) leaves the file.");
        var vertices = new short[vertexCount * 3]; var normals = new short[normalCount * 3];
        for (int vertex = 0; vertex < vertexCount; vertex++) for (int axis = 0; axis < 3; axis++) vertices[vertex * 3 + axis] = BinaryPrimitives.ReadInt16LittleEndian(data[(verticesAt + vertex * 8 + axis * 2)..]);
        for (int normal = 0; normal < normalCount; normal++) for (int axis = 0; axis < 3; axis++) normals[normal * 3 + axis] = BinaryPrimitives.ReadInt16LittleEndian(data[(normalsAt + normal * 8 + axis * 2)..]);
        var primitives = new TmdPrimitive[primitiveCount]; int cursor = primitivesAt;
        for (int primitive = 0; primitive < primitiveCount; primitive++)
        {
            if (cursor + 4 > data.Length) throw new InvalidDataException($"primitive {primitive} header leaves the file.");
            int ilen = data[cursor + 1], flag = data[cursor + 2], mode = data[cursor + 3];
            if (cursor + 4 + ilen * 4 > data.Length) throw new InvalidDataException($"primitive {primitive} ({ilen} words) leaves the file.");
            try { primitives[primitive] = Primitive(file[(start + cursor + 4)..(start + cursor + 4 + ilen * 4)], flag, mode); }
            catch (InvalidDataException error) { throw new InvalidDataException($"primitive {primitive} (flag {flag:#x}, mode {mode:#x}): {error.Message}", error); }
            foreach (ushort vertex in primitives[primitive].Vertices) if (vertex >= vertexCount) throw new InvalidDataException($"primitive {primitive} uses vertex {vertex} of {vertexCount}.");
            foreach (ushort normal in primitives[primitive].Normals) if (normal >= normalCount) throw new InvalidDataException($"primitive {primitive} uses normal {normal} of {normalCount}.");
            cursor += 4 + ilen * 4;
        }
        return new() { Vertices = vertices, Normals = normals, Primitives = primitives, Scale = scale };
    }

    /// <summary>The packet body of one primitive; its length must be exactly what its flag and mode define.</summary>
    public static TmdPrimitive Primitive(byte[] body, int flag, int mode)
    {
        if ((flag & ~7) != 0) throw new InvalidDataException($"unknown primitive flag bits {flag:#x}.");
        int code = mode >> 5, at = 0;
        ushort U16(int offset) => BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(offset));
        void Need(int bytes) { if (at + bytes > body.Length) throw new InvalidDataException($"packet of {body.Length / 4} words is shorter than its flag/mode layout."); }
        byte[] ReadColors(int count) { Need(count * 4); var colors = new byte[count * 3]; for (int c = 0; c < count; c++) { colors[c * 3] = body[at]; colors[c * 3 + 1] = body[at + 1]; colors[c * 3 + 2] = body[at + 2]; at += 4; } return colors; }
        void Done() { if (at != body.Length) throw new InvalidDataException($"packet has {body.Length / 4} words; its flag/mode layout uses {at / 4}."); }
        if (code == 1)
        {
            bool gouraud = (mode & 0x10) != 0, quad = (mode & 8) != 0, textured = (mode & 4) != 0, lit = (flag & 1) == 0, gradation = (flag & 4) != 0;
            int corners = quad ? 4 : 3; var uv = new byte[textured ? corners * 2 : 0]; int clut = 0, page = 0;
            if (textured)
            {
                Need(corners * 4);
                for (int c = 0; c < corners; c++) { uv[c * 2] = body[at + c * 4]; uv[c * 2 + 1] = body[at + c * 4 + 1]; }
                clut = U16(at + 2); page = U16(at + 6); at += corners * 4;
            }
            // Lit textured primitives take their colour from lighting; the others store one colour, or one per corner
            // when Gouraud (unlit) or gradation (untextured) is set.
            int colorCount = lit && textured ? 0 : (lit ? gradation : gouraud || gradation) ? corners : 1;
            var colors = ReadColors(colorCount);
            ushort[] vertices = new ushort[corners], normals;
            if (lit)
            {
                if (gouraud)
                {
                    Need(corners * 4); normals = new ushort[corners];
                    for (int c = 0; c < corners; c++) { normals[c] = U16(at + c * 4); vertices[c] = U16(at + c * 4 + 2); }
                    at += corners * 4;
                }
                else
                {
                    int words = (corners + 1 + 1) / 2; Need(words * 4); normals = [U16(at)];
                    for (int c = 0; c < corners; c++) vertices[c] = U16(at + 2 + c * 2);
                    at += words * 4;
                }
            }
            else
            {
                int words = (corners + 1) / 2; Need(words * 4); normals = [];
                for (int c = 0; c < corners; c++) vertices[c] = U16(at + c * 2);
                at += words * 4;
            }
            Done();
            return new() { Kind = TmdPrimitiveKind.Polygon, Mode = mode, Flag = flag, Corners = corners, Vertices = vertices, Normals = normals, Colors = colors, Uv = uv, Clut = clut, TexturePage = page };
        }
        if (code == 2)
        {
            if ((mode & 0x0d) != 0) throw new InvalidDataException($"line mode bits {mode & 0x0d:#x} are not defined.");
            var colors = ReadColors((mode & 0x10) != 0 || (flag & 4) != 0 ? 2 : 1);
            Need(4); ushort[] vertices = [U16(at), U16(at + 2)]; at += 4; Done();
            return new() { Kind = TmdPrimitiveKind.Line, Mode = mode, Flag = flag, Corners = 2, Vertices = vertices, Normals = [], Colors = colors, Uv = [] };
        }
        if (code == 3)
        {
            int size = mode >> 3 & 3;
            Need(8); ushort vertex = U16(at); int page = U16(at + 2); byte u = body[at + 4], v = body[at + 5]; int clut = U16(at + 6); at += 8;
            int width = size switch { 1 => 1, 2 => 8, _ => 16 }, height = width;
            if (size == 0) { Need(4); width = U16(at); height = U16(at + 2); at += 4; }
            Done();
            return new() { Kind = TmdPrimitiveKind.Sprite, Mode = mode, Flag = flag, Corners = 1, Vertices = [vertex], Normals = [], Colors = [], Uv = [u, v], Clut = clut, TexturePage = page, SpriteWidth = width, SpriteHeight = height };
        }
        throw new InvalidDataException($"primitive code {code} (mode {mode:#x}) is not a polygon, line or sprite.");
    }
}
