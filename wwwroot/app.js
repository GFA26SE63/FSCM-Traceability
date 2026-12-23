const $ = id => document.getElementById(id);
const pagePath = location.pathname === '/master-data' && location.hash === '#factory-transport'
  ? '/master-data/transport' : location.pathname;
let page = ({
  '/production': 'production', '/production-schedules': 'production-schedules', '/production-replenishments': 'replenishments', '/issuance': 'issuance',
  '/traceability': 'traceability', '/master-data': 'master-data', '/master-data/transport': 'master-transport',
  '/master-data/synchronization': 'master-sync', '/reports': 'reports'
})[pagePath] || 'production';
const pageTitles = {
  production: 'Lô đã sản xuất', 'production-schedules': 'Lịch sản xuất', replenishments: 'Sản xuất bù hàng', issuance: 'Phát hành đến kho',
  traceability: 'Truy xuất nguồn gốc', 'master-data': 'Cấu hình line và quy chuẩn sản xuất',
  'master-transport': 'Xe và tài xế', 'master-sync': 'Đồng bộ dữ liệu', reports: 'Báo cáo nhà máy'
};
const masterPages = ['master-data', 'master-transport', 'master-sync'];
let batches = [], warehouses = [], catalogProducts = [], standards = { packagingSpecs: [], lineRules: [] }, editingRuleLine = 'A', ruleDraftIds = new Set(), skuPickerTarget = 'production', selected = '', busy = false, operation = null, batchView = null;
let readyCartons = [], dispatchQuantities = new Map(), dispatchNotes = [], dispatchOperation;
const DISPATCH_PAGE_SIZE = 10;
let dispatchPage = 1, dispatchTotal = 0, dispatchRequest = 0;
let dispatchDetailRequest = 0, traceRequest = 0, standardsRequest = 0;
let standardsReady = false;
let currentIssuanceSubtab = 'ready-pallets';
let mapping = { level: 'cartons', pallet: '', carton: '', search: '', page: 1, pageSize: 50 };
const status = { Packed: 'Sẵn sàng xuất', Dispatched: 'Đã xuất nhà máy', Received: 'Đã có kết quả nhận' };
const dispatchStatusMap = {
  Dispatched: { text: 'Đang vận chuyển', badge: 'badge-warning' },
  PartiallyReceived: { text: 'Đã nhận một phần', badge: 'badge-info' },
  Received: { text: 'Đã nhận kho', badge: 'badge-success' }
};

function el(tag, text, className) { const e = document.createElement(tag); if (text != null) e.textContent = text; if (className) e.className = className; return e; }
function notice(text, error = false) { for (const id of ['notice', 'batch-notice']) { const n = $(id); if (n) { n.textContent = text; n.className = error ? 'error' : ''; } } }
function showPage() {
  for (const id of Object.keys(pageTitles)) {
    $(id).hidden = id !== page;
    $('nav-' + id).setAttribute('aria-current', id === page ? 'page' : 'false');
  }
  $('production-overview').hidden = page !== 'production';
  $('stats').hidden = page === 'production-schedules' || page === 'replenishments' || masterPages.includes(page);
  $('nav-production-group').open = page === 'production' || page === 'production-schedules' || page === 'replenishments';
  $('nav-master-data-group').open = masterPages.includes(page);
  if ($('breadcrumb-current')) $('breadcrumb-current').textContent = pageTitles[page];
  if (page === 'issuance') setIssuanceSubtab(currentIssuanceSubtab);
  if (page === 'replenishments') run(loadReplenishments);
}
function signedIn(user) {
  if (pagePath === '/') page = user.offline || location.hash.startsWith('#batch=') ? 'production' : 'production-schedules';
  if (page === 'production-schedules') loadProductionSchedules ??= createScheduleBoard();
  else loadProductionSchedules = null;
  document.body.classList.add('signed-in');
  if ($('session-loading')) $('session-loading').hidden = true;
  if ($('login')) $('login').hidden = true;
  if ($('workspace')) $('workspace').hidden = false;
  if ($('main-nav')) $('main-nav').hidden = false;
  showPage();
  if ($('session')) {
    $('session').replaceChildren(el('span', user.fullName || user.name || 'Admin'));
    const logout = el('button', 'Đăng xuất'); logout.onclick = () => run(async () => { await api('/api/session/logout', 'POST'); location.reload(); }); $('session').append(logout);
  }
}
async function api(path, method = 'GET', body, key) {
  const response = await fetch(path, { method, credentials: 'same-origin', headers: { 'Content-Type': 'application/json', 'X-Requested-With': 'Traceability', ...(key ? { 'Idempotency-Key': key } : {}) }, body: body == null ? undefined : JSON.stringify(body) });
  if (response.status === 401) {
    document.body.classList.remove('signed-in');
    if ($('session-loading')) $('session-loading').hidden = true;
    if ($('schedule-production-dialog').open) $('schedule-production-dialog').close();
    if ($('workspace')) $('workspace').hidden = true;
    if ($('login')) $('login').hidden = false;
    if ($('main-nav')) $('main-nav').hidden = true;
    if ($('session')) $('session').replaceChildren();
    throw new Error('Vui lòng đăng nhập bằng tài khoản Admin FSCM.');
  }
  if (!response.ok) {
    const data = await response.json().catch(() => ({}));
    const error = new Error(data?.message || data?.detail || 'Yêu cầu thất bại (' + response.status + ').');
    error.status = response.status;
    error.currentShelfLifeHours = data?.currentShelfLifeHours;
    throw error;
  }
  return response.status === 204 ? null : response.json();
}
async function run(action) { if (busy) return; busy = true; document.body.classList.add('busy'); notice('Đang xử lý…'); try { await action(); if ($('notice') && $('notice').textContent === 'Đang xử lý…') notice(''); } catch (e) { notice(e.message, true); } finally { busy = false; document.body.classList.remove('busy'); } }
function table(headers, rows) {
  const wrap = el('div', null, 'table-wrap'), t = el('table'), head = el('tr'); headers.forEach(h => head.append(el('th', h))); const thead = el('thead'); thead.append(head); t.append(thead);
  const body = el('tbody'); rows.forEach(cells => { const tr = el('tr'); cells.forEach(value => { const td = el('td'); td.append(value instanceof Node ? value : el('span', value ?? '—')); tr.append(td); }); body.append(tr); });
  t.append(body); wrap.append(t); if (!rows.length) wrap.append(el('div', 'Chưa có dữ liệu.', 'empty')); return wrap;
}
/**
 * Confirm popup (#confirm-dialog), same layout as the FSCM portal ConfirmDialog. Resolves true only on the
 * confirm button; "Hủy", Esc or closing the dialog resolve false.
 */
function confirmAction({ title, message, facts = [], note = '', confirmLabel = 'Xác nhận' }) {
  const dialog = $('confirm-dialog');
  $('confirm-title').textContent = title;
  const body = $('confirm-body'); body.replaceChildren(el('p', message));
  if (facts.length) {
    const box = el('div', null, 'confirm-facts');
    facts.forEach(([label, value]) => { const row = el('div'); row.append(el('b', label + ': '), document.createTextNode(value)); box.append(row); });
    body.append(box);
  }
  if (note) body.append(el('p', note, 'confirm-note'));
  $('confirm-ok').textContent = confirmLabel;
  return new Promise(resolve => {
    let answered = false;
    const finish = ok => { if (answered) return; answered = true; if (dialog.open) dialog.close(); resolve(ok); };
    $('confirm-ok').onclick = () => finish(true);
    $('confirm-cancel').onclick = () => finish(false);
    dialog.onclose = () => finish(false);
    dialog.showModal();
    $('confirm-cancel').focus();
  });
}
const warehouseLabel = id => { const w = warehouses.find(x => x.id === id); return w ? w.code + ' · ' + w.name : id; };
function button(text, action, className) { const b = el('button', text, className); b.type = 'button'; b.onclick = () => run(action); return b; }
function link(text, href, target = '_blank') { const a = el('a', text, 'button'); a.href = href; a.target = target; a.rel = 'noopener'; return a; }
function code(value) { return el('code', value); }
function date(value) { if (!value) return '—'; const parts = value.slice(0, 10).split('-'); return parts.reverse().join('/'); }
function datetime(value) {
  if (!value) return '—';
  try {
    const d = new Date(value);
    return d.toLocaleString('vi-VN', { timeZone: 'Asia/Ho_Chi_Minh', hour12: false });
  } catch { return String(value).slice(0, 16).replace('T', ' '); }
}
function detail(label, value) {
  const p = el('p', label);
  const field = el('b');
  if (value instanceof Node) field.append(value);
  else field.textContent = value ?? '—';
  p.append(field);
  return p;
}
function badge(statusKey) {
  const meta = dispatchStatusMap[statusKey] || { text: statusKey || '—', badge: 'badge-info' };
  return el('span', meta.text, 'badge ' + meta.badge);
}
function palletLabelsUrl(palletCode) { return '/api/pallets/' + encodeURIComponent(palletCode) + '/labels'; }
function batchLabelUrl(id) { return '/api/batches/' + encodeURIComponent(id) + '/labels?cartons=true'; }
function batchActions(id) { const actions = el('div', null, 'row-actions'); actions.append(button('Xem chi tiết', () => openBatch(id)), link('In QR lô và thùng carton', batchLabelUrl(id))); return actions; }
function warehouseName(id) { return warehouses.find(w => w.id === id)?.name || 'Chưa phát hành'; }

