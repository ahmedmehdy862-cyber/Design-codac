// Linux verification harness: decodes a design file with the same core the
// Windows shell DLL uses, writes PNG, prints what path it took.
// Usage: harness <input> <output.png> [maxdim]
#include "../common/decode.h"
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <fstream>
#include <vector>

#define STBI_FAILURE_USERMSG
#include "stb_image.h"
#define STB_IMAGE_WRITE_IMPLEMENTATION
#include "stb_image_write.h"

using namespace dc;

static std::vector<uint8_t> readFile(const char* path) {
    std::ifstream f(path, std::ios::binary);
    if (!f) return {};
    f.seekg(0, std::ios::end);
    size_t n = (size_t)f.tellg();
    f.seekg(0);
    std::vector<uint8_t> buf(n);
    f.read((char*)buf.data(), n);
    return buf;
}

static bool writePng(const char* path, const Bitmap& b) {
    Bitmap rgba = b;
    swap_rb(rgba);
    return stbi_write_png(path, (int)rgba.w, (int)rgba.h, 4, rgba.bgra.data(), (int)rgba.w * 4) != 0;
}

static const char* fmtName(Fmt f) {
    switch (f) {
        case Fmt::PSD: return "PSD";
        case Fmt::PSB: return "PSB";
        case Fmt::AI_PDF: return "AI(PDF)";
        case Fmt::EPS: return "EPS(DOS-header)";
        case Fmt::EPS_TEXT: return "EPS(text,no-preview)";
        case Fmt::SVG: return "SVG";
        default: return "Unknown";
    }
}

