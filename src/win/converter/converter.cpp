// DesignCodec converter v2: converts between design formats and common images.
// GUI subsystem (no console flash). Context-menu verbs and CLI:
//   DesignCodecConverter.exe <input> [output] [-to png|jpg|bmp|tiff|psd|pdf] [-size N]
// Inputs : psd psb ai eps svg + png jpg jpeg bmp tiff tif tga gif
// Outputs: png jpg bmp tiff (WIC), psd (flattened, Photoshop-compatible), pdf
#include <windows.h>
#include <shlwapi.h>
#include <string>
#include <vector>

#include "../../common/decode.h"
#include "../wicutil.h"

static std::wstring g_error;

static std::string wideToUtf8(const std::wstring& w) {
    int n = WideCharToMultiByte(CP_UTF8, 0, w.c_str(), -1, nullptr, 0, nullptr, nullptr);
    if (n <= 0) return {};
    std::string s((size_t)n - 1, '\0');
    WideCharToMultiByte(CP_UTF8, 0, w.c_str(), -1, &s[0], n, nullptr, nullptr);
    return s;
}

static bool decodeFile(const std::wstring& path, uint32_t maxDim, dc::Bitmap& out) {
    HANDLE h = CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ, nullptr,
                           OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (h == INVALID_HANDLE_VALUE) { g_error = L"تعذر فتح الملف"; return false; }
    LARGE_INTEGER sz = {};
    GetFileSizeEx(h, &sz);
    if (sz.QuadPart <= 0 || sz.QuadPart > 1024ll * 1024 * 1024) {
        CloseHandle(h);
        g_error = L"حجم الملف غير مدعوم (أكبر من 1 جيجا أو فارغ)";
        return false;
    }
    std::vector<uint8_t> data((size_t)sz.QuadPart);
    DWORD got = 0;
    bool rd = ReadFile(h, data.data(), (DWORD)data.size(), &got, nullptr) && got == data.size();
    CloseHandle(h);
    if (!rd) { g_error = L"تعذرت قراءة الملف"; return false; }

    dc::Fmt fmt = dc::sniff(data.data(), data.size());
    switch (fmt) {
        case dc::Fmt::PSD:
        case dc::Fmt::PSB: {
            if (dc::psd_decode_composite(data.data(), data.size(), out)) {
                dc::scale_to_fit(out, maxDim);
                return true;
            }
            std::vector<uint8_t> jpeg; uint32_t tw = 0, th = 0;
            if (dc::psd_extract_thumbnail(data.data(), data.size(), jpeg, tw, th) &&
                dcw::wic_decode(jpeg.data(), jpeg.size(), out))
                return true;
            g_error = L"تعذر فك ملف PSD/PSB (قد يكون CMYK أو 32-بت)";
            return false;
        }
        case dc::Fmt::SVG:
            if (dc::svg_decode(data.data(), data.size(), maxDim, out)) return true;
            g_error = L"تعذر رسم ملف SVG";
            return false;
        case dc::Fmt::AI_PDF:
            if (dc::ai_decode(data.data(), data.size(), maxDim, out)) return true;
            g_error = L"تعذر فتح ملف AI (يتطلب pdfium.dll بجانب البرنامج، وملف AI محفوظ بتوافق PDF)";
            return false;
        case dc::Fmt::EPS: {
            std::vector<uint8_t> tiff;
            if (dc::eps_extract_preview(data.data(), data.size(), tiff) &&
                dcw::wic_decode(tiff.data(), tiff.size(), out)) {
                dc::scale_to_fit(out, maxDim);
                return true;
            }
            g_error = L"ملف EPS بدون معاينة مدمجة (الدعم الكامل يتطلب Ghostscript)";
            return false;
        }
        case dc::Fmt::EPS_TEXT:
            g_error = L"ملف EPS/PS بدون معاينة مدمجة (الدعم الكامل يتطلب Ghostscript)";
            return false;
        default:
            // everyday raster formats
            if (dc::img_decode(data.data(), data.size(), out)) {
                dc::scale_to_fit(out, maxDim);
                return true;
            }
            if (dcw::wic_decode(data.data(), data.size(), out)) {
                dc::scale_to_fit(out, maxDim);
                return true;
            }
            g_error = L"صيغة غير مدعومة";
            return false;
    }
}

static std::wstring defaultOutput(const std::wstring& input, int fmt) {
    std::wstring out = input;
    size_t dot = out.find_last_of(L'.');
    if (dot != std::wstring::npos) out.erase(dot);
    const wchar_t* ext = L".png";
    switch (fmt) {
        case 1: ext = L".jpg"; break;
        case 2: ext = L".bmp"; break;
        case 3: ext = L".tiff"; break;
        case 4: ext = L".psd"; break;
        case 5: ext = L".pdf"; break;
    }
    std::wstring candidate = out + ext;
    for (int i = 1; GetFileAttributesW(candidate.c_str()) != INVALID_FILE_ATTRIBUTES && i < 1000; i++)
        candidate = out + L" (" + std::to_wstring(i) + L")" + ext;
    return candidate;
}