function setIssuanceSubtab(tabName) {
  currentIssuanceSubtab = tabName;
  if ($('tab-ready-pallets')) $('tab-ready-pallets').className = 'subtab-btn' + (tabName === 'ready-pallets' ? ' active' : '');
  if ($('tab-dispatch-notes')) $('tab-dispatch-notes').className = 'subtab-btn' + (tabName === 'dispatch-notes' ? ' active' : '');
  if ($('tab-batch-list')) $('tab-batch-list').className = 'subtab-btn' + (tabName === 'batch-list' ? ' active' : '');

  if ($('view-ready-pallets')) $('view-ready-pallets').hidden = tabName !== 'ready-pallets';
  if ($('view-dispatch-notes')) $('view-dispatch-notes').hidden = tabName !== 'dispatch-notes';
  if ($('view-batch-list')) $('view-batch-list').hidden = tabName !== 'batch-list';

  if (tabName === 'ready-pallets') loadReadyCartons();
  else if (tabName === 'dispatch-notes') loadDispatchNotes();
}

const replenishmentStatus = { Approved: ['Chờ sản xuất', 'badge-warning'], InProduction: ['Đang sản xuất', 'badge-info'] };
async function loadReplenishments() {
  if (!$('replenishments-table')) return;
  try {
    const [items] = await Promise.all([api('/api/replenishments'), batches.length ? null : refresh()]);
    renderReplenishments(items);
  } catch (error) {
    const message = el('p', 'Không tải được yêu cầu sản xuất bù. ' + error.message, 'error');
    message.setAttribute('role', 'alert');
    $('replenishments-table').replaceChildren(message);
  }
}
function renderReplenishments(items) {
  if (!items.length) { $('replenishments-table').replaceChildren(el('p', 'Chưa có yêu cầu sản xuất bù đang chờ.', 'muted')); return; }
  $('replenishments-table').replaceChildren(table(['Mã yêu cầu', 'Đơn / nguồn', 'SKU', 'Kho nhận', 'Số thùng', 'Trạng thái', 'Thao tác'], items.map(item => {
    const [text, cls] = replenishmentStatus[item.status] || [item.status, 'badge-info'];
    const actions = el('div', null, 'row-actions');
    if (item.status === 'Approved') actions.append(button('Bắt đầu sản xuất', async () => { await api('/api/replenishments/' + item.id + '/start', 'POST'); await loadReplenishments(); }));
    if (item.status === 'InProduction') {
      const pendingBatch = replenishmentBatches.get(item.id);
      actions.append(pendingBatch
        ? button('Hoàn tất với lô ' + pendingBatch, async () => { await finishReplenishmentBatch({ item, onDone: loadReplenishments }); })
        : button('Tạo lô & hoàn tất', () => startReplenishmentBatch(item, loadReplenishments)));
    }
    return [code(item.code), item.orderCode || 'Tạo thủ công' + (item.reason ? ' · ' + item.reason : ''), `${item.sku} · ${item.productName}`, `${item.warehouseCode}`, `${item.quantity} thùng`, el('span', text, 'badge ' + cls), actions];
  })));
}

async function refresh() {
  batches = await api('/api/batches');
  if ($('stats')) {
    const scope = el('h2', batches.length ? `Trong ${batches.length} lô gần nhất` : 'Chưa có lô sản xuất', 'stats-scope');
    $('stats').replaceChildren(scope, ...[['Lô sản xuất', batches.length], ['Thùng sản xuất', batches.reduce((n, b) => n + b.cartonCount, 0)], ['Sản phẩm đã đóng gói', batches.reduce((n, b) => n + b.unitCount, 0)]].map(([label, value]) => { const d = el('div', label, 'stat'); d.append(el('strong', value.toLocaleString('vi-VN'))); return d; }));
  }
  if (page === 'production') {
    $('production-history').replaceChildren(table(['Mã lô', 'SKU / line', 'Ngày sản xuất', 'Thực tế', 'Bổ sung', 'Thao tác'],
      batches.map(({ batch, sku, cartonCount }) => [
        code(batch.code), sku + ' · ' + batch.productionLine, date(batch.productionDate), cartonCount + ' thùng',
        batch.supplementalCartonCount ? batch.supplementalCartonCount + ' · ' + supplementReasons[batch.supplementReason] : '—',
        batchActions(batch.id)
      ])));
  }
  if ($('batches') && page === 'issuance') {
    $('batches').replaceChildren(table(['Batch', 'SKU / line', 'NSX / HSD', 'Thùng / sản phẩm', 'Thao tác'], batches.map(b => [code(b.batch.code), b.sku + ' · ' + b.batch.productionLine, date(b.batch.productionDate) + ' / ' + date(b.batch.expirationDate), `${b.cartonCount} / ${b.unitCount}`, batchActions(b.batch.id)])));
  }
  if (selected && $('batch-dialog') && $('batch-dialog').open) await openBatch(selected, false);
  if (page === 'issuance') {
    try { await loadReadyCartons(); } catch {}
    try { await loadDispatchNotes(); } catch {}
  }
}

function readyQuantity(row) {
  return row.supplementalCartonCount ? row.cartonCount + ' (gồm ' + row.supplementalCartonCount + ' bổ sung)' : row.cartonCount;
}

async function loadReadyCartons() {
  try {
    readyCartons = await api('/api/cartons/ready');
    const filter = $('ready-sku-filter');
    const current = filter.value;
    const skus = [...new Set(readyCartons.map(row => row.sku))].sort();
    filter.replaceChildren(new Option('Tất cả SKU', ''), ...skus.map(sku => new Option(sku, sku)));
    if (skus.includes(current)) filter.value = current;
    renderReadyCartons();
  } catch (error) {
    if (page === 'issuance') $('ready-pallets-table').replaceChildren(el('p', error.message, 'error'));
  }
}

function cartonQuantityInput(max, value, label) {
  const input = el('input');
  input.type = 'number'; input.min = '0'; input.max = String(max); input.step = '1';
  input.value = value || '';
  input.setAttribute('aria-label', label);
  return input;
}

function selectedCartonLines() {
  return readyCartons.flatMap(row => dispatchQuantities.get(row.batchId) > 0
    ? [{ batchId: row.batchId, cartonCount: dispatchQuantities.get(row.batchId) }] : []);
}

function updateDispatchQuantity() {
  const lines = selectedCartonLines();
  $('ready-selected-summary').textContent = lines.reduce((sum, row) => sum + row.cartonCount, 0) + ' thùng carton';
  $('btn-create-dispatch').disabled = !lines.length || !$('ready-destination-warehouse').value;
}

function renderReadyCartons() {
  const search = $('ready-search').value.trim().toUpperCase();
  const sku = $('ready-sku-filter').value;
  const filtered = readyCartons.filter(row => (!sku || row.sku === sku) &&
    [row.batchCode, row.sku, row.productName].some(value => value.toUpperCase().includes(search)));
  const direction = $('ready-sort').value === 'oldest' ? 1 : -1;
  filtered.sort((a, b) => {
    if (!a.productionDate || !b.productionDate) {
      return Number(!a.productionDate) - Number(!b.productionDate) || a.batchCode.localeCompare(b.batchCode);
    }
    return direction * a.productionDate.localeCompare(b.productionDate) || a.batchCode.localeCompare(b.batchCode);
  });
  $('ready-pallet-count-label').textContent = filtered.length + ' lô sẵn sàng xuất';
  $('ready-pallets-table').replaceChildren(table(['Mã lô', 'SKU · Sản phẩm', 'NSX / HSD', 'Thùng sẵn sàng', 'Thùng xuất'], filtered.map(row => {
    const quantity = cartonQuantityInput(row.cartonCount, dispatchQuantities.get(row.batchId), 'Số thùng xuất của ' + row.batchCode);
    quantity.oninput = () => {
      dispatchQuantities.set(row.batchId, Number(quantity.value));
      updateDispatchQuantity();
    };
    return [code(row.batchCode), row.sku + ' · ' + row.productName, date(row.productionDate) + ' / ' + date(row.expirationDate), readyQuantity(row), quantity];
  })));
  updateDispatchQuantity();
}

