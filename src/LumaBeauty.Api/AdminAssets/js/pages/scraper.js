/*
 * Price scraper page. Everything here is a convenience: without this script every button is an ordinary form post and
 * the page reloads with a notice.
 *
 *   form[data-scrape-form]   "Check price": posts in the background and fills the row in with what the server answers.
 *   [data-scrape-all]        "Check all linked pages" (hidden until this script runs): asks the server for every linked
 *                            variant (GET Targets) and checks them one after another. One request per page keeps each
 *                            request short, lets progress show and Stop work, and spares the shops: they are other
 *                            people's servers, so the pages are read one at a time with a pause in between.
 *
 * The page never works out a price or a gap. The server answers with the words to show, the same ones it renders, and
 * this script only puts them in the row (as text, never as markup).
 */
(function () {
  'use strict';

  var root = document.querySelector('[data-scraper]');
  if (!root || !window.LumaAdmin) {
    return;
  }

  var PAUSE_MS = 1000;
  // The address that checks one variant is the page's data-scrape-url plus "/" plus the variant's id. (Not a template
  // with a placeholder: the host lowercases every generated address, placeholder included.)
  var targetsUrl = root.dataset.targetsUrl;
  var scrapeUrl = root.dataset.scrapeUrl;

  // ------------------------------------------------------------------------------------------------------ helpers

  function rowFor(variantId) {
    var rows = root.querySelectorAll('tr[data-variant]');
    for (var i = 0; i < rows.length; i++) {
      if (rows[i].dataset.variant === variantId) {
        return rows[i];
      }
    }

    return null;
  }

  function field(row, name) {
    return row.querySelector('[data-field="' + name + '"]');
  }

  /** Shows the text in the named field, or hides the field when there is none. */
  function show(row, name, text) {
    var node = field(row, name);
    if (!node) {
      return;
    }

    var has = text !== null && text !== undefined && text !== '';
    node.hidden = !has;
    node.textContent = has ? text : '';
  }

  function fill(row, data) {
    show(row, 'price', data.priceText);
    show(row, 'checked', data.checkedText);
    show(row, 'applied', data.appliedText);
    show(row, 'error', data.errorText);

    var title = field(row, 'title');
    if (title) {
      title.hidden = !data.title;
      title.textContent = data.title || '';
      title.title = data.title || '';
    }

    var empty = field(row, 'empty');
    if (empty) {
      empty.hidden = !!(data.priceText || data.errorText);
    }

    var gap = field(row, 'gap');
    if (gap) {
      gap.hidden = !data.gapText;
      gap.textContent = data.gapText || '';
      gap.className = 'badge-soft badge-soft-' + (data.gapTone || 'secondary');
      gap.title = data.gapTitle || '';
    }

    var apply = row.querySelector('[data-apply-button]');
    if (apply) {
      apply.disabled = !data.canApply;
      apply.dataset.confirm = data.confirmText;
    }

    show(row, 'hint', data.canApply ? '' : data.applyHint);
  }

  function setBusy(row, busy) {
    row.classList.toggle('is-busy', busy);
    row.setAttribute('aria-busy', busy ? 'true' : 'false');

    var button = row.querySelector('[data-scrape-form] button[type="submit"]');
    if (!button) {
      return;
    }

    if (busy) {
      button.dataset.label = button.textContent;
      button.textContent = 'Checking\u2026';
    } else if (button.dataset.label) {
      button.textContent = button.dataset.label;
    }

    button.disabled = busy;
  }

  function check(variantId) {
    return window.LumaAdmin.request(scrapeUrl + '/' + encodeURIComponent(variantId), { method: 'POST' });
  }

  function pause(milliseconds) {
    return new Promise(function (resolve) {
      window.setTimeout(resolve, milliseconds);
    });
  }

  // ------------------------------------------------------------------------------------------ one row, in place

  // On the form's ancestor, in the bubbling phase: that is before the shared double-submit guard (on the document)
  // looks, and it sees a prevented submit and leaves the button alone. This script handles the busy state itself.
  root.addEventListener('submit', function (event) {
    var form = event.target;
    if (!(form instanceof HTMLFormElement) || !form.hasAttribute('data-scrape-form')) {
      return;
    }

    event.preventDefault();

    var row = form.closest('tr[data-variant]');
    if (!row || row.classList.contains('is-busy')) {
      return;
    }

    setBusy(row, true);
    check(row.dataset.variant)
      .then(function (data) {
        if (data) {
          fill(row, data);
        }
      })
      .catch(function (error) {
        show(row, 'error', error.message);
        var empty = field(row, 'empty');
        if (empty) {
          empty.hidden = true;
        }
      })
      .then(function () {
        setBusy(row, false);
      });
  });

  // ------------------------------------------------------------------------------------------------- all pages

  var allBox = root.querySelector('[data-scrape-all]');
  var startButton = root.querySelector('[data-scrape-all-start]');
  var stopButton = root.querySelector('[data-scrape-all-stop]');
  var progress = root.querySelector('[data-scrape-progress]');
  var bar = root.querySelector('[data-progress-bar]');
  var progressText = root.querySelector('[data-progress-text]');
  var running = false;
  var stopRequested = false;

  function setProgress(done, total, text) {
    var percent = total > 0 ? Math.round((done / total) * 100) : 0;
    bar.style.width = percent + '%';
    bar.parentElement.setAttribute('aria-valuenow', String(percent));
    progressText.textContent = text;
  }

  function runAll(targets) {
    running = true;
    stopRequested = false;
    startButton.disabled = true;
    stopButton.hidden = false;
    stopButton.disabled = false;
    progress.hidden = false;

    var found = 0;
    var without = 0;
    var done = 0;
    var abortedBecause = null;

    function finish() {
      running = false;
      startButton.disabled = false;
      stopButton.hidden = true;
      setProgress(
        done,
        targets.length,
        'Checked ' + done + ' of ' + targets.length + ': ' + found + ' with a price, ' + without + ' without.'
          + (stopRequested ? ' Stopped.' : '')
          + (abortedBecause ? ' ' + abortedBecause : ''));
    }

    function next(index) {
      if (index >= targets.length || stopRequested || abortedBecause) {
        finish();
        return Promise.resolve();
      }

      var target = targets[index];
      var row = rowFor(target.variantId);
      setProgress(index, targets.length, 'Checking ' + target.label + ' (' + (index + 1) + ' of ' + targets.length + ')');

      if (row) {
        setBusy(row, true);
      }

      return check(target.variantId)
        .then(function (data) {
          if (data && data.found) {
            found++;
          } else {
            without++;
          }

          if (data && row) {
            fill(row, data);
          }
        })
        .catch(function (error) {
          without++;

          if (error.status === 401 || error.status === 403) {
            abortedBecause = 'The sign-in ended; sign in again and reload the page.';
          } else if (row) {
            show(row, 'error', error.message);
          }
        })
        .then(function () {
          if (row) {
            setBusy(row, false);
          }

          done++;
          return pause(PAUSE_MS);
        })
        .then(function () {
          return next(index + 1);
        });
    }

    return next(0);
  }

  function startAll() {
    window.LumaAdmin.request(targetsUrl, { method: 'GET' })
      .then(function (targets) {
        if (!targets || targets.length === 0) {
          progress.hidden = false;
          setProgress(0, 0, 'No page is linked yet. Paste the other shop\'s page address on a row and save it.');
          return null;
        }

        return window.LumaAdmin
          .confirm(
            'Check ' + targets.length + ' linked page' + (targets.length === 1 ? '' : 's')
              + ' one after another? Each takes a few seconds, some shops take longer, and you can stop at any time.',
            'Start')
          .then(function (ok) {
            return ok ? runAll(targets) : null;
          });
      })
      .catch(function (error) {
        progress.hidden = false;
        setProgress(0, 0, error.message);
      });
  }

  if (allBox && startButton && stopButton && progress && bar && progressText) {
    allBox.hidden = false;

    startButton.addEventListener('click', function () {
      if (!running) {
        startAll();
      }
    });

    stopButton.addEventListener('click', function () {
      stopRequested = true;
      stopButton.disabled = true;
    });
  }
})();
