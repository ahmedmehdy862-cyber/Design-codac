// AI (PDF-based) render via PDFium (BSD 3-Clause), loaded at runtime.
// We resolve pdfium.dll next to the calling module so that a missing
// pdfium.dll never breaks the whole shell extension; only AI thumbs fail.
#include "decode.h"
#include <cstring>
#include <cstdio>
#include <string>
#include <mutex>

#include <fpdfview.h>
#include <fpdf_edit.h>
#include <fpdf_save.h>

#ifdef _WIN32
#include <windows.h>
#else
#include <dlfcn.h>
#endif

namespace dc {

struct PdfiumApi {
    decltype(&FPDF_InitLibrary) InitLibrary = nullptr;
    decltype(&FPDF_DestroyLibrary) DestroyLibrary = nullptr;
    decltype(&FPDF_LoadMemDocument) LoadMemDocument = nullptr;
    decltype(&FPDF_CloseDocument) CloseDocument = nullptr;
    decltype(&FPDF_GetPageCount) GetPageCount = nullptr;
    decltype(&FPDF_LoadPage) LoadPage = nullptr;
    decltype(&FPDF_ClosePage) ClosePage = nullptr;
    decltype(&FPDF_GetPageWidthF) GetPageWidthF = nullptr;
    decltype(&FPDF_GetPageHeightF) GetPageHeightF = nullptr;
    decltype(&FPDFBitmap_CreateEx) BitmapCreateEx = nullptr;
    decltype(&FPDFBitmap_FillRect) BitmapFillRect = nullptr;
    decltype(&FPDFBitmap_GetBuffer) BitmapGetBuffer = nullptr;
    decltype(&FPDFBitmap_GetStride) BitmapGetStride = nullptr;
    decltype(&FPDFBitmap_Destroy) BitmapDestroy = nullptr;
    decltype(&FPDF_RenderPageBitmap) RenderPageBitmap = nullptr;
    decltype(&FPDF_CreateNewDocument) CreateNewDocument = nullptr;
    decltype(&FPDFPage_New) PageNew = nullptr;
    decltype(&FPDFPageObj_NewImageObj) PageObjNewImageObj = nullptr;
    decltype(&FPDFImageObj_SetBitmap) ImageObjSetBitmap = nullptr;
    decltype(&FPDFPageObj_Transform) PageObjTransform = nullptr;
    decltype(&FPDFPage_InsertObject) PageInsertObject = nullptr;
    decltype(&FPDFPage_GenerateContent) PageGenerateContent = nullptr;
    decltype(&FPDF_SaveAsCopy) SaveAsCopy = nullptr;
    bool inited = false;
};

static PdfiumApi g_pdf;
static std::mutex g_pdfMutex;
static bool g_pdfTried = false;

#ifdef _WIN32
template <typename T> static void resolve(T& fn, HMODULE m, const char* name) {
    fn = (T)(void*)GetProcAddress(m, name);
}

static bool pdfium_load() {
    std::lock_guard<std::mutex> lock(g_pdfMutex);
    if (g_pdfTried) return g_pdf.inited;
    g_pdfTried = true;

    HMODULE self = nullptr;
    GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS |
                       GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
                       (LPCWSTR)&pdfium_load, &self);
    wchar_t path[MAX_PATH] = {};
    DWORD len = GetModuleFileNameW(self, path, MAX_PATH);
    if (len == 0 || len >= MAX_PATH) return false;
    for (DWORD i = len; i > 0; i--) {
        if (path[i - 1] == L'\\' || path[i - 1] == L'/') { path[i] = 0; break; }
    }
    wcscat_s(path, L"pdfium.dll");
    HMODULE m = LoadLibraryExW(path, nullptr, LOAD_WITH_ALTERED_SEARCH_PATH);
    if (!m) m = LoadLibraryW(L"pdfium.dll"); // last resort: system search
    if (!m) return false;

