const { test } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

class Element {
  constructor(tag) { this.tagName = tag; this.children = []; this.value = ''; this.hidden = false; this.open = false; this.attributes = {}; this.events = {}; this.style = {}; this._text = ''; this.classList = { add() {}, remove() {} }; }
  set textContent(value) { this._text = String(value); this.children = []; }
  get textContent() { return this._text + this.children.map(c => c.textContent || '').join(''); }
  append(...children) { this.children.push(...children); }
  prepend(...children) { this.children.unshift(...children); }
  replaceChildren(...children) { this._text = ''; this.children = children; }
  setAttribute(name, value) { this.attributes[name] = value; }
  addEventListener(name, fn) { (this.events[name] ??= []).push(fn); }
  showModal() { this.open = true; }
  close() { this.open = false; (this.events.close || []).forEach(fn => fn()); }
  scrollIntoView() { this.scrolled = true; }
  focus() { this.focused = true; }
}
function find(node, text) {
  if (node.tagName === 'button' && node.textContent === text) return node;
  for (const child of node.children) { const found = find(child, text); if (found) return found; }
}
function findLink(node, text) {
  if (node.tagName === 'a' && node.textContent === text) return node;
  for (const child of node.children) { const found = findLink(child, text); if (found) return found; }
}
const batchId = '11111111-1111-1111-1111-111111111111';
const batch = { id: batchId, code: 'BID-F01-20261113-A-0001', factoryCode: 'F01', productionLine: 'A', productionDate: '2026-11-13', expirationDate: '2026-11-21', unitsPerCarton: 12 };
const pallet = { id: 'pallet', code: 'PID-F01-20261113-A-0001-0001', status: 'Dispatched', destinationWarehouseId: 'warehouse' };
const carton = 'CID-F01-20261113-A-0001-0001';

test('application shell uses the FSCM logo and exposes workflow navigation items', () => {
  const html = fs.readFileSync(path.join(__dirname, '../wwwroot/index.html'), 'utf8');
  assert.match(html, /<a class="brand" href="\/"[^>]*>/);
  assert.match(html, /<img class="brand-logo" src="\/fscm-logo\.png" alt="FSCM"/);
  assert.match(html, /<aside id="main-nav" class="sidebar"[^>]*>/);
  assert.match(html, /href="\/production"><span class="nav-index">01<\/span><span>Sản xuất &amp; đóng hàng<\/span>/);
  assert.match(html, /href="\/issuance"><span class="nav-index">02<\/span><span>Phát hành đến kho<\/span>/);
  assert.match(html, /href="\/traceability"><span class="nav-index">03<\/span><span>Truy xuất nguồn gốc<\/span>/);
  assert.match(html, /<nav class="breadcrumbs" aria-label="Điều hướng phân cấp">/);
  assert.match(html, /id="breadcrumb-current" aria-current="page">Điều hành traceability/);
  assert.equal((html.match(/src="\/fscm-logo\.png"/g) ?? []).length, 3);
  assert.match(html, /id="login" class="panel login" hidden/);
  assert.match(html, /id="session-loading" class="panel login session-loading"/);
  for (const id of ['production', 'issuance', 'traceability', 'master-data']) assert.match(html, new RegExp(`id="${id}"`));
  assert.match(html, /href="\/master-data"><span class="nav-index">04<\/span><span>Cấu hình Master Data<\/span>/);
  assert.match(html, /href="\/reports"><span class="nav-index">05<\/span><span>Báo cáo nhà máy<\/span>/);
  assert.ok(fs.existsSync(path.join(__dirname, '../wwwroot/fscm-logo.png')));
  const program = fs.readFileSync(path.join(__dirname, '../Program.cs'), 'utf8');
  for (const route of ['/production', '/issuance', '/traceability', '/master-data', '/reports']) assert.ok(program.includes(`app.MapGet("${route}"`));
});
test('transport controls only offer active catalog IDs and reject hand-entered names', async () => {
  const app = await setup('', '/issuance');
  assert.equal(app.nodes['ready-vehicle-number'].disabled, false);
  assert.doesNotMatch(app.nodes['ready-vehicle-number'].textContent, /XE-NGUNG/);
  assert.doesNotMatch(app.nodes['ready-driver-name'].textContent, /Tài xế ngừng/);
  const fields = app.run('factoryTransport.fields()');
  assert.equal(fields.vehicle.tagName, 'select');
  assert.equal(fields.driver.tagName, 'select');
  app.nodes['ready-vehicle-number'].value = '59C-123.45';
  app.nodes['ready-driver-name'].value = 'Tài xế Ba';
  assert.throws(() => app.run("factoryTransport.read($('ready-vehicle-number'), $('ready-driver-name'))"), /Master Data/);
  app.nodes['ready-vehicle-number'].value = 'vehicle-1';
  app.nodes['ready-driver-name'].value = 'driver-1';
  assert.equal(app.run("factoryTransport.read($('ready-vehicle-number'), $('ready-driver-name')).vehicleId"), 'vehicle-1');
});

test('empty and failed transport lookups disable selection and offer a retry', async () => {
  const app = await setup('', '/master-data');
  app.run("api = async () => ({ vehicles: [], drivers: [] })");
  await app.run('factoryTransport.load()');
  assert.equal(app.nodes['ready-vehicle-number'].disabled, true);
  assert.match(app.nodes['ready-vehicle-number'].textContent, /Chưa có xe/);
  assert.ok(findLink(app.nodes['ready-transport-hint'], 'Master Data'));
  app.run("api = async () => { throw new Error('offline'); }");
  await app.run('factoryTransport.load()');
  assert.match(app.nodes['factory-transport-tables'].textContent, /Chưa tải được/);
  const retry = find(app.nodes['factory-transport-tables'], 'Thử tải lại');
  assert.ok(retry);
  app.run("api = async () => ({ vehicles: [{id:'v', plateNumber:'51C-12345', vehicleType:'Xe tải', capacity:100, isActive:true}], drivers: [] })");
  await retry.onclick();
  assert.equal(app.nodes['ready-vehicle-number'].disabled, false);
  assert.match(app.nodes['factory-transport-tables'].textContent, /51C-12345/);
});

test('Master Data creates drivers and edits vehicles without changing their identity', async () => {
  const app = await setup('', '/master-data');
  app.run("globalThis.saved = []; api = async (url, method, body) => { if (method === 'POST') saved.push({url,body}); return {vehicles:[],drivers:[]}; }");
  app.nodes['add-factory-driver'].onclick();
  assert.equal(app.nodes['transport-dialog'].open, true);
  const fields = app.nodes['transport-fields'].children.map(label => label.children[0]);
  ['TX02', 'Tài xế mới', '0901234567', 'GPLX02', 'true'].forEach((value, index) => fields[index].value = value);
  await app.nodes['transport-form'].onsubmit({preventDefault() {}});
  assert.equal(app.nodes['transport-dialog'].open, false);
  assert.deepEqual(JSON.parse(app.run('JSON.stringify(saved[0])')), { url:'/api/transport/drivers', body:{code:'TX02',fullName:'Tài xế mới',phone:'0901234567',licenseNumber:'GPLX02',isActive:true} });
  app.run("factoryTransport.edit('vehicles', {id:'v1',plateNumber:'51C-12345',vehicleType:'Xe tải',capacity:100,isActive:true})");
  const edit = app.nodes['transport-fields'].children.map(label => label.children[0]);
  assert.equal(edit[0].readOnly, true);
  edit[3].value = 'false';
  await app.nodes['transport-form'].onsubmit({preventDefault() {}});
  assert.equal(app.run('saved[1].url'), '/api/transport/vehicles/v1');
  assert.equal(app.run('saved[1].body.isActive'), false);
});

