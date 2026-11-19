/*
 * Banner form: shows the picture whose address is typed or pasted, as soon as it looks like an address the server
 * accepts. An uploaded picture lands in the same field (file-upload.js fills it and raises an input event), so this
 * one listener covers both. The page works without this script; the preview is a convenience.
 */
(function () {
  'use strict';

  var input = document.querySelector('[data-banner-image-url]');
  var preview = document.querySelector('#banner-preview');
  if (!(input instanceof HTMLInputElement) || !(preview instanceof HTMLImageElement)) {
    return;
  }

  function looksLikeAddress(value) {
    return /^\/media\/\S+$/.test(value) || /^https:\/\/\S+$/i.test(value);
  }

  function sync() {
    var value = input.value.trim();
    if (looksLikeAddress(value)) {
      preview.src = value;
      preview.hidden = false;
    } else {
      preview.hidden = true;
    }
  }

  preview.addEventListener('error', function () {
    preview.hidden = true;
  });

  input.addEventListener('input', sync);
})();
