// SVG render via lunasvg (MIT). Output bitmap layout is whatever lunasvg
// returns; svg_decode normalizes it to our BGRA (not premultiplied) format.
#include "decode.h"
#include <lunasvg.h>
#include <cstring>

namespace dc {

bool svg_decode(const uint8_t* d, size_t n, uint32_t maxDim, Bitmap& out) {
    if (!d || n == 0) return false;
    auto doc = lunasvg::Document::loadFromData((const char*)d, n);
    if (!doc) return false;
    float iw = doc->width();
    float ih = doc->height();
    if (iw <= 0 || ih <= 0) return false;
    if (maxDim == 0) maxDim = 256;
    float m = iw > ih ? iw : ih;
    float s = m > (float)maxDim ? (float)maxDim / m : 1.0f;
    int tw = (int)(iw * s + 0.5f);
    int th = (int)(ih * s + 0.5f);
    if (tw < 1) tw = 1;
    if (th < 1) th = 1;
    lunasvg::Bitmap bmp = doc->renderToBitmap(tw, th, 0x00000000); // transparent bg
    if (bmp.isNull()) return false;
    out.w = (uint32_t)bmp.width();
    out.h = (uint32_t)bmp.height();
    out.bgra.resize((size_t)out.w * out.h * 4);
    const uint8_t* src = bmp.data();
    int stride = bmp.stride();
    // lunasvg bitmaps are BGRA premultiplied; unpremultiply for our pipeline
    for (uint32_t y = 0; y < out.h; y++) {
        const uint8_t* row = src + (size_t)y * stride;
        uint8_t* dst = &out.bgra[(size_t)y * out.w * 4];
        for (uint32_t x = 0; x < out.w; x++) {
            uint8_t b = row[x * 4 + 0], g = row[x * 4 + 1], r = row[x * 4 + 2], a = row[x * 4 + 3];
            if (a > 0 && a < 255) {
                b = (uint8_t)((b * 255 + a / 2) / a);
                g = (uint8_t)((g * 255 + a / 2) / a);
                r = (uint8_t)((r * 255 + a / 2) / a);
            }
            dst[x * 4 + 0] = b;
            dst[x * 4 + 1] = g;
            dst[x * 4 + 2] = r;
            dst[x * 4 + 3] = a;
        }
    }
    return true;
}

} // namespace dc