int main(int argc, char** argv) {
    if (argc < 3) {
        fprintf(stderr, "usage: harness <input> <output.png> [maxdim]\n");
        return 2;
    }
    uint32_t maxDim = argc > 3 ? (uint32_t)atoi(argv[3]) : 256;
    std::vector<uint8_t> data = readFile(argv[1]);
    if (data.empty()) { fprintf(stderr, "cannot read %s\n", argv[1]); return 1; }

    Fmt f = sniff(data.data(), data.size());
    printf("sniff=%s bytes=%zu\n", fmtName(f), data.size());

    Bitmap bmp;
    std::string pathTaken;
    switch (f) {
        case Fmt::PSD:
        case Fmt::PSB: {
            std::vector<uint8_t> jpeg; uint32_t tw = 0, th = 0;
            if (psd_extract_thumbnail(data.data(), data.size(), jpeg, tw, th)) {
                int w = 0, h = 0, comp = 0;
                stbi_uc* px = stbi_load_from_memory(jpeg.data(), (int)jpeg.size(), &w, &h, &comp, 4);
                if (px) {
                    bmp.w = (uint32_t)w; bmp.h = (uint32_t)h;
                    bmp.bgra.assign(px, px + (size_t)w * h * 4);
                    stbi_image_free(px);
                    swap_rb(bmp); // stb gives RGBA
                    scale_to_fit(bmp, maxDim);
                    pathTaken = "embedded-thumbnail";
                } else {
                    printf("embedded thumbnail jpeg decode failed: %s\n", stbi_failure_reason());
                }
            }
            if (!bmp.ok()) {
                if (psd_decode_composite(data.data(), data.size(), bmp)) {
                    scale_to_fit(bmp, maxDim);
                    pathTaken = "psd_sdk-composite";
                }
            }
            break;
        }
        case Fmt::AI_PDF:
            if (ai_decode(data.data(), data.size(), maxDim, bmp)) pathTaken = "pdfium";
            break;
        case Fmt::EPS: {
            std::vector<uint8_t> tiff;
            if (eps_extract_preview(data.data(), data.size(), tiff)) {
                std::string tpath = std::string(argv[2]) + ".preview.tiff";
                FILE* tf = fopen(tpath.c_str(), "wb");
                if (tf) { fwrite(tiff.data(), 1, tiff.size(), tf); fclose(tf); }
                printf("eps tiff preview: %zu bytes -> %s\n", tiff.size(), tpath.c_str());
                int w = 0, h = 0, comp = 0;
                stbi_uc* px = stbi_load_from_memory(tiff.data(), (int)tiff.size(), &w, &h, &comp, 4);
                if (px) { // stb has limited TIFF support; Windows side uses WIC
                    bmp.w = (uint32_t)w; bmp.h = (uint32_t)h;
                    bmp.bgra.assign(px, px + (size_t)w * h * 4);
                    stbi_image_free(px);
                    swap_rb(bmp);
                    scale_to_fit(bmp, maxDim);
                }
                pathTaken = "eps-tiff-preview";
            }
            break;
        }
        case Fmt::SVG:
            if (svg_decode(data.data(), data.size(), maxDim, bmp)) pathTaken = "lunasvg";
            break;
        default:
            if (img_decode(data.data(), data.size(), bmp)) {
                scale_to_fit(bmp, maxDim);
                pathTaken = "stb-image";
                break;
            }
            printf("no decoder for this format\n");
            return 1;
    }

    if (!bmp.ok()) { printf("DECODE FAILED\n"); return 1; }

    // roundtrip mode: harness <input> <out.png> to <psd|pdf|jpg|png>
    if (argc > 4 && strcmp(argv[3], "to") == 0) {
        std::string target = std::string("/tmp/roundtrip.") + argv[4];
        bool wrote = false;
        if (strcmp(argv[4], "psd") == 0) {
            std::vector<uint8_t> bytes;
            wrote = psd_write(bmp, bytes);
            if (wrote) { FILE* f = fopen(target.c_str(), "wb"); fwrite(bytes.data(), 1, bytes.size(), f); fclose(f); }
        } else if (strcmp(argv[4], "pdf") == 0) {
            for (size_t i = 0; i + 3 < bmp.bgra.size(); i += 4) { uint32_t a = bmp.bgra[i+3];
                bmp.bgra[i+0]=(uint8_t)((bmp.bgra[i+0]*a+255*(255-a)+127)/255);
                bmp.bgra[i+1]=(uint8_t)((bmp.bgra[i+1]*a+255*(255-a)+127)/255);
                bmp.bgra[i+2]=(uint8_t)((bmp.bgra[i+2]*a+255*(255-a)+127)/255); bmp.bgra[i+3]=255; }
            wrote = pdf_encode(bmp, target.c_str());
        } else if (strcmp(argv[4], "jpg") == 0) {
            Bitmap rgba = bmp; swap_rb(rgba);
            wrote = stbi_write_jpg(target.c_str(), (int)rgba.w, (int)rgba.h, 4, rgba.bgra.data(), 92) != 0;
        }
        if (!wrote) { printf("ROUNDTRIP WRITE FAILED (%s)\n", argv[4]); return 1; }
        printf("wrote %s\n", target.c_str());
        // decode the produced file back
        std::vector<uint8_t> back = readFile(target.c_str());
        Bitmap bmp2;
        Fmt f2 = sniff(back.data(), back.size());
        printf("roundtrip sniff=%s\n", fmtName(f2));
        if (f2 == Fmt::PSD) psd_decode_composite(back.data(), back.size(), bmp2);
        else if (f2 == Fmt::AI_PDF) ai_decode(back.data(), back.size(), 4096, bmp2);
        else img_decode(back.data(), back.size(), bmp2);
        if (!bmp2.ok()) { printf("ROUNDTRIP DECODE FAILED\n"); return 1; }
        bmp = bmp2;
        printf("roundtrip decoded %ux%u\n", bmp.w, bmp.h);
    }

    if (!writePng(argv[2], bmp)) { printf("png write failed\n"); return 1; }
    printf("OK path=%s out=%ux%u -> %s\n", pathTaken.c_str(), bmp.w, bmp.h, argv[2]);
    printf("firstpx BGRA=%u,%u,%u,%u\n", bmp.bgra[0], bmp.bgra[1], bmp.bgra[2], bmp.bgra[3]);
    return 0;
}