async function loadDispatchNotes(page = dispatchPage) {
  if (!$('dispatch-notes-table')) return;
  const request = ++dispatchRequest;
  const search = $('dispatch-notes-search').value.trim();
  const status = $('dispatch-notes-status').value;
  const params = new URLSearchParams({ page: String(page), pageSize: String(DISPATCH_PAGE_SIZE) });
  if (search) params.set('search', search);
  if (status) params.set('status', status);
  if ($('dispatch-notes-sort').value === 'oldest') params.set('oldestFirst', 'true');
  const pager = $('dispatch-notes-pager');
  pager.inert = true;
  try {
    const result = await api('/api/dispatches/paged?' + params);
    if (request !== dispatchRequest) return;
    dispatchNotes = result.items;
    dispatchPage = result.page;
    dispatchTotal = result.totalCount;
    renderDispatchNotes();
    return true;
  } catch (error) {
    if (request !== dispatchRequest) return;
    const message = el('p', 'Không tải được sổ phiếu xuất. ' + error.message, 'error');
    message.setAttribute('role', 'alert');
    $('dispatch-notes-table').replaceChildren(message);
    pager.replaceChildren();
  } finally {
    if (request === dispatchRequest) pager.inert = false;
  }
}

function renderDispatchNotes() {
  if (!$('dispatch-notes-table')) return;
  if (!dispatchNotes.length) {
    const filtered = $('dispatch-notes-search').value.trim() || $('dispatch-notes-status').value;
    const message = filtered ? 'Không tìm thấy phiếu xuất phù hợp.' : 'Chưa có phiếu xuất.';
    $('dispatch-notes-table').replaceChildren(el('p', message, 'muted'));
  } else $('dispatch-notes-table').replaceChildren(table(['Mã phiếu xuất', 'Thời gian xuất xưởng', 'Kho tiếp nhận', 'Xe / Tài xế', 'Số lượng', 'Trạng thái', 'Thao tác'], dispatchNotes.map(n => {
    const actions = el('div', null, 'row-actions');
    actions.append(
      dispatchDetailButton(n.id),
      link('In Phiếu (A4)', '/api/dispatches/' + encodeURIComponent(n.id) + '/print')
    );
    const transport = [n.vehicleNumber, n.driverName].filter(Boolean).join(' · ') || '—';
    return [
      code(n.code),
      datetime(n.dispatchedAt),
      n.destinationWarehouseName,
      transport,
      `${n.cartonCount} thùng carton`,
      badge(n.status),
      actions
    ];
  })));
  const pages = Math.max(1, Math.ceil(dispatchTotal / DISPATCH_PAGE_SIZE));
  const summary = el('span', `${dispatchTotal} phiếu · Trang ${dispatchPage}/${pages}`);
  summary.setAttribute('aria-live', 'polite');
  const controls = el('div', null, 'pager-buttons');
  const previous = button('Trang trước', () => loadDispatchNotes(dispatchPage - 1), 'btn-sm');
  const next = button('Trang sau', () => loadDispatchNotes(dispatchPage + 1), 'btn-sm');
  previous.disabled = dispatchPage <= 1;
  next.disabled = dispatchPage >= pages;
  controls.append(previous, next);
  $('dispatch-notes-pager').replaceChildren(summary, controls);
}

function dispatchDetailButton(id, text = 'Xem chi tiết') {
  const view = el('button', text, 'btn-sm');
  view.type = 'button';
  view.onclick = () => openDispatchNote(id);
  return view;
}

async function openDispatchNote(id) {
  const dialog = $('dispatch-dialog');
  if (!dialog) return;
  const request = ++dispatchDetailRequest;
  const print = $('dispatch-print-btn');
  print.hidden = true;
  print.removeAttribute('href');
  $('dispatch-title').textContent = 'Đang tải thông tin phiếu xuất…';
  const content = $('dispatch-detail-content');
  content.replaceChildren();
  if (!dialog.open) dialog.showModal();
  try {
    const data = await api('/api/dispatches/' + encodeURIComponent(id));
    if (request !== dispatchDetailRequest || !dialog.open) return;
    if (!data?.note?.id || data.note.id !== id) throw new Error('Dữ liệu trả về không khớp phiếu đã chọn.');
    renderDispatchNote(data);
    $('dispatch-title').textContent = data.note.code;
    print.href = '/api/dispatches/' + encodeURIComponent(id) + '/print';
    print.hidden = false;
  } catch (error) {
    if (request !== dispatchDetailRequest || !dialog.open) return;
    $('dispatch-title').textContent = 'Không tải được phiếu xuất';
    const message = el('p', error.message, 'error');
    message.setAttribute('role', 'alert');
    content.replaceChildren(message, dispatchDetailButton(id, 'Thử lại'));
  }
}

function renderDispatchNote(data) {
  const n = data.note;
  const grid = el('div', null, 'detail-grid');
  grid.append(
    detail('Kho nhận hàng', n.destinationWarehouseName),
    detail('Thời gian xuất', datetime(n.dispatchedAt)),
    detail('Phương tiện / Tài xế', [n.vehicleNumber, n.driverName].filter(Boolean).join(' · ') || '—'),
    detail('Tổng số xuất xưởng', `${n.cartonCount} thùng carton`),
    detail('Trạng thái tiếp nhận', badge(data.status)),
    detail('Người lập phiếu', n.createdByName || 'Admin')
  );
  if (n.note) grid.append(detail('Ghi chú xuất kho', n.note));
  if (n.splitFromPalletCode) grid.append(
    detail('Pallet nguồn', code(n.splitFromPalletCode)),
    link('In lại tem pallet nguồn', palletLabelsUrl(n.splitFromPalletCode))
  );

  const content = $('dispatch-detail-content');
  content.replaceChildren(grid, el('h3', 'Thùng xuất theo lô'));

  content.append(table(['STT', 'Mã lô', 'SKU · Sản phẩm', 'NSX / HSD', 'Thùng carton', 'Trạng thái tại kho', 'Đối soát thiếu', 'Thao tác'], data.pallets.map((p, idx) => {
    const pStatusText = p.status === 'Received' ? 'Đã nhận kho' : 'Đang vận chuyển';
    const pBadgeClass = p.status === 'Received' ? 'badge-success' : 'badge-warning';
    const showCartons = el('button', 'Xem thùng', 'btn-sm');
    showCartons.type = 'button';
    showCartons.onclick = () => openDispatchPallet(p.palletCode);
    return [String(idx + 1), code(p.batchCode), p.sku + ' · ' + p.productName,
      date(p.productionDate) + ' / ' + date(p.expirationDate), String(p.cartonCount),
      el('span', pStatusText, 'badge ' + pBadgeClass), shortageSummary(p.receiptReconciliation), showCartons];
  })));
  appendReceiptSupplements(content, data.pallets);
  const reconciliation = el('section', null, 'panel dispatch-reconciliation');
  content.append(reconciliation);
  void showReplacementProgress(data, reconciliation);
}

async function openDispatchPallet(palletCode) {
  const dialog = $('dispatch-pallet-dialog');
  $('dispatch-pallet-title').textContent = 'Thùng carton trên phiếu xuất';
  $('dispatch-pallet-qr').href = palletLabelsUrl(palletCode);

  const content = el('div');
  const loading = el('p', 'Đang tải danh sách carton…', 'muted');
  loading.setAttribute('role', 'status');
  content.append(loading);
  $('dispatch-pallet-content').replaceChildren(content);
  if (!dialog.open) dialog.showModal();

  try {
    const { batch, sku, productName, cartons } = await api('/api/pallets/' + encodeURIComponent(palletCode) + '/manifest');
    const info = el('div', null, 'detail-grid');
    info.append(detail('Mã lô (BID)', batch.code), detail('SKU / Sản phẩm', sku + ' · ' + productName),
      detail('Số carton', cartons.length));
    content.replaceChildren(info, el('h3', 'Danh sách carton'),
      table(['STT', 'Mã carton'], cartons.map((carton, index) => [index + 1, code(carton.code)])));
  } catch (error) {
    const message = el('p', 'Không tải được danh sách carton. ' + error.message, 'error');
    message.setAttribute('role', 'alert');
    content.replaceChildren(message);
  }
}

