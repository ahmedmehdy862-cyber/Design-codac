// round-trip: generate pattern -> psd_write -> psd_decode_composite -> compare
#include "decode.h"
#include <cstdio>
#include <cmath>
using namespace dc;
int main() {
    // test 1: small image with literal-run boundary conditions (129 identical at edge)
    for (uint32_t W : {1u, 3u, 127u, 128u, 129u, 130u, 300u}) {
        Bitmap b; b.w = W; b.h = 7; b.bgra.resize((size_t)W * 7 * 4);
        for (size_t i = 0; i < (size_t)W * 7; i++) {
            b.bgra[i*4+0] = (uint8_t)(i % 251);
            b.bgra[i*4+1] = (uint8_t)((i * 7) % 253);
            b.bgra[i*4+2] = (uint8_t)((i * 13) % 241);
            b.bgra[i*4+3] = 255;
        }
        std::vector<uint8_t> psd;
        if (!psd_write(b, psd)) { printf("write FAIL w=%u\n", W); return 1; }
        Bitmap d;
        if (!psd_decode_composite(psd.data(), psd.size(), d)) { printf("decode FAIL w=%u\n", W); return 1; }
        if (d.w != b.w || d.h != b.h) { printf("dim FAIL w=%u got %ux%u\n", W, d.w, d.h); return 1; }
        for (size_t i = 0; i < (size_t)W * 7 * 4; i++)
            if (d.bgra[i] != b.bgra[i]) { printf("pixel FAIL w=%u at %zu (%u!=%u)\n", W, i, d.bgra[i], b.bgra[i]); return 1; }
    }
    // test 2: runs (solid color) across 128/129 boundary
    for (uint32_t W : {128u, 129u, 256u, 500u}) {
        Bitmap b; b.w = W; b.h = 4; b.bgra.assign((size_t)W * 4 * 4, 0);
        for (size_t i = 0; i < (size_t)W * 4; i++) { b.bgra[i*4+0]=0x11; b.bgra[i*4+1]=0x22; b.bgra[i*4+2]=0x33; b.bgra[i*4+3]=255; }
        std::vector<uint8_t> psd;
        if (!psd_write(b, psd)) { printf("write2 FAIL w=%u\n", W); return 1; }
        Bitmap d;
        if (!psd_decode_composite(psd.data(), psd.size(), d)) { printf("decode2 FAIL w=%u\n", W); return 1; }
        for (size_t i = 0; i < (size_t)W * 4 * 4; i++)
            if (d.bgra[i] != b.bgra[i]) { printf("pixel2 FAIL w=%u at %zu\n", W, i); return 1; }
    }
    // test 3: alpha preserved
    {
        Bitmap b; b.w = 64; b.h = 64; b.bgra.resize((size_t)64*64*4);
        for (size_t i = 0; i < (size_t)64*64; i++) { b.bgra[i*4+0]=200; b.bgra[i*4+1]=100; b.bgra[i*4+2]=50; b.bgra[i*4+3]=(uint8_t)(i%256); }
        std::vector<uint8_t> psd;
        if (!psd_write(b, psd)) { printf("write3 FAIL\n"); return 1; }
        Bitmap d;
        if (!psd_decode_composite(psd.data(), psd.size(), d)) { printf("decode3 FAIL\n"); return 1; }
        for (size_t i = 0; i < (size_t)64*64*4; i++)
            if (d.bgra[i] != b.bgra[i]) { printf("pixel3 FAIL at %zu (%u!=%u)\n", i, d.bgra[i], b.bgra[i]); return 1; }
    }
    printf("ALL ROUND-TRIP TESTS PASS\n");
    return 0;
}
