/*
 * Order pages.
 *   data-print        on a button: print the page (the order slip).
 *   data-hex="#rrggbb" on an empty element: paint it with the shade's colour (a style attribute in the markup would be
 *                     a CSP matter, setting it from the script is not).
 * Both are conveniences: the pages work without this script, they just cannot print from the button or show the swatch.
 */
(function () {
  'use strict';

  document.addEventListener('click', function (event) {
    var target = event.target instanceof Element ? event.target.closest('[data-print]') : null;
    if (target) {
      event.preventDefault();
      window.print();
    }
  });

  var hex = /^#[0-9a-fA-F]{3,8}$/;
  document.querySelectorAll('[data-hex]').forEach(function (element) {
    var value = element.getAttribute('data-hex');
    if (value && hex.test(value)) {
      element.style.backgroundColor = value;
    }
  });
})();
