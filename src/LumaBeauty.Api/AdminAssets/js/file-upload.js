/*
 * The file uploader shared by every administration form (the markup is Views/Shared/_Uploader.cshtml).
 *
 * A chosen file is sent to the files API at once — POST /api/v1/files/images or /documents, with the antiforgery
 * token — and the address that comes back is put into the form's address field. The form therefore never carries
 * bytes, and the storefront's uploads and the administration's go through exactly the same rules: the same folder,
 * the same record in the document schema, the same formats, the same refusals.
 *
 *   data-uploader                     the control's root.
 *   data-uploader-kind="images"       which route takes it: images or documents.
 *   data-uploader-target="#ImageUrl"  the field that receives the address (optional).
 *   data-uploader-preview="#preview"  an <img> that shows what was stored (optional).
 *
 * Each stored file also raises "luma:file-uploaded" on the root, bubbling, with the API's answer in event.detail, for
 * a page that needs more than one field filled (the product form adds a row per file). When a batch ends, for any
 * reason, "luma:upload-finished" follows with how many were stored (the library reloads its list on it).
 */
(function () {
  'use strict';

  /** The server words every refusal, in the language the request asked for; the field message is the precise one. */
  function refusal(error) {
    var problem = error && error.data;
    var fields = problem && problem.errors;
    if (fields && Array.isArray(fields.file) && fields.file.length > 0) {
      return fields.file[0];
    }

    return (problem && (problem.detail || problem.title)) || error.message || 'The file could not be uploaded.';
  }

  function bind(root) {
    var input = root.querySelector('[data-uploader-input]');
    if (!input) {
      return;
    }

    var status = root.querySelector('[data-uploader-status]');
    var error = root.querySelector('[data-uploader-error]');
    var kind = root.dataset.uploaderKind === 'documents' ? 'documents' : 'images';

    function say(element, text) {
      if (element) {
        element.textContent = text || '';
        element.hidden = !text;
      }
    }

    function store(file) {
      var body = new FormData();
      body.append('file', file);
      return window.LumaAdmin.request('/api/v1/files/' + kind, { body: body });
    }

    function accept(stored) {
      var target = root.dataset.uploaderTarget ? document.querySelector(root.dataset.uploaderTarget) : null;
      if (target) {
        target.value = stored.url;

        // Other scripts (the address preview, the product rows) listen for a typed address; a filled one is the same.
        target.dispatchEvent(new Event('input', { bubbles: true }));
      }

      var preview = root.dataset.uploaderPreview ? document.querySelector(root.dataset.uploaderPreview) : null;
      if (preview instanceof HTMLImageElement && stored.kind === 'image') {
        preview.src = stored.url;
        preview.hidden = false;
      }

      root.dispatchEvent(new CustomEvent('luma:file-uploaded', { bubbles: true, detail: stored }));
    }

    input.addEventListener('change', function () {
      var files = Array.prototype.slice.call(input.files || []);
      if (files.length === 0) {
        return;
      }

      input.disabled = true;
      say(error, '');

      function done(stored) {
        input.disabled = false;
        input.value = '';
        root.dispatchEvent(new CustomEvent('luma:upload-finished', { bubbles: true, detail: { stored: stored } }));
      }

      // One at a time: the order files are added in is the order they were chosen, which for a product is the order
      // the images appear in. A refusal stops the rest, so nothing is stored behind a file the server would not take.
      var index = 0;
      var next = function () {
        if (index >= files.length) {
          say(status, files.length === 1 ? 'Uploaded ' + files[0].name + '.' : 'Uploaded ' + files.length + ' files.');
          done(index);
          return;
        }

        var file = files[index];
        say(status, 'Uploading ' + file.name + (files.length > 1 ? ' (' + (index + 1) + ' of ' + files.length + ')' : '') + '...');
        store(file).then(
          function (stored) {
            index += 1;
            accept(stored);
            next();
          },
          function (failure) {
            say(status, '');
            say(error, files.length === 1 ? refusal(failure) : file.name + ': ' + refusal(failure));
            done(index);
          },
        );
      };

      next();
    });
  }

  document.querySelectorAll('[data-uploader]').forEach(bind);
})();
