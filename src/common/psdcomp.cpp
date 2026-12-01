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
    psd::MallocAllocator alloc;
    MemoryFile file(&alloc, d, n);
    psd::Document* doc = psd::CreateDocument(&file, &alloc);
    if (!doc) { DC_DBG("psdcomp: CreateDocument failed\n"); return false; }
    DC_DBG("psdcomp: %ux%u channels=%u bits=%u mode=%u\n", doc->width, doc->height, doc->channelCount, doc->bitsPerChannel, doc->colorMode);
    bool done = false;

    const bool rgbOk = (doc->colorMode == psd::colorMode::RGB) && (doc->channelCount >= 3) &&
                       (doc->bitsPerChannel == 8 || doc->bitsPerChannel == 16);
    const uint64_t pixels = (uint64_t)doc->width * doc->height;
    // refuse absurd canvases to keep memory sane inside Explorer
    if (rgbOk && doc->width > 0 && doc->height > 0 && pixels <= 300000000ull) {
        psd::ImageDataSection* section = psd::ParseImageDataSection(doc, &file, &alloc);
        DC_DBG("psdcomp: section=%p imageCount=%u\n", (void*)section, section ? section->imageCount : 0);
        if (section && section->imageCount >= 3 && section->images) {
            DC_DBG("psdcomp: R=%p G=%p B=%p\n", section->images[0].data, section->images[1].data, section->images[2].data);
            const uint8_t* R = (const uint8_t*)section->images[0].data;
            const uint8_t* G = (const uint8_t*)section->images[1].data;
            const uint8_t* B = (const uint8_t*)section->images[2].data;
            const uint8_t* A = (section->imageCount >= 4 && section->images[3].data)
                               ? (const uint8_t*)section->images[3].data : nullptr;
            if (R && G && B) {
                out.w = doc->width;
                out.h = doc->height;
                out.bgra.resize((size_t)pixels * 4);
                uint8_t* dst = out.bgra.data();
                if (doc->bitsPerChannel == 8) {
                    for (uint64_t i = 0; i < pixels; i++) {
                        dst[i * 4 + 0] = B[i];
                        dst[i * 4 + 1] = G[i];
                        dst[i * 4 + 2] = R[i];
                        dst[i * 4 + 3] = A ? A[i] : 255;
                    }
                } else {
                    // psd_sdk endian-converts samples to native order; take the high byte
                    const uint16_t* R16 = (const uint16_t*)R;
                    const uint16_t* G16 = (const uint16_t*)G;
                    const uint16_t* B16 = (const uint16_t*)B;
                    const uint16_t* A16 = (const uint16_t*)A;
                    for (uint64_t i = 0; i < pixels; i++) {
                        dst[i * 4 + 0] = (uint8_t)(B16[i] >> 8);
                        dst[i * 4 + 1] = (uint8_t)(G16[i] >> 8);
                        dst[i * 4 + 2] = (uint8_t)(R16[i] >> 8);
                        dst[i * 4 + 3] = A16 ? (uint8_t)(A16[i] >> 8) : 255;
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
