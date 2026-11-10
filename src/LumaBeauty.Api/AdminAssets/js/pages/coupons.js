/*
 * Coupon form: the "largest discount" field only means something for a percentage coupon, so it is hidden for a fixed
 * amount. The page works without this script (the field is simply always shown); it is a convenience.
 */
(function () {
  'use strict';

  var type = document.querySelector('[data-coupon-type]');
  var cap = document.querySelector('[data-coupon-cap]');
  if (!type || !cap) {
    return;
  }

  function sync() {
    cap.hidden = type.value !== 'percentage';
  }

  type.addEventListener('change', sync);
  sync();
})();