static int fmtFromName(const wchar_t* f) {
    if (wcscmp(f, L"jpg") == 0 || wcscmp(f, L"jpeg") == 0) return 1;
    if (wcscmp(f, L"bmp") == 0) return 2;
    if (wcscmp(f, L"tiff") == 0 || wcscmp(f, L"tif") == 0) return 3;
    if (wcscmp(f, L"psd") == 0) return 4;
    if (wcscmp(f, L"pdf") == 0) return 5;
    return 0;
}

static void flattenOnWhite(dc::Bitmap& bmp) {
    for (size_t i = 0; i + 3 < bmp.bgra.size(); i += 4) {
        uint32_t a = bmp.bgra[i + 3];
        bmp.bgra[i + 0] = (uint8_t)((bmp.bgra[i + 0] * a + 255 * (255 - a) + 127) / 255);
        bmp.bgra[i + 1] = (uint8_t)((bmp.bgra[i + 1] * a + 255 * (255 - a) + 127) / 255);
        bmp.bgra[i + 2] = (uint8_t)((bmp.bgra[i + 2] * a + 255 * (255 - a) + 127) / 255);
        bmp.bgra[i + 3] = 255;
    }
}

int WINAPI wWinMain(HINSTANCE, HINSTANCE, PWSTR cmdLine, int) {
    int argc = 0;
    LPWSTR* argv = CommandLineToArgvW(GetCommandLineW(), &argc);
    if (!argv || argc < 2) {
        MessageBoxW(nullptr,
            L"محوّل DesignCodec\n\nالاستخدام:\nDesignCodecConverter.exe <ملف الدخل> [ملف الخرج] [-to png|jpg|bmp|tiff|psd|pdf] [-size الحد_الأقصى]\n\nأو كليك يمين على أي ملف مدعوم ثم \"تحويل بواسطة DesignCodec\".\n\nالمدخل: PSD, PSB, AI, EPS, SVG, PNG, JPG, BMP, TIFF, TGA, GIF\nالخرج: PNG, JPG, BMP, TIFF, PSD, PDF",
            L"DesignCodec", MB_ICONINFORMATION);
        return 0;
    }
    std::wstring input = argv[1];
    std::wstring output;
    int fmt = 0;
    uint32_t maxDim = 4096;
    for (int i = 2; i < argc; i++) {
        if (wcscmp(argv[i], L"-to") == 0 && i + 1 < argc) {
            fmt = fmtFromName(argv[++i]);
        } else if (wcscmp(argv[i], L"-size") == 0 && i + 1 < argc) {
            maxDim = (uint32_t)_wtoi(argv[++i]);
            if (maxDim == 0) maxDim = 4096;
        } else if (output.empty()) {
            output = argv[i];
        }
    }
    // infer format from explicit output extension
    if (!output.empty()) {
        size_t dot = output.find_last_of(L'.');
        if (dot != std::wstring::npos) {
            std::wstring ext = output.substr(dot + 1);
            for (auto& c : ext) c = towlower(c);
            fmt = fmtFromName(ext.c_str());
        }
    }
    if (output.empty()) output = defaultOutput(input, fmt);

    dc::Bitmap bmp;
    if (!decodeFile(input, maxDim, bmp)) {
        MessageBoxW(nullptr, g_error.c_str(), L"DesignCodec - فشل التحويل", MB_ICONERROR);
        return 1;
    }

    bool ok = false;
    if (fmt == 4) { // PSD keeps alpha
        std::vector<uint8_t> bytes;
        if (dc::psd_write(bmp, bytes)) {
            HANDLE ho = CreateFileW(output.c_str(), GENERIC_WRITE, 0, nullptr,
                                    CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
            if (ho != INVALID_HANDLE_VALUE) {
                DWORD wr = 0;
                ok = WriteFile(ho, bytes.data(), (DWORD)bytes.size(), &wr, nullptr) && wr == bytes.size();
                CloseHandle(ho);
            }
        }
    } else if (fmt == 5) { // PDF: flatten on white page
        flattenOnWhite(bmp);
        ok = dc::pdf_encode(bmp, wideToUtf8(output).c_str());
    } else {
        if (fmt == 1 || fmt == 2) flattenOnWhite(bmp);
        ok = dcw::wic_encode(bmp, output.c_str(), fmt);
    }
    if (!ok) {
        MessageBoxW(nullptr, L"تعذر حفظ ملف الخرج", L"DesignCodec - فشل التحويل", MB_ICONERROR);
        return 1;
    }
    return 0;
}
