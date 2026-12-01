#include "wicutil.h"
#include <wincodec.h>
#include <propvarutil.h>

namespace dcw {

static IWICImagingFactory* wic_factory() {
    static IWICImagingFactory* s_factory = nullptr;
    if (!s_factory) {
        CoCreateInstance(CLSID_WICImagingFactory, nullptr, CLSCTX_INPROC_SERVER,
                         IID_IWICImagingFactory, (void**)&s_factory);
    }
    return s_factory;
}

bool wic_decode(const uint8_t* d, size_t n, dc::Bitmap& out) {
    IWICImagingFactory* factory = wic_factory();
    if (!factory || !d || n == 0 || n > 0x7fffffff) return false;
    bool done = false;
    IWICStream* stream = nullptr;
    if (SUCCEEDED(factory->CreateStream(&stream)) && stream) {
        if (SUCCEEDED(stream->InitializeFromMemory((BYTE*)d, (DWORD)n))) {
            IWICBitmapDecoder* decoder = nullptr;
            if (SUCCEEDED(factory->CreateDecoderFromStream(stream, nullptr, WICDecodeMetadataCacheOnDemand, &decoder)) && decoder) {
                IWICBitmapFrameDecode* frame = nullptr;
                if (SUCCEEDED(decoder->GetFrame(0, &frame)) && frame) {
                    IWICFormatConverter* conv = nullptr;
                    if (SUCCEEDED(factory->CreateFormatConverter(&conv)) && conv) {
                        if (SUCCEEDED(conv->Initialize(frame, GUID_WICPixelFormat32bppBGRA,
                                                       WICBitmapDitherTypeNone, nullptr, 0.0,
                                                       WICBitmapPaletteTypeCustom))) {
                            UINT w = 0, h = 0;
                            conv->GetSize(&w, &h);
                            if (w > 0 && h > 0 && (uint64_t)w * h <= 400000000ull) {
                                out.w = w; out.h = h;
                                out.bgra.resize((size_t)w * h * 4);
                                done = SUCCEEDED(conv->CopyPixels(nullptr, w * 4,
                                       (UINT)out.bgra.size(), out.bgra.data()));
                            }
                        }
                        conv->Release();
                    }
                    frame->Release();
                }
                decoder->Release();
            }
        }
        stream->Release();
    }
    return done;
}

bool wic_encode(const dc::Bitmap& b, const wchar_t* path, int fmt) {
    IWICImagingFactory* factory = wic_factory();
    if (!factory || !b.ok() || !path) return false;
    GUID container = GUID_ContainerFormatPng;
    if (fmt == 1) container = GUID_ContainerFormatJpeg;
    else if (fmt == 2) container = GUID_ContainerFormatBmp;
    else if (fmt == 3) container = GUID_ContainerFormatTiff;

    bool done = false;
    IWICStream* stream = nullptr;
    if (SUCCEEDED(factory->CreateStream(&stream)) && stream) {
        if (SUCCEEDED(stream->InitializeFromFilename(path, GENERIC_WRITE))) {
            IWICBitmapEncoder* enc = nullptr;
            if (SUCCEEDED(factory->CreateEncoder(container, nullptr, &enc)) && enc) {
                if (SUCCEEDED(enc->Initialize(stream, WICBitmapEncoderNoCache))) {
                    IWICBitmapFrameEncode* frame = nullptr;
                    IPropertyBag2* props = nullptr;
                    if (SUCCEEDED(enc->CreateNewFrame(&frame, &props)) && frame) {
                        if (props && fmt == 1) {
                            PROPBAG2 opt = {};
                            opt.pstrName = (LPOLESTR)L"ImageQuality";
                            VARIANT v; VariantInit(&v); v.vt = VT_R4; v.fltVal = 0.92f;
                            props->Write(1, &opt, &v);
                        }
                        if (SUCCEEDED(frame->Initialize(props)) &&
                            SUCCEEDED(frame->SetSize(b.w, b.h))) {
                            WICPixelFormatGUID pf = GUID_WICPixelFormat32bppBGRA;
                            if (SUCCEEDED(frame->SetPixelFormat(&pf))) {
                                IWICBitmap* memBmp = nullptr;
                                if (SUCCEEDED(factory->CreateBitmapFromMemory(
                                        b.w, b.h, GUID_WICPixelFormat32bppBGRA,
                                        b.w * 4, (UINT)b.bgra.size(),
                                        (BYTE*)b.bgra.data(), &memBmp)) && memBmp) {
                                    IWICBitmapSource* src = nullptr;
                                    IWICFormatConverter* conv = nullptr;
                                    if (pf == GUID_WICPixelFormat32bppBGRA) {
                                        src = memBmp;
                                    } else if (SUCCEEDED(factory->CreateFormatConverter(&conv)) && conv &&
                                               SUCCEEDED(conv->Initialize(memBmp, pf, WICBitmapDitherTypeNone,
                                                                          nullptr, 0.0, WICBitmapPaletteTypeCustom))) {
                                        src = conv;
                                    }
                                    if (src) {
                                        WICRect rc = {0, 0, (INT)b.w, (INT)b.h};
                                        if (SUCCEEDED(frame->WriteSource(src, &rc)))
                                            done = SUCCEEDED(frame->Commit()) && SUCCEEDED(enc->Commit());
                                    }
                                    if (conv) conv->Release();
                                    memBmp->Release();
                                }
                            }
                        }
                        if (props) props->Release();
                        frame->Release();
                    }
                }
                enc->Release();
            }
        }
        stream->Release();
    }
    return done;
}

HBITMAP hbmp_from_bitmap(const dc::Bitmap& b, bool premult) {
    if (!b.ok()) return nullptr;
    dc::Bitmap copy = b;
    if (premult) dc::premultiply_alpha(copy);

    BITMAPINFOHEADER bih = {};
    bih.biSize = sizeof(bih);
    bih.biWidth = (LONG)copy.w;
    bih.biHeight = -(LONG)copy.h; // top-down
    bih.biPlanes = 1;
    bih.biBitCount = 32;
    bih.biCompression = BI_RGB;

    void* bits = nullptr;
    HDC screen = GetDC(nullptr);
    HBITMAP hbmp = CreateDIBSection(screen, (BITMAPINFO*)&bih, DIB_RGB_COLORS, &bits, nullptr, 0);
    if (screen) ReleaseDC(nullptr, screen);
    if (!hbmp || !bits) return nullptr;
    memcpy(bits, copy.bgra.data(), copy.bgra.size());
    return hbmp;
}

} // namespace dcw
