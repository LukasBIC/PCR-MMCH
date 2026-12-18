// Stránka se souborem ve stavu „Kontroluje se“ (atribut data-scan-pending) se každých 5 s obnoví, dokud antivir
// nedokončí kontrolu. Během nahrávání (upload.js nastaví body.dataset.uploading) se neobnovuje.
(function () {
  'use strict';
  if (!document.querySelector('[data-scan-pending]')) return;
  window.setInterval(function () {
    if (document.body.dataset.uploading === '1') return;
    if (document.activeElement && /^(INPUT|TEXTAREA|SELECT)$/.test(document.activeElement.tagName)) return;
    window.location.reload();
  }, 5000);
})();
