<p align="center"><img src="branding/social.png" alt="DesignCodec" width="900"></p>

<div dir="rtl">

# DesignCodec | ديزاين كوديك

**بديل مجاني لعرض وتحويل ملفات التصميم جوّه مستكشف ويندوز** — PSD, PSB, AI, EPS, SVG

![معاينة حقيقية من فك الصيغ](docs/screenshots/linux_thumbs_sheet.png)

![شكل الملفات في المستكشف + قائمة التحويل](docs/screenshots/explorer_mock.png)

## المميزات

- **معاينة مصغّرة (Thumbnail)** لملفات التصميم جوّه مستكشف الملفات نفسه — من غير ما تفتح أي برنامج.
- **تحويل بين الصيغ** من قائمة كليك يمين: تحويل إلى PNG / JPG / PSD / PDF.
- **تثبيت مرة واحدة** من غير صلاحيات مسؤول: البرنامج بينسخ نفسه في مكان دائم ويفضل شغال بعد كل إعادة تشغيل.
- **واجهة تحويل عربية** مبنية بـ HTML/CSS حقيقي تقدر تعدّلها بنفسك (`src/ui/`).

![واجهة استوديو التحويل](docs/screenshots/ui_studio.png)

## الصيغ المدعومة

| | المدخل | الخرج |
|---|---|---|
| التصميم | PSD, PSB, AI (بتوافق PDF), EPS (بمعاينة مدمجة), SVG | PSD مبسّط (يفتح في فوتوشوب), PDF |
| الصور | PNG, JPG, BMP, TIFF, TGA, GIF | PNG, JPG, BMP, TIFF |

> ملاحظة بصراحة: مفيش تحويل "حقيقي" من صورة (Raster) لـ SVG/AI — أي أداة بتعمل كده بتلفّ الصورة بس. التتبع الفعلي (Vector Tracing) في خارطة الطريق.

## التثبيت

1. نزّل `DesignCodec-x64.zip` من صفحة [Releases](../../releases).
2. فك الضغط في أي مكان وشغّل `Install-DesignCodec.exe`.
3. وافق على إعادة تشغيل المستكشف — وبعدها افتح أي فولدر فيه ملفات تصميم وخلّي العرض "أيقونات كبيرة".

البرنامج بينسخ نفسه في `AppData\Local\DesignCodec`، فتقدر تمسح فولدر التحميل بعد التثبيت.
الإزالة من نفس المكان: `Uninstall-DesignCodec.exe`.

## البناء من المصدر

- الكود C++17 نظيف من غير اعتماديات تجارية، وبيتبني Cross-compile من لينكس عبر `scripts/build_win.sh` (llvm-mingw) لنسختي x64 وx86.
- الاعتماديات: psd_sdk ‏(BSD)، lunasvg/plutovg ‏(MIT)، PDFium ‏(BSD)، stb — التفاصيل في `LICENSES.txt`.

## خارطة الطريق

- [ ] معاينة كاملة في جزء المعاينة (Preview Pane)
- [ ] توصيل واجهة التحويل بنافذة ويندوز أصلية (WebView2)
- [ ] دعم EPS الكامل عبر Ghostscript (إضافة اختيارية)
- [ ] تحويل الصور إلى فيكتور (Tracing)
- [ ] نسخة 32 بت (جاهزة البناء بعد ثبات نسخة 64 بت)

## حالة الاختبار

فك الترميز والتحويل مُختبران بالبكسل على لينكس (كل ناتج اتفتح واتراجعت بكسلاته). تكامل مستكشف ويندوز مبني على واجهات Win32 القياسية وقيد الاختبار الميداني حالياً — جرّب وبلّغنا بأي مشكلة في Issues.

الترخيص: قيد التحديد. تراخيص مكتبات الطرف الثالث في `LICENSES.txt`.

</div>

---

# DesignCodec (English)

A free Windows shell extension that shows real thumbnails for design files (PSD, PSB, AI, EPS, SVG) inside File Explorer and converts between formats from the right-click menu (PNG / JPG / PSD / PDF out). One-time per-user install, no admin rights, survives restarts.

- Clean C++17 codebase; cross-builds from Linux via `scripts/build_win.sh` (llvm-mingw) for x64 and x86.
- Decode + convert pipeline is pixel-verified on Linux; Explorer integration is in field testing.
- Third-party components: psd_sdk (BSD), lunasvg/plutovg (MIT), PDFium (BSD), stb — see `LICENSES.txt`.
- Roadmap: Preview Pane handler, WebView2 converter UI host, optional Ghostscript add-on for full EPS, raster-to-vector tracing.
