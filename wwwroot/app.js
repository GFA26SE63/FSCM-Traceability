const $ = id => document.getElementById(id);
const pagePath = location.pathname === '/master-data' && location.hash === '#factory-transport'
  ? '/master-data/transport' : location.pathname;
const page = ({
  '/production': 'production', '/production-schedules': 'production-schedules', '/issuance': 'issuance',
  '/traceability': 'traceability', '/master-data': 'master-data', '/master-data/transport': 'master-transport',
  '/master-data/synchronization': 'master-sync', '/reports': 'reports'
})[pagePath] || 'production';
const pageTitles = {
  production: 'Điều hành traceability', 'production-schedules': 'Lập lịch sản xuất', issuance: 'Phát hành đến kho',
  traceability: 'Truy xuất nguồn gốc', 'master-data': 'Cấu hình line và quy chuẩn sản xuất',
  'master-transport': 'Xe và tài xế', 'master-sync': 'Đồng bộ dữ liệu', reports: 'Báo cáo nhà máy'
};
const masterPages = ['master-data', 'master-transport', 'master-sync'];
let batches = [], warehouses = [], catalogProducts = [], standards = { packagingSpecs: [], lineRules: [] }, editingRuleLine = 'A', ruleDraftIds = new Set(), skuPickerTarget = 'production', selected = '', busy = false, operation = null, batchView = null;
let readyCartons = [], dispatchQuantities = new Map(), dispatchNotes = [], dispatchOperation;
const DISPATCH_PAGE_SIZE = 10;
let dispatchPage = 1, dispatchTotal = 0, dispatchRequest = 0;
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
  $('stats').hidden = page === 'production-schedules' || masterPages.includes(page);
  $('nav-production-group').open = page === 'production' || page === 'production-schedules';
  $('nav-master-data-group').open = masterPages.includes(page);
  if ($('breadcrumb-current')) $('breadcrumb-current').textContent = pageTitles[page];
  if (page === 'issuance') setIssuanceSubtab(currentIssuanceSubtab);
}
function signedIn(user) {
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
function detail(label, value) { const p = el('p', label); p.append(el('b', value)); return p; }
function badge(statusKey) {
  const meta = dispatchStatusMap[statusKey] || { text: statusKey || '—', badge: 'badge-info' };
  return el('span', meta.text, 'badge ' + meta.badge);
}
function palletLabelsUrl(palletCode) { return '/api/pallets/' + encodeURIComponent(palletCode) + '/labels'; }
function batchLabelUrl(id, cartons = false) { return '/api/batches/' + encodeURIComponent(id) + '/labels' + (cartons ? '?cartons=true' : ''); }
function batchActions(id) { const actions = el('div', null, 'row-actions'); actions.append(button('Xem chi tiết', () => openBatch(id)), link('In QR lô', batchLabelUrl(id))); return actions; }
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

async function refresh() {
  batches = await api('/api/batches');
  if ($('stats')) {
    $('stats').replaceChildren(...[['Lô sản xuất gần đây', batches.length], ['Thùng sản xuất', batches.reduce((n, b) => n + b.cartonCount, 0)], ['Sản phẩm đã đóng gói', batches.reduce((n, b) => n + b.unitCount, 0)]].map(([label, value]) => { const d = el('div', label, 'stat'); d.append(el('strong', value)); return d; }));
  }
  if ($('batches')) {
    $('batches').replaceChildren(table(['Batch', 'SKU / line', 'NSX / HSD', 'Thùng / sản phẩm', 'Thao tác'], batches.map(b => [code(b.batch.code), b.sku + ' · ' + b.batch.productionLine, date(b.batch.productionDate) + ' / ' + date(b.batch.expirationDate), `${b.cartonCount} / ${b.unitCount}`, batchActions(b.batch.id)])));
  }
  if (selected && $('batch-dialog') && $('batch-dialog').open) await openBatch(selected, false);
  try { await loadReadyCartons(); } catch {}
  try { await loadDispatchNotes(); } catch {}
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
    return [code(row.batchCode), row.sku + ' · ' + row.productName, date(row.productionDate) + ' / ' + date(row.expirationDate), row.cartonCount, quantity];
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
      button('Xem chi tiết', () => openDispatchNote(n.id), 'btn-sm'),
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

async function openDispatchNote(id) {
  if (!$('dispatch-dialog')) return;
  $('dispatch-title').textContent = 'Đang tải thông tin phiếu xuất…';
  $('dispatch-detail-content').replaceChildren();
  if (!$('dispatch-dialog').open) $('dispatch-dialog').showModal();

  const data = await api('/api/dispatches/' + encodeURIComponent(id));
  const n = data.note;
  $('dispatch-title').textContent = n.code;
  if ($('dispatch-print-btn')) $('dispatch-print-btn').href = '/api/dispatches/' + encodeURIComponent(n.id) + '/print';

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
  const reconciliation = el('section', null, 'panel');
  content.append(reconciliation);
  await showReplacementProgress(data, reconciliation);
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
      section.append(button('Xem PXN gốc ' + overview.originalDispatchCode,
        () => openDispatchNote(overview.originalDispatchId), 'btn-sm'));
    }
    for (const row of rows) {
      const group = el('div');
      const sourceLine = data.pallets.find(p => p.palletId === row.originalPalletId);
      group.append(el('h4', [sourceLine?.sku, sourceLine?.batchCode, 'PNK gốc ' + row.receiptCode].filter(Boolean).join(' · ')));
      group.append(el('p', `Thiếu ban đầu: ${row.initialShortage} · Đã xuất bù: ${row.dispatched} · Kho đã nhập bổ sung: ${row.received} · Còn thiếu: ${row.outstanding} thùng`));
      if (row.outstanding > 0) group.append(el('p', `Có thể xuất bù thêm: ${row.availableToDispatch} thùng`, 'muted'));
      if (row.dispatches.length) {
        group.append(table(['PXN bù', 'Đã xuất (thùng)', 'Kho đã nhận (thùng)', 'PNK bổ sung'], row.dispatches.map(note => {
          const receipts = row.receipts.filter(receipt => note.palletCodes.includes(receipt.palletCode));
          return [button(note.code, () => openDispatchNote(note.id), 'btn-sm'), String(note.cartonCount),
            String(receipts.reduce((sum, receipt) => sum + receipt.receivedCodes.length, 0)),
            receipts.map(receipt => receipt.receiptCode).join(', ') || '—'];
        })));
      }
      if (!data.note.originalDispatchId && row.availableToDispatch > 0) {
        const pallet = data.pallets.find(p => p.palletId === row.originalPalletId);
        if (pallet) group.append(button('Tạo phiếu xuất bù', () => showReplacementForm(data.note, row, pallet, group), 'primary'));
      }
      section.append(group);
    }
  } catch (error) {
    if (section.isConnected) section.append(el('p', 'Chưa tải được đối chiếu giao bù. ' + error.message));
  }
}

