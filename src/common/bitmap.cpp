#include "decode.h"
#include <cstring>

namespace dc {

Fmt sniff(const uint8_t* d, size_t n) {
    if (!d || n < 8) return Fmt::Unknown;
    // PSD / PSB
    if (memcmp(d, "8BPS", 4) == 0 && n >= 6) {
        uint16_t ver = (uint16_t)((d[4] << 8) | d[5]);
        if (ver == 1) return Fmt::PSD;
        if (ver == 2) return Fmt::PSB;
        return Fmt::Unknown;
    }
    // AI saved with PDF compatibility is a plain PDF
    if (memcmp(d, "%PDF", 4) == 0) return Fmt::AI_PDF;
    // EPS with binary DOS preview header
    if (d[0] == 0xC5 && d[1] == 0xD0 && d[2] == 0xD3 && d[3] == 0xC6) return Fmt::EPS;
    // Plain PostScript (old AI / EPS without preview)
    if (memcmp(d, "%!PS", 4) == 0) return Fmt::EPS_TEXT;
    // SVG: skip BOM / whitespace, look for '<' then 'svg' or xml prolog
    size_t i = 0;
    if (n >= 3 && d[0] == 0xEF && d[1] == 0xBB && d[2] == 0xBF) i = 3;
    while (i < n && (d[i] == ' ' || d[i] == '\t' || d[i] == '\r' || d[i] == '\n')) i++;
    if (i < n && d[i] == '<') {
        size_t scan = n - i < 2048 ? n - i : 2048;
        for (size_t k = i; k + 4 <= i + scan; k++) {
            if (memcmp(d + k, "<svg", 4) == 0) return Fmt::SVG;
            if (k + 5 <= i + scan && memcmp(d + k, "<!DOC", 5) == 0) return Fmt::Unknown;
        }
    }
    return Fmt::Unknown;
}

void premultiply_alpha(Bitmap& b) {
    for (size_t i = 0; i + 3 < b.bgra.size(); i += 4) {
        uint32_t a = b.bgra[i + 3];
        b.bgra[i + 0] = (uint8_t)((b.bgra[i + 0] * a + 127) / 255);
        b.bgra[i + 1] = (uint8_t)((b.bgra[i + 1] * a + 127) / 255);
        b.bgra[i + 2] = (uint8_t)((b.bgra[i + 2] * a + 127) / 255);
    }
}

void swap_rb(Bitmap& b) {
    for (size_t i = 0; i + 3 < b.bgra.size(); i += 4) {
        uint8_t t = b.bgra[i];
        b.bgra[i] = b.bgra[i + 2];
        b.bgra[i + 2] = t;
    }
}

void scale_to_fit(Bitmap& b, uint32_t maxDim) {
    if (!b.ok() || maxDim == 0) return;
    uint32_t m = b.w > b.h ? b.w : b.h;
    if (m <= maxDim) return;
    double s = (double)maxDim / (double)m;
    uint32_t nw = b.w == m ? maxDim : (uint32_t)(b.w * s + 0.5);
    uint32_t nh = b.h == m ? maxDim : (uint32_t)(b.h * s + 0.5);
    if (nw == 0) nw = 1;
    if (nh == 0) nh = 1;
    std::vector<uint8_t> out((size_t)nw * nh * 4);
    for (uint32_t y = 0; y < nh; y++) {
        double sy = (y + 0.5) / s - 0.5;
        if (sy < 0) sy = 0;
        uint32_t y0 = (uint32_t)sy;
        uint32_t y1 = y0 + 1 < b.h ? y0 + 1 : y0;
        double fy = sy - y0;
        for (uint32_t x = 0; x < nw; x++) {
            double sx = (x + 0.5) / s - 0.5;
            if (sx < 0) sx = 0;
            uint32_t x0 = (uint32_t)sx;
            uint32_t x1 = x0 + 1 < b.w ? x0 + 1 : x0;
            double fx = sx - x0;
            const uint8_t* p00 = &b.bgra[((size_t)y0 * b.w + x0) * 4];
            const uint8_t* p01 = &b.bgra[((size_t)y0 * b.w + x1) * 4];
            const uint8_t* p10 = &b.bgra[((size_t)y1 * b.w + x0) * 4];
            const uint8_t* p11 = &b.bgra[((size_t)y1 * b.w + x1) * 4];
            uint8_t* dst = &out[((size_t)y * nw + x) * 4];
            for (int c = 0; c < 4; c++) {
                double v = p00[c] * (1 - fx) * (1 - fy) + p01[c] * fx * (1 - fy)
                         + p10[c] * (1 - fx) * fy + p11[c] * fx * fy;
                dst[c] = (uint8_t)(v + 0.5);
            }
        }
    }
    b.w = nw; b.h = nh; b.bgra.swap(out);
}

} // namespace dc
