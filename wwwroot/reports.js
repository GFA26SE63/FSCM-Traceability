let factoryReport = 'dispatches';
let factoryReportRequest = 0;
let productionTrend = null;
let reportWarehouseCatalog;
let reportExport;
const reportNumber = new Intl.NumberFormat('vi-VN');
const reportVietnamDate = new Intl.DateTimeFormat('en-CA', { timeZone: 'Asia/Ho_Chi_Minh', year: 'numeric', month: '2-digit', day: '2-digit' });
const reportColors = ['#235bd8', '#087b5c', '#b65108', '#7743af', '#aa365c'];
const dayMilliseconds = 86_400_000;
const reportPageSize = 10;

function initializeFactoryReports() {
  const parts = Object.fromEntries(reportVietnamDate.formatToParts(new Date()).map(({ type, value }) => [type, value]));
  const reset = () => {
    $('report-from').value = `${parts.year}-${parts.month}-01`;
    $('report-to').value = `${parts.year}-${parts.month}-${parts.day}`;
    $('report-warehouse').value = $('report-line').value = '';
  };
  reset();
  $('clear-report-filters').onclick = () => { reset(); return loadFactoryReport(); };
  $('report-tab-dispatches').onclick = () => switchFactoryReport('dispatches');
  $('report-tab-production').onclick = () => switchFactoryReport('production');
  $('report-filters').onsubmit = event => { event.preventDefault(); loadFactoryReport(); };
  $('report-filters').oninput = $('report-filters').onchange = () => {
    ++factoryReportRequest;
    clearFactoryReport();
    $('report-status').className = '';
    $('report-status').textContent = 'Bộ lọc đã thay đổi. Nhấn Xem báo cáo để cập nhật.';
  };
  $('report-export').onclick = exportFactoryReport;
  $('report-chart-sku').onchange = drawProductionTrend;
  if (typeof ResizeObserver !== 'undefined') {
    const observer = new ResizeObserver(drawProductionTrend);
    observer.observe($('report-chart'));
  }
  void api('/api/standards').then(({ lines }) => {
    const selector = $('report-line');
    const options = new Map(Array.from(selector.options, option => [option.value, option.text]));
    const previous = selector.value;
    for (const line of lines ?? []) if (!options.has(line.code)) options.set(line.code, line.name);
    selector.replaceChildren(...Array.from(options, ([value, name]) => new Option(name, value)));
    selector.value = previous;
  }).catch(() => {});
  return switchFactoryReport('dispatches');
}

function switchFactoryReport(kind) {
  factoryReport = kind;
  const production = kind === 'production';
  $('report-warehouse-field').hidden = production;
  $('report-line-field').hidden = !production;
  for (const tab of ['dispatches', 'production']) {
    const active = kind === tab;
    const element = $('report-tab-' + tab);
    element.className = 'subtab-btn' + (active ? ' active' : '');
    element.setAttribute('aria-pressed', String(active));
  }
  return loadFactoryReport();
}

function clearFactoryReport() {
  productionTrend = null;
  reportExport = null;
  $('report-export').disabled = true;
  $('report-totals').replaceChildren();
  for (const id of ['report-trend', 'report-line-summary', 'report-detail']) $(id).hidden = true;
}

