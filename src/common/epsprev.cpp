// EPS: extract the embedded TIFF preview from a DOS-style EPS binary header.
// Header (little-endian): magic C5 D0 D3 C6, then uint32 pairs:
//   psStart, psLen, wmfStart, wmfLen, tiffStart, tiffLen
#include "decode.h"

namespace dc {

static inline uint32_t le32(const uint8_t* p) {
    return ((uint32_t)p[0]) | ((uint32_t)p[1] << 8) | ((uint32_t)p[2] << 16) | ((uint32_t)p[3] << 24);
}

bool eps_extract_preview(const uint8_t* d, size_t n, std::vector<uint8_t>& tiffOut) {
    if (!d || n < 30) return false;
    if (!(d[0] == 0xC5 && d[1] == 0xD0 && d[2] == 0xD3 && d[3] == 0xC6)) return false;
    uint32_t tiffStart = le32(d + 20);
    uint32_t tiffLen = le32(d + 24);
    if (tiffStart == 0 || tiffLen == 0) return false;
    if ((uint64_t)tiffStart + tiffLen > n) return false;
    tiffOut.assign(d + tiffStart, d + tiffStart + tiffLen);
    return true;
}

} // namespace dc
