// Generic raster input via stb_image (public domain): png, jpg, bmp, tga,
// gif (first frame), pic, pnm. Used by the converter for everyday formats.
#include "decode.h"

#define STB_IMAGE_IMPLEMENTATION
#include "stb_image.h"

namespace dc {

bool img_decode(const uint8_t* d, size_t n, Bitmap& out) {
    if (!d || n == 0 || n > 0x7fffffff) return false;
    int w = 0, h = 0, comp = 0;
    stbi_uc* px = stbi_load_from_memory(d, (int)n, &w, &h, &comp, 4);
    if (!px) return false;
    out.w = (uint32_t)w;
    out.h = (uint32_t)h;
    out.bgra.assign(px, px + (size_t)w * h * 4); // stb returns RGBA
    stbi_image_free(px);
    swap_rb(out); // -> BGRA
    return true;
}

} // namespace dc
