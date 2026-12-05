/*
 * New-order page. What the administrator does here happens in the page and is posted with the ordinary form:
 *
 *  - Items: a search box finds products on sale (GET FindVariants); picking one adds a row, or raises the quantity of
 *    the row that is already there.
 *  - Figures: whenever a row, the coupon or the delivery switch changes, the rows are sent to the server (POST Preview)
 *    and the answer is shown. The page never works out a price: the server prices the order again when it is placed.
 *  - Customer: a search box finds a registered customer (GET FindCustomers); picking one attaches the account and
 *    offers the customer's saved addresses (GET CustomerAddresses) to fill the delivery fields from.
 *
 * Rows are posted as Lines[0].VariantId, Lines[0].Quantity, Lines[1].VariantId ... The model binder needs those
 * indexes to run from 0 without gaps, so every add and remove renumbers the rows.
 */
(function () {
  'use strict';

  var form = document.querySelector('[data-order-entry]');
  if (!form || !window.LumaAdmin) {
    return;
  }

  var MIN_SEARCH = 2;
  var MAX_QUANTITY = 99;
  var LOW_STOCK = 5;
  var SEPARATOR = ' \u00B7 ';

  var urls = {
    variants: form.dataset.variantsUrl,
    customers: form.dataset.customersUrl,
    addresses: form.dataset.addressesUrl,
    preview: form.dataset.previewUrl
  };

  // ------------------------------------------------------------------------------------------------------ helpers

  function el(tag, className, text) {
    var node = document.createElement(tag);
    if (className) {
      node.className = className;
    }
    if (text !== undefined && text !== null) {
      node.textContent = text;
    }
    return node;
  }

  function clear(node) {
    while (node.firstChild) {
      node.removeChild(node.firstChild);
    }
  }

  function setText(root, selector, text) {
    var node = root.querySelector(selector);
    if (node) {
      node.textContent = text;
    }
  }

  function debounce(action, wait) {
    var timer = null;
    return function () {
      if (timer) {
        window.clearTimeout(timer);
      }
      timer = window.setTimeout(action, wait);
    };
  }

  function join(parts) {
    return parts.filter(function (part) { return part; }).join(SEPARATOR);
  }

  function get(url) {
    return window.LumaAdmin.request(url, { method: 'GET' });
  }

  /** A list of search results floating under its search box; closes on Escape and on a click anywhere else. */
  function Dropdown(list) {
    this.list = list;
  }

  Dropdown.prototype.show = function () { this.list.hidden = false; };
  Dropdown.prototype.hide = function () { this.list.hidden = true; };
  Dropdown.prototype.reset = function () { clear(this.list); this.hide(); };
  Dropdown.prototype.message = function (text) {
    clear(this.list);
    this.list.appendChild(el('div', 'list-group-item text-muted small', text));
    this.show();
  };

  // ------------------------------------------------------------------------------------------------------- items

  var lineBody = form.querySelector('[data-lines]');
  var lineTemplate = form.querySelector('[data-line-template]');
  var emptyRow = form.querySelector('[data-lines-empty]');
  var variantInput = form.querySelector('[data-variant-search]');
  var variants = new Dropdown(form.querySelector('[data-variant-results]'));
  var variantTicket = 0;

  function rows() {
    return Array.prototype.slice.call(lineBody.querySelectorAll('[data-line]'));
  }

  function rowFor(variantId) {
    return rows().filter(function (row) { return row.dataset.variantId === variantId; })[0] || null;
  }

  function renumber() {
    rows().forEach(function (row, index) {
      row.querySelectorAll('[name^="Lines["]').forEach(function (field) {
        field.name = field.name.replace(/^Lines\[\d+\]/, 'Lines[' + index + ']');
      });
    });
  }

  function refreshEmpty() {
    emptyRow.hidden = rows().length > 0;
  }

  function showVariants(items) {
    clear(variants.list);

    if (items.length === 0) {
      variants.message('No product on sale matches that.');
      return;
    }

    items.forEach(function (item) {
      var soldOut = item.stock <= 0;
      var button = el('button', 'list-group-item list-group-item-action entry-result');
      button.type = 'button';
      button.disabled = soldOut;
      button.dataset.variantId = item.variantId;

      if (item.image) {
        var image = el('img', 'thumb');
        image.src = item.image;
        image.alt = '';
        image.loading = 'lazy';
        button.appendChild(image);
      }

      var body = el('span', 'entry-result-body');
      body.appendChild(el('span', 'fw-semibold d-block', item.name));
      body.appendChild(el('span', 'small text-muted d-block', join([item.brand, item.shade, item.size, item.sku])));
      button.appendChild(body);

      var side = el('span', 'entry-result-side');
      side.appendChild(el('span', 'money d-block', item.price));
      side.appendChild(el(
        'span',
        'small ' + (soldOut ? 'text-danger' : item.stock <= LOW_STOCK ? 'text-warning' : 'text-muted'),
        soldOut ? 'Out of stock' : item.stock + ' in stock'));
      button.appendChild(side);

      button.addEventListener('click', function () { addItem(item); });
      variants.list.appendChild(button);
    });

    variants.show();
  }

  function searchVariants() {
    var term = variantInput.value.trim();
    if (term.length < MIN_SEARCH) {
      variants.reset();
      return;
    }

    var ticket = ++variantTicket;
    get(urls.variants + '?q=' + encodeURIComponent(term))
      .then(function (items) {
        if (ticket === variantTicket) {
          showVariants(items);
        }
      })
      .catch(function (error) {
        if (ticket === variantTicket) {
          variants.message(error.message);
        }
      });
  }

  function addItem(item) {
    var existing = rowFor(item.variantId);

    if (existing) {
      var quantity = existing.querySelector('[data-line-qty]');
      quantity.value = Math.min(MAX_QUANTITY, (parseInt(quantity.value, 10) || 0) + 1);
    } else {
      var row = lineTemplate.content.cloneNode(true).querySelector('[data-line]');
      row.dataset.variantId = item.variantId;
      row.querySelector('input[name$=".VariantId"]').value = item.variantId;
      setText(row, '[data-line-name]', item.name);
      setText(row, '[data-line-meta]', join([item.brand, item.shade, item.size]));
      setText(row, '[data-line-sku]', item.sku);
      setText(row, '[data-line-price]', item.price);
      setText(row, '[data-line-total]', '-');

      var image = row.querySelector('[data-line-image]');
      if (item.image && image) {
        image.src = item.image;
        image.hidden = false;
      }

      lineBody.appendChild(row);
      renumber();
    }

    variantInput.value = '';
    variants.reset();
    refreshEmpty();
    schedulePreview();
    variantInput.focus();
  }

  variantInput.addEventListener('input', debounce(searchVariants, 250));
  variantInput.addEventListener('keydown', function (event) {
    if (event.key === 'Enter') {
      event.preventDefault();
    } else if (event.key === 'Escape') {
      variants.hide();
    }
  });

  lineBody.addEventListener('click', function (event) {
    var remove = event.target.closest('[data-line-remove]');
    if (!remove) {
      return;
    }

    remove.closest('[data-line]').remove();
    renumber();
    refreshEmpty();
    schedulePreview();
  });

  lineBody.addEventListener('input', function (event) {
    if (event.target.matches('[data-line-qty]')) {
      schedulePreview();
    }
  });

  // ----------------------------------------------------------------------------------------------------- figures

  var coupon = form.querySelector('[data-coupon]');
  var waive = form.querySelector('[data-waive]');
  var issues = form.querySelector('[data-issues]');
  var previewTicket = 0;

  function setTotal(name, text) {
    form.querySelectorAll('[data-total="' + name + '"]').forEach(function (node) {
      node.textContent = text;
    });
  }

  function showIssues(messages) {
    clear(issues);
    messages.forEach(function (message) {
      issues.appendChild(el('div', 'alert alert-warning py-2 mb-0 small', message));
    });
  }

  function showDiscount(text, code) {
    form.querySelectorAll('[data-total-row="discount"]').forEach(function (node) {
      node.hidden = !text;
    });
    setTotal('discount', text || '');
    setTotal('code', code || '');
  }

  /** No figures to show: nothing to price yet, or the server could not price what is there. */
  function showUnknown(messages) {
    setTotal('subtotal', '-');
    setTotal('delivery', '-');
    setTotal('total', '-');
    showDiscount(null, null);
    showIssues(messages);
    rows().forEach(function (row) {
      setText(row, '[data-line-total]', '-');
    });
  }

  function showTotals(answer) {
    if (!answer.ok) {
      showUnknown([answer.message]);
      return;
    }

    var totals = answer.totals;
    setTotal('subtotal', totals.subtotal);
    setTotal('delivery', totals.delivery);
    setTotal('total', totals.total);
    showDiscount(totals.discount, totals.discountCode);
    showIssues(totals.issues);

    totals.lines.forEach(function (line) {
      var row = rowFor(line.variantId);
      if (!row) {
        return;
      }

      setText(row, '[data-line-price]', line.unitPrice);
      setText(row, '[data-line-total]', line.lineTotal);

      var warning = row.querySelector('[data-line-warning]');
      var short = Number(row.querySelector('[data-line-qty]').value) > line.stock;
      warning.textContent = short ? 'Only ' + line.stock + ' in stock' : '';
      warning.hidden = !short;
    });
  }

  /** The rows as the server wants them, or null when a quantity is not a whole number from 1 to 99. */
  function collectLines() {
    var lines = [];
    var valid = true;

    rows().forEach(function (row) {
      var raw = row.querySelector('[data-line-qty]').value.trim();
      var quantity = Number(raw);
      if (raw === '' || !Number.isInteger(quantity) || quantity < 1 || quantity > MAX_QUANTITY) {
        valid = false;
        return;
      }

      lines.push({ variantId: row.querySelector('input[name$=".VariantId"]').value, quantity: quantity });
    });

    return valid ? lines : null;
  }

  function refreshTotals() {
    var ticket = ++previewTicket;
    var lines = collectLines();

    if (lines === null) {
      showUnknown(['Quantities must be whole numbers from 1 to ' + MAX_QUANTITY + '.']);
      return;
    }

    if (lines.length === 0) {
      showUnknown([]);
      return;
    }

    form.classList.add('is-pricing');
    window.LumaAdmin.request(urls.preview, {
      method: 'POST',
      body: {
        lines: lines,
        discountCode: coupon.value.trim() || null,
        waiveDeliveryFee: waive.checked,
        governorate: form.elements.Governorate.value || null
      }
    })
      .then(function (answer) {
        if (ticket === previewTicket) {
          showTotals(answer);
        }
      })
      .catch(function (error) {
        if (ticket === previewTicket) {
          showUnknown([error.message]);
        }
      })
      .then(function () {
        if (ticket === previewTicket) {
          form.classList.remove('is-pricing');
        }
      });
  }

  var schedulePreview = debounce(refreshTotals, 300);

  coupon.addEventListener('input', schedulePreview);
  coupon.addEventListener('keydown', function (event) {
    if (event.key === 'Enter') {
      event.preventDefault();
      refreshTotals();
    }
  });
  waive.addEventListener('change', refreshTotals);
  form.elements.Governorate.addEventListener('change', refreshTotals);

  // -------------------------------------------------------------------------------------------------- customer

  var customerId = form.querySelector('[data-customer-id]');
  var customerChip = form.querySelector('[data-customer-chip]');
  var customerName = form.querySelector('[data-customer-name]');
  var customerFinder = form.querySelector('[data-customer-finder]');
  var customerInput = form.querySelector('[data-customer-search]');
  var customerNote = form.querySelector('[data-customer-note]');
  var customers = new Dropdown(form.querySelector('[data-customer-results]'));
  var customerTicket = 0;

  var savedBox = form.querySelector('[data-saved-addresses]');
  var savedSelect = form.querySelector('[data-address-select]');
  var saved = [];

  var fields = {
    fullName: form.elements.FullName,
    mobileNumber: form.elements.MobileNumber,
    governorate: form.elements.Governorate,
    city: form.elements.City,
    streetAddress: form.elements.StreetAddress,
    buildingApt: form.elements.BuildingApt,
    deliveryNotes: form.elements.DeliveryNotes
  };

  function fillIfEmpty(field, value) {
    if (value && !field.value.trim()) {
      field.value = value;
    }
  }

  function applyAddress(address) {
    fields.fullName.value = address.fullName || '';
    fields.mobileNumber.value = address.mobileNumber || '';
    fields.city.value = address.city || '';
    fields.streetAddress.value = address.streetAddress || '';
    fields.buildingApt.value = address.buildingApt || '';
    fields.deliveryNotes.value = address.deliveryNotes || '';

    // A governorate the list does not know (typed through the API long ago) stays selectable.
    var known = Array.prototype.some.call(fields.governorate.options, function (option) {
      return option.value === address.governorate;
    });
    if (!known && address.governorate) {
      var added = el('option', '', address.governorate);
      added.value = address.governorate;
      fields.governorate.appendChild(added);
    }
    fields.governorate.value = address.governorate || '';
    // The delivery fee depends on the governorate, so the totals are priced again.
    fields.governorate.dispatchEvent(new Event('change'));
  }

  function deliveryIsEmpty() {
    return !fields.governorate.value && !fields.city.value.trim() && !fields.streetAddress.value.trim();
  }

  function offerAddresses(addresses, fill) {
    saved = addresses;
    clear(savedSelect);

    if (addresses.length === 0) {
      savedBox.hidden = true;
      return;
    }

    var placeholder = el('option', '', 'Choose a saved address');
    placeholder.value = '';
    savedSelect.appendChild(placeholder);

    addresses.forEach(function (address, index) {
      var option = el('option', '', address.label + (address.isDefault ? ' (default)' : ''));
      option.value = String(index);
      savedSelect.appendChild(option);
    });
    savedBox.hidden = false;

    if (fill && deliveryIsEmpty()) {
      var preferred = addresses.filter(function (address) { return address.isDefault; })[0] || addresses[0];
      applyAddress(preferred);
      savedSelect.value = String(addresses.indexOf(preferred));
    }
  }

  function loadAddresses(id, fill) {
    customerNote.hidden = true;
    get(urls.addresses + '?customerId=' + encodeURIComponent(id))
      .then(function (book) {
        if (customerId.value !== book.id) {
          return;
        }

        if (fill) {
          fillIfEmpty(fields.fullName, book.fullName);
          fillIfEmpty(fields.mobileNumber, book.mobile);
        }
        offerAddresses(book.addresses, fill);
      })
      .catch(function () {
        // The customer stays attached; only the shortcut to their saved addresses is missing.
        customerNote.hidden = false;
      });
  }

  function chooseCustomer(customer) {
    customerId.value = customer.id;
    customerName.textContent = (customer.fullName || customer.email) + ' (' + customer.email + ')';
    customerChip.hidden = false;
    customerFinder.hidden = true;
    customerInput.value = '';
    customers.reset();
    loadAddresses(customer.id, true);
  }

  function clearCustomer() {
    customerId.value = '';
    customerChip.hidden = true;
    customerFinder.hidden = false;
    customerNote.hidden = true;
    savedBox.hidden = true;
    saved = [];
    clear(savedSelect);
    customerInput.focus();
  }

  function showCustomers(items) {
    clear(customers.list);

    if (items.length === 0) {
      customers.message('No registered customer matches that.');
      return;
    }

    items.forEach(function (customer) {
      var button = el('button', 'list-group-item list-group-item-action entry-result');
      button.type = 'button';
      button.dataset.customerId = customer.id;

      var body = el('span', 'entry-result-body');
      body.appendChild(el('span', 'fw-semibold d-block', customer.fullName || customer.email));
      body.appendChild(el('span', 'small text-muted d-block', join([customer.email, customer.mobile])));
      button.appendChild(body);

      if (customer.cannotSignIn) {
        button.appendChild(el('span', 'badge-soft badge-soft-warning', 'Blocked or locked'));
      }

      button.addEventListener('click', function () { chooseCustomer(customer); });
      customers.list.appendChild(button);
    });

    customers.show();
  }

  function searchCustomers() {
    var term = customerInput.value.trim();
    if (term.length < MIN_SEARCH) {
      customers.reset();
      return;
    }

    var ticket = ++customerTicket;
    get(urls.customers + '?q=' + encodeURIComponent(term))
      .then(function (items) {
        if (ticket === customerTicket) {
          showCustomers(items);
        }
      })
      .catch(function (error) {
        if (ticket === customerTicket) {
          customers.message(error.message);
        }
      });
  }

  customerInput.addEventListener('input', debounce(searchCustomers, 250));
  customerInput.addEventListener('keydown', function (event) {
    if (event.key === 'Enter') {
      event.preventDefault();
    } else if (event.key === 'Escape') {
      customers.hide();
    }
  });
  form.querySelector('[data-customer-clear]').addEventListener('click', clearCustomer);

  savedSelect.addEventListener('change', function () {
    if (savedSelect.value !== '' && saved[Number(savedSelect.value)]) {
      applyAddress(saved[Number(savedSelect.value)]);
    }
  });

  // The page can open with a customer already attached (a new order from the customer's page, or a form shown
  // again after a refusal): offer their addresses without touching what is typed.
  if (customerId.value) {
    loadAddresses(customerId.value, false);
  }

  // ------------------------------------------------------------------------------------------------ shared

  document.addEventListener('click', function (event) {
    [variants, customers].forEach(function (dropdown) {
      if (!dropdown.list.hidden && !dropdown.list.parentNode.contains(event.target)) {
        dropdown.hide();
      }
    });
  });
})();