    resolve(g_pdf.InitLibrary, m, "FPDF_InitLibrary");
    resolve(g_pdf.DestroyLibrary, m, "FPDF_DestroyLibrary");
    resolve(g_pdf.LoadMemDocument, m, "FPDF_LoadMemDocument");
    resolve(g_pdf.CloseDocument, m, "FPDF_CloseDocument");
    resolve(g_pdf.GetPageCount, m, "FPDF_GetPageCount");
    resolve(g_pdf.LoadPage, m, "FPDF_LoadPage");
    resolve(g_pdf.ClosePage, m, "FPDF_ClosePage");
    resolve(g_pdf.GetPageWidthF, m, "FPDF_GetPageWidthF");
    resolve(g_pdf.GetPageHeightF, m, "FPDF_GetPageHeightF");
    resolve(g_pdf.BitmapCreateEx, m, "FPDFBitmap_CreateEx");
    resolve(g_pdf.BitmapFillRect, m, "FPDFBitmap_FillRect");
    resolve(g_pdf.BitmapGetBuffer, m, "FPDFBitmap_GetBuffer");
    resolve(g_pdf.BitmapGetStride, m, "FPDFBitmap_GetStride");
    resolve(g_pdf.BitmapDestroy, m, "FPDFBitmap_Destroy");
    resolve(g_pdf.RenderPageBitmap, m, "FPDF_RenderPageBitmap");
    resolve(g_pdf.CreateNewDocument, m, "FPDF_CreateNewDocument");
    resolve(g_pdf.PageNew, m, "FPDFPage_New");
    resolve(g_pdf.ClosePage, m, "FPDF_ClosePage");
    resolve(g_pdf.PageObjNewImageObj, m, "FPDFPageObj_NewImageObj");
    resolve(g_pdf.ImageObjSetBitmap, m, "FPDFImageObj_SetBitmap");
    resolve(g_pdf.PageObjTransform, m, "FPDFPageObj_Transform");
    resolve(g_pdf.PageInsertObject, m, "FPDFPage_InsertObject");
    resolve(g_pdf.PageGenerateContent, m, "FPDFPage_GenerateContent");
    resolve(g_pdf.SaveAsCopy, m, "FPDF_SaveAsCopy");
    if (!g_pdf.InitLibrary || !g_pdf.LoadMemDocument || !g_pdf.LoadPage || !g_pdf.BitmapCreateEx ||
        !g_pdf.RenderPageBitmap || !g_pdf.BitmapGetBuffer || !g_pdf.GetPageWidthF || !g_pdf.GetPageHeightF)
        return false;
    g_pdf.InitLibrary();
    g_pdf.inited = true;
    return true;
}
#else
template <typename T> static void resolve(T& fn, void* m, const char* name) {
    fn = (T)dlsym(m, name);
}

