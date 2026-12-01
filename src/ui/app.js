// DesignCodec studio UI - talks to the native host via window.chrome.webview
// when running inside the app, and works as a plain preview page otherwise.
const dz = document.getElementById('dropzone');
const btn = document.getElementById('convertBtn');

function hostCall(msg) {
  if (window.chrome && window.chrome.webview) {
    window.chrome.webview.postMessage(msg);
    return true;
  }
  return false; // preview mode (browser), no native host
}

dz.addEventListener('dragover', e => { e.preventDefault(); });
dz.addEventListener('drop', e => {
  e.preventDefault();
  const paths = [...e.dataTransfer.files].map(f => f.path || f.name);
  hostCall({ cmd: 'addFiles', paths });
});

btn.addEventListener('click', () => {
  if (!hostCall({ cmd: 'convertAll' })) {
    btn.textContent = 'وضع المعاينة — التحويل يعمل داخل التطبيق';
    setTimeout(() => (btn.textContent = 'حوّل الملفات'), 1800);
  }
});
