/*
 * Product form: everything here is done in the page and posted with the ordinary form, so nothing is sent until "Save".
 *
 *  - Images: add, remove and reorder the address rows (the first row is the cover), keep the thumbnails in step with the
 *    address typed, and preview files chosen for upload.
 *  - Variants: add a row for a new variant, remove one that is not saved yet, keep the colour picker and hex text in step.
 *
 * Fields are posted as Images[0], Images[1]... and Variants[0].Sku, Variants[1].Sku... The model binder needs those
 * indexes to run from 0 without gaps, so every add, remove and move renumbers the rows.
 */
(function () {
  'use strict';

  var hexPattern = /^#[0-9a-fA-F]{6}$/;

  function renumber(rows, rewrite) {
    rows.forEach(function (row, index) {
      [row].concat(Array.prototype.slice.call(row.querySelectorAll('*'))).forEach(function (element) {
        ['name', 'id', 'for', 'data-valmsg-for'].forEach(function (attribute) {
          var value = element.getAttribute(attribute);
          if (value) {
            element.setAttribute(attribute, rewrite(value, index));
          }
        });
      });
    });
  }

  // ----------------------------------------------------------------------------------------------------- images

  var images = document.querySelector('[data-images]');
  if (images) {
    var imageList = images.querySelector('[data-image-list]');
    var imageTemplate = images.querySelector('[data-image-template]');

    var imageRows = function () {
      return Array.prototype.slice.call(imageList.querySelectorAll('[data-image-row]'));
    };

    var refreshImages = function () {
      var rows = imageRows();
      renumber(rows, function (value, index) {
        return value.replace(/Images\[\d+\]/g, 'Images[' + index + ']');
      });
      rows.forEach(function (row, index) {
        row.querySelector('[data-image-cover]').hidden = index !== 0;
        var url = row.querySelector('[data-image-url]').value.trim();
        var thumb = row.querySelector('[data-image-thumb]');
        if (url) {
          thumb.src = url;
        } else {
          thumb.removeAttribute('src');
        }
        thumb.hidden = !url;
      });
    };

    images.addEventListener('click', function (event) {
      var button = event.target instanceof Element ? event.target.closest('button') : null;
      if (!button) {
        return;
      }

      var row = button.closest('[data-image-row]');
      if (button.hasAttribute('data-image-add')) {
        var fresh = imageTemplate.content.firstElementChild.cloneNode(true);
        imageList.appendChild(fresh);
        refreshImages();
        fresh.querySelector('[data-image-url]').focus();
      } else if (row && button.hasAttribute('data-image-remove')) {
        row.remove();
        refreshImages();
      } else if (row && button.hasAttribute('data-image-up') && row.previousElementSibling) {
        imageList.insertBefore(row, row.previousElementSibling);
        refreshImages();
      } else if (row && button.hasAttribute('data-image-down') && row.nextElementSibling) {
        imageList.insertBefore(row.nextElementSibling, row);
        refreshImages();
      }
    });

    images.addEventListener('input', function (event) {
      if (event.target instanceof Element && event.target.hasAttribute('data-image-url')) {
        refreshImages();
      }
    });

    var uploadInput = images.querySelector('[data-upload-input]');
    var previews = images.querySelector('[data-upload-previews]');
    if (uploadInput && previews) {
      uploadInput.addEventListener('change', function () {
        previews.querySelectorAll('img').forEach(function (preview) {
          URL.revokeObjectURL(preview.src);
        });
        previews.replaceChildren();

        Array.prototype.forEach.call(uploadInput.files, function (file) {
          var preview = document.createElement('img');
          preview.className = 'thumb';
          preview.alt = file.name;
          preview.title = file.name;
          preview.src = URL.createObjectURL(file);
          previews.appendChild(preview);
        });
      });
    }

    refreshImages();
  }

  // --------------------------------------------------------------------------------------------------- variants

  var variants = document.querySelector('[data-variants]');
  if (variants) {
    var variantList = variants.querySelector('[data-variant-list]');
    var variantTemplate = variants.querySelector('[data-variant-template]');

    var refreshVariants = function () {
      renumber(Array.prototype.slice.call(variantList.querySelectorAll('[data-variant-row]')), function (value, index) {
        return value.replace(/Variants\[\d+\]/g, 'Variants[' + index + ']').replace(/Variants_\d+__/g, 'Variants_' + index + '__');
      });
    };

    variants.addEventListener('click', function (event) {
      var button = event.target instanceof Element ? event.target.closest('button') : null;
      if (!button) {
        return;
      }

      if (button.hasAttribute('data-variant-add')) {
        var fresh = variantTemplate.content.querySelector('tr').cloneNode(true);
        variantList.appendChild(fresh);
        refreshVariants();
        fresh.querySelector('input:not([type="hidden"])').focus();
      } else if (button.hasAttribute('data-variant-remove')) {
        // Only rows that are not saved yet carry a remove button; saved variants can only be switched off.
        var row = button.closest('[data-variant-row]');
        if (row && row.dataset.existing !== 'true') {
          row.remove();
          refreshVariants();
        }
      }
    });

    variants.addEventListener('input', function (event) {
      var field = event.target;
      if (!(field instanceof HTMLInputElement)) {
        return;
      }

      var row = field.closest('[data-variant-row]');
      if (!row) {
        return;
      }

      var picker = row.querySelector('[data-hex-picker]');
      var text = row.querySelector('[data-hex-text]');
      if (field === picker) {
        text.value = picker.value.toUpperCase();
      } else if (field === text && hexPattern.test(text.value.trim())) {
        picker.value = text.value.trim();
      }
    });

    refreshVariants();
  }
})();
