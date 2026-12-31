// Factory view of published FSCM schedules. All drill-down data comes from one period response.
function createScheduleBoard() {
  const picker = $('schedule-date');
  const totals = $('schedule-totals');
  const caption = $('schedule-caption');
  const output = $('schedule-rows');
  const today = () => new Date().toLocaleDateString('sv-SE', { timeZone: 'Asia/Ho_Chi_Minh' });
  const utc = iso => new Date(iso + 'T00:00:00Z');
  const addDays = (iso, n) => {
    const d = utc(iso);
    d.setUTCDate(d.getUTCDate() + n);
    return d.toISOString().slice(0, 10);
  };
  const number = n => n.toLocaleString('vi-VN');
  const sum = (items, by = x => x.cartonCount) => items.reduce((n, x) => n + by(x), 0);
  const supplemental = p => p.supplementalQuantity ?? 0;
  const produced = p => p.producedQuantity + supplemental(p);
  // Lượng còn thiếu được cộng từng ngày, kể cả khi một ngày khác đã sản xuất vượt lịch.
  const remaining = p => p.remainingQuantity ?? Math.max(0, p.cartonCount - p.producedQuantity);
  const weekday = iso => ['CN', 'T2', 'T3', 'T4', 'T5', 'T6', 'T7'][utc(iso).getUTCDay()];
  const nextMode = { year: 'month', month: 'week', week: 'day' };
  const modes = Object.keys(schedulePeriods);
  const params = new URLSearchParams(location.search);
  let mode = modes.includes(params.get('period')) ? params.get('period') : 'day';
  let plan, warningControl, loadId = 0, issuesOnly = false;
  const initial = params.get('date') || '';
  picker.value = /^\d{4}-\d\d-\d\d$/.test(initial) ? initial : today();
  if (!picker.value || !picker.validity.valid) picker.value = today();

  function action(text, handler, cls, label) {
    const b = el('button', text, cls);
    b.type = 'button';
    b.onclick = handler;
    if (label) b.setAttribute('aria-label', label);
    return b;
  }
  function rangeLabel(from, to) {
    if (from === to) return date(from);
    if (from.slice(0, 7) === to.slice(0, 7)) return from.slice(-2) + '–' + date(to);
    return date(from) + ' – ' + date(to);
  }
  function periodLabel(day) {
    if (!day) return 'Chọn ngày';
    if (mode === 'year') return 'Năm ' + day.slice(0, 4);
    if (mode === 'month') return 'Tháng ' + date(day).slice(3);
    if (mode === 'week') return plan ? rangeLabel(plan.from, plan.to) : 'Tuần của ' + date(day);
    const name = utc(day).toLocaleDateString('vi-VN', { weekday: 'long', timeZone: 'UTC' });
    return name.charAt(0).toUpperCase() + name.slice(1) + ', ' + date(day);
  }
  // Keep columns with no planned output so every SKU is aligned to the same dates.
  function columns(from, to) {
    if (mode === 'day') return [];
    if (mode === 'year') return Array.from({ length: 12 }, (_, i) => {
      const mm = String(i + 1).padStart(2, '0');
      return { start: from.slice(0, 5) + mm + '-01', label: 'T' + mm, title: 'Tháng ' + mm };
    });
    const cols = [];
    let start = from;
    while (start <= to) {
      const span = mode === 'month' ? (7 - utc(start).getUTCDay()) % 7 : 0;
      const len = Math.min(span, (utc(to) - utc(start)) / 86400000);
      const end = addDays(start, len);
      const label = mode === 'week' ? date(start).slice(0, 5) : start.slice(-2) + '–' + end.slice(-2);
      cols.push({ start, label, title: mode === 'week' ? weekday(start) : (len + 1) + ' ngày' });
      if (end === to) break;
      start = addDays(end, 1);
    }
    return cols;
  }

  function showSupplement(container, count) {
    if (count) container.append(el('span', 'Gồm ' + number(count) + ' thùng bổ sung', 'px-extra'));
  }
  function summary(products, issues, visible) {
    function stat(name, count, unit, cls = '') {
      const box = el('div', null, 'px-stat ' + cls);
      box.append(el('span', name), el('b', number(count)), el('small', ' ' + unit));
      return box;
    }
    const actual = stat('Đã sản xuất', sum(products, produced), 'thùng');
    showSupplement(actual, sum(products, supplemental));
    totals.replaceChildren(stat('Kế hoạch', plan.cartonCount, 'thùng'), actual,
      stat('Còn phải làm', sum(products, remaining), 'thùng', 'px-left'));
    if (issues.length) {
      warningControl = action(null, toggleIssues, 'px-warning');
      warningControl.id = 'px-issues';
      warningControl.setAttribute('aria-pressed', String(issuesOnly));
      warningControl.append(el('span', 'Thiếu quy cách đóng gói', 'px-label'),
        el('strong', issues.length + ' SKU · ' + number(sum(issues)) + ' thùng'));
      totals.append(warningControl);
    }
    const legend = el('div', null, 'px-legend');
    const text = { day: 'Sản lượng', week: 'Kế hoạch theo ngày', month: 'Kế hoạch theo tuần', year: 'Kế hoạch theo tháng' };
    legend.append(el('b', issuesOnly ? visible.length + '/' + products.length + ' SKU · ' + number(sum(visible)) + ' thùng' : products.length + ' SKU'));
    if (mode !== 'day') {
      const wh = new Set(visible.flatMap(p => p.warehouses.map(w => w.warehouseId)));
      legend.append(el('span', '· ' + wh.size + ' kho nhận'));
    }
    legend.append(el('span', '· ' + text[mode] + ' (thùng)'));
    caption.hidden = false;
    caption.replaceChildren(legend);
    if (issuesOnly) caption.append(action('Thiếu quy cách ×', toggleIssues, 'px-clear', 'Bỏ lọc thiếu quy cách'));
  }
  function toggleIssues() {
    issuesOnly = !issuesOnly;
    render();
    warningControl.focus({ preventScroll: true });
  }
  function cell(node, cls, header = false) {
    const td = el(header ? 'th' : 'td', null, cls);
    if (header) td.setAttribute('scope', 'col');
    if (node instanceof Node) td.append(node);
    else td.textContent = node;
    return td;
  }
  function mobile(text) {
    const label = el('span', text, 'px-mobilelabel');
    label.setAttribute('aria-hidden', 'true');
    return label;
  }
  function skuRow(p) {
    const row = el('tr', null, 'px-sku');
    row.setAttribute('data-sku', p.sku);
    row.setAttribute('data-qty', p.cartonCount);
    const open = action(null, () => warehouseDialog.show(p, plan, null, open), 'px-line',
      'Xem phân bổ kho · ' + p.sku + ' · ' + p.productName + ' · ' + p.cartonCount + ' thùng');
    open.setAttribute('data-expand', p.sku);
    open.setAttribute('aria-haspopup', 'dialog');
    const product = el('span', null, 'px-prod');
    const sku = el('span', p.sku, 'px-code');
    sku.append(el('span', p.warehouses.length + ' kho', 'px-openwh'));
    if (!p.unitsPerCarton && mode !== 'day') {
      const warn = el('span', '⚠', 'px-issue');
      warn.title = 'Thiếu quy cách đóng gói';
      warn.setAttribute('aria-label', warn.title);
      sku.append(warn);
    }
    product.append(sku, el('span', p.productName, 'px-name'));
    open.append(product);
    row.append(cell(open));
    row.onclick = e => {
      if (!e.target.closest('button, .px-zero, .px-action')) open.click();
    };
    return row;
  }
  function quantityCell(name, n, cls) {
    const td = cell(number(n), cls);
    td.prepend(mobile(name));
    return td;
  }
  function dayRow(p) {
    const row = skuRow(p);
    const left = remaining(p);
    const actual = quantityCell('Đã sản xuất', produced(p), 'px-done');
    showSupplement(actual, supplemental(p));
    row.append(quantityCell('Kế hoạch', p.cartonCount, 'px-total'), actual, quantityCell('Còn lại', left, 'px-rest'));
    const [text, cls] = !p.unitsPerCarton ? ['⚠ Thiếu quy cách', 'px-alert']
      : p.producedQuantity > p.cartonCount ? ['Vượt ' + number(p.producedQuantity - p.cartonCount) + ' thùng', 'px-alert']
      : left === 0 ? ['✓ Hoàn thành', 'px-ok']
      : produced(p) ? ['◉ Đang sản xuất', 'px-going'] : ['○ Chưa bắt đầu', 'px-wait'];
    row.append(cell(el('span', text, cls), 'px-state'));
    const label = left === 0 ? 'Sản xuất bổ sung' : 'Ghi nhận lô';
    const blocked = !p.unitsPerCarton ? 'Thiếu quy cách đóng gói'
      : !p.productId || !p.productionScheduleId || !p.publishedVersion ? 'Chưa xác định được lịch sản xuất' : '';
    const trigger = action(label, () => openScheduleProduction(p, plan.from, trigger),
      left === 0 ? 'px-produce px-supplement' : 'px-produce', label + ' · ' + p.sku + (blocked ? ' · ' + blocked : ''));
    trigger.setAttribute('data-produce', p.sku);
    trigger.setAttribute('aria-haspopup', 'dialog');
    trigger.disabled = !!blocked;
    if (blocked) trigger.title = blocked;
    const controls = cell(trigger, 'px-action');
    if (blocked && p.unitsPerCarton) controls.append(el('span', blocked, 'px-alert'));
    row.append(controls);
    return row;
  }
  function matrixRows(products, head, body, grid) {
    const cols = columns(plan.from, plan.to);
    if (mode !== 'year') grid.style.setProperty('--n', cols.length);
    const totalsRow = el('tr', null, 'px-totals');
    totalsRow.append(cell(issuesOnly ? 'Theo bộ lọc' : 'Tổng kế hoạch'));
    const sums = cols.map(() => 0);
    body.append(totalsRow);
    for (const p of products) {
      const row = skuRow(p);
      const buckets = new Map(p.buckets.map(b => [b.from, b]));
      cols.forEach(({ start, label }, i) => {
        const bucket = buckets.get(start);
        let entry;
        if (bucket?.cartonCount) {
          sums[i] += bucket.cartonCount;
          entry = action(number(bucket.cartonCount), () => warehouseDialog.show(p, bucket, nextMode[mode], entry),
            'px-cell', p.sku + ' · ' + rangeLabel(start, bucket.to) + ' · ' + number(bucket.cartonCount) + ' thùng · Xem kho');
          entry.setAttribute('aria-haspopup', 'dialog');
        } else entry = el('span', '–', 'px-zero');
        entry.setAttribute('data-cell', p.sku);
        entry.setAttribute('data-col', i);
        entry.prepend(mobile(label));
        row.append(cell(entry));
      });
      const total = cell(el('strong', number(p.cartonCount)), 'px-grand');
      total.append(mobile('thùng'));
      row.append(total);
      body.append(row);
    }
    cols.forEach(({ start, label, title }, i) => {
      const jump = action(null, () => {
        $('schedule-' + nextMode[mode]).focus();
        return navigate(nextMode[mode], start);
      }, 'px-daylink', 'Xem ' + schedulePeriods[nextMode[mode]] + ' ' + date(start));
      jump.setAttribute('data-jump', i);
      if (mode !== 'year') jump.append(el('span', title));
      jump.append(el('b', label));
      head.append(cell(jump, '', true));
      const n = cell(number(sums[i]));
      if (mode === 'year') n.prepend(mobile(label));
      totalsRow.append(n);
    });
    head.append(cell('Tổng', 'px-grand', true));
    totalsRow.append(cell(number(sum(products)), 'px-grand'));
  }
  function render() {
    const products = plan.products;
    if (!products.length) {
      output.replaceChildren(el('p', 'Không có sản lượng cần thực hiện theo lịch đã duyệt trong kỳ này.', 'empty'));
      return;
    }
    const issues = products.filter(p => !p.unitsPerCarton);
    if (!issues.length) issuesOnly = false;
    const visible = issuesOnly ? issues : products;
    bindListExport('schedule', 'Lịch sản xuất', ['SKU', 'Sản phẩm', 'Kế hoạch', 'Đã sản xuất', 'Còn lại'],
      visible.map(product => [product.sku, product.productName, product.cartonCount, produced(product), remaining(product)]));
    summary(products, issues, visible);
    const grid = el('table', null, mode === 'day' ? 'px-day' : 'px-matrix px-' + mode);
    grid.setAttribute('aria-label', 'Sản lượng theo SKU · ' + rangeLabel(plan.from, plan.to) + ' · đơn vị thùng');
    const head = el('tr'), thead = el('thead'), body = el('tbody');
    head.append(cell('SKU / Sản phẩm', '', true));
    thead.append(head);
    grid.append(thead, body);
    if (mode === 'day') {
      head.append(cell('Kế hoạch', 'px-total', true), cell('Đã sản xuất', 'px-done', true),
        cell('Còn lại', 'px-rest', true), cell('Trạng thái', 'px-state', true), cell('Thao tác', 'px-action', true));
      const sorted = [...visible].sort((a, b) => Number(!a.unitsPerCarton) - Number(!b.unitsPerCarton) || b.cartonCount - a.cartonCount);
      for (const p of sorted) body.append(dayRow(p));
    } else matrixRows(visible, head, body, grid);
    output.replaceChildren(grid);
  }

  async function load() {
    const token = ++loadId;
    const day = picker.value;
    plan = null;
    $('export-schedule').disabled = true;
    if ($('px-modal').open) $('px-modal').close();
    totals.replaceChildren();
    caption.hidden = true;
    $('schedule-prev').disabled = $('schedule-next').disabled = true;
    for (const key of modes) $('schedule-' + key).setAttribute('aria-pressed', String(key === mode));
    if (!day || !picker.validity.valid) {
      $('schedule-range').textContent = 'Chọn ngày';
      output.replaceChildren(el('p', 'Chọn ngày để xem kế hoạch.', 'empty'));
      return;
    }
    params.set('date', day);
    params.set('period', mode);
    history.replaceState(null, '', location.pathname + '?' + params + location.hash);
    $('schedule-range').textContent = periodLabel(day);
    output.replaceChildren(el('p', 'Đang tải lịch sản xuất…', 'empty'));
    try {
      const query = mode === 'month' ? '/calendar?month=' + day.slice(0, 7) + '-01' : '?period=' + mode + '&date=' + day;
      const result = await api('/api/production-schedules' + query);
      if (token !== loadId) return;
      plan = result;
      $('schedule-prev').disabled = plan.from === '0001-01-01';
      $('schedule-next').disabled = plan.to === '9999-12-31';
      $('schedule-range').textContent = periodLabel(day);
      render();
    } catch (error) {
      if (token !== loadId) return;
      totals.replaceChildren();
      caption.hidden = true;
      output.replaceChildren(el('p', 'Không tải được lịch sản xuất. ' + error.message, 'error'));
    }
  }
  function navigate(key, day) {
    mode = key;
    picker.value = day;
    return load();
  }
  const warehouseDialog = createWarehouseDialog({ navigate, number, sum, rangeLabel });
  for (const key of modes) $('schedule-' + key).onclick = () => navigate(key, picker.value || today());
  $('schedule-prev').onclick = () => navigate(mode, addDays(plan.from, -1));
  $('schedule-next').onclick = () => navigate(mode, addDays(plan.to, 1));
  $('schedule-current').onclick = () => navigate('day', today());
  $('schedule-refresh').onclick = picker.onchange = load;
  return load;
}

