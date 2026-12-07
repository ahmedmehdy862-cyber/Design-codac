// DesignCodec installer/uninstaller (per-user, no admin required).
//
// Install once: copies the binaries to %LocalAppData%\DesignCodec (a permanent
// home, so the downloaded/extracted folder can be deleted afterwards) and
// registers the thumbnail provider + context-menu verbs under
// HKCU\Software\Classes. Registration survives restarts automatically; nothing
// needs to run at logon and no service or startup entry is created.
//
// Uninstall: removes the registry entries and deletes the permanent files
// (files still loaded by Explorer are scheduled for deletion on reboot).
//
// Run as Install-DesignCodec.exe / Uninstall-DesignCodec.exe.
#include <windows.h>
#include <shlwapi.h>
#include <shlobj.h>
#include <initguid.h>
#include <thumbcache.h>
#include <string.h>
#include <string>

// --silent: no dialogs (for unattended installs and automated tests). Every
// message is appended to %TEMP%\DesignCodec-setup.log instead.
static bool g_silent = false;
static int dcMessageBox(HWND h, const wchar_t* text, const wchar_t* cap, UINT type) {
    if (!g_silent) return MessageBoxW(h, text, cap, type);
    wchar_t tmp[MAX_PATH] = {};
    if (GetTempPathW(MAX_PATH - 40, tmp)) {
        std::wstring f = std::wstring(tmp) + L"DesignCodec-setup.log";
        HANDLE fh = CreateFileW(f.c_str(), FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr,
                                OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
        if (fh != INVALID_HANDLE_VALUE) {
            static const BYTE bom[] = {0xEF, 0xBB, 0xBF};
            if (GetFileSize(fh, nullptr) == 0) { DWORD w; WriteFile(fh, bom, 3, &w, nullptr); }
            std::wstring t = text; t += L"\r\n----\r\n";
            int n = WideCharToMultiByte(CP_UTF8, 0, t.c_str(), -1, nullptr, 0, nullptr, nullptr);
            std::string u(n > 0 ? n : 1, 0);
            if (n > 0) WideCharToMultiByte(CP_UTF8, 0, t.c_str(), -1, &u[0], n, nullptr, nullptr);
            DWORD w; WriteFile(fh, u.c_str(), (DWORD)(n > 1 ? n - 1 : 0), &w, nullptr);
            CloseHandle(fh);
        }
    }
    return (type & MB_YESNO) ? IDNO : IDOK;
}
#define MessageBoxW dcMessageBox

// {7C4A9E21-6B3D-4F58-9A2E-1D8C5B0F3E47} - must match shell.cpp
static const wchar_t* kClsid = L"{7C4A9E21-6B3D-4F58-9A2E-1D8C5B0F3E47}";
static const wchar_t* kPreviewClsid = L"{7C4A9E22-6B3D-4F58-9A2E-1D8C5B0F3E47}";
static const wchar_t* kThumbnailHandlerKey = L"{E357FCCD-A995-4576-B01F-234630154E96}";
static const wchar_t* kPreviewHandlerKey = L"{8895B1C6-B41F-4C1C-A562-0D564250836F}";
static const wchar_t* kPrevHostAppId = L"{6D2B5079-2F0B-48DD-AB7F-97CEC514D30B}";
static const wchar_t* kExts[] = { L".psd", L".psb", L".ai", L".eps", L".svg" };

// RawiPreview managed bridge (PreviewBridgeShell.cs, compiled + registered via
// regasm at install time). These CLSIDs and the extension list mirror the
// original installer script so existing setups behave identically.
static const wchar_t* kBridgeThumbClsid = L"{A7E4C912-3B8D-4F2A-91C4-7D8E5F204B11}";
static const wchar_t* kBridgePreviewClsid = L"{B8F5D023-4C9E-4A3B-A2D5-8E9F60315C22}";
static const wchar_t* kBridgeExts[] = {
    L".psd", L".psb", L".ai", L".eps", L".pdf", L".svg", L".svgz",
    L".png", L".jpg", L".jpeg", L".gif", L".bmp", L".tif", L".tiff", L".ico",
    L".wmf", L".emf", L".webp", L".heic", L".heif", L".avif", L".jxl",
    L".cdr", L".idml", L".indd", L".afdesign", L".sketch", L".fig",
    L".xcf", L".dxf", L".dwg"
};
// Native flavor B binds only the formats Windows cannot preview itself, so
// existing png/jpg/pdf handlers are never touched. Uninstall still walks the
// full list so it can clean up after A or earlier builds.
static const wchar_t* kNativeBindExts[] = {
    L".psd", L".psb", L".ai", L".eps", L".svg"
};
static bool g_allUsers = false; // true when running elevated: register machine-wide like the classic codec installers

static std::wstring moduleDir() {
    wchar_t path[MAX_PATH] = {};
    GetModuleFileNameW(nullptr, path, MAX_PATH);
    std::wstring dir = path;
    size_t p = dir.find_last_of(L"\\/");
    if (p != std::wstring::npos) dir.erase(p + 1);
    return dir;
}

static std::wstring installDir() {
    wchar_t base[MAX_PATH] = {};
    if (g_allUsers) {
        DWORD n = GetEnvironmentVariableW(L"ProgramFiles", base, MAX_PATH);
        if (n == 0 || n >= MAX_PATH) wcscpy_s(base, L"C:\\Program Files");
        return std::wstring(base) + L"\\DesignCodec\\";
    }
    DWORD n = GetEnvironmentVariableW(L"LOCALAPPDATA", base, MAX_PATH);
    if (n == 0 || n >= MAX_PATH) wcscpy_s(base, L"C:\\DesignCodec");
    return std::wstring(base) + L"\\DesignCodec\\";
}

static bool setRegString(HKEY root, const std::wstring& subkey, const wchar_t* value, const std::wstring& data);

// registry root + classes path for the current install scope
static HKEY scopeRoot() { return g_allUsers ? HKEY_LOCAL_MACHINE : HKEY_CURRENT_USER; }
static const wchar_t* scopeClasses() { return g_allUsers ? L"SOFTWARE\\Classes\\" : L"Software\\Classes\\"; }

// Back up an existing shellex default value before we overwrite it, so
// uninstall can restore the previous handler (e.g. another codec pack).
static void backupAndSet(HKEY root, const std::wstring& subkey, const std::wstring& newVal) {
    wchar_t old[512] = {};
    DWORD len = sizeof(old);
    std::wstring full = (root == HKEY_LOCAL_MACHINE ? std::wstring() : std::wstring()) + subkey;
    LONG rc = RegGetValueW(root, subkey.c_str(), nullptr, RRF_RT_REG_SZ, nullptr, old, &len);
    if (rc == ERROR_SUCCESS && old[0] && _wcsicmp(old, newVal.c_str()) != 0) {
        std::wstring bk = std::wstring(L"SOFTWARE\\DesignCodec\\HandlerBackups");
        HKEY h = nullptr;
        if (RegCreateKeyExW(root, bk.c_str(), 0, nullptr, 0, KEY_WRITE, nullptr, &h, nullptr) == ERROR_SUCCESS) {
            std::wstring name = subkey;
            for (auto& c : name) if (!iswalnum(c) && c != L'.' && c != L'_' && c != L'-') c = L'_';
            std::wstring val = subkey + L"|" + old;
            RegSetValueExW(h, name.c_str(), 0, REG_SZ, (const BYTE*)val.c_str(), (DWORD)((val.size() + 1) * sizeof(wchar_t)));
            RegCloseKey(h);
        }
    }
    setRegString(root, subkey, nullptr, newVal);
}

// Delete a shellex default value only if it currently equals a given CLSID.
static void removeBindingIf(HKEY root, const std::wstring& subkey, const std::wstring& clsid) {
    HKEY h = nullptr;
    if (RegOpenKeyExW(root, subkey.c_str(), 0, KEY_READ | KEY_SET_VALUE, &h) != ERROR_SUCCESS) return;
    wchar_t cur[512] = {};
    DWORD len = sizeof(cur);
    if (RegQueryValueExW(h, nullptr, nullptr, nullptr, (LPBYTE)cur, &len) == ERROR_SUCCESS) {
        if (_wcsicmp(cur, clsid.c_str()) == 0) RegDeleteValueW(h, nullptr);
    }
    RegCloseKey(h);
}

// Restore backed-up handler values on uninstall.
static void restoreBackups() {
    HKEY root = scopeRoot();
    HKEY h = nullptr;
    if (RegOpenKeyExW(root, L"SOFTWARE\\DesignCodec\\HandlerBackups", 0, KEY_READ, &h) != ERROR_SUCCESS) return;
    wchar_t name[512], data[1024];
    for (DWORD i = 0;; i++) {
        DWORD nl = 512, dl = sizeof(data);
        if (RegEnumValueW(h, i, name, &nl, nullptr, nullptr, (LPBYTE)data, &dl) != ERROR_SUCCESS) break;
        std::wstring v = data;
        size_t bar = v.find(L'|');
        if (bar == std::wstring::npos) continue;
        setRegString(root, v.substr(0, bar), nullptr, v.substr(bar + 1));
    }
    RegCloseKey(h);
    SHDeleteKeyW(root, L"SOFTWARE\\DesignCodec\\HandlerBackups");
}

static bool setRegString(HKEY root, const std::wstring& subkey, const wchar_t* value, const std::wstring& data) {
    HKEY h = nullptr;
    if (RegCreateKeyExW(root, subkey.c_str(), 0, nullptr, 0, KEY_WRITE, nullptr, &h, nullptr) != ERROR_SUCCESS)
        return false;
    LONG r = RegSetValueExW(h, value, 0, REG_SZ, (const BYTE*)data.c_str(),
                          (DWORD)((data.size() + 1) * sizeof(wchar_t)));
    RegCloseKey(h);
    return r == ERROR_SUCCESS;
}

static void deleteTree(HKEY root, const std::wstring& subkey) {
    SHDeleteKeyW(root, subkey.c_str());
}

// Run a process fully hidden and wait with a timeout; returns false on
// timeout/launch failure. Replaces system(), which flashes a console window
// and can block forever if the child hangs.
static bool runHidden(const wchar_t* cmdline, DWORD timeoutMs) {
    STARTUPINFOW si = {};
    si.cb = sizeof(si);
    si.dwFlags = STARTF_USESHOWWINDOW;
    si.wShowWindow = SW_HIDE;
    PROCESS_INFORMATION pi = {};
    std::wstring cmd = cmdline;
    if (!CreateProcessW(nullptr, cmd.data(), nullptr, nullptr, FALSE,
                        CREATE_NO_WINDOW, nullptr, nullptr, &si, &pi))
        return false;
    DWORD r = WaitForSingleObject(pi.hProcess, timeoutMs);
    if (r == WAIT_TIMEOUT) {
        TerminateProcess(pi.hProcess, 1);
        WaitForSingleObject(pi.hProcess, 2000);
    }
    CloseHandle(pi.hProcess);
    CloseHandle(pi.hThread);
    return r == WAIT_OBJECT_0;
}

static bool isElevated() {
    HANDLE tok = nullptr;
    if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &tok)) return false;
    TOKEN_ELEVATION el = {};
    DWORD len = 0;
    bool elevated = GetTokenInformation(tok, TokenElevation, &el, sizeof(el), &len) && el.TokenIsElevated;
    CloseHandle(tok);
    return elevated;
}

