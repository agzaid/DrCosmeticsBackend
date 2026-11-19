/*
 * File library: show a file the moment it is uploaded, and copy an address to the clipboard.
 *
 * The uploader (file-upload.js) has already stored the file by the time it says it has finished; the list is a page
 * of rows from the server, so the honest way to show new files in their place is to read the page again.
 */
(function () {
  'use strict';

  var uploads = document.querySelector('[data-file-uploads]');
  if (uploads) {
    uploads.addEventListener('luma:upload-finished', function (event) {
      if (event.detail.stored > 0) {
        window.location.reload();
      }
    });
  }

  document.addEventListener('click', function (event) {
    var button = event.target instanceof Element ? event.target.closest('[data-copy-address]') : null;
    if (!button || !navigator.clipboard) {
      return;
    }

    var original = button.textContent;
    var say = function (text) {
      button.textContent = text;
      window.setTimeout(function () {
        button.textContent = original;
      }, 1500);
    };

    // A browser may refuse the clipboard (no permission, not a secure origin); the address is on the row to select.
    navigator.clipboard.writeText(new URL(button.dataset.copyAddress, window.location.href).href).then(
      function () { say('Copied'); },
      function () { say('Press Ctrl+C'); },
    );
  });
})();
