/*
 * Stock adjustment form: shows only the field of the chosen mode (add/remove units, or the counted stock) and previews
 * the stock the change would leave. The page works without this script (both fields are shown, and the server checks
 * everything); it is a convenience.
 */
(function () {
  'use strict';

  var radios = document.querySelectorAll('[data-stock-mode]');
  var panels = document.querySelectorAll('[data-mode-panel]');
  var preview = document.querySelector('[data-stock-preview]');
  var result = document.querySelector('[data-stock-result]');
  var delta = document.querySelector('[data-stock-delta]');
  var exact = document.querySelector('[data-stock-new]');
  if (!radios.length || !preview || !result) {
    return;
  }

  var current = parseInt(preview.getAttribute('data-current'), 10);

  function mode() {
    for (var i = 0; i < radios.length; i++) {
      if (radios[i].checked) {
        return radios[i].value;
      }
    }
    return 'delta';
  }

  function sync() {
    var selected = mode();
    for (var i = 0; i < panels.length; i++) {
      panels[i].hidden = panels[i].getAttribute('data-mode-panel') !== selected;
    }

    var field = selected === 'set' ? exact : delta;
    var typed = field && field.value.trim() !== '' ? parseInt(field.value, 10) : NaN;
    if (isNaN(typed) || isNaN(current)) {
      preview.hidden = true;
      return;
    }

    var after = selected === 'set' ? typed : current + typed;
    result.textContent = String(after);
    result.className = after < 0 ? 'text-danger' : '';
    preview.hidden = false;
  }

  for (var i = 0; i < radios.length; i++) {
    radios[i].addEventListener('change', sync);
  }
  if (delta) {
    delta.addEventListener('input', sync);
  }
  if (exact) {
    exact.addEventListener('input', sync);
  }
  sync();
})();
