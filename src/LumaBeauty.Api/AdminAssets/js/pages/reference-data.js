/*
 * Brand and category forms: show the image behind a pasted address next to the field. Choosing a file is handled by
 * admin.js (data-image-preview on the file input); this covers the address field.
 *
 *   data-url-preview="#preview-id"   on the address input: keep that <img> showing the address while it is typed.
 *
 * Only paths on this site and http(s) addresses are previewed. The page works without this script.
 */
(function () {
  'use strict';

  function previewable(value) {
    return /^\/(?![/\\])/.test(value) || /^https?:\/\/\S+$/i.test(value);
  }

  function bind(input) {
    var target = document.querySelector(input.dataset.urlPreview);
    if (!(target instanceof HTMLImageElement)) {
      return;
    }

    input.addEventListener('input', function () {
      var value = input.value.trim();
      if (previewable(value)) {
        target.src = value;
        target.hidden = false;
      } else {
        target.hidden = true;
        target.removeAttribute('src');
      }
    });
  }

  document.querySelectorAll('[data-url-preview]').forEach(bind);
})();
