// DesignCodec shell extension: IThumbnailProvider for design formats.
// Plain COM, no ATL: clang/MinGW friendly.
#include <windows.h>
#include <initguid.h>
#include <shlobj.h>
#include <thumbcache.h>
#include <new>
#include <vector>

#include "../../common/decode.h"
#include "../wicutil.h"

// {7C4A9E21-6B3D-4F58-9A2E-1D8C5B0F3E47}
static const CLSID CLSID_DesignCodecThumbnail =
    {0x7c4a9e21, 0x6b3d, 0x4f58, {0x9a, 0x2e, 0x1d, 0x8c, 0x5b, 0xf0, 0x3e, 0x47}};

static LONG g_locks = 0;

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

        std::vector<uint8_t> data;
        if (!readStream(data)) return E_FAIL;
        if (data.empty()) return E_FAIL;

        dc::Fmt fmt = dc::sniff(data.data(), data.size());
        dc::Bitmap bmp;
        bool hasAlpha = false;

        switch (fmt) {
            case dc::Fmt::PSD:
            case dc::Fmt::PSB: {
                std::vector<uint8_t> jpeg;
                uint32_t tw = 0, th = 0;
                bool got = false;
                if (dc::psd_extract_thumbnail(data.data(), data.size(), jpeg, tw, th)) {
                    // Use the embedded thumbnail when it is big enough for the request
                    if (tw >= cx || th >= cx) got = dcw::wic_decode(jpeg.data(), jpeg.size(), bmp);
                    if (got && (bmp.w > cx || bmp.h > cx)) dc::scale_to_fit(bmp, cx);
                }
                if (!got && m_wholeFile) {
                    got = dc::psd_decode_composite(data.data(), data.size(), bmp);
                    if (got) {
                        hasAlpha = true;
                        dc::scale_to_fit(bmp, cx);
                    }
                }
                if (!got && !bmp.ok() && !jpeg.empty())
                    got = dcw::wic_decode(jpeg.data(), jpeg.size(), bmp);
                break;
            }
            case dc::Fmt::SVG:
                if (dc::svg_decode(data.data(), data.size(), cx, bmp)) hasAlpha = true;
                break;
            case dc::Fmt::AI_PDF:
                dc::ai_decode(data.data(), data.size(), cx, bmp);
                break;
            case dc::Fmt::EPS: {
                std::vector<uint8_t> tiff;
                if (dc::eps_extract_preview(data.data(), data.size(), tiff) &&
                    dcw::wic_decode(tiff.data(), tiff.size(), bmp))
                    dc::scale_to_fit(bmp, cx);
                break;
            }
            default:
                return E_FAIL;
        }
        if (!bmp.ok()) return E_FAIL;

        HBITMAP hbmp = dcw::hbmp_from_bitmap(bmp, hasAlpha);
        if (!hbmp) return E_OUTOFMEMORY;
        *phbmp = hbmp;
        *pdwAlpha = hasAlpha ? WTSAT_ARGB : WTSAT_RGB;
        return S_OK;
    }

private:
    bool readStream(std::vector<uint8_t>& out) {
        m_wholeFile = false;
        STATSTG st = {};
        ULONGLONG size = 0;
        if (SUCCEEDED(m_stream->Stat(&st, STATFLAG_NONAME))) size = st.cbSize.QuadPart;
        ULONGLONG toRead = size;
        if (toRead == 0 || toRead > 256ull * 1024 * 1024) {
            // too big (or unknown): read a prefix, enough for the fast paths
            toRead = 32ull * 1024 * 1024;
        } else {
            m_wholeFile = true;
        }
        out.resize((size_t)toRead);
        LARGE_INTEGER zero = {};
        m_stream->Seek(zero, STREAM_SEEK_SET, nullptr);
        ULONG got = 0;
        HRESULT hr = m_stream->Read(out.data(), (ULONG)toRead, &got);
        if (FAILED(hr) || got == 0) { out.clear(); return false; }
        out.resize(got);
        return true;
    }

    LONG m_ref;
    IStream* m_stream;
    bool m_wholeFile = false;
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
    STDMETHODIMP CreateInstance(IUnknown* outer, REFIID riid, void** ppv) override {
        if (outer) return CLASS_E_NOAGGREGATION;
        CThumbnailProvider* p = new (std::nothrow) CThumbnailProvider();
        if (!p) return E_OUTOFMEMORY;
        HRESULT hr = p->QueryInterface(riid, ppv);
        p->Release();
        return hr;
    }
    STDMETHODIMP LockServer(BOOL lock) override {
        if (lock) InterlockedIncrement(&g_locks);
        else InterlockedDecrement(&g_locks);
        return S_OK;
    }
};

STDAPI_(BOOL) DllMain(HINSTANCE inst, DWORD reason, void*) {
    if (reason == DLL_PROCESS_ATTACH) DisableThreadLibraryCalls(inst);
    return TRUE;
}

STDAPI DllGetClassObject(REFCLSID clsid, REFIID riid, void** ppv) {
    if (clsid != CLSID_DesignCodecThumbnail) return CLASS_E_CLASSNOTAVAILABLE;
    static CClassFactory factory;
    return factory.QueryInterface(riid, ppv);
}

STDAPI DllCanUnloadNow() {
    return g_locks == 0 ? S_OK : S_FALSE;
}

// Registration helpers (used by DllRegisterServer and by the installer exe logic mirrored there)
STDAPI DllRegisterServer() { return S_OK; }   // per-user registration is done by the installer
STDAPI DllUnregisterServer() { return S_OK; }
