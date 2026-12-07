#pragma once
#include <godot_cpp/classes/ref_counted.hpp>
#include <godot_cpp/classes/global_constants.hpp>
#include <godot_cpp/variant/packed_byte_array.hpp>
#include <cstdint>
using namespace godot;

/// The PlayStation 2 Graphics Synthesizer's memory layout: the arrangement that turns a rectangle of pixels into
/// the bytes local memory holds, and back. Pixels are not held in raster order. Memory is divided into 8 KiB pages,
/// pages into 32 blocks of 256 bytes and blocks into 4 columns of 64 bytes, and each pixel format arranges pixels
/// over that structure differently. A game that uploads a texture as 32-bit pixels and samples it as 4-bit texels
/// therefore reads back its own data rearranged, and converting it needs the same arrangement.
/// <para>
/// <c>pack</c> lays a rectangle of pixels out the way the GS stores them and returns the bytes of the pages the
/// rectangle occupies; <c>unpack</c> reads a rectangle out of those bytes the way the GS samples it. A texture
/// uploaded in one format and sampled in another is converted by packing it in the first and unpacking it in the
/// second. The rectangle starts at the buffer's first page, and <c>buffer_width</c> is the GS's own buffer width in
/// units of 64 pixels, which fixes how many pages a row of the buffer holds.
/// </para>
class NativePs2GraphicsLayout : public RefCounted {
 GDCLASS(NativePs2GraphicsLayout, RefCounted)
public:
 /// The pixel storage formats this owner lays out. The numbers are the GS's own PSM codes.
 enum Format {
  FORMAT_CT32 = 0, // PSMCT32: 32-bit pixels, 64 x 32 to a page.
  FORMAT_T8 = 19,  // PSMT8: 8-bit texels, 128 x 64 to a page.
  FORMAT_T4 = 20,  // PSMT4: 4-bit texels, 128 x 128 to a page.
 };
protected:
 static void _bind_methods();
public:
 /// The bytes of local memory a rectangle of pixels occupies, packed as the GS's host transfer sends them (32-bit
 /// pixels little-endian; 4-bit texels two to a byte, the first in the low nibble). Nothing for a request that is
 /// not a valid transfer.
 static PackedByteArray pack(int32_t format, int32_t buffer_width, int32_t width, int32_t height, const PackedByteArray &pixels);
 /// The pixels a rectangle of local memory holds, packed as the GS's host transfer sends them. Nothing for a request
 /// that is not a valid transfer.
 static PackedByteArray unpack(int32_t format, int32_t buffer_width, int32_t width, int32_t height, const PackedByteArray &memory);
 /// Uploads a rectangle of pixels into local memory the way the GS's host transfer writes it: the pixels land where
 /// the GS's layout puts them, and the memory keeps whatever else it held. The memory is returned, grown when the
 /// rectangle reaches past its end. Nothing for a request that is not a valid transfer.
 static PackedByteArray upload(int32_t format, int32_t buffer_width, int32_t width, int32_t height, const PackedByteArray &pixels, const PackedByteArray &memory, int32_t offset);
 /// The colours of a CSM1 palette in local memory: the 16 x 16 texels of the palette's block, in the order the GS
 /// looks them up, each colour four bytes as the GS holds it. Nothing for a block that holds no palette.
 static PackedByteArray Palette(int32_t block, const PackedByteArray &memory);
};