async function showReplacementProgress(data, section) {
  const id = data.note.id;
  try {
    const overview = await api('/api/dispatches/' + encodeURIComponent(id) + '/replacements');
    if (!section.isConnected) return;
    const rows = overview.pallets.filter(row => !data.note.originalPalletId || row.originalPalletId === data.note.originalPalletId);
    if (!rows.length) return;
    section.append(el('h3', 'Đối chiếu giao bù với kho'));
    if (data.note.originalDispatchId) {
      section.append(dispatchDetailButton(overview.originalDispatchId, 'Xem PXN gốc ' + overview.originalDispatchCode));
    }
    for (const row of rows) {
      const group = el('div', null, 'dispatch-reconciliation-group');
      const sourceLine = data.pallets.find(p => p.palletId === row.originalPalletId);
      group.append(el('h4', [sourceLine?.sku, sourceLine?.batchCode, 'PNK gốc ' + row.receiptCode].filter(Boolean).join(' · ')));
      group.append(el('p', `Thiếu ban đầu: ${row.initialShortage} · Đã xuất bù: ${row.dispatched} · Kho đã nhập bổ sung: ${row.received} · Còn thiếu: ${row.outstanding} thùng`));
      if (row.outstanding > 0) group.append(el('p', `Có thể xuất bù thêm: ${row.availableToDispatch} thùng`, 'muted'));
      if (row.dispatches.length) {
        group.append(table(['PXN bù', 'Đã xuất (thùng)', 'Kho đã nhận (thùng)', 'PNK bổ sung'], row.dispatches.map(note => {
          const receipts = row.receipts.filter(receipt => note.palletCodes.includes(receipt.palletCode));
          return [dispatchDetailButton(note.id, note.code), String(note.cartonCount),
            String(receipts.reduce((sum, receipt) => sum + receipt.receivedCodes.length, 0)),
            receipts.map(receipt => receipt.receiptCode).join(', ') || '—'];
        })));
      }
      if (!data.note.originalDispatchId && row.availableToDispatch > 0) {
        const pallet = data.pallets.find(p => p.palletId === row.originalPalletId);
        if (pallet) {
          const create = button('Tạo phiếu xuất bù', async () => {
            create.hidden = true;
            try {
              await showReplacementForm(data.note, row, pallet, group, create);
            } catch (error) {
              create.hidden = false;
              create.focus();
              throw error;
            }
          }, 'primary');
          group.append(create);
        }
      }
      section.append(group);
    }
  } catch (error) {
    if (section.isConnected) section.append(el('p', 'Chưa tải được đối chiếu giao bù. ' + error.message));
  }
}

async function showReplacementForm(note, row, originalPallet, group, create) {
  if (group.querySelector('form')) return;
  const candidates = (await api('/api/cartons/ready')).filter(item => item.sku === originalPallet.sku);
  const form = el('form', null, 'dispatch-replacement-form');
  const actions = el('div', null, 'row-actions dispatch-replacement-actions');
  const cancel = el('button', 'Đóng');
  cancel.type = 'button';
  cancel.onclick = () => {
    form.remove();
    create.hidden = false;
    create.focus();
  };
  form.append(el('p', 'Kho nhận: ' + note.destinationWarehouseName + ' · Có thể xuất thêm ' + row.availableToDispatch + ' thùng'));
  if (!candidates.length) {
    form.append(el('p', 'Chưa có thùng sẵn sàng xuất bù cho SKU này.'));
    actions.append(cancel);
    form.append(actions);
    group.append(form);
    cancel.focus();
    return;
  }
  const quantities = new Map();
  if (candidates.some(item => item.supplementalCartonCount))
    form.append(el('p', 'Khi xuất bù, hệ thống lấy thùng bổ sung trước trong từng lô đã chọn.', 'muted'));
  form.append(table(['Lô bù', 'Thùng sẵn sàng', 'Thùng xuất bù'], candidates.map(item => {
    const quantity = cartonQuantityInput(Math.min(item.cartonCount, row.availableToDispatch), 0, 'Số thùng bù của ' + item.batchCode);
    quantities.set(item.batchId, quantity);
    return [code(item.batchCode), readyQuantity(item), quantity];
  })));
  let operation;
  const transportFields = factoryTransport.fields();
  const submit = el('button', 'Phát hành phiếu xuất bù', 'primary');
  submit.type = 'submit';
  const transport = el('div', null, 'transport-fields');
  transport.append(...transportFields.nodes);
  actions.append(submit, cancel);
  form.append(transport, actions);
  form.onsubmit = event => {
    event.preventDefault();
    void run(async () => {
      const cartonLines = [...quantities].map(([batchId, input]) => ({ batchId, cartonCount: Number(input.value) }))
        .filter(item => item.cartonCount > 0);
      const cartons = cartonLines.reduce((sum, item) => sum + item.cartonCount, 0);
      if (!cartons || cartons > row.availableToDispatch) throw new Error('Nhập số thùng xuất bù trong phạm vi còn thiếu.');
      const { description: _, ...transport } = factoryTransport.read(transportFields.vehicle, transportFields.driver);
      const draft = {
        destinationWarehouseId: note.destinationWarehouseId, cartonLines,
        ...transport,
        originalDispatchId: note.id, originalLineId: row.originalPalletId,
        note: 'Giao bù ' + note.code + ' · ' + row.receiptCode
      };
      const fingerprint = JSON.stringify(draft);
      if (operation?.fingerprint !== fingerprint) operation = { fingerprint, requestId: crypto.randomUUID() };
      const replacement = await api('/api/dispatches', 'POST', { ...draft, requestId: operation.requestId });
      operation = null;
      await loadDispatchNotes();
      await openDispatchNote(replacement.id);
      notice('Đã phát hành phiếu xuất bù ' + replacement.code + '.');
    });
  };
  group.append(form);
  quantities.values().next().value?.focus();
}

function shortageSummary(reconciliation) {
  if (!reconciliation || !reconciliation.initialMissingCount) return '—';
  const remaining = reconciliation.outstandingCartonCodes.length;
  return 'Đã bù ' + (reconciliation.initialMissingCount - remaining) + ' · Còn thiếu ' + remaining;
}

function appendReceiptSupplements(section, pallets) {
  const supplements = new Map();
  for (const pallet of pallets) {
    for (const receipt of pallet.receiptReconciliation?.supplements ?? []) {
      supplements.set(receipt.receiptDocumentId, receipt);
    }
  }
  if (supplements.size === 0) return;
  section.append(el('h3', 'Lịch sử nhận bổ sung'), table(
    ['Phiếu nhập bổ sung', 'Ngày nhận', 'Thùng thực nhận', 'Thùng thiếu hoặc hỏng đã bù'],
    [...supplements.values()].map(receipt => [
      code(receipt.receiptCode), datetime(receipt.receivedAt),
      receipt.receivedCartonCodes.join(', '), receipt.coveredCartonCodes.join(', '),
    ])
  ));
}