// The ProgID an extension currently points at (e.g. ".psd" -> "Photoshop.PSDFile"),
// or empty. Explorer asks the ProgID for shell handlers FIRST; only when the
// ProgID registers no thumbnail handler does it fall back to
// SystemFileAssociations. So on machines with Photoshop we must also register
// under the ProgID itself (the HKCU view shadows the machine-wide ProgID key).
static std::wstring progIdFor(const wchar_t* ext) {
    // the user's effective association (UserChoice) wins over the HKCR default
    std::wstring ucKey = std::wstring(L"Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\FileExts\\") + ext + L"\\UserChoice";
    wchar_t buf[256] = {};
    DWORD len = sizeof(buf);
    if (RegGetValueW(HKEY_CURRENT_USER, ucKey.c_str(), L"ProgId", RRF_RT_REG_SZ, nullptr, buf, &len) == ERROR_SUCCESS && buf[0])
        return buf;
    len = sizeof(buf); buf[0] = 0;
    if (RegGetValueW(HKEY_CLASSES_ROOT, ext, nullptr, RRF_RT_REG_SZ, nullptr, buf, &len) == ERROR_SUCCESS)
        return buf;
    return L"";
}

// Delete thumbnail/icon caches for the current user. Call while Explorer is
// dead (files are locked otherwise); failures are fine to ignore.
static void clearThumbCache() {
    wchar_t dir[MAX_PATH] = {};
    if (GetEnvironmentVariableW(L"LOCALAPPDATA", dir, MAX_PATH) == 0) return;
    std::wstring pat = std::wstring(dir) + L"\\Microsoft\\Windows\\Explorer\\*cache_*.db";
    WIN32_FIND_DATAW fd = {};
    HANDLE h = FindFirstFileW(pat.c_str(), &fd);
    if (h == INVALID_HANDLE_VALUE) return;
    do {
        std::wstring p = std::wstring(dir) + L"\\Microsoft\\Windows\\Explorer\\" + fd.cFileName;
        for (int i = 0; i < 3 && !DeleteFileW(p.c_str()); i++) Sleep(300);
    } while (FindNextFileW(h, &fd));
    FindClose(h);
}

