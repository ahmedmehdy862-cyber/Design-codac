// DesignCodec - shared decode core
#pragma once
#include <cstdint>
#include <cstddef>
#include <vector>

namespace dc {

struct Bitmap {
    uint32_t w = 0, h = 0;
    std::vector<uint8_t> bgra; // 4 bytes per pixel, B G R A, NOT premultiplied unless noted
    bool ok() const { return w > 0 && h > 0 && bgra.size() >= (size_t)w * h * 4; }
};

enum class Fmt { Unknown, PSD, PSB, AI_PDF, EPS, EPS_TEXT, SVG };

Fmt sniff(const uint8_t* d, size_t n);

// Bilinear downscale so max(w,h) <= maxDim. No-op if already fits.
void scale_to_fit(Bitmap& b, uint32_t maxDim);
void premultiply_alpha(Bitmap& b);
void swap_rb(Bitmap& b); // BGRA <-> RGBA

// PSD/PSB: extract embedded JPEG thumbnail (image resource 1033/1036). Fast path.
bool psd_extract_thumbnail(const uint8_t* d, size_t n, std::vector<uint8_t>& jpegOut, uint32_t& w, uint32_t& h);

// PSD/PSB: full merged composite via psd_sdk (RGB, 8-bit). Fallback when no embedded thumbnail.
bool psd_decode_composite(const uint8_t* d, size_t n, Bitmap& out);

// EPS with DOS preview header: extract embedded TIFF preview bytes.
bool eps_extract_preview(const uint8_t* d, size_t n, std::vector<uint8_t>& tiffOut);

// SVG via lunasvg, transparent background, rendered to fit maxDim.
bool svg_decode(const uint8_t* d, size_t n, uint32_t maxDim, Bitmap& out);

// AI (PDF-based) via PDFium loaded at runtime from pdfium.dll / libpdfium.so
// next to the calling module. White background, page 1, fit to maxDim.
bool ai_decode(const uint8_t* d, size_t n, uint32_t maxDim, Bitmap& out);

// Encode a bitmap as a one-page PDF via PDFium. Path is UTF-8.
bool pdf_encode(const Bitmap& b, const char* pathUtf8);

// Flattened PSD (RGB 8-bit, RLE) that Photoshop opens.
bool psd_write(const Bitmap& b, std::vector<uint8_t>& outBytes);

// Generic raster input via stb_image: png, jpg, bmp, tga, gif (first frame).
bool img_decode(const uint8_t* d, size_t n, Bitmap& out);

} // namespace dc
