// Nahrávání videí v kroku 2 průvodce. Soubor se posílá jako tělo požadavku (prohlížeč ho čte z disku
// po částech), průběh zobrazuje XMLHttpRequest. Kontroly zde jsou jen pro pohodlí – rozhoduje server.
(function () {
  'use strict';
  var root = document.getElementById('uploader');
  if (!root) return;

  var input = document.getElementById('filesInput');
  var dropzone = document.getElementById('dropzone');
  var queue = document.getElementById('uploadQueue');
  var url = root.dataset.uploadUrl;
  var maxFile = Number(root.dataset.maxFile);
  var maxCase = Number(root.dataset.maxCase);
  var used = Number(root.dataset.used);
  var extensions = root.dataset.extensions.split(',');
  var token = root.querySelector('input[name="__RequestVerificationToken"]').value;
  var pending = [];
  var busy = false;
  var current = null;

  function formatSize(bytes) {
    var gb = 1024 * 1024 * 1024;
    if (bytes >= gb) return (bytes / gb).toFixed(2).replace('.', ',') + ' GB';
    return Math.max(0.01, bytes / (1024 * 1024)).toFixed(1).replace('.', ',') + ' MB';
  }

  function el(tag, cls, text) {
    var e = document.createElement(tag);
    if (cls) e.className = cls;
    if (text !== undefined) e.textContent = text;
    return e;
  }

  function addItem(file) {
    var item = el('div', 'fileitem upload-item');
    var meta = el('div', 'meta');
    meta.appendChild(el('b', null, file.name));
    var status = el('small', null, formatSize(file.size) + ' · čeká ve frontě');
    meta.appendChild(status);
    var progress = el('progress');
    progress.max = 100;
    progress.value = 0;
    meta.appendChild(progress);
    var cancel = el('button', 'btn btn-sm btn-secondary', 'Zrušit');
    cancel.type = 'button';
    item.appendChild(meta);
    item.appendChild(cancel);
    queue.appendChild(item);
    return { file: file, item: item, status: status, progress: progress, cancel: cancel, xhr: null, done: false };
  }

  function finish(entry, ok, message) {
    entry.done = true;
    entry.item.classList.add(ok ? 'ok' : 'error');
    entry.status.textContent = formatSize(entry.file.size) + ' · ' + message;
    entry.cancel.remove();
    entry.progress.remove();
  }

  function validate(file, plannedBytes) {
    var dot = file.name.lastIndexOf('.');
    var ext = dot >= 0 ? file.name.substring(dot).toLowerCase() : '';
    if (extensions.indexOf(ext) < 0) return 'Nepodporovaný typ souboru (povoleno: ' + extensions.join(', ') + ').';
    if (file.size === 0) return 'Soubor je prázdný.';
    if (file.size > maxFile) return 'Soubor je větší než limit ' + formatSize(maxFile) + '.';
    if (used + plannedBytes + file.size > maxCase) return 'Překročen limit velikosti případu ' + formatSize(maxCase) + '.';
    return null;
  }

  function enqueue(files) {
    var planned = pending.filter(function (p) { return !p.done; }).reduce(function (s, p) { return s + p.file.size; }, 0);
    Array.prototype.forEach.call(files, function (file) {
      var entry = addItem(file);
      var problem = validate(file, planned);
      if (problem) { finish(entry, false, problem); return; }
      planned += file.size;
      entry.cancel.addEventListener('click', function () {
        if (entry.xhr) entry.xhr.abort();
        else finish(entry, false, 'zrušeno');
      });
      pending.push(entry);
    });
    next();
  }

  function next() {
    if (busy) return;
    var entry = pending.find(function (p) { return !p.done; });
    if (!entry) {
      delete document.body.dataset.uploading;
      if (pending.length > 0) {
        // Všechny soubory zpracovány – načíst stránku znovu se stavem ze serveru.
        queue.appendChild(el('p', 'alertline', 'Hotovo, aktualizuji seznam…'));
        window.setTimeout(function () { window.location.reload(); }, 800);
      }
      return;
    }
    busy = true;
    document.body.dataset.uploading = '1';
    current = entry;
    var xhr = new XMLHttpRequest();
    entry.xhr = xhr;
    xhr.open('POST', url + '?name=' + encodeURIComponent(entry.file.name));
    xhr.setRequestHeader('Content-Type', 'application/octet-stream');
    xhr.setRequestHeader('RequestVerificationToken', token);
    xhr.upload.addEventListener('progress', function (e) {
      if (!e.lengthComputable) return;
      var pct = Math.floor(e.loaded / e.total * 100);
      entry.progress.value = pct;
      entry.status.textContent = formatSize(entry.file.size) + ' · nahráno ' + pct + ' %';
    });
    xhr.addEventListener('load', function () {
      var msg = 'Neočekávaná odpověď serveru (' + xhr.status + ').';
      try { msg = JSON.parse(xhr.responseText).message || msg; } catch (ignored) { /* ne-JSON odpověď proxy */ }
      if (xhr.status === 413 && msg.indexOf('limit') < 0) msg = 'Soubor je příliš velký pro server nebo proxy.';
      var ok = xhr.status >= 200 && xhr.status < 300;
      if (ok) used += entry.file.size;
      finish(entry, ok, msg);
      done();
    });
    xhr.addEventListener('error', function () { finish(entry, false, 'Spojení se serverem bylo přerušeno.'); done(); });
    xhr.addEventListener('abort', function () { finish(entry, false, 'zrušeno'); done(); });
    entry.status.textContent = formatSize(entry.file.size) + ' · nahrávám…';
    xhr.send(entry.file);
  }

  function done() {
    busy = false;
    current = null;
    next();
  }

  input.addEventListener('change', function () {
    if (input.files.length) enqueue(input.files);
    input.value = '';
  });
  ['dragenter', 'dragover'].forEach(function (t) {
    dropzone.addEventListener(t, function (e) { e.preventDefault(); dropzone.classList.add('drag'); });
  });
  ['dragleave', 'drop'].forEach(function (t) {
    dropzone.addEventListener(t, function (e) { e.preventDefault(); dropzone.classList.remove('drag'); });
  });
  dropzone.addEventListener('drop', function (e) {
    if (e.dataTransfer && e.dataTransfer.files.length) enqueue(e.dataTransfer.files);
  });
  window.addEventListener('beforeunload', function (e) {
    if (current) { e.preventDefault(); e.returnValue = ''; }
  });
})();