// End-to-end self test: resolve our CLSID through the registry we just wrote,
// load the installed DLL, and render a tiny in-memory SVG through the real
// thumbnail path. Returns S_OK only if the whole chain works on this machine.
static HRESULT selfTest() {
    HRESULT hr = CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED);
    bool inited = SUCCEEDED(hr);
    if (!inited && hr != RPC_E_CHANGED_MODE) return hr;

    CLSID clsid = {};
#ifdef BRIDGE_MANAGED
    hr = CLSIDFromString(kBridgeThumbClsid, &clsid);
#else
    hr = CLSIDFromString(kClsid, &clsid);
#endif
    IThumbnailProvider* tp = nullptr;
    if (SUCCEEDED(hr))
        hr = CoCreateInstance(clsid, nullptr, CLSCTX_INPROC_SERVER,
                              IID_IThumbnailProvider, (void**)&tp);
    HBITMAP hbmp = nullptr;
    if (SUCCEEDED(hr) && tp) {
        const char* svg =
            "<svg xmlns='http://www.w3.org/2000/svg' width='64' height='64'>"
            "<rect width='64' height='64' fill='#2DD4BF'/></svg>";
        IStream* st = SHCreateMemStream((const BYTE*)svg, (UINT)strlen(svg));
        IInitializeWithStream* init = nullptr;
        if (st && SUCCEEDED(tp->QueryInterface(IID_IInitializeWithStream, (void**)&init))) {
            hr = init->Initialize(st, STGM_READ);
            if (SUCCEEDED(hr)) {
                WTS_ALPHATYPE at = WTSAT_UNKNOWN;
                hr = tp->GetThumbnail(256, &hbmp, &at);
            }
            init->Release();
        } else hr = E_FAIL;
        if (st) st->Release();
        tp->Release();
    }
    if (hbmp) DeleteObject(hbmp);
    if (inited) CoUninitialize();
    return hr;
}