async function loadFactoryReport() {
  const request = ++factoryReportRequest;
  const kind = factoryReport;
  const from = $('report-from').value;
  const to = $('report-to').value;
  const feedback = $('report-status');
  const production = kind === 'production';
  clearFactoryReport();
  feedback.className = '';
  if (!from || !to || from > to || (Date.parse(to) - Date.parse(from)) / dayMilliseconds >= 366) {
    feedback.className = 'error';
    feedback.textContent = 'Chọn khoảng ngày hợp lệ, tối đa 366 ngày.';
    return;
  }

  const params = new URLSearchParams({ from, to });
  const selector = $(production ? 'report-line' : 'report-warehouse');
  const filter = selector.value;
  const filterLabel = selector.selectedOptions?.[0]?.textContent || filter;
  if (filter) params.set(production ? 'line' : 'warehouseId', filter);
  feedback.textContent = 'Đang tải báo cáo…';
  try {
    const [data, catalog] = await Promise.all([
      api('/api/reports/' + kind + '?' + params),
      production ? undefined : loadReportWarehouseCatalog(),
    ]);
    if (request !== factoryReportRequest) return;
    const names = production ? null : dispatchWarehouseNames(data.warehouses, catalog);
    if (!production && filter && !names.has(filter)) names.set(filter, filterLabel);
    const sheets = production ? renderProductionReport(data, from, to) : renderDispatchReport(data, names, filter);
    const rows = production ? data : data.rows;
    if (production) {
      const lines = new Set([...Array.from(selector.options, option => option.value).filter(Boolean), ...rows.map(row => row.productionLine)]);
      selector.replaceChildren(new Option('Tất cả line', ''), ...Array.from(lines).sort().map(line => new Option(line, line)));
      selector.value = filter;
    }
    const hasRows = rows.length > 0;
    if (hasRows) {
      const measures = production ? productionMeasures : quantityMeasures;
      const scope = production ? (filter || 'Tất cả line') : (filter ? names.get(filter) || filterLabel : 'Tất cả kho');
      const summary = [['Từ ngày', date(from)], ['Đến ngày', date(to)], [production ? 'Dây chuyền' : 'Kho nhận', scope], [], ...reportTotals(rows, measures)];
      reportExport = {
        filename: `bao-cao-${production ? 'san-xuat' : 'xuat-den-kho'}-${from}_${to}.xlsx`,
        sheets: [['Tổng hợp', summary], ...sheets],
      };
      $('report-export').disabled = false;
    }
    feedback.textContent = hasRows ? '' : 'Không có dữ liệu trong khoảng ngày và bộ lọc đã chọn.';
  } catch (error) {
    if (request !== factoryReportRequest) return;
    feedback.className = 'error';
    feedback.textContent = error.message;
  }
}

function exportFactoryReport() {
  if (!reportExport) return;
  const { filename, sheets } = reportExport;
  try {
    downloadReportWorkbook(filename, sheets);
  } catch (error) {
    const feedback = $('report-status');
    feedback.className = 'error';
    feedback.textContent = error.message;
  }
}

function loadReportWarehouseCatalog() {
  if (!reportWarehouseCatalog) {
    reportWarehouseCatalog = api('/api/catalog/warehouses')
      .then(rows => new Map(rows.map(warehouse => [warehouse.id, warehouse.name])))
      .catch(() => { reportWarehouseCatalog = undefined; return new Map(); });
  }
  return reportWarehouseCatalog;
}

function dispatchWarehouseNames(warehouses, catalog) {
  const names = new Map(catalog);
  for (const { id, name } of warehouses) names.set(id, name || names.get(id) || `Kho ${id}`);
  return names;
}

function reportTotals(rows, measures) {
  return measures.map(([label, key]) => [label, rows.reduce((sum, row) => sum + row[key], 0)]);
}

function showReportTotals(rows, measures) {
  const metrics = reportTotals(rows, measures).map(([label, total]) => {
    const metric = el('div', label, 'report-stat');
    metric.append(el('strong', reportNumber.format(total)));
    return metric;
  });
  $('report-totals').replaceChildren(...metrics);
}

const quantityMeasures = [['Carton', 'cartonCount'], ['Thành phẩm', 'unitCount']];
const productionMeasures = [['Lô sản xuất', 'batchCount'], ...quantityMeasures];
const reportCells = (row, measures) => measures.map(([, key]) => row[key]);

function renderReportTable(id, title, headers, rows) {
  const container = $(id);
  const pager = $(id + '-pager');
  const sheet = [title, [headers, ...rows]];
  const makeTable = pageRows => table(headers, pageRows.map(row => row.map(cell =>
    typeof cell === 'number' ? reportNumber.format(cell) : cell)));
  const pages = Math.ceil(rows.length / reportPageSize);
  pager.hidden = pages <= 1;
  if (pager.hidden) {
    pager.replaceChildren();
    container.replaceChildren(makeTable(rows));
    return sheet;
  }

  let page = 1;
  const summary = el('span');
  summary.setAttribute('aria-live', 'polite');
  const previous = el('button', 'Trang trước', 'btn-sm');
  const next = el('button', 'Trang sau', 'btn-sm');
  previous.type = next.type = 'button';
  previous.onclick = () => showPage(page - 1);
  next.onclick = () => showPage(page + 1);
  const controls = el('div', null, 'pager-buttons');
  controls.append(previous, next);
  pager.replaceChildren(summary, controls);

  function showPage(number) {
    page = number;
    const offset = (page - 1) * reportPageSize;
    container.replaceChildren(makeTable(rows.slice(offset, offset + reportPageSize)));
    summary.textContent = `${reportNumber.format(rows.length)} dòng · Trang ${page}/${pages}`;
    previous.disabled = page === 1;
    next.disabled = page === pages;
  }

  showPage(1);
  return sheet;
}