function saveBatchView() {
  const params = new URLSearchParams({ batch: selected, level: mapping.level, page: String(mapping.page) });
  for (const key of ['pallet', 'carton', 'search']) if (mapping[key]) params.set(key, mapping[key]);
  history.replaceState(null, '', location.pathname + location.search + '#' + params.toString());
}
async function openBatch(id, reset = true) {
  const changed = id !== selected;
  if (reset || changed) mapping = { level: 'cartons', pallet: '', carton: '', search: '', page: 1, pageSize: 50 };
  selected = id; batchView = null;
  $('batch-title').textContent = 'Đang tải chi tiết lô…'; $('batch-detail').replaceChildren(); $('mapping-results').replaceChildren();
  if (!$('batch-dialog').open) $('batch-dialog').showModal();
  const loaded = await api('/api/batches/' + encodeURIComponent(id));
  if (!$('batch-dialog').open || selected !== id) return;
  batchView = loaded; renderBatch(); await loadMapping(); notice('');
}
function renderBatch() {
  const view = batchView, section = $('batch-detail'); if (!view) return;
  $('batch-title').textContent = view.batch.code;
  const info = el('div', null, 'detail-grid');
  info.append(detail('SKU / sản phẩm', view.sku + ' · ' + view.productName), detail('Nhà máy / line', view.batch.factoryCode + ' · ' + view.batch.productionLine),
    detail('NSX / HSD', date(view.batch.productionDate) + ' / ' + date(view.batch.expirationDate)),
    detail('Tổng mã đã cấp', `${view.cartonCount} thùng · ${view.unitCount} sản phẩm`), detail('Đóng gói', view.batch.unitsPerCarton + ' sản phẩm/carton'));
  if (view.batch.supplementalCartonCount) {
    const extra = view.batch.supplementalCartonCount;
    info.append(detail('Phân bổ sản lượng', (view.cartonCount - extra) + ' thùng theo lịch · ' + extra + ' thùng bổ sung'),
      detail('Lý do bổ sung', supplementReasons[view.batch.supplementReason]));
    if (view.batch.supplementReference) info.append(detail('Tham chiếu', view.batch.supplementReference));
  }
  if (view.batch.offlineSkuSyncedAt)
    info.append(detail('Danh mục SKU dùng khi tạo lô', 'Bản đồng bộ lúc ' + datetime(view.batch.offlineSkuSyncedAt)));
  const labels = el('div', null, 'row-actions label-actions');
  labels.append(link('In QR lô và thùng carton', batchLabelUrl(view.batch.id)));
  section.replaceChildren(info, labels);
  const inspectionRows = view.pallets.flatMap(({ pallet }) => {
    if (!pallet.receiptInspectionJson) return [];
    try { return JSON.parse(pallet.receiptInspectionJson).map(c => [code(c.CartonCode),
      ({ Accepted: 'Đạt', Damaged: 'Hỏng · cách ly', Missing: 'Thiếu' })[c.Disposition], c.Reason || '—', c.QuarantineLocation || '—']); }
    catch { return [['Biên bản không đọc được', '', '', '']]; }
  });
  if (inspectionRows.length) {
    section.append(el('h3', 'Kết quả kiểm đếm tại kho'), table(['CID', 'Kết quả', 'Lý do', 'Vị trí cách ly'], inspectionRows));
  }
  appendReceiptSupplements(section, view.pallets);
  $('mapping-search').value = mapping.search;
}
async function chooseMapping(pallet = mapping.pallet) {
  mapping = { ...mapping, level: 'cartons', pallet, carton: '', search: '', page: 1 };
  if ($('mapping-search')) $('mapping-search').value = '';
  await loadMapping();
  if ($('mapping-results')) $('mapping-results').scrollIntoView({ block: 'nearest' });
}
const SERIAL_PAGE_SIZE = 10;
let serialView = null;
async function openSerials(pallet, carton, page = 1) {
  const batch = selected; serialView = { batch, pallet, carton, page };
  $('serial-title').textContent = carton; $('serial-scope').textContent = [batchView?.batch.code, pallet, carton].filter(Boolean).join(' → ');
  if (!$('serial-dialog').open) { $('serial-results').replaceChildren(); $('serial-pager').replaceChildren(); $('serial-dialog').showModal(); }
  const params = new URLSearchParams({ level: 'units', pallet, carton, page: String(page), pageSize: String(SERIAL_PAGE_SIZE) });
  const result = await api('/api/batches/' + encodeURIComponent(batch) + '/mapping?' + params.toString());
  if (!$('serial-dialog').open || serialView?.carton !== carton || serialView.batch !== batch) return;
  const pages = Math.max(1, Math.ceil(result.totalCount / result.pageSize));
  if (result.page > pages) return openSerials(pallet, carton, pages);
  serialView.page = result.page;
  $('serial-results').replaceChildren(table(['STT', 'Serial sản phẩm', 'SKU', 'NSX / HSD'], result.items.map((row, i) => [
    String((result.page - 1) * result.pageSize + i + 1), code(row.unitCode), row.sku, date(row.productionDate) + ' / ' + date(row.expirationDate)])));
  const controls = el('div', null, 'pager-buttons');
  const previous = button('Trang trước', () => openSerials(pallet, carton, result.page - 1)); previous.disabled = result.page <= 1;
  const next = button('Trang sau', () => openSerials(pallet, carton, result.page + 1)); next.disabled = result.page >= pages;
  controls.append(previous, next);
  $('serial-pager').replaceChildren(el('span', `${result.totalCount} serial · Trang ${result.page}/${pages}`), controls);
}
async function loadMapping() {
  const params = new URLSearchParams({ level: mapping.level, page: String(mapping.page), pageSize: String(mapping.pageSize) });
  for (const key of ['pallet', 'carton', 'search']) if (mapping[key]) params.set(key, mapping[key]);
  const requestedBatch = selected;
  const result = await api('/api/batches/' + encodeURIComponent(requestedBatch) + '/mapping?' + params.toString());
  if (!$('batch-dialog').open || selected !== requestedBatch || !batchView) return;
  const lastPage = Math.max(1, Math.ceil(result.totalCount / result.pageSize));
  if (result.page > lastPage) { mapping.page = lastPage; return loadMapping(); }
  $('mapping-scope').textContent = [batchView.batch.code, mapping.pallet].filter(Boolean).join(' → ');
  $('mapping-results').replaceChildren(table(['Carton', 'Serial sản phẩm', 'QR'], result.items.map(row => {
    const actions = el('div', null, 'row-actions'); actions.append(link('In QR sản phẩm', '/api/cartons/' + encodeURIComponent(row.cartonCode) + '/unit-labels'));
    const carton = el('div', null, 'row-actions');
    carton.append(code(row.cartonCode));
    if (row.isSupplemental) carton.append(el('span', 'Bổ sung', 'pill'));
    return [carton, button(`Hiện các serial (${row.unitsInCarton})`, () => openSerials('', row.cartonCode)), actions];
  })));
  const pages = Math.max(1, Math.ceil(result.totalCount / result.pageSize)), summary = el('span', `${result.totalCount} carton · Trang ${result.page}/${pages}`), controls = el('div', null, 'pager-buttons');
  const previous = button('Trang trước', async () => { mapping.page--; await loadMapping(); }); previous.disabled = result.page <= 1;
  const next = button('Trang sau', async () => { mapping.page++; await loadMapping(); }); next.disabled = result.page >= pages;
  controls.append(previous, next); $('mapping-pager').replaceChildren(summary, controls); saveBatchView();
}
async function restoreBatchView() {
  const params = new URLSearchParams(location.hash.slice(1)), id = params.get('batch');
  if (!id || !/^[0-9a-f-]{36}$/i.test(id)) return;
  selected = id;
  mapping = { ...mapping, level: 'cartons', pallet: params.get('pallet') || '', carton: '', search: params.get('search') || '', page: Math.max(1, Math.min(1000000, Number(params.get('page')) || 1)) };
  await openBatch(id, false);
}

if ($('close-batch')) $('close-batch').onclick = () => $('batch-dialog').close();
if ($('close-serial')) $('close-serial').onclick = () => $('serial-dialog').close();
if ($('close-dispatch')) $('close-dispatch').onclick = () => $('dispatch-dialog').close();
if ($('close-dispatch-pallet')) $('close-dispatch-pallet').onclick = () => $('dispatch-pallet-dialog').close();
if ($('serial-dialog')) $('serial-dialog').addEventListener('close', () => { serialView = null; });
if ($('batch-dialog')) $('batch-dialog').addEventListener('close', () => { selected = ''; batchView = null; history.replaceState(null, '', location.pathname + location.search); });
if ($('mapping-filter')) $('mapping-filter').onsubmit = e => { e.preventDefault(); run(async () => { mapping = { ...mapping, pallet: '', carton: '', search: $('mapping-search').value.trim(), page: 1 }; await loadMapping(); }); };
if ($('mapping-reset')) $('mapping-reset').onclick = () => run(() => chooseMapping(''));

if ($('tab-ready-pallets')) $('tab-ready-pallets').onclick = () => setIssuanceSubtab('ready-pallets');
if ($('tab-dispatch-notes')) $('tab-dispatch-notes').onclick = () => setIssuanceSubtab('dispatch-notes');
if ($('tab-batch-list')) $('tab-batch-list').onclick = () => setIssuanceSubtab('batch-list');
if ($('btn-refresh-replenishments')) $('btn-refresh-replenishments').onclick = () => run(loadReplenishments);

if ($('ready-search')) $('ready-search').oninput = () => renderReadyCartons();
if ($('ready-sort')) $('ready-sort').onchange = () => renderReadyCartons();
if ($('ready-sku-filter')) $('ready-sku-filter').onchange = () => renderReadyCartons();
if ($('ready-destination-warehouse')) $('ready-destination-warehouse').onchange = () => renderReadyCartons();

if ($('dispatch-notes-search')) $('dispatch-notes-search').oninput = () => loadDispatchNotes(1);
if ($('dispatch-notes-sort')) $('dispatch-notes-sort').onchange = () => loadDispatchNotes(1);
if ($('dispatch-notes-status')) $('dispatch-notes-status').onchange = () => loadDispatchNotes(1);
if ($('btn-refresh-dispatches')) $('btn-refresh-dispatches').onclick = () => run(async () => {
  if (await loadDispatchNotes()) notice('Đã cập nhật sổ phiếu xuất kho nhà máy.');
});

$('btn-create-dispatch').onclick = async () => {
  if (busy) return;
  const destinationWarehouseId = $('ready-destination-warehouse').value;
  const cartonLines = selectedCartonLines();
  const note = $('ready-dispatch-note').value.trim();
  if (!destinationWarehouseId || !cartonLines.length) { notice('Chọn kho nhận và nhập số thùng xuất.', true); return; }
  let transport, description;
  try { ({ description, ...transport } = factoryTransport.read($('ready-vehicle-number'), $('ready-driver-name'))); }
  catch (error) { notice(error.message, true); return; }
  if (cartonLines.some(line => !Number.isInteger(line.cartonCount) ||
      line.cartonCount > readyCartons.find(row => row.batchId === line.batchId).cartonCount)) {
    notice('Số thùng xuất phải là số nguyên và trong phạm vi sẵn sàng của từng lô.', true);
    return;
  }
  const count = cartonLines.reduce((sum, line) => sum + line.cartonCount, 0);
  const ok = await confirmAction({
    title: 'Xác nhận xuất xưởng',
    message: 'Tạo phiếu xuất ' + count + ' thùng carton?',
    facts: [['Kho nhận', warehouseLabel(destinationWarehouseId)], ['Xe / tài xế', description]],
    confirmLabel: 'Tạo phiếu xuất xưởng',
  });
  if (!ok) return;
  await run(async () => {
    const draft = { destinationWarehouseId, cartonLines, ...transport, note };
    const fingerprint = JSON.stringify(draft);
    if (dispatchOperation?.fingerprint !== fingerprint) dispatchOperation = { fingerprint, requestId: crypto.randomUUID() };
    const result = await api('/api/dispatches', 'POST', { ...draft, requestId: dispatchOperation.requestId });
    dispatchOperation = null;
    dispatchQuantities.clear();
    for (const id of ['ready-vehicle-number', 'ready-driver-name', 'ready-dispatch-note']) $(id).value = '';
    await refresh();
    notice('Đã tạo phiếu xuất ' + result.code + ' · ' + result.cartonCount + ' thùng carton.');
    await openDispatchNote(result.id);
  });
};

