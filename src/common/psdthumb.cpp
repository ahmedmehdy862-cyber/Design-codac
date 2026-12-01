// PSD/PSB embedded thumbnail extractor (image resource IDs 1033 / 1036).
// PSD format is big-endian. We only need the file prefix:
//   header(26) | color mode section | image resources section
#include "decode.h"
#include <cstring>

namespace dc {

static inline uint16_t be16(const uint8_t* p) { return (uint16_t)((p[0] << 8) | p[1]); }
static inline uint32_t be32(const uint8_t* p) {
    return ((uint32_t)p[0] << 24) | ((uint32_t)p[1] << 16) | ((uint32_t)p[2] << 8) | p[3];
}

bool psd_extract_thumbnail(const uint8_t* d, size_t n, std::vector<uint8_t>& jpegOut, uint32_t& w, uint32_t& h) {
    if (!d || n < 30 || memcmp(d, "8BPS", 4) != 0) return false;
    size_t off = 26;
    if (off + 4 > n) return false;
    uint32_t colorLen = be32(d + off);
    off += 4 + (size_t)colorLen;
    if (off + 4 > n) return false;
    uint32_t resLen = be32(d + off);
    size_t resStart = off + 4;
    size_t resEnd = resStart + resLen;
    if (resEnd > n) resEnd = n; // tolerate truncated prefix reads

    size_t p = resStart;
    while (p + 12 <= resEnd) {
        if (memcmp(d + p, "8BIM", 4) != 0 && memcmp(d + p, "8B64", 4) != 0) break;
        uint16_t id = be16(d + p + 4);
        size_t q = p + 6;
        uint8_t nameLen = d[q];
        size_t nameField = 1 + (size_t)nameLen;
        if (nameField & 1) nameField++; // padded to even
        q += nameField;
        if (q + 4 > resEnd) break;
        uint32_t dataSize = be32(d + q);
        q += 4;
        if (q + dataSize > resEnd) break;
        if (id == 1033 || id == 1036) {
            if (dataSize < 28) return false;
            const uint8_t* t = d + q;
            uint32_t format = be32(t + 0);
            uint32_t tw = be32(t + 4);
            uint32_t th = be32(t + 8);
            uint32_t compSize = be32(t + 20);
            // format 1 = kJpegRgb
            if (format != 1 || compSize == 0 || 28 + (size_t)compSize > dataSize) return false;
            if (tw == 0 || th == 0 || tw > 4096 || th > 4096) return false;
            jpegOut.assign(t + 28, t + 28 + compSize);
            w = tw; h = th;
            return true;
        }
        size_t advance = dataSize;
        if (advance & 1) advance++; // data padded to even
        p = q + advance;
    }
    return false;
}

} // namespace dc