function renderDispatchReport(data, names, selected) {
  const warehouseSelect = $('report-warehouse');
  const options = [...names].sort((a, b) => a[1].localeCompare(b[1], 'vi'));
  warehouseSelect.replaceChildren(new Option('Tất cả kho', ''), ...options.map(([id, name]) => new Option(name, id)));
  warehouseSelect.value = names.has(selected) ? selected : '';
  showReportTotals(data.rows, quantityMeasures);
  $('report-detail-title').textContent = 'Chi tiết theo ngày và kho nhận';
  $('report-detail-note').textContent = 'Số lượng tại thời điểm xuất xưởng.';
  const detail = renderReportTable('report-rows', 'Theo ngày và kho nhận', ['Ngày xuất', 'Kho nhận', ...quantityMeasures.map(([label]) => label)],
    data.rows.map(row => [date(row.dispatchDate), names.get(row.warehouseId) || row.warehouseId, ...reportCells(row, quantityMeasures)]));
  $('report-detail').hidden = false;
  return [detail];
}

function renderProductionReport(rows, from, to) {
  showReportTotals(rows, productionMeasures);
  const dailyLines = new Map();
  const skus = new Map();
  for (const row of rows) {
    const dayLine = `${row.productionDate}/${row.productionLine}`;
    if (!dailyLines.has(dayLine)) {
      dailyLines.set(dayLine, { productionDate: row.productionDate, productionLine: row.productionLine,
        batchCount: 0, palletCount: 0, cartonCount: 0, unitCount: 0 });
    }
    const total = dailyLines.get(dayLine);
    for (const [, key] of productionMeasures) total[key] += row[key];

    if (!skus.has(row.sku)) skus.set(row.sku, { sku: row.sku, name: row.productName, total: 0, days: new Map() });
    const product = skus.get(row.sku);
    product.total += row.unitCount;
    product.days.set(row.productionDate, (product.days.get(row.productionDate) ?? 0) + row.unitCount);
  }

  const columns = productionMeasures.map(([label]) => label);
  const lineSummary = renderReportTable('report-line-rows', 'Theo ngày và line', ['Ngày sản xuất', 'Line', ...columns],
    [...dailyLines.values()].map(row => [date(row.productionDate), row.productionLine, ...reportCells(row, productionMeasures)]));
  $('report-line-summary').hidden = rows.length === 0;
  $('report-detail-title').textContent = 'Chi tiết sản xuất theo SKU';
  $('report-detail-note').textContent = 'Sản lượng tính theo ngày sản xuất ghi trên lô, gồm hàng đã đóng, đã xuất và đã có kết quả nhận tại kho.';
  const detail = renderReportTable('report-rows', 'Chi tiết theo SKU', ['Ngày sản xuất', 'Line', 'SKU', 'Sản phẩm', ...columns],
    rows.map(row => [date(row.productionDate), row.productionLine, row.sku, row.productName, ...reportCells(row, productionMeasures)]));
  $('report-detail').hidden = false;
  if (!rows.length) return;

  const start = Date.parse(from);
  const days = Array.from({ length: (Date.parse(to) - start) / dayMilliseconds + 1 }, (_, index) =>
    new Date(start + index * dayMilliseconds).toISOString().slice(0, 10));
  const products = [...skus.values()].sort((a, b) => b.total - a.total || a.sku.localeCompare(b.sku));
  productionTrend = { days, products };
  const selector = $('report-chart-sku');
  const previous = selector.value;
  selector.replaceChildren(new Option(products.length > 5 ? '5 SKU có sản lượng cao nhất' : 'Tất cả SKU trong kỳ', ''),
    ...products.map(product => new Option(`${product.sku} · ${product.name}`, product.sku)));
  selector.value = skus.has(previous) ? previous : '';
  $('report-trend').hidden = false;
  drawProductionTrend();
  return [lineSummary, detail];
}