function getAllowedSkusForLine(line) {
  const lineProductIds = new Set(standards.lineRules.filter(r => r.productionLine === line).map(r => r.productId));
  const packagedProductIds = new Set(standards.packagingSpecs.filter(spec => spec.unitsPerCarton > 0).map(spec => spec.productId));
  return catalogProducts.filter(p => p.status === 'Published' && packagedProductIds.has(p.id) &&
    (lineProductIds.size === 0 || lineProductIds.has(p.id)));
}

function setProductionSku(productId) {
  if (!$('products')) return;
  const line = $('production-line')?.value || 'A';
  const found = getAllowedSkusForLine(line).find(p => p.id === productId);
  if ($('products').value !== (found?.id || '')) resetSupplement();
  $('products').value = found ? found.id : '';
  if ($('production-sku-display')) {
    $('production-sku-display').textContent = found
      ? `${found.sku} · ${found.name}`
      : 'Chọn SKU có quy chuẩn đóng gói...';
  }
  applyPackagingSpecForSelectedSku();
}

function setSpecSku(productId) {
  if (!$('spec-product')) return;
  const found = catalogProducts.find(p => p.status === 'Published' && p.id === productId);
  $('spec-product').value = found ? found.id : '';
  if ($('spec-sku-display')) {
    $('spec-sku-display').textContent = found ? `${found.sku} · ${found.name}` : 'Chọn SKU đang phát hành...';
  }
}

function renderSkuOptionsForLine() {
  setProductionSku($('products')?.value || '');
}

function openSkuPicker(target) {
  skuPickerTarget = target;
  if ($('sku-picker-title')) $('sku-picker-title').textContent = target === 'production'
    ? `Chọn SKU cho Line ${$('production-line')?.value || 'A'}`
    : 'Chọn SKU để cấu hình đóng gói';
  if ($('sku-picker-search')) $('sku-picker-search').value = '';
  renderSkuPickerTable();
  $('sku-picker-dialog')?.showModal();
  $('sku-picker-search')?.focus();
}

function filterSkus(products, search) {
  const fold = value => value.toLowerCase().normalize('NFD').replace(/[\u0300-\u036f]/g, '').replace(/đ/g, 'd');
  const term = fold(search.trim());
  return products.filter(p => !term || fold(p.sku).includes(term) || fold(p.name).includes(term));
}

function filteredRuleSkus() {
  return filterSkus(catalogProducts.filter(p => p.status === 'Published'), $('rule-sku-search').value);
}

function renderSkuPickerTable() {
  if (!$('sku-picker-table')) return;
  const line = $('production-line')?.value || 'A';
  const source = skuPickerTarget === 'production'
    ? getAllowedSkusForLine(line)
    : catalogProducts.filter(p => p.status === 'Published');
  const filtered = filterSkus(source, $('sku-picker-search').value);
  if ($('sku-picker-scope')) {
    $('sku-picker-scope').textContent = skuPickerTarget === 'production'
      ? (source.length ? `Line ${line} · ${filtered.length} SKU có quy chuẩn đóng gói` : `Line ${line} chưa có SKU phù hợp. Kiểm tra quy chuẩn đóng gói và cấu hình SKU theo Line trong Master Data.`)
      : `Hiển thị ${filtered.length} SKU đang phát hành`;
  }
  const currentId = skuPickerTarget === 'production' ? $('products')?.value : $('spec-product')?.value;
  $('sku-picker-table').replaceChildren(table(['Mã SKU', 'Tên sản phẩm', 'Quy chuẩn đóng gói', 'Thao tác'], filtered.map(p => {
    const spec = standards.packagingSpecs.find(s => s.productId === p.id);
    const specText = spec?.unitsPerCarton > 0 ? `${spec.unitsPerCarton} sp/thùng` : 'Chưa cấu hình';
    const pickBtn = el('button', p.id === currentId ? 'Đang chọn' : 'Chọn', p.id === currentId ? 'btn-sm' : 'btn-sm primary');
    pickBtn.type = 'button';
    pickBtn.onclick = () => {
      if (skuPickerTarget === 'production') setProductionSku(p.id);
      else setSpecSku(p.id);
      $('sku-picker-dialog')?.close();
    };
    return [code(p.sku), p.name, specText, pickBtn];
  })));
}

function applyPackagingSpecForSelectedSku() {
  const productId = $('products')?.value || '';
  const spec = standards.packagingSpecs.find(s => s.productId === productId && s.unitsPerCarton > 0);
  const unitsInput = $('units-per-carton');
  if (unitsInput) unitsInput.value = spec?.unitsPerCarton ?? '';
  if ($('packaging-spec-hint')) $('packaging-spec-hint').textContent = spec
    ? `Mỗi lần tạo 1 lô · Theo quy chuẩn SKU: ${spec.unitsPerCarton} sản phẩm/carton`
    : 'Chọn SKU đã có quy chuẩn đóng gói trong Master Data.';
  updateProductionExpiry();
  total();
}

function openLineSkuDialog(line) {
  if (!standardsReady) return;
  $('line-sku-notice').textContent = '';
  editingRuleLine = line;
  ruleDraftIds = new Set(standards.lineRules.filter(r => r.productionLine === line).map(r => r.productId));
  if ($('line-sku-dialog-title')) $('line-sku-dialog-title').textContent = `Chọn SKU cho Line ${line}`;
  if ($('rule-sku-search')) $('rule-sku-search').value = '';
  renderRuleSkusTable();
  $('line-sku-dialog')?.showModal();
  $('rule-sku-search').focus();
}

function renderRuleSkusTable() {
  if (!$('rule-skus-table')) return;
  const published = filteredRuleSkus();
  if ($('rule-selected-count')) $('rule-selected-count').textContent = `Đang chọn ${ruleDraftIds.size} SKU cho Line ${editingRuleLine}`;
  $('rule-skus-table').replaceChildren(table(['Chọn', 'Mã SKU', 'Tên sản phẩm', 'Quy chuẩn đóng gói'], published.map(p => {
    const cb = el('input');
    cb.type = 'checkbox';
    cb.className = 'table-checkbox';
    cb.value = p.id;
    cb.setAttribute('aria-label', `Chọn ${p.sku} · ${p.name}`);
    cb.checked = ruleDraftIds.has(p.id);
    cb.onchange = () => {
      if (cb.checked) ruleDraftIds.add(p.id);
      else ruleDraftIds.delete(p.id);
      if ($('rule-selected-count')) $('rule-selected-count').textContent = `Đang chọn ${ruleDraftIds.size} SKU cho Line ${editingRuleLine}`;
    };
    const spec = standards.packagingSpecs.find(s => s.productId === p.id);
    const specText = spec?.unitsPerCarton > 0 ? `${spec.unitsPerCarton} sp/thùng` : 'Chưa cấu hình';
    return [cb, code(p.sku), p.name, specText];
  })));
}

function renderStandardsDialog() {
  setSpecSku($('spec-product')?.value || '');
  if ($('packaging-specs-table')) {
    $('packaging-specs-table').replaceChildren(table(['SKU', 'Tên sản phẩm', 'SP / carton', 'Thao tác'], standards.packagingSpecs.map(s => {
      const actions = el('div', null, 'row-actions');
      const editBtn = el('button', 'Sửa', 'btn-sm');
      editBtn.type = 'button';
      editBtn.onclick = () => { setSpecSku(s.productId); $('spec-units').value = s.unitsPerCarton; };
      const delBtn = el('button', 'Xóa', 'btn-sm');
      delBtn.type = 'button';
      delBtn.onclick = async () => {
        if (busy || !standardsReady || !await confirmAction({
          title: 'Xóa quy chuẩn đóng gói?',
          message: 'SKU này sẽ không thể sản xuất cho đến khi được cấu hình lại.',
          facts: [['SKU', `${s.sku} · ${s.productName}`], ['Quy cách', `${s.unitsPerCarton} sản phẩm/thùng`]],
          confirmLabel: 'Xóa quy chuẩn'
        })) return;
        return run(async () => {
          const message = $('packaging-notice');
          message.textContent = '';
          try {
            await api(`/api/standards/packaging/${s.productId}`, 'DELETE');
          } catch (error) {
            const warning = el('span', `Không xóa được quy chuẩn ${s.sku}. ${error.message}`, 'error');
            warning.setAttribute('role', 'alert');
            actions.replaceChildren(editBtn, delBtn, warning);
            return;
          }
          if ($('spec-product').value === s.productId) setSpecSku('');
          message.textContent = `Đã xóa quy chuẩn đóng gói của ${s.sku}.`;
          await loadProductStandards();
        });
      };
      actions.append(editBtn, delBtn);
      return [code(s.sku), s.productName, s.unitsPerCarton, actions];
    })));
  }
  if ($('line-rules-summary')) {
    $('line-rules-summary').replaceChildren(table(['Line sản xuất', 'Số SKU', 'SKU được phép sản xuất', 'Thao tác'], ['A', 'B', 'C', 'D'].map(line => {
      const items = standards.lineRules.filter(r => r.productionLine === line);
      const editBtn = el('button', 'Cấu hình SKU', 'btn-sm primary');
      editBtn.type = 'button';
      editBtn.onclick = () => openLineSkuDialog(line);
      return [`Line ${line}`, items.length ? `${items.length} SKU` : 'Tất cả', items.length ? items.map(r => r.sku).join(', ') : 'Chưa giới hạn (cho phép tất cả SKU)', editBtn];
    })));
  }
}

