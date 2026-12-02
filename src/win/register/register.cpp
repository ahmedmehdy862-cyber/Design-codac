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

// {7C4A9E21-6B3D-4F58-9A2E-1D8C5B0F3E47} - must match shell.cpp
static const wchar_t* kClsid = L"{7C4A9E21-6B3D-4F58-9A2E-1D8C5B0F3E47}";
static const wchar_t* kPreviewClsid = L"{7C4A9E22-6B3D-4F58-9A2E-1D8C5B0F3E47}";
static const wchar_t* kThumbnailHandlerKey = L"{E357FCCD-A995-4576-B01F-234630154E96}";
static const wchar_t* kPreviewHandlerKey = L"{8895B1C6-B41F-4C1C-A562-0D564250836F}";
static const wchar_t* kPrevHostAppId = L"{6D2B5079-2F0B-48DD-AB7F-97CEC514D30B}";
static const wchar_t* kExts[] = { L".psd", L".psb", L".ai", L".eps", L".svg" };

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
    DWORD n = GetEnvironmentVariableW(L"LOCALAPPDATA", base, MAX_PATH);
    if (n == 0 || n >= MAX_PATH) wcscpy_s(base, L"C:\\DesignCodec");
    return std::wstring(base) + L"\\DesignCodec\\";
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
    hr = CLSIDFromString(kClsid, &clsid);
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
static DWORD WINAPI selfTestThread(LPVOID) {
    g_selfTestHr = selfTest();
    return 0;
}