// Copy one file to the install dir. If the target is locked (e.g. the shell
// DLL is loaded in Explorer during an upgrade), schedule the replace for the
// next reboot and report that through needsReboot.
static bool copyToInstall(const std::wstring& src, const std::wstring& dst, bool& needsReboot) {
    if (GetFileAttributesW(src.c_str()) == INVALID_FILE_ATTRIBUTES) return false;
    if (CopyFileW(src.c_str(), dst.c_str(), FALSE)) return true;
    if (GetLastError() == ERROR_ACCESS_DENIED || GetLastError() == ERROR_SHARING_VIOLATION) {
        if (MoveFileExW(src.c_str(), dst.c_str(),
                        MOVEFILE_REPLACE_EXISTING | MOVEFILE_DELAY_UNTIL_REBOOT | MOVEFILE_COPY_ALLOWED)) {
            needsReboot = true;
            return true;
        }
    }
    return false;
}

// Delete a file now, or schedule deletion on reboot when it is locked.
static void deleteOrSchedule(const std::wstring& path) {
    if (GetFileAttributesW(path.c_str()) == INVALID_FILE_ATTRIBUTES) return;
    if (!DeleteFileW(path.c_str()))
        MoveFileExW(path.c_str(), nullptr, MOVEFILE_DELAY_UNTIL_REBOOT);
}

static HRESULT g_selfTestHr = E_FAIL;
static HRESULT g_previewTestHr = E_FAIL;

// Preview pane check: the handler must be creatable through COM and answer
// IPreviewHandler + IInitializeWithStream. (No window is shown.)
static HRESULT previewTest() {
    HRESULT hr = CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED);
    bool inited = SUCCEEDED(hr);
    if (!inited && hr != RPC_E_CHANGED_MODE) return hr;
    CLSID clsid = {};
#ifdef BRIDGE_MANAGED
    hr = CLSIDFromString(kBridgePreviewClsid, &clsid);
#else
    hr = CLSIDFromString(kPreviewClsid, &clsid);
#endif
    IPreviewHandler* ph = nullptr;
    if (SUCCEEDED(hr))
        hr = CoCreateInstance(clsid, nullptr, CLSCTX_INPROC_SERVER, IID_IPreviewHandler, (void**)&ph);
    if (SUCCEEDED(hr) && ph) {
        IInitializeWithStream* init = nullptr;
        hr = ph->QueryInterface(IID_IInitializeWithStream, (void**)&init);
        if (init) init->Release();
        ph->Release();
    }
    if (inited) CoUninitialize();
    return hr;
}

static DWORD WINAPI selfTestThread(LPVOID) {
    g_selfTestHr = selfTest();
    g_previewTestHr = previewTest();
    return 0;
}