static bool pdfium_load() {
    std::lock_guard<std::mutex> lock(g_pdfMutex);
    if (g_pdfTried) return g_pdf.inited;
    g_pdfTried = true;
    const char* env = getenv("PDFIUM_SO");
    void* m = dlopen(env ? env : "libpdfium.so", RTLD_NOW | RTLD_LOCAL);
    if (!m) return false;
    resolve(g_pdf.InitLibrary, m, "FPDF_InitLibrary");
    resolve(g_pdf.DestroyLibrary, m, "FPDF_DestroyLibrary");
    resolve(g_pdf.LoadMemDocument, m, "FPDF_LoadMemDocument");
    resolve(g_pdf.CloseDocument, m, "FPDF_CloseDocument");
    resolve(g_pdf.GetPageCount, m, "FPDF_GetPageCount");
    resolve(g_pdf.LoadPage, m, "FPDF_LoadPage");
    resolve(g_pdf.ClosePage, m, "FPDF_ClosePage");
    resolve(g_pdf.GetPageWidthF, m, "FPDF_GetPageWidthF");
    resolve(g_pdf.GetPageHeightF, m, "FPDF_GetPageHeightF");
    resolve(g_pdf.BitmapCreateEx, m, "FPDFBitmap_CreateEx");
    resolve(g_pdf.BitmapFillRect, m, "FPDFBitmap_FillRect");
    resolve(g_pdf.BitmapGetBuffer, m, "FPDFBitmap_GetBuffer");
    resolve(g_pdf.BitmapGetStride, m, "FPDFBitmap_GetStride");
    resolve(g_pdf.BitmapDestroy, m, "FPDFBitmap_Destroy");
    resolve(g_pdf.RenderPageBitmap, m, "FPDF_RenderPageBitmap");
    resolve(g_pdf.CreateNewDocument, m, "FPDF_CreateNewDocument");
    resolve(g_pdf.PageNew, m, "FPDFPage_New");
    resolve(g_pdf.ClosePage, m, "FPDF_ClosePage");
    resolve(g_pdf.PageObjNewImageObj, m, "FPDFPageObj_NewImageObj");
    resolve(g_pdf.ImageObjSetBitmap, m, "FPDFImageObj_SetBitmap");
    resolve(g_pdf.PageObjTransform, m, "FPDFPageObj_Transform");
    resolve(g_pdf.PageInsertObject, m, "FPDFPage_InsertObject");
    resolve(g_pdf.PageGenerateContent, m, "FPDFPage_GenerateContent");
    resolve(g_pdf.SaveAsCopy, m, "FPDF_SaveAsCopy");
    if (!g_pdf.InitLibrary || !g_pdf.LoadMemDocument || !g_pdf.LoadPage || !g_pdf.BitmapCreateEx ||
        !g_pdf.RenderPageBitmap || !g_pdf.BitmapGetBuffer || !g_pdf.GetPageWidthF || !g_pdf.GetPageHeightF)
        return false;
    g_pdf.InitLibrary();
    g_pdf.inited = true;
    return true;
}
#endif

struct FileWriteCtx {
    FPDF_FILEWRITE fw;
    FILE* f;
};

static int fw_write(FPDF_FILEWRITE* pThis, const void* pData, unsigned long size) {
    FileWriteCtx* ctx = (FileWriteCtx*)pThis;
    return fwrite(pData, 1, size, ctx->f) == size ? 1 : 0;
}

// Encode a bitmap as a one-page PDF (image on white page). Path is UTF-8
// (converted to UTF-16 on Windows).
bool pdf_encode(const Bitmap& b, const char* pathUtf8) {
    if (!b.ok() || !pathUtf8) return false;
    if (!pdfium_load()) return false;
    if (!g_pdf.CreateNewDocument || !g_pdf.PageNew || !g_pdf.PageObjNewImageObj ||
        !g_pdf.ImageObjSetBitmap || !g_pdf.PageObjTransform || !g_pdf.PageInsertObject ||
        !g_pdf.PageGenerateContent || !g_pdf.SaveAsCopy)
        return false;
    std::lock_guard<std::mutex> lock(g_pdfMutex);

#ifdef _WIN32
    int wlen = MultiByteToWideChar(CP_UTF8, 0, pathUtf8, -1, nullptr, 0);
    if (wlen <= 0) return false;
    std::wstring wpath((size_t)wlen - 1, L'\0');
    MultiByteToWideChar(CP_UTF8, 0, pathUtf8, -1, &wpath[0], wlen);
    FILE* f = _wfopen(wpath.c_str(), L"wb");
#else
    FILE* f = fopen(pathUtf8, "wb");
#endif
    if (!f) return false;
    bool done = false;

    FPDF_BITMAP bmp = g_pdf.BitmapCreateEx((int)b.w, (int)b.h, FPDFBitmap_BGRA,
                                           (void*)b.bgra.data(), (int)b.w * 4);
    FPDF_DOCUMENT doc = g_pdf.CreateNewDocument();
    if (bmp && doc) {
        FPDF_PAGE page = g_pdf.PageNew(doc, 0, b.w, b.h);
        if (page) {
            FPDF_PAGEOBJECT img = g_pdf.PageObjNewImageObj(doc);
            if (img) {
                FPDF_PAGE pages[1] = { page };
                if (g_pdf.ImageObjSetBitmap(pages, 1, img, bmp)) {
                    g_pdf.PageObjTransform(img, b.w, 0, 0, b.h, 0, 0);
                    g_pdf.PageInsertObject(page, img);
                    if (g_pdf.PageGenerateContent(page)) {
                        FileWriteCtx ctx;
                        ctx.fw.version = 1;
                        ctx.fw.WriteBlock = &fw_write;
                        ctx.f = f;
                        done = g_pdf.SaveAsCopy(doc, &ctx.fw, FPDF_NO_INCREMENTAL) != 0;
                    }
                }
            }
            g_pdf.ClosePage(page);
        }
    }
    if (doc) g_pdf.CloseDocument(doc);
    if (bmp) g_pdf.BitmapDestroy(bmp);
    fclose(f);
    if (!done) {
#ifdef _WIN32
        _wremove(wpath.c_str());
#else
        remove(pathUtf8);
#endif
    }
    return done;
}

