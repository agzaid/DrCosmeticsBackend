/*
 * Behaviour shared by every administration page. Loaded by the layout with a plain <script src>: the host's
 * Content-Security-Policy (script-src 'self') forbids inline scripts, inline event handlers and javascript: links, so
 * pages describe what they want with data-* attributes and this file (or a page script in js/pages/) acts on them.
 *
 *   data-confirm="Question?"       on a <form> or a submit button: ask first (Bootstrap modal), submit only on "Confirm".
 *   data-confirm-ok="Delete"       the confirm button's text (default "Confirm").
 *   data-auto-submit               on a field inside a form: submit the form when the value changes (filters).
 *   data-image-preview="#img-id"   on a file input: show the chosen image in that <img> before it is uploaded.
 *   data-no-guard                  on a form: allow submitting it more than once (the default disables its buttons).
 *
 * For scripts that talk to the server: LumaAdmin.request(url, { method, body }) sends JSON (or FormData) with the
 * antiforgery token and resolves with the parsed JSON answer. LumaAdmin.confirm(message, okLabel) asks the same
 * question as data-confirm and resolves with true or false, for a page script that starts something on a click.
 */
(function () {
  'use strict';

  var confirmed = new WeakSet();

  function csrfToken() {
    var meta = document.querySelector('meta[name="csrf-token"]');
    return meta ? meta.getAttribute('content') : '';
  }

  function request(url, options) {
    options = options || {};
    var init = {
      method: options.method || 'POST',
      credentials: 'same-origin',
      headers: {
        'Accept': 'application/json',
        'X-Requested-With': 'XMLHttpRequest',
        'X-XSRF-TOKEN': csrfToken()
      }
    };

    if (options.body instanceof FormData) {
      init.body = options.body;
    } else if (options.body !== undefined) {
      init.headers['Content-Type'] = 'application/json';
      init.body = JSON.stringify(options.body);
    }

    return fetch(url, init).then(function (response) {
      return response.text().then(function (text) {
        var data = null;
        if (text && (response.headers.get('Content-Type') || '').indexOf('json') !== -1) {
          data = JSON.parse(text);
        }

        if (!response.ok) {
          var error = new Error((data && (data.detail || data.title)) || 'The request failed (' + response.status + ').');
          error.status = response.status;
          error.data = data;
          throw error;
        }

        return data;
      });
    });
  }

  function askConfirmation(message, okLabel) {
    var element = document.getElementById('confirmModal');
    if (!element || !window.bootstrap) {
      return Promise.resolve(window.confirm(message));
    }

    return new Promise(function (resolve) {
      var accepted = false;
      var shown = false;
      var accept = element.querySelector('[data-confirm-accept]');
      var modal = window.bootstrap.Modal.getOrCreateInstance(element);

      element.querySelector('[data-confirm-message]').textContent = message;
      accept.textContent = okLabel || 'Confirm';

      // Bootstrap ignores hide() while the dialog is still fading in, and a click that arrives then would be lost
      // with the button dead afterwards. The answer is remembered and the dialog closed as soon as it is open.
      function onShown() {
        shown = true;
        if (accepted) {
          modal.hide();
        }
      }

      function onAccept() {
        accepted = true;
        if (shown) {
          modal.hide();
        }
      }

      function onHidden() {
        accept.removeEventListener('click', onAccept);
        element.removeEventListener('shown.bs.modal', onShown);
        resolve(accepted);
      }

      accept.addEventListener('click', onAccept);
      element.addEventListener('shown.bs.modal', onShown, { once: true });
      element.addEventListener('hidden.bs.modal', onHidden, { once: true });

      modal.show();
    });
  }

  // Capture phase, so the question comes before any other submit handler (and before the double-submit guard).
  document.addEventListener('submit', function (event) {
    var form = event.target;
    if (!(form instanceof HTMLFormElement)) {
      return;
    }

    if (confirmed.has(form)) {
      confirmed.delete(form);
      return;
    }

    var submitter = event.submitter;
    var source = submitter && submitter.dataset.confirm ? submitter : form;
    var message = source.dataset.confirm;
    if (!message) {
      return;
    }

    event.preventDefault();
    askConfirmation(message, source.dataset.confirmOk).then(function (ok) {
      if (ok) {
        confirmed.add(form);
        form.requestSubmit(submitter);
      }
    });
  }, true);

  // A second click on a slow save must not post the form twice. The buttons are disabled after the browser has
  // collected the form data (a disabled submit button would otherwise drop its own name and value).
  document.addEventListener('submit', function (event) {
    var form = event.target;
    if (event.defaultPrevented || !(form instanceof HTMLFormElement) || 'noGuard' in form.dataset) {
      return;
    }

    window.setTimeout(function () {
      form.querySelectorAll('button[type="submit"], input[type="submit"]').forEach(function (button) {
        button.disabled = true;
      });
    }, 0);
  });

  // Coming back with the browser's Back button restores the page from cache with its buttons still disabled.
  window.addEventListener('pageshow', function (event) {
    if (event.persisted) {
      document.querySelectorAll('form button[type="submit"]:disabled, form input[type="submit"]:disabled').forEach(function (button) {
        button.disabled = false;
      });
    }
  });

  document.addEventListener('change', function (event) {
    var field = event.target;
    if (!(field instanceof HTMLElement)) {
      return;
    }

    if ('autoSubmit' in field.dataset && field.form) {
      field.form.requestSubmit();
    }

    if (field instanceof HTMLInputElement && field.type === 'file' && field.dataset.imagePreview) {
      var target = document.querySelector(field.dataset.imagePreview);
      var file = field.files && field.files[0];
      if (target instanceof HTMLImageElement && file) {
        if (target.dataset.objectUrl) {
          URL.revokeObjectURL(target.dataset.objectUrl);
        }

        target.dataset.objectUrl = URL.createObjectURL(file);
        target.src = target.dataset.objectUrl;
        target.hidden = false;
      }
    }
  });

  window.LumaAdmin = { csrfToken: csrfToken, request: request, confirm: askConfirmation };
})();