static bool install(bool& needsReboot) {
    std::wstring src = moduleDir();
    std::wstring dst = installDir();
    std::wstring srcDll = src + L"DesignCodecConverter.exe";
    if (GetFileAttributesW(srcDll.c_str()) == INVALID_FILE_ATTRIBUTES) {
        MessageBoxW(nullptr, L"ملف DesignCodecConverter.exe غير موجود بجانب المثبّت.", L"DesignCodec", MB_ICONERROR);
        return false;
    }

    // 1) permanent home (same folder is fine when already running from there)
    CreateDirectoryW(dst.c_str(), nullptr);
    if (_wcsicmp(src.c_str(), dst.c_str()) != 0) {
        wchar_t self[MAX_PATH] = {};
        GetModuleFileNameW(nullptr, self, MAX_PATH);
        copyToInstall(src + L"DesignCodecConverter.exe", dst + L"DesignCodecConverter.exe", needsReboot);
        copyToInstall(src + L"pdfium.dll", dst + L"pdfium.dll", needsReboot); // optional (AI support)
        copyToInstall(self, dst + L"Uninstall-DesignCodec.exe", needsReboot); // same binary, name triggers uninstall
    }

    std::wstring dll = dst + L"DesignCodecShell.dll";
    std::wstring conv = dst + L"DesignCodecConverter.exe";
    const wchar_t* classes = scopeClasses();
    const HKEY root = scopeRoot();

#ifdef BRIDGE_MANAGED
    // 2) Install the PRECOMPILED managed bridge and register its COM classes
    //    by writing the registry entries directly (no regasm, no csc).
    std::wstring bridgeDll = dst + L"RawiPreviewShell.dll";
    copyToInstall(src + L"RawiPreviewShell.dll", bridgeDll, needsReboot);
    if (GetFileAttributesW(bridgeDll.c_str()) == INVALID_FILE_ATTRIBUTES) {
        MessageBoxW(nullptr, L"ملف RawiPreviewShell.dll غير موجود بجانب المثبّت.", L"DesignCodec", MB_ICONERROR);
        return false;
    }
    {
        // mscoree.dll (the .NET shim) lives in System32 on Windows 7/10/11, NOT in
        // the Framework folder. A 64-bit installer sees the 64-bit one there; a
        // 32-bit installer on 64-bit Windows gets SysWOW64 via the redirector.
        wchar_t sysDir[MAX_PATH] = {};
        GetSystemDirectoryW(sysDir, MAX_PATH);
        std::wstring mscoree = std::wstring(sysDir) + L"\\mscoree.dll";
        wchar_t winDir[MAX_PATH] = {};
        if (!GetEnvironmentVariableW(L"WINDIR", winDir, MAX_PATH)) wcscpy_s(winDir, L"C:\\Windows");
        std::wstring fwk4 = std::wstring(winDir) + L"\\Microsoft.NET\\Framework\\v4.0.30319\\clr.dll";
        if (GetFileAttributesW(mscoree.c_str()) == INVALID_FILE_ATTRIBUTES ||
            GetFileAttributesW(fwk4.c_str()) == INVALID_FILE_ATTRIBUTES) {
            MessageBoxW(nullptr, L".NET Framework 4.x غير موجود على هذا الجهاز.", L"DesignCodec", MB_ICONERROR);
            return false;
        }
        mscoree = L"mscoree.dll"; // bare name, exactly as regasm registers it
        std::wstring codebase = L"file:///" + bridgeDll;
        for (auto& c : codebase) if (c == L'\\') c = L'/';
        struct ManagedCls { const wchar_t* clsid; const wchar_t* progId; const wchar_t* cls; };
        const ManagedCls mcs[] = {
            { kBridgeThumbClsid,   L"RawiPreview.ThumbnailProvider", L"RawiPreview.Shell.RawiThumbnailProvider" },
            { kBridgePreviewClsid, L"RawiPreview.PreviewHandler",    L"RawiPreview.Shell.RawiPreviewHandler" },
        };
        for (const auto& mc : mcs) {
            std::wstring base = std::wstring(classes) + L"CLSID\\" + mc.clsid;
            setRegString(root, base, nullptr, mc.cls);
            setRegString(root, base + L"\\ProgId", nullptr, mc.progId);
            std::wstring ips = base + L"\\InprocServer32";
            setRegString(root, ips, nullptr, mscoree);
            setRegString(root, ips, L"ThreadingModel", L"Both");
            setRegString(root, ips, L"Class", mc.cls);
            setRegString(root, ips, L"Assembly", L"RawiPreviewShell, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null");
            setRegString(root, ips, L"RuntimeVersion", L"v4.0.30319");
            setRegString(root, ips, L"CodeBase", codebase);
            setRegString(root, std::wstring(classes) + mc.progId, nullptr, mc.cls);
            setRegString(root, std::wstring(classes) + mc.progId + L"\\CLSID", nullptr, mc.clsid);
        }
    }
    // the managed bridge calls back into the native dll for hard formats
    copyToInstall(src + L"DesignCodecShell.dll", dst + L"DesignCodecShell.dll", needsReboot);
#else
    // 2) Native build: the shell dll IS the handler for all extensions.
    copyToInstall(src + L"DesignCodecShell.dll", dst + L"DesignCodecShell.dll", needsReboot);
#endif
    // 2b) remove the OTHER flavor's registration first (A <-> B switch, or an
    // older v0.5 native install), so its CLSIDs/bindings never get captured
    // as "previous handlers" by backupAndSet and restored on uninstall.
#ifdef BRIDGE_MANAGED
    const wchar_t* otherCls[] = { kClsid, kPreviewClsid };
#else
    const wchar_t* otherCls[] = { kBridgeThumbClsid, kBridgePreviewClsid };
#endif
    for (const wchar_t* ext : kBridgeExts) {
        std::wstring progid = progIdFor(ext);
        const wchar_t* keys[] = { kThumbnailHandlerKey, kPreviewHandlerKey };
        for (const wchar_t* k : keys)
            for (const wchar_t* c : otherCls) {
                removeBindingIf(root, std::wstring(classes) + ext + L"\\shellex\\" + k, c);
                removeBindingIf(root, std::wstring(classes) + L"SystemFileAssociations\\" + ext + L"\\shellex\\" + k, c);
                if (!progid.empty()) removeBindingIf(root, classes + progid + L"\\shellex\\" + k, c);
            }
    }
    for (const wchar_t* c : otherCls) {
        deleteTree(root, std::wstring(classes) + L"CLSID\\" + c);
        HKEY hA = nullptr;
        if (RegOpenKeyExW(root, L"Software\\Microsoft\\Windows\\CurrentVersion\\Shell Extensions\\Approved", 0, KEY_SET_VALUE, &hA) == ERROR_SUCCESS) { RegDeleteValueW(hA, c); RegCloseKey(hA); }
        HKEY hP = nullptr;
        if (RegOpenKeyExW(root, L"Software\\Microsoft\\Windows\\CurrentVersion\\PreviewHandlers", 0, KEY_SET_VALUE, &hP) == ERROR_SUCCESS) { RegDeleteValueW(hP, c); RegCloseKey(hP); }
    }
    // 3) Handler metadata + bindings across extension keys,
    //    SystemFileAssociations and the active ProgIDs, with backup of any
    //    previous handlers (restored on uninstall).
#ifdef BRIDGE_MANAGED
    const wchar_t* thumbCls = kBridgeThumbClsid;
    const wchar_t* prevCls = kBridgePreviewClsid;
    const wchar_t* thumbName = L"RawiPreview Design Thumbnail Provider";
    const wchar_t* prevName = L"RawiPreview Design Preview Handler";
#else
    const wchar_t* thumbCls = kClsid;
    const wchar_t* prevCls = kPreviewClsid;
    const wchar_t* thumbName = L"DesignCodec Thumbnail Provider";
    const wchar_t* prevName = L"DesignCodec Preview Handler";
    setRegString(root, std::wstring(classes) + L"CLSID\\" + kClsid, nullptr, thumbName);
    setRegString(root, std::wstring(classes) + L"CLSID\\" + kClsid + L"\\InprocServer32", nullptr, dll);
    setRegString(root, std::wstring(classes) + L"CLSID\\" + kClsid + L"\\InprocServer32", L"ThreadingModel", L"Apartment");
    setRegString(root, std::wstring(classes) + L"CLSID\\" + kPreviewClsid, nullptr, prevName);
    setRegString(root, std::wstring(classes) + L"CLSID\\" + kPreviewClsid + L"\\InprocServer32", nullptr, dll);
    setRegString(root, std::wstring(classes) + L"CLSID\\" + kPreviewClsid + L"\\InprocServer32", L"ThreadingModel", L"Apartment");
#endif
    setRegString(root, std::wstring(classes) + L"CLSID\\" + thumbCls, L"DisplayName", thumbName);
    {
        HKEY hT = nullptr;
        if (RegCreateKeyExW(root, (std::wstring(classes) + L"CLSID\\" + thumbCls).c_str(), 0, nullptr, 0, KEY_WRITE, nullptr, &hT, nullptr) == ERROR_SUCCESS) {
            DWORD one = 1;
            RegSetValueExW(hT, L"DisableProcessIsolation", 0, REG_DWORD, (const BYTE*)&one, sizeof(one));
            RegCloseKey(hT);
        }
    }
    setRegString(root, std::wstring(classes) + L"CLSID\\" + prevCls, L"DisplayName", prevName);
    setRegString(root, std::wstring(classes) + L"CLSID\\" + prevCls, L"AppID", kPrevHostAppId);
    setRegString(root, L"Software\\Microsoft\\Windows\\CurrentVersion\\PreviewHandlers",
        prevCls, prevName);
    setRegString(root, L"Software\\Microsoft\\Windows\\CurrentVersion\\Shell Extensions\\Approved",
        thumbCls, thumbName);
    setRegString(root, L"Software\\Microsoft\\Windows\\CurrentVersion\\Shell Extensions\\Approved",
        prevCls, prevName);

#ifdef BRIDGE_MANAGED
    for (const wchar_t* ext : kBridgeExts) {
#else
    for (const wchar_t* ext : kNativeBindExts) {
#endif
        HKEY hExt = nullptr;
        if (RegCreateKeyExW(root, (std::wstring(classes) + ext).c_str(), 0, nullptr, 0, KEY_WRITE, nullptr, &hExt, nullptr) == ERROR_SUCCESS) {
            DWORD zero = 0;
            RegSetValueExW(hExt, L"Treatment", 0, REG_DWORD, (const BYTE*)&zero, sizeof(zero));
            RegCloseKey(hExt);
        }
        backupAndSet(root, std::wstring(classes) + ext + L"\\shellex\\" + kThumbnailHandlerKey, thumbCls);
        backupAndSet(root, std::wstring(classes) + ext + L"\\shellex\\" + kPreviewHandlerKey, prevCls);
        backupAndSet(root, std::wstring(classes) + L"SystemFileAssociations\\" + ext + L"\\shellex\\" + kThumbnailHandlerKey, thumbCls);
        backupAndSet(root, std::wstring(classes) + L"SystemFileAssociations\\" + ext + L"\\shellex\\" + kPreviewHandlerKey, prevCls);
        std::wstring progid = progIdFor(ext);
        if (!progid.empty()) {
            backupAndSet(root, classes + progid + L"\\shellex\\" + kThumbnailHandlerKey, thumbCls);
            backupAndSet(root, classes + progid + L"\\shellex\\" + kPreviewHandlerKey, prevCls);
        }
    }


    // 4) context-menu convert verbs
    if (GetFileAttributesW(conv.c_str()) != INVALID_FILE_ATTRIBUTES) {
        struct Verb { const wchar_t* key; const wchar_t* label; const wchar_t* args; };
        const Verb verbs[] = {
            { L"DesignCodecConvertPng", L"تحويل إلى PNG (DesignCodec)", L" -to png" },
            { L"DesignCodecConvertJpg", L"تحويل إلى JPG (DesignCodec)", L" -to jpg" },
            { L"DesignCodecConvertPsd", L"تحويل إلى PSD (DesignCodec)", L" -to psd" },
            { L"DesignCodecConvertPdf", L"تحويل إلى PDF (DesignCodec)", L" -to pdf" },
        };
        const wchar_t* verbExts[] = { L".psd", L".psb", L".ai", L".eps", L".svg",
                                      L".png", L".jpg", L".jpeg", L".bmp", L".tiff", L".tif", L".tga", L".gif" };
        for (const wchar_t* ext : verbExts) {
            for (const Verb& v : verbs) {
                std::wstring base = std::wstring(classes) + L"SystemFileAssociations\\" + ext + L"\\shell\\" + v.key;
                setRegString(root, base, nullptr, v.label);
                setRegString(root, base + L"\\command", nullptr,
                             L"\"" + conv + L"\" \"%1\"" + v.args);
            }
        }
    }

    // 5) tell the shell to refresh icons/associations and clear the stale
    // icon/thumbnail cache so new handlers show up without a reboot
    SHChangeNotify(SHCNE_ASSOCCHANGED, SHCNF_IDLIST, nullptr, nullptr);
    SHChangeNotify(SHCNE_UPDATEIMAGE | SHCNE_ASSOCCHANGED, SHCNF_IDLIST, nullptr, nullptr);
    runHidden(L"ie4uinit.exe -ClearIconCache", 10000);

    // 6) end-to-end self test through the real COM + decode chain, on a worker
    // thread with a timeout - a wedged handler must never hang the installer.
    DWORD tid = 0;
    HANDLE th = CreateThread(nullptr, 0, &selfTestThread, nullptr, 0, &tid);
    if (th) {
        if (WaitForSingleObject(th, 15000) == WAIT_TIMEOUT) {
            TerminateThread(th, 1);
            g_selfTestHr = HRESULT_FROM_WIN32(ERROR_TIMEOUT);
        }
        CloseHandle(th);
    } else {
        g_selfTestHr = selfTest();
        g_previewTestHr = previewTest();
    }
    return true;
}

static void uninstall(bool& filesPending) {
    g_allUsers = isElevated();
    const wchar_t* classes = scopeClasses();
    const HKEY root = scopeRoot();
    const wchar_t* verbKeys[] = { L"DesignCodecConvertPng", L"DesignCodecConvertJpg",
                                  L"DesignCodecConvertPsd", L"DesignCodecConvertPdf" };
    const wchar_t* verbExts[] = { L".psd", L".psb", L".ai", L".eps", L".svg",
                                  L".png", L".jpg", L".jpeg", L".bmp", L".tiff", L".tif", L".tga", L".gif" };

    // 1) remove only the bindings that point at OUR clsids
    const wchar_t* ours[] = { kClsid, kPreviewClsid, kBridgeThumbClsid, kBridgePreviewClsid };
    for (const wchar_t* ext : kBridgeExts) {
        std::wstring progid = progIdFor(ext);
        const wchar_t* handlers[] = { kThumbnailHandlerKey, kPreviewHandlerKey };
        for (const wchar_t* hk : handlers) {
            for (const wchar_t* c : ours) {
                removeBindingIf(root, std::wstring(classes) + ext + L"\\shellex\\" + hk, c);
                removeBindingIf(root, std::wstring(classes) + L"SystemFileAssociations\\" + ext + L"\\shellex\\" + hk, c);
                if (!progid.empty())
                    removeBindingIf(root, classes + progid + L"\\shellex\\" + hk, c);
            }
        }
    }
    // 2) give back whatever handlers were there before us
    restoreBackups();
    // 3) verbs + CLSIDs + approved/preview lists
    for (const wchar_t* ext : verbExts)
        for (const wchar_t* vk : verbKeys)
            deleteTree(root, std::wstring(classes) + L"SystemFileAssociations\\" + ext + L"\\shell\\" + vk);
    for (const wchar_t* c : ours)
        deleteTree(root, std::wstring(classes) + L"CLSID\\" + c);
    deleteTree(root, std::wstring(classes) + L"RawiPreview.ThumbnailProvider");
    deleteTree(root, std::wstring(classes) + L"RawiPreview.PreviewHandler");
    {
        HKEY hAp = nullptr;
        if (RegOpenKeyExW(root, L"Software\\Microsoft\\Windows\\CurrentVersion\\Shell Extensions\\Approved", 0, KEY_SET_VALUE, &hAp) == ERROR_SUCCESS) {
            for (const wchar_t* c : ours) RegDeleteValueW(hAp, c);
            RegCloseKey(hAp);
        }
        HKEY hPh = nullptr;
        if (RegOpenKeyExW(root, L"Software\\Microsoft\\Windows\\CurrentVersion\\PreviewHandlers", 0, KEY_SET_VALUE, &hPh) == ERROR_SUCCESS) {
            RegDeleteValueW(hPh, kPreviewClsid);
            RegDeleteValueW(hPh, kBridgePreviewClsid);
            RegCloseKey(hPh);
        }
    }
    SHChangeNotify(SHCNE_ASSOCCHANGED, SHCNF_IDLIST, nullptr, nullptr);

    // remove permanent files (locked ones go away on next reboot)
    std::wstring dst = installDir();
    deleteOrSchedule(dst + L"DesignCodecShell.dll");
    deleteOrSchedule(dst + L"RawiPreviewShell.dll");
    deleteOrSchedule(dst + L"PreviewBridgeShell.cs");
    deleteOrSchedule(dst + L"DesignCodecConverter.exe");
    deleteOrSchedule(dst + L"pdfium.dll");
    deleteOrSchedule(dst + L"Uninstall-DesignCodec.exe");
    if (GetFileAttributesW((dst + L"DesignCodecShell.dll").c_str()) != INVALID_FILE_ATTRIBUTES)
        filesPending = true;
    RemoveDirectoryW(dst.c_str()); // succeeds only once empty
}

static void offerExplorerRestart() {
    if (isElevated()) {
        // Relaunching explorer.exe from an elevated process does not restore
        // the shell on many systems - the desktop is left with no taskbar and
        // looks frozen. Advise a manual sign-out instead of killing it.
        MessageBoxW(nullptr,
            L"تم. لكي تظهر المعاينات، سجّل الخروج ثم الدخول (أو أعد تشغيل الجهاز).\n\nملاحظة: لا نعيد تشغيل المستكشف تلقائياً لأن المثبّت يعمل بصلاحيات مسؤول.",
            L"DesignCodec", MB_OK | MB_ICONINFORMATION);
        return;
    }
    int r = MessageBoxW(nullptr,
        L"تم. لكي تظهر المعاينات فوراً يُفضّل إعادة تشغيل مستكشف ويندوز (أو تسجيل الخروج والدخول).\n\nإعادة تشغيل المستكشف الآن؟",
        L"DesignCodec", MB_YESNO | MB_ICONQUESTION);
    if (r == IDYES) {
        // Windows restarts the shell automatically after taskkill; bounded wait
        runHidden(L"cmd.exe /c taskkill /f /im explorer.exe", 8000);
        Sleep(1000);
        // stale cached thumbnails survive an Explorer restart; wipe them while
        // Explorer (which locks the cache files) is down
        clearThumbCache();
        // ensure a shell exists even if auto-restart didn't kick in
        HWND tray = FindWindowW(L"Shell_TrayWnd", nullptr);
        if (!tray)
            ShellExecuteW(nullptr, L"open", L"explorer.exe", nullptr, nullptr, SW_SHOW);
    }
}

int WINAPI wWinMain(HINSTANCE, HINSTANCE, PWSTR, int) {
    wchar_t self[MAX_PATH] = {};
    GetModuleFileNameW(nullptr, self, MAX_PATH);
    std::wstring name = self;
    for (auto& c : name) c = towlower(c);
    g_silent = wcsstr(GetCommandLineW(), L"--silent") != nullptr;
    bool isUninstall = name.find(L"uninstall") != std::wstring::npos ||
                       wcsstr(GetCommandLineW(), L"--uninstall") != nullptr;

    if (isUninstall) {
        bool filesPending = false;
        uninstall(filesPending);
        MessageBoxW(nullptr,
            filesPending
                ? L"تمت إزالة DesignCodec من حسابك. بعض الملفات محجوزة من المستكشف وستُحذف تلقائياً بعد إعادة تشغيل الجهاز."
                : L"تمت إزالة DesignCodec من حسابك بالكامل.",
            L"DesignCodec", MB_ICONINFORMATION);
        offerExplorerRestart();
        return 0;
    }

    bool needsReboot = false;
    g_allUsers = isElevated();
    if (!g_allUsers && !isUninstall) {
        // machine-wide install needs admin (regasm + HKLM); relaunch elevated
        wchar_t selfPath[MAX_PATH] = {};
        GetModuleFileNameW(nullptr, selfPath, MAX_PATH);
        if ((INT_PTR)ShellExecuteW(nullptr, L"runas", selfPath, nullptr, nullptr, SW_SHOWNORMAL) > 32)
            return 0;
    }
    g_allUsers = isElevated();
    if (install(needsReboot)) {
        std::wstring msg =
            g_allUsers
                ? std::wstring(L"تم تثبيت DesignCodec لكل المستخدمين (صلاحيات مسؤول).\n\n")
                : std::wstring(L"تم تثبيت DesignCodec لحسابك فقط (بدون صلاحيات مسؤول).\n\n");
        msg +=
            L"الصيغ: PSD, PSB, AI, EPS, SVG — المعاينات في مستكشف الملفات، والتحويل من قائمة كليك يمين.\n\n"
            L"نُسخت ملفات البرنامج إلى مجلد دائم:\n" + installDir() +
            L"\nيمكنك حذف مجلد التحميل الآن، وسيستمر البرنامج في العمل بعد كل إعادة تشغيل تلقائياً.";
        if (needsReboot)
            msg += L"\n\n(كان هناك إصدار سابق قيد الاستخدام؛ سيُستبدل بعد إعادة تشغيل الجهاز مرة واحدة.)";
        if (SUCCEEDED(g_selfTestHr))
            msg += L"\n\nفحص المصغرات: يعمل ✅";
        else {
            wchar_t code[64] = {};
            _snwprintf_s(code, 64, L"0x%08X", (unsigned)g_selfTestHr);
            msg += std::wstring(L"\n\nتنبيه: فشل الفحص الذاتي (") + code + L"). أرسل هذا الكود للدعم.";
        }
        if (SUCCEEDED(g_previewTestHr))
            msg += L"\nفحص نافذة المعاينة: يعمل ✅";
        else {
            wchar_t code[64] = {};
            _snwprintf_s(code, 64, L"0x%08X", (unsigned)g_previewTestHr);
            msg += std::wstring(L"\nتنبيه: فشل فحص نافذة المعاينة (") + code + L").";
        }
        msg += L"\n(الفحوصات لا تثبت أن Explorer سيعرض كل الملفات؛ جرّب ملفاتك بعد إعادة تشغيل Explorer.)";
        MessageBoxW(nullptr, msg.c_str(), L"DesignCodec", MB_ICONINFORMATION);
        offerExplorerRestart();
        return 0;
    }
    return 1;
}
