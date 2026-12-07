#include "ps2_graphics_layout.hpp"
#include <godot_cpp/core/class_db.hpp>
#include <cstring>
namespace {
const int32_t PageBytes = 8192, BlockBytes = 256, ColumnBytes = 64, MemoryBytes = 4 << 20;
// The block order within a page; the same for both formats (a PSMCT32 page is 8 x 4 blocks, a PSMT4 page 4 x 8).
const int32_t Blocks32[4][8] = {
 { 0, 1, 4, 5, 16, 17, 20, 21 }, { 2, 3, 6, 7, 18, 19, 22, 23 },
 { 8, 9, 12, 13, 24, 25, 28, 29 }, { 10, 11, 14, 15, 26, 27, 30, 31 },
};
const int32_t Blocks4[8][4] = {
 { 0, 2, 8, 10 }, { 1, 3, 9, 11 }, { 4, 6, 12, 14 }, { 5, 7, 13, 15 },
 { 16, 18, 24, 26 }, { 17, 19, 25, 27 }, { 20, 22, 28, 30 }, { 21, 23, 29, 31 },
};
// A PSMCT32 column is 8 x 2 pixels of 16 words.
const int32_t Column32[2][8] = { { 0, 1, 4, 5, 8, 9, 12, 13 }, { 2, 3, 6, 7, 10, 11, 14, 15 } };
// A PSMT8 block holds 16 x 16 texels in four columns of 64 bytes; a column is four rows of 16 texels, and the
// texels of a row sit in this order. The odd columns take the even ones' halves the other way round.
const int32_t Column8[4][16] = {
 { 0, 4, 16, 20, 32, 36, 48, 52, 2, 6, 18, 22, 34, 38, 50, 54 },
 { 8, 12, 24, 28, 40, 44, 56, 60, 10, 14, 26, 30, 42, 46, 58, 62 },
 { 33, 37, 49, 53, 1, 5, 17, 21, 35, 39, 51, 55, 3, 7, 19, 23 },
 { 41, 45, 57, 61, 9, 13, 25, 29, 43, 47, 59, 63, 11, 15, 27, 31 },
};
// The even PSMT4 columns: four rows of 32 texels each, the nibbles of a column's texels in this order.
const int32_t Even4[4][32] = {
 { 0, 8, 32, 40, 64, 72, 96, 104, 2, 10, 34, 42, 66, 74, 98, 106, 4, 12, 36, 44, 68, 76, 100, 108, 6, 14, 38, 46, 70, 78, 102, 110 },
 { 16, 24, 48, 56, 80, 88, 112, 120, 18, 26, 50, 58, 82, 90, 114, 122, 20, 28, 52, 60, 84, 92, 116, 124, 22, 30, 54, 62, 86, 94, 118, 126 },
 { 65, 73, 97, 105, 1, 9, 33, 41, 67, 75, 99, 107, 3, 11, 35, 43, 69, 77, 101, 109, 5, 13, 37, 45, 71, 79, 103, 111, 7, 15, 39, 47 },
 { 81, 89, 113, 121, 17, 25, 49, 57, 83, 91, 115, 123, 19, 27, 51, 59, 85, 93, 117, 125, 21, 29, 53, 61, 87, 95, 119, 127, 23, 31, 55, 63 },
};
// A PSMT4 column is 32 x 4 texels of 128 nibbles; the odd columns take the even ones' halves the other way round,
// with the nibbles of each byte swapped.
struct Column4Table { int32_t value[8][32]; };
const Column4Table &Column4() {
 static const Column4Table table = [] {
  Column4Table built{};
  for (int32_t row = 0; row < 4; row++)
   for (int32_t x = 0; x < 32; x++) {
    built.value[row][x] = Even4[row][x];
    built.value[row + 4][x] = Even4[(row + 2) % 4][x] ^ 1;
   }
  return built;
 }();
 return table;
}
// The byte a PSMCT32 pixel occupies.
inline int32_t Address32(int32_t pages_per_row, int32_t x, int32_t y) {
 const int32_t page = y / 32 * pages_per_row + x / 64;
 const int32_t block = Blocks32[y % 32 / 8][x % 64 / 8];
 const int32_t word = y % 8 / 2 * 16 + Column32[y % 2][x % 8];
 return page * PageBytes + block * BlockBytes + word * 4;
}
// The byte a PSMT8 texel occupies.
inline int32_t Address8(int32_t pages_per_row, int32_t x, int32_t y) {
 const int32_t page = y / 64 * pages_per_row + x / 128;
 const int32_t block = Blocks32[y % 64 / 16][x % 128 / 16];
 const int32_t column = y % 16 / 4;
 const int32_t texel = column & 1 ? (x % 16 ^ 4) : x % 16;
 return page * PageBytes + block * BlockBytes + column * ColumnBytes + Column8[y % 4][texel];
}
// The nibble a PSMT4 texel occupies.
inline int32_t Address4(int32_t pages_per_row, int32_t x, int32_t y) {
 const int32_t page = y / 128 * pages_per_row + x / 128;
 const int32_t block = Blocks4[y % 128 / 16][x % 128 / 32];
 const int32_t column = y % 16 / 4;
 const int32_t nibble = Column4().value[(column & 1) * 4 + y % 4][x % 32];
 return (page * PageBytes + block * BlockBytes + column * ColumnBytes) * 2 + nibble;
}
// The place of a block in a page: its row and column in the page's block arrangement.
inline void BlockPlace(int32_t block, int32_t &row, int32_t &column) {
 row=0;column=0;
 for(int32_t r=0;r<4;r++)
  for(int32_t c=0;c<8;c++)
   if(Blocks32[r][c]==block){row=r;column=c;return;}
}
// The page geometry of a format: the texels to a page and the pages a buffer row holds.
inline int32_t PageWidth(int32_t format) { return format == NativePs2GraphicsLayout::FORMAT_CT32 ? 64 : 128; }
inline int32_t PageHeight(int32_t format) {
 if (format == NativePs2GraphicsLayout::FORMAT_CT32) return 32;
 if (format == NativePs2GraphicsLayout::FORMAT_T8) return 64;
 return 128;
}
inline int32_t PackedLength(int32_t format, int32_t width, int32_t height) {
 if (format == NativePs2GraphicsLayout::FORMAT_CT32) return width * height * 4;
 if (format == NativePs2GraphicsLayout::FORMAT_T8) return width * height;
 return (width * height + 1) / 2;
}
// The pages a rectangle occupies, and the bytes they hold. Nothing for a request that is not a valid transfer.
bool Grid(int32_t format, int32_t buffer_width, int32_t width, int32_t height, int32_t &pages_per_row, int64_t &length) {
 if (format != NativePs2GraphicsLayout::FORMAT_CT32 && format != NativePs2GraphicsLayout::FORMAT_T8
  && format != NativePs2GraphicsLayout::FORMAT_T4) return false;
 if (buffer_width <= 0 || width <= 0 || height <= 0) return false;
 // A PSMT8 or PSMT4 buffer is a whole number of 128-texel pages wide.
 if (format != NativePs2GraphicsLayout::FORMAT_CT32 && buffer_width % 2 != 0) return false;
 // A rectangle must lie within its buffer's width.
 if (width > buffer_width * 64) return false;
 pages_per_row = buffer_width * 64 / PageWidth(format);
 const int32_t rows = (height + PageHeight(format) - 1) / PageHeight(format);
 length = (int64_t)pages_per_row * rows * PageBytes;
 // The GS's local memory holds 4 MiB.
 return length <= MemoryBytes;
}
}
void NativePs2GraphicsLayout::_bind_methods(){
 ClassDB::bind_static_method("NativePs2GraphicsLayout",D_METHOD("pack","format","buffer_width","width","height","pixels"),&NativePs2GraphicsLayout::pack);
 ClassDB::bind_static_method("NativePs2GraphicsLayout",D_METHOD("unpack","format","buffer_width","width","height","memory"),&NativePs2GraphicsLayout::unpack);
 ClassDB::bind_static_method("NativePs2GraphicsLayout",D_METHOD("upload","format","buffer_width","width","height","pixels","memory","offset"),&NativePs2GraphicsLayout::upload);
 ClassDB::bind_static_method("NativePs2GraphicsLayout",D_METHOD("Palette","block","memory"),&NativePs2GraphicsLayout::Palette);
 BIND_CONSTANT(FORMAT_CT32);
 BIND_CONSTANT(FORMAT_T8);
 BIND_CONSTANT(FORMAT_T4);
}
PackedByteArray NativePs2GraphicsLayout::pack(int32_t format,int32_t buffer_width,int32_t width,int32_t height,const PackedByteArray &pixels){
 int32_t pages_per_row=0;int64_t length=0;
 if(!Grid(format,buffer_width,width,height,pages_per_row,length))return PackedByteArray();
 if((int64_t)pixels.size()!=PackedLength(format,width,height))return PackedByteArray();
 PackedByteArray memory;memory.resize((int32_t)length);
 uint8_t *bytes=memory.ptrw();
 const uint8_t *source=pixels.ptr();
 for(int32_t row=0;row<height;row++)
  for(int32_t column=0;column<width;column++){
   const int32_t i=row*width+column;
   if(format==FORMAT_CT32){std::memcpy(&bytes[Address32(pages_per_row,column,row)],source+i*4,4);continue;}
   if(format==FORMAT_T8){bytes[Address8(pages_per_row,column,row)]=source[i];continue;}
   const int32_t texel=(source[i/2]>>(i%2*4))&0xf;
   const int32_t nibble=Address4(pages_per_row,column,row);
   const int32_t shift=nibble%2*4;
   bytes[nibble/2]=(uint8_t)(bytes[nibble/2]&~(0xf<<shift)|texel<<shift);
  }
 return memory;
}
PackedByteArray NativePs2GraphicsLayout::unpack(int32_t format,int32_t buffer_width,int32_t width,int32_t height,const PackedByteArray &memory){
 int32_t pages_per_row=0;int64_t length=0;
 if(!Grid(format,buffer_width,width,height,pages_per_row,length))return PackedByteArray();
 if((int64_t)memory.size()<length)return PackedByteArray();
 PackedByteArray pixels;pixels.resize(PackedLength(format,width,height));
 uint8_t *target=pixels.ptrw();
 const uint8_t *bytes=memory.ptr();
 for(int32_t row=0;row<height;row++)
  for(int32_t column=0;column<width;column++){
   const int32_t i=row*width+column;
   if(format==FORMAT_CT32){std::memcpy(target+i*4,&bytes[Address32(pages_per_row,column,row)],4);continue;}
   if(format==FORMAT_T8){target[i]=bytes[Address8(pages_per_row,column,row)];continue;}
   const int32_t nibble=Address4(pages_per_row,column,row);
   target[i/2]=(uint8_t)(target[i/2]|((bytes[nibble/2]>>(nibble%2*4))&0xf)<<(i%2*4));
  }
 return pixels;
}
PackedByteArray NativePs2GraphicsLayout::upload(int32_t format,int32_t buffer_width,int32_t width,int32_t height,const PackedByteArray &pixels,const PackedByteArray &memory,int32_t offset){
 int32_t pages_per_row=0;int64_t length=0;
 if(!Grid(format,buffer_width,width,height,pages_per_row,length))return PackedByteArray();
 if((int64_t)pixels.size()!=PackedLength(format,width,height))return PackedByteArray();
 if(offset<0)return PackedByteArray();
 // The memory keeps what it held: a host transfer writes the pixels of the rectangle and nothing else, so the pages
 // the buffer does not fill are left as they were.
 PackedByteArray out=memory;
 if((int64_t)out.size()<(int64_t)offset+length)out.resize((int32_t)((int64_t)offset+length));
 uint8_t *bytes=out.ptrw();
 const uint8_t *source=pixels.ptr();
 for(int32_t row=0;row<height;row++)
  for(int32_t column=0;column<width;column++){
   const int32_t i=row*width+column;
   if(format==FORMAT_CT32){const int32_t at=offset+Address32(pages_per_row,column,row);std::memcpy(&bytes[at],source+i*4,4);continue;}
   if(format==FORMAT_T8){bytes[offset+Address8(pages_per_row,column,row)]=source[i];continue;}
   const int32_t nibble=Address4(pages_per_row,column,row);
   const int32_t at=offset+nibble/2;
   const int32_t shift=nibble%2*4;
   const uint8_t texel=(source[i/2]>>(i%2*4))&0xf;
   bytes[at]=(uint8_t)(bytes[at]&~(0xf<<shift)|texel<<shift);
  }
 return out;
}
PackedByteArray NativePs2GraphicsLayout::Palette(int32_t block,const PackedByteArray &memory){
 const int32_t page=block/32,index=block%32;
 if(page<0||index<0||index>31)return PackedByteArray();
 if((int64_t)memory.size()<(int64_t)(page+1)*PageBytes)return PackedByteArray();
 // A palette is a 16 x 16 square of 32-bit texels, so it sits in four blocks that lie in the page.
 int32_t row=0,column=0;BlockPlace(index,row,column);
 if(column>6||row>2)return PackedByteArray();
 const uint8_t *bytes=memory.ptr()+page*PageBytes;
 PackedByteArray colours;colours.resize(256*4);
 uint8_t *target=colours.ptrw();
 for(int32_t i=0;i<256;i++){
  // The GS looks a colour up with the index's third and fourth bits swapped.
  const int32_t swapped=(i&0xe7)|((i&8)<<1)|((i&0x10)>>1);
  const int32_t at=Address32(1,column*8+(swapped&15),row*8+(swapped>>4));
  std::memcpy(target+i*4,bytes+at,4);
 }
 return colours;
}