bool ai_decode(const uint8_t* d, size_t n, uint32_t maxDim, Bitmap& out) {
    if (!d || n == 0 || n > 0x7fffffff) return false;
    if (!pdfium_load()) return false;
    std::lock_guard<std::mutex> lock(g_pdfMutex); // pdfium build is not thread-safe

    FPDF_DOCUMENT doc = g_pdf.LoadMemDocument((void*)d, (int)n, nullptr);
    if (!doc) return false;
    bool done = false;
    if (g_pdf.GetPageCount(doc) > 0) {
        FPDF_PAGE page = g_pdf.LoadPage(doc, 0);
        if (page) {
            double pw = g_pdf.GetPageWidthF(page);
            double ph = g_pdf.GetPageHeightF(page);
            if (pw > 0 && ph > 0) {
                if (maxDim == 0) maxDim = 256;
                double m = pw > ph ? pw : ph;
                double s = m > (double)maxDim ? (double)maxDim / m : 1.0;
                // cap render size to keep Explorer responsive on huge artboards
                if (pw * s > 4096 || ph * s > 4096) s = 4096.0 / (pw > ph ? pw : ph);
                int tw = (int)(pw * s + 0.5);
                int th = (int)(ph * s + 0.5);
                if (tw < 1) tw = 1;
                if (th < 1) th = 1;
                FPDF_BITMAP bmp = g_pdf.BitmapCreateEx(tw, th, FPDFBitmap_BGRA, nullptr, tw * 4);
                if (bmp) {
                    g_pdf.BitmapFillRect(bmp, 0, 0, tw, th, 0xFFFFFFFF); // white page
                    g_pdf.RenderPageBitmap(bmp, page, 0, 0, tw, th, 0, FPDF_ANNOT);
                    const uint8_t* buf = (const uint8_t*)g_pdf.BitmapGetBuffer(bmp);
                    int stride = g_pdf.BitmapGetStride(bmp);
                    if (buf && stride >= tw * 4) {
                        out.w = (uint32_t)tw;
                        out.h = (uint32_t)th;
                        out.bgra.resize((size_t)tw * th * 4);
                        for (int y = 0; y < th; y++)
                            memcpy(&out.bgra[(size_t)y * tw * 4], buf + (size_t)y * stride, (size_t)tw * 4);
                        done = true;
                    }
                    g_pdf.BitmapDestroy(bmp);
                }
            }
            g_pdf.ClosePage(page);
        }
    }
    g_pdf.CloseDocument(doc);
    return done;
}

} // namespace dc