static bool install(bool& needsReboot) {
    std::wstring src = moduleDir();
    std::wstring dst = installDir();
    std::wstring srcDll = src + L"DesignCodecShell.dll";
    if (GetFileAttributesW(srcDll.c_str()) == INVALID_FILE_ATTRIBUTES) {
        MessageBoxW(nullptr, L"ملف DesignCodecShell.dll غير موجود بجانب المثبّت.", L"DesignCodec", MB_ICONERROR);
        return false;
    }

    // 1) permanent home (same folder is fine when already running from there)
    CreateDirectoryW(dst.c_str(), nullptr);
    if (_wcsicmp(src.c_str(), dst.c_str()) != 0) {
        wchar_t self[MAX_PATH] = {};
        GetModuleFileNameW(nullptr, self, MAX_PATH);
        copyToInstall(srcDll, dst + L"DesignCodecShell.dll", needsReboot);
        copyToInstall(src + L"DesignCodecConverter.exe", dst + L"DesignCodecConverter.exe", needsReboot);
        copyToInstall(src + L"pdfium.dll", dst + L"pdfium.dll", needsReboot); // optional (AI support)
        copyToInstall(self, dst + L"Uninstall-DesignCodec.exe", needsReboot); // same binary, name triggers uninstall
    }

    std::wstring dll = dst + L"DesignCodecShell.dll";
    std::wstring conv = dst + L"DesignCodecConverter.exe";
    const wchar_t* classes = L"Software\\Classes\\";

    // 2) CLSID registration (per-user) pointing at the permanent copy.
    //    Thumbnail provider + preview-pane handler, both in the same DLL.
    setRegString(HKEY_CURRENT_USER, std::wstring(classes) + L"CLSID\\" + kClsid, nullptr, L"DesignCodec Thumbnail Provider");
    setRegString(HKEY_CURRENT_USER, std::wstring(classes) + L"CLSID\\" + kClsid + L"\\InprocServer32", nullptr, dll);
    setRegString(HKEY_CURRENT_USER, std::wstring(classes) + L"CLSID\\" + kClsid + L"\\InprocServer32", L"ThreadingModel", L"Apartment");
    setRegString(HKEY_CURRENT_USER, std::wstring(classes) + L"CLSID\\" + kPreviewClsid, nullptr, L"DesignCodec Preview Handler");
    setRegString(HKEY_CURRENT_USER, std::wstring(classes) + L"CLSID\\" + kPreviewClsid, L"DisplayName", L"DesignCodec Preview Handler");
    setRegString(HKEY_CURRENT_USER, std::wstring(classes) + L"CLSID\\" + kPreviewClsid, L"AppID", kPrevHostAppId);
    setRegString(HKEY_CURRENT_USER, std::wstring(classes) + L"CLSID\\" + kPreviewClsid + L"\\InprocServer32", nullptr, dll);
    setRegString(HKEY_CURRENT_USER, std::wstring(classes) + L"CLSID\\" + kPreviewClsid + L"\\InprocServer32", L"ThreadingModel", L"Apartment");
    // list it as a known preview handler (per-user view)
    setRegString(HKEY_CURRENT_USER,
        L"Software\\Microsoft\\Windows\\CurrentVersion\\PreviewHandlers",
        kPreviewClsid, L"DesignCodec Preview Handler");

    // 3) thumbnail handler per extension — register BOTH under the extension
    // key and under SystemFileAssociations. The extension key alone is ignored
    // by Explorer whenever the extension already has a ProgID (e.g. when
    // Photoshop is installed), while SystemFileAssociations is always merged.
    for (const wchar_t* ext : kExts) {
        setRegString(HKEY_CURRENT_USER,
            std::wstring(classes) + ext + L"\\shellex\\" + kThumbnailHandlerKey, nullptr, kClsid);
        setRegString(HKEY_CURRENT_USER,
            std::wstring(classes) + L"SystemFileAssociations\\" + ext + L"\\shellex\\" + kThumbnailHandlerKey, nullptr, kClsid);
        setRegString(HKEY_CURRENT_USER,
            std::wstring(classes) + ext + L"\\shellex\\" + kPreviewHandlerKey, nullptr, kPreviewClsid);
        setRegString(HKEY_CURRENT_USER,
            std::wstring(classes) + L"SystemFileAssociations\\" + ext + L"\\shellex\\" + kPreviewHandlerKey, nullptr, kPreviewClsid);
        std::wstring progid = progIdFor(ext);
        if (!progid.empty()) {
            setRegString(HKEY_CURRENT_USER,
                classes + progid + L"\\shellex\\" + kThumbnailHandlerKey, nullptr, kClsid);
            setRegString(HKEY_CURRENT_USER,
                classes + progid + L"\\shellex\\" + kPreviewHandlerKey, nullptr, kPreviewClsid);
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
                setRegString(HKEY_CURRENT_USER, base, nullptr, v.label);
                setRegString(HKEY_CURRENT_USER, base + L"\\command", nullptr,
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
    }
    return true;
}

static void uninstall(bool& filesPending) {
    const wchar_t* classes = L"Software\\Classes\\";
    const wchar_t* verbKeys[] = { L"DesignCodecConvertPng", L"DesignCodecConvertJpg",
                                  L"DesignCodecConvertPsd", L"DesignCodecConvertPdf" };
    const wchar_t* verbExts[] = { L".psd", L".psb", L".ai", L".eps", L".svg",
                                  L".png", L".jpg", L".jpeg", L".bmp", L".tiff", L".tif", L".tga", L".gif" };
    for (const wchar_t* ext : kExts) {
        deleteTree(HKEY_CURRENT_USER, std::wstring(classes) + ext + L"\\shellex\\" + kThumbnailHandlerKey);
        deleteTree(HKEY_CURRENT_USER, std::wstring(classes) + ext + L"\\shellex\\" + kPreviewHandlerKey);
        deleteTree(HKEY_CURRENT_USER, std::wstring(classes) + L"SystemFileAssociations\\" + ext + L"\\shellex\\" + kThumbnailHandlerKey);
        deleteTree(HKEY_CURRENT_USER, std::wstring(classes) + L"SystemFileAssociations\\" + ext + L"\\shellex\\" + kPreviewHandlerKey);
        std::wstring progid = progIdFor(ext);
        if (!progid.empty()) {
            deleteTree(HKEY_CURRENT_USER, classes + progid + L"\\shellex\\" + kThumbnailHandlerKey);
            deleteTree(HKEY_CURRENT_USER, classes + progid + L"\\shellex\\" + kPreviewHandlerKey);
        }
    }
    deleteTree(HKEY_CURRENT_USER, std::wstring(classes) + L"CLSID\\" + kPreviewClsid);
    HKEY hPh = nullptr;
    if (RegOpenKeyExW(HKEY_CURRENT_USER, L"Software\\Microsoft\\Windows\\CurrentVersion\\PreviewHandlers", 0, KEY_SET_VALUE, &hPh) == ERROR_SUCCESS) {
        RegDeleteValueW(hPh, kPreviewClsid);
        RegCloseKey(hPh);
    }
    for (const wchar_t* ext : verbExts)
        for (const wchar_t* vk : verbKeys)
            deleteTree(HKEY_CURRENT_USER, std::wstring(classes) + L"SystemFileAssociations\\" + ext + L"\\shell\\" + vk);
    deleteTree(HKEY_CURRENT_USER, std::wstring(classes) + L"CLSID\\" + kClsid);
    SHChangeNotify(SHCNE_ASSOCCHANGED, SHCNF_IDLIST, nullptr, nullptr);

    // remove permanent files (locked ones go away on next reboot)
    std::wstring dst = installDir();
    deleteOrSchedule(dst + L"DesignCodecShell.dll");
    deleteOrSchedule(dst + L"DesignCodecConverter.exe");
    deleteOrSchedule(dst + L"pdfium.dll");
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
    if (install(needsReboot)) {
        std::wstring msg =
            L"تم تثبيت DesignCodec لحسابك فقط (بدون صلاحيات مسؤول).\n\n"
            L"الصيغ: PSD, PSB, AI, EPS, SVG — المعاينات في مستكشف الملفات، والتحويل من قائمة كليك يمين.\n\n"
            L"نُسخت ملفات البرنامج إلى مجلد دائم:\n" + installDir() +
            L"\nيمكنك حذف مجلد التحميل الآن، وسيستمر البرنامج في العمل بعد كل إعادة تشغيل تلقائياً.";
        if (needsReboot)
            msg += L"\n\n(كان هناك إصدار سابق قيد الاستخدام؛ سيُستبدل بعد إعادة تشغيل الجهاز مرة واحدة.)";
        if (SUCCEEDED(g_selfTestHr))
            msg += L"\n\nالفحص الذاتي: يعمل ✅";
        else {
            wchar_t code[64] = {};
            _snwprintf_s(code, 64, L"0x%08X", (unsigned)g_selfTestHr);
            msg += std::wstring(L"\n\nتنبيه: فشل الفحص الذاتي (") + code + L"). أرسل هذا الكود للدعم.";
        }
        MessageBoxW(nullptr, msg.c_str(), L"DesignCodec", MB_ICONINFORMATION);
        offerExplorerRestart();
        return 0;
    }
    return 1;
}
