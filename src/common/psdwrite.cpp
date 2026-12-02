// Minimal flat PSD writer (RGB, 8-bit, PackBits RLE). Produces a real PSD
// that Photoshop opens as a single flattened layer (the merged image).
#include "decode.h"

namespace dc {

static inline void put16be(std::vector<uint8_t>& o, uint16_t v) {
    o.push_back((uint8_t)(v >> 8)); o.push_back((uint8_t)v);
}
static inline void put32be(std::vector<uint8_t>& o, uint32_t v) {
    o.push_back((uint8_t)(v >> 24)); o.push_back((uint8_t)(v >> 16));
    o.push_back((uint8_t)(v >> 8)); o.push_back((uint8_t)v);
}

// PackBits RLE for one row; worst case grows 1/127, fine.
static void packbits_row(const uint8_t* src, uint32_t n, std::vector<uint8_t>& out) {
    uint32_t i = 0;
    while (i < n) {
        // find run length
        uint32_t run = 1;
        while (i + run < n && run < 128 && src[i + run] == src[i]) run++;
        if (run >= 3) {
            out.push_back((uint8_t)(257 - run));
            out.push_back(src[i]);
            i += run;
        } else {
            // literal block: collect until a run of 3 or 128 bytes.
            // Cap at exactly 128: header byte is len-1, and 128 would be a
            // PackBits NOP and corrupt the stream.
            uint32_t start = i;
            i += run;
            while (i < n && (i - start) < 128) {
                uint32_t r2 = 1;
                while (i + r2 < n && r2 < 128 && src[i + r2] == src[i]) r2++;
                if (r2 >= 3) break;
                if (i - start + r2 > 128) { i = start + 128; break; }
                i += r2;
            }
            uint32_t len = i - start;
            out.push_back((uint8_t)(len - 1));
            for (uint32_t k = 0; k < len; k++) out.push_back(src[start + k]);
        }
    }
}

// Writes a flattened RGB PSD. Alpha is kept when any pixel has alpha < 255.
bool psd_write(const Bitmap& b, std::vector<uint8_t>& outBytes) {
    if (!b.ok()) return false;
    if (b.w > 30000 || b.h > 30000) return false; // PSD v1 limit

    bool hasAlpha = false;
    for (size_t i = 3; i < b.bgra.size(); i += 4)
        if (b.bgra[i] != 255) { hasAlpha = true; break; }
    uint16_t channels = hasAlpha ? 4 : 3;

    // de-interleave to planes R,G,B[,A]
    size_t pixels = (size_t)b.w * b.h;
    std::vector<uint8_t> planeR(pixels), planeG(pixels), planeB(pixels), planeA;
    if (hasAlpha) planeA.resize(pixels);
    for (size_t i = 0; i < pixels; i++) {
        planeR[i] = b.bgra[i * 4 + 2];
        planeG[i] = b.bgra[i * 4 + 1];
        planeB[i] = b.bgra[i * 4 + 0];
        if (hasAlpha) planeA[i] = b.bgra[i * 4 + 3];
    }
    const std::vector<uint8_t>* planes[4] = { &planeR, &planeG, &planeB, &planeA };

    // RLE encode every row of every channel; PSD stores ALL row lengths first
    std::vector<std::vector<uint8_t>> rows;
    rows.reserve((size_t)channels * b.h);
    std::vector<uint16_t> rowLens;
    rowLens.reserve((size_t)channels * b.h);
    for (uint16_t c = 0; c < channels; c++) {
        for (uint32_t y = 0; y < b.h; y++) {
            std::vector<uint8_t> enc;
            packbits_row(planes[c]->data() + (size_t)y * b.w, b.w, enc);
            rowLens.push_back((uint16_t)enc.size());
            rows.push_back(std::move(enc));
        }
    }

    outBytes.clear();
    // header
    outBytes.insert(outBytes.end(), {'8', 'B', 'P', 'S'});
    put16be(outBytes, 1);                       // version
    for (int i = 0; i < 6; i++) outBytes.push_back(0);
    put16be(outBytes, channels);
    put32be(outBytes, b.h);
    put32be(outBytes, b.w);
    put16be(outBytes, 8);                       // depth
    put16be(outBytes, 3);                       // RGB
    put32be(outBytes, 0);                       // color mode data
    put32be(outBytes, 0);                       // image resources
    put32be(outBytes, 0);                       // layer/mask info
    put16be(outBytes, 1);                       // RLE compression
    for (uint16_t l : rowLens) put16be(outBytes, l);
    for (auto& r : rows) outBytes.insert(outBytes.end(), r.begin(), r.end());
    return true;
}

} // namespace dc