function drawProductionTrend() {
  if (!productionTrend) return;
  const { days, products } = productionTrend;
  const sku = $('report-chart-sku').value;
  const series = sku ? products.filter(product => product.sku === sku) : products.slice(0, 5);
  const values = series.flatMap(product => [...product.days.values()]);
  const highest = Math.max(1, ...values);
  const lowest = Math.min(...values.filter(value => value > 0));
  const logarithmic = highest / lowest >= 10;
  $('report-chart-scale-note').textContent = logarithmic
    ? 'Trục sản lượng dùng thang logarit để dễ đọc các mức thấp khi có ngày tăng đột biến. Ngày không sản xuất vẫn ở mức 0.'
    : 'Trục sản lượng dùng thang tuyến tính, bắt đầu từ 0.';
  $('report-chart-legend').replaceChildren(...series.map((product, index) => {
    const item = el('li', `${product.sku} · ${product.name}`);
    const key = el('span', null, 'report-legend-key');
    key.style.backgroundColor = reportColors[index];
    item.prepend(key);
    return item;
  }));

  const canvas = $('report-chart');
  const context = canvas.getContext?.('2d');
  if (!context) return;
  const { width, height } = canvas.getBoundingClientRect();
  if (!width || !height) return;
  const dpr = window.devicePixelRatio || 1;
  canvas.width = Math.round(width * dpr);
  canvas.height = Math.round(height * dpr);
  context.scale(dpr, dpr);
  context.font = '12px "Segoe UI", system-ui, sans-serif';
  const step = Math.ceil(highest / 4);
  const magnitude = 10 ** Math.floor(Math.log10(highest));
  const max = logarithmic ? Math.ceil(highest * 1.1 / magnitude) * magnitude : step * 4;
  const left = Math.ceil(context.measureText(reportNumber.format(max)).width) + 15;
  const right = width - 20;
  const top = 16;
  const bottom = height - 30;
  const x = index => days.length === 1 ? (left + right) / 2 : left + (right - left) * index / (days.length - 1);
  // log1p preserves a finite, exact zero baseline while spreading small quantities.
  const fraction = value => logarithmic ? Math.log1p(value) / Math.log1p(max) : value / max;
  const y = value => bottom - (bottom - top) * fraction(value);
  const ticks = logarithmic ? [0] : Array.from({ length: 5 }, (_, index) => step * index);
  if (logarithmic) {
    for (let value = 10 ** Math.max(0, Math.floor(Math.log10(lowest)) - 1); value < max; value *= 10)
      ticks.push(value);
    if (ticks.length > 1 && y(ticks.at(-1)) - y(max) < 28) ticks.pop();
    ticks.push(max);
  }

  context.fillStyle = '#586983';
  context.textAlign = 'right';
  for (const value of ticks) {
    context.strokeStyle = '#dfe6f0';
    context.beginPath();
    context.moveTo(left, y(value));
    context.lineTo(right, y(value));
    context.stroke();
    context.fillText(reportNumber.format(value), left - 7, y(value) + 4);
  }
  const labelCount = Math.min(days.length, Math.max(2, Math.floor((right - left) / 66)));
  context.textAlign = 'center';
  for (let index = 0; index < labelCount; index++) {
    const point = labelCount === 1 ? 0 : Math.round(index * (days.length - 1) / (labelCount - 1));
    context.fillText(date(days[point]).slice(0, 5), x(point), bottom + 21);
  }
  for (const [index, product] of series.entries()) {
    context.strokeStyle = context.fillStyle = reportColors[index];
    context.lineWidth = 2;
    context.beginPath();
    days.forEach((day, dayIndex) => context.lineTo(x(dayIndex), y(product.days.get(day) ?? 0)));
    context.stroke();
    if (days.length <= 31) {
      days.forEach((day, dayIndex) => {
        context.beginPath();
        context.arc(x(dayIndex), y(product.days.get(day) ?? 0), 3, 0, Math.PI * 2);
        context.fill();
      });
    }
  }
}