function setStandardsReady(ready) {
  standardsReady = ready;
  for (const id of ['btn-pick-production-sku', 'btn-pick-spec-sku', 'save-packaging', 'btn-save-line-skus']) {
    $(id).disabled = !ready;
  }
}

async function loadProductStandards() {
  const request = ++standardsRequest;
  const status = $('standards-status');
  setStandardsReady(false);
  $('line-rules-summary').replaceChildren();
  $('packaging-specs-table').replaceChildren();
  status.hidden = !['master-data', 'production'].includes(page);
  status.textContent = 'Đang tải quy chuẩn sản xuất…';
  try {
    const [products, std] = await Promise.all([api('/api/catalog/products'), api('/api/standards')]);
    if (request !== standardsRequest) return;
    if (!Array.isArray(products) || !Array.isArray(std?.packagingSpecs) || !Array.isArray(std?.lineRules)) {
      throw new Error('Dữ liệu quy chuẩn không đầy đủ.');
    }
    catalogProducts = products;
    standards = std;
    renderSkuOptionsForLine();
    if (page === 'master-data') renderStandardsDialog();
    setStandardsReady(true);
    status.hidden = true;
  } catch (error) {
    if (request !== standardsRequest) return;
    standards = { packagingSpecs: [], lineRules: [] };
    setProductionSku('');
    const retry = el('button', 'Thử lại');
    retry.type = 'button';
    retry.onclick = loadProductStandards;
    status.replaceChildren(el('span', `Không tải được quy chuẩn sản xuất. ${error.message}`, 'error'), retry);
  }
}

async function loadCatalog() {
  const [, whs] = await Promise.all([
    loadProductStandards(),
    api('/api/catalog/warehouses').catch(error => {
      if (error.status === 503) return [];
      throw error;
    })
  ]);
  warehouses = whs;
  if ($('ready-destination-warehouse')) {
    const cur = $('ready-destination-warehouse').value;
    $('ready-destination-warehouse').replaceChildren(new Option('-- Chọn kho đích tiếp nhận --', ''));
    warehouses.filter(w => w.isActive).forEach(w => $('ready-destination-warehouse').append(new Option(w.code + ' · ' + w.name, w.id)));
    $('ready-destination-warehouse').value = cur;
  }
}

function updateProductionExpiry() {
  const input = $('production-expiry');
  if (!input) return;
  const product = catalogProducts.find(p => p.id === $('products')?.value);
  void loadProductionPlanOptions();
  const dateValue = $('production-date').value;
  const shelfLifeDays = product?.shelfLifeHours / 24;
  const hasDateOnlyShelfLife = Number.isInteger(shelfLifeDays) && shelfLifeDays > 0;
  const expiry = new Date(dateValue + 'T00:00:00Z');
  if (hasDateOnlyShelfLife) expiry.setUTCDate(expiry.getUTCDate() + shelfLifeDays);
  input.value = hasDateOnlyShelfLife && !Number.isNaN(expiry.getTime()) && expiry.getUTCFullYear() <= 9999
    ? expiry.toISOString().slice(0, 10) : '';
  $('production-expiry-hint').textContent = product && !hasDateOnlyShelfLife
    ? (product.shelfLifeHours > 0 ? 'SKU này cần giờ sản xuất để tính HSD.' : 'SKU chưa có thời hạn sử dụng chuẩn trong FSCM.')
    : 'Tự tính theo thời hạn chuẩn của SKU trong FSCM.';
  $('btn-simulate-production').disabled = !input.value || stalePlan || loadingPlans;
}

initProductionForm();
if ($('btn-pick-production-sku')) $('btn-pick-production-sku').onclick = () => openSkuPicker('production');
if ($('btn-pick-spec-sku')) $('btn-pick-spec-sku').onclick = () => openSkuPicker('spec');
if ($('close-sku-picker')) $('close-sku-picker').onclick = () => $('sku-picker-dialog')?.close();
if ($('sku-picker-search')) $('sku-picker-search').oninput = () => renderSkuPickerTable();
if ($('close-line-sku-dialog')) $('close-line-sku-dialog').onclick = () => $('line-sku-dialog')?.close();
if ($('cancel-line-sku-dialog')) $('cancel-line-sku-dialog').onclick = () => $('line-sku-dialog')?.close();
if ($('rule-sku-search')) $('rule-sku-search').oninput = () => renderRuleSkusTable();
if ($('btn-rule-select-all')) $('btn-rule-select-all').onclick = () => {
  filteredRuleSkus().forEach(p => ruleDraftIds.add(p.id));
  renderRuleSkusTable();
};
if ($('btn-rule-deselect-all')) $('btn-rule-deselect-all').onclick = () => {
  filteredRuleSkus().forEach(p => ruleDraftIds.delete(p.id));
  renderRuleSkusTable();
};
if ($('btn-save-line-skus')) $('btn-save-line-skus').onclick = async () => {
  const dialog = $('line-sku-dialog');
  if (busy || !standardsReady || !dialog.open) return;
  const productionLine = editingRuleLine;
  const productIds = [...ruleDraftIds];
  if (!productIds.length && !await confirmAction({
    title: `Bỏ giới hạn SKU cho Line ${productionLine}?`,
    message: `Toàn bộ danh sách SKU của Line ${productionLine} sẽ bị xóa. Line này sẽ được phép sản xuất tất cả SKU đã phát hành có quy chuẩn đóng gói.`,
    confirmLabel: 'Bỏ giới hạn SKU'
  })) return;
  return run(async () => {
    $('line-sku-notice').textContent = '';
    try {
      await api('/api/standards/line-skus', 'POST', { productionLine, productIds });
    } catch (error) {
      $('line-sku-notice').textContent = error.message;
      notice(error.message, true);
      return;
    }
    dialog.close();
    await loadProductStandards();
    notice(productIds.length ? `Đã lưu ${productIds.length} SKU cho Line ${productionLine}.` : `Đã bỏ giới hạn SKU cho Line ${productionLine}.`);
  });
};
if ($('packaging-spec-form')) $('packaging-spec-form').onsubmit = e => {
  e.preventDefault();
  if (!standardsReady) return;
  if (!$('spec-product')?.value) { notice('Vui lòng chọn SKU trước khi lưu quy chuẩn.', true); return; }
  run(async () => {
    await api('/api/standards/packaging', 'POST', {
      productId: $('spec-product').value,
      unitsPerCarton: Number($('spec-units').value)
    });
    $('packaging-notice').textContent = '';
    await loadProductStandards();
    notice('Đã lưu quy chuẩn đóng gói cho SKU.');
  });
};
function updateSkuSyncFields() {
  const daily = $('sku-sync-mode').value === 'Daily';
  $('sku-sync-interval-field').hidden = daily;
  $('sku-sync-daily-field').hidden = !daily;
  $('sku-sync-minutes').disabled = daily;
  $('sku-sync-times').disabled = !daily;
  $('sku-sync-times').required = daily;
}

const skuSyncStatuses = {
  Running: { label: 'Đang chạy', badge: 'badge-info' },
  Succeeded: { label: 'Thành công', badge: 'badge-success' },
  Failed: { label: 'Thất bại', badge: 'badge-warning' }
};
let skuSyncHistoryPage = 1;

function showSkuSyncStatus(schedule) {
  const last = schedule.lastSyncedAt ? datetime(schedule.lastSyncedAt) : 'Chưa đồng bộ';
  const next = schedule.nextRunAt ? datetime(schedule.nextRunAt) : '—';
  const parts = [];
  const attempt = schedule.lastRun;
  if (attempt) {
    const result = skuSyncStatuses[attempt.status].label;
    parts.push(`Lần chạy gần nhất: ${result} lúc ${datetime(attempt.startedAt)}${attempt.error ? ' (' + attempt.error + ')' : ''}`);
  }
  parts.push(`Đồng bộ thành công gần nhất: ${last}`, `Lịch tiếp theo: ${next}`);
  $('sku-sync-status').textContent = parts.join(' · ');
}