function createWarehouseDialog({ navigate, number, sum, rangeLabel }) {
  const dialog = $('px-modal');
  const search = $('px-search');
  const pageSize = 5;
  const byName = new Intl.Collator('vi', { numeric: true, sensitivity: 'base' });
  const fold = value => value.toLowerCase().normalize('NFD').replace(/[\u0300-\u036f]/g, '').replace(/đ/g, 'd').replace(/[^a-z0-9]/g, '');
  let warehouses, page, sort, ascending, trigger;

  function render() {
    const query = fold(search.value);
    const matches = warehouses.filter(w => !query || fold(w.warehouseCode).includes(query) || fold(w.warehouseName).includes(query));
    const compare = (a, b) => byName.compare(a.warehouseName, b.warehouseName);
    matches.sort((a, b) => (sort === 'name' ? compare(a, b) : a.cartonCount - b.cartonCount) * (ascending ? 1 : -1) || compare(a, b));
    const start = page * pageSize;
    const rows = matches.slice(start, start + pageSize);
    $('px-bins').replaceChildren(...rows.map(w => {
      const row = el('tr');
      row.setAttribute('data-wh', w.warehouseCode);
      row.setAttribute('data-qty', w.cartonCount);
      const name = el('td', w.warehouseName);
      name.append(el('span', w.warehouseCode));
      row.append(name, el('td', number(w.cartonCount)));
      return row;
    }));
    for (const key of ['name', 'qty']) {
      const active = key === sort;
      const head = key === 'name' ? $('px-whhead') : $('px-qtyhead');
      head.setAttribute('aria-sort', active ? (ascending ? 'ascending' : 'descending') : 'none');
      $('px-order-' + key).textContent = active ? (ascending ? '↑' : '↓') : '↕';
    }
    const pages = Math.ceil(matches.length / pageSize);
    $('px-erase').hidden = !search.value;
    $('px-none').hidden = matches.length > 0;
    $('px-pages').hidden = pages <= 1;
    $('px-prev').disabled = !page;
    $('px-next').disabled = page + 1 >= pages;
    $('px-pos').textContent = (page + 1) + ' / ' + pages;
    const range = pages > 1 ? (start + 1) + '–' + (start + rows.length) + ' / ' : '';
    $('px-results').textContent = range + (query ? matches.length + '/' + warehouses.length + ' kho · ' + number(sum(matches)) + ' thùng' : matches.length + ' kho');
  }
  function firstPage() {
    page = 0;
    render();
  }
  function show(product, period, drill, origin) {
    trigger = origin;
    const directory = new Map(product.warehouses.map(w => [w.warehouseId, w]));
    warehouses = drill ? period.destinations.map(d => ({ ...directory.get(d.warehouseId), cartonCount: d.cartonCount }))
      : product.warehouses;
    const quantity = drill ? period.cartonCount : product.cartonCount;
    $('px-item').textContent = product.sku;
    $('px-when').textContent = rangeLabel(period.from, period.to);
    $('px-product').textContent = product.productName;
    $('px-allocation').textContent = number(quantity) + ' thùng · ' + warehouses.length + ' kho';
    $('px-hint').hidden = !!product.unitsPerCarton;
    $('px-hint').textContent = product.unitsPerCarton ? '' : 'Cần cấu hình quy cách đóng gói trong Master Data trước khi sản xuất.';
    $('px-deeper').hidden = !drill;
    if (drill) {
      $('px-drill').textContent = 'Xem ' + schedulePeriods[drill].toLowerCase() + ' của ' + date(period.from) + ' →';
      $('px-drill').onclick = () => {
        dialog.close();
        $('schedule-' + drill).focus();
        return navigate(drill, period.from);
      };
    }
    search.value = '';
    sort = 'qty';
    ascending = false;
    firstPage();
    dialog.showModal();
    dialog.scrollTop = 0;
    if (!globalThis.matchMedia?.('(pointer:coarse)').matches) search.focus({ preventScroll: true });
  }
  for (const key of ['name', 'qty']) {
    $('px-sort-' + key).onclick = () => {
      ascending = sort === key ? !ascending : key === 'name';
      sort = key;
      firstPage();
    };
  }
  search.oninput = firstPage;
  $('px-erase').onclick = $('px-reset-search').onclick = () => {
    search.value = '';
    firstPage();
    search.focus();
  };
  function changePage(delta) {
    page += delta;
    render();
    if ($('px-prev').disabled) $('px-next').focus();
    if ($('px-next').disabled) $('px-prev').focus();
  }
  $('px-prev').onclick = () => changePage(-1);
  $('px-next').onclick = () => changePage(1);
  $('px-close').onclick = () => dialog.close();
  dialog.addEventListener('close', () => {
    trigger?.focus({ preventScroll: true });
    trigger = null;
  });
  dialog.onclick = event => {
    if (event.target !== dialog) return;
    const r = dialog.getBoundingClientRect();
    if (event.clientX < r.left || event.clientX > r.right || event.clientY < r.top || event.clientY > r.bottom) dialog.close();
  };
  dialog.onkeydown = event => {
    if (event.key === 'Escape') {
      event.preventDefault();
      dialog.close();
    }
  };
  return { show };
}
