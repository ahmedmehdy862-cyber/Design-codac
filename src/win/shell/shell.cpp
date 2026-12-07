// DesignCodec shell extension: IThumbnailProvider for design formats.
// Plain COM, no ATL: clang/MinGW friendly.
#include <windows.h>
#include <initguid.h>
#include <shlobj.h>
#include <shlwapi.h>
#include <thumbcache.h>
#include <new>
#include <vector>
#include <string>

#include "../../common/decode.h"
#include "../wicutil.h"

// {7C4A9E21-6B3D-4F58-9A2E-1D8C5B0F3E47}
static const CLSID CLSID_DesignCodecThumbnail =
    {0x7c4a9e21, 0x6b3d, 0x4f58, {0x9a, 0x2e, 0x1d, 0x8c, 0x5b, 0xf0, 0x3e, 0x47}};

// {7C4A9E22-6B3D-4F58-9A2E-1D8C5B0F3E47} - preview-pane handler
static const CLSID CLSID_DesignCodecPreview =
    {0x7c4a9e22, 0x6b3d, 0x4f58, {0x9a, 0x2e, 0x1d, 0x8c, 0x5b, 0xf0, 0x3e, 0x47}};

static LONG g_locks = 0;

// Diagnostics log: OFF by default. Enabled only when the file
// %LocalAppData%\DesignCodec\debug.on exists; writes log.txt next to it.
static void dcLog(const char* what, long a = 0, long b = 0) {
    wchar_t base[MAX_PATH] = {};
    DWORD n = GetEnvironmentVariableW(L"LOCALAPPDATA", base, MAX_PATH - 32);
    if (!n || n >= MAX_PATH - 32) return;
    std::wstring dir = std::wstring(base) + L"\\DesignCodec\\";
    if (GetFileAttributesW((dir + L"debug.on").c_str()) == INVALID_FILE_ATTRIBUTES) return;
    HANDLE h = CreateFileW((dir + L"log.txt").c_str(), FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE,
                           nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (h == INVALID_HANDLE_VALUE) return;
    SYSTEMTIME t; GetLocalTime(&t);
    char line[256];
    int len = wsprintfA(line, "%02d:%02d:%02d pid=%lu %s %ld %ld\r\n", t.wHour, t.wMinute, t.wSecond,
                        GetCurrentProcessId(), what, a, b);
    DWORD w; WriteFile(h, line, len, &w, nullptr);
    CloseHandle(h);
}

// Shared: decode a full stream into a bitmap fitting maxDim. Mirrors the
// thumbnail logic; hasAlpha reports whether the source carries transparency.
static bool decodeStream(IStream* stream, uint32_t maxDim, dc::Bitmap& bmp, bool& hasAlpha) {
    if (!stream) return false;
    hasAlpha = false;
    STATSTG st = {};
    ULONGLONG size = 0;
    if (SUCCEEDED(stream->Stat(&st, STATFLAG_NONAME))) size = st.cbSize.QuadPart;
    ULONGLONG toRead = size;
    bool whole = true;
    if (toRead == 0 || toRead > 256ull * 1024 * 1024) {
        toRead = 32ull * 1024 * 1024;
        whole = false;
    }
    std::vector<uint8_t> data((size_t)toRead);
    LARGE_INTEGER zero = {};
    stream->Seek(zero, STREAM_SEEK_SET, nullptr);
    ULONG got = 0;
    if (FAILED(stream->Read(data.data(), (ULONG)toRead, &got)) || got == 0) return false;
    data.resize(got);

    dc::Fmt fmt = dc::sniff(data.data(), data.size());
    bool ok = false;
    switch (fmt) {
        case dc::Fmt::PSD:
        case dc::Fmt::PSB: {
            std::vector<uint8_t> jpeg;
            uint32_t tw = 0, th = 0;
            if (dc::psd_extract_thumbnail(data.data(), data.size(), jpeg, tw, th)) {
                if (tw >= maxDim || th >= maxDim) ok = dcw::wic_decode(jpeg.data(), jpeg.size(), bmp);
                if (ok && (bmp.w > maxDim || bmp.h > maxDim)) dc::scale_to_fit(bmp, maxDim);
            }
            // full composite decode only for reasonably sized files: a huge
            // PSB would stall the Explorer preview thread and look like a hang
            if (!ok && whole && size <= 96ull * 1024 * 1024) {
                ok = dc::psd_decode_composite(data.data(), data.size(), bmp);
                if (ok) { hasAlpha = true; dc::scale_to_fit(bmp, maxDim); }
            }
            // last resort: the embedded thumbnail, upscaled
            if (!ok && !bmp.ok() && !jpeg.empty())
                ok = dcw::wic_decode(jpeg.data(), jpeg.size(), bmp);
            break;
        }
        case dc::Fmt::SVG:
            ok = dc::svg_decode(data.data(), data.size(), maxDim, bmp);
            if (ok) hasAlpha = true;
            break;
        case dc::Fmt::AI_PDF:
            ok = dc::ai_decode(data.data(), data.size(), maxDim, bmp);
            break;
        case dc::Fmt::EPS: {
            std::vector<uint8_t> tiff;
            if (dc::eps_extract_preview(data.data(), data.size(), tiff) &&
                dcw::wic_decode(tiff.data(), tiff.size(), bmp)) {
                ok = true;
                dc::scale_to_fit(bmp, maxDim);
            }
            break;
        }
        default:
            break;
    }
    // standard raster (png/jpg/gif/bmp/tiff/ico/webp with codec) via WIC
    if (!ok && fmt == dc::Fmt::Unknown)
        ok = dcw::wic_decode(data.data(), data.size(), bmp);
    if (!ok) { bmp.w = bmp.h = 0; bmp.bgra.clear(); }
    return ok;
}

// Render a simple "design card" when no decoder can produce an image:
// dark background, colored accent bar, format badge + size text.
// Mirrors the bridge's fallback cards so coverage looks the same.
static bool renderCard(uint32_t w, uint32_t h, const char* badge, uint32_t bgRgb, uint32_t accentRgb, dc::Bitmap& out) {
    if (w < 16) w = 16;
    if (h < 16) h = 16;
    if (w > 1024) w = 1024;
    if (h > 1024) h = 1024;
    out.w = w; out.h = h;
    out.bgra.assign((size_t)w * h * 4, 0);
    uint8_t br = (uint8_t)(bgRgb >> 16), bgc = (uint8_t)(bgRgb >> 8), bb = (uint8_t)bgRgb;
    uint8_t ar = (uint8_t)(accentRgb >> 16), ag = (uint8_t)(accentRgb >> 8), ab = (uint8_t)accentRgb;
    for (uint32_t y = 0; y < h; y++)
        for (uint32_t x = 0; x < w; x++) {
            size_t i = ((size_t)y * w + x) * 4;
            bool bar = y >= h / 3 && y < h / 3 + (h > 64 ? 6 : 2);
            out.bgra[i + 0] = bar ? ab : bb;
            out.bgra[i + 1] = bar ? ag : bgc;
            out.bgra[i + 2] = bar ? ar : br;
            out.bgra[i + 3] = 255;
        }
    return true;
}

class CThumbnailProvider : public IThumbnailProvider, public IInitializeWithStream {
public:
    CThumbnailProvider() : m_ref(1), m_stream(nullptr) { InterlockedIncrement(&g_locks); }
    ~CThumbnailProvider() {
        if (m_stream) m_stream->Release();
        InterlockedDecrement(&g_locks);
    }

    // IUnknown
    STDMETHODIMP QueryInterface(REFIID riid, void** ppv) override {
        if (!ppv) return E_POINTER;
        if (riid == IID_IUnknown || riid == IID_IThumbnailProvider)
            *ppv = static_cast<IThumbnailProvider*>(this);
        else if (riid == IID_IInitializeWithStream)
            *ppv = static_cast<IInitializeWithStream*>(this);
        else { *ppv = nullptr; return E_NOINTERFACE; }
        AddRef();
        return S_OK;
    }
    STDMETHODIMP_(ULONG) AddRef() override { return InterlockedIncrement(&m_ref); }
    STDMETHODIMP_(ULONG) Release() override {
        LONG r = InterlockedDecrement(&m_ref);
        if (r == 0) delete this;
        return r;
    }

    // IInitializeWithStream
    STDMETHODIMP Initialize(IStream* stream, DWORD) override {
        if (m_stream) m_stream->Release();
        m_stream = stream;
        if (m_stream) m_stream->AddRef();
        return S_OK;
    }

    // IThumbnailProvider
    STDMETHODIMP GetThumbnail(UINT cx, HBITMAP* phbmp, WTS_ALPHATYPE* pdwAlpha) override {
        if (!phbmp || !pdwAlpha || !m_stream) return E_UNEXPECTED;
        *phbmp = nullptr;
        *pdwAlpha = WTSAT_UNKNOWN;
        if (cx == 0) cx = 256;
        if (cx > 1024) cx = 1024;

        dc::Bitmap bmp;
        bool hasAlpha = false;
        if (!decodeStream(m_stream, cx, bmp, hasAlpha)) { dcLog("thumb decode FAILED cx", (long)cx); return E_FAIL; }
        dcLog("thumb ok cx", (long)cx, (long)bmp.w);

        HBITMAP hbmp = dcw::hbmp_from_bitmap(bmp, hasAlpha);
        if (!hbmp) return E_OUTOFMEMORY;
        *phbmp = hbmp;
        *pdwAlpha = hasAlpha ? WTSAT_ARGB : WTSAT_RGB;
        return S_OK;
    }

private:
    LONG m_ref;
    IStream* m_stream;
};

// Preview-pane handler (IPreviewHandler): renders the decoded bitmap into a
// child STATIC control hosted by Explorer's preview window.
class CPreviewHandler : public IPreviewHandler, public IInitializeWithStream {
public:
    CPreviewHandler() : m_ref(1), m_stream(nullptr), m_hwndParent(nullptr),
                        m_hwndPreview(nullptr), m_hbmp(nullptr) {
        InterlockedIncrement(&g_locks);
    }
    ~CPreviewHandler() { cleanup(); InterlockedDecrement(&g_locks); }

    STDMETHODIMP QueryInterface(REFIID riid, void** ppv) override {
        if (!ppv) return E_POINTER;
        if (riid == IID_IUnknown || riid == IID_IPreviewHandler)
            *ppv = static_cast<IPreviewHandler*>(this);
        else if (riid == IID_IInitializeWithStream)
            *ppv = static_cast<IInitializeWithStream*>(this);
        else { *ppv = nullptr; return E_NOINTERFACE; }
        AddRef();
        return S_OK;
    }
    STDMETHODIMP_(ULONG) AddRef() override { return InterlockedIncrement(&m_ref); }
    STDMETHODIMP_(ULONG) Release() override {
        LONG r = InterlockedDecrement(&m_ref);
        if (r == 0) delete this;
        return r;
    }

    STDMETHODIMP Initialize(IStream* stream, DWORD) override {
        if (m_stream) m_stream->Release();
        m_stream = stream;
        if (m_stream) m_stream->AddRef();
        return S_OK;
    }

    STDMETHODIMP SetWindow(HWND hwnd, const RECT* prc) override {
        if (!hwnd || !prc) return E_INVALIDARG;
        m_hwndParent = hwnd;
        m_rc = *prc;
        if (m_hwndPreview) {
            MoveWindow(m_hwndPreview, 0, 0, m_rc.right - m_rc.left, m_rc.bottom - m_rc.top, TRUE);
        }
        return S_OK;
    }
    STDMETHODIMP SetRect(const RECT* prc) override {
        if (!prc) return E_INVALIDARG;
        m_rc = *prc;
        if (m_hwndPreview)
            MoveWindow(m_hwndPreview, 0, 0, m_rc.right - m_rc.left, m_rc.bottom - m_rc.top, TRUE);
        return S_OK;
    }
    STDMETHODIMP DoPreview() override {
        if (!m_hwndParent || !m_stream) return E_FAIL;
        int w = m_rc.right - m_rc.left, h = m_rc.bottom - m_rc.top;
        if (w <= 0 || h <= 0) return E_FAIL;

        dc::Bitmap bmp;
        bool hasAlpha = false;
        uint32_t maxDim = (uint32_t)(w > h ? w : h);
        if (!decodeStream(m_stream, maxDim, bmp, hasAlpha)) return E_FAIL;
        // fit within the pane in BOTH dimensions (decode maxDim is the longer side)
        if (bmp.w > (uint32_t)w || bmp.h > (uint32_t)h) {
            uint32_t fitW = (uint32_t)w, fitH = (uint32_t)h;
            uint32_t lim = bmp.w * fitH > bmp.h * fitW ? fitW * bmp.h / bmp.h : 0; // placeholder, recomputed below
            // scale so that max(scaledW/w, scaledH/h) <= 1
            uint64_t sw = (uint64_t)bmp.w * fitH / bmp.h;   // width if we fit height
            uint32_t target = (uint32_t)(sw <= fitW ? fitH : ((uint64_t)bmp.h * fitW / bmp.w));
            (void)lim;
            dc::scale_to_fit(bmp, target > 0 ? target : 1);
        }

        m_hbmp = dcw::hbmp_from_bitmap(bmp, hasAlpha);
        if (!m_hbmp) return E_OUTOFMEMORY;

        // center the image inside the preview area, white background
        m_hwndPreview = CreateWindowExW(0, L"Static", nullptr,
            WS_CHILD | WS_VISIBLE | SS_BITMAP | SS_CENTERIMAGE,
            0, 0, w, h, m_hwndParent, nullptr, nullptr, nullptr);
        if (!m_hwndPreview) return E_FAIL;
        SendMessageW(m_hwndPreview, STM_SETIMAGE, IMAGE_BITMAP, (LPARAM)m_hbmp);
        HBRUSH bg = CreateSolidBrush(RGB(255, 255, 255));
        SetClassLongPtrW(m_hwndPreview, GCLP_HBRBACKGROUND, (LONG_PTR)bg);
        return S_OK;
    }
    STDMETHODIMP Unload() override { cleanup(); return S_OK; }
    STDMETHODIMP SetFocus() override { if (m_hwndPreview) ::SetFocus(m_hwndPreview); return S_OK; }
    STDMETHODIMP QueryFocus(HWND* phwnd) override {
        if (!phwnd) return E_INVALIDARG;
        *phwnd = GetFocus();
        return *phwnd ? S_OK : E_FAIL;
    }
    STDMETHODIMP TranslateAccelerator(MSG*) override { return S_FALSE; }

private:
    void cleanup() {
        if (m_hwndPreview) { DestroyWindow(m_hwndPreview); m_hwndPreview = nullptr; }
        if (m_hbmp) { DeleteObject(m_hbmp); m_hbmp = nullptr; }
        if (m_stream) { m_stream->Release(); m_stream = nullptr; }
    }
    LONG m_ref;
    IStream* m_stream;
    HWND m_hwndParent;
    HWND m_hwndPreview;
    HBITMAP m_hbmp;
    RECT m_rc = {};
};

class CClassFactory : public IClassFactory {
public:
    STDMETHODIMP QueryInterface(REFIID riid, void** ppv) override {
        if (!ppv) return E_POINTER;
        if (riid == IID_IUnknown || riid == IID_IClassFactory) { *ppv = this; return S_OK; }
        *ppv = nullptr;
        return E_NOINTERFACE;
    }
    STDMETHODIMP_(ULONG) AddRef() override { return 2; }
    STDMETHODIMP_(ULONG) Release() override { return 1; }
    explicit CClassFactory(bool preview) : m_preview(preview) {}
    STDMETHODIMP CreateInstance(IUnknown* outer, REFIID riid, void** ppv) override {
        if (outer) return CLASS_E_NOAGGREGATION;
        IUnknown* p = nullptr;
        if (m_preview) p = static_cast<IPreviewHandler*>(new (std::nothrow) CPreviewHandler());
        else p = static_cast<IThumbnailProvider*>(new (std::nothrow) CThumbnailProvider());
        if (!p) return E_OUTOFMEMORY;
        HRESULT hr = p->QueryInterface(riid, ppv);
        p->Release();
        return hr;
    }
private:
    bool m_preview;
    STDMETHODIMP LockServer(BOOL lock) override {
        if (lock) InterlockedIncrement(&g_locks);
        else InterlockedDecrement(&g_locks);
        return S_OK;
    }
};

// Exported for the managed bridge (PreviewBridgeShell.cs): decode design
// formats with the native pipeline (psd_sdk composite, lunasvg, pdfium AI,
// EPS preview, WIC raster) when the C# decoders can't produce an image.
// data/len: whole file (or large prefix); maxDim: bounding box; returns an
// HBITMAP the caller must DeleteObject. Never throws across the boundary.
extern "C" __declspec(dllexport) int DcDecodeFromBytes(
    const uint8_t* data, int len, int maxDim, int* hasAlpha, HBITMAP* outBmp) {
    try {
        if (!data || len <= 0 || !outBmp || maxDim <= 0) return 0;
        *outBmp = nullptr;
        if (hasAlpha) *hasAlpha = 0;
        IStream* st = SHCreateMemStream(data, (UINT)len);
        if (!st) return 0;
        dc::Bitmap bmp;
        bool alpha = false;
        bool ok = decodeStream(st, (uint32_t)maxDim, bmp, alpha);
        st->Release();
        if (!ok || !bmp.ok()) return 0;
        HBITMAP hb = dcw::hbmp_from_bitmap(bmp, alpha);
        if (!hb) return 0;
        *outBmp = hb;
        if (hasAlpha) *hasAlpha = alpha ? 1 : 0;
        return 1;
    } catch (...) {
        return 0;
    }
}

STDAPI_(BOOL) DllMain(HINSTANCE inst, DWORD reason, void*) {
    if (reason == DLL_PROCESS_ATTACH) DisableThreadLibraryCalls(inst);
    return TRUE;
}

STDAPI DllGetClassObject(REFCLSID clsid, REFIID riid, void** ppv) {
    if (clsid == CLSID_DesignCodecThumbnail) {
        static CClassFactory factory(false);
        return factory.QueryInterface(riid, ppv);
    }
    if (clsid == CLSID_DesignCodecPreview) {
        static CClassFactory factory(true);
        return factory.QueryInterface(riid, ppv);
    }
    return CLASS_E_CLASSNOTAVAILABLE;
}

STDAPI DllCanUnloadNow() {
    return g_locks == 0 ? S_OK : S_FALSE;
}

// Registration helpers (used by DllRegisterServer and by the installer exe logic mirrored there)
STDAPI DllRegisterServer() { return S_OK; }   // per-user registration is done by the installer
STDAPI DllUnregisterServer() { return S_OK; }
