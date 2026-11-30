(function () {
  'use strict';
  var KEY = 'openchatter-lang';
  var buttons = document.querySelectorAll('.lang button');
  var translatable = document.querySelectorAll('[data-en]');
  var os = detectOS();
  var currentLang = 'id';

  // Teks Indonesia ditulis langsung di HTML (tetap terbaca tanpa JavaScript); simpan sebelum diganti.
  translatable.forEach(function (el) { el.setAttribute('data-id', el.textContent); });

  // ---------- deteksi sistem operasi ----------
  function detectOS() {
    var ua = navigator.userAgent || '';
    var uad = navigator.userAgentData;
    if (/Windows Phone/i.test(ua)) return { name: 'Windows Phone', supported: false };
    if (/Android/i.test(ua)) return { name: 'Android', supported: false };
    if (/iPhone|iPad|iPod/i.test(ua) || (/Macintosh/i.test(ua) && navigator.maxTouchPoints > 1))
      return { name: 'iOS/iPadOS', supported: false };
    if (/CrOS/i.test(ua)) return { name: 'ChromeOS', supported: false };
    if (/Windows/i.test(ua) || (uad && uad.platform === 'Windows')) return { name: 'Windows', supported: true };
    if (/Mac OS X|Macintosh/i.test(ua)) return { name: 'macOS', supported: false };
    if (/Linux|X11/i.test(ua)) return { name: 'Linux', supported: false };
    return { name: '', supported: true }; // tidak diketahui: tetap tampilkan unduhan
  }

  function renderOS() {
    document.getElementById('download-box').hidden = !os.supported;
    document.getElementById('unsupported').hidden = os.supported;
    if (!os.supported) {
      document.getElementById('os-line').textContent = currentLang === 'id'
        ? 'Anda menggunakan ' + os.name + '.'
        : 'You are using ' + os.name + '.';
    }
  }

  // ---------- ukuran dan checksum (release.js dibuat oleh Installer\update-website.ps1) ----------
  function renderRelease() {
    var release = window.RELEASE;
    if (!release) return;
    document.querySelectorAll('[data-size]').forEach(function (el) {
      var bytes = release[el.getAttribute('data-size')].bytes;
      el.textContent = (bytes / 1048576).toLocaleString(currentLang, { maximumFractionDigits: 1 }) + ' MB';
    });
    document.querySelectorAll('[data-hash]').forEach(function (el) {
      el.textContent = release[el.getAttribute('data-hash')].sha256;
    });
  }

  // ---------- bahasa ----------
  function setLanguage(lang, remember) {
    currentLang = lang;
    document.documentElement.lang = lang;
    translatable.forEach(function (el) { el.textContent = el.getAttribute('data-' + lang); });
    buttons.forEach(function (b) { b.setAttribute('aria-pressed', String(b.dataset.lang === lang)); });
    document.title = 'Open Chatter 2.0 — ' + (lang === 'id' ? 'Unduh' : 'Download');
    renderOS();
    renderRelease();
    if (remember) {
      try { localStorage.setItem(KEY, lang); } catch (e) { /* penyimpanan bisa diblokir */ }
    }
  }

  var lang = '';
  try { lang = localStorage.getItem(KEY) || ''; } catch (e) { /* abaikan */ }
  if (lang !== 'id' && lang !== 'en') {
    lang = /^(id|ms)/i.test(navigator.language || 'id') ? 'id' : 'en';
  }
  buttons.forEach(function (b) {
    b.addEventListener('click', function () { setLanguage(b.dataset.lang, true); });
  });
  setLanguage(lang, false);

  document.getElementById('year').textContent = new Date().getFullYear();
})();