function showSkuSyncSchedule(schedule) {
  $('sku-sync-mode').value = schedule.mode;
  $('sku-sync-minutes').value = schedule.intervalMinutes ?? '';
  $('sku-sync-times').value = schedule.dailyTimes.join(', ');
  $('sku-sync-save').disabled = false;
  showSkuSyncStatus(schedule);
  updateSkuSyncFields();
}

async function loadSkuSyncSchedule(updateForm = true) {
  try {
    const schedule = await api('/api/catalog/sync-schedule');
    if (updateForm) showSkuSyncSchedule(schedule);
    else showSkuSyncStatus(schedule);
  } catch (error) {
    $('sku-sync-status').textContent = error.message;
  }
}

async function loadSkuSyncHistory(page) {
  const history = await api('/api/catalog/sync-history?page=' + page);
  skuSyncHistoryPage = history.page;
  const pageCount = Math.max(1, Math.ceil(history.total / history.pageSize));
  $('sku-sync-history-paging').hidden = pageCount < 2;
  $('sku-sync-history-page').textContent = `Trang ${history.page}/${pageCount}`;
  $('prev-sku-sync-history').disabled = history.page <= 1;
  $('next-sku-sync-history').disabled = history.page >= pageCount;
  const rows = history.items.map(attempt => {
    const outcome = skuSyncStatuses[attempt.status];
    const details = el('details');
    details.append(el('summary', attempt.error ? 'Xem lỗi' : 'Xem chi tiết'));
    if (attempt.error) details.append(el('p', attempt.error));
    details.append(el('p', 'Mã lượt '), code(attempt.id));
    if (attempt.retryOfId) details.append(el('p', 'Chạy lại lượt '), code(attempt.retryOfId));
    if (attempt.error) details.append(el('p'), button('Đồng bộ lại', () => retrySkuSync(attempt.id)));
    const elapsedSeconds = attempt.finishedAt
      ? Math.max(0, Math.floor((Date.parse(attempt.finishedAt) - Date.parse(attempt.startedAt)) / 1000))
      : null;
    const duration = elapsedSeconds === null ? '—' : elapsedSeconds === 0 ? 'Dưới 1 giây' : elapsedSeconds + ' giây';
    return [datetime(attempt.startedAt), attempt.retryOfId ? 'Chạy lại' : 'Theo lịch',
      el('span', outcome.label, 'badge ' + outcome.badge), duration,
      attempt.skuCount ?? '—', details];
  });
  $('sku-sync-history-table').replaceChildren(rows.length
    ? table(['Bắt đầu (giờ Việt Nam)', 'Kiểu chạy', 'Kết quả', 'Thời gian chạy', 'Số SKU đồng bộ', 'Chi tiết'], rows)
    : el('p', 'Chưa ghi nhận lượt đồng bộ nào.', 'empty'));
}

async function refreshSkuSyncHistory(page, message = '') {
  try {
    await loadSkuSyncHistory(page);
    $('sku-sync-history-status').textContent = message;
  } catch (error) {
    $('sku-sync-history-status').textContent = [message, error.message].filter(Boolean).join(' ');
  }
}

async function retrySkuSync(id) {
  $('sku-sync-history-status').textContent = 'Đang đồng bộ lại SKU…';
  try {
    const attempt = await api(`/api/catalog/sync-history/${id}/retry`, 'POST');
    const message = attempt.status === 'Succeeded'
      ? `Đồng bộ lại thành công. Đã đồng bộ ${attempt.skuCount} SKU.`
      : `Đồng bộ lại thất bại. ${attempt.error}`;
    await Promise.all([refreshSkuSyncHistory(1, message), loadSkuSyncSchedule(false)]);
  } catch (error) {
    $('sku-sync-history-status').textContent = error.message;
  }
}

if ($('sku-sync-history')) {
  $('open-sku-sync-history').onclick = () => run(async () => {
    $('sku-sync-history').showModal();
    $('sku-sync-history-status').textContent = 'Đang tải lịch sử đồng bộ…';
    await Promise.all([refreshSkuSyncHistory(1), loadSkuSyncSchedule(false)]);
  });
  $('close-sku-sync-history').onclick = () => $('sku-sync-history').close();
  $('refresh-sku-sync-history').onclick = () => run(async () => {
    await Promise.all([refreshSkuSyncHistory(skuSyncHistoryPage), loadSkuSyncSchedule(false)]);
  });
  $('prev-sku-sync-history').onclick = () => run(() => refreshSkuSyncHistory(skuSyncHistoryPage - 1));
  $('next-sku-sync-history').onclick = () => run(() => refreshSkuSyncHistory(skuSyncHistoryPage + 1));
}

if ($('sku-sync-form')) {
  $('sku-sync-mode').onchange = updateSkuSyncFields;
  $('sku-sync-form').onsubmit = event => {
    event.preventDefault();
    return run(async () => {
      const mode = $('sku-sync-mode').value;
      const schedule = await api('/api/catalog/sync-schedule', 'POST', {
        mode,
        intervalMinutes: mode === 'Interval' ? Number($('sku-sync-minutes').value) : null,
        dailyTimes: mode === 'Daily' ? $('sku-sync-times').value.split(',').map(time => time.trim()) : []
      });
      showSkuSyncSchedule(schedule);
      notice('Đã lưu lịch đồng bộ SKU.');
    });
  };
}

const schedulePeriods = { day: 'Ngày', week: 'Tuần', month: 'Tháng', year: 'Năm' };
let loadProductionSchedules = null;

async function loadCurrentPage() {
  if (page === 'reports') return initializeFactoryReports();
  if (page === 'production-schedules') {
    await loadProductionSchedules();
    return restoreBatchView();
  }
  if (page === 'master-data') return loadProductStandards();
  if (page === 'master-transport') return factoryTransport.load();
  if (page === 'master-sync') return loadSkuSyncSchedule();
  if (page === 'production') await loadProductStandards();
  else await Promise.all([loadCatalog(), factoryTransport.load()]);
  await refresh();
  await restoreBatchView();
}
if ($('login-form')) $('login-form').onsubmit = e => { e.preventDefault(); run(async () => { const data = Object.fromEntries(new FormData(e.target)); const user = await api('/api/session/login', 'POST', data); e.target.reset(); signedIn(user); await loadCurrentPage(); notice(''); }); };

if ($('refresh')) $('refresh').onclick = () => run(async () => {
  await loadProductStandards();
  await refresh();
  notice('Đã làm mới dữ liệu.');
});
if ($('add-factory-vehicle')) $('add-factory-vehicle').onclick = () => factoryTransport.edit('vehicles');
if ($('add-factory-driver')) $('add-factory-driver').onclick = () => factoryTransport.edit('drivers');
if ($('trace-form')) {
  const section = $('trace-result');
  $('trace-form').oninput = () => {
    ++traceRequest;
    section.replaceChildren();
  };
  $('trace-form').onsubmit = async e => {
    e.preventDefault();
    const request = ++traceRequest;
    const value = new FormData(e.target).get('code').trim();
    section.replaceChildren(el('p', 'Đang tra cứu…'));
    try {
      if (!value) throw new Error('Vui lòng nhập mã cần tra cứu.');
      const result = await api('/api/trace?code=' + encodeURIComponent(value));
      if (request === traceRequest) renderTraceResult(section, result);
    } catch (error) {
      if (request !== traceRequest) return;
      const message = error.status === 404 ? `Không tìm thấy mã ${value}.` : error.message;
      section.replaceChildren(el('p', message, 'error'));
    }
  };
}

function renderTraceResult(section, t) {
  const info = el('div', null, 'detail-grid'); info.append(detail('Batch', t.batch.code), detail('SKU / line', t.sku + ' · ' + t.batch.productionLine), detail('NSX / HSD', date(t.batch.productionDate) + ' / ' + date(t.batch.expirationDate)), detail('Carton', t.carton?.code || '—'), detail('Serial', t.unit?.code || '—')); section.replaceChildren(info, button('Mở chi tiết lô và mapping', () => openBatch(t.batch.id)));
  section.append(el('p', t.pallet ? 'Trạng thái nhà máy: ' + status[t.pallet.status] + '. Vị trí tồn hiện tại và lịch sử chứng từ xem tại FSCM.' : t.cartonCodes.length + ' carton thuộc phạm vi truy xuất.'));
  section.append(table(['Carton trong phạm vi truy xuất'], t.cartonCodes.map(c => [code(c)])));
  if (t.units.length) section.append(table(['STT', 'Serial sản phẩm trong carton'], t.units.map(u => [u.sequence, code(u.code)])));
}

(async () => {
  try {
    const user = await api('/api/session');
    signedIn(user);
    await loadCurrentPage();
    notice('');
  } catch (e) {
    if ($('login') && !$('login').hidden) notice('');
    else notice(e.message, true);
  }
})();
