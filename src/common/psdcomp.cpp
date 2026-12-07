// PSD/PSB merged-composite decode via psd_sdk (BSD 2-Clause).
// Supports RGB color mode, 8 bits/channel (the common case).
// Other modes/depths are expected to be covered by the embedded thumbnail.
#include "decode.h"
#include <cstring>
#include <cstdio>
#include <cstdlib>
#define DC_DBG(...) do { if (getenv("DC_DEBUG")) fprintf(stderr, __VA_ARGS__); } while (0)

#include "Psd/Psd.h"
#include "Psd/PsdFile.h"
#include "Psd/PsdMallocAllocator.h"
#include "Psd/PsdParseDocument.h"
#include "Psd/PsdParseImageDataSection.h"
#include "Psd/PsdDocument.h"
#include "Psd/PsdImageDataSection.h"
#include "Psd/PsdPlanarImage.h"
#include "Psd/PsdColorMode.h"

namespace dc {

class MemoryFile : public psd::File {
public:
    MemoryFile(psd::Allocator* alloc, const uint8_t* d, size_t n) : psd::File(alloc), m_d(d), m_n(n) {}
private:
    bool DoOpenRead(const wchar_t*) PSD_OVERRIDE { return true; }
    bool DoOpenWrite(const wchar_t*) PSD_OVERRIDE { return false; }
    bool DoClose(void) PSD_OVERRIDE { return true; }
    ReadOperation DoRead(void* buffer, uint32_t count, uint64_t position) PSD_OVERRIDE {
        if (position >= m_n) return (ReadOperation)0;
        size_t avail = m_n - (size_t)position;
        size_t c = count < avail ? count : avail;
        memcpy(buffer, m_d + position, c);
        if (c < count) memset((uint8_t*)buffer + c, 0, count - c);
        return (ReadOperation)1;
    }
    bool DoWaitForRead(ReadOperation& op) PSD_OVERRIDE { return op != (ReadOperation)0; }
    WriteOperation DoWrite(const void*, uint32_t, uint64_t) PSD_OVERRIDE { return (WriteOperation)0; }
    bool DoWaitForWrite(WriteOperation&) PSD_OVERRIDE { return false; }
    uint64_t DoGetSize(void) const PSD_OVERRIDE { return m_n; }
    const uint8_t* m_d;
    size_t m_n;
};

bool psd_decode_composite(const uint8_t* d, size_t n, Bitmap& out) {
    if (!d || n < 32) return false;
    // PSB (version 2) uses 8-byte lengths / 4-byte RLE counts that psd_sdk does not
    // understand: it would decode garbage. Refuse; callers fall back to the embedded thumbnail.
    if (d[4] == 0 && d[5] == 2) return false;
    psd::MallocAllocator alloc;
    MemoryFile file(&alloc, d, n);
    psd::Document* doc = psd::CreateDocument(&file, &alloc);
    if (!doc) { DC_DBG("psdcomp: CreateDocument failed\n"); return false; }
    DC_DBG("psdcomp: %ux%u channels=%u bits=%u mode=%u\n", doc->width, doc->height, doc->channelCount, doc->bitsPerChannel, doc->colorMode);
    bool done = false;

    const unsigned mode = (unsigned)doc->colorMode;
    const unsigned need = (mode == psd::colorMode::RGB) ? 3u : (mode == psd::colorMode::CMYK) ? 4u :
                          (mode == psd::colorMode::GRAYSCALE) ? 1u : 0u;
    const bool modeOk = need != 0 && doc->channelCount >= need &&
                        (doc->bitsPerChannel == 8 || doc->bitsPerChannel == 16);
    const uint64_t pixels = (uint64_t)doc->width * doc->height;
    // refuse absurd canvases to keep memory sane inside Explorer
    if (modeOk && doc->width > 0 && doc->height > 0 && pixels <= 300000000ull) {
        psd::ImageDataSection* section = psd::ParseImageDataSection(doc, &file, &alloc);
        DC_DBG("psdcomp: section=%p imageCount=%u mode=%u\n", (void*)section, section ? section->imageCount : 0, mode);
        if (section && section->imageCount >= need && section->images) {
            const bool is16 = doc->bitsPerChannel == 16;
            auto ch = [&](unsigned c) -> const uint8_t* {
                return (c < section->imageCount) ? (const uint8_t*)section->images[c].data : nullptr;
            };
            // sample as 8-bit (psd_sdk endian-converts 16-bit samples to native order)
            auto S = [&](const uint8_t* p, uint64_t i) -> uint8_t {
                return is16 ? (uint8_t)(((const uint16_t*)p)[i] >> 8) : p[i];
            };
            bool have = true;
            for (unsigned c = 0; c < need; c++) if (!ch(c)) have = false;
            if (have) {
                // extra channel after the colour channels is transparency (RGB/Gray only;
                // CMYK composites carry spot/alpha channels we do not trust)
                const uint8_t* A = (mode != psd::colorMode::CMYK) ? ch(need) : nullptr;
                out.w = doc->width;
                out.h = doc->height;
                out.bgra.resize((size_t)pixels * 4);
                uint8_t* dst = out.bgra.data();
                if (mode == psd::colorMode::RGB) {
                    const uint8_t *R = ch(0), *G = ch(1), *B = ch(2);
                    for (uint64_t i = 0; i < pixels; i++) {
                        dst[i*4+0] = S(B,i); dst[i*4+1] = S(G,i); dst[i*4+2] = S(R,i);
                        dst[i*4+3] = A ? S(A,i) : 255;
                    }
                } else if (mode == psd::colorMode::GRAYSCALE) {
                    const uint8_t* K = ch(0);
                    for (uint64_t i = 0; i < pixels; i++) {
                        uint8_t v = S(K,i);
                        dst[i*4+0] = dst[i*4+1] = dst[i*4+2] = v;
                        dst[i*4+3] = A ? S(A,i) : 255;
                    }
                } else {
                    // Photoshop stores CMYK composites inverted (255 = no ink)
                    const uint8_t *C = ch(0), *M = ch(1), *Y = ch(2), *K = ch(3);
                    for (uint64_t i = 0; i < pixels; i++) {
                        unsigned k = S(K,i);
                        dst[i*4+2] = (uint8_t)((S(C,i) * k + 127) / 255);
                        dst[i*4+1] = (uint8_t)((S(M,i) * k + 127) / 255);
                        dst[i*4+0] = (uint8_t)((S(Y,i) * k + 127) / 255);
                        dst[i*4+3] = 255;
                    }
                }
                done = true;
            }
        }
        if (section) psd::DestroyImageDataSection(section, &alloc);
    }
    psd::DestroyDocument(doc, &alloc);
    if (!done) DC_DBG("psdcomp: failed\n");
    return done;
}

} // namespace dc