test('Master Data keeps server validation errors inside the open dialog', async () => {
  const app = await setup('', '/master-data');
  app.nodes['add-factory-vehicle'].onclick();
  app.run("api = async () => { throw new Error('Biển số xe đã tồn tại'); }");
  await app.nodes['transport-form'].onsubmit({preventDefault() {}});
  assert.equal(app.nodes['transport-dialog'].open, true);
  assert.match(app.nodes['transport-form-notice'].textContent, /đã tồn tại/);
  assert.equal(app.nodes['transport-save'].disabled, false);
});

async function setup(hash = '', pathname = '/') {
  const html = fs.readFileSync(path.join(__dirname, '../wwwroot/index.html'), 'utf8');
  const nodes = Object.fromEntries([...html.matchAll(/id="([^"]+)"/g)].map(match => [match[1], new Element('div')]));
  const requests = [], location = { pathname, search: '', hash, reload() {} };
  const context = vm.createContext({
    Node: Element, Date, URLSearchParams, console,
    crypto: { randomUUID: () => 'request-key' },
    document: { getElementById(id) { assert.ok(nodes[id], `Unknown element ${id}`); return nodes[id]; }, createElement: tag => new Element(tag), createTextNode: text => { const node = new Element('#text'); node.textContent = text; return node; }, body: new Element('body') },
    Option: class extends Element { constructor(text, value) { super('option'); this.textContent = text; this.value = value; } },
    FormData: class { get(name) { return { palletCount: '2', cartonsPerPallet: '10', unitsPerCarton: '12' }[name]; } },
    location, history: { replaceState(_, __, value) { location.hash = value.includes('#') ? value.slice(value.indexOf('#')) : ''; } },
    fetch: async request => {
      requests.push(request);
      const url = new URL(request, 'http://factory.test/');
      let data;
      if (url.pathname === '/api/session') return { status: 401, ok: false, json: async () => ({}) };
      if (url.pathname === '/api/reports/dispatches') data = {
        warehouses: [{ id: 'warehouse', name: 'Kho Bình Tân' }],
        rows: [{ dispatchDate: '2026-11-14', warehouseId: 'warehouse', palletCount: 2, cartonCount: 20, unitCount: 240 }],
      };
      else if (url.pathname === '/api/reports/production') data = [
        { productionDate: '2026-11-13', productionLine: 'A', sku: 'SKU001', productName: 'Bánh tươi', batchCount: 1, palletCount: 2, cartonCount: 20, unitCount: 240 },
      ];
      else if (url.pathname === '/api/catalog/warehouses' && pathname === '/reports') data = [{ id: 'empty-warehouse', name: 'Kho chưa xuất' }];
      else if (url.pathname === '/api/transport') data = {
        vehicles: [{ id: 'vehicle-1', plateNumber: '59C-123.45', vehicleType: 'Xe tải', capacity: 100, isActive: true }, { id: 'vehicle-2', plateNumber: '59C-888.88', vehicleType: 'Xe lạnh', capacity: 200, isActive: true }, { id: 'vehicle-old', plateNumber: 'XE-NGUNG', vehicleType: 'Xe tải', capacity: 50, isActive: false }],
        drivers: [{ id: 'driver-1', code: 'TX01', fullName: 'Tài xế Ba', phone: '0901234567', licenseNumber: 'GPLX01', isActive: true }, { id: 'driver-old', code: 'OLD', fullName: 'Tài xế ngừng', phone: '0900000000', licenseNumber: 'OLD', isActive: false }]
      };
      else if (url.pathname === '/api/batches') data = [{ batch, sku: 'SKU001', productName: 'Product', pallets: [pallet], cartonCount: 20, unitCount: 240 }];
      else if (url.pathname === '/api/batches/' + batchId) data = { batch, sku: 'SKU001', productName: 'Product', pallets: [{ pallet, cartonCount: 20, unitCount: 240 }], cartonCount: 20, unitCount: 240 };
      else if (url.pathname.endsWith('/mapping')) data = { page: Number(url.searchParams.get('page')), pageSize: 50, totalCount: 120,
        items: [{ batchCode: batch.code, palletCode: pallet.code, cartonCode: carton, sku: 'SKU001', unitCode: 'UID-F01-20261113-A-0001-000001', unitsInCarton: 12, productionDate: batch.productionDate, expirationDate: batch.expirationDate }] };
      else throw new Error('Unexpected request ' + request);
      return { status: 200, ok: true, json: async () => data };
    },
  });
  if (pathname === '/reports')
    vm.runInContext(fs.readFileSync(path.join(__dirname, '../wwwroot/reports.js'), 'utf8'), context);
  vm.runInContext(fs.readFileSync(path.join(__dirname, '../wwwroot/transport.js'), 'utf8'), context);
  vm.runInContext(fs.readFileSync(path.join(__dirname, '../wwwroot/app.js'), 'utf8'), context);
  await new Promise(resolve => setImmediate(resolve));
  vm.runInContext("signedIn({name:'Admin'})", context);
  await vm.runInContext("factoryTransport.load()", context);
  return { nodes, requests, location, context, run: source => vm.runInContext(source, context) };
}

test('factory reports apply date, warehouse and line filters and show the returned quantities', async () => {
  const app = await setup('', '/reports');
  assert.equal(app.nodes['breadcrumb-current'].textContent, 'Báo cáo nhà máy');
  assert.equal(app.nodes.reports.hidden, false);
  assert.equal(app.nodes.production.hidden, true);
  await app.run('initializeFactoryReports()');
  assert.match(app.nodes['report-warehouse'].textContent, /Kho chưa xuất/);
  app.nodes['report-from'].value = '2026-11-01';
  app.nodes['report-to'].value = '2026-11-30';
  app.nodes['report-warehouse'].value = 'warehouse';
  await app.run('loadFactoryReport()');
  assert.ok(app.requests.includes('/api/reports/dispatches?from=2026-11-01&to=2026-11-30&warehouseId=warehouse'));
  assert.match(app.nodes['report-rows'].textContent, /Kho Bình Tân.*240/);
  app.nodes['report-line'].value = 'A';
  await app.run("switchFactoryReport('production')");
  assert.ok(app.requests.includes('/api/reports/production?from=2026-11-01&to=2026-11-30&line=A'));
  assert.match(app.nodes['report-rows'].textContent, /SKU001.*240/);
  assert.match(app.nodes['report-chart-legend'].textContent, /SKU001 · Bánh tươi/);
  assert.match(app.nodes['report-line-rows'].textContent, /13\/11\/2026A.*240/);
  assert.equal(app.nodes['report-trend'].hidden, false);
});

test('factory report tables paginate independently and reset when the report is rendered again', async () => {
  const app = await setup('', '/reports');
  await app.run('initializeFactoryReports()');
  const rows = Array.from({ length: 12 }, (_, index) => ({
    productionDate: `2026-11-${String(25 - index).padStart(2, '0')}`,
    productionLine: 'A', sku: `SKU-${index + 1}`, productName: 'Sữa',
    batchCount: 1, palletCount: 2, cartonCount: 20, unitCount: 240,
  }));
  app.context.productionRows = rows;
  app.context.dispatchRows = rows.map(row => ({ ...row, dispatchDate: row.productionDate, warehouseId: 'warehouse' }));
  const detail = app.nodes['report-rows'];
  const detailPager = app.nodes['report-rows-pager'];
  const line = app.nodes['report-line-rows'];
  const linePager = app.nodes['report-line-rows-pager'];
  app.run("renderDispatchReport({ rows: dispatchRows }, new Map([['warehouse', 'Kho Bình Tân']]), '')");
  assert.match(detailPager.textContent, /12 dòng · Trang 1\/2/);
  assert.doesNotMatch(detail.textContent, /14\/11\/2026/);
  find(detailPager, 'Trang sau').onclick();
  assert.match(detail.textContent, /14\/11\/2026/);
  assert.equal(find(detailPager, 'Trang sau').disabled, true);

  const productionSheets = app.run("renderProductionReport(productionRows, '2026-11-01', '2026-11-30')");
  assert.equal(productionSheets[0][1].length, 13);
  assert.equal(productionSheets[1][1].at(-1)[2], 'SKU-12');
  assert.equal(productionSheets[1][1].at(-1).at(-1), 240);
  const totals = app.nodes['report-totals'].textContent;
  const legend = app.nodes['report-chart-legend'].textContent;
  assert.match(detailPager.textContent, /Trang 1\/2/);
  assert.doesNotMatch(detail.textContent, /SKU-12/);
  find(detailPager, 'Trang sau').onclick();
  assert.match(detail.textContent, /SKU-12/);
  assert.match(line.textContent, /25\/11\/2026/);
  assert.match(linePager.textContent, /Trang 1\/2/);
  find(linePager, 'Trang sau').onclick();
  assert.match(line.textContent, /14\/11\/2026/);
  assert.match(detailPager.textContent, /Trang 2\/2/);
  find(linePager, 'Trang trước').onclick();
  assert.match(line.textContent, /25\/11\/2026/);
  assert.equal(app.nodes['report-totals'].textContent, totals);
  assert.equal(app.nodes['report-chart-legend'].textContent, legend);

  app.run("renderProductionReport(productionRows.slice(0, 1), '2026-11-01', '2026-11-30')");
  assert.equal(detailPager.hidden, true);
  assert.equal(linePager.hidden, true);
  assert.match(detail.textContent, /SKU-1/);
});

test('factory report export uses the last loaded tab and filters and clears on invalid input', async () => {
  const app = await setup('', '/reports');
  const downloads = [];
  app.context.downloadReportWorkbook = (filename, sheets) => downloads.push({ filename, sheets });
  await app.run('initializeFactoryReports()');
  app.nodes['report-from'].value = '2026-11-01';
  app.nodes['report-to'].value = '2026-11-30';
  app.nodes['report-warehouse'].value = 'warehouse';
  await app.run('loadFactoryReport()');
  const exportButton = app.nodes['report-export'];
  assert.equal(exportButton.disabled, false);
  exportButton.onclick();
  assert.equal(downloads[0].filename, 'bao-cao-xuat-den-kho-2026-11-01_2026-11-30.xlsx');
  assert.equal(downloads[0].sheets[0][1][2][1], 'Kho Bình Tân');
  assert.equal(downloads[0].sheets[1][1][1].at(-1), 240);

  app.nodes['report-line'].value = 'A';
  const loading = app.run("switchFactoryReport('production')");
  assert.equal(exportButton.disabled, true);
  exportButton.onclick();
  assert.equal(downloads.length, 1);
  await loading;
  exportButton.onclick();
  assert.equal(downloads[1].sheets[0][1][2][1], 'A');
  assert.equal(downloads[1].sheets[1][0], 'Theo ngày và line');
  assert.equal(downloads[1].sheets[2][1][1][2], 'SKU001');

  app.nodes['report-from'].value = '';
  await app.run('loadFactoryReport()');
  assert.equal(exportButton.disabled, true);
  exportButton.onclick();
  assert.equal(downloads.length, 2);
});

test('production chart keeps small quantities readable alongside a production spike and preserves zero days', async () => {
  const app = await setup('', '/reports');
  const points = [], labels = [];
  const context = {
    scale() {}, measureText: text => ({ width: text.length * 7 }),
    beginPath() {}, moveTo() {}, lineTo() {}, stroke() {}, fill() {},
    fillText: (text, x, y) => labels.push({ text, x, y }),
    arc: (x, y) => points.push({ x, y }),
  };
  app.nodes['report-chart'].getContext = () => context;
  app.nodes['report-chart'].getBoundingClientRect = () => ({ width: 900, height: 320 });
  app.context.window = { devicePixelRatio: 1 };
  const quantities = [0, 120, 360, 3600, 12720];
  app.context.chartRows = quantities.map((unitCount, index) => ({
    productionDate: `2026-11-0${index + 1}`, productionLine: 'A', sku: 'SKU001', productName: 'Sữa',
    batchCount: 1, palletCount: 1, cartonCount: 10, unitCount,
  }));
  app.run("renderProductionReport(chartRows, '2026-11-01', '2026-11-05')");
  assert.equal(points[0].y, 290, 'zero production stays on the baseline');
  assert.ok(points[0].y - points[1].y > 70, '120 units must remain visible beside a 12,720-unit spike');
  assert.ok(points.every(point => Number.isFinite(point.y) && point.y >= 16 && point.y <= 290));
  assert.ok(points.slice(1).every((point, index) => point.y < points[index].y));
  assert.match(app.nodes['report-chart-scale-note'].textContent, /logarit/);
  assert.ok(labels.some(label => label.text === '0'));

  points.length = 0;
  app.context.chartRows = app.context.chartRows.map(row => ({ ...row, unitCount: 0 }));
  app.run("renderProductionReport(chartRows, '2026-11-01', '2026-11-05')");
  assert.ok(points.every(point => point.y === 290), 'an all-zero series remains finite and on the baseline');
  assert.doesNotMatch(app.nodes['report-chart-scale-note'].textContent, /logarit/);
});

test('each workflow route displays only its own page content after sign-in', async () => {
  const issuance = await setup('', '/issuance');
  assert.equal(issuance.nodes.production.hidden, true);
  assert.equal(issuance.nodes['production-overview'].hidden, true);
  assert.equal(issuance.nodes.issuance.hidden, false);
  assert.equal(issuance.nodes.traceability.hidden, true);
  assert.equal(issuance.nodes['nav-issuance'].attributes['aria-current'], 'page');
  assert.equal(issuance.nodes['nav-production'].attributes['aria-current'], 'false');

  const traceability = await setup('', '/traceability');
  assert.equal(traceability.nodes.traceability.hidden, false);
  assert.equal(traceability.nodes.issuance.hidden, true);
  assert.equal(traceability.nodes['nav-traceability'].attributes['aria-current'], 'page');
  assert.equal(traceability.nodes['breadcrumb-current'].textContent, 'Truy xuất nguồn gốc');
});

test('clicking the actual batch detail action opens a visible dialog and loads persisted mapping', async () => {
  const app = await setup(); await app.run('refresh()');
  const button = find(app.nodes.batches, 'Xem chi tiết'); assert.ok(button);
  await button.onclick();
  assert.equal(app.nodes['batch-dialog'].open, true);
  assert.equal(app.nodes['batch-title'].textContent, batch.code);
  assert.ok(app.nodes['batch-detail'].textContent.includes(pallet.code));
  assert.ok(app.nodes['mapping-results'].textContent.includes(carton));
  assert.ok(app.requests.some(url => url.includes('/mapping?')));
});

test('carton table has a "Hiện các serial" button that opens a 10-per-page serial popup for that carton', async () => {
  const app = await setup(); await app.run(`openBatch('${batchId}')`);
  const text = app.nodes['mapping-results'].textContent;
  assert.ok(text.includes(carton)); assert.ok(text.includes('Serial sản phẩm')); assert.ok(!text.includes('Mapping'));
  assert.ok(!text.includes('UID-F01-20261113-A-0001-000001'));
  assert.ok(findLink(app.nodes['mapping-results'], 'In QR sản phẩm'));
  const show = find(app.nodes['mapping-results'], 'Hiện các serial (12)'); assert.ok(show);
  await show.onclick();
  assert.equal(app.nodes['serial-dialog'].open, true);
  assert.equal(app.nodes['batch-dialog'].open, true);
  const url = new URL(app.requests.at(-1), 'http://factory.test/');
  assert.equal(url.searchParams.get('level'), 'units'); assert.equal(url.searchParams.get('carton'), carton);
  assert.equal(url.searchParams.get('pallet'), pallet.code); assert.equal(url.searchParams.get('pageSize'), '10');
  assert.ok(app.nodes['serial-results'].textContent.includes('UID-F01-20261113-A-0001-000001'));
  await find(app.nodes['serial-pager'], 'Trang sau').onclick();
  assert.equal(new URL(app.requests.at(-1), 'http://factory.test/').searchParams.get('page'), '2');
  app.nodes['close-serial'].onclick(); assert.equal(app.nodes['serial-dialog'].open, false); assert.equal(app.nodes['batch-dialog'].open, true);
});
test('pallet "Xem carton" filters the carton table and paging keeps the pallet filter', async () => {
  const app = await setup(); await app.run(`openBatch('${batchId}')`);
  await find(app.nodes['batch-detail'], 'Xem carton').onclick();
  await find(app.nodes['mapping-pager'], 'Trang sau').onclick();
  const url = new URL(app.requests.at(-1), 'http://factory.test/');
  assert.equal(url.searchParams.get('page'), '2'); assert.equal(url.searchParams.get('level'), 'cartons'); assert.equal(url.searchParams.get('pallet'), pallet.code); assert.equal(url.searchParams.get('carton'), null);
});

test('saved detail URL restores a batch and pallet filter without depending on the latest-100 list', async () => {
  const app = await setup('#' + new URLSearchParams({ batch: batchId, level: 'units', carton, pallet: pallet.code, page: '1' }));
  await app.run('restoreBatchView()');
  assert.equal(app.nodes['batch-dialog'].open, true);
  const url = new URL(app.requests.at(-1), 'http://factory.test/');
  assert.equal(url.searchParams.get('pallet'), pallet.code); assert.equal(url.searchParams.get('level'), 'cartons'); assert.equal(url.searchParams.get('carton'), null);
  assert.ok(!app.requests.includes('/api/batches'));
  app.nodes['close-batch'].onclick(); assert.equal(app.nodes['batch-dialog'].open, false); assert.equal(app.location.hash, '');
});


test('searching a serial keeps the pallet filter and resets pagination', async () => {
  const app = await setup(); await app.run(`openBatch('${batchId}')`);
  await find(app.nodes['batch-detail'], 'Xem carton').onclick();
  app.nodes['mapping-pallet'].value = pallet.code;
  app.nodes['mapping-search'].value = 'uid-000001';
  app.nodes['mapping-filter'].onsubmit({ preventDefault() {} });
  await new Promise(resolve => setImmediate(resolve));
  const url = new URL(app.requests.at(-1), 'http://factory.test/');
  assert.equal(url.searchParams.get('search'), 'uid-000001');
  assert.equal(url.searchParams.get('pallet'), pallet.code);
  assert.equal(url.searchParams.get('page'), '1');
});

test('inspection details show missing and quarantined cartons without treating them as accepted', async () => {
  const app = await setup(); await app.run(`openBatch('${batchId}')`);
  const report = JSON.stringify([{ CartonCode: 'C-DAMAGED', Disposition: 'Damaged', Reason: 'Wet', QuarantineLocation: 'Q-01' }, { CartonCode: 'C-MISSING', Disposition: 'Missing', Reason: 'Absent' }]);
  app.context.report = report;
  app.run('batchView.pallets[0].pallet.receiptInspectionJson = report; renderBatch()');
  const text = app.nodes['batch-detail'].textContent;
  assert.ok(text.includes('Hỏng · cách ly')); assert.ok(text.includes('Q-01')); assert.ok(text.includes('Thiếu')); assert.ok(text.includes('C-MISSING'));
});

test('batch detail keeps the original inspection and shows the remaining shortage after replacement', async () => {
  const app = await setup(); await app.run(`openBatch('${batchId}')`);
  app.context.inspection = JSON.stringify([{ CartonCode: 'C-MISSING', Disposition: 'Missing', Reason: 'Absent' }]);
  app.context.reconciliation = { initialMissingCount: 1, outstandingCartonCodes: [], supplements: [{
    receiptCode: 'PNK-BO-SUNG', originalPalletCode: pallet.code, receivedPalletCode: 'PID-THAY-THE',
    receivedCartonCodes: ['CID-THAY-THE'], coveredCartonCodes: ['C-MISSING'],
  }] };
  app.run('batchView.pallets[0].pallet.receiptInspectionJson = inspection; batchView.pallets[0].receiptReconciliation = reconciliation; renderBatch()');
  const text = app.nodes['batch-detail'].textContent;
  assert.match(text, /ThiếuC-MISSING|C-MISSINGThiếu/);
  assert.match(text, /Đã bù 1 · Còn thiếu 0/);
  assert.match(text, /PNK-BO-SUNG.*PID-THAY-THE.*CID-THAY-THE/);
});

test('dispatch form sends only selected packed pallets and excludes already dispatched pallets', async () => {
  const app = await setup(); await app.run(`openBatch('${batchId}')`);
  app.run(`batchView.pallets.push({ pallet: { id: 'new-1', code: 'PID-NEW-1', status: 'Packed' }, cartonCount: 1, unitCount: 12 });
    batchView.pallets.push({ pallet: { id: 'new-2', code: 'PID-NEW-2', status: 'Packed' }, cartonCount: 1, unitCount: 12 });
    warehouses = [{ id: 'warehouse-2', code: 'W2', name: 'Warehouse 2', isActive: true }]; renderBatch();
    globalThis.sent = []; api = async (...args) => { sent.push(args); return {}; }; refresh = async () => {};`);
  const form = app.nodes['batch-detail'].children.find(n => n.tagName === 'form');
  const all = node => [node, ...node.children.flatMap(all)];
  assert.equal(all(form).filter(n => n.type === 'checkbox').length, 0);
  const checks = all(app.nodes['batch-detail']).filter(n => n.type === 'checkbox');
  assert.equal(checks.length, 2);
  checks[1].checked = true; checks[1].onchange();
  form.children[0].children[0].value = 'warehouse-2';
  // Vehicle and driver are required, as on the dispatch-note page.
  form.onsubmit({ preventDefault() {} });
  assert.equal(app.nodes['confirm-dialog'].open, false);
  assert.match(app.nodes.notice.textContent, /xe và tài xế đang hoạt động/);
  form.children[1].children[0].value = 'vehicle-1';
  form.children[2].children[0].value = 'driver-1';
  const pending = form.onsubmit({ preventDefault() {} });
  assert.equal(app.nodes['confirm-dialog'].open, true);
  assert.ok(app.nodes['confirm-body'].textContent.includes('PID-NEW-2'));
  assert.ok(!app.nodes['confirm-body'].textContent.includes('PID-NEW-1'));
  assert.equal(app.run('sent.length'), 0, 'nothing is sent before confirming');
  app.nodes['confirm-ok'].onclick(); await pending;
  const sent = JSON.parse(app.run('JSON.stringify(sent)'));
  assert.deepEqual(sent[0], ['/api/batches/' + batchId + '/dispatch', 'POST', { destinationWarehouseId: 'warehouse-2', palletIds: ['new-2'], vehicleId: 'vehicle-1', driverId: 'driver-1', note: '' }]);
});


test('batch list and detail dialog offer whole-batch QR sheets', async () => {
  const app = await setup(); await app.run('refresh()');
  const listLink = findLink(app.nodes.batches, 'In QR lô');
  assert.ok(listLink); assert.equal(listLink.href, '/api/batches/' + batchId + '/labels'); assert.equal(listLink.target, '_blank');
  assert.ok(find(app.nodes.batches, 'Xem chi tiết'));
  await app.run(`openBatch('${batchId}')`);
  assert.equal(findLink(app.nodes['batch-detail'], 'In QR lô (batch + pallet)').href, '/api/batches/' + batchId + '/labels');
  assert.equal(findLink(app.nodes['batch-detail'], 'In QR đầy đủ (kèm carton)').href, '/api/batches/' + batchId + '/labels?cartons=true');
});

test('issuance section provides 3 subtabs for direct pallet dispatch, dispatch book, and batch list', async () => {
  const app = await setup('', '/issuance');
  assert.equal(app.nodes['view-ready-pallets'].hidden, false);
  assert.equal(app.nodes['view-dispatch-notes'].hidden, true);
  assert.equal(app.nodes['view-batch-list'].hidden, true);

  await app.run("setIssuanceSubtab('dispatch-notes')");
  assert.equal(app.nodes['view-ready-pallets'].hidden, true);
  assert.equal(app.nodes['view-dispatch-notes'].hidden, false);
  assert.equal(app.nodes['view-batch-list'].hidden, true);

  await app.run("setIssuanceSubtab('batch-list')");
  assert.equal(app.nodes['view-ready-pallets'].hidden, true);
  assert.equal(app.nodes['view-dispatch-notes'].hidden, true);
  assert.equal(app.nodes['view-batch-list'].hidden, false);
});

test('ready pallets table renders and allows selecting pallets to create factory dispatch note', async () => {
  const app = await setup('', '/issuance');
  const readyPalletsData = [
    { palletId: 'p-1', palletCode: 'PID-F01-20261121-A-0001-0001', batchId: 'b-1', batchCode: 'BID-F01-20261121-A-0001', sku: 'SKU001', productName: 'Sữa chua', productionLine: 'A', productionDate: '2026-11-21', expirationDate: '2026-12-05', cartonCount: 10, unitCount: 120 },
    { palletId: 'p-2', palletCode: 'PID-F01-20261121-B-0001-0001', batchId: 'b-2', batchCode: 'BID-F01-20261121-B-0001', sku: 'SKU002', productName: 'Sữa chua nha đam', productionLine: 'B', productionDate: '2026-11-21', expirationDate: '2026-12-05', cartonCount: 10, unitCount: 120 }
  ];
  app.context.readyPalletsData = readyPalletsData;
  app.run(`readyPallets = readyPalletsData; warehouses = [{ id: 'wh-1', code: 'WH01', name: 'Kho Thủ Đức', isActive: true }]; renderReadyPallets();`);
  
  const text = app.nodes['ready-pallets-table'].textContent;
  assert.ok(text.includes('PID-F01-20261121-A-0001-0001'));
  assert.ok(text.includes('PID-F01-20261121-B-0001-0001'));

  // Select all pallets
  app.nodes['btn-select-all-pallets'].onclick();
  assert.equal(app.run('selectedReadyPalletIds.size'), 2);
  assert.ok(app.nodes['ready-selected-summary'].textContent.includes('2 pallet'));
  assert.ok(app.nodes['ready-selected-summary'].textContent.includes('20 thùng'));
  assert.ok(app.nodes['ready-selected-summary'].textContent.includes('240 SP'));

  // Set warehouse and check dispatch submission
  app.nodes['ready-destination-warehouse'].value = 'wh-1';
  app.nodes['ready-vehicle-number'].value = 'vehicle-2';
  app.nodes['ready-driver-name'].value = 'driver-1';
  app.run(`globalThis.dispatchedData = []; api = async (url, method, body) => {
    dispatchedData.push({ url, method, body });
    return { id: 'note-1', code: 'PXN-F01-20261121-0001', palletCount: 2 };
  }; refresh = async () => {}; openDispatchNote = async () => {};`);

  // "Hủy" in the confirm popup sends nothing.
  let pending = app.nodes['btn-create-dispatch'].onclick();
  assert.equal(app.nodes['confirm-dialog'].open, true);
  assert.equal(app.nodes['confirm-title'].textContent, 'Xác nhận xuất pallet sang kho');
  assert.ok(app.nodes['confirm-body'].textContent.includes('WH01 · Kho Thủ Đức'));
  assert.ok(app.nodes['confirm-body'].textContent.includes('2 pallet · 20 thùng · 240 sản phẩm'));
  app.nodes['confirm-cancel'].onclick(); await pending;
  assert.equal(app.nodes['confirm-dialog'].open, false);
  assert.equal(app.run('dispatchedData.length'), 0);
  // Confirming sends the dispatch.
  pending = app.nodes['btn-create-dispatch'].onclick();
  app.nodes['confirm-ok'].onclick(); await pending;
  const dispatched = JSON.parse(app.run('JSON.stringify(dispatchedData)'));
  assert.equal(dispatched[0].url, '/api/dispatches');
  assert.equal(dispatched[0].method, 'POST');
  assert.equal(dispatched[0].body.destinationWarehouseId, 'wh-1');
  assert.equal(dispatched[0].body.vehicleId, 'vehicle-2');
  assert.equal(dispatched[0].body.driverId, 'driver-1');
  assert.deepEqual(dispatched[0].body.palletIds.sort(), ['p-1', 'p-2'].sort());
});

test('dispatch notes table renders factory dispatch notes with print link and status badge', async () => {
  const app = await setup('', '/issuance');
  const notesData = [
    { id: 'note-1', code: 'PXN-F01-20261121-0001', factoryCode: 'F01', destinationWarehouseId: 'wh-1', destinationWarehouseName: 'Kho Thủ Đức', vehicleNumber: '59C-888.88', driverName: 'Tài xế Ba', palletCount: 2, cartonCount: 20, unitCount: 240, dispatchedAt: '2026-11-21T14:30:00Z', createdByName: 'Admin', status: 'Dispatched', palletCodes: ['PID-1', 'PID-2'] }
  ];
  app.context.notesData = notesData;
  app.run(`dispatchNotes = notesData; renderDispatchNotes();`);

  const text = app.nodes['dispatch-notes-table'].textContent;
  assert.ok(text.includes('PXN-F01-20261121-0001'));
  assert.ok(text.includes('Kho Thủ Đức'));
  assert.ok(text.includes('59C-888.88 · Tài xế Ba'));
  assert.ok(text.includes('Đang vận chuyển'));
  assert.ok(find(app.nodes['dispatch-notes-table'], 'Xem chi tiết'));
  const printLink = findLink(app.nodes['dispatch-notes-table'], 'In Phiếu (A4)');
  assert.ok(printLink);
  assert.equal(printLink.href, '/api/dispatches/note-1/print');
});

test('dispatch pallet details show only cartons from the selected pallet and open its existing QR sheet', async () => {
  const app = await setup('', '/issuance');
  const requests = [];
  let finishFirst;
  app.context.dispatchApi = async url => {
    requests.push(url);
    if (url === '/api/dispatches/note-1') return {
      note: { id: 'note-1', code: 'PXN-001', palletCount: 2, cartonCount: 3, unitCount: 36 },
      status: 'Dispatched',
      pallets: ['PID-001', 'PID-002'].map(palletCode => ({
        palletCode, batchCode: batch.code, sku: 'SKU001', productName: 'Sữa',
        productionDate: batch.productionDate, expirationDate: batch.expirationDate,
        status: 'Dispatched', cartonCount: 1, unitCount: 12,
      })),
    };
    if (url.endsWith('/replacements')) return { pallets: [] };
    if (url === '/api/pallets/PID-001/manifest') return new Promise(resolve => { finishFirst = resolve; });
    if (url === '/api/pallets/PID-002/manifest') return {
      batch, sku: 'SKU001', productName: 'Sữa', cartons: [{ code: 'CID-002-A' }, { code: 'CID-002-B' }],
    };
    assert.fail('Unexpected request ' + url);
  };
  app.run('api = dispatchApi');
  await app.run("openDispatchNote('note-1')");
  const dispatchDetail = app.nodes['dispatch-detail-content'];
  assert.equal(findLink(dispatchDetail, 'Generate QR').href, '/api/pallets/PID-001/labels');
  const first = find(dispatchDetail, 'PID-001').onclick();
  assert.equal(app.nodes['dispatch-pallet-dialog'].open, true);
  assert.match(app.nodes['dispatch-pallet-content'].textContent, /Đang tải/);
  app.nodes['close-dispatch-pallet'].onclick();
  assert.equal(app.nodes['dispatch-pallet-dialog'].open, false);
  assert.equal(app.nodes['dispatch-dialog'].open, true);

  await find(dispatchDetail, 'PID-002').onclick();
  finishFirst({ batch, sku: 'SKU001', productName: 'Sữa', cartons: [{ code: 'CID-001' }] });
  await first;
  assert.deepEqual(requests.slice(-2), ['/api/pallets/PID-001/manifest', '/api/pallets/PID-002/manifest']);
  assert.equal(app.nodes['dispatch-pallet-title'].textContent, 'PID-002');
  const details = app.nodes['dispatch-pallet-content'].textContent;
  assert.match(details, new RegExp(batch.code));
  assert.match(details, /CID-002-A.*CID-002-B/);
  assert.doesNotMatch(details, /CID-001/);
  assert.equal(app.nodes['dispatch-pallet-qr'].href, '/api/pallets/PID-002/labels');
});

test('dispatch book pages through results and resets the page when search changes', async () => {
  const app = await setup('', '/issuance');
  app.context.note = { id: 'note-1', code: 'PXN-001', destinationWarehouseName: 'Kho Thủ Đức', status: 'Dispatched',
    palletCount: 2, cartonCount: 20, unitCount: 240, dispatchedAt: '2026-11-21T14:30:00Z' };
  app.run(`globalThis.dispatchRequests = []; api = async url => {
    dispatchRequests.push(url);
    const params = new URLSearchParams(url.split('?')[1]);
    const page = Number(params.get('page'));
    return { page, pageSize: 10, totalCount: params.has('search') ? 0 : 17,
      items: params.has('search') ? [] : [{ ...note, code: 'PXN-00' + page }] };
  };`);
  await app.run('loadDispatchNotes()');
  const pager = app.nodes['dispatch-notes-pager'];
  assert.match(pager.textContent, /17 phiếu · Trang 1\/2/);
  assert.equal(find(pager, 'Trang trước').disabled, true);
  await find(pager, 'Trang sau').onclick();
  assert.match(app.nodes['dispatch-notes-table'].textContent, /PXN-002/);
  assert.equal(find(pager, 'Trang sau').disabled, true);

  const status = app.nodes['dispatch-notes-status'];
  status.value = 'PartiallyReceived';
  await status.onchange();
  const statusQuery = new URL(app.run('dispatchRequests').at(-1), 'http://factory.test').searchParams;
  assert.equal(statusQuery.get('status'), 'PartiallyReceived');
  assert.equal(statusQuery.get('page'), '1');

  const search = app.nodes['dispatch-notes-search'];
  search.value = '  Kho Bình Chánh  ';
  await search.oninput();
  const requests = app.run('dispatchRequests');
  const query = new URL(requests.at(-1), 'http://factory.test').searchParams;
  assert.equal(query.get('search'), 'Kho Bình Chánh');
  assert.equal(query.get('status'), 'PartiallyReceived');
  assert.equal(query.get('page'), '1');
  assert.match(app.nodes['dispatch-notes-table'].textContent, /Không tìm thấy phiếu xuất phù hợp/);
});

test('production recalculates a read-only expiry when the SKU or production date changes', async () => {
  const app = await setup();
  app.run(`catalogProducts = [
    {id:'sku-a', sku:'A', name:'A', status:'Published', shelfLifeHours:720},
    {id:'sku-b', sku:'B', name:'B', status:'Published', shelfLifeHours:48},
    {id:'sku-c', sku:'C', name:'C', status:'Published', shelfLifeHours:36}
  ];
  standards = {packagingSpecs:['sku-a','sku-b','sku-c'].map(productId => ({productId, cartonsPerPallet:1, unitsPerCarton:1})),lineRules:[]};`);
  app.nodes['production-date'].value = '2026-12-01';
  app.run("setProductionSku('sku-a')");
  assert.equal(app.nodes['production-expiry'].value, '2026-12-31');
  app.nodes['production-date'].value = '2026-12-03';
  app.nodes['production-form'].oninput();
  assert.equal(app.nodes['production-expiry'].value, '2027-01-02');
  app.run("setProductionSku('sku-b')");
  assert.equal(app.nodes['production-expiry'].value, '2026-12-05');
  app.run("setProductionSku('sku-c')");
  assert.equal(app.nodes['production-expiry'].value, '');
  assert.equal(app.nodes['btn-simulate-production'].disabled, true);
  const html = fs.readFileSync(path.join(__dirname, '../wwwroot/index.html'), 'utf8');
  assert.match(html, /id="production-expiry"[^>]*readonly/);
});

test('master data loads and saves a fixed SKU sync schedule', async () => {
  const app = await setup('', '/master-data');
  app.run(`globalThis.savedSchedule = null;
    api = async (path, method, body) => {
      if (method === 'POST') savedSchedule = body;
      return body || {mode:'Interval', intervalMinutes:5, dailyTimes:[]};
    };`);
  await app.run('loadSkuSyncSchedule()');
  assert.equal(app.nodes['sku-sync-minutes'].value, 5);
  const mode = app.nodes['sku-sync-mode'];
  mode.value = 'Daily';
  mode.onchange();
  assert.equal(app.nodes['sku-sync-interval-field'].hidden, true);
  assert.equal(app.nodes['sku-sync-daily-field'].hidden, false);
  app.nodes['sku-sync-times'].value = '08:00, 15:30';
  await app.nodes['sku-sync-form'].onsubmit({ preventDefault() {} });
  assert.deepEqual(JSON.parse(app.run('JSON.stringify(savedSchedule)')), {mode:'Daily', intervalMinutes:null, dailyTimes:['08:00','15:30']});
});

test('SKU sync history shows the failure and refreshes the linked retry without resetting schedule edits', async () => {
  const app = await setup('', '/master-data');
  app.run(`globalThis.retryPath = null;
    const failure = { id: 'failed-run', status: 'Failed', startedAt: '2026-12-03T01:00:00Z',
      finishedAt: '2026-12-03T01:00:04Z', error: 'FSCM từ chối khóa đồng bộ (HTTP 403).' };
    const retry = { id: 'retry-run', retryOfId: failure.id, status: 'Succeeded',
      startedAt: '2026-12-03T01:05:00Z', finishedAt: '2026-12-03T01:05:03Z', skuCount: 17 };
    api = async (url, method) => {
      if (method === 'POST') { retryPath = url; return retry; }
      if (url === '/api/catalog/sync-schedule') return { lastRun: retryPath ? retry : failure };
      return { items: retryPath ? [retry, failure] : [failure], page: 1, pageSize: 10, total: 12 };
    };`);
  app.nodes['sku-sync-minutes'].value = '35';
  await app.nodes['open-sku-sync-history'].onclick();
  const history = app.nodes['sku-sync-history-table'];
  assert.equal(app.nodes['sku-sync-history'].open, true);
  assert.equal(app.nodes['prev-sku-sync-history'].disabled, true);
  assert.equal(app.nodes['next-sku-sync-history'].disabled, false);
  assert.match(history.textContent, /Thất bại.*HTTP 403/);
  assert.match(app.nodes['sku-sync-status'].textContent, /Lần chạy gần nhất: Thất bại/);
  await find(history, 'Đồng bộ lại').onclick();
  assert.equal(app.run('retryPath'), '/api/catalog/sync-history/failed-run/retry');
  assert.match(history.textContent, /Chạy lại.*Thành công.*17.*failed-run/);
  assert.match(app.nodes['sku-sync-status'].textContent, /Lần chạy gần nhất: Thành công/);
  assert.equal(app.nodes['sku-sync-minutes'].value, '35');
});

test('factory can load SKU and packaging for production while FSCM warehouses are unavailable', async () => {
  const app = await setup();
  app.run(`api = async path => {
    if (path === '/api/catalog/warehouses') throw Object.assign(new Error('FSCM unavailable'), {status:503});
    if (path === '/api/catalog/products') return [{id:'offline-sku', sku:'A', name:'A', status:'Published', shelfLifeHours:720}];
    if (path === '/api/standards') return {packagingSpecs:[{productId:'offline-sku', cartonsPerPallet:1, unitsPerCarton:1}], lineRules:[]};
  };`);
  await app.run('loadCatalog()');
  app.nodes['production-date'].value = '2026-12-01';
  app.run("setProductionSku('offline-sku')");
  assert.equal(app.nodes['production-expiry'].value, '2026-12-31');
  assert.equal(app.nodes['btn-simulate-production'].disabled, false);
  assert.equal(app.run('warehouses.length'), 0);
});

test('production shows the latest expiry and requires another submit after a shelf-life change', async () => {
  const app = await setup();
  const formData = () => ({
    productionDate: app.nodes['production-date'].value,
    expirationDate: app.nodes['production-expiry'].value,
    palletCount: '1', cartonsPerPallet: '1', unitsPerCarton: '1',
  });
  app.context.FormData = class {
    get(name) { return formData()[name]; }
    [Symbol.iterator]() { return Object.entries(formData())[Symbol.iterator](); }
  };
  app.nodes['production-date'].value = '2026-12-01';
  app.run(`catalogProducts = [{id:'sku-a', sku:'A', name:'A', status:'Published', shelfLifeHours:720}];
    standards = {packagingSpecs:[{productId:'sku-a', cartonsPerPallet:1, unitsPerCarton:1}], lineRules:[]};
    setProductionSku('sku-a');
    globalThis.submissions = [];
    api = async (url, method, data) => {
      submissions.push(data.expirationDate);
      if (submissions.length === 1) throw Object.assign(new Error('Kiểm tra HSD và bấm tạo lô lại.'), {currentShelfLifeHours:1440});
      return {id:'new-batch'};
    };
    refresh = async () => {};
    openBatch = async () => {};`);
  const submit = () => app.nodes['production-form'].onsubmit({ preventDefault() {} });
  await submit();
  assert.equal(app.nodes['production-expiry'].value, '2027-01-30');
  assert.match(app.nodes.notice.textContent, /bấm tạo lô lại/);
  assert.deepEqual(Array.from(app.run('submissions')), ['2026-12-31']);
  await submit();
  assert.deepEqual(Array.from(app.run('submissions')), ['2026-12-31', '2027-01-30']);
});

test('dispatch-note page also requires vehicle and driver before the confirm popup', async () => {
  const app = await setup('', '/issuance');
  app.run(`readyPallets = [{ palletId: 'p-1', palletCode: 'PID-1', batchId: 'b', batchCode: 'BID', sku: 'SKU001', productName: 'Sữa', productionLine: 'A', productionDate: '2026-11-21', expirationDate: '2026-12-05', cartonCount: 10, unitCount: 120 }];
    warehouses = [{ id: 'wh-1', code: 'WH01', name: 'Kho Thủ Đức', isActive: true }]; renderReadyPallets(); selectedReadyPalletIds.add('p-1');
    globalThis.sent = []; api = async (...args) => { sent.push(args); return {}; };`);
  app.nodes['ready-destination-warehouse'].value = 'wh-1';
  app.nodes['ready-vehicle-number'].value = '59C-888.88';
  app.nodes['ready-driver-name'].value = '   ';
  await app.nodes['btn-create-dispatch'].onclick();
  assert.equal(app.nodes['confirm-dialog'].open, false);
  assert.match(app.nodes.notice.textContent, /xe và tài xế đang hoạt động/);
  assert.equal(app.run('sent.length'), 0);
  const html = fs.readFileSync(path.join(__dirname, '../wwwroot/index.html'), 'utf8');
  assert.match(html, /id="ready-vehicle-number"[^>]*required/);
  assert.match(html, /id="ready-driver-name"[^>]*required/);
});

test('production requires a published SKU with a packaging spec and permission on the selected line', async () => {
  const app = await setup('', '/production');
  app.run(`
    catalogProducts = [
      { id: 'sku-1', sku: 'SKU001', name: 'Nước suối 500ml', status: 'Published', shelfLifeHours: 720 },
      { id: 'sku-2', sku: 'SKU002', name: 'Trà xanh 330ml', status: 'Published' },
      { id: 'sku-3', sku: 'SKU003', name: 'Nước cam', status: 'Published' },
      { id: 'sku-4', sku: 'SKU004', name: 'Sữa', status: 'Draft' }
    ];
    standards = {
      packagingSpecs: [
        { productId: 'sku-1', sku: 'SKU001', productName: 'Nước suối 500ml', cartonsPerPallet: 40, unitsPerCarton: 24 },
        { productId: 'sku-3', sku: 'SKU003', productName: 'Nước cam', cartonsPerPallet: 10, unitsPerCarton: 12 },
        { productId: 'sku-4', sku: 'SKU004', productName: 'Sữa', cartonsPerPallet: 10, unitsPerCarton: 12 }
      ],
      lineRules: [
        { productionLine: 'A', productId: 'sku-1', sku: 'SKU001' },
        { productionLine: 'A', productId: 'sku-2', sku: 'SKU002' },
        { productionLine: 'C', productId: 'sku-2', sku: 'SKU002' }
      ]
    };
  `);
  app.nodes['production-line'].value = 'A';
  app.run(`openSkuPicker('production');`);
  assert.equal(app.nodes['sku-picker-dialog'].open, true);
  assert.match(app.nodes['sku-picker-table'].textContent, /SKU001/);
  assert.doesNotMatch(app.nodes['sku-picker-table'].textContent, /SKU00[234]/);

  const pickBtn = find(app.nodes['sku-picker-table'], 'Chọn');
  assert.ok(pickBtn);
  pickBtn.onclick();
  assert.equal(app.nodes['sku-picker-dialog'].open, false);
  assert.equal(app.nodes.products.value, 'sku-1');
  assert.equal(app.nodes['cartons-per-pallet'].value, 40);
  assert.equal(app.nodes['units-per-carton'].value, 24);
  assert.equal(app.nodes['btn-simulate-production'].disabled, false);
  const html = fs.readFileSync(path.join(__dirname, '../wwwroot/index.html'), 'utf8');
  assert.match(html, /id="cartons-per-pallet"[^>]*readonly/);
  assert.match(html, /id="units-per-carton"[^>]*readonly/);
  assert.match(app.nodes['packaging-spec-hint'].textContent, /40 carton\/pallet/);

  app.nodes['production-line'].value = 'B';
  app.run(`openSkuPicker('production');`);
  assert.match(app.nodes['sku-picker-table'].textContent, /SKU001/);
  assert.match(app.nodes['sku-picker-table'].textContent, /SKU003/);
  assert.doesNotMatch(app.nodes['sku-picker-table'].textContent, /SKU00[24]/);
  app.run(`setProductionSku('sku-2');`);
  assert.equal(app.nodes.products.value, '');
  assert.equal(app.nodes['cartons-per-pallet'].value, '');
  assert.equal(app.nodes['units-per-carton'].value, '');
  assert.equal(app.nodes['btn-simulate-production'].disabled, true);
  app.nodes.products.value = 'sku-2';
  app.nodes['production-form'].onsubmit({ preventDefault() {} });
  assert.match(app.nodes.notice.textContent, /đã có quy chuẩn đóng gói/);
  assert.ok(!app.requests.includes('/api/batches/simulate'));

  app.nodes['production-line'].value = 'C';
  app.nodes['production-line'].onchange();
  app.run("openSkuPicker('production')");
  assert.match(app.nodes['sku-picker-scope'].textContent, /Line C chưa có SKU phù hợp/);
  assert.equal(find(app.nodes['sku-picker-table'], 'Chọn'), undefined);
  app.nodes['sku-picker-dialog'].close();

  app.run("openSkuPicker('spec')");
  assert.match(app.nodes['sku-picker-table'].textContent, /SKU002.*Chưa cấu hình/);
  app.nodes['sku-picker-dialog'].close();

  app.run(`openLineSkuDialog('A');`);
  assert.equal(app.nodes['line-sku-dialog'].open, true);
  assert.match(app.nodes['line-sku-dialog-title'].textContent, /Line A/);
  assert.match(app.nodes['rule-skus-table'].textContent, /SKU001/);
  assert.match(app.nodes['rule-skus-table'].textContent, /SKU002/);
  app.nodes['rule-sku-search'].value = 'Trà xanh';
  app.run('renderRuleSkusTable();');
  assert.doesNotMatch(app.nodes['rule-skus-table'].textContent, /SKU001/);
  assert.match(app.nodes['rule-skus-table'].textContent, /SKU002/);
});
