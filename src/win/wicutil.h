// Windows helpers: WIC decode/encode and HBITMAP creation.
#pragma once
#include <windows.h>
#include "../common/decode.h"

namespace dcw {

// Decode image bytes (JPEG, TIFF, PNG, BMP, GIF) via WIC into straight BGRA.
bool wic_decode(const uint8_t* d, size_t n, dc::Bitmap& out);

// Encode bitmap to file. fmt: 0=png 1=jpg 2=bmp 3=tiff
bool wic_encode(const dc::Bitmap& b, const wchar_t* path, int fmt);

// Create a 32bpp HBITMAP. Set premult=true when handing to the shell with WTSAT_ARGB.
HBITMAP hbmp_from_bitmap(const dc::Bitmap& b, bool premult);

} // namespace dcw