async function showReplacementForm(note, row, originalPallet, group) {
  if (group.querySelector('form')) return;
  const candidates = (await api('/api/cartons/ready')).filter(item => item.sku === originalPallet.sku);
  const form = el('form', null, 'dispatch-form');
  form.append(el('p', 'Kho nhận: ' + note.destinationWarehouseName + ' · Có thể xuất thêm ' + row.availableToDispatch + ' thùng'));
  if (!candidates.length) {
    form.append(el('p', 'Chưa có thùng sẵn sàng xuất bù cho SKU này.'));
    group.append(form);
    return;
  }
  const quantities = new Map();
  form.append(table(['Lô bù', 'Thùng sẵn sàng', 'Thùng xuất bù'], candidates.map(item => {
    const quantity = cartonQuantityInput(Math.min(item.cartonCount, row.availableToDispatch), 0, 'Số thùng bù của ' + item.batchCode);
    quantities.set(item.batchId, quantity);
    return [code(item.batchCode), item.cartonCount, quantity];
  })));
  let operation;
  const transportFields = factoryTransport.fields();
  const submit = el('button', 'Phát hành phiếu xuất bù', 'primary');
  submit.type = 'submit';
  const cancel = el('button', 'Đóng');
  cancel.type = 'button';
  cancel.onclick = () => form.remove();
  form.append(...transportFields.nodes, submit, cancel);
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
  if (view.batch.offlineSkuSyncedAt)
    info.append(detail('Danh mục SKU dùng khi tạo lô', 'Bản đồng bộ lúc ' + datetime(view.batch.offlineSkuSyncedAt)));
  const labels = el('div', null, 'row-actions label-actions');
  labels.append(link('In QR lô', batchLabelUrl(view.batch.id)), link('In QR lô và thùng carton', batchLabelUrl(view.batch.id, true)));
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
    return [code(row.cartonCode), button(`Hiện các serial (${row.unitsInCarton})`, () => openSerials('', row.cartonCode)), actions];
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

function renderSkuPickerTable() {
  if (!$('sku-picker-table')) return;
  const term = ($('sku-picker-search')?.value || '').trim().toLowerCase();
  const line = $('production-line')?.value || 'A';
  const source = skuPickerTarget === 'production'
    ? getAllowedSkusForLine(line)
    : catalogProducts.filter(p => p.status === 'Published');
  const filtered = source.filter(p => !term || p.sku.toLowerCase().includes(term) || p.name.toLowerCase().includes(term));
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
  editingRuleLine = line;
  ruleDraftIds = new Set(standards.lineRules.filter(r => r.productionLine === line).map(r => r.productId));
  if ($('line-sku-dialog-title')) $('line-sku-dialog-title').textContent = `Chọn SKU cho Line ${line}`;
  if ($('rule-sku-search')) $('rule-sku-search').value = '';
  renderRuleSkusTable();
  $('line-sku-dialog')?.showModal();
}

function renderRuleSkusTable() {
  if (!$('rule-skus-table')) return;
  const term = ($('rule-sku-search')?.value || '').trim().toLowerCase();
  const published = catalogProducts.filter(p => p.status === 'Published')
    .filter(p => !term || p.sku.toLowerCase().includes(term) || p.name.toLowerCase().includes(term));
  if ($('rule-selected-count')) $('rule-selected-count').textContent = `Đang chọn ${ruleDraftIds.size} SKU cho Line ${editingRuleLine}`;
  $('rule-skus-table').replaceChildren(table(['Chọn', 'Mã SKU', 'Tên sản phẩm', 'Quy chuẩn đóng gói'], published.map(p => {
    const cb = el('input');
    cb.type = 'checkbox';
    cb.className = 'table-checkbox';
    cb.value = p.id;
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
      delBtn.onclick = () => run(async () => {
        await api(`/api/standards/packaging/${s.productId}`, 'DELETE');
        await reloadStandards();
        notice(`Đã xóa quy chuẩn đóng gói của ${s.sku}.`);
      });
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

async function reloadStandards() {
  standards = await api('/api/standards');
  renderSkuOptionsForLine();
  renderStandardsDialog();
  renderScheduleSkuOptions();
}

async function loadProductStandards() {
  const [products, std] = await Promise.all([
    api('/api/catalog/products'),
    api('/api/standards').catch(() => ({ packagingSpecs: [], lineRules: [] }))
  ]);
  catalogProducts = products;
  standards = std || { packagingSpecs: [], lineRules: [] };
  renderSkuOptionsForLine();
  renderStandardsDialog();
  renderScheduleSkuOptions();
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

let productionPlanProduct = null;
let productionPlanLoad = 0;
async function loadProductionPlanOptions() {
  if (page !== 'production') return;
  const productId = $('products').value;
  if (productionPlanProduct === productId) return;
  const token = ++productionPlanLoad;
  productionPlanProduct = productId;
  const select = $('production-plan');
  select.replaceChildren(new Option('Tự liên kết kế hoạch trong ngày', ''));
  if (!productId) return;
  try {
    const rows = await api('/api/production-schedules/available?productId=' + productId);
    if (token !== productionPlanLoad) return;
    select.append(...rows.map(row => new Option(row.sku + ' · ' + schedulePeriods[row.period] + ' ' + date(row.startDate)
      + ' · ' + Math.max(0, row.publishedCartonCount - row.producedQuantity) + ' thùng còn lại · v' + row.publishedVersion, row.id)));
    $('production-plan-hint').textContent = 'Chọn kế hoạch khi sản xuất sớm hoặc trễ. Bỏ trống để tự liên kết kế hoạch đúng ngày.';
  } catch (error) {
    if (token !== productionPlanLoad) return;
    productionPlanProduct = null;
    $('production-plan-hint').textContent = error.message;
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
  $('btn-simulate-production').disabled = !input.value;
}

function total() {
  if (!$('production-form') || !$('production-total')) return;
  if (!$('products')?.value) {
    $('production-total').textContent = '';
    return;
  }
  const unitsPerCarton = Number($('units-per-carton').value);
  const cartons = Number($('production-carton-count').value);
  if (![unitsPerCarton, cartons].every(value => Number.isInteger(value) && value > 0)) {
    $('production-total').textContent = '';
    return;
  }
  $('production-total').textContent = '1 lô · ' + cartons + ' thùng · ' + cartons * unitsPerCarton + ' sản phẩm';
}
if ($('production-date')) $('production-date').value = new Date().toLocaleDateString('sv-SE', { timeZone: 'Asia/Ho_Chi_Minh' });
if ($('production-form')) {
  $('production-form').oninput = () => { updateProductionExpiry(); total(); };
  renderSkuOptionsForLine();
}
if ($('production-line')) $('production-line').onchange = () => { renderSkuOptionsForLine(); };
if ($('btn-pick-production-sku')) $('btn-pick-production-sku').onclick = () => openSkuPicker('production');
if ($('btn-pick-spec-sku')) $('btn-pick-spec-sku').onclick = () => openSkuPicker('spec');
if ($('close-sku-picker')) $('close-sku-picker').onclick = () => $('sku-picker-dialog')?.close();
if ($('sku-picker-search')) $('sku-picker-search').oninput = () => renderSkuPickerTable();
if ($('close-line-sku-dialog')) $('close-line-sku-dialog').onclick = () => $('line-sku-dialog')?.close();
if ($('cancel-line-sku-dialog')) $('cancel-line-sku-dialog').onclick = () => $('line-sku-dialog')?.close();
if ($('rule-sku-search')) $('rule-sku-search').oninput = () => renderRuleSkusTable();
if ($('btn-rule-select-all')) $('btn-rule-select-all').onclick = () => {
  const term = ($('rule-sku-search')?.value || '').trim().toLowerCase();
  catalogProducts.filter(p => p.status === 'Published')
    .filter(p => !term || p.sku.toLowerCase().includes(term) || p.name.toLowerCase().includes(term))
    .forEach(p => ruleDraftIds.add(p.id));
  renderRuleSkusTable();
};
if ($('btn-rule-deselect-all')) $('btn-rule-deselect-all').onclick = () => {
  const term = ($('rule-sku-search')?.value || '').trim().toLowerCase();
  catalogProducts.filter(p => p.status === 'Published')
    .filter(p => !term || p.sku.toLowerCase().includes(term) || p.name.toLowerCase().includes(term))
    .forEach(p => ruleDraftIds.delete(p.id));
  renderRuleSkusTable();
};
if ($('btn-save-line-skus')) $('btn-save-line-skus').onclick = () => {
  run(async () => {
    await api('/api/standards/line-skus', 'POST', { productionLine: editingRuleLine, productIds: [...ruleDraftIds] });
    $('line-sku-dialog')?.close();
    await reloadStandards();
    notice(`Đã lưu ${ruleDraftIds.size} SKU cho Line ${editingRuleLine}.`);
  });
};
if ($('packaging-spec-form')) $('packaging-spec-form').onsubmit = e => {
  e.preventDefault();
  if (!$('spec-product')?.value) { notice('Vui lòng chọn SKU trước khi lưu quy chuẩn.', true); return; }
  run(async () => {
    await api('/api/standards/packaging', 'POST', {
      productId: $('spec-product').value,
      unitsPerCarton: Number($('spec-units').value)
    });
    await reloadStandards();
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

let scheduleRows = null, scheduleLoad = 0, scheduleView = 'calendar';
const schedulePeriods = { day: 'Ngày', week: 'Tuần', month: 'Tháng', year: 'Năm' };
const scheduleDate = $('schedule-date');
const scheduleMonth = $('schedule-view-month');
const todayInVietnam = () => new Date().toLocaleDateString('sv-SE', { timeZone: 'Asia/Ho_Chi_Minh' });
const scheduleUtcDate = value => new Date(value + 'T00:00:00Z');
const scheduleIso = value => value.toISOString().slice(0, 10);

function renderScheduleSkuOptions() {
  if (page !== 'production-schedules') return;
  const select = $('schedule-sku');
  const previous = select.value;
  const productIds = new Set(standards.packagingSpecs.filter(spec => spec.unitsPerCarton > 0).map(spec => spec.productId));
  const options = catalogProducts.filter(product => product.status === 'Published' && productIds.has(product.id));
  select.replaceChildren(new Option('Chọn SKU', ''), ...options.map(p => new Option(p.sku + ' · ' + p.name, p.id)));
  if (options.some(product => product.id === previous)) select.value = previous;
  updateScheduleTotal();
}

let scheduleDistributionInputs = [];
let editingScheduleVersion = null;
function readScheduleDistributions() {
  return scheduleDistributionInputs.map(row => ({ id: row.id, destinationWarehouseId: row.warehouse.value,
    quantity: Number(row.quantity.value), plannedDispatchDate: row.dispatch.value, readyAtWarehouseDate: row.ready.value }));
}
function scheduleDistributionRows(row) {
  return row?.distributions ?? (row?.destinationWarehouseId ? [{id:row.id,destinationWarehouseId:row.destinationWarehouseId,
    quantity:row.cartonCount,plannedDispatchDate:row.startDate,readyAtWarehouseDate:row.readyAtWarehouseDate}] : []);
}
function renderScheduleDistributions(rows) {
  const host = $('schedule-distributions');
  scheduleDistributionInputs = rows.map(row => {
    const warehouse = document.createElement('select');
    warehouse.append(new Option('Chọn kho', ''), ...warehouses.filter(w => w.isActive || w.id === row.destinationWarehouseId).map(w => new Option(w.code + ' · ' + w.name, w.id)));
    warehouse.value = row.destinationWarehouseId || '';
    const quantity = document.createElement('input'); quantity.type = 'number'; quantity.min = '1'; quantity.max = '9999'; quantity.step = '1'; quantity.value = row.quantity ?? 1;
    const dispatch = document.createElement('input'); dispatch.type = 'date'; dispatch.value = row.plannedDispatchDate || scheduleDate.value;
    const ready = document.createElement('input'); ready.type = 'date'; ready.value = row.readyAtWarehouseDate || scheduleDate.value;
    for (const input of [warehouse, quantity, dispatch, ready]) { input.required = true; input.oninput = updateScheduleTotal; }
    return {id: row.id || crypto.randomUUID(), warehouse, quantity, dispatch, ready};
  });
  host.replaceChildren(...scheduleDistributionInputs.map((row, index) => {
    const fields = el('div', null, 'fields');
    for (const [title, input] of [['Kho đích',row.warehouse],['Số thùng',row.quantity],['Ngày xuất dự kiến',row.dispatch],['Ngày sẵn sàng tại kho',row.ready]]) {
      const label = el('label', title); label.append(input); fields.append(label);
    }
    fields.append(button('Bỏ dòng', () => { renderScheduleDistributions(readScheduleDistributions().filter((_, i) => i !== index)); updateScheduleTotal(); }, 'btn-sm'));
    return fields;
  }));
}
function updateScheduleTotal() {
  const productId = $('schedule-sku').value;
  const cartons = Number($('schedule-count').value);
  const assigned = readScheduleDistributions().reduce((sum, row) => sum + row.quantity, 0);
  $('schedule-count').setCustomValidity?.(assigned > cartons ? 'Tổng phân phối vượt tổng sản xuất dự kiến.' : '');
  $('schedule-total').textContent = productId && Number.isInteger(cartons) && cartons > 0
    ? cartons.toLocaleString('vi-VN') + ' thùng dự kiến · ' + (cartons - assigned) + ' thùng chưa phân phối' : '';
}

function selectedSchedule() {
  const day = scheduleDate.value;
  const period = $('schedule-period').value;
  if (!day || !scheduleDate.validity.valid) return;
  let start = day;
  if (period === 'week') {
    const monday = scheduleUtcDate(day);
    monday.setUTCDate(monday.getUTCDate() - (monday.getUTCDay() + 6) % 7);
    start = scheduleIso(monday);
  }
  if (period === 'month') start = day.slice(0, 7) + '-01';
  if (period === 'year') start = day.slice(0, 4) + '-01-01';
  return scheduleRows?.find(row => row.period === period && row.startDate === start && row.productId === $('schedule-sku').value);
}

function syncScheduleCount() {
  const row = selectedSchedule();
  $('schedule-count').value = row?.cartonCount ?? 1;
  editingScheduleVersion = row?.version ?? null;
  renderScheduleDistributions(scheduleDistributionRows(row));
  $('schedule-state').textContent = row ? (row.status || 'Draft') + ' · v' + (row.version || 1) : 'Draft';
  updateScheduleTotal();
}

function editSchedule(row) {
  $('schedule-period').value = row.period;
  scheduleDate.value = row.startDate;
  $('schedule-sku').value = row.productId;
  $('schedule-count').value = row.cartonCount;
  editingScheduleVersion = row.version ?? null;
  renderScheduleDistributions(scheduleDistributionRows(row));
  $('schedule-state').textContent = (row.status || 'Draft') + ' · v' + (row.version || 1) + ' · Đã phát hành v' + (row.publishedVersion || 0);
  updateScheduleTotal();
  $('schedule-count').focus();
}

function renderScheduleList(rows) {
  if (!rows.length) return el('p', 'Chưa có kế hoạch trong tháng này.', 'empty');
  return table(['Kỳ', 'Bắt đầu', 'SKU · Sản phẩm', 'Số thùng dự kiến', 'Trạng thái', 'Phân phối / thực nhận', 'Thực tế SX / xuất / nhận', 'Thao tác'],
    rows.map(row => {
      const actions = el('div', null, 'row-actions');
      actions.append(button('Sửa', () => editSchedule(row), 'btn-sm'));
      const transition = async action => {
        await api('/api/production-schedules/' + row.id + '/' + action, 'POST', {expectedVersion:row.version});
        await loadProductionSchedules(); syncScheduleCount();
      };
      if (['Draft','PendingChanges'].includes(row.status)) actions.append(button('Phát hành', () => transition('publish'), 'btn-sm'));
      if (row.status !== 'Cancelled') actions.append(button('Hủy phát hành', () => transition('cancel'), 'btn-sm'));
      const distributions = el('div');
      for (const d of scheduleDistributionRows(row)) {
        const warehouse = warehouses.find(w => w.id === d.destinationWarehouseId);
        const actual = row.actualDistributions?.find(a => a.id === d.id);
        distributions.append(el('p', (warehouse?.code || d.destinationWarehouseId) + ' · ' + d.quantity + ' thùng · xuất ' + date(d.plannedDispatchDate) + ' · sẵn sàng ' + date(d.readyAtWarehouseDate)
          + (actual ? ' · đã nhận ' + actual.receivedQuantity + ' · còn ' + actual.quantity : '')));
      }
      for (const d of row.actualDistributions || []) {
        if (scheduleDistributionRows(row).some(x => x.id === d.id)) continue;
        const warehouse = warehouses.find(w => w.id === d.destinationWarehouseId);
        distributions.append(el('p', (warehouse?.code || d.destinationWarehouseId) + ' · ' + d.status + ' · đã nhận ' + d.receivedQuantity + ' · còn ' + d.quantity));
      }
      return [schedulePeriods[row.period], date(row.startDate), row.sku + ' · ' + row.productName, row.cartonCount,
        (row.status || 'Draft') + ' · v' + (row.version || 1) + ' / phát hành v' + (row.publishedVersion || 0), distributions,
        (row.producedQuantity || 0) + ' / ' + (row.dispatchedQuantity || 0) + ' / ' + (row.receivedQuantity || 0), actions];
    }));
}

function renderScheduleCalendar(rows, month) {
  const first = scheduleUtcDate(month + '-01');
  const offset = (first.getUTCDay() + 6) % 7;
  const last = new Date(first);
  last.setUTCMonth(first.getUTCMonth() + 1, 0);
  const byDay = new Map();
  for (const row of rows) {
    const key = row.startDate.startsWith(month) ? Number(row.startDate.slice(8)) : 1;
    if (!byDay.has(key)) byDay.set(key, []);
    byDay.get(key).push(row);
  }
  const today = todayInVietnam();
  const weeks = [];
  for (let start = 1 - offset; start <= last.getUTCDate(); start += 7) {
    const week = [];
    for (let day = start; day < start + 7; day++) {
      const cell = el('div', null, 'schedule-day');
      week.push(cell);
      if (day < 1 || day > last.getUTCDate()) continue;
      const iso = month + '-' + String(day).padStart(2, '0');
      const add = button(String(day), () => {
        $('schedule-period').value = 'day';
        scheduleDate.value = iso;
        syncScheduleCount();
        $('schedule-sku').focus();
      }, 'schedule-day-number');
      add.setAttribute('aria-label', 'Lập lịch ngày ' + date(iso));
      if (iso === today) add.setAttribute('aria-current', 'date');
      cell.append(add);
      for (const row of byDay.get(day) ?? []) {
        const entry = button(null, () => editSchedule(row), 'schedule-entry');
        entry.append(el('strong', row.sku), el('span', schedulePeriods[row.period] + ' · ' + row.cartonCount + ' thùng'));
        if (row.status) entry.append(el('span', row.status + ' · v' + row.version));
        entry.title = row.productName + ' · ' + date(row.startDate);
        cell.append(entry);
      }
    }
    weeks.push(week);
  }
  const calendar = table(['Thứ 2', 'Thứ 3', 'Thứ 4', 'Thứ 5', 'Thứ 6', 'Thứ 7', 'Chủ nhật'], weeks);
  calendar.classList.add('schedule-calendar');
  calendar.querySelector('table').setAttribute('aria-label', 'Lịch sản xuất tháng ' + month.split('-').reverse().join('/'));
  return calendar;
}

function renderSchedules() {
  const output = $('schedule-rows');
  if (scheduleRows === null) return;
  output.replaceChildren(scheduleView === 'calendar'
    ? renderScheduleCalendar(scheduleRows, scheduleMonth.value)
    : renderScheduleList(scheduleRows));
}

async function loadProductionSchedules() {
  if (!warehouses.length) warehouses = await api('/api/catalog/warehouses');
  const token = ++scheduleLoad;
  const month = scheduleMonth.value;
  scheduleRows = null;
  const output = $('schedule-rows');
  if (!month || !scheduleMonth.validity.valid) {
    output.replaceChildren(el('p', 'Chọn tháng để xem kế hoạch.', 'empty'));
    return;
  }
  $('schedule-prev-month').disabled = month === '0001-01';
  $('schedule-next-month').disabled = month === '9999-12';
  output.replaceChildren(el('p', 'Đang tải lịch sản xuất…', 'empty'));
  try {
    const rows = await api('/api/production-schedules/calendar?month=' + month + '-01');
    if (token !== scheduleLoad) return;
    scheduleRows = rows;
    renderSchedules();
    updateScheduleTotal();
  } catch (error) {
    if (token !== scheduleLoad) return;
    output.replaceChildren(el('p', 'Không tải được lịch sản xuất.', 'empty'));
    throw error;
  }
}

if (page === 'production-schedules') {
  scheduleDate.value = todayInVietnam();
  scheduleMonth.value = scheduleDate.value.slice(0, 7);
  async function browseScheduleMonth(month, formDate = month + '-01') {
    scheduleMonth.value = month;
    if (month && scheduleDate.value.slice(0, 7) !== month) scheduleDate.value = formDate;
    try {
      await loadProductionSchedules();
      if (month === scheduleMonth.value && scheduleRows !== null) syncScheduleCount();
    } catch (error) {
      notice(error.message, true);
    }
  }
  function moveScheduleMonth(delta) {
    if (!scheduleMonth.value || !scheduleMonth.validity.valid) return;
    const first = scheduleUtcDate(scheduleMonth.value + '-01');
    first.setUTCMonth(first.getUTCMonth() + delta);
    return browseScheduleMonth(scheduleIso(first).slice(0, 7));
  }
  for (const mode of ['calendar', 'list']) {
    $('schedule-' + mode + '-view').onclick = () => {
      scheduleView = mode;
      for (const view of ['calendar', 'list']) {
        const toggle = $('schedule-' + view + '-view');
        toggle.classList.toggle('active', view === mode);
        toggle.setAttribute('aria-pressed', String(view === mode));
      }
      renderSchedules();
    };
  }
  $('schedule-prev-month').onclick = () => moveScheduleMonth(-1);
  $('schedule-next-month').onclick = () => moveScheduleMonth(1);
  $('schedule-current-month').onclick = () => browseScheduleMonth(todayInVietnam().slice(0, 7), todayInVietnam());
  scheduleMonth.onchange = () => browseScheduleMonth(scheduleMonth.value);
  scheduleDate.onchange = () => scheduleDate.validity.valid && scheduleMonth.value !== scheduleDate.value.slice(0, 7)
    ? browseScheduleMonth(scheduleDate.value.slice(0, 7)) : syncScheduleCount();
  $('schedule-period').onchange = $('schedule-sku').onchange = syncScheduleCount;
  $('schedule-count').oninput = updateScheduleTotal;
  $('schedule-add-distribution').onclick = () => { renderScheduleDistributions([...readScheduleDistributions(), {}]); updateScheduleTotal(); };
  $('production-schedule-form').onsubmit = event => {
    event.preventDefault();
    return run(async () => {
      await api('/api/production-schedules', 'POST', { period: $('schedule-period').value, date: scheduleDate.value,
        productId: $('schedule-sku').value, cartonCount: Number($('schedule-count').value),
        distributions: readScheduleDistributions(), expectedVersion: editingScheduleVersion });
      await loadProductionSchedules();
      syncScheduleCount();
      notice('Đã lưu bản nháp. Phát hành để cập nhật nguồn giao hàng.');
    });
  };
}

async function loadCurrentPage() {
  if (page === 'reports') return initializeFactoryReports();
  if (page === 'production-schedules') return Promise.all([loadProductStandards(), loadProductionSchedules()]);
  if (page === 'master-data') return loadProductStandards();
  if (page === 'master-transport') return factoryTransport.load();
  if (page === 'master-sync') return loadSkuSyncSchedule();
  await Promise.all([loadCatalog(), factoryTransport.load()]);
  await refresh();
  await restoreBatchView();
}
if ($('login-form')) $('login-form').onsubmit = e => { e.preventDefault(); run(async () => { const data = Object.fromEntries(new FormData(e.target)); const user = await api('/api/session/login', 'POST', data); e.target.reset(); signedIn(user); await loadCurrentPage(); notice(''); }); };

if ($('production-form')) $('production-form').onsubmit = e => {
  e.preventDefault();
  const productId = $('products')?.value;
  const line = $('production-line')?.value || 'A';
  const product = getAllowedSkusForLine(line).find(p => p.id === productId);
  if (!product) {
    notice('Vui lòng chọn SKU được phép trên Line và đã có quy chuẩn đóng gói.', true);
    return;
  }
  if (!$('production-expiry').value) {
    notice('Không xác định được HSD. Kiểm tra ngày sản xuất và thời hạn chuẩn của SKU.', true);
    return;
  }
  return run(async () => {
    const data = Object.fromEntries(new FormData(e.target));
    data.cartonCount = Number(data.cartonCount);
    if ($('production-plan').value) data.productionScheduleId = $('production-plan').value;
    const fingerprint = JSON.stringify(data);
    if (operation?.fingerprint !== fingerprint) operation = { fingerprint, key: crypto.randomUUID() };
    let result;
    try {
      result = await api('/api/batches/simulate', 'POST', data, operation.key);
    } catch (error) {
      if (Number.isInteger(error.currentShelfLifeHours)) {
        product.shelfLifeHours = error.currentShelfLifeHours;
        updateProductionExpiry();
      }
      throw error;
    }
    operation = null;
    productionPlanProduct = null;
    await loadProductionPlanOptions();
    await refresh();
    await openBatch(result.id);
    notice('Đã cấp mã lô, thùng carton và serial sản phẩm.');
  });
};
if ($('refresh')) $('refresh').onclick = () => run(async () => {
  await Promise.all([loadCatalog(), factoryTransport.load()]);
  await refresh();
  notice('Đã làm mới dữ liệu.');
});
if ($('add-factory-vehicle')) $('add-factory-vehicle').onclick = () => factoryTransport.edit('vehicles');
if ($('add-factory-driver')) $('add-factory-driver').onclick = () => factoryTransport.edit('drivers');
if ($('trace-form')) $('trace-form').onsubmit = e => { e.preventDefault(); run(async () => {
  const value = new FormData(e.target).get('code').trim(), t = await api('/api/trace?code=' + encodeURIComponent(value)), section = $('trace-result');
  const info = el('div', null, 'detail-grid'); info.append(detail('Batch', t.batch.code), detail('SKU / line', t.sku + ' · ' + t.batch.productionLine), detail('NSX / HSD', date(t.batch.productionDate) + ' / ' + date(t.batch.expirationDate)), detail('Carton', t.carton?.code || '—'), detail('Serial', t.unit?.code || '—')); section.replaceChildren(info, button('Mở chi tiết lô và mapping', () => openBatch(t.batch.id)));
  section.append(el('p', t.pallet ? 'Trạng thái nhà máy: ' + status[t.pallet.status] + '. Vị trí tồn hiện tại và lịch sử chứng từ xem tại FSCM.' : t.cartonCodes.length + ' carton thuộc phạm vi truy xuất.'));
  section.append(table(['Carton trong phạm vi truy xuất'], t.cartonCodes.map(c => [code(c)])));
  if (t.units.length) section.append(table(['STT', 'Serial sản phẩm trong carton'], t.units.map(u => [u.sequence, code(u.code)]))); notice('');
}); };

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
