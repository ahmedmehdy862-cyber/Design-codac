using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace RawiPreview.Shell
{
    public enum WTS_ALPHATYPE
    {
        WTSAT_UNKNOWN = 0,
        WTSAT_RGB = 1,
        WTSAT_ARGB = 2
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int left;
        public int top;
        public int right;
        public int bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int x;
        public int y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public POINT pt;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    public struct LOGFONT
    {
        public int lfHeight;
        public int lfWidth;
        public int lfEscapement;
        public int lfOrientation;
        public int lfWeight;
        public byte lfItalic;
        public byte lfUnderline;
        public byte lfStrikeOut;
        public byte lfCharSet;
        public byte lfOutPrecision;
        public byte lfClipPrecision;
        public byte lfQuality;
        public byte lfPitchAndFamily;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string lfFaceName;
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("b824b49d-22ac-4161-ac8a-9916e8fa3f7f")]
    public interface IInitializeWithStream
    {
        [PreserveSig]
        int Initialize(IStream pstream, uint grfMode);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("e357fccd-a995-4576-b01f-234630154e96")]
    public interface IThumbnailProvider
    {
        [PreserveSig]
        int GetThumbnail(uint cx, out IntPtr phbmp, out WTS_ALPHATYPE pdwAlpha);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("8895b1c6-b41f-4c1c-a562-0d564250836f")]
    public interface IPreviewHandler
    {
        [PreserveSig]
        int SetWindow(IntPtr hwnd, ref RECT prc);
        [PreserveSig]
        int SetRect(ref RECT prc);
        [PreserveSig]
        int DoPreview();
        [PreserveSig]
        int Unload();
        [PreserveSig]
        int SetFocus();
        [PreserveSig]
        int QueryFocus(out IntPtr phwnd);
        [PreserveSig]
        int TranslateAccelerator(ref MSG pmsg);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("196bf9a5-b346-4ef0-aa1e-5dcdb76768b1")]
    public interface IPreviewHandlerVisuals
    {
        [PreserveSig]
        int SetBackgroundColor(uint color);
        [PreserveSig]
        int SetFont(ref LOGFONT plf);
        [PreserveSig]
        int SetTextColor(uint color);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("00000114-0000-0000-C000-000000000046")]
    public interface IOleWindow
    {
        [PreserveSig]
        int GetWindow(out IntPtr phwnd);
        [PreserveSig]
        int ContextSensitiveHelp([MarshalAs(UnmanagedType.Bool)] bool fEnterMode);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("fc4801a3-2ba9-11cf-a229-00aa003d7352")]
    public interface IObjectWithSite
    {
        [PreserveSig]
        int SetSite([MarshalAs(UnmanagedType.IUnknown)] object pUnkSite);
        [PreserveSig]
        int GetSite(ref Guid riid, out IntPtr ppvSite);
    }

    internal static class NativeMethods
    {
        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr SetParent(IntPtr hWndChild, IntPtr hWndNewParent);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool MoveWindow(IntPtr hWnd, int X, int Y, int nWidth, int nHeight, [MarshalAs(UnmanagedType.Bool)] bool bRepaint);

        [DllImport("gdi32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DeleteObject(IntPtr hObject);

        [StructLayout(LayoutKind.Sequential)]
        public struct BITMAPINFOHEADER
        {
            public int biSize;
            public int biWidth;
            public int biHeight;
            public short biPlanes;
            public short biBitCount;
            public int biCompression;
            public int biSizeImage;
            public int biXPelsPerMeter;
            public int biYPelsPerMeter;
            public int biClrUsed;
            public int biClrImportant;
        }

        [DllImport("gdi32.dll")]
        public static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFOHEADER pbmi, uint iUsage, out IntPtr ppvBits, IntPtr hSection, uint dwOffset);

        [DllImport("kernel32.dll", EntryPoint = "RtlMoveMemory")]
        public static extern void CopyMemory(IntPtr dest, IntPtr src, UIntPtr length);

        /// <summary>
        /// Bitmap.GetHbitmap(Color.Transparent) fills fully transparent pixels with
        /// WHITE (Color.Transparent is ARGB(0,255,255,255) and GetHbitmap only uses
        /// the RGB bytes), which destroys PNG/SVG alpha. Build a top-down 32bpp DIB
        /// section instead so the alpha channel survives into the shell.
        /// </summary>
        public static IntPtr CreateAlphaHbitmap(Bitmap bmp)
        {
            int w = bmp.Width;
            int h = bmp.Height;
            BitmapData data = bmp.LockBits(
                new Rectangle(0, 0, w, h),
                ImageLockMode.ReadOnly,
                PixelFormat.Format32bppArgb);
            try
            {
                BITMAPINFOHEADER bi = new BITMAPINFOHEADER();
                bi.biSize = Marshal.SizeOf(typeof(BITMAPINFOHEADER));
                bi.biWidth = w;
                bi.biHeight = -h; // top-down DIB
                bi.biPlanes = 1;
                bi.biBitCount = 32;
                bi.biCompression = 0; // BI_RGB

                IntPtr bits;
                IntPtr dib = CreateDIBSection(IntPtr.Zero, ref bi, 0, out bits, IntPtr.Zero, 0);
                if (dib == IntPtr.Zero || bits == IntPtr.Zero)
                {
                    return IntPtr.Zero;
                }

                int rowBytes = w * 4;
                for (int y = 0; y < h; y++)
                {
                    CopyMemory(
                        IntPtr.Add(bits, y * rowBytes),
                        IntPtr.Add(data.Scan0, y * data.Stride),
                        (UIntPtr)rowBytes);
                }
                return dib;
            }
            finally
            {
                bmp.UnlockBits(data);
            }
        }
    }

    internal static class NativeBridge
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr LoadLibraryExW(string path, IntPtr h, uint flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi)]
        private static extern IntPtr GetProcAddress(IntPtr h, string name);
        [DllImport("gdi32.dll")]
        private static extern int GetDIBits(IntPtr hdc, IntPtr hbm, uint start, uint lines, byte[] bits, ref BMIH bmi, uint usage);
        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr h);
        [DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
        [DllImport("gdi32.dll")]
        private static extern int GetObjectW(IntPtr h, int cb, byte[] buf);

        [StructLayout(LayoutKind.Sequential)]
        private struct BMIH
        {
            public uint biSize; public int biWidth; public int biHeight; public ushort biPlanes; public ushort biBitCount;
            public uint biCompression, biSizeImage; public int biXPelsPerMeter, biYPelsPerMeter; public uint biClrUsed, biClrImportant;
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int DecodeFn(byte[] data, int len, int maxDim, out int hasAlpha, out IntPtr hbmp);

        private static DecodeFn _fn;
        private static bool _tried;

        public static bool LooksNative(byte[] d)
        {
            if (d[0] == 0x38 && d[1] == 0x42 && d[2] == 0x50 && d[3] == 0x53) return true;      // PSD/PSB
            if (d[0] == 0xC5 && d[1] == 0xD0 && d[2] == 0xD3 && d[3] == 0xC6) return true;      // DOS EPS
            int n = Math.Min(d.Length, 4096);
            string t = Encoding.GetEncoding("ISO-8859-1").GetString(d, 0, n);
            return t.IndexOf("%PDF-", StringComparison.Ordinal) >= 0 ||
                   t.IndexOf("%!PS-Adobe", StringComparison.Ordinal) >= 0 ||
                   t.IndexOf("<svg", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static DecodeFn Load()
        {
            if (_tried) return _fn;
            _tried = true;
            try
            {
                string dir = Path.GetDirectoryName(new Uri(System.Reflection.Assembly.GetExecutingAssembly().CodeBase).LocalPath);
                IntPtr mod = LoadLibraryExW(Path.Combine(dir, "DesignCodecShell.dll"), IntPtr.Zero, 0x8); // altered search path: finds pdfium.dll beside it
                if (mod == IntPtr.Zero) return null;
                IntPtr p = GetProcAddress(mod, "DcDecodeFromBytes");
                if (p == IntPtr.Zero) return null;
                _fn = (DecodeFn)Marshal.GetDelegateForFunctionPointer(p, typeof(DecodeFn));
            }
            catch { _fn = null; }
            return _fn;
        }

        public static Bitmap TryDecode(byte[] data, int maxDim, out bool alpha)
        {
            alpha = false;
            DecodeFn fn = Load();
            if (fn == null) return null;
            int a; IntPtr hb;
            if (fn(data, data.Length, maxDim, out a, out hb) == 0 || hb == IntPtr.Zero) return null;
            try
            {
                byte[] bm = new byte[32];
                if (GetObjectW(hb, Marshal.SizeOf(typeof(IntPtr)) == 8 ? 32 : 24, bm) == 0) return null;
                int w = BitConverter.ToInt32(bm, 4), h = BitConverter.ToInt32(bm, 8);
                if (w <= 0 || h <= 0 || w > 16384 || h > 16384) return null;
                BMIH bi = new BMIH();
                bi.biSize = (uint)Marshal.SizeOf(typeof(BMIH)); bi.biWidth = w; bi.biHeight = -h; bi.biPlanes = 1; bi.biBitCount = 32;
                byte[] px = new byte[w * h * 4];
                IntPtr dc = GetDC(IntPtr.Zero);
                int got;
                try { got = GetDIBits(dc, hb, 0, (uint)h, px, ref bi, 0); }
                finally { ReleaseDC(IntPtr.Zero, dc); }
                if (got == 0) return null;
                if (a != 0)
                {
                    for (int i = 0; i < px.Length; i += 4)
                    {
                        int al = px[i + 3];
                        if (al > 0 && al < 255)
                        {
                            px[i] = (byte)Math.Min(255, px[i] * 255 / al);
                            px[i + 1] = (byte)Math.Min(255, px[i + 1] * 255 / al);
                            px[i + 2] = (byte)Math.Min(255, px[i + 2] * 255 / al);
                        }
                    }
                }
                else
                {
                    for (int i = 3; i < px.Length; i += 4) px[i] = 255;
                }
                Bitmap bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
                BitmapData bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                try { Marshal.Copy(px, 0, bd.Scan0, px.Length); }
                finally { bmp.UnlockBits(bd); }
                alpha = a != 0;
                return bmp;
            }
            finally { DeleteObject(hb); }
        }
    }

    internal sealed class DecodedDesignInfo : IDisposable
    {
        public string FormatBadge;
        public string DimensionsText;
        public string ColorModeText;
        public string DetailsText;
        public long StreamLength;
        public Bitmap PreviewBitmap;
        public bool HasAlpha;

        public void Dispose()
        {
            if (PreviewBitmap != null)
            {
                PreviewBitmap.Dispose();
                PreviewBitmap = null;
            }
        }
    }

    internal static class DesignStreamDecoder
    {
        private const int MaxStreamReadBytes = 64 * 1024 * 1024; // 64 MB absolute safety cap
        private const int HeaderProbeBytes = 2 * 1024 * 1024;    // 2 MB probe for XMP/PDF markers
        private const int HeadProbeBytes = 4 * 1024 * 1024;      // default head sniff window
        private const int PsdReadCap = 64 * 1024 * 1024;          // PSD header + resource blocks only
        private const int VectorReadCap = 64 * 1024 * 1024;      // XMP + embedded preview scan

        public static byte[] ReadStreamSafely(IStream comStream, out long totalLength)
        {
            totalLength = 0;
            if (comStream == null)
            {
                return new byte[0];
            }

            try
            {
                System.Runtime.InteropServices.ComTypes.STATSTG stat;
                comStream.Stat(out stat, 1); // STATFLAG_NONAME = 1
                totalLength = stat.cbSize;
            }
            catch
            {
                totalLength = 0;
            }

            try
            {
                comStream.Seek(0, 0, IntPtr.Zero); // STREAM_SEEK_SET = 0
            }
            catch
            {
                // Ignore if stream does not support seek
            }

            long statLength = totalLength;

            byte[] buffer = new byte[65536];
            using (MemoryStream ms = new MemoryStream())
            {
                IntPtr bytesReadPtr = Marshal.AllocCoTaskMem(4);
                try
                {
                    // Phase 1: read only the head of the file and sniff the format.
                    long headLimit = HeadProbeBytes;
                    if (statLength > 0 && statLength < headLimit)
                    {
                        headLimit = statLength;
                    }
                    ReadStreamRange(comStream, ms, buffer, bytesReadPtr, headLimit);

                    // Phase 2: pull the rest of the file ONLY when the detected
                    // format actually needs it (GDI+ decodes, gzip inflate, ...).
                    long limit = RequiredReadBytes(ms.GetBuffer(), (int)ms.Length);
                    if (statLength > 0 && statLength < limit)
                    {
                        limit = statLength;
                    }
                    if (limit > MaxStreamReadBytes)
                    {
                        limit = MaxStreamReadBytes;
                    }
                    if (limit > ms.Length)
                    {
                        ReadStreamRange(comStream, ms, buffer, bytesReadPtr, limit);
                    }
                }
                finally
                {
                    Marshal.FreeCoTaskMem(bytesReadPtr);
                }

                if (statLength == 0)
                {
                    totalLength = ms.Length;
                }
                return ms.ToArray();
            }
        }

        private static void ReadStreamRange(IStream comStream, MemoryStream ms, byte[] buffer, IntPtr bytesReadPtr, long limit)
        {
            while (ms.Length < limit)
            {
                int toRead = (int)Math.Min(buffer.Length, limit - ms.Length);
                if (toRead <= 0) break;
                comStream.Read(buffer, toRead, bytesReadPtr);
                int read = Marshal.ReadInt32(bytesReadPtr);
                if (read <= 0) break;
                ms.Write(buffer, 0, read);
            }
        }

        /// <summary>
        /// How many bytes the decoder actually needs for the sniffed format. Card-only
        /// formats (zip packages, xcf, cad, iso-bmff, unknown) never read past the head
        /// probe; only formats GDI+ must decode end to end consume the full stream.
        /// </summary>
        private static long RequiredReadBytes(byte[] head, int len)
        {
            if (len >= 4 && head[0] == 0x38 && head[1] == 0x42 && head[2] == 0x50 && head[3] == 0x53)
            {
                return PsdReadCap; // Photoshop: header + resource blocks live at the head
            }

            if (len >= 2 && head[0] == 0x1F && head[1] == 0x8B)
            {
                return MaxStreamReadBytes; // gzip: needs the whole stream to inflate
            }

            if (IsFullStreamRaster(head, len))
            {
                return MaxStreamReadBytes; // GDI+ decodes these from the complete stream
            }

            if (len >= 2 && head[0] == 0x06 && head[1] == 0x06)
            {
                return VectorReadCap; // InDesign: XMP probe + embedded preview scan
            }

            int textProbe = Math.Min(len, 16384);
            string text = Encoding.GetEncoding("ISO-8859-1").GetString(head, 0, textProbe);
            if (text.IndexOf("%PDF-", StringComparison.Ordinal) >= 0 ||
                text.IndexOf("%!PS-Adobe", StringComparison.Ordinal) >= 0 ||
                text.IndexOf("<svg", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return VectorReadCap; // vector documents: XMP + embedded preview scan
            }

            return HeadProbeBytes; // everything else is decided from the head alone
        }

        private static bool IsFullStreamRaster(byte[] head, int len)
        {
            if (len >= 8 && head[0] == 0x89 && head[1] == 0x50 && head[2] == 0x4E && head[3] == 0x47) return true; // PNG
            if (len >= 3 && head[0] == 0xFF && head[1] == 0xD8 && head[2] == 0xFF) return true;                    // JPEG
            if (len >= 6 && head[0] == (byte)'G' && head[1] == (byte)'I' && head[2] == (byte)'F' && head[3] == (byte)'8') return true; // GIF
            if (len >= 2 && head[0] == 0x42 && head[1] == 0x4D) return true;                                        // BMP
            if (len >= 4 &&
                ((head[0] == 0x49 && head[1] == 0x49 && head[2] == 0x2A && head[3] == 0x00) ||
                 (head[0] == 0x4D && head[1] == 0x4D && head[2] == 0x00 && head[3] == 0x2A))) return true;         // TIFF
            if (len >= 4 && head[0] == 0x00 && head[1] == 0x00 && head[2] == 0x01 && head[3] == 0x00) return true;  // ICO
            if (len >= 4 && head[0] == 0xD7 && head[1] == 0xCD && head[2] == 0xC6 && head[3] == 0x9A) return true;  // WMF placeable
            if (len >= 4 && head[0] == 0x01 && head[1] == 0x00 && (head[2] == 0x09 || head[2] == 0x00) && head[3] == 0x00) return true; // WMF / EMF
            if (len >= 16 && head[0] == 0x52 && head[1] == 0x49 && head[2] == 0x46 && head[3] == 0x46 &&
                head[8] == 0x57 && head[9] == 0x45 && head[10] == 0x42 && head[11] == 0x50) return true;            // WEBP
            return false;
        }

        [ThreadStatic] private static bool _cardRendered;

        /// <summary>
        /// Real-content policy: for PSD/AI/EPS/SVG try the native decoders (full composite,
        /// vector render) when available, and never hand Explorer a generated "card"
        /// (format name + size) as if it were the file's content: no thumbnail is returned instead.
        /// </summary>
        public static DecodedDesignInfo Decode(byte[] data, long totalLength, int targetWidth, int targetHeight)
        {
            _cardRendered = false;
            DecodedDesignInfo info = DecodeManaged(data, totalLength, targetWidth, targetHeight);
            try
            {
                if (data != null && data.Length >= 8 && NativeBridge.LooksNative(data))
                {
                    bool complete = data.Length >= totalLength;
                    bool psd = data[0] == 0x38 && data[1] == 0x42 && data[2] == 0x50 && data[3] == 0x53;
                    if (complete || psd)
                    {
                        bool alpha;
                        Bitmap nb = NativeBridge.TryDecode(data, Math.Max(targetWidth, targetHeight), out alpha);
                        if (nb != null)
                        {
                            if (info.PreviewBitmap != null) info.PreviewBitmap.Dispose();
                            info.PreviewBitmap = nb;
                            info.HasAlpha = alpha;
                            _cardRendered = false;
                        }
                    }
                }
            }
            catch { }
            if (_cardRendered && info.PreviewBitmap != null)
            {
                info.PreviewBitmap.Dispose();
                info.PreviewBitmap = null; // honest "no thumbnail" instead of a format-name card
            }
            return info;
        }

        private static DecodedDesignInfo DecodeManaged(byte[] data, long totalLength, int targetWidth, int targetHeight)
        {
            DecodedDesignInfo info = new DecodedDesignInfo();
            info.StreamLength = totalLength;
            info.FormatBadge = "DESIGN";
            info.DimensionsText = "Unknown";
            info.ColorModeText = "RGB";
            info.DetailsText = string.Format(CultureInfo.InvariantCulture, "{0:N1} KB", totalLength / 1024.0);

            if (data == null || data.Length < 8)
            {
                info.FormatBadge = "EMPTY";
                info.DetailsText = "Empty or unreadable stream";
                info.PreviewBitmap = RenderFallbackCard(targetWidth, targetHeight, info.FormatBadge, info.DimensionsText, Color.FromArgb(30, 41, 59), Color.FromArgb(148, 163, 184));
                return info;
            }

            // 1. Adobe Photoshop (.psd / .psb) - signature "8BPS"
            if (data.Length >= 4 && data[0] == 0x38 && data[1] == 0x42 && data[2] == 0x50 && data[3] == 0x53)
            {
                if (data.Length >= 26)
                {
                    return DecodePsd(data, totalLength, targetWidth, targetHeight);
                }
                return RenderDesignCard(totalLength, "PSD", "Truncated", "Photoshop Document",
                    Color.FromArgb(15, 23, 42), Color.FromArgb(59, 130, 246), targetWidth, targetHeight);
            }

            // 2. PNG signature (also detects APNG via an acTL chunk before the first IDAT)
            if (data.Length >= 4 && data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47)
            {
                if (data.Length >= 24)
                {
                    int apngFrames = TryGetApngFrameCount(data);
                    if (apngFrames > 0)
                    {
                        DecodedDesignInfo anim = DecodeStandardRaster(data, totalLength, "APNG", true, targetWidth, targetHeight);
                        anim.DetailsText = string.Format(CultureInfo.InvariantCulture, "APNG | {0} frames", apngFrames);
                        anim.HasAlpha = true;
                        return anim;
                    }
                    return DecodeStandardRaster(data, totalLength, "PNG", true, targetWidth, targetHeight);
                }
                return RenderDesignCard(totalLength, "PNG", "Corrupt", "PNG Image",
                    Color.FromArgb(30, 41, 59), Color.FromArgb(56, 189, 248), targetWidth, targetHeight);
            }

            // 3. JPEG signature
            if (data.Length >= 4 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF)
            {
                return DecodeStandardRaster(data, totalLength, "JPG", false, targetWidth, targetHeight);
            }

            // 4. WEBP signature (RIFF....WEBP)
            if (data.Length >= 16 &&
                data[0] == 0x52 && data[1] == 0x49 && data[2] == 0x46 && data[3] == 0x46 &&
                data[8] == 0x57 && data[9] == 0x45 && data[10] == 0x42 && data[11] == 0x50)
            {
                return DecodeWebp(data, totalLength, targetWidth, targetHeight);
            }

            // 4b. Other RIFF payloads: AVI video and WAVE audio
            if (data.Length >= 16 &&
                data[0] == 0x52 && data[1] == 0x49 && data[2] == 0x46 && data[3] == 0x46 &&
                data[8] == (byte)'A' && data[9] == (byte)'V' && data[10] == (byte)'I' && data[11] == (byte)' ')
            {
                return DecodeAvi(data, totalLength, targetWidth, targetHeight);
            }
            if (data.Length >= 16 &&
                data[0] == 0x52 && data[1] == 0x49 && data[2] == 0x46 && data[3] == 0x46 &&
                data[8] == (byte)'W' && data[9] == (byte)'A' && data[10] == (byte)'V' && data[11] == (byte)'E')
            {
                return DecodeWave(data, totalLength, targetWidth, targetHeight);
            }

            // 5. DOS EPS Binary Header (C5 D0 D3 C6)
            if (data.Length >= 30 && data[0] == 0xC5 && data[1] == 0xD0 && data[2] == 0xD3 && data[3] == 0xC6)
            {
                return DecodeDosEps(data, totalLength, targetWidth, targetHeight);
            }

            // 6. GIF ("GIF8")
            if (data.Length >= 6 && data[0] == (byte)'G' && data[1] == (byte)'I' && data[2] == (byte)'F' && data[3] == (byte)'8')
            {
                return DecodeStandardRaster(data, totalLength, "GIF", true, targetWidth, targetHeight);
            }

            // 7. BMP ("BM")
            if (data.Length >= 2 && data[0] == 0x42 && data[1] == 0x4D)
            {
                return DecodeStandardRaster(data, totalLength, "BMP", false, targetWidth, targetHeight);
            }

            // 7b. Camera RAW families detected BEFORE generic TIFF:
            //     RAF ("FUJIFILMCCD-RAW "), MRW ("\0MRM"), ORF ("IIRO"), RW2 ("IIU\0")
            if (data.Length >= 16 &&
                data[0] == (byte)'F' && data[1] == (byte)'U' && data[2] == (byte)'J' && data[3] == (byte)'I' &&
                data[4] == (byte)'F' && data[5] == (byte)'I' && data[6] == (byte)'L' && data[7] == (byte)'M')
            {
                return RenderDesignCard(totalLength, "RAF", "Camera RAW", "Fujifilm RAW Image",
                    Color.FromArgb(30, 41, 59), Color.FromArgb(250, 204, 21), targetWidth, targetHeight);
            }
            if (data.Length >= 4 && data[0] == 0x00 && data[1] == (byte)'M' && data[2] == (byte)'R' && data[3] == (byte)'M')
            {
                return RenderDesignCard(totalLength, "MRW", "Camera RAW", "Minolta RAW Image",
                    Color.FromArgb(30, 41, 59), Color.FromArgb(250, 204, 21), targetWidth, targetHeight);
            }
            if (data.Length >= 4 && data[0] == (byte)'I' && data[1] == (byte)'I' &&
                ((data[2] == (byte)'R' && data[3] == (byte)'O') || (data[2] == (byte)'U' && data[3] == 0x00)))
            {
                bool isOlympus = data[2] == (byte)'R';
                return RenderDesignCard(totalLength, isOlympus ? "ORF" : "RW2", "Camera RAW",
                    isOlympus ? "Olympus RAW Image" : "Panasonic RAW Image",
                    Color.FromArgb(30, 41, 59), Color.FromArgb(250, 204, 21), targetWidth, targetHeight);
            }
            // Canon CR2: TIFF header + "CR" version tag at offset 8
            if (data.Length >= 12 &&
                data[0] == 0x49 && data[1] == 0x49 && data[2] == 0x2A && data[3] == 0x00 &&
                data[8] == (byte)'C' && data[9] == (byte)'R')
            {
                return RenderDesignCard(totalLength, "CR2", "Camera RAW", "Canon RAW Image",
                    Color.FromArgb(30, 41, 59), Color.FromArgb(250, 204, 21), targetWidth, targetHeight);
            }

            // 8. TIFF (little-endian "II*\0" or big-endian "MM\0*")
            if (data.Length >= 4 &&
                ((data[0] == 0x49 && data[1] == 0x49 && data[2] == 0x2A && data[3] == 0x00) ||
                 (data[0] == 0x4D && data[1] == 0x4D && data[2] == 0x00 && data[3] == 0x2A)))
            {
                return DecodeStandardRaster(data, totalLength, "TIFF", true, targetWidth, targetHeight);
            }

            // 9. Windows Icon (00 00 01 00)
            if (data.Length >= 6 && data[0] == 0x00 && data[1] == 0x00 && data[2] == 0x01 && data[3] == 0x00)
            {
                return DecodeIcon(data, totalLength, targetWidth, targetHeight);
            }

            // 10. Windows metafiles: placeable WMF, standard WMF, EMF
            if (data.Length >= 8 && data[0] == 0xD7 && data[1] == 0xCD && data[2] == 0xC6 && data[3] == 0x9A)
            {
                return DecodeMetafile(data, totalLength, "WMF", targetWidth, targetHeight);
            }
            if (data.Length >= 8 && data[0] == 0x01 && data[1] == 0x00)
            {
                if (data[2] == 0x09 && data[3] == 0x00)
                {
                    return DecodeMetafile(data, totalLength, "WMF", targetWidth, targetHeight);
                }
                if (data[2] == 0x00 && data[3] == 0x00)
                {
                    int emfHeaderSize = data[4] | (data[5] << 8) | (data[6] << 16) | (data[7] << 24);
                    if (emfHeaderSize >= 28 && emfHeaderSize <= 128)
                    {
                        return DecodeMetafile(data, totalLength, "EMF", targetWidth, targetHeight);
                    }
                }
            }

            // 11. GZip container (.svgz) - decompress once, then re-detect
            if (data.Length >= 2 && data[0] == 0x1F && data[1] == 0x8B)
            {
                byte[] inflated = TryGunzip(data, 32 * 1024 * 1024);
                if (inflated != null && inflated.Length >= 8 &&
                    !(inflated[0] == 0x1F && inflated[1] == 0x8B))
                {
                    return Decode(inflated, totalLength, targetWidth, targetHeight);
                }
                return RenderDesignCard(totalLength, "GZIP", "Compressed Stream", "GZip Archive",
                    Color.FromArgb(30, 41, 59), Color.FromArgb(148, 163, 184), targetWidth, targetHeight);
            }

            // 12. ZIP-based design packages (.idml / .cdr / .sketch / .fig / generic)
            if (data.Length >= 30 && data[0] == (byte)'P' && data[1] == (byte)'K' && data[2] == 0x03 && data[3] == 0x04)
            {
                return DecodeZipPackage(data, totalLength, targetWidth, targetHeight);
            }

            // 13. GIMP XCF ("gimp xcf file\0" / "gimp xcf vNNN\0") - width/height are big-endian at offset 14
            if (data.Length >= 22 &&
                data[0] == (byte)'g' && data[1] == (byte)'i' && data[2] == (byte)'m' && data[3] == (byte)'p' &&
                data[4] == (byte)' ' && data[5] == (byte)'x' && data[6] == (byte)'c' && data[7] == (byte)'f')
            {
                int xcW = (data[14] << 24) | (data[15] << 16) | (data[16] << 8) | data[17];
                int xcH = (data[18] << 24) | (data[19] << 16) | (data[20] << 8) | data[21];
                string xcDims = (xcW > 0 && xcH > 0)
                    ? string.Format(CultureInfo.InvariantCulture, "{0} x {1} px", xcW, xcH)
                    : "GIMP Image";
                return RenderDesignCard(totalLength, "XCF", xcDims, "GIMP Image",
                    Color.FromArgb(30, 41, 59), Color.FromArgb(167, 139, 250), targetWidth, targetHeight);
            }

            // 14. AutoCAD DXF (ASCII group-code layout or binary header)
            {
                int dxfProbe = Math.Min(data.Length, 64);
                string dxfHead = Encoding.ASCII.GetString(data, 0, dxfProbe);
                if (dxfHead.StartsWith("AutoCAD Binary DXF", StringComparison.Ordinal) ||
                    Regex.IsMatch(dxfHead, @"^\s*0\s*\r?\n\s*(SECTION|HEADER)"))
                {
                    return RenderDesignCard(totalLength, "DXF", "CAD Drawing", "AutoCAD DXF",
                        Color.FromArgb(30, 41, 59), Color.FromArgb(244, 114, 182), targetWidth, targetHeight);
                }
            }

            // 15. AutoCAD DWG ("AC10xx")
            if (data.Length >= 6 && data[0] == (byte)'A' && data[1] == (byte)'C' &&
                data[2] >= '0' && data[2] <= '9' && data[3] >= '0' && data[3] <= '9' &&
                data[4] >= '0' && data[4] <= '9' && data[5] >= '0' && data[5] <= '9')
            {
                return RenderDesignCard(totalLength, "DWG", "CAD Drawing", "AutoCAD DWG",
                    Color.FromArgb(30, 41, 59), Color.FromArgb(239, 68, 68), targetWidth, targetHeight);
            }

            // 16. HEIC / AVIF (ISO-BMFF "ftyp" box)
            if (data.Length >= 12 && data[4] == (byte)'f' && data[5] == (byte)'t' && data[6] == (byte)'y' && data[7] == (byte)'p')
            {
                string brand = Encoding.ASCII.GetString(data, 8, 4).ToLowerInvariant();
                int boxSize = (data[0] << 24) | (data[1] << 16) | (data[2] << 8) | data[3];
                if (boxSize < 8 || boxSize > data.Length) boxSize = Math.Min(data.Length, 256);
                bool isAvif = brand == "avif" || brand == "avis";
                if (!isAvif)
                {
                    for (int i = 12; i + 4 <= boxSize; i += 4)
                    {
                        string compat = Encoding.ASCII.GetString(data, i, 4).ToLowerInvariant();
                        if (compat == "avif" || compat == "avis") { isAvif = true; break; }
                    }
                }
                if (isAvif || brand == "heic" || brand == "heix" || brand == "hevc" || brand == "hevx" ||
                    brand == "heim" || brand == "heis" || brand == "hevm" || brand == "hevs" ||
                    brand == "mif1" || brand == "msf1" || brand == "miaf")
                {
                    string badge = isAvif ? "AVIF" : "HEIC";
                    string label = isAvif ? "AVIF Image" : "HEIF Image";
                    Color accent = isAvif ? Color.FromArgb(251, 146, 60) : Color.FromArgb(56, 189, 248);
                    return RenderDesignCard(totalLength, badge, "Image", label,
                        Color.FromArgb(30, 41, 59), accent, targetWidth, targetHeight);
                }
            }

            // 17. JPEG XL (codestream FF 0A or container box)
            if (data.Length >= 2 && data[0] == 0xFF && data[1] == 0x0A)
            {
                return RenderDesignCard(totalLength, "JXL", "Image", "JPEG XL Image",
                    Color.FromArgb(30, 41, 59), Color.FromArgb(250, 204, 21), targetWidth, targetHeight);
            }
            if (data.Length >= 12 && data[0] == 0x00 && data[1] == 0x00 && data[2] == 0x00 && data[3] == 0x0C &&
                data[4] == (byte)'J' && data[5] == (byte)'X' && data[6] == (byte)'L' && data[7] == (byte)' ')
            {
                return RenderDesignCard(totalLength, "JXL", "Image", "JPEG XL Image",
                    Color.FromArgb(30, 41, 59), Color.FromArgb(250, 204, 21), targetWidth, targetHeight);
            }

            // 18. Adobe InDesign document (06 06 header) - XMP preview extraction below
            if (data.Length >= 8 && data[0] == 0x06 && data[1] == 0x06)
            {
                return DecodeVectorDocument(data, totalLength, "INDD", targetWidth, targetHeight);
            }

            // 19. Affinity document (00 FF 4B 41 header, embedded PNG preview)
            if (data.Length >= 16 && data[0] == 0x00 && data[1] == 0xFF && data[2] == 0x4B && data[3] == 0x41)
            {
                byte[] affinityPng = SliceEmbeddedPng(data, 8);
                if (affinityPng != null)
                {
                    try
                    {
                        using (MemoryStream ms = new MemoryStream(affinityPng, false))
                        using (Image img = Image.FromStream(ms, false, false))
                        {
                            DecodedDesignInfo af = new DecodedDesignInfo();
                            af.StreamLength = totalLength;
                            af.FormatBadge = "AFD";
                            af.ColorModeText = "RGB";
                            af.HasAlpha = true;
                            af.DimensionsText = string.Format(CultureInfo.InvariantCulture, "{0} x {1} px", img.Width, img.Height);
                            af.DetailsText = "Affinity Design";
                            af.PreviewBitmap = ResizeBitmapProportional(img, targetWidth, targetHeight);
                            return af;
                        }
                    }
                    catch
                    {
                        // Fall through to the card below
                    }
                }
                return RenderDesignCard(totalLength, "AFD", "Affinity Document", "Affinity Design",
                    Color.FromArgb(30, 41, 59), Color.FromArgb(2, 132, 199), targetWidth, targetHeight);
            }

            // 19b. Legacy OLE compound documents (.doc / .xls / .ppt / .pub / .vsd)
            if (data.Length >= 8 &&
                data[0] == 0xD0 && data[1] == 0xCF && data[2] == 0x11 && data[3] == 0xE0 &&
                data[4] == 0xA1 && data[5] == 0xB1 && data[6] == 0x1A && data[7] == 0xE1)
            {
                return DecodeOleCompound(data, totalLength, targetWidth, targetHeight);
            }

            // 19c. Archive containers: 7z / RAR / CAB / BZ2 / XZ / Zstd / TAR
            if (data.Length >= 6 &&
                data[0] == 0x37 && data[1] == 0x7A && data[2] == 0xBC && data[3] == 0xAF &&
                data[4] == 0x27 && data[5] == 0x1C)
            {
                return RenderDesignCard(totalLength, "7Z", "Archive", "7-Zip Archive",
                    Color.FromArgb(30, 41, 59), Color.FromArgb(251, 191, 36), targetWidth, targetHeight);
            }
            if (data.Length >= 7 && data[0] == (byte)'R' && data[1] == (byte)'a' && data[2] == (byte)'r' && data[3] == (byte)'!' &&
                data[4] == 0x1A && data[5] == 0x07)
            {
                bool isRar5 = data[6] == 0x00;
                return RenderDesignCard(totalLength, "RAR", "Archive",
                    isRar5 ? "RAR 5 Archive" : "RAR Archive",
                    Color.FromArgb(30, 41, 59), Color.FromArgb(244, 63, 94), targetWidth, targetHeight);
            }
            if (data.Length >= 4 && data[0] == (byte)'M' && data[1] == (byte)'S' && data[2] == (byte)'C' && data[3] == (byte)'F')
            {
                return RenderDesignCard(totalLength, "CAB", "Archive", "Cabinet Archive",
                    Color.FromArgb(30, 41, 59), Color.FromArgb(148, 163, 184), targetWidth, targetHeight);
            }
            if (data.Length >= 4 && data[0] == (byte)'B' && data[1] == (byte)'Z' && data[2] == (byte)'h' && data[3] >= '1' && data[3] <= '9')
            {
                return RenderDesignCard(totalLength, "BZ2", "Archive", "BZip2 Archive",
                    Color.FromArgb(30, 41, 59), Color.FromArgb(148, 163, 184), targetWidth, targetHeight);
            }
            if (data.Length >= 6 && data[0] == 0xFD && data[1] == 0x37 && data[2] == 0x7A && data[3] == 0x58 && data[4] == 0x5A && data[5] == 0x00)
            {
                return RenderDesignCard(totalLength, "XZ", "Archive", "XZ Archive",
                    Color.FromArgb(30, 41, 59), Color.FromArgb(148, 163, 184), targetWidth, targetHeight);
            }
            if (data.Length >= 4 && data[0] == 0x28 && data[1] == 0xB5 && data[2] == 0x2F && data[3] == 0xFD)
            {
                return RenderDesignCard(totalLength, "ZST", "Archive", "Zstandard Archive",
                    Color.FromArgb(30, 41, 59), Color.FromArgb(148, 163, 184), targetWidth, targetHeight);
            }
            if (data.Length >= 265 &&
                data[257] == (byte)'u' && data[258] == (byte)'s' && data[259] == (byte)'t' && data[260] == (byte)'a' && data[261] == (byte)'r')
            {
                return RenderDesignCard(totalLength, "TAR", "Archive", "Tape Archive",
                    Color.FromArgb(30, 41, 59), Color.FromArgb(148, 163, 184), targetWidth, targetHeight);
            }

            // 19d. 3D / CAD exchange formats (OBJ / STL / PLY / glTF-JSON / FBX / COLLADA / 3DS / BLEND)
            {
                DecodedDesignInfo mesh = TryDecodeMesh(data, totalLength, targetWidth, targetHeight);
                if (mesh != null) return mesh;
            }

            // 19e. Classic raster formats: TGA / PCX / PNM(PBM/PGM/PPM) / DDS / QOI
            {
                DecodedDesignInfo classic = TryDecodeClassicRaster(data, totalLength, targetWidth, targetHeight);
                if (classic != null) return classic;
            }

            // 19f. Scientific / HDR formats: Radiance HDR, OpenEXR, JPEG 2000
            if (data.Length >= 10 && data[0] == (byte)'#' && data[1] == (byte)'?' &&
                (data[2] == (byte)'R' || data[2] == (byte)'R') && data[3] == (byte)'A' && data[4] == (byte)'D' && data[5] == (byte)'I')
            {
                return RenderDesignCard(totalLength, "HDR", "High Dynamic Range", "Radiance HDR Image",
                    Color.FromArgb(30, 41, 59), Color.FromArgb(251, 146, 60), targetWidth, targetHeight);
            }
            if (data.Length >= 4 && data[0] == 0x76 && data[1] == 0x2F && data[2] == 0x31 && data[3] == 0x01)
            {
                return RenderDesignCard(totalLength, "EXR", "High Dynamic Range", "OpenEXR Image",
                    Color.FromArgb(30, 41, 59), Color.FromArgb(148, 163, 184), targetWidth, targetHeight);
            }
            if (data.Length >= 12 && data[4] == (byte)'j' && data[5] == (byte)'P' && data[6] == (byte)' ' && data[7] == (byte)' ')
            {
                return RenderDesignCard(totalLength, "JP2", "Image", "JPEG 2000 Image",
                    Color.FromArgb(30, 41, 59), Color.FromArgb(56, 189, 248), targetWidth, targetHeight);
            }
            if (data.Length >= 2 && data[0] == 0xFF && data[1] == 0x4F && data.Length > 4 && data[2] == 0xFF && (data[3] & 0xF0) == 0x50)
            {
                return RenderDesignCard(totalLength, "J2K", "Image", "JPEG 2000 Codestream",
                    Color.FromArgb(30, 41, 59), Color.FromArgb(56, 189, 248), targetWidth, targetHeight);
            }

            // 19g. Video containers: Matroska/WebM (EBML), MP4/MOV family, FLV, ASF/WMV
            if (data.Length >= 4 && data[0] == 0x1A && data[1] == 0x45 && data[2] == 0xDF && data[3] == 0xA3)
            {
                bool isWebm = System.Text.Encoding.ASCII.GetString(data, 0, Math.Min(data.Length, 4096)).IndexOf("webm", StringComparison.OrdinalIgnoreCase) >= 0;
                return RenderDesignCard(totalLength, isWebm ? "WEBM" : "MKV", "Video",
                    isWebm ? "WebM Video" : "Matroska Video",
                    Color.FromArgb(15, 23, 42), Color.FromArgb(244, 63, 94), targetWidth, targetHeight);
            }
            if (data.Length >= 12 && data[4] == (byte)'f' && data[5] == (byte)'t' && data[6] == (byte)'y' && data[7] == (byte)'p')
            {
                DecodedDesignInfo isoMedia = TryDecodeIsoMedia(data, totalLength, targetWidth, targetHeight);
                if (isoMedia != null) return isoMedia;
            }
            if (data.Length >= 4 && data[0] == (byte)'F' && data[1] == (byte)'L' && data[2] == (byte)'V' && data[3] == 0x01)
            {
                return RenderDesignCard(totalLength, "FLV", "Video", "Flash Video",
                    Color.FromArgb(15, 23, 42), Color.FromArgb(244, 63, 94), targetWidth, targetHeight);
            }
            if (data.Length >= 16 &&
                data[0] == 0x30 && data[1] == 0x26 && data[2] == 0xB2 && data[3] == 0x75 &&
                data[4] == 0x8E && data[5] == 0x66 && data[6] == 0xCF && data[7] == 0x11)
            {
                return RenderDesignCard(totalLength, "ASF", "Media", "Windows Media File",
                    Color.FromArgb(15, 23, 42), Color.FromArgb(244, 63, 94), targetWidth, targetHeight);
            }

            // 19h. Audio containers: OGG, FLAC, AIFF, MIDI, AU, AAC/ADTS, MP3 without ID3
            if (data.Length >= 4 && data[0] == (byte)'O' && data[1] == (byte)'g' && data[2] == (byte)'g' && data[3] == (byte)'S')
            {
                return RenderDesignCard(totalLength, "OGG", "Audio", "OGG Container",
                    Color.FromArgb(15, 23, 42), Color.FromArgb(167, 139, 250), targetWidth, targetHeight);
            }
            if (data.Length >= 4 && data[0] == (byte)'f' && data[1] == (byte)'L' && data[2] == (byte)'a' && data[3] == (byte)'C')
            {
                return RenderDesignCard(totalLength, "FLAC", "Audio", "FLAC Lossless Audio",
                    Color.FromArgb(15, 23, 42), Color.FromArgb(167, 139, 250), targetWidth, targetHeight);
            }
            if (data.Length >= 12 && data[0] == (byte)'F' && data[1] == (byte)'O' && data[2] == (byte)'R' && data[3] == (byte)'M' &&
                data[8] == (byte)'A' && data[9] == (byte)'I' && data[10] == (byte)'F' && data[11] == (byte)'F')
            {
                return RenderDesignCard(totalLength, "AIFF", "Audio", "Apple Interchange Audio",
                    Color.FromArgb(15, 23, 42), Color.FromArgb(167, 139, 250), targetWidth, targetHeight);
            }
            if (data.Length >= 4 && data[0] == (byte)'M' && data[1] == (byte)'T' && data[2] == (byte)'h' && data[3] == (byte)'d')
            {
                return RenderDesignCard(totalLength, "MID", "Music", "MIDI Sequence",
                    Color.FromArgb(15, 23, 42), Color.FromArgb(167, 139, 250), targetWidth, targetHeight);
            }
            if (data.Length >= 4 && data[0] == (byte)'I' && data[1] == (byte)'D' && data[2] == (byte)'3')
            {
                return DecodeMp3(data, totalLength, targetWidth, targetHeight);
            }
            if (data.Length >= 4 && data[0] == 0xFF && (data[1] & 0xF6) == 0xF0)
            {
                // ADTS AAC or MPEG audio frame sync without an ID3 tag
                return RenderDesignCard(totalLength, "AAC", "Audio", "MPEG Audio Stream",
                    Color.FromArgb(15, 23, 42), Color.FromArgb(167, 139, 250), targetWidth, targetHeight);
            }

            // 19i. Font files: render a real glyph specimen via GDI+ when possible
            {
                DecodedDesignInfo fontInfo = TryDecodeFont(data, totalLength, targetWidth, targetHeight);
                if (fontInfo != null) return fontInfo;
            }

            // 19j. Office Open XML documents (ZIP based) are handled by DecodeZipPackage;
            //      LibreOffice/EPUB/Krita/OpenRaster too. A ZIP whose first entry is
            //      "[Content_Types].xml" or "mimetype" gets a precise badge below.

            // Probe ASCII header for PDF, AI, EPS, SVG
            int probeLen = Math.Min(data.Length, 16384);
            string headerText = Encoding.GetEncoding("ISO-8859-1").GetString(data, 0, probeLen);

            if (headerText.IndexOf("%PDF-", StringComparison.OrdinalIgnoreCase) >= 0 ||
                headerText.IndexOf("%!PS-Adobe", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                bool isAi = headerText.IndexOf("Illustrator", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            headerText.IndexOf("Adobe_Illustrator", StringComparison.OrdinalIgnoreCase) >= 0;
                bool isEps = headerText.IndexOf("EPSF", StringComparison.OrdinalIgnoreCase) >= 0;
                string badge = isAi ? "Ai" : (isEps ? "EPS" : "PDF");
                return DecodeVectorDocument(data, totalLength, badge, targetWidth, targetHeight);
            }

            if (headerText.IndexOf("<svg", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return DecodeSvg(data, totalLength, targetWidth, targetHeight);
            }

            // Lottie animation: JSON with version + layers + frame keys
            {
                string trimmed = headerText.TrimStart();
                if (trimmed.StartsWith("{", StringComparison.Ordinal) &&
                    headerText.IndexOf("\"layers\"", StringComparison.Ordinal) >= 0 &&
                    (headerText.IndexOf("\"fr\"", StringComparison.Ordinal) >= 0 ||
                     headerText.IndexOf("\"ip\"", StringComparison.Ordinal) >= 0))
                {
                    int frames = 0;
                    int frIdx = headerText.IndexOf("\"fr\"", StringComparison.Ordinal);
                    if (frIdx > 0)
                    {
                        int colon = headerText.IndexOf(':', frIdx);
                        int end = colon + 1;
                        while (end < headerText.Length && (headerText[end] == ' ' || headerText[end] == '\t')) end++;
                        int startNum = end;
                        while (end < headerText.Length && (headerText[end] >= '0' && headerText[end] <= '9' || headerText[end] == '.')) end++;
                        double fr;
                        if (end > startNum && double.TryParse(headerText.Substring(startNum, end - startNum), NumberStyles.Float, CultureInfo.InvariantCulture, out fr) && fr > 0)
                        {
                            int ipIdx = headerText.IndexOf("\"ip\"", StringComparison.Ordinal);
                            int opIdx = headerText.IndexOf("\"op\"", StringComparison.Ordinal);
                            double ipVal = 0, opVal = 0;
                            if (ipIdx > 0) ParseJsonNumberAfter(headerText, ipIdx, out ipVal);
                            if (opIdx > 0) ParseJsonNumberAfter(headerText, opIdx, out opVal);
                            if (opVal > ipVal) frames = (int)Math.Round(opVal - ipVal);
                        }
                    }
                    DecodedDesignInfo lottie = RenderDesignCard(totalLength, "LOTTIE", "Animation",
                        frames > 0 ? string.Format(CultureInfo.InvariantCulture, "Lottie Animation | {0} frames", frames) : "Lottie Animation",
                        Color.FromArgb(15, 23, 42), Color.FromArgb(236, 72, 153), targetWidth, targetHeight);
                    return lottie;
                }
            }

            // Last resort: let GDI+ try any codec we did not sniff, then look for an
            // embedded PNG preview inside proprietary containers, then show a card.
            return DecodeUnknown(data, totalLength, targetWidth, targetHeight);
        }

        private static DecodedDesignInfo DecodeUnknown(byte[] data, long totalLength, int targetWidth, int targetHeight)
        {
            // 1. Direct GDI+ decode (catches formats with no obvious signature)
            try
            {
                using (MemoryStream ms = new MemoryStream(data, false))
                using (Image img = Image.FromStream(ms, false, false))
                {
                    DecodedDesignInfo direct = new DecodedDesignInfo();
                    direct.StreamLength = totalLength;
                    direct.FormatBadge = "IMG";
                    direct.ColorModeText = "RGB";
                    direct.HasAlpha = true;
                    direct.DimensionsText = string.Format(CultureInfo.InvariantCulture, "{0} x {1} px", img.Width, img.Height);
                    direct.DetailsText = string.Format(CultureInfo.InvariantCulture, "IMG | {0} DPI", Math.Round(img.HorizontalResolution));
                    direct.PreviewBitmap = ResizeBitmapProportional(img, targetWidth, targetHeight);
                    return direct;
                }
            }
            catch
            {
                // Not a GDI+ image - continue
            }

            // 2. Scan for an embedded PNG preview (proprietary design containers)
            byte[] embedded = SliceEmbeddedPng(data, Math.Min(data.Length, 512 * 1024));
            if (embedded != null)
            {
                try
                {
                    using (MemoryStream ms = new MemoryStream(embedded, false))
                    using (Image img = Image.FromStream(ms, false, false))
                    {
                        DecodedDesignInfo inner = new DecodedDesignInfo();
                        inner.StreamLength = totalLength;
                        inner.FormatBadge = "IMG";
                        inner.ColorModeText = "RGB";
                        inner.HasAlpha = true;
                        inner.DimensionsText = string.Format(CultureInfo.InvariantCulture, "{0} x {1} px", img.Width, img.Height);
                        inner.DetailsText = "Embedded Preview";
                        inner.PreviewBitmap = ResizeBitmapProportional(img, targetWidth, targetHeight);
                        return inner;
                    }
                }
                catch
                {
                    // Continue to the card below
                }
            }

            // 3. Unsupported format card
            return RenderDesignCard(
                totalLength,
                "FILE",
                "Unsupported",
                "No preview for this format",
                Color.FromArgb(30, 41, 59),
                Color.FromArgb(148, 163, 184),
                targetWidth,
                targetHeight);
        }

        private static byte[] SliceEmbeddedPng(byte[] data, int startAt)
        {
            try
            {
                int limit = Math.Min(data.Length - 4, startAt);
                for (int i = Math.Max(0, startAt); i <= limit; i++)
                {
                    if (data[i] == 0x89 && data[i + 1] == 0x50 && data[i + 2] == 0x4E && data[i + 3] == 0x47 &&
                        i + 8 <= data.Length &&
                        data[i + 4] == 0x0D && data[i + 5] == 0x0A && data[i + 6] == 0x1A && data[i + 7] == 0x0A)
                    {
                        byte[] slice = new byte[data.Length - i];
                        Buffer.BlockCopy(data, i, slice, 0, slice.Length);
                        return slice;
                    }
                }
            }
            catch
            {
                // Ignore malformed buffers
            }
            return null;
        }

        private static byte[] TryGunzip(byte[] data, int maxBytes)
        {
            try
            {
                using (MemoryStream input = new MemoryStream(data, false))
                using (GZipStream gz = new GZipStream(input, CompressionMode.Decompress))
                using (MemoryStream output = new MemoryStream())
                {
                    byte[] buffer = new byte[8192];
                    int read;
                    while (output.Length < maxBytes)
                    {
                        int want = Math.Min(buffer.Length, maxBytes - (int)output.Length);
                        read = gz.Read(buffer, 0, want);
                        if (read <= 0) break;
                        output.Write(buffer, 0, read);
                    }
                    return output.Length >= 8 ? output.ToArray() : null;
                }
            }
            catch
            {
                return null;
            }
        }

        private static DecodedDesignInfo RenderDesignCard(
            long totalLength,
            string badge,
            string dims,
            string details,
            Color bg,
            Color accent,
            int targetWidth,
            int targetHeight)
        {
            DecodedDesignInfo info = new DecodedDesignInfo();
            info.StreamLength = totalLength;
            info.FormatBadge = badge;
            info.DimensionsText = dims;
            info.DetailsText = details;
            info.ColorModeText = "Design";
            info.PreviewBitmap = RenderFallbackCard(targetWidth, targetHeight, badge, dims, bg, accent);
            return info;
        }

        private static DecodedDesignInfo DecodeZipPackage(byte[] data, long totalLength, int targetWidth, int targetHeight)
        {
            // The first local file header stores its file name in plain bytes - use it
            // to tell IDML / CorelDRAW / Sketch / Figma / OOXML / EPUB packages apart.
            string entry = string.Empty;
            int nameLen = 0, extraLen = 0, method = 0;
            uint compSize = 0;
            try
            {
                nameLen = data[26] | (data[27] << 8);
                extraLen = data[28] | (data[29] << 8);
                method = data[8] | (data[9] << 8);
                compSize = ReadUInt32LE(data, 18);
                if (nameLen > 0 && nameLen < 512 && 30 + nameLen + extraLen < data.Length)
                {
                    entry = Encoding.UTF8.GetString(data, 30, nameLen);
                }
            }
            catch
            {
                // Keep entry empty
            }

            string lower = entry.ToLowerInvariant();
            int contentStart = 30 + nameLen + extraLen;
            int contentAvail = data.Length - contentStart;

            // --- mimetype-stored packages: EPUB / ODF / Krita / OpenRaster / IDML ---
            if (lower == "mimetype" && method == 0 && contentAvail > 0)
            {
                int mlen = (int)Math.Min(compSize > 0 ? compSize : (uint)Math.Min(contentAvail, 256), Math.Min(contentAvail, 256));
                string mime = Encoding.ASCII.GetString(data, contentStart, mlen);
                string badge, label, dims;
                Color accent;
                if (mime.IndexOf("epub+zip", StringComparison.Ordinal) >= 0)
                {
                    badge = "EPUB"; label = "EPUB Publication"; dims = "E-Book"; accent = Color.FromArgb(59, 130, 246);
                }
                else if (mime.IndexOf("opendocument.text", StringComparison.Ordinal) >= 0)
                {
                    badge = "ODT"; label = "OpenDocument Text"; dims = "Text Document"; accent = Color.FromArgb(59, 130, 246);
                }
                else if (mime.IndexOf("opendocument.spreadsheet", StringComparison.Ordinal) >= 0)
                {
                    badge = "ODS"; label = "OpenDocument Spreadsheet"; dims = "Spreadsheet"; accent = Color.FromArgb(34, 197, 94);
                }
                else if (mime.IndexOf("opendocument.presentation", StringComparison.Ordinal) >= 0)
                {
                    badge = "ODP"; label = "OpenDocument Presentation"; dims = "Presentation"; accent = Color.FromArgb(249, 115, 22);
                }
                else if (mime.IndexOf("x-krita", StringComparison.Ordinal) >= 0)
                {
                    badge = "KRA"; label = "Krita Painting"; dims = "Raster Document"; accent = Color.FromArgb(56, 189, 248);
                }
                else if (mime.IndexOf("openraster", StringComparison.Ordinal) >= 0)
                {
                    badge = "ORA"; label = "OpenRaster Image"; dims = "Layered Image"; accent = Color.FromArgb(52, 211, 153);
                }
                else if (mime.IndexOf("indesign-idml", StringComparison.Ordinal) >= 0)
                {
                    badge = "IDML"; label = "InDesign Markup Package"; dims = "InDesign Document"; accent = Color.FromArgb(236, 72, 153);
                }
                else
                {
                    badge = "PKG"; label = "ZIP Package"; dims = "Compressed Archive"; accent = Color.FromArgb(148, 163, 184);
                }
                return ZipCard(totalLength, badge, label, dims, accent, targetWidth, targetHeight);
            }

            // --- Office Open XML: first entry is [Content_Types].xml (usually deflated) ---
            if (lower == "[content_types].xml" && contentAvail > 0)
            {
                string ct = "";
                try
                {
                    byte[] raw = method == 0
                        ? SliceBytes(data, contentStart, Math.Min(contentAvail, 64 * 1024))
                        : TryZipInflate(data, contentStart, 64 * 1024);
                    if (raw != null) ct = Encoding.GetEncoding("ISO-8859-1").GetString(raw);
                }
                catch
                {
                    // Content types unreadable - generic badge below
                }
                if (ct.IndexOf("wordprocessingml", StringComparison.OrdinalIgnoreCase) >= 0)
                    return ZipCard(totalLength, "DOCX", "Word Document", "Office Open XML", Color.FromArgb(59, 130, 246), targetWidth, targetHeight);
                if (ct.IndexOf("spreadsheetml", StringComparison.OrdinalIgnoreCase) >= 0)
                    return ZipCard(totalLength, "XLSX", "Excel Workbook", "Office Open XML", Color.FromArgb(34, 197, 94), targetWidth, targetHeight);
                if (ct.IndexOf("presentationml", StringComparison.OrdinalIgnoreCase) >= 0)
                    return ZipCard(totalLength, "PPTX", "PowerPoint Presentation", "Office Open XML", Color.FromArgb(249, 115, 22), targetWidth, targetHeight);
                return ZipCard(totalLength, "OOXML", "Office Open XML Package", "ZIP Archive", Color.FromArgb(148, 163, 184), targetWidth, targetHeight);
            }

            // --- CBZ: first entry is a comic page image ---
            if (lower.EndsWith(".jpg", StringComparison.Ordinal) || lower.EndsWith(".jpeg", StringComparison.Ordinal) ||
                lower.EndsWith(".png", StringComparison.Ordinal) || lower.EndsWith(".gif", StringComparison.Ordinal) ||
                lower.EndsWith(".webp", StringComparison.Ordinal))
            {
                return ZipCard(totalLength, "CBZ", "Comic Book Archive", "ZIP Archive", Color.FromArgb(251, 191, 36), targetWidth, targetHeight);
            }

            // --- Procreate: contains DocumentV6.info ---
            if (lower.Contains("documentv6") || lower.Contains(".procreate"))
            {
                return ZipCard(totalLength, "PROCREATE", "Procreate Painting", "Raster Document", Color.FromArgb(236, 72, 153), targetWidth, targetHeight);
            }

            string badge2, label2, dims2;
            Color accent2;
            if (entry.Contains("riffdata") || entry.EndsWith(".cdr", StringComparison.OrdinalIgnoreCase))
            {
                badge2 = "CDR"; label2 = "CorelDRAW Document"; dims2 = "Vector Document"; accent2 = Color.FromArgb(52, 211, 153);
            }
            else if (entry.IndexOf("document.json", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                badge2 = "SKETCH"; label2 = "Sketch Document"; dims2 = "Design Document"; accent2 = Color.FromArgb(251, 191, 36);
            }
            else if (entry.IndexOf("meta.json", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                badge2 = "FIG"; label2 = "Figma Design File"; dims2 = "Design Document"; accent2 = Color.FromArgb(167, 139, 250);
            }
            else if (entry.Length == 0)
            {
                badge2 = "ZIP"; label2 = "ZIP Archive"; dims2 = "Compressed Archive"; accent2 = Color.FromArgb(148, 163, 184);
            }
            else
            {
                badge2 = "PKG"; label2 = "Compressed Package"; dims2 = "ZIP Archive"; accent2 = Color.FromArgb(148, 163, 184);
            }

            return ZipCard(totalLength, badge2, label2, dims2, accent2, targetWidth, targetHeight);
        }

        private static DecodedDesignInfo ZipCard(long totalLength, string badge, string label, string dims, Color accent, int targetWidth, int targetHeight)
        {
            DecodedDesignInfo info = new DecodedDesignInfo();
            info.StreamLength = totalLength;
            info.FormatBadge = badge;
            info.DimensionsText = dims;
            info.DetailsText = label;
            info.ColorModeText = "Package";
            info.PreviewBitmap = RenderFallbackCard(targetWidth, targetHeight, badge, dims,
                Color.FromArgb(30, 41, 59), accent);
            return info;
        }

        private static byte[] SliceBytes(byte[] data, int start, int count)
        {
            if (start < 0 || count <= 0 || start >= data.Length) return null;
            count = Math.Min(count, data.Length - start);
            byte[] outp = new byte[count];
            Array.Copy(data, start, outp, 0, count);
            return outp;
        }

        /// <summary>Inflate a raw ZIP (RFC 1951) entry starting at start. Returns null on failure.</summary>
        private static byte[] TryZipInflate(byte[] data, int start, int maxOut)
        {
            try
            {
                using (MemoryStream input = new MemoryStream(data, start, data.Length - start, false))
                using (DeflateStream ds = new DeflateStream(input, CompressionMode.Decompress))
                using (MemoryStream output = new MemoryStream())
                {
                    byte[] buf = new byte[8192];
                    int read;
                    while (output.Length < maxOut &&
                           (read = ds.Read(buf, 0, Math.Min(buf.Length, maxOut - (int)output.Length))) > 0)
                    {
                        output.Write(buf, 0, read);
                    }
                    return output.ToArray();
                }
            }
            catch
            {
                return null;
            }
        }

        /// <summary>Parse the numeric value following a JSON key occurrence ("key": value).</summary>
        private static bool ParseJsonNumberAfter(string text, int keyIdx, out double value)
        {
            value = 0;
            try
            {
                int colon = text.IndexOf(':', keyIdx);
                if (colon < 0) return false;
                int i = colon + 1;
                while (i < text.Length && (text[i] == ' ' || text[i] == '\t')) i++;
                int start = i;
                while (i < text.Length && ((text[i] >= '0' && text[i] <= '9') || text[i] == '.' || text[i] == '-' || text[i] == '+')) i++;
                if (i <= start) return false;
                return double.TryParse(text.Substring(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
            }
            catch
            {
                return false;
            }
        }

        private static DecodedDesignInfo DecodeIcon(byte[] data, long totalLength, int targetWidth, int targetHeight)
        {
            DecodedDesignInfo info = new DecodedDesignInfo();
            info.StreamLength = totalLength;
            info.FormatBadge = "ICO";
            info.ColorModeText = "Icon";
            info.DimensionsText = "Windows Icon";
            info.DetailsText = "ICO Image";

            try
            {
                int count = data.Length >= 6 ? (data[4] | (data[5] << 8)) : 0;
                if (count > 0)
                {
                    info.DetailsText = string.Format(CultureInfo.InvariantCulture, "ICO | {0} images", count);
                }

                // Icon.ToBitmap() throws ArgumentOutOfRangeException on PNG-compressed
                // icons (long-standing .NET bug), so pick the largest entry and decode
                // its payload directly: PNG slice first, then a repaired DIB, then GDI.
                int bestOffset = -1, bestSize = 0, bestArea = -1, bestW = 0, bestH = 0;
                for (int i = 0; i < count && 6 + (i + 1) * 16 <= data.Length; i++)
                {
                    int e = 6 + i * 16;
                    int w = data[e] == 0 ? 256 : data[e];
                    int h = data[e + 1] == 0 ? 256 : data[e + 1];
                    int size = data[e + 8] | (data[e + 9] << 8) | (data[e + 10] << 16) | (data[e + 11] << 24);
                    int offset = data[e + 12] | (data[e + 13] << 8) | (data[e + 14] << 16) | (data[e + 15] << 24);
                    if (size < 4 || offset < 0 || (long)offset + size > data.Length) continue;
                    int area = w * h;
                    if (area > bestArea)
                    {
                        bestArea = area;
                        bestOffset = offset;
                        bestSize = size;
                        bestW = w;
                        bestH = h;
                    }
                }

                if (bestOffset >= 0)
                {
                    Bitmap decoded = TryDecodeIcoPayload(data, bestOffset, bestSize, bestH);
                    if (decoded == null)
                    {
                        decoded = DrawIconViaGdi(data, bestW, bestH);
                    }
                    if (decoded != null)
                    {
                        info.DimensionsText = string.Format(CultureInfo.InvariantCulture, "{0} x {1} px", decoded.Width, decoded.Height);
                        try
                        {
                            info.PreviewBitmap = ResizeBitmapProportional(decoded, targetWidth, targetHeight);
                        }
                        finally
                        {
                            decoded.Dispose();
                        }
                        return info;
                    }
                }
            }
            catch
            {
                // Fall through to the card below
            }

            info.PreviewBitmap = RenderFallbackCard(targetWidth, targetHeight, "ICO", info.DimensionsText,
                Color.FromArgb(30, 41, 59), Color.FromArgb(250, 204, 21));
            return info;
        }

        private static Bitmap TryDecodeIcoPayload(byte[] data, int offset, int size, int entryHeight)
        {
            // PNG-compressed entry (Vista and later)
            if (size > 8 && data[offset] == 0x89 && data[offset + 1] == 0x50 &&
                data[offset + 2] == 0x4E && data[offset + 3] == 0x47)
            {
                try
                {
                    byte[] slice = new byte[size];
                    Buffer.BlockCopy(data, offset, slice, 0, size);
                    using (MemoryStream ms = new MemoryStream(slice, false))
                    using (Image img = Image.FromStream(ms, false, false))
                    {
                        return new Bitmap(img);
                    }
                }
                catch
                {
                    // Try the classic DIB path below
                }
            }

            // Classic DIB entry: prepend a BITMAPFILEHEADER and halve the doubled
            // ICO height so GDI+ reads exactly the XOR bitmap.
            if (size >= 40)
            {
                try
                {
                    int biSize = BitConverter.ToInt32(data, offset);
                    short bpp = BitConverter.ToInt16(data, offset + 14);
                    int compression = BitConverter.ToInt32(data, offset + 16);
                    int clrUsed = BitConverter.ToInt32(data, offset + 32);
                    if (biSize >= 40 && biSize <= 128 && bpp >= 1 && bpp <= 32 && entryHeight > 0)
                    {
                        int palette = bpp <= 8 ? (clrUsed > 0 ? clrUsed : (1 << bpp)) * 4 : 0;
                        int extra = compression == 3 && biSize < 52 ? 12 : 0; // BI_BITFIELDS masks
                        int offBits = biSize + palette + extra;
                        if (14 + offBits <= size)
                        {
                            byte[] bmpFile = new byte[14 + size];
                            bmpFile[0] = (byte)'B';
                            bmpFile[1] = (byte)'M';
                            int total = bmpFile.Length;
                            bmpFile[2] = (byte)total;
                            bmpFile[3] = (byte)(total >> 8);
                            bmpFile[4] = (byte)(total >> 16);
                            bmpFile[5] = (byte)(total >> 24);
                            int bfOff = 14 + offBits;
                            bmpFile[10] = (byte)bfOff;
                            bmpFile[11] = (byte)(bfOff >> 8);
                            bmpFile[12] = (byte)(bfOff >> 16);
                            bmpFile[13] = (byte)(bfOff >> 24);
                            Buffer.BlockCopy(data, offset, bmpFile, 14, size);

                            // Patch biHeight (DIB offset 8) from the doubled ICO value
                            // to the real icon height.
                            int hOff = 14 + 8;
                            bmpFile[hOff] = (byte)entryHeight;
                            bmpFile[hOff + 1] = (byte)(entryHeight >> 8);
                            bmpFile[hOff + 2] = (byte)(entryHeight >> 16);
                            bmpFile[hOff + 3] = (byte)(entryHeight >> 24);

                            using (MemoryStream ms = new MemoryStream(bmpFile, false))
                            using (Image img = Image.FromStream(ms, false, false))
                            {
                                return new Bitmap(img);
                            }
                        }
                    }
                }
                catch
                {
                    // Fall through to the GDI path
                }
            }
            return null;
        }

        private static Bitmap DrawIconViaGdi(byte[] data, int w, int h)
        {
            try
            {
                if (w <= 0 || h <= 0) { w = 32; h = 32; }
                using (MemoryStream ms = new MemoryStream(data, false))
                using (Icon ico = new Icon(ms, w, h))
                {
                    Bitmap bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        g.Clear(Color.Transparent);
                        g.DrawIcon(ico, new Rectangle(0, 0, w, h));
                    }
                    return bmp;
                }
            }
            catch
            {
                return null;
            }
        }

        private static DecodedDesignInfo DecodeMetafile(byte[] data, long totalLength, string badge, int targetWidth, int targetHeight)
        {
            DecodedDesignInfo info = new DecodedDesignInfo();
            info.StreamLength = totalLength;
            info.FormatBadge = badge;
            info.ColorModeText = "Vector";

            try
            {
                using (MemoryStream ms = new MemoryStream(data, false))
                using (Metafile mf = new Metafile(ms))
                {
                    int srcW = mf.Width;
                    int srcH = mf.Height;
                    if (srcW <= 0 || srcH <= 0) { srcW = 1; srcH = 1; }
                    info.DimensionsText = string.Format(CultureInfo.InvariantCulture, "{0} x {1} px", srcW, srcH);
                    info.DetailsText = badge + " Metafile";

                    double scale = Math.Min((double)targetWidth / srcW, (double)targetHeight / srcH);
                    int drawW = Math.Max(1, (int)Math.Round(srcW * scale));
                    int drawH = Math.Max(1, (int)Math.Round(srcH * scale));

                    Bitmap bmp = new Bitmap(targetWidth, targetHeight, PixelFormat.Format32bppArgb);
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        g.Clear(Color.White);
                        g.DrawImage(mf, new Rectangle((targetWidth - drawW) / 2, (targetHeight - drawH) / 2, drawW, drawH));
                    }
                    info.PreviewBitmap = bmp;
                    return info;
                }
            }
            catch
            {
                info.DimensionsText = badge + " Metafile";
                info.DetailsText = badge + " Vector Graphic";
                info.PreviewBitmap = RenderFallbackCard(targetWidth, targetHeight, badge, info.DimensionsText,
                    Color.FromArgb(30, 41, 59), Color.FromArgb(56, 189, 248));
                return info;
            }
        }

        private static DecodedDesignInfo DecodePsd(byte[] data, long totalLength, int targetWidth, int targetHeight)
        {
            DecodedDesignInfo info = new DecodedDesignInfo();
            info.StreamLength = totalLength;
            ushort version = ReadUInt16BE(data, 4);
            ushort channels = ReadUInt16BE(data, 12);
            int height = ReadInt32BE(data, 14);
            int width = ReadInt32BE(data, 18);
            ushort depth = ReadUInt16BE(data, 22);
            ushort colorMode = ReadUInt16BE(data, 24);

            info.FormatBadge = version == 2 ? "PSB" : "PSD";
            info.DimensionsText = string.Format(CultureInfo.InvariantCulture, "{0} x {1} px", Math.Max(0, width), Math.Max(0, height));
            info.ColorModeText = MapPsdColorMode(colorMode);
            info.HasAlpha = channels >= 4;
            info.DetailsText = string.Format(CultureInfo.InvariantCulture, "{0} | {1}-bit | {2} ch", info.ColorModeText, depth, channels);

            Bitmap extracted = ExtractPsdResourceThumbnail(data);
            if (extracted == null)
            {
                extracted = ExtractXmpThumbnail(data);
            }

            if (extracted != null)
            {
                try
                {
                    info.PreviewBitmap = ResizeBitmapProportional(extracted, targetWidth, targetHeight);
                }
                finally
                {
                    extracted.Dispose();
                }
            }
            else
            {
                info.PreviewBitmap = RenderFallbackCard(
                    targetWidth,
                    targetHeight,
                    info.FormatBadge,
                    info.DimensionsText,
                    Color.FromArgb(15, 23, 42),
                    Color.FromArgb(59, 130, 246));
            }

            return info;
        }

        private static Bitmap ExtractPsdResourceThumbnail(byte[] data)
        {
            try
            {
                int pos = 26;
                if (pos + 4 > data.Length) return null;
                int colorModeLen = ReadInt32BE(data, pos);
                pos += 4 + Math.Max(0, colorModeLen);
                if (pos + 4 > data.Length) return null;

                int resourcesLen = ReadInt32BE(data, pos);
                pos += 4;
                int resourcesEnd = Math.Min(data.Length, pos + Math.Max(0, resourcesLen));

                while (pos + 12 <= resourcesEnd)
                {
                    if (data[pos] != 0x38 || data[pos + 1] != 0x42 || data[pos + 2] != 0x49 || data[pos + 3] != 0x4D)
                    {
                        break;
                    }
                    pos += 4;
                    ushort resourceId = ReadUInt16BE(data, pos);
                    pos += 2;

                    int nameLen = data[pos];
                    pos += 1 + nameLen;
                    if (((1 + nameLen) % 2) != 0) pos++;

                    if (pos + 4 > resourcesEnd) break;
                    int dataLen = ReadInt32BE(data, pos);
                    pos += 4;

                    if ((resourceId == 1036 || resourceId == 1033) && dataLen > 28 && pos + dataLen <= resourcesEnd)
                    {
                        int format = ReadInt32BE(data, pos);
                        if (format == 1) // kJpegRGB
                        {
                            int jpegLen = dataLen - 28;
                            using (MemoryStream ms = new MemoryStream(data, pos + 28, jpegLen, false))
                            using (Image img = Image.FromStream(ms, false, false))
                            {
                                return new Bitmap(img);
                            }
                        }
                    }

                    pos += Math.Max(0, dataLen);
                    if ((dataLen % 2) != 0) pos++;
                }
            }
            catch
            {
                // Ignore corrupt resource block and allow fallback
            }
            return null;
        }

        private static DecodedDesignInfo DecodeVectorDocument(byte[] data, long totalLength, string badge, int targetWidth, int targetHeight)
        {
            DecodedDesignInfo info = new DecodedDesignInfo();
            info.StreamLength = totalLength;
            info.FormatBadge = badge;
            info.ColorModeText = "Vector";

            int probeLen = Math.Min(data.Length, HeaderProbeBytes);
            string text = Encoding.GetEncoding("ISO-8859-1").GetString(data, 0, probeLen);

            if (text.IndexOf("CMYK", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                info.ColorModeText = "CMYK";
            }
            else if (text.IndexOf("RGB", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                info.ColorModeText = "RGB";
            }

            int width = 0;
            int height = 0;
            Match mediaBox = Regex.Match(text, @"/MediaBox\s*\[\s*([\d.\-]+)\s+([\d.\-]+)\s+([\d.\-]+)\s+([\d.\-]+)\s*\]");
            Match bbox = Regex.Match(text, @"%%(?:HiRes)?BoundingBox:\s*([\d.\-]+)\s+([\d.\-]+)\s+([\d.\-]+)\s+([\d.\-]+)");

            if (mediaBox.Success)
            {
                double x1, y1, x2, y2;
                if (double.TryParse(mediaBox.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out x1) &&
                    double.TryParse(mediaBox.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out y1) &&
                    double.TryParse(mediaBox.Groups[3].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out x2) &&
                    double.TryParse(mediaBox.Groups[4].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out y2))
                {
                    width = Math.Max(1, (int)Math.Round(Math.Abs(x2 - x1)));
                    height = Math.Max(1, (int)Math.Round(Math.Abs(y2 - y1)));
                }
            }
            else if (bbox.Success)
            {
                double x1, y1, x2, y2;
                if (double.TryParse(bbox.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out x1) &&
                    double.TryParse(bbox.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out y1) &&
                    double.TryParse(bbox.Groups[3].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out x2) &&
                    double.TryParse(bbox.Groups[4].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out y2))
                {
                    width = Math.Max(1, (int)Math.Round(Math.Abs(x2 - x1)));
                    height = Math.Max(1, (int)Math.Round(Math.Abs(y2 - y1)));
                }
            }

            if (width > 0 && height > 0)
            {
                info.DimensionsText = string.Format(CultureInfo.InvariantCulture, "{0} x {1} pt", width, height);
            }
            else
            {
                info.DimensionsText = "Vector Document";
            }
            info.DetailsText = string.Format(CultureInfo.InvariantCulture, "{0} | {1}", badge, info.ColorModeText);

            Bitmap extracted = ExtractXmpThumbnail(data);
            if (extracted == null)
            {
                extracted = ExtractEmbeddedJpegStream(data);
            }
            if (extracted == null)
            {
                extracted = ExtractPostScriptAsciiPreview(text);
            }

            if (extracted != null)
            {
                try
                {
                    info.PreviewBitmap = ResizeBitmapProportional(extracted, targetWidth, targetHeight);
                }
                finally
                {
                    extracted.Dispose();
                }
            }
            else
            {
                Color accent = badge == "Ai"
                    ? Color.FromArgb(245, 158, 11)
                    : (badge == "PDF" ? Color.FromArgb(225, 29, 72) : Color.FromArgb(16, 185, 129));
                info.PreviewBitmap = RenderFallbackCard(
                    targetWidth,
                    targetHeight,
                    badge,
                    info.DimensionsText,
                    Color.FromArgb(24, 24, 27),
                    accent);
            }

            return info;
        }

        private static DecodedDesignInfo DecodeDosEps(byte[] data, long totalLength, int targetWidth, int targetHeight)
        {
            DecodedDesignInfo info = new DecodedDesignInfo();
            info.StreamLength = totalLength;
            info.FormatBadge = "EPS";
            info.ColorModeText = "CMYK / Vector";
            info.DimensionsText = "Binary EPS";
            info.DetailsText = "DOS Binary EPS";

            try
            {
                uint tiffOffset = BitConverter.ToUInt32(data, 20);
                uint tiffLength = BitConverter.ToUInt32(data, 24);
                if (tiffLength > 16 && tiffOffset + tiffLength <= data.Length)
                {
                    using (MemoryStream ms = new MemoryStream(data, (int)tiffOffset, (int)tiffLength, false))
                    using (Image img = Image.FromStream(ms, false, false))
                    {
                        info.DimensionsText = string.Format(CultureInfo.InvariantCulture, "{0} x {1} px", img.Width, img.Height);
                        info.PreviewBitmap = ResizeBitmapProportional(img, targetWidth, targetHeight);
                        return info;
                    }
                }
            }
            catch
            {
                // Fallback below
            }

            info.PreviewBitmap = RenderFallbackCard(
                targetWidth,
                targetHeight,
                "EPS",
                info.DimensionsText,
                Color.FromArgb(24, 24, 27),
                Color.FromArgb(16, 185, 129));
            return info;
        }

        private static DecodedDesignInfo DecodeSvg(byte[] data, long totalLength, int targetWidth, int targetHeight)
        {
            DecodedDesignInfo info = new DecodedDesignInfo();
            info.StreamLength = totalLength;
            info.FormatBadge = "SVG";
            info.ColorModeText = "RGB Vector";
            info.HasAlpha = true;

            int probeLen = Math.Min(data.Length, 256 * 1024);
            string svg = Encoding.UTF8.GetString(data, 0, probeLen);

            double vbX = 0, vbY = 0, vbW = 0, vbH = 0;
            Match vb = Regex.Match(svg, @"viewBox\s*=\s*[""']\s*([\d.\-]+)[\s,]+([\d.\-]+)[\s,]+([\d.\-]+)[\s,]+([\d.\-]+)\s*[""']", RegexOptions.IgnoreCase);
            if (vb.Success)
            {
                double.TryParse(vb.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out vbX);
                double.TryParse(vb.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out vbY);
                double.TryParse(vb.Groups[3].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out vbW);
                double.TryParse(vb.Groups[4].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out vbH);
            }
            else
            {
                // No viewBox: fall back to the root <svg width/height> attributes so
                // the drawing is scaled/centered correctly instead of a 512x512 box.
                Match wm = Regex.Match(svg, @"<svg\b[^>]*?\bwidth\s*=\s*[""']\s*([\d.]+)\s*(?:px)?\s*[""']", RegexOptions.IgnoreCase);
                Match hm = Regex.Match(svg, @"<svg\b[^>]*?\bheight\s*=\s*[""']\s*([\d.]+)\s*(?:px)?\s*[""']", RegexOptions.IgnoreCase);
                if (wm.Success)
                {
                    double.TryParse(wm.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out vbW);
                }
                if (hm.Success)
                {
                    double.TryParse(hm.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out vbH);
                }
            }
            if (vbW <= 0) vbW = 512;
            if (vbH <= 0) vbH = 512;

            info.DimensionsText = string.Format(CultureInfo.InvariantCulture, "{0} x {1} px", Math.Round(vbW), Math.Round(vbH));
            info.DetailsText = "SVG Vector Document";

            // Render safe lightweight SVG primitive preview without executing scripts
            Bitmap bmp = new Bitmap(Math.Max(64, targetWidth), Math.Max(64, targetHeight), PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                float pad = Math.Max(8f, targetWidth * 0.06f);
                float availW = Math.Max(16f, bmp.Width - pad * 2f);
                float availH = Math.Max(16f, bmp.Height - pad * 2f);
                float scale = (float)Math.Min(availW / Math.Max(1.0, vbW), availH / Math.Max(1.0, vbH));
                float offsetX = (bmp.Width - (float)vbW * scale) / 2f - (float)vbX * scale;
                float offsetY = (bmp.Height - (float)vbH * scale) / 2f - (float)vbY * scale;

                g.TranslateTransform(offsetX, offsetY);
                g.ScaleTransform(scale, scale);

                int drawnShapes = 0;
                MatchCollection shapes = Regex.Matches(svg, @"<(rect|circle|ellipse)\b([^>]*)>", RegexOptions.IgnoreCase);
                foreach (Match shape in shapes)
                {
                    if (drawnShapes > 120) break;
                    string tag = shape.Groups[1].Value.ToLowerInvariant();
                    string attrs = shape.Groups[2].Value;
                    Color fillColor = ParseSvgColor(GetAttr(attrs, "fill"), Color.FromArgb(59, 130, 246));
                    Color strokeColor = ParseSvgColor(GetAttr(attrs, "stroke"), Color.Transparent);

                    if (tag == "rect")
                    {
                        float x = ParseFloatAttr(attrs, "x", 0f);
                        float y = ParseFloatAttr(attrs, "y", 0f);
                        float w = ParseFloatAttr(attrs, "width", 0f);
                        float h = ParseFloatAttr(attrs, "height", 0f);
                        if (w > 0 && h > 0)
                        {
                            if (fillColor.A > 0)
                            {
                                using (SolidBrush b = new SolidBrush(fillColor))
                                {
                                    g.FillRectangle(b, x, y, w, h);
                                }
                            }
                            if (strokeColor.A > 0)
                            {
                                using (Pen p = new Pen(strokeColor, ParseFloatAttr(attrs, "stroke-width", 1f)))
                                {
                                    g.DrawRectangle(p, x, y, w, h);
                                }
                            }
                            drawnShapes++;
                        }
                    }
                    else if (tag == "circle")
                    {
                        float cx = ParseFloatAttr(attrs, "cx", 0f);
                        float cy = ParseFloatAttr(attrs, "cy", 0f);
                        float r = ParseFloatAttr(attrs, "r", 0f);
                        if (r > 0)
                        {
                            if (fillColor.A > 0)
                            {
                                using (SolidBrush b = new SolidBrush(fillColor))
                                {
                                    g.FillEllipse(b, cx - r, cy - r, r * 2f, r * 2f);
                                }
                            }
                            if (strokeColor.A > 0)
                            {
                                using (Pen p = new Pen(strokeColor, ParseFloatAttr(attrs, "stroke-width", 1f)))
                                {
                                    g.DrawEllipse(p, cx - r, cy - r, r * 2f, r * 2f);
                                }
                            }
                            drawnShapes++;
                        }
                    }
                    else if (tag == "ellipse")
                    {
                        float cx = ParseFloatAttr(attrs, "cx", 0f);
                        float cy = ParseFloatAttr(attrs, "cy", 0f);
                        float rx = ParseFloatAttr(attrs, "rx", 0f);
                        float ry = ParseFloatAttr(attrs, "ry", 0f);
                        if (rx > 0 && ry > 0)
                        {
                            if (fillColor.A > 0)
                            {
                                using (SolidBrush b = new SolidBrush(fillColor))
                                {
                                    g.FillEllipse(b, cx - rx, cy - ry, rx * 2f, ry * 2f);
                                }
                            }
                            drawnShapes++;
                        }
                    }
                }

                if (drawnShapes == 0)
                {
                    g.ResetTransform();
                    bmp.Dispose();
                    bmp = RenderFallbackCard(
                        targetWidth,
                        targetHeight,
                        "SVG",
                        info.DimensionsText,
                        Color.FromArgb(15, 23, 42),
                        Color.FromArgb(16, 185, 129));
                }
            }

            info.PreviewBitmap = bmp;
            return info;
        }

        private static DecodedDesignInfo DecodeWebp(byte[] data, long totalLength, int targetWidth, int targetHeight)
        {
            DecodedDesignInfo info = new DecodedDesignInfo();
            info.StreamLength = totalLength;
            info.FormatBadge = "WEBP";
            info.ColorModeText = "RGB";
            info.HasAlpha = true;

            try
            {
                using (MemoryStream ms = new MemoryStream(data, false))
                using (Image img = Image.FromStream(ms, false, false))
                {
                    info.DimensionsText = string.Format(CultureInfo.InvariantCulture, "{0} x {1} px", img.Width, img.Height);
                    info.DetailsText = "WEBP Image";
                    info.PreviewBitmap = ResizeBitmapProportional(img, targetWidth, targetHeight);
                    return info;
                }
            }
            catch
            {
                // Parse VP8X/VP8/VP8L header dimensions when GDI+ WebP codec is unavailable
                int w = 0, h = 0;
                if (data.Length >= 30 && data[12] == 'V' && data[13] == 'P' && data[14] == '8' && data[15] == 'X')
                {
                    w = 1 + (data[24] | (data[25] << 8) | (data[26] << 16));
                    h = 1 + (data[27] | (data[28] << 8) | (data[29] << 16));
                }
                else if (data.Length >= 30 && data[12] == 'V' && data[13] == 'P' && data[14] == '8' && data[15] == ' ')
                {
                    w = (data[26] | (data[27] << 8)) & 0x3FFF;
                    h = (data[28] | (data[29] << 8)) & 0x3FFF;
                }

                info.DimensionsText = w > 0 ? string.Format(CultureInfo.InvariantCulture, "{0} x {1} px", w, h) : "WEBP";
                info.DetailsText = "WEBP Media Container";
                info.PreviewBitmap = RenderFallbackCard(
                    targetWidth,
                    targetHeight,
                    "WEBP",
                    info.DimensionsText,
                    Color.FromArgb(15, 23, 42),
                    Color.FromArgb(20, 184, 166));
                return info;
            }
        }

        private static DecodedDesignInfo DecodeStandardRaster(byte[] data, long totalLength, string badge, bool hasAlpha, int targetWidth, int targetHeight)
        {
            DecodedDesignInfo info = new DecodedDesignInfo();
            info.StreamLength = totalLength;
            info.FormatBadge = badge;
            info.ColorModeText = "RGB";
            info.HasAlpha = hasAlpha;

            try
            {
                using (MemoryStream ms = new MemoryStream(data, false))
                using (Image img = Image.FromStream(ms, false, false))
                {
                    info.DimensionsText = string.Format(CultureInfo.InvariantCulture, "{0} x {1} px", img.Width, img.Height);
                    info.DetailsText = string.Format(CultureInfo.InvariantCulture, "{0} | {1} DPI", badge, Math.Round(img.HorizontalResolution));
                    info.PreviewBitmap = ResizeBitmapProportional(img, targetWidth, targetHeight);
                    return info;
                }
            }
            catch
            {
                if (string.IsNullOrEmpty(info.DimensionsText))
                {
                    info.DimensionsText = "Unknown";
                }
                info.DetailsText = badge + " (unreadable)";
                info.PreviewBitmap = RenderFallbackCard(
                    targetWidth,
                    targetHeight,
                    badge,
                    info.DimensionsText,
                    Color.FromArgb(30, 41, 59),
                    Color.FromArgb(56, 189, 248));
                return info;
            }
        }

        private static Bitmap ExtractXmpThumbnail(byte[] data)
        {
            try
            {
                int probeLen = Math.Min(data.Length, HeaderProbeBytes);
                string text = Encoding.GetEncoding("ISO-8859-1").GetString(data, 0, probeLen);
                Match match = Regex.Match(text, @"<xmpGImg:image>([\s\S]*?)</xmpGImg:image>", RegexOptions.IgnoreCase);
                if (!match.Success)
                {
                    match = Regex.Match(text, @"<xapGImg:image>([\s\S]*?)</xapGImg:image>", RegexOptions.IgnoreCase);
                }
                if (!match.Success) return null;

                string b64 = match.Groups[1].Value.Replace("&#xA;", "").Replace("&#10;", "");
                b64 = Regex.Replace(b64, @"\s+", "");
                if (b64.Length < 64) return null;

                byte[] jpeg = Convert.FromBase64String(b64);
                using (MemoryStream ms = new MemoryStream(jpeg, false))
                using (Image img = Image.FromStream(ms, false, false))
                {
                    return new Bitmap(img);
                }
            }
            catch
            {
                return null;
            }
        }

        private static Bitmap ExtractEmbeddedJpegStream(byte[] data)
        {
            try
            {
                int limit = Math.Min(data.Length - 4, 8 * 1024 * 1024);
                for (int i = 0; i < limit; i++)
                {
                    if (data[i] == 0xFF && data[i + 1] == 0xD8 && data[i + 2] == 0xFF)
                    {
                        for (int j = i + 32; j < Math.Min(data.Length - 1, i + 2 * 1024 * 1024); j++)
                        {
                            if (data[j] == 0xFF && data[j + 1] == 0xD9)
                            {
                                int len = (j + 2) - i;
                                if (len > 512)
                                {
                                    try
                                    {
                                        using (MemoryStream ms = new MemoryStream(data, i, len, false))
                                        using (Image img = Image.FromStream(ms, false, false))
                                        {
                                            if (img.Width >= 32 && img.Height >= 32)
                                            {
                                                return new Bitmap(img);
                                            }
                                        }
                                    }
                                    catch
                                    {
                                        // Continue scanning for valid JPEG
                                    }
                                }
                                break;
                            }
                        }
                    }
                }
            }
            catch
            {
                // Safe fallback
            }
            return null;
        }

        private static Bitmap ExtractPostScriptAsciiPreview(string text)
        {
            try
            {
                Match m = Regex.Match(text, @"%%BeginPreview:\s*(\d+)\s+(\d+)\s+(\d+)\s+(\d+)");
                if (!m.Success) return null;
                int w = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                int h = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                int depth = int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
                if (w <= 0 || h <= 0 || w > 1024 || h > 1024 || depth != 1) return null;

                int start = m.Index + m.Length;
                int end = text.IndexOf("%%EndPreview", start, StringComparison.Ordinal);
                if (end < 0) return null;

                string hex = Regex.Replace(text.Substring(start, end - start), @"[^0-9a-fA-F]", "");
                int rowBytes = (w + 7) / 8;
                if (hex.Length < rowBytes * h * 2) return null;

                Bitmap bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
                for (int y = 0; y < h; y++)
                {
                    for (int xb = 0; xb < rowBytes; xb++)
                    {
                        byte b = byte.Parse(hex.Substring((y * rowBytes + xb) * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                        for (int bit = 0; bit < 8; bit++)
                        {
                            int x = xb * 8 + bit;
                            if (x >= w) break;
                            bool black = (b & (0x80 >> bit)) != 0;
                            bmp.SetPixel(x, y, black ? Color.FromArgb(15, 23, 42) : Color.White);
                        }
                    }
                }
                return bmp;
            }
            catch
            {
                return null;
            }
        }

        private static Bitmap ResizeBitmapProportional(Image source, int maxWidth, int maxHeight)
        {
            int targetW = Math.Max(32, maxWidth);
            int targetH = Math.Max(32, maxHeight);
            double ratio = Math.Min((double)targetW / Math.Max(1, source.Width), (double)targetH / Math.Max(1, source.Height));
            int outW = Math.Max(1, (int)Math.Round(source.Width * ratio));
            int outH = Math.Max(1, (int)Math.Round(source.Height * ratio));

            Bitmap dest = new Bitmap(outW, outH, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(dest))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.Transparent);
                g.DrawImage(source, 0, 0, outW, outH);
            }
            return dest;
        }

        private static readonly object FontCacheLock = new object();
        private static readonly Dictionary<float, Font> CardFontCache = new Dictionary<float, Font>();

        /// <summary>
        /// Cards are rendered for every uncached file, so reuse a small bounded set of
        /// Segoe UI fonts instead of constructing (and leaking) new ones each time.
        /// </summary>
        private static Font GetCardFont(float pixelSize, FontStyle style)
        {
            lock (FontCacheLock)
            {
                float key = pixelSize + (int)style * 100000f;
                Font font;
                if (!CardFontCache.TryGetValue(key, out font))
                {
                    font = new Font("Segoe UI", pixelSize, style, GraphicsUnit.Pixel);
                    CardFontCache[key] = font;
                }
                return font;
            }
        }

        private static Bitmap RenderFallbackCard(int width, int height, string badge, string subtitle, Color bg, Color accent)
        {
            _cardRendered = true;
            int w = Math.Max(128, Math.Min(512, width));
            int h = Math.Max(128, Math.Min(512, height));
            Bitmap bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(bg);

                int border = Math.Max(4, w / 24);
                using (Pen borderPen = new Pen(accent, Math.Max(2f, w / 64f)))
                {
                    g.DrawRectangle(borderPen, border, border, w - border * 2, h - border * 2);
                }

                Font titleFont = GetCardFont(Math.Max(14f, w * 0.22f), FontStyle.Bold);
                Font subFont = GetCardFont(Math.Max(9f, w * 0.068f), FontStyle.Regular);
                using (SolidBrush accentBrush = new SolidBrush(accent))
                using (SolidBrush subBrush = new SolidBrush(Color.FromArgb(203, 213, 225)))
                using (StringFormat sf = new StringFormat())
                {
                    sf.Alignment = StringAlignment.Center;
                    sf.LineAlignment = StringAlignment.Center;
                    g.DrawString(badge, titleFont, accentBrush, new RectangleF(0, h * 0.20f, w, h * 0.42f), sf);
                    if (!string.IsNullOrEmpty(subtitle))
                    {
                        g.DrawString(subtitle, subFont, subBrush, new RectangleF(8, h * 0.65f, w - 16, h * 0.22f), sf);
                    }
                }
            }
            return bmp;
        }

        private static string GetAttr(string attrs, string name)
        {
            Match m = Regex.Match(attrs, name + @"\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value.Trim() : "";
        }

        private static float ParseFloatAttr(string attrs, string name, float defaultVal)
        {
            string val = GetAttr(attrs, name);
            if (string.IsNullOrEmpty(val)) return defaultVal;
            val = Regex.Replace(val, @"[^0-9.\-]", "");
            float parsed;
            return float.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed) ? parsed : defaultVal;
        }

        private static Color ParseSvgColor(string raw, Color fallback)
        {
            if (string.IsNullOrEmpty(raw)) return fallback;
            if (string.Equals(raw, "none", StringComparison.OrdinalIgnoreCase)) return Color.Transparent;
            try
            {
                return ColorTranslator.FromHtml(raw);
            }
            catch
            {
                return fallback;
            }
        }

        private const int ManualDecodeMaxBytes = 24 * 1024 * 1024; // manual pixel decoders bail to a card beyond this
        private const int MaxDecodePixels = 16 * 1024 * 1024;      // ~64 MB bitmap guard

        private static ushort ReadUInt16LE(byte[] d, int o)
        {
            return (ushort)(d[o] | (d[o + 1] << 8));
        }

        private static uint ReadUInt32BE(byte[] d, int o)
        {
            return (uint)((d[o] << 24) | (d[o + 1] << 16) | (d[o + 2] << 8) | d[o + 3]);
        }

        private static uint ReadUInt32LE(byte[] d, int o)
        {
            return (uint)(d[o] | (d[o + 1] << 8) | (d[o + 2] << 16) | (d[o + 3] << 24));
        }

        private static int IndexOfToken(byte[] data, string token, int start, int end)
        {
            if (data == null || token.Length == 0) return -1;
            end = Math.Min(end, data.Length - token.Length);
            byte first = (byte)token[0];
            for (int i = start; i <= end; i++)
            {
                if (data[i] != first) continue;
                bool match = true;
                for (int j = 1; j < token.Length; j++)
                {
                    if (data[i + j] != (byte)token[j]) { match = false; break; }
                }
                if (match) return i;
            }
            return -1;
        }

        private static bool IsAllZero(byte[] data)
        {
            for (int i = 0; i < data.Length; i++)
            {
                if (data[i] != 0) return false;
            }
            return true;
        }

        private static string FormatDuration(double seconds)
        {
            if (seconds <= 0 || double.IsNaN(seconds) || double.IsInfinity(seconds)) return "";
            TimeSpan t = TimeSpan.FromSeconds(seconds);
            if (t.TotalHours >= 1) return string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}:{2:00}", (int)t.TotalHours, t.Minutes, t.Seconds);
            return string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}", (int)t.TotalMinutes, t.Seconds);
        }

        /// <summary>
        /// AVI video: dims + frame count/fps from the "avih" main header inside LIST hdrl.
        /// </summary>
        private static DecodedDesignInfo DecodeAvi(byte[] data, long totalLength, int targetWidth, int targetHeight)
        {
            DecodedDesignInfo info = new DecodedDesignInfo();
            info.StreamLength = totalLength;
            info.FormatBadge = "AVI";
            info.ColorModeText = "Video";
            info.HasAlpha = false;

            int w = 0, h = 0;
            double fps = 0, seconds = 0;
            int avih = IndexOfToken(data, "avih", 0, Math.Min(data.Length - 4, 256 * 1024));
            if (avih >= 0 && avih + 8 + 56 <= data.Length)
            {
                int s = avih + 8; // skip type + size
                uint microSecPerFrame = ReadUInt32LE(data, s);
                uint totalFrames = ReadUInt32LE(data, s + 16);
                w = (int)ReadUInt32LE(data, s + 32);
                h = (int)ReadUInt32LE(data, s + 36);
                if (microSecPerFrame > 0)
                {
                    fps = 1000000.0 / microSecPerFrame;
                    seconds = totalFrames * microSecPerFrame / 1000000.0;
                }
            }

            info.DimensionsText = (w > 0 && h > 0)
                ? string.Format(CultureInfo.InvariantCulture, "{0} x {1} px", w, h)
                : "AVI Video";
            string details = "AVI Video";
            if (fps > 0) details += string.Format(CultureInfo.InvariantCulture, " | {0:0.##} fps", fps);
            string dur = FormatDuration(seconds);
            if (dur.Length > 0) details += " | " + dur;
            info.DetailsText = details;
            info.PreviewBitmap = RenderFallbackCard(targetWidth, targetHeight, "AVI", info.DimensionsText,
                Color.FromArgb(15, 23, 42), Color.FromArgb(244, 63, 94));
            return info;
        }

        /// <summary>
        /// WAVE audio: format, channels, sample rate, bit depth and duration from fmt + data chunks.
        /// </summary>
        private static DecodedDesignInfo DecodeWave(byte[] data, long totalLength, int targetWidth, int targetHeight)
        {
            DecodedDesignInfo info = new DecodedDesignInfo();
            info.StreamLength = totalLength;
            info.FormatBadge = "WAV";
            info.ColorModeText = "Audio";

            int channels = 0, bits = 0;
            uint rate = 0, byteRate = 0;
            int fmt = IndexOfToken(data, "fmt ", 0, Math.Min(data.Length - 4, 64 * 1024));
            if (fmt >= 0 && fmt + 8 + 16 <= data.Length)
            {
                int s = fmt + 8;
                channels = ReadUInt16LE(data, s + 2);
                rate = ReadUInt32LE(data, s + 4);
                byteRate = ReadUInt32LE(data, s + 8);
                bits = ReadUInt16LE(data, s + 14);
            }

            int dataSize = -1;
            int dataPos = IndexOfToken(data, "data", 0, Math.Min(data.Length - 4, 1024 * 1024));
            if (dataPos >= 0 && dataPos + 8 <= data.Length)
            {
                dataSize = (int)ReadUInt32LE(data, dataPos + 4);
            }

            info.DimensionsText = rate > 0
                ? string.Format(CultureInfo.InvariantCulture, "{0} Hz | {1}-bit", rate, bits)
                : "WAVE Audio";
            string details = "PCM Audio";
            if (channels > 0) details += string.Format(CultureInfo.InvariantCulture, " | {0} ch", channels);
            if (byteRate > 0 && dataSize > 0)
            {
                string dur = FormatDuration(dataSize / (double)byteRate);
                if (dur.Length > 0) details += " | " + dur;
            }
            info.DetailsText = details;
            info.PreviewBitmap = RenderFallbackCard(targetWidth, targetHeight, "WAV", info.DimensionsText,
                Color.FromArgb(15, 23, 42), Color.FromArgb(167, 139, 250));
            return info;
        }

        /// <summary>
        /// Legacy OLE compound documents (.doc/.xls/.ppt/.pub/.vsd): identify the
        /// inner stream name in UTF-16 to pick an honest badge.
        /// </summary>
        private static DecodedDesignInfo DecodeOleCompound(byte[] data, long totalLength, int targetWidth, int targetHeight)
        {
            string badge = "OLE", label = "Legacy Office Document";
            Color accent = Color.FromArgb(59, 130, 246);
            int scan = Math.Min(data.Length, 1024 * 1024);
            string utf16 = Encoding.Unicode.GetString(data, 0, scan - (scan % 2));
            if (utf16.IndexOf("WordDocument", StringComparison.Ordinal) >= 0)
            {
                badge = "DOC"; label = "Word 97-2003 Document";
            }
            else if (utf16.IndexOf("Workbook", StringComparison.Ordinal) >= 0 || utf16.IndexOf("Book", StringComparison.Ordinal) >= 0)
            {
                badge = "XLS"; label = "Excel 97-2003 Workbook"; accent = Color.FromArgb(34, 197, 94);
            }
            else if (utf16.IndexOf("PowerPoint Document", StringComparison.Ordinal) >= 0)
            {
                badge = "PPT"; label = "PowerPoint 97-2003 Presentation"; accent = Color.FromArgb(249, 115, 22);
            }
            else if (utf16.IndexOf("VisioDocument", StringComparison.Ordinal) >= 0)
            {
                badge = "VSD"; label = "Visio Drawing"; accent = Color.FromArgb(167, 139, 250);
            }
            else if (utf16.IndexOf("Publisher", StringComparison.Ordinal) >= 0)
            {
                badge = "PUB"; label = "Publisher Document";
            }

            return RenderDesignCard(totalLength, badge, "Legacy Format", label,
                Color.FromArgb(30, 41, 59), accent, targetWidth, targetHeight);
        }

        /// <summary>
        /// 3D mesh/CAD exchange formats: real file info where cheap (counts/dims),
        /// otherwise an honest metadata card. Returns null when not a mesh format.
        /// </summary>
        private static DecodedDesignInfo TryDecodeMesh(byte[] data, long totalLength, int targetWidth, int targetHeight)
        {
            if (data.Length < 4) return null;
            int scan = Math.Min(data.Length, 256 * 1024);

            // COLLADA .dae - XML with root element COLLADA
            if (data[0] == (byte)'<' || data[0] == (byte)'?')
            {
                string head = Encoding.GetEncoding("ISO-8859-1").GetString(data, 0, Math.Min(scan, 4096));
                if (head.IndexOf("COLLADA", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return RenderDesignCard(totalLength, "DAE", "3D Scene", "COLLADA Exchange",
                        Color.FromArgb(30, 41, 59), Color.FromArgb(250, 204, 21), targetWidth, targetHeight);
                }
                // glTF as JSON text
                string trimmed = head.TrimStart();
                if (trimmed.StartsWith("{", StringComparison.Ordinal) && head.IndexOf("\"asset\"", StringComparison.Ordinal) >= 0)
                {
                    return GlftFromJson(data, totalLength, targetWidth, targetHeight);
                }
                return null;
            }

            // GLB container
            if (data.Length >= 12 && data[0] == (byte)'g' && data[1] == (byte)'l' && data[2] == (byte)'T' && data[3] == (byte)'F')
            {
                int jsonLen = 0;
                try { jsonLen = (int)ReadUInt32LE(data, 12); }
                catch { jsonLen = 0; }
                DecodedDesignInfo glb = RenderDesignCard(totalLength, "GLB", "3D Model", "glTF Binary Container",
                    Color.FromArgb(30, 41, 59), Color.FromArgb(250, 204, 21), targetWidth, targetHeight);
                if (jsonLen > 0 && jsonLen < data.Length) glb.DimensionsText = "glTF Binary Model";
                return glb;
            }

            // Wavefront OBJ - count vertices/faces from text
            {
                string objHead = Encoding.GetEncoding("ISO-8859-1").GetString(data, 0, scan);
                bool looksObj = objHead.IndexOf("\nv ", StringComparison.Ordinal) >= 0 ||
                                objHead.StartsWith("v ", StringComparison.Ordinal) ||
                                objHead.StartsWith("# ", StringComparison.Ordinal) || objHead.StartsWith("#\r", StringComparison.Ordinal) ||
                                objHead.StartsWith("#\n", StringComparison.Ordinal) || objHead.StartsWith("mtllib", StringComparison.Ordinal);
                if (looksObj && objHead.IndexOf("\nf ", StringComparison.Ordinal) + objHead.IndexOf("f ", StringComparison.Ordinal) >= 0)
                {
                    int verts = CountOccurrences(data, scan, "\nv ");
                    if (objHead.StartsWith("v ", StringComparison.Ordinal)) verts++;
                    int faces = CountOccurrences(data, scan, "\nf ");
                    DecodedDesignInfo obj = RenderDesignCard(totalLength, "OBJ", "3D Model", "Wavefront OBJ",
                        Color.FromArgb(30, 41, 59), Color.FromArgb(56, 189, 248), targetWidth, targetHeight);
                    if (verts > 0 || faces > 0)
                    {
                        obj.DimensionsText = string.Format(CultureInfo.InvariantCulture, "{0} vertices | {1} faces", verts, faces);
                    }
                    return obj;
                }
                // Material library
                if (objHead.StartsWith("newmtl", StringComparison.Ordinal))
                {
                    return RenderDesignCard(totalLength, "MTL", "3D Materials", "Wavefront Material",
                        Color.FromArgb(30, 41, 59), Color.FromArgb(148, 163, 184), targetWidth, targetHeight);
                }
            }

            // STL: ASCII starts with "solid" + "facet"; binary has 80-byte header + uint32 count
            if (data.Length >= 84 && data[0] == (byte)'s' && data[1] == (byte)'o' && data[2] == (byte)'l' && data[3] == (byte)'i')
            {
                string stlHead = Encoding.GetEncoding("ISO-8859-1").GetString(data, 0, Math.Min(scan, 4096));
                if (stlHead.IndexOf("facet", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    int tris = CountOccurrences(data, scan, "facet normal");
                    DecodedDesignInfo stl = RenderDesignCard(totalLength, "STL", "3D Mesh", "STL ASCII Model",
                        Color.FromArgb(30, 41, 59), Color.FromArgb(56, 189, 248), targetWidth, targetHeight);
                    if (tris > 0) stl.DimensionsText = string.Format(CultureInfo.InvariantCulture, "{0} triangles", tris);
                    return stl;
                }
            }
            if (data.Length >= 84)
            {
                uint triCount = ReadUInt32LE(data, 80);
                long expected = 84L + triCount * 50L;
                if (triCount > 0 && (expected == totalLength || expected == data.Length))
                {
                    DecodedDesignInfo sb = RenderDesignCard(totalLength, "STL", "3D Mesh", "STL Binary Model",
                        Color.FromArgb(30, 41, 59), Color.FromArgb(56, 189, 248), targetWidth, targetHeight);
                    sb.DimensionsText = string.Format(CultureInfo.InvariantCulture, "{0} triangles", triCount);
                    return sb;
                }
            }

            // PLY - Stanford polygon format
            if (data.Length >= 3 && data[0] == (byte)'p' && data[1] == (byte)'l' && data[2] == (byte)'y')
            {
                string plyHead = Encoding.GetEncoding("ISO-8859-1").GetString(data, 0, Math.Min(scan, 8192));
                bool binary = plyHead.IndexOf("binary", StringComparison.OrdinalIgnoreCase) >= 0;
                DecodedDesignInfo ply = RenderDesignCard(totalLength, "PLY", "3D Mesh", binary ? "PLY Binary Mesh" : "PLY ASCII Mesh",
                    Color.FromArgb(30, 41, 59), Color.FromArgb(56, 189, 248), targetWidth, targetHeight);
                return ply;
            }

            // FBX
            if (data.Length >= 20 && data[0] == (byte)'K' && data[1] == (byte)'a' && data[2] == (byte)'y' && data[3] == (byte)'d')
            {
                return RenderDesignCard(totalLength, "FBX", "3D Model", "Autodesk FBX",
                    Color.FromArgb(30, 41, 59), Color.FromArgb(250, 204, 21), targetWidth, targetHeight);
            }
            if (data.Length >= 16 && data[0] == (byte)'N' && data[1] == (byte)'D' && data[2] == (byte)'O' && data[3] == (byte)'C')
            {
                return RenderDesignCard(totalLength, "NDO", "3D Model", "Modo Scene",
                    Color.FromArgb(30, 41, 59), Color.FromArgb(250, 204, 21), targetWidth, targetHeight);
            }

            // 3DS - magic 0x4D4D
            if (data.Length >= 6 && data[0] == 0x4D && data[1] == 0x4D)
            {
                uint chunkLen = ReadUInt32LE(data, 2);
                if (chunkLen >= 6 && (totalLength <= 0 || chunkLen <= totalLength + 64))
                {
                    return RenderDesignCard(totalLength, "3DS", "3D Scene", "3D Studio Max Scene",
                        Color.FromArgb(30, 41, 59), Color.FromArgb(250, 204, 21), targetWidth, targetHeight);
                }
            }

            // Blender - "BLENDER_vNNN"
            if (data.Length >= 7 && data[0] == (byte)'B' && data[1] == (byte)'L' && data[2] == (byte)'E' && data[3] == (byte)'N')
            {
                return RenderDesignCard(totalLength, "BLEND", "3D Scene", "Blender Document",
                    Color.FromArgb(30, 41, 59), Color.FromArgb(249, 115, 22), targetWidth, targetHeight);
            }

            return null;
        }

        private static int CountOccurrences(byte[] data, int scan, string token)
        {
            int count = 0;
            int idx = 0;
            while (idx < scan)
            {
                int found = IndexOfToken(data, token, idx, scan);
                if (found < 0) break;
                count++;
                idx = found + token.Length;
            }
            return count;
        }

        private static DecodedDesignInfo GlftFromJson(byte[] data, long totalLength, int targetWidth, int targetHeight)
        {
            DecodedDesignInfo info = RenderDesignCard(totalLength, "GLTF", "3D Model", "glTF Scene",
                Color.FromArgb(30, 41, 59), Color.FromArgb(250, 204, 21), targetWidth, targetHeight);
            string jsonHead = Encoding.GetEncoding("ISO-8859-1").GetString(data, 0, Math.Min(data.Length, 65536));
            int meshes = CountOccurrences(data, Math.Min(data.Length, 65536), "\"meshes\"");
            if (meshes > 0)
            {
                info.DimensionsText = string.Format(CultureInfo.InvariantCulture, "{0} mesh entries", meshes);
            }
            return info;
        }

        /// <summary>
        /// Classic rasters that GDI+ cannot read on Windows: TGA, PCX, PNM (PBM/PGM/PPM),
        /// DDS (uncompressed + DXT1/DXT5) and QOI are decoded manually; oversized files
        /// fall back to an honest metadata card parsed from the header.
        /// Returns null when the data matches none of these formats.
        /// </summary>
        private static DecodedDesignInfo TryDecodeClassicRaster(byte[] data, long totalLength, int targetWidth, int targetHeight)
        {
            // --- PNM family (P1..P6) ---
            if (data.Length >= 3 && data[0] == (byte)'P' && data[1] >= '1' && data[1] <= '6' &&
                (data[2] == ' ' || data[2] == '\t' || data[2] == '\r' || data[2] == '\n' || data[2] == '#'))
            {
                return DecodePnm(data, totalLength, targetWidth, targetHeight);
            }

            // --- QOI ("qoif") ---
            if (data.Length >= 14 && data[0] == (byte)'q' && data[1] == (byte)'o' && data[2] == (byte)'i' && data[3] == (byte)'f')
            {
                int qw = (int)ReadUInt32BE(data, 4);
                int qh = (int)ReadUInt32BE(data, 8);
                if (qw > 0 && qh > 0 && qw * (long)qh <= MaxDecodePixels && data.Length <= ManualDecodeMaxBytes)
                {
                    Bitmap qb = DecodeQoiPixels(data, qw, qh);
                    if (qb != null)
                    {
                        DecodedDesignInfo qi = new DecodedDesignInfo();
                        qi.StreamLength = totalLength;
                        qi.FormatBadge = "QOI";
                        qi.ColorModeText = "RGB";
                        qi.HasAlpha = data[12] == 4;
                        qi.DimensionsText = string.Format(CultureInfo.InvariantCulture, "{0} x {1} px", qw, qh);
                        qi.DetailsText = "QOI Quite OK Image";
                        qi.PreviewBitmap = ResizeBitmapProportional(qb, targetWidth, targetHeight);
                        qb.Dispose();
                        return qi;
                    }
                }
                return RenderDesignCard(totalLength, "QOI", (qw > 0 && qh > 0) ? string.Format(CultureInfo.InvariantCulture, "{0} x {1} px", qw, qh) : "Image",
                    data.Length > ManualDecodeMaxBytes ? "QOI Image (large - metadata only)" : "QOI Quite OK Image",
                    Color.FromArgb(30, 41, 59), Color.FromArgb(56, 189, 248), targetWidth, targetHeight);
            }

            // --- DDS ("DDS ") ---
            if (data.Length >= 128 && data[0] == (byte)'D' && data[1] == (byte)'D' && data[2] == (byte)'S' && data[3] == (byte)' ')
            {
                return DecodeDds(data, totalLength, targetWidth, targetHeight);
            }

            // --- PCX (0x0A manufacturer + version <= 5 + encoding <= 1) ---
            if (data.Length >= 128 && data[0] == 0x0A && data[1] <= 5 && data[2] <= 1 &&
                (data[3] == 1 || data[3] == 2 || data[3] == 4 || data[3] == 8))
            {
                return DecodePcx(data, totalLength, targetWidth, targetHeight);
            }

            // --- TGA: no magic number; validate the 18-byte header strictly ---
            if (data.Length >= 18)
            {
                byte idLen = data[0], cmapType = data[1], imgType = data[2];
                bool typeOk = imgType == 1 || imgType == 2 || imgType == 3 || imgType == 9 || imgType == 10 || imgType == 11;
                bool cmapOk = cmapType <= 1;
                int bpp = data[16];
                bool bppOk = bpp == 8 || bpp == 15 || bpp == 16 || bpp == 24 || bpp == 32;
                int tw = ReadUInt16LE(data, 12);
                int th = ReadUInt16LE(data, 14);
                if (typeOk && cmapOk && bppOk && tw > 0 && th > 0 && (imgType >= 9 || cmapType == 0 || imgType == 1))
                {
                    return DecodeTga(data, totalLength, targetWidth, targetHeight, tw, th, imgType, bpp, idLen, cmapType);
                }
            }

            return null;
        }

        /// <summary>PBM/PGM/PPM (ascii P1-P3 and binary P4-P6) decoder.</summary>
        private static DecodedDesignInfo DecodePnm(byte[] data, long totalLength, int targetWidth, int targetHeight)
        {
            DecodedDesignInfo info = new DecodedDesignInfo();
            info.StreamLength = totalLength;
            char kind = (char)data[1];
            string badge = kind <= '3' ? (kind == '1' ? "PBM" : (kind == '2' ? "PGM" : "PPM")) : (kind == '4' ? "PBM" : (kind == '5' ? "PGM" : "PPM"));
            info.FormatBadge = badge;
            info.ColorModeText = (kind == '1' || kind == '4') ? "Bitmap" : ((kind == '2' || kind == '5') ? "Gray" : "RGB");

            // Parse header tokens (width, height, optional maxval) with comment skipping
            int pos = 2;
            int width = PnmNextValue(data, ref pos);
            int height = PnmNextValue(data, ref pos);
            int maxval = 1;
            if (kind != '1' && kind != '4')
            {
                maxval = PnmNextValue(data, ref pos);
                if (maxval <= 0) maxval = 255;
            }

            info.DimensionsText = (width > 0 && height > 0)
                ? string.Format(CultureInfo.InvariantCulture, "{0} x {1} px", width, height)
                : "PNM Image";
            info.DetailsText = badge + " Portable Anymap";

            if (width > 0 && height > 0 && width * (long)height <= MaxDecodePixels && data.Length <= ManualDecodeMaxBytes)
            {
                Bitmap bmp = RenderPnmPixels(data, pos, width, height, maxval, kind);
                if (bmp != null)
                {
                    info.HasAlpha = false;
                    info.PreviewBitmap = ResizeBitmapProportional(bmp, targetWidth, targetHeight);
                    bmp.Dispose();
                    return info;
                }
            }

            if (width * (long)height > MaxDecodePixels || data.Length > ManualDecodeMaxBytes)
            {
                info.DetailsText = badge + " (large - metadata only)";
            }
            info.PreviewBitmap = RenderFallbackCard(targetWidth, targetHeight, badge, info.DimensionsText,
                Color.FromArgb(30, 41, 59), Color.FromArgb(167, 139, 250));
            return info;
        }

        private static int PnmNextValue(byte[] data, ref int pos)
        {
            while (pos < data.Length)
            {
                byte c = data[pos];
                if (c == '#')
                {
                    while (pos < data.Length && data[pos] != '\n') pos++;
                }
                else if (c == ' ' || c == '\t' || c == '\r' || c == '\n')
                {
                    pos++;
                }
                else
                {
                    break;
                }
            }
            int val = 0;
            bool any = false;
            while (pos < data.Length && data[pos] >= '0' && data[pos] <= '9')
            {
                val = val * 10 + (data[pos] - '0');
                pos++;
                any = true;
            }
            if (pos < data.Length) pos++; // consume separator
            return any ? val : 0;
        }

        private static int PnmNextInt(byte[] data, ref int pos, int unused)
        {
            return PnmNextValue(data, ref pos);
        }

        /// <summary>Truevision TGA decoder: types 1/2/3 and their RLE variants 9/10/11.</summary>
        private static DecodedDesignInfo DecodeTga(byte[] data, long totalLength, int targetWidth, int targetHeight,
            int w, int h, int imgType, int bpp, byte idLen, byte cmapType)
        {
            DecodedDesignInfo info = new DecodedDesignInfo();
            info.StreamLength = totalLength;
            info.FormatBadge = "TGA";
            info.ColorModeText = bpp >= 24 ? "RGB" : (bpp == 8 ? "Gray" : "Indexed");
            info.HasAlpha = bpp == 32 || bpp == 16;
            info.DimensionsText = string.Format(CultureInfo.InvariantCulture, "{0} x {1} px", w, h);
            info.DetailsText = (imgType >= 9 ? "TGA (RLE)" : "TGA") + string.Format(CultureInfo.InvariantCulture, " | {0}-bit", bpp);

            int cmapEntries = ReadUInt16LE(data, 5);
            int cmapDepth = data[7];
            int headerLen = 18 + idLen + (cmapType == 1 ? cmapEntries * ((cmapDepth + 7) / 8) : 0);

            bool tooBig = w * (long)h > MaxDecodePixels || data.Length > ManualDecodeMaxBytes;
            if (!tooBig)
            {
                Bitmap bmp = RenderTgaPixels(data, headerLen, w, h, bpp, imgType, cmapType, cmapEntries, cmapDepth);
                if (bmp != null)
                {
                    info.PreviewBitmap = ResizeBitmapProportional(bmp, targetWidth, targetHeight);
                    bmp.Dispose();
                    return info;
                }
            }
            else
            {
                info.DetailsText = "TGA (large - metadata only)";
            }
            if (data.Length < headerLen + 4)
            {
                info.DetailsText = "TGA (truncated)";
            }
            info.PreviewBitmap = RenderFallbackCard(targetWidth, targetHeight, "TGA", info.DimensionsText,
                Color.FromArgb(30, 41, 59), Color.FromArgb(56, 189, 248));
            return info;
        }

        private static Bitmap RenderTgaPixels(byte[] data, int pos, int w, int h, int bpp, int imgType,
            byte cmapType, int cmapEntries, int cmapDepth)
        {
            try
            {
                bool rle = imgType >= 9;
                int baseType = imgType >= 9 ? imgType - 8 : imgType; // 1=indexed,2=truecolor,3=gray
                int bytespp = Math.Max(1, bpp / 8);
                bool topDown = (data[17] & 0x20) != 0;

                // color map (indexed)
                byte[] cmap = null;
                if (cmapType == 1 && cmapEntries > 0)
                {
                    int entryBytes = (cmapDepth + 7) / 8;
                    int cmapStart = 18 + data[0];
                    cmap = new byte[cmapEntries * 3];
                    for (int i = 0; i < cmapEntries; i++)
                    {
                        int s = cmapStart + i * entryBytes;
                        if (s + 3 > data.Length) return null;
                        cmap[i * 3] = data[s];       // B
                        cmap[i * 3 + 1] = data[s + 1]; // G
                        cmap[i * 3 + 2] = data[s + 2]; // R
                    }
                }

                Bitmap bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
                BitmapData bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                try
                {
                    int stride = bd.Stride;
                    IntPtr scan0 = bd.Scan0;
                    byte[] raw = new byte[w * 4];
                    byte[] pixel = new byte[4];
                    int total = w * h;
                    int written = 0;
                    int p = pos;
                    int runCount = 0;
                    byte runPacket = 0;

                    for (int i = 0; i < total; i++)
                    {
                        if (rle)
                        {
                            if (runCount <= 0)
                            {
                                if (p >= data.Length) { bmp.UnlockBits(bd); return null; }
                                runPacket = data[p++];
                                runCount = (runPacket & 0x7F) + 1;
                            }
                            bool isRun = (runPacket & 0x80) != 0;
                            if (isRun)
                            {
                                if (p + bytespp > data.Length) { bmp.UnlockBits(bd); return null; }
                                Array.Copy(data, p, pixel, 0, Math.Min(4, bytespp));
                                p += bytespp;
                            }
                            else
                            {
                                if (p + bytespp > data.Length) { bmp.UnlockBits(bd); return null; }
                                Array.Copy(data, p, pixel, 0, Math.Min(4, bytespp));
                                p += bytespp;
                            }
                            runCount--;
                        }
                        else
                        {
                            if (p + bytespp > data.Length) { bmp.UnlockBits(bd); return null; }
                            Array.Copy(data, p, pixel, 0, Math.Min(4, bytespp));
                            p += bytespp;
                        }

                        byte r8, g8, b8, a8 = 255;
                        if (baseType == 1)
                        {
                            int idx = bpp == 8 ? pixel[0] : (pixel[1] << 8) | pixel[0];
                            if (cmap == null || idx >= cmapEntries) { r8 = g8 = b8 = 0; }
                            else { b8 = cmap[idx * 3]; g8 = cmap[idx * 3 + 1]; r8 = cmap[idx * 3 + 2]; }
                        }
                        else if (baseType == 3)
                        {
                            r8 = g8 = b8 = pixel[0];
                        }
                        else
                        {
                            b8 = pixel[0];
                            g8 = pixel[1];
                            r8 = pixel[2];
                            if (bpp == 32) a8 = pixel[3];
                            else if (bpp == 16) a8 = (pixel[1] & 0x80) != 0 ? (byte)255 : (byte)0;
                        }

                        int y = i / w;
                        int x = i % w;
                        int row = topDown ? y : (h - 1 - y);
                        raw[(row * w + x) * 4] = b8;
                        raw[(row * w + x) * 4 + 1] = g8;
                        raw[(row * w + x) * 4 + 2] = r8;
                        raw[(row * w + x) * 4 + 3] = a8;
                        written++;
                    }

                    // Copy row-by-row (stride-aware)
                    for (int y = 0; y < h; y++)
                    {
                        System.Runtime.InteropServices.Marshal.Copy(raw, y * w * 4, System.IntPtr.Add(scan0, y * stride), w * 4);
                    }
                }
                finally
                {
                    bmp.UnlockBits(bd);
                }
                return bmp;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>PCX (ZSoft) RLE decoder for 1/4/8-bit palette and 24-bit (3/4 plane) images.</summary>
        private static DecodedDesignInfo DecodePcx(byte[] data, long totalLength, int targetWidth, int targetHeight)
        {
            DecodedDesignInfo info = new DecodedDesignInfo();
            info.StreamLength = totalLength;
            info.FormatBadge = "PCX";
            info.ColorModeText = "Indexed";

            int xmin = ReadUInt16LE(data, 4), ymin = ReadUInt16LE(data, 6);
            int xmax = ReadUInt16LE(data, 8), ymax = ReadUInt16LE(data, 10);
            int w = xmax - xmin + 1, h = ymax - ymin + 1;
            int planes = data[65];
            int bpl = ReadUInt16LE(data, 66); // bytes per line per plane
            int bpp = data[3];                // bits per pixel per plane

            info.DimensionsText = (w > 0 && h > 0) ? string.Format(CultureInfo.InvariantCulture, "{0} x {1} px", w, h) : "PCX Image";
            info.DetailsText = string.Format(CultureInfo.InvariantCulture, "PCX | {0} planes x {1} bpp", planes, bpp);

            if (w > 0 && h > 0 && w * (long)h <= MaxDecodePixels && data.Length <= ManualDecodeMaxBytes && bpl > 0 && planes >= 1 && planes <= 4)
            {
                Bitmap bmp = RenderPcxPixels(data, w, h, planes, bpl, bpp);
                if (bmp != null)
                {
                    info.HasAlpha = false;
                    info.PreviewBitmap = ResizeBitmapProportional(bmp, targetWidth, targetHeight);
                    bmp.Dispose();
                    return info;
                }
            }
            else if (data.Length > ManualDecodeMaxBytes && w > 0)
            {
                info.DetailsText = "PCX (large - metadata only)";
            }
            info.PreviewBitmap = RenderFallbackCard(targetWidth, targetHeight, "PCX", info.DimensionsText,
                Color.FromArgb(30, 41, 59), Color.FromArgb(167, 139, 250));
            return info;
        }

        private static Bitmap RenderPcxPixels(byte[] data, int w, int h, int planes, int bpl, int bpp)
        {
            try
            {
                int planeBytes = bpl * planes;
                byte[] decoded = new byte[planeBytes * h];
                int dp = 0;
                int p = 128;
                int needed = planeBytes * h;
                while (dp < needed && p < data.Length)
                {
                    byte b = data[p++];
                    if ((b & 0xC0) == 0xC0)
                    {
                        int run = b & 0x3F;
                        if (p >= data.Length) return null;
                        byte v = data[p++];
                        for (int i = 0; i < run && dp < needed; i++) decoded[dp++] = v;
                    }
                    else
                    {
                        decoded[dp++] = b;
                    }
                }
                if (dp < needed) return null;

                Bitmap bmp = new Bitmap(w, h, PixelFormat.Format24bppRgb);
                BitmapData bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
                try
                {
                    int stride = bd.Stride;
                    IntPtr scan0 = bd.Scan0;
                    byte[] raw = new byte[w * 3];
                    for (int y = 0; y < h; y++)
                    {
                        int rowBase = y * planeBytes;
                        if (planes == 1 && bpp == 8)
                        {
                            // 8-bit palette; VGA palette at end (0x0C marker) if present
                            for (int x = 0; x < w; x++)
                            {
                                byte idx = decoded[rowBase + Math.Min(x, bpl - 1)];
                                raw[x * 3] = idx; raw[x * 3 + 1] = idx; raw[x * 3 + 2] = idx;
                            }
                            if (y == h - 1)
                            {
                                int pal = data.Length - 769;
                                if (pal > 128 && data[pal] == 0x0C)
                                {
                                    for (int x = 0; x < w; x++)
                                    {
                                        byte idx = decoded[rowBase + Math.Min(x, bpl - 1)];
                                        int pe = pal + 1 + idx * 3;
                                        if (pe + 2 < data.Length)
                                        {
                                            raw[x * 3] = data[pe + 2]; // R
                                            raw[x * 3 + 1] = data[pe + 1]; // G
                                            raw[x * 3 + 2] = data[pe];     // B
                                        }
                                    }
                                }
                            }
                        }
                        else if (planes >= 3 && bpp == 8)
                        {
                            for (int x = 0; x < w && x < bpl; x++)
                            {
                                raw[x * 3] = decoded[rowBase + 2 * bpl + x];     // B plane 3
                                raw[x * 3 + 1] = decoded[rowBase + bpl + x];     // G plane 2
                                raw[x * 3 + 2] = decoded[rowBase + x];           // R plane 1
                            }
                        }
                        else if (bpp <= 4)
                        {
                            // EGA planar: bit planes combine into palette index
                            for (int x = 0; x < w; x++)
                            {
                                int byteIdx = x >> 3;
                                int bit = 7 - (x & 7);
                                int idx = 0;
                                for (int pl = 0; pl < planes && pl < 4; pl++)
                                {
                                    if ((decoded[rowBase + pl * bpl + byteIdx] & (1 << bit)) != 0) idx |= (1 << pl);
                                }
                                // default 16-color EGA palette approximation
                                byte r8 = (byte)(((idx & 1) != 0 ? 170 : 0) + ((idx & 8) != 0 ? 85 : 0));
                                byte g8 = (byte)(((idx & 2) != 0 ? 170 : 0) + ((idx & 8) != 0 ? 85 : 0));
                                byte b8 = (byte)(((idx & 4) != 0 ? 170 : 0) + ((idx & 8) != 0 ? 85 : 0));
                                if (idx == 6) { r8 = 170; g8 = 85; b8 = 170; }
                                if (idx >= 8 && idx != 6) { r8 = (byte)(r8 + 85); g8 = (byte)(g8 + 85); b8 = (byte)(b8 + 85); }
                                raw[x * 3] = b8; raw[x * 3 + 1] = g8; raw[x * 3 + 2] = r8;
                            }
                        }
                        else
                        {
                            return null;
                        }
                        System.Runtime.InteropServices.Marshal.Copy(raw, 0, System.IntPtr.Add(scan0, y * stride), w * 3);
                    }
                }
                finally
                {
                    bmp.UnlockBits(bd);
                }
                return bmp;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>DDS texture: uncompressed BGRA/RGB plus DXT1 and DXT5 block decompression.</summary>
        private static DecodedDesignInfo DecodeDds(byte[] data, long totalLength, int targetWidth, int targetHeight)
        {
            DecodedDesignInfo info = new DecodedDesignInfo();
            info.StreamLength = totalLength;
            info.FormatBadge = "DDS";
            info.ColorModeText = "Texture";

            uint height = ReadUInt32LE(data, 12);
            uint width = ReadUInt32LE(data, 16);
            uint pfFlags = ReadUInt32LE(data, 80);
            uint fourcc = ReadUInt32LE(data, 84);
            uint rgbBits = ReadUInt32LE(data, 88);
            bool hasAlpha = (pfFlags & 0x1) != 0 || fourcc == 0x35544444; // DXT5
            string fmtName;
            if (fourcc != 0)
            {
                char c0 = (char)(fourcc & 0xFF), c1 = (char)((fourcc >> 8) & 0xFF), c2 = (char)((fourcc >> 16) & 0xFF), c3 = (char)((fourcc >> 24) & 0xFF);
                fmtName = new string(new[] { c0, c1, c2, c3 }).Trim('\0', ' ');
            }
            else
            {
                fmtName = rgbBits + "-bit";
            }

            info.DimensionsText = (width > 0 && height > 0) ? string.Format(CultureInfo.InvariantCulture, "{0} x {1} px", width, height) : "DDS Texture";
            info.DetailsText = "DDS | " + fmtName;
            info.HasAlpha = hasAlpha;

            bool decodable = fourcc == 0 || fourcc == 0x31545844 /* DXT1 */ || fourcc == 0x35544444 /* DXT5 */ ||
                             fourcc == 0x34545844 /* DXT4 */ || fourcc == 0x33545844 /* DXT3 */ || fourcc == 0x32545844 /* DXT2 */;
            if (decodable && width > 0 && height > 0 && width <= 16384 && height <= 16384 && data.Length <= ManualDecodeMaxBytes)
            {
                Bitmap bmp = RenderDdsPixels(data, (int)width, (int)height, fourcc, rgbBits);
                if (bmp != null)
                {
                    info.PreviewBitmap = ResizeBitmapProportional(bmp, targetWidth, targetHeight);
                    bmp.Dispose();
                    return info;
                }
            }
            else if (data.Length > ManualDecodeMaxBytes && width > 0)
            {
                info.DetailsText = "DDS (large - metadata only)";
            }
            else if (!decodable && fourcc != 0)
            {
                info.DetailsText = "DDS | " + fmtName + " (unsupported codec)";
            }
            info.PreviewBitmap = RenderFallbackCard(targetWidth, targetHeight, "DDS", info.DimensionsText,
                Color.FromArgb(30, 41, 59), Color.FromArgb(56, 189, 248));
            return info;
        }

        private static Bitmap RenderDdsPixels(byte[] data, int w, int h, uint fourcc, uint rgbBits)
        {
            try
            {
                byte[] outBgra = new byte[w * h * 4];
                if (fourcc == 0)
                {
                    int bytespp = (int)(rgbBits / 8);
                    if (bytespp < 3 || bytespp > 4) return null;
                    int stride = w * bytespp;
                    int need = 128 + stride * h;
                    if (data.Length < need) return null;
                    for (int y = 0; y < h; y++)
                    {
                        int src = 128 + (h - 1 - y) * stride;
                        for (int x = 0; x < w; x++)
                        {
                            int s = src + x * bytespp;
                            int d = (y * w + x) * 4;
                            outBgra[d] = data[s];
                            outBgra[d + 1] = data[s + 1];
                            outBgra[d + 2] = data[s + 2];
                            outBgra[d + 3] = bytespp == 4 ? data[s + 3] : (byte)255;
                        }
                    }
                }
                else
                {
                    bool isDxt5 = fourcc == 0x35544444 || fourcc == 0x34545844;
                    bool isDxt3 = fourcc == 0x33545844 || fourcc == 0x32545844;
                    int blockBytes = (isDxt5 || isDxt3) ? 16 : 8;
                    int blocksX = (w + 3) / 4, blocksY = (h + 3) / 4;
                    int need = 128 + blocksX * blocksY * blockBytes;
                    if (data.Length < need) return null;

                    int p = 128;
                    for (int by = 0; by < blocksY; by++)
                    {
                        for (int bx = 0; bx < blocksX; bx++)
                        {
                            byte[] alpha = new byte[16];
                            for (int i = 0; i < 16; i++) alpha[i] = 255;
                            if (isDxt5)
                            {
                                byte a0 = data[p], a1 = data[p + 1];
                                ulong bits = 0;
                                for (int i = 0; i < 6; i++) bits |= (ulong)data[p + 2 + i] << (8 * i);
                                byte[] palette = new byte[8];
                                palette[0] = a0; palette[1] = a1;
                                if (a0 > a1)
                                {
                                    for (int i = 1; i <= 6; i++) palette[1 + i] = (byte)(((7 - i) * a0 + i * a1) / 7);
                                }
                                else
                                {
                                    for (int i = 1; i <= 4; i++) palette[1 + i] = (byte)(((5 - i) * a0 + i * a1) / 5);
                                    palette[6] = 0; palette[7] = 255;
                                }
                                for (int i = 0; i < 16; i++)
                                {
                                    int idx = (int)((bits >> (3 * i)) & 0x7);
                                    alpha[i] = palette[idx];
                                }
                                p += 8;
                            }
                            else if (isDxt3)
                            {
                                for (int i = 0; i < 8; i++)
                                {
                                    byte v = data[p + i];
                                    alpha[i * 2] = (byte)((v & 0x0F) * 17);
                                    alpha[i * 2 + 1] = (byte)((v >> 4) * 17);
                                }
                                p += 8;
                            }

                            ushort c0 = (ushort)(data[p] | (data[p + 1] << 8));
                            ushort c1 = (ushort)(data[p + 2] | (data[p + 3] << 8));
                            uint idxBits = ReadUInt32LE(data, p + 4);
                            p += 8;

                            byte[,] colors = new byte[4, 4];
                            Decompress565(c0, colors, 0);
                            Decompress565(c1, colors, 1);
                            if (c0 > c1 || isDxt3 || isDxt5)
                            {
                                for (int ch = 0; ch < 3; ch++)
                                {
                                    colors[2, ch] = (byte)((2 * colors[0, ch] + colors[1, ch]) / 3);
                                    colors[3, ch] = (byte)((colors[0, ch] + 2 * colors[1, ch]) / 3);
                                }
                                colors[2, 3] = 255; colors[3, 3] = 255;
                            }
                            else
                            {
                                for (int ch = 0; ch < 3; ch++)
                                {
                                    colors[2, ch] = (byte)((colors[0, ch] + colors[1, ch]) / 2);
                                    colors[3, ch] = 0;
                                }
                                colors[2, 3] = 255; colors[3, 3] = 0;
                            }

                            for (int py = 0; py < 4; py++)
                            {
                                for (int px = 0; px < 4; px++)
                                {
                                    int X = bx * 4 + px, Y = by * 4 + py;
                                    if (X >= w || Y >= h) continue;
                                    int ci = (int)((idxBits >> (2 * (py * 4 + px))) & 0x3);
                                    int d = (Y * w + X) * 4;
                                    outBgra[d] = colors[ci, 0];
                                    outBgra[d + 1] = colors[ci, 1];
                                    outBgra[d + 2] = colors[ci, 2];
                                    outBgra[d + 3] = isDxt3 || isDxt5 ? alpha[py * 4 + px] : colors[ci, 3];
                                }
                            }
                        }
                    }
                }

                Bitmap bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
                BitmapData bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                try
                {
                    for (int y = 0; y < h; y++)
                    {
                        System.Runtime.InteropServices.Marshal.Copy(outBgra, y * w * 4, System.IntPtr.Add(bd.Scan0, y * bd.Stride), w * 4);
                    }
                }
                finally
                {
                    bmp.UnlockBits(bd);
                }
                return bmp;
            }
            catch
            {
                return null;
            }
        }

        private static void Decompress565(ushort c, byte[,] colors, int slot)
        {
            int r = (c >> 11) & 0x1F, g = (c >> 5) & 0x3F, b = c & 0x1F;
            colors[slot, 0] = (byte)((r << 3) | (r >> 2));
            colors[slot, 1] = (byte)((g << 2) | (g >> 4));
            colors[slot, 2] = (byte)((b << 3) | (b >> 2));
            colors[slot, 3] = 255;
        }

        /// <summary>QOI (Quite OK Image) reference-style decoder.</summary>
        private static Bitmap DecodeQoiPixels(byte[] data, int w, int h)
        {
            try
            {
                byte[] px = new byte[w * h * 4];
                int p = 14;
                byte r = 0, g = 0, b = 0, a = 255;
                int run = 0;
                byte[,] index = new byte[64, 4];
                int n = 0;
                int total = w * h;
                while (n < total && p < data.Length)
                {
                    if (run > 0)
                    {
                        run--;
                    }
                    else
                    {
                        byte b1 = data[p++];
                        if (b1 == 0xFE)
                        {
                            if (p + 3 > data.Length) return null;
                            r = data[p++]; g = data[p++]; b = data[p++];
                        }
                        else if (b1 == 0xFF)
                        {
                            if (p + 4 > data.Length) return null;
                            r = data[p++]; g = data[p++]; b = data[p++]; a = data[p++];
                        }
                        else if ((b1 & 0xC0) == 0x00)
                        {
                            r = index[b1 & 0x3F, 0]; g = index[b1 & 0x3F, 1]; b = index[b1 & 0x3F, 2]; a = index[b1 & 0x3F, 3];
                        }
                        else if ((b1 & 0xC0) == 0x40)
                        {
                            r = (byte)(r + ((b1 >> 4) & 0x03) - 2);
                            g = (byte)(g + ((b1 >> 2) & 0x03) - 2);
                            b = (byte)(b + (b1 & 0x03) - 2);
                        }
                        else if ((b1 & 0xC0) == 0x80)
                        {
                            if (p >= data.Length) return null;
                            byte b2 = data[p++];
                            int dg = (b1 & 0x3F) - 32;
                            r = (byte)(r + dg - 8 + ((b2 >> 4) & 0x0F));
                            g = (byte)(g + dg);
                            b = (byte)(b + dg - 8 + (b2 & 0x0F));
                        }
                        else
                        {
                            run = b1 & 0x3F;
                        }
                    }

                    int hash = (r * 3 + g * 5 + b * 7 + a * 11) % 64;
                    index[hash, 0] = r; index[hash, 1] = g; index[hash, 2] = b; index[hash, 3] = a;
                    int d = n * 4;
                    px[d] = b; px[d + 1] = g; px[d + 2] = r; px[d + 3] = a;
                    n++;
                }
                if (n < total) return null;

                Bitmap bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
                BitmapData bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                try
                {
                    for (int y = 0; y < h; y++)
                    {
                        System.Runtime.InteropServices.Marshal.Copy(px, y * w * 4, System.IntPtr.Add(bd.Scan0, y * bd.Stride), w * 4);
                    }
                }
                finally
                {
                    bmp.UnlockBits(bd);
                }
                return bmp;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// ISO BMFF (MP4/MOV/M4A/3GP): brand from ftyp + duration from mvhd when present.
        /// </summary>
        private static DecodedDesignInfo TryDecodeIsoMedia(byte[] data, long totalLength, int targetWidth, int targetHeight)
        {
            string brand = "";
            if (data.Length >= 12)
            {
                brand = Encoding.ASCII.GetString(data, 8, 4).Trim('\0', ' ');
            }
            bool audio = brand == "M4A " || brand == "M4B " || brand == "M4P ";
            bool video = brand == "qt  " || brand == "isom" || brand == "iso2" || brand == "mp41" ||
                         brand == "mp42" || brand == "avc1" || brand == "dash" || brand == "3gp4" || brand == "3g2a";
            string badge = audio ? "M4A" : "MP4";
            string label = audio ? "MPEG-4 Audio" : "MPEG-4 Video";
            if (brand.Length > 0) label += " (" + brand + ")";

            DecodedDesignInfo info = RenderDesignCard(totalLength, badge, audio ? "Audio" : "Video", label,
                Color.FromArgb(15, 23, 42), audio ? Color.FromArgb(167, 139, 250) : Color.FromArgb(244, 63, 94),
                targetWidth, targetHeight);

            // mvhd: version(1)+flags(3)+created(4 or 8)+modified(4 or 8)+timescale(4)+duration(4 or 8)
            int mvhd = IndexOfToken(data, "mvhd", 0, Math.Min(data.Length - 4, 1024 * 1024));
            if (mvhd >= 0 && mvhd + 8 + 20 <= data.Length)
            {
                int s = mvhd + 8;
                byte version = data[s];
                try
                {
                    uint timescale;
                    ulong duration;
                    if (version == 1)
                    {
                        timescale = ReadUInt32BE(data, s + 20);
                        duration = ((ulong)ReadUInt32BE(data, s + 24) << 32) | ReadUInt32BE(data, s + 28);
                    }
                    else
                    {
                        timescale = ReadUInt32BE(data, s + 12);
                        duration = ReadUInt32BE(data, s + 16);
                    }
                    if (timescale > 0 && duration > 0 && duration < ulong.MaxValue / 2)
                    {
                        string dur = FormatDuration(duration / (double)timescale);
                        if (dur.Length > 0) info.DetailsText = label + " | " + dur;
                    }
                }
                catch
                {
                    // Header too short - keep the plain label
                }
            }
            return info;
        }

        /// <summary>MP3 with an ID3v2 tag: title/artist from TIT2/TPE1, size from the tag header.</summary>
        private static DecodedDesignInfo DecodeMp3(byte[] data, long totalLength, int targetWidth, int targetHeight)
        {
            DecodedDesignInfo info = new DecodedDesignInfo();
            info.StreamLength = totalLength;
            info.FormatBadge = "MP3";
            info.ColorModeText = "Audio";
            info.DetailsText = "MP3 Audio";

            try
            {
                int tagSize = ((data[6] & 0x7F) << 21) | ((data[7] & 0x7F) << 14) | ((data[8] & 0x7F) << 7) | (data[9] & 0x7F);
                int tagEnd = Math.Min(data.Length, 10 + tagSize);
                string title = "", artist = "";
                int p = 10;
                while (p + 10 <= tagEnd)
                {
                    string id = Encoding.ASCII.GetString(data, p, 4);
                    if (id[0] < 'A' || id[0] > 'Z') break;
                    int sz = (data[p + 4] << 24) | (data[p + 5] << 16) | (data[p + 6] << 8) | data[p + 7];
                    if (sz <= 0 || p + 10 + sz > tagEnd) break;
                    if ((id == "TIT2" || id == "TPE1") && sz > 1)
                    {
                        int enc = data[p + 10];
                        string val;
                        if (enc == 0) val = Encoding.GetEncoding("ISO-8859-1").GetString(data, p + 11, sz - 1);
                        else if (enc == 1) val = Encoding.Unicode.GetString(data, p + 11, sz - 1 - ((sz - 1) % 2));
                        else val = Encoding.UTF8.GetString(data, p + 11, sz - 1);
                        val = val.Trim('\0', ' ');
                        if (id == "TIT2") title = val; else artist = val;
                    }
                    p += 10 + sz;
                }
                if (title.Length > 0 || artist.Length > 0)
                {
                    string combined = (artist.Length > 0 ? artist + " - " : "") + title;
                    info.DetailsText = "MP3 | " + combined;
                    info.DimensionsText = combined;
                }
            }
            catch
            {
                // Tag parse failure keeps the generic MP3 label
            }

            info.PreviewBitmap = RenderFallbackCard(targetWidth, targetHeight, "MP3",
                info.DimensionsText.Length > 0 ? info.DimensionsText : "MP3 Audio",
                Color.FromArgb(15, 23, 42), Color.FromArgb(167, 139, 250));
            return info;
        }

        /// <summary>
        /// Font files: parse the name table for family/full name and render a real
        /// glyph specimen with GDI+. Returns null when the data is not a font.
        /// </summary>
        private static DecodedDesignInfo TryDecodeFont(byte[] data, long totalLength, int targetWidth, int targetHeight)
        {
            if (data.Length < 12) return null;
            string family = "";
            string badge = "";
            bool isWoff2 = false;

            // WOFF / WOFF2
            if (data[0] == 'w' && data[1] == 'O' && data[2] == 'F' && data[3] == 'F')
            {
                badge = "WOFF";
                if (data.Length >= 48)
                {
                    // WOFF header: numTables at 12, totalSfntSize at 16
                }
            }
            else if (data[0] == 'w' && data[1] == 'O' && data[2] == 'F' && data[3] == '2')
            {
                badge = "WOFF2";
                isWoff2 = true;
            }
            else if (data[0] == 0x00 && data[1] == 0x01 && data[2] == 0x00 && data[3] == 0x00)
            {
                badge = "TTF";
            }
            else if (data[0] == (byte)'O' && data[1] == (byte)'T' && data[2] == (byte)'T' && data[3] == (byte)'O')
            {
                badge = "OTF";
            }
            else if (data[0] == (byte)'t' && data[1] == (byte)'t' && data[2] == (byte)'c' && data[3] == (byte)'f')
            {
                badge = "TTC";
            }
            else if (data.Length >= 4 && data[0] == (byte)'p' && data[1] == (byte)'k' && data[2] == 0x03 && data[3] == 0x04)
            {
                // EPUB/Krita etc. handled by ZIP path - not a font
                return null;
            }
            else
            {
                return null;
            }

            // Parse sfnt name table for family (nameID 1 / 4) when the table is present
            if (!isWoff2 && data.Length >= 12)
            {
                try
                {
                    ushort numTables = ReadUInt16BE(data, 4);
                    int nameOff = -1, nameLen = 0;
                    for (int i = 0; i < numTables; i++)
                    {
                        int rec = 12 + i * 16;
                        if (rec + 16 > data.Length) break;
                        string tag = Encoding.ASCII.GetString(data, rec, 4);
                        if (tag == "name")
                        {
                            nameOff = (int)ReadUInt32BE(data, rec + 8);
                            nameLen = (int)ReadUInt32BE(data, rec + 12);
                            break;
                        }
                    }
                    if (nameOff >= 0 && nameLen > 0 && nameOff + nameLen <= data.Length)
                    {
                        ushort count = ReadUInt16BE(data, nameOff + 2);
                        int strOff = nameOff + ReadUInt16BE(data, nameOff + 4);
                        for (int i = 0; i < count; i++)
                        {
                            int rec = nameOff + 6 + i * 12;
                            if (rec + 12 > data.Length) break;
                            ushort nameId = ReadUInt16BE(data, rec + 6);
                            if (nameId != 1 && nameId != 4) continue;
                            ushort len = ReadUInt16BE(data, rec + 8);
                            ushort off = ReadUInt16BE(data, rec + 10);
                            int start = strOff + off;
                            if (start + len > data.Length || len == 0) continue;
                            ushort platform = ReadUInt16BE(data, rec);
                            string val;
                            if (platform == 3)
                                val = Encoding.Unicode.GetString(data, start, len - (len % 2));
                            else
                                val = Encoding.GetEncoding("ISO-8859-1").GetString(data, start, len);
                            val = val.Trim('\0', ' ');
                            if (val.Length > 0) { family = val; break; }
                        }
                    }
                }
                catch
                {
                    // Name table parse failure - badge alone is still honest
                }
            }

            if (family.Length == 0) family = badge + " Font";

            DecodedDesignInfo info = new DecodedDesignInfo();
            info.StreamLength = totalLength;
            info.FormatBadge = badge;
            info.ColorModeText = "Font";
            info.DimensionsText = family;
            info.DetailsText = badge + " Typeface | " + family;
            info.PreviewBitmap = RenderFontSpecimen(targetWidth, targetHeight, family, badge);
            return info;
        }

        /// <summary>Render "Ag" + family name using the actual typeface via GDI+ PrivateFontCollection.</summary>
        private static Bitmap RenderFontSpecimen(int targetWidth, int targetHeight, string family, string badge)
        {
            try
            {
                using (Bitmap bmp = new Bitmap(Math.Max(1, targetWidth), Math.Max(1, targetHeight), PixelFormat.Format32bppArgb))
                {
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        g.Clear(Color.FromArgb(30, 41, 59));
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

                        Font specimen;
                        try
                        {
                            specimen = new Font(family, Math.Max(18f, targetWidth * 0.34f), FontStyle.Bold, GraphicsUnit.Pixel);
                            // Verify the family actually resolved (GDI+ substitutes silently)
                            if (!string.Equals(specimen.Name, family, StringComparison.OrdinalIgnoreCase))
                            {
                                specimen.Dispose();
                                specimen = GetCardFont(Math.Max(18f, targetWidth * 0.34f), FontStyle.Bold);
                            }
                        }
                        catch
                        {
                            specimen = GetCardFont(Math.Max(18f, targetWidth * 0.34f), FontStyle.Bold);
                        }

                        using (specimen)
                        using (Font labelFont = GetCardFont(Math.Max(9f, targetWidth * 0.068f), FontStyle.Regular))
                        using (SolidBrush textBrush = new SolidBrush(Color.FromArgb(241, 245, 249)))
                        using (SolidBrush dimBrush = new SolidBrush(Color.FromArgb(148, 163, 184)))
                        {
                            string sample = "Ag";
                            SizeF sz = g.MeasureString(sample, specimen);
                            g.DrawString(sample, specimen, textBrush,
                                (targetWidth - sz.Width) / 2f, targetHeight * 0.16f);

                            string label = family;
                            if (label.Length > 18) label = label.Substring(0, 17) + "…";
                            SizeF ls = g.MeasureString(label, labelFont);
                            g.DrawString(label, labelFont, dimBrush,
                                (targetWidth - ls.Width) / 2f, targetHeight - ls.Height - targetHeight * 0.08f);
                        }
                    }
                    return new Bitmap(bmp);
                }
            }
            catch
            {
                return RenderFallbackCard(targetWidth, targetHeight, badge, family,
                    Color.FromArgb(30, 41, 59), Color.FromArgb(249, 115, 22));
            }
        }

        private static Bitmap RenderPnmPixels(byte[] data, int pos, int w, int h, int maxval, char kind)
        {
            try
            {
                Bitmap bmp = new Bitmap(w, h, PixelFormat.Format24bppRgb);
                BitmapData bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
                try
                {
                    int stride = bd.Stride;
                    System.IntPtr scan0 = bd.Scan0;
                    byte[] raw = new byte[w * 3];
                    if (kind == '4')
                    {
                        // binary bitmap, MSB first, rows padded to bytes
                        int rowBytes = (w + 7) / 8;
                        for (int y = 0; y < h; y++)
                        {
                            int r = pos + y * rowBytes;
                            if (r + rowBytes > data.Length) { bmp.UnlockBits(bd); return null; }
                            for (int x = 0; x < w; x++)
                            {
                                bool on = (data[r + (x >> 3)] & (0x80 >> (x & 7))) != 0;
                                byte v = on ? (byte)0 : (byte)255; // PBM: 1 = white
                                raw[x * 3] = v; raw[x * 3 + 1] = v; raw[x * 3 + 2] = v;
                            }
                            System.Runtime.InteropServices.Marshal.Copy(raw, 0, System.IntPtr.Add(scan0, y * stride), w * 3);
                        }
                    }
                    else if (kind == '5')
                    {
                        int bpp = maxval < 256 ? 1 : 2;
                        int need = w * h * bpp;
                        if (pos + need > data.Length) { bmp.UnlockBits(bd); return null; }
                        for (int y = 0; y < h; y++)
                        {
                            int r = pos + y * w * bpp;
                            for (int x = 0; x < w; x++)
                            {
                                int v = bpp == 1 ? data[r + x] : ((data[r + x * 2] << 8) | data[r + x * 2 + 1]);
                                byte g8 = (byte)Math.Min(255, v * 255 / maxval);
                                raw[x * 3] = g8; raw[x * 3 + 1] = g8; raw[x * 3 + 2] = g8;
                            }
                            System.Runtime.InteropServices.Marshal.Copy(raw, 0, System.IntPtr.Add(scan0, y * stride), w * 3);
                        }
                    }
                    else if (kind == '6')
                    {
                        int bpp = maxval < 256 ? 1 : 2;
                        int need = w * h * 3 * bpp;
                        if (pos + need > data.Length) { bmp.UnlockBits(bd); return null; }
                        for (int y = 0; y < h; y++)
                        {
                            int r = pos + y * w * 3 * bpp;
                            for (int x = 0; x < w * 3; x++)
                            {
                                int v = bpp == 1 ? data[r + x] : ((data[r + x * 2] << 8) | data[r + x * 2 + 1]);
                                raw[x] = (byte)Math.Min(255, v * 255 / maxval);
                            }
                            System.Runtime.InteropServices.Marshal.Copy(raw, 0, System.IntPtr.Add(scan0, y * stride), w * 3);
                        }
                    }
                    else
                    {
                        // ascii variants P1/P2/P3 - slower path via token scan
                        int channelCount = kind == '1' ? 1 : (kind == '2' ? 1 : 3);
                        int total = w * h * channelCount;
                        int[] vals = new int[total];
                        int n = 0;
                        int p = pos;
                        while (n < total && p < data.Length)
                        {
                            while (p < data.Length && (data[p] == ' ' || data[p] == '\t' || data[p] == '\r' || data[p] == '\n')) p++;
                            if (p < data.Length && data[p] == '#') { while (p < data.Length && data[p] != '\n') p++; continue; }
                            int v = 0; bool anyDigit = false;
                            while (p < data.Length && data[p] >= '0' && data[p] <= '9') { v = v * 10 + (data[p] - '0'); p++; anyDigit = true; }
                            if (!anyDigit) { p++; continue; }
                            vals[n++] = v;
                        }
                        if (n < total) { bmp.UnlockBits(bd); return null; }
                        for (int y = 0; y < h; y++)
                        {
                            for (int x = 0; x < w; x++)
                            {
                                int idx = (y * w + x) * channelCount;
                                byte r8, g8, b8;
                                if (channelCount == 1)
                                {
                                    if (kind == '1') { byte on = vals[idx] == 0 ? (byte)255 : (byte)0; r8 = g8 = b8 = on; }
                                    else { r8 = g8 = b8 = (byte)Math.Min(255, vals[idx] * 255 / maxval); }
                                }
                                else
                                {
                                    r8 = (byte)Math.Min(255, vals[idx] * 255 / maxval);
                                    g8 = (byte)Math.Min(255, vals[idx + 1] * 255 / maxval);
                                    b8 = (byte)Math.Min(255, vals[idx + 2] * 255 / maxval);
                                }
                                raw[x * 3] = b8; raw[x * 3 + 1] = g8; raw[x * 3 + 2] = r8;
                            }
                            System.Runtime.InteropServices.Marshal.Copy(raw, 0, System.IntPtr.Add(scan0, y * stride), w * 3);
                        }
                    }
                }
                finally
                {
                    bmp.UnlockBits(bd);
                }
                return bmp;
            }
            catch
            {
                return null;
            }
        }
        private static int TryGetApngFrameCount(byte[] data)
        {
            try
            {
                int pos = 8;
                while (pos + 12 <= data.Length)
                {
                    int len = ReadInt32BE(data, pos);
                    if (len < 0 || pos + 12 + len > data.Length) return 0;
                    string type = Encoding.ASCII.GetString(data, pos + 4, 4);
                    if (type == "acTL" && len >= 8)
                    {
                        return ReadInt32BE(data, pos + 8);
                    }
                    if (type == "IDAT") return 0;
                    pos += 12 + len;
                }
            }
            catch
            {
                // Malformed chunk stream
            }
            return 0;
        }

        private static ushort ReadUInt16BE(byte[] data, int offset)
        {
            return (ushort)((data[offset] << 8) | data[offset + 1]);
        }

        private static int ReadInt32BE(byte[] data, int offset)
        {
            return (data[offset] << 24) | (data[offset + 1] << 16) | (data[offset + 2] << 8) | data[offset + 3];
        }

        private static string MapPsdColorMode(ushort mode)
        {
            switch (mode)
            {
                case 0: return "Bitmap";
                case 1: return "Grayscale";
                case 2: return "Indexed";
                case 3: return "RGB";
                case 4: return "CMYK";
                case 7: return "Multichannel";
                case 8: return "Duotone";
                case 9: return "Lab";
                default: return "RGB";
            }
        }
    }

    [ComVisible(true)]
    [ClassInterface(ClassInterfaceType.None)]
    [Guid("A7E4C912-3B8D-4F2A-91C4-7D8E5F204B11")]
    [ProgId("RawiPreview.ThumbnailProvider")]
    public sealed class RawiThumbnailProvider : IInitializeWithStream, IThumbnailProvider, IDisposable
    {
        private byte[] _streamBytes;
        private long _streamLength;

        public int Initialize(IStream pstream, uint grfMode)
        {
            try
            {
                long len;
                _streamBytes = DesignStreamDecoder.ReadStreamSafely(pstream, out len);
                _streamLength = len;
                return 0; // S_OK
            }
            catch
            {
                _streamBytes = new byte[0];
                _streamLength = 0;
                return unchecked((int)0x80004005); // E_FAIL
            }
            finally
            {
                if (pstream != null && Marshal.IsComObject(pstream))
                {
                    Marshal.ReleaseComObject(pstream);
                }
            }
        }

        public int GetThumbnail(uint cx, out IntPtr phbmp, out WTS_ALPHATYPE pdwAlpha)
        {
            phbmp = IntPtr.Zero;
            pdwAlpha = WTS_ALPHATYPE.WTSAT_UNKNOWN;

            try
            {
                int size = (int)Math.Max(64, Math.Min(512, cx));
                using (DecodedDesignInfo info = DesignStreamDecoder.Decode(_streamBytes, _streamLength, size, size))
                {
                    if (info.PreviewBitmap == null)
                    {
                        return unchecked((int)0x80004005);
                    }

                    phbmp = NativeMethods.CreateAlphaHbitmap(info.PreviewBitmap);
                    if (phbmp == IntPtr.Zero)
                    {
                        return unchecked((int)0x80004005);
                    }
                    pdwAlpha = info.HasAlpha ? WTS_ALPHATYPE.WTSAT_ARGB : WTS_ALPHATYPE.WTSAT_RGB;
                    return 0; // S_OK
                }
            }
            catch
            {
                if (phbmp != IntPtr.Zero)
                {
                    NativeMethods.DeleteObject(phbmp);
                    phbmp = IntPtr.Zero;
                }
                return unchecked((int)0x80004005);
            }
            finally
            {
                _streamBytes = null;
            }
        }

        public void Dispose()
        {
            _streamBytes = null;
        }
    }

    internal sealed class PreviewHostControl : UserControl
    {
        private readonly Panel _headerPanel;
        private readonly Label _badgeLabel;
        private readonly Label _metaLabel;
        private readonly PictureBox _pictureBox;
        private Color _bgColor = Color.FromArgb(248, 250, 252);
        private Color _fgColor = Color.FromArgb(15, 23, 42);

        public PreviewHostControl()
        {
            this.Dock = DockStyle.Fill;
            this.BackColor = _bgColor;

            _headerPanel = new Panel();
            _headerPanel.Dock = DockStyle.Top;
            _headerPanel.Height = 44;
            _headerPanel.Padding = new Padding(12, 8, 12, 8);
            _headerPanel.BackColor = Color.FromArgb(241, 245, 249);

            _badgeLabel = new Label();
            _badgeLabel.AutoSize = false;
            _badgeLabel.Width = 54;
            _badgeLabel.Height = 26;
            _badgeLabel.Left = 12;
            _badgeLabel.Top = 9;
            _badgeLabel.TextAlign = ContentAlignment.MiddleCenter;
            _badgeLabel.Font = new Font("Segoe UI", 9.5f, FontStyle.Bold);
            _badgeLabel.BackColor = Color.FromArgb(15, 23, 42);
            _badgeLabel.ForeColor = Color.White;

            _metaLabel = new Label();
            _metaLabel.Left = 76;
            _metaLabel.Top = 9;
            _metaLabel.Height = 26;
            _metaLabel.Width = 600;
            _metaLabel.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            _metaLabel.TextAlign = ContentAlignment.MiddleLeft;
            _metaLabel.Font = new Font("Segoe UI", 9.5f, FontStyle.Regular);
            _metaLabel.ForeColor = _fgColor;

            _headerPanel.Controls.Add(_badgeLabel);
            _headerPanel.Controls.Add(_metaLabel);

            _pictureBox = new PictureBox();
            _pictureBox.Dock = DockStyle.Fill;
            _pictureBox.SizeMode = PictureBoxSizeMode.Zoom;
            _pictureBox.BackColor = _bgColor;

            this.Controls.Add(_pictureBox);
            this.Controls.Add(_headerPanel);
        }

        public void SetAsset(DecodedDesignInfo info)
        {
            if (info == null) return;
            _badgeLabel.Text = info.FormatBadge;
            _metaLabel.Text = string.Format(
                CultureInfo.InvariantCulture,
                "{0}   |   {1}   |   {2:N1} KB",
                info.DimensionsText,
                info.DetailsText,
                info.StreamLength / 1024.0);

            Image prev = _pictureBox.Image;
            if (info.PreviewBitmap != null)
            {
                _pictureBox.Image = new Bitmap(info.PreviewBitmap);
            }
            else
            {
                _pictureBox.Image = null;
            }
            if (prev != null)
            {
                prev.Dispose();
            }
        }

        public void ApplyVisuals(Color bg, Color fg)
        {
            _bgColor = bg;
            _fgColor = fg;
            this.BackColor = bg;
            _pictureBox.BackColor = bg;
            _metaLabel.ForeColor = fg;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_pictureBox.Image != null)
                {
                    _pictureBox.Image.Dispose();
                    _pictureBox.Image = null;
                }
                if (_badgeLabel.Font != null) _badgeLabel.Font.Dispose();
                if (_metaLabel.Font != null) _metaLabel.Font.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    [ComVisible(true)]
    [ClassInterface(ClassInterfaceType.None)]
    [Guid("B8F5D023-4C9E-4A3B-A2D5-8E9F60315C22")]
    [ProgId("RawiPreview.PreviewHandler")]
    public sealed class RawiPreviewHandler :
        IInitializeWithStream,
        IPreviewHandler,
        IPreviewHandlerVisuals,
        IOleWindow,
        IObjectWithSite,
        IDisposable
    {
        private IStream _comStream;
        private IntPtr _parentHwnd = IntPtr.Zero;
        private RECT _bounds;
        private PreviewHostControl _hostControl;
        private object _site;

        public int Initialize(IStream pstream, uint grfMode)
        {
            ReleaseStream();
            _comStream = pstream;
            return _comStream != null ? 0 : unchecked((int)0x80004005);
        }

        public int SetWindow(IntPtr hwnd, ref RECT prc)
        {
            _parentHwnd = hwnd;
            _bounds = prc;
            EnsureControl();
            UpdateWindowBounds();
            return 0;
        }

        public int SetRect(ref RECT prc)
        {
            _bounds = prc;
            UpdateWindowBounds();
            return 0;
        }

        public int DoPreview()
        {
            try
            {
                EnsureControl();
                UpdateWindowBounds();

                long len;
                byte[] bytes = DesignStreamDecoder.ReadStreamSafely(_comStream, out len);
                using (DecodedDesignInfo info = DesignStreamDecoder.Decode(bytes, len, 1024, 1024))
                {
                    _hostControl.SetAsset(info);
                }

                ReleaseStream();
                return 0;
            }
            catch
            {
                ReleaseStream();
                return unchecked((int)0x80004005);
            }
        }

        public int Unload()
        {
            ReleaseStream();
            if (_hostControl != null)
            {
                if (!_hostControl.IsDisposed)
                {
                    _hostControl.Dispose();
                }
                _hostControl = null;
            }
            return 0;
        }

        public int SetFocus()
        {
            if (_hostControl != null && !_hostControl.IsDisposed)
            {
                _hostControl.Focus();
            }
            return 0;
        }

        public int QueryFocus(out IntPtr phwnd)
        {
            phwnd = (_hostControl != null && !_hostControl.IsDisposed) ? _hostControl.Handle : IntPtr.Zero;
            return 0;
        }

        public int TranslateAccelerator(ref MSG pmsg)
        {
            return 1; // S_FALSE
        }

        public int SetBackgroundColor(uint color)
        {
            EnsureControl();
            int r = (int)(color & 0xFF);
            int g = (int)((color >> 8) & 0xFF);
            int b = (int)((color >> 16) & 0xFF);
            Color bg = Color.FromArgb(r, g, b);
            Color fg = bg.GetBrightness() < 0.5f ? Color.White : Color.FromArgb(15, 23, 42);
            _hostControl.ApplyVisuals(bg, fg);
            return 0;
        }

        public int SetFont(ref LOGFONT plf)
        {
            return 0;
        }

        public int SetTextColor(uint color)
        {
            return 0;
        }

        public int GetWindow(out IntPtr phwnd)
        {
            phwnd = (_hostControl != null && !_hostControl.IsDisposed) ? _hostControl.Handle : IntPtr.Zero;
            return 0;
        }

        public int ContextSensitiveHelp(bool fEnterMode)
        {
            return unchecked((int)0x80004001); // E_NOTIMPL
        }

        public int SetSite(object pUnkSite)
        {
            if (_site != null && Marshal.IsComObject(_site))
            {
                Marshal.ReleaseComObject(_site);
            }
            _site = pUnkSite;
            return 0;
        }

        public int GetSite(ref Guid riid, out IntPtr ppvSite)
        {
            ppvSite = IntPtr.Zero;
            if (_site == null) return unchecked((int)0x80004005);
            IntPtr unk = Marshal.GetIUnknownForObject(_site);
            try
            {
                return Marshal.QueryInterface(unk, ref riid, out ppvSite);
            }
            finally
            {
                Marshal.Release(unk);
            }
        }

        private void EnsureControl()
        {
            if (_hostControl == null || _hostControl.IsDisposed)
            {
                _hostControl = new PreviewHostControl();
                IntPtr handle = _hostControl.Handle;
                if (_parentHwnd != IntPtr.Zero && handle != IntPtr.Zero)
                {
                    NativeMethods.SetParent(handle, _parentHwnd);
                }
            }
        }

        private void UpdateWindowBounds()
        {
            if (_hostControl == null || _hostControl.IsDisposed || _parentHwnd == IntPtr.Zero) return;
            int width = Math.Max(1, _bounds.right - _bounds.left);
            int height = Math.Max(1, _bounds.bottom - _bounds.top);
            NativeMethods.SetParent(_hostControl.Handle, _parentHwnd);
            NativeMethods.MoveWindow(_hostControl.Handle, _bounds.left, _bounds.top, width, height, true);
        }

        private void ReleaseStream()
        {
            if (_comStream != null)
            {
                if (Marshal.IsComObject(_comStream))
                {
                    Marshal.ReleaseComObject(_comStream);
                }
                _comStream = null;
            }
        }

        public void Dispose()
        {
            Unload();
            if (_site != null && Marshal.IsComObject(_site))
            {
                Marshal.ReleaseComObject(_site);
                _site = null;
            }
        }
    }
}
