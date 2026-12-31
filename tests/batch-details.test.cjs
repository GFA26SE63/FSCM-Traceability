const { test } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

class Element {
  constructor(tag) { this.tagName = tag; this.children = []; this.value = ''; this.hidden = false; this.open = false; this.attributes = {}; this.events = {}; this.style = { setProperty(name, value) { this[name] = value; } }; this.validity = { valid: true }; this._text = ''; this.classList = { add() {}, remove() {}, toggle() {} }; }
  set textContent(value) { this._text = String(value); this.children = []; }
  get textContent() { return this._text + this.children.map(c => c.textContent || '').join(''); }
  get options() { return this.children.filter(child => child.tagName === 'option'); }
  append(...children) { this.children.push(...children); }
  prepend(...children) { this.children.unshift(...children); }
  replaceChildren(...children) { this._text = ''; this.children = children; }
  querySelector(tag) { return this.children.find(child => child.tagName === tag); }
  removeAttribute(name) { delete this.attributes[name]; delete this[name]; }
  setAttribute(name, value) { this.attributes[name] = value; }
  addEventListener(name, fn) { (this.events[name] ??= []).push(fn); }
  showModal() { this.open = true; }
  showPopover() { this.open = true; }
  hidePopover() { this.open = false; }
  getBoundingClientRect() { return { left: 0, right: 36, top: 0, bottom: 36 }; }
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
function openActions(app, root) {
  const buttons = [];
  const walk = node => {
    if (node.className === 'action-trigger') buttons.push(node);
    node.children.forEach(walk);
  };
  walk(root);
  buttons[0].onclick();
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
  for (const [id, icon] of [['production-schedules', 'calendar-days'], ['production', 'boxes'], ['issuance', 'package-minus'],
    ['traceability', 'scan-line'], ['master-data', 'settings'], ['master-transport', 'car-front'], ['master-sync', 'arrow-left-right'], ['reports', 'chart-no-axes-column-increasing']]) {
    assert.ok(html.includes(`id="nav-${id}"`));
    assert.ok(html.includes(`data-icon="${icon}"`));
  }
  assert.doesNotMatch(html, /nav-index|ĐIỀU HÀNH NHÀ MÁY/);
  assert.match(html, /id="factory-breadcrumbs"/);
  assert.match(html, /id="factory-page-title"/);
  assert.match(html, /id="login" class="panel login" hidden/);
  assert.match(html, /id="session-loading" class="panel login session-loading"/);
  for (const id of ['production', 'issuance', 'traceability', 'master-data']) assert.match(html, new RegExp(`id="${id}"`));
  assert.ok(fs.existsSync(path.join(__dirname, '../wwwroot/fscm-logo.png')));
  const program = fs.readFileSync(path.join(__dirname, '../Program.cs'), 'utf8');
  for (const route of ['/production', '/production-schedules', '/issuance', '/traceability', '/master-data', '/master-data/transport', '/master-data/synchronization', '/reports']) assert.ok(program.includes(`app.MapGet("${route}"`));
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
  const app = await setup('', '/master-data/transport');
  app.run("api = async () => ({ vehicles: [], drivers: [] })");
  await app.run('factoryTransport.load()');
  assert.equal(app.nodes['ready-vehicle-number'].disabled, true);
  assert.match(app.nodes['ready-vehicle-number'].textContent, /Chưa có xe/);
  assert.equal(app.nodes['ready-transport-hint'].hidden, true);
  app.run("api = async () => { throw new Error('offline'); }");
  await app.run('factoryTransport.load()');
  assert.match(app.nodes['factory-transport-tables'].textContent, /Chưa tải được/);
  const retry = app.nodes['refresh-factory-transport'];
  assert.ok(retry);
  app.run("api = async () => ({ vehicles: [{id:'v', plateNumber:'51C-12345', vehicleType:'Xe tải', capacity:100, isActive:true}], drivers: [] })");
  await retry.onclick();
  assert.equal(app.nodes['ready-vehicle-number'].disabled, false);
  assert.match(app.nodes['factory-transport-tables'].textContent, /51C-12345/);
});

test('Master Data creates drivers and edits vehicles without changing their identity', async () => {
  const app = await setup('', '/master-data/transport');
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
  const app = await setup('', '/master-data/transport');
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
    Node: Element, Date, URL, URLSearchParams, console,
    crypto: { randomUUID: () => 'request-key' },
    document: { getElementById(id) { assert.ok(nodes[id], `Unknown element ${id}`); return nodes[id]; }, createElement: tag => new Element(tag), createElementNS: (_, tag) => new Element(tag), createTextNode: text => { const node = new Element('#text'); node.textContent = text; return node; }, body: new Element('body') },
    Option: class extends Element { constructor(text, value) { super('option'); this.textContent = text; this.value = value; } },
    FormData: class { get(name) { return { palletCount: '2', cartonsPerBatch: '10', unitsPerCarton: '12' }[name]; } },
    window: { innerWidth: 1440, innerHeight: 900 }, location, history: { replaceState(_, __, value) { location.hash = value.includes('#') ? value.slice(value.indexOf('#')) : ''; } },
    fetch: async request => {
      requests.push(request);
      const url = new URL(request, 'http://factory.test/');
      let data;
      if (url.pathname === '/api/session') return { status: 401, ok: false, json: async () => ({}) };
      if (url.pathname === '/api/standards') data = { lines: [] };
      else if (url.pathname === '/api/reports/dispatches') data = {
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
      else if (url.pathname === '/api/cartons/ready') data = [];
      else if (url.pathname === '/api/batches/paged') data = {page:Number(url.searchParams.get('page')),pageSize:Number(url.searchParams.get('pageSize')),totalCount:1,lines:['A'],items:[{batch,sku:'SKU001',productName:'Product',cartonCount:20,unitCount:240}]};
      else if (url.pathname === '/api/batches') data = [{ batch, sku: 'SKU001', productName: 'Product', pallets: [pallet], cartonCount: 20, unitCount: 240 }];
      else if (url.pathname === '/api/batches/' + batchId) data = { batch, sku: 'SKU001', productName: 'Product', pallets: [{ pallet, cartonCount: 20, unitCount: 240 }], cartonCount: 20, unitCount: 240 };
      else if (url.pathname.endsWith('/mapping')) data = { page: Number(url.searchParams.get('page')), pageSize: Number(url.searchParams.get('pageSize')), totalCount: 120,
        items: [{ batchCode: batch.code, palletCode: pallet.code, cartonCode: carton, sku: 'SKU001', unitCode: 'UID-F01-20261113-A-0001-000001', unitsInCarton: 12, productionDate: batch.productionDate, expirationDate: batch.expirationDate }] };
      else throw new Error('Unexpected request ' + request);
      return { status: 200, ok: true, json: async () => data };
    },
  });
  if (pathname === '/reports')
    vm.runInContext(fs.readFileSync(path.join(__dirname, '../wwwroot/reports.js'), 'utf8'), context);
  vm.runInContext(fs.readFileSync(path.join(__dirname, '../wwwroot/transport.js'), 'utf8'), context);
  vm.runInContext(fs.readFileSync(path.join(__dirname, '../wwwroot/schedules.js'), 'utf8'), context);
  vm.runInContext(fs.readFileSync(path.join(__dirname, '../wwwroot/production.js'), 'utf8'), context);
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
  assert.match(detailPager.textContent, /Hiển thị 1–10 \/ 12/);
  assert.doesNotMatch(detail.textContent, /14\/11\/2026/);
  await find(detailPager, 'Sau').onclick();
  assert.match(detail.textContent, /14\/11\/2026/);
  assert.equal(find(detailPager, 'Sau').disabled, true);

  const productionSheets = app.run("renderProductionReport(productionRows, '2026-11-01', '2026-11-30')");
  assert.equal(productionSheets[0][1].length, 13);
  assert.equal(productionSheets[1][1].at(-1)[2], 'SKU-12');
  assert.equal(productionSheets[1][1].at(-1).at(-1), 240);
  const totals = app.nodes['report-totals'].textContent;
  const legend = app.nodes['report-chart-legend'].textContent;
  assert.match(detailPager.textContent, /Hiển thị 1–10 \/ 12/);
  assert.doesNotMatch(detail.textContent, /SKU-12/);
  await find(detailPager, 'Sau').onclick();
  assert.match(detail.textContent, /SKU-12/);
  assert.match(line.textContent, /25\/11\/2026/);
  assert.match(linePager.textContent, /Hiển thị 1–10 \/ 12/);
  await find(linePager, 'Sau').onclick();
  assert.match(line.textContent, /14\/11\/2026/);
  assert.match(detailPager.textContent, /Hiển thị 11–12 \/ 12/);
  await find(linePager, 'Trước').onclick();
  assert.match(line.textContent, /25\/11\/2026/);
  assert.equal(app.nodes['report-totals'].textContent, totals);
  assert.equal(app.nodes['report-chart-legend'].textContent, legend);

  app.run("renderProductionReport(productionRows.slice(0, 1), '2026-11-01', '2026-11-30')");
  assert.equal(detailPager.hidden, false);
  assert.equal(linePager.hidden, false);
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
  assert.equal(issuance.nodes['factory-page-title'].textContent, 'Phát hành đến kho');
  assert.equal(issuance.nodes.issuance.hidden, false);
  assert.equal(issuance.nodes.traceability.hidden, true);
  assert.equal(issuance.nodes['nav-issuance'].attributes['aria-current'], 'page');
  assert.equal(issuance.nodes['nav-production'].attributes['aria-current'], 'false');

  const traceability = await setup('', '/traceability');
  assert.equal(traceability.nodes.traceability.hidden, false);
  assert.equal(traceability.nodes.issuance.hidden, true);
  assert.equal(traceability.nodes['nav-traceability'].attributes['aria-current'], 'page');
  assert.equal(traceability.nodes['breadcrumb-current'].textContent, 'Truy xuất nguồn gốc');

  const production = await setup('', '/production');
  assert.equal(production.nodes['production-schedules'].hidden, true);
  assert.equal(production.nodes['nav-production-group'].open, true);
  const schedules = await setup('', '/production-schedules');
  assert.equal(schedules.nodes.production.hidden, true);
  assert.equal(schedules.nodes['production-schedules'].hidden, false);
  assert.equal(schedules.nodes['nav-production-schedules'].attributes['aria-current'], 'page');
  assert.equal(schedules.nodes['nav-production-group'].open, true);
});

test('each Master Data page opens its own submenu and only requests its own setup data', async () => {
  const cases = [
    ['/master-data', 'master-data', ['/api/catalog/products', '/api/standards']],
    ['/master-data/transport', 'master-transport', ['/api/transport']],
    ['/master-data/synchronization', 'master-sync', ['/api/catalog/sync-schedule']],
  ];
  for (const [path, id, expected] of cases) {
    const { nodes, run } = await setup('', path);
    run(`globalThis.loadedPaths = [];
      api = async path => {
        loadedPaths.push(path);
        if (path === '/api/standards') return { packagingSpecs: [], lineRules: [] };
        if (path === '/api/transport') return { vehicles: [], drivers: [] };
        if (path === '/api/catalog/sync-schedule') return { mode: 'Interval', intervalMinutes: 30, dailyTimes: [] };
        return [];
      };`);
    await run('loadCurrentPage()');
    assert.deepEqual(JSON.parse(run('JSON.stringify(loadedPaths)')), expected);
    for (const [, section] of cases) assert.equal(nodes[section].hidden, section !== id);
    assert.equal(nodes['nav-' + id].attributes['aria-current'], 'page');
    assert.equal(nodes['nav-master-data-group'].open, true);
    assert.equal(nodes['nav-production-group'].open, false);
  }
  const legacy = await setup('#factory-transport', '/master-data');
  assert.equal(legacy.nodes['master-transport'].hidden, false);
  assert.equal(legacy.nodes['master-data'].hidden, true);
});

function schedulePlan() {
  const warehouses = [
    { warehouseId: 'wh1', warehouseCode: 'WH-BT', warehouseName: 'Kho Bình Tân', cartonCount: 15 },
    { warehouseId: 'wh2', warehouseCode: 'WH-DA', warehouseName: 'Kho Dĩ An', cartonCount: 25 }
  ];
  return {
    from: '2026-12-01', to: '2026-12-31', cartonCount: 40,
    products: [{ productId: 'p1', sku: 'SKU001', productName: 'Sữa', cartonCount: 40, unitsPerCarton: 12, producedQuantity: 10, warehouses,
      buckets: [
        { from: '2026-12-01', to: '2026-12-06', cartonCount: 9, destinations: [{ warehouseId: 'wh1', cartonCount: 9 }] },
        { from: '2026-12-07', to: '2026-12-13', cartonCount: 31,
          destinations: [{ warehouseId: 'wh1', cartonCount: 6 }, { warehouseId: 'wh2', cartonCount: 25 }] }
      ] }]
  };
}

test('read-only SKU grid drills into the selected period or one cell without refetching warehouse data', async () => {
  const { nodes, run } = await setup('', '/production-schedules');
  nodes['schedule-date'].value = '2026-12-01';
  run("globalThis.reads = []; globalThis.plan = " + JSON.stringify(schedulePlan()));
  run("api = async (path, method = 'GET') => { reads.push({ path, method }); return plan; }");
  await nodes['schedule-month'].onclick();
  const grid = nodes['schedule-rows'].children[0];
  assert.match(nodes['schedule-totals'].textContent, /40 thùng.*Đã sản xuất10 thùng.*Còn phải làm30 thùng/);
  assert.match(nodes['schedule-caption'].textContent, /1 SKU.*2 kho nhận/);
  assert.doesNotMatch(grid.textContent, /Ghi nhận lô|Sản xuất bổ sung/);
  assert.doesNotMatch(grid.textContent, /Kho Bình Tân|Kho Dĩ An|Sửa|Xóa|Phát hành|Hủy phát hành/);
  const [totals, sku] = grid.querySelector('tbody').children;
  assert.equal(totals.children.length, 7);
  assert.equal(totals.children[1].textContent, '9');
  assert.equal(sku.attributes['data-qty'], 40);
  assert.equal(sku.children[3].children[0].tagName, 'span');
  const summary = sku.children[0].children[0];
  summary.onclick();
  assert.equal(nodes['px-modal'].open, true);
  assert.equal(nodes['px-allocation'].textContent, '40 thùng · 2 kho');
  const bins = nodes['px-bins'];
  assert.equal(bins.children[0].textContent, 'Kho Dĩ AnWH-DA25');
  assert.equal(bins.children[0].children.length, 2);
  nodes['px-search'].value = 'binh tan';
  nodes['px-search'].oninput();
  assert.equal(bins.textContent, 'Kho Bình TânWH-BT15');
  nodes['px-search'].value = 'whda';
  nodes['px-search'].oninput();
  assert.equal(bins.textContent, 'Kho Dĩ AnWH-DA25');
  nodes['px-close'].onclick();
  assert.ok(summary.focused);
  sku.children[1].children[0].onclick();
  assert.equal(nodes['px-when'].textContent, '01–06/12/2026');
  assert.equal(bins.textContent, 'Kho Bình TânWH-BT9');
  assert.equal(run('reads.length'), 1);
  await nodes['px-drill'].onclick();
  assert.equal(run('reads[1].path'), '/api/production-schedules?period=week&date=2026-12-01');
  assert.equal(run("reads.every(r => r.method === 'GET')"), true);
});

test('daily production opens the selected release and distinguishes extra cartons from the remaining plan', async () => {
  const { nodes, run } = await setup('', '/production-schedules');
  const plan = schedulePlan();
  plan.to = plan.from;
  Object.assign(plan.products[0], { productionScheduleId: 's1', publishedVersion: 3, producedQuantity: 20 });
  nodes['schedule-date'].value = plan.from;
  run('globalThis.plan = ' + JSON.stringify(plan));
  run('api = async () => plan; openScheduleProduction = (product, day, trigger) => { globalThis.opened = { product, day, trigger }; }');
  await nodes['schedule-day'].onclick();
  const firstRow = () => nodes['schedule-rows'].children[0].querySelector('tbody').children[0];
  const record = find(firstRow(), 'Ghi nhận lô');
  assert.equal(record.disabled, false);
  assert.equal(record.attributes['aria-haspopup'], 'dialog');
  assert.match(record.attributes['aria-label'], /SKU001/);
  record.onclick();
  assert.equal(run('opened.product === plan.products[0]'), true);
  assert.equal(run('opened.day'), plan.from);
  assert.equal(run('opened.trigger'), record);
  assert.equal(nodes['px-modal'].open, false);

  run('Object.assign(plan.products[0], { producedQuantity: 40, supplementalQuantity: 5 });');
  await run('loadProductionSchedules()');
  assert.match(nodes['schedule-totals'].textContent, /Kế hoạch40 thùng.*Đã sản xuất45 thùng.*5 thùng bổ sung.*Còn phải làm0 thùng/);
  assert.match(firstRow().textContent, /45.*5 thùng bổ sung.*Hoàn thành/);
  const supplement = find(firstRow(), 'Sản xuất bổ sung');
  assert.equal(supplement.disabled, false);
  supplement.onclick();
  assert.equal(run('opened.trigger'), supplement);
  firstRow().children[0].children[0].onclick();
  assert.equal(nodes['px-allocation'].textContent, '40 thùng · 2 kho');

  run('Object.assign(plan.products[0], { productionScheduleId: null, publishedVersion: null });');
  await run('loadProductionSchedules()');
  assert.equal(find(firstRow(), 'Sản xuất bổ sung').disabled, true);
});

test('daily view uses linked production per SKU and gates the packaging filter independently of output', async () => {
  const { nodes, run } = await setup('', '/production-schedules');
  const plan = schedulePlan();
  plan.to = plan.from;
  plan.products[0].producedQuantity = 41;
  plan.products.push({ productId: 'p2', productionScheduleId: 's2', publishedVersion: 1,
    sku: 'SKU002', productName: 'Bánh', cartonCount: 20, producedQuantity: 0, unitsPerCarton: null,
    warehouses: Array.from({ length: 6 }, (_, i) => ({ warehouseId: i, warehouseCode: 'K' + i, warehouseName: 'Kho ' + i, cartonCount: i === 0 ? 5 : 3 })) });
  plan.cartonCount = 60;
  run("api = async () => (" + JSON.stringify(plan) + ")");
  await run('loadCurrentPage()');
  assert.match(nodes['schedule-totals'].textContent, /60 thùng.*Đã sản xuất41 thùng.*Còn phải làm20 thùng.*Thiếu quy cách.*1 SKU · 20 thùng/);
  const rows = nodes['schedule-rows'];
  assert.match(rows.textContent, /SKU001.*Vượt 1 thùng.*SKU002.*Thiếu quy cách/);
  const issues = nodes['schedule-totals'].children[3];
  issues.onclick();
  assert.doesNotMatch(rows.textContent, /SKU001/);
  assert.equal(find(rows, 'Ghi nhận lô').disabled, true);
  rows.children[0].querySelector('tbody').children[0].children[0].children[0].onclick();
  assert.equal(nodes['px-bins'].children.length, 5);
  nodes['px-next'].onclick();
  assert.equal(nodes['px-bins'].children.length, 1);
  nodes['px-search'].value = 'Không có';
  nodes['px-search'].oninput();
  assert.equal(nodes['px-none'].hidden, false);
  nodes['px-erase'].onclick();
  assert.equal(nodes['px-bins'].children.length, 5);
  assert.match(nodes['px-hint'].textContent, /Master Data/);
});

test('year and week views preserve empty dates, and navigation clears old quantities on empty or failed loads', async () => {
  const { nodes, run } = await setup('', '/production-schedules');
  nodes['schedule-date'].value = '2026-12-01';
  const plan = schedulePlan();
  plan.from = '2026-01-01';
  Object.assign(plan.products[0], { producedQuantity: 35, supplementalQuantity: 6, remainingQuantity: 8 });
  plan.products[0].buckets = [{ from: '2026-12-01', to: plan.to, cartonCount: 40, destinations: plan.products[0].warehouses }];
  run("api = async () => (" + JSON.stringify(plan) + ")");
  await nodes['schedule-year'].onclick();
  const rows = nodes['schedule-rows'];
  const annual = rows.children[0].querySelector('tbody').children[1];
  assert.match(nodes['schedule-totals'].textContent, /Đã sản xuất41 thùng.*6 thùng bổ sung.*Còn phải làm8 thùng/);
  assert.doesNotMatch(annual.textContent, /Ghi nhận lô|Sản xuất bổ sung/);
  assert.equal(annual.children.length, 14);
  assert.equal(annual.children[12].children[0].attributes['data-col'], 11);
  plan.from = '2026-11-30';
  plan.to = '2026-12-06';
  plan.products[0].buckets[0].to = '2026-12-01';
  run("api = async () => (" + JSON.stringify(plan) + ")");
  await nodes['schedule-week'].onclick();
  const grid = rows.children[0];
  assert.doesNotMatch(grid.textContent, /Ghi nhận lô|Sản xuất bổ sung/);
  assert.equal(grid.querySelector('tbody').children[1].children.length, 9);
  run("api = async path => { globalThis.last = path; return { from:'2026-12-01',to:'2026-12-01',products:[] }; }");
  await grid.querySelector('thead').children[0].children[2].children[0].onclick();
  assert.equal(run('last'), '/api/production-schedules?period=day&date=2026-12-01');
  assert.match(rows.textContent, /Không có sản lượng/);
  assert.equal(nodes['schedule-totals'].textContent, '');
  await nodes['schedule-month'].onclick();
  assert.equal(run('last'), '/api/production-schedules/calendar?month=2026-12-01');
  run("api = async () => { throw new Error('FSCM offline'); }");
  await nodes['schedule-refresh'].onclick();
  assert.match(rows.textContent, /FSCM offline/);
  assert.doesNotMatch(rows.textContent, /thùng/);
  assert.equal(nodes['schedule-totals'].textContent, '');
});

test('a slow response cannot replace the newly selected production period', async () => {
  const { nodes, run } = await setup('', '/production-schedules');
  nodes['schedule-date'].value = '2026-12-01';
  run("api = async () => new Promise(resolve => { globalThis.finishPrevious = resolve; })");
  const previous = nodes['schedule-month'].onclick();
  nodes['schedule-date'].value = '2027-01-01';
  run("api = async () => ({ from: '2027-01-01', to: '2027-01-31', products: [], cartonCount: 0 })");
  await nodes['schedule-date'].onchange();
  run('finishPrevious(' + JSON.stringify(schedulePlan()) + ')');
  await previous;
  assert.equal(nodes['schedule-range'].textContent, 'Tháng 01/2027');
  assert.equal(nodes['schedule-totals'].textContent, '');
});

test('clicking the actual batch detail action opens a visible dialog and loads persisted mapping', async () => {
  const app = await setup('', '/production'); await app.run('refresh()');
  assert.equal(find(app.nodes['production-history'], 'Xem chi tiết'), undefined);
  openActions(app, app.nodes['production-history']);
  const menu = app.context.document.body;
  const button = find(menu, 'Xem chi tiết');
  assert.ok(button);
  assert.equal(findLink(menu, 'In QR lô và thùng carton')?.href, '/api/batches/' + batchId + '/labels?cartons=true');
  await button.onclick();
  assert.equal(app.nodes['batch-dialog'].open, true);
  assert.equal(app.nodes['batch-title'].textContent, batch.code);
  assert.match(app.nodes['batch-detail'].textContent, /20 thùng/);
  assert.ok(app.nodes['mapping-results'].textContent.includes(carton));
  assert.ok(app.requests.some(url => url.includes('/mapping?')));
});

test('carton tab prints carton QR without exposing product serial actions', async () => {
  const app = await setup(); await app.run(`openBatch('${batchId}')`);
  const text = app.nodes['mapping-results'].textContent;
  assert.match(text, /STT/); assert.ok(text.includes(carton));
  assert.doesNotMatch(text, /Serial sản phẩm|Hiện các serial|UID-/);
  const print = findLink(app.nodes['mapping-results'], 'In QR');
  assert.equal(print.href, '/api/cartons/' + carton + '/labels');
  assert.equal(app.nodes['batch-cartons'].hidden, false);
  assert.equal(app.nodes['batch-inspection'].hidden, true);
  app.nodes['batch-tab-inspection'].onclick();
  assert.equal(app.nodes['batch-cartons'].hidden, true);
  assert.equal(app.nodes['batch-inspection'].hidden, false);
  app.nodes['batch-tab-cartons'].onclick();
  assert.equal(app.nodes['batch-cartons'].hidden, false);
});

test('carton mapping pages through the selected production lot', async () => {
  const app = await setup(); await app.run("openBatch('" + batchId + "')");
  await find(app.nodes['mapping-pager'], 'Sau').onclick();
  const url = new URL(app.requests.at(-1), 'http://factory.test/');
  assert.equal(url.searchParams.get('page'), '2');
  assert.equal(url.searchParams.get('level'), 'cartons');
  assert.equal(url.searchParams.get('pallet'), null);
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


test('searching a carton ID resets the carton mapping to the first page', async () => {
  const app = await setup(); await app.run("openBatch('" + batchId + "')");
  await find(app.nodes['mapping-pager'], 'Sau').onclick();
  app.nodes['mapping-search'].value = 'cid-000001';
  app.nodes['mapping-filter'].onsubmit({ preventDefault() {} });
  await new Promise(resolve => setImmediate(resolve));
  const url = new URL(app.requests.at(-1), 'http://factory.test/');
  assert.equal(url.searchParams.get('search'), 'cid-000001');
  assert.equal(url.searchParams.get('page'), '1');
});

test('inspection details show missing and quarantined cartons without treating them as accepted', async () => {
  const app = await setup(); await app.run(`openBatch('${batchId}')`);
  const report = JSON.stringify([{ CartonCode: 'C-DAMAGED', Disposition: 'Damaged', Reason: 'Wet', QuarantineLocation: 'Q-01' }, { CartonCode: 'C-MISSING', Disposition: 'Missing', Reason: 'Absent' }]);
  app.context.report = report;
  app.run('batchView.pallets[0].pallet.receiptInspectionJson = report; renderBatch()');
  const text = app.nodes['inspection-results'].textContent;
  assert.ok(text.includes('Hỏng · cách ly')); assert.ok(text.includes('Q-01')); assert.ok(text.includes('Thiếu')); assert.ok(text.includes('C-MISSING'));
});

test('lot detail shows actual quantities without treating a historic standard as multiple lots', async () => {
  const app = await setup(); await app.run("openBatch('" + batchId + "')");
  app.run('batchView.batch.batchCount = 2; batchView.batch.cartonsPerBatch = 10; renderBatch()');
  assert.match(app.nodes['batch-detail'].textContent, /20 thùng/);
  assert.doesNotMatch(app.nodes['batch-detail'].textContent, /Số lô|Thùng \/ lô/);
  assert.doesNotMatch(app.nodes['batch-detail'].textContent, /PID-/);
});

test('batch list and detail offer a single sheet with batch and carton labels', async () => {
  const app = await setup('', '/issuance'); await app.run('refresh()');
  openActions(app, app.nodes.batches);
  const listLink = findLink(app.context.document.body, 'In QR lô và thùng carton');
  assert.ok(listLink); assert.equal(listLink.href, '/api/batches/' + batchId + '/labels?cartons=true'); assert.equal(listLink.target, '_blank');
  assert.equal(findLink(app.nodes.batches, 'In QR lô'), undefined);
  assert.ok(find(app.context.document.body, 'Xem chi tiết'));
  await app.run(`openBatch('${batchId}')`);
  assert.equal(findLink(app.nodes['batch-detail'], 'In QR lô'), undefined);
  assert.equal(app.nodes['batch-carton-labels'].href, '/api/batches/' + batchId + '/labels?cartons=true');
});

test('issuance section provides 3 subtabs for carton dispatch, dispatch book, and batch list', async () => {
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

test('dispatch readiness and dispatch history default to newest and support oldest first', async () => {
  const app = await setup('', '/issuance');
  app.run(`readyCartons = [
    { batchId: 'one', batchCode: 'BID-OLD', sku: 'SKU001', productName: 'SKU 1', cartonCount: 5, productionDate: '2026-11-01' },
    { batchId: 'two', batchCode: 'BID-NEW', sku: 'SKU001', productName: 'SKU 1', cartonCount: 5, productionDate: '2026-11-02' }
  ]; renderReadyCartons();`);
  const table = app.nodes['ready-pallets-table'];
  assert.match(table.textContent, /BID-NEW.*BID-OLD/);
  app.nodes['ready-sort'].value = 'oldest';
  app.nodes['ready-sort'].onchange();
  assert.match(table.textContent, /BID-OLD.*BID-NEW/);

  app.run(`globalThis.sortRequests = []; api = async url => {
    sortRequests.push(url);
    return { items: [], page: 1, totalCount: 0 };
  };`);
  await app.run('loadDispatchNotes(2)');
  assert.doesNotMatch(app.run('sortRequests[0]'), /oldestFirst/);
  app.nodes['dispatch-notes-sort'].value = 'oldest';
  await app.nodes['dispatch-notes-sort'].onchange();
  const requested = new URL(app.run('sortRequests[1]'), 'http://factory.test').searchParams;
  assert.equal(requested.get('page'), '1');
  assert.equal(requested.get('oldestFirst'), 'true');
});

test('the dispatch confirmation issues the entered carton quantities by lot', async () => {
  const app = await setup('', '/issuance');
  app.context.readyCartonsData = [
    { batchId: 'b-1', batchCode: 'BID-A', sku: 'SKU001', productName: 'Sữa chua', cartonCount: 10 },
    { batchId: 'b-2', batchCode: 'BID-B', sku: 'SKU002', productName: 'Sữa chua nha đam', cartonCount: 12 }
  ];
  app.run("readyCartons = readyCartonsData; warehouses = [{ id: 'wh-1', code: 'WH01', name: 'Kho Thủ Đức', isActive: true }]; renderReadyCartons();");
  const nodes = node => [node, ...node.children.flatMap(nodes)];
  const inputs = nodes(app.nodes['ready-pallets-table']).filter(node => node.tagName === 'input');
  inputs[0].value = '3'; inputs[0].oninput();
  inputs[1].value = '4'; inputs[1].oninput();
  assert.match(app.nodes['ready-selected-summary'].textContent, /7 thùng carton/);
  app.nodes['ready-destination-warehouse'].value = 'wh-1';
  app.nodes['ready-vehicle-number'].value = 'vehicle-2';
  app.nodes['ready-driver-name'].value = 'driver-1';
  app.run("globalThis.sent = []; api = async (...args) => { sent.push(args); return { id: 'note-1', code: 'PXN-001', cartonCount: 7 }; }; refresh = async () => {}; openDispatchNote = async () => {};");
  let pending = app.nodes['btn-create-dispatch'].onclick();
  assert.equal(app.nodes['confirm-dialog'].open, true);
  assert.match(app.nodes['confirm-body'].textContent, /7 thùng carton/);
  app.nodes['confirm-cancel'].onclick(); await pending;
  assert.equal(app.run('sent.length'), 0);
  pending = app.nodes['btn-create-dispatch'].onclick();
  app.nodes['confirm-ok'].onclick(); await pending;
  assert.deepEqual(JSON.parse(app.run('JSON.stringify(sent[0])')), ['/api/dispatches', 'POST', {
    destinationWarehouseId: 'wh-1', cartonLines: [{ batchId: 'b-1', cartonCount: 3 }, { batchId: 'b-2', cartonCount: 4 }],
    vehicleId: 'vehicle-2', driverId: 'driver-1', note: '', requestId: 'request-key'
  }]);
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
  openActions(app, app.nodes['dispatch-notes-table']);
  assert.ok(find(app.context.document.body, 'Xem chi tiết'));
  const printLink = findLink(app.context.document.body, 'In Phiếu (A4)');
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
  const actions = node => [...(node.tagName === 'button' && node.textContent === 'Xem thùng' ? [node] : []), ...node.children.flatMap(actions)];
  const first = actions(dispatchDetail)[0].onclick();
  assert.equal(app.nodes['dispatch-pallet-dialog'].open, true);
  assert.match(app.nodes['dispatch-pallet-content'].textContent, /Đang tải/);
  app.nodes['close-dispatch-pallet'].onclick();
  assert.equal(app.nodes['dispatch-pallet-dialog'].open, false);
  assert.equal(app.nodes['dispatch-dialog'].open, true);

  await actions(dispatchDetail)[1].onclick();
  finishFirst({ batch, sku: 'SKU001', productName: 'Sữa', cartons: [{ code: 'CID-001' }] });
  await first;
  assert.deepEqual(requests.slice(-2), ['/api/pallets/PID-001/manifest', '/api/pallets/PID-002/manifest']);
  assert.match(app.nodes['dispatch-pallet-title'].textContent, /Thùng carton/);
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
  assert.match(pager.textContent, /Hiển thị 1–10 \/ 17/);
  assert.equal(find(pager, 'Trước').disabled, true);
  await find(pager, 'Sau').onclick();
  assert.match(app.nodes['dispatch-notes-table'].textContent, /PXN-002/);
  assert.equal(find(pager, 'Sau').disabled, true);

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

test('dispatch-note page also requires vehicle and driver before the confirm popup', async () => {
  const app = await setup('', '/issuance');
  app.run(`readyCartons = [{ palletId: 'p-1', palletCode: 'PID-1', batchId: 'b', batchCode: 'BID', sku: 'SKU001', productName: 'Sữa', productionLine: 'A', productionDate: '2026-11-21', expirationDate: '2026-12-05', cartonCount: 10, unitCount: 120 }];
    warehouses = [{ id: 'wh-1', code: 'WH01', name: 'Kho Thủ Đức', isActive: true }]; renderReadyCartons(); dispatchQuantities.set('b', 2);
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

test('production previews exactly one lot with any positive whole carton quantity', async () => {
  const app = await setup('', '/production');
  app.nodes.products.value = 'sku-1';
  app.nodes['units-per-carton'].value = '12';
  for (const [quantity, expected] of [
    ['600', '1 lô · 600 thùng · 7200 sản phẩm'],
    ['605', '1 lô · 605 thùng · 7260 sản phẩm'],
    ['25', '1 lô · 25 thùng · 300 sản phẩm'],
    ['5', '1 lô · 5 thùng · 60 sản phẩm'],
    ['', ''], ['-1', ''], ['1.5', ''],
  ]) {
    app.nodes['production-carton-count'].value = quantity;
    app.run('total()');
    assert.equal(app.nodes['production-total'].textContent, expected);
  }
  app.nodes['production-carton-count'].value = '600';
  app.nodes['units-per-carton'].value = '24';
  app.run('total()');
  assert.equal(app.nodes['production-total'].textContent, '1 lô · 600 thùng · 14400 sản phẩm');
  app.nodes['units-per-carton'].value = '';
  app.run('total()');
  assert.equal(app.nodes['production-total'].textContent, '');
});

test('production and Master Data no longer expose lot-size inputs', () => {
  const html = fs.readFileSync(path.join(__dirname, '../wwwroot/index.html'), 'utf8');
  for (const id of ['production-quantity-mode', 'production-batch-count', 'cartons-per-batch', 'spec-cartons']) {
    assert.ok(!html.includes(`id="${id}"`), id);
  }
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
    standardsReady = true;
    standards = {
      packagingSpecs: [
        { productId: 'sku-1', sku: 'SKU001', productName: 'Nước suối 500ml', unitsPerCarton: 24 },
        { productId: 'sku-3', sku: 'SKU003', productName: 'Nước cam', unitsPerCarton: 12 },
        { productId: 'sku-4', sku: 'SKU004', productName: 'Sữa', unitsPerCarton: 12 }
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
  assert.equal(app.nodes['units-per-carton'].value, 24);
  await new Promise(resolve => setImmediate(resolve));
  assert.equal(app.nodes['btn-simulate-production'].disabled, false);
  const html = fs.readFileSync(path.join(__dirname, '../wwwroot/index.html'), 'utf8');
  assert.match(html, /id="units-per-carton"[^>]*readonly/);
  assert.equal(app.nodes['packaging-spec-hint'].textContent, '');

  app.nodes['production-line'].value = 'B';
  app.run(`openSkuPicker('production');`);
  assert.match(app.nodes['sku-picker-table'].textContent, /SKU001/);
  assert.match(app.nodes['sku-picker-table'].textContent, /SKU003/);
  assert.doesNotMatch(app.nodes['sku-picker-table'].textContent, /SKU00[24]/);
  app.run(`setProductionSku('sku-2');`);
  assert.equal(app.nodes.products.value, '');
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

test('production form offers released plans for explicit early or delayed batch linkage', async () => {
  const app = await setup('', '/production');
  app.nodes.products.value = 'p';
  app.run(`api=async path => [{id:'plan',sku:'SKU',period:'day',startDate:'2026-12-11',publishedCartonCount:40,producedQuantity:10,publishedVersion:2}];`);
  await app.run('loadProductionPlanOptions()');
  assert.match(app.nodes['production-plan'].textContent, /30 thùng/);
  app.nodes['production-plan'].value = 'plan';
  await app.run('loadProductionPlanOptions()');
  assert.equal(app.nodes['production-plan'].value, 'plan');
});

test('dispatch dialog only enables printing for the current, verified note and retries failures', async () => {
  const app = await setup('', '/issuance');
  const print = app.nodes['dispatch-print-btn'];
  const detail = app.nodes['dispatch-detail-content'];
  const dispatch = (id, status) => ({ note: { id, code: 'PX-' + id, splitFromPalletCode: 'PID-001' }, status, pallets: [] });
  let resolveSlow;
  let current = dispatch('A', 'Received');
  app.context.getNote = async url => {
    if (url.endsWith('/replacements')) return { pallets: [] };
    if (url.endsWith('/slow')) return new Promise(resolve => { resolveSlow = resolve; });
    if (!current) throw new Error('Dịch vụ tạm ngưng');
    return current;
  };
  app.run('api = getNote');
  await app.run("openDispatchNote('A')");
  assert.equal(print.href, '/api/dispatches/A/print');
  assert.match(detail.textContent, /Đã nhận kho.*PID-001/);
  current = null;
  const failed = app.run("openDispatchNote('B')");
  assert.equal(print.hidden, true);
  assert.equal(print.href, undefined);
  await failed;
  assert.match(detail.textContent, /Dịch vụ tạm ngưng/);
  current = dispatch('A', 'Received');
  await find(detail, 'Thử lại').onclick();
  assert.match(detail.textContent, /không khớp/);
  assert.equal(print.href, undefined);
  const slow = app.run("openDispatchNote('slow')");
  current = dispatch('B', 'Dispatched');
  await app.run("openDispatchNote('B')");
  resolveSlow(dispatch('slow', 'Received'));
  await slow;
  assert.equal(app.nodes['dispatch-title'].textContent, 'PX-B');
  assert.equal(print.hidden, false);
  assert.equal(print.href, '/api/dispatches/B/print');
  assert.match(detail.textContent, /Đang vận chuyển/);
});

test('trace clears previous results immediately, including after a 404 or a late response', async () => {
  const app = await setup('', '/traceability');
  const form = app.nodes['trace-form'], result = app.nodes['trace-result'];
  let resolveSlow;
  app.context.FormData = class { constructor(target) { this.get = () => target; } };
  app.context.trace = async url => {
    if (url.endsWith('slow')) return new Promise(resolve => { resolveSlow = resolve; });
    if (url.endsWith('missing')) throw Object.assign(new Error('404'), { status: 404 });
    return { batch, sku: 'SKU001', cartonCodes: [carton], units: [] };
  };
  app.run('api = trace');
  const search = target => form.onsubmit({ target, preventDefault() {} });
  await search('valid');
  assert.ok(find(result, 'Mở chi tiết lô và mapping'));
  const slow = search('slow');
  assert.doesNotMatch(result.textContent, /SKU001|chi tiết lô/);
  await search('missing');
  resolveSlow({ batch, sku: 'old', cartonCodes: [], units: [] });
  await slow;
  assert.equal(result.textContent, 'Không tìm thấy mã missing.');
  form.oninput();
  assert.equal(result.textContent, '');
});

test('trace accepts carton and batch codes and does not submit pallet or unit codes', async () => {
  const app = await setup('', '/traceability');
  const { nodes, context } = app;
  const lookups = [];
  context.FormData = class { constructor(target) { this.get = () => target; } };
  context.trace = async url => { lookups.push(url); return { batch, sku: 'SKU001', cartonCodes: [] }; };
  app.run('api = trace');
  for (const target of ['PID-01', 'uid-01', 'BID-01', 'CID-01'])
    await nodes['trace-form'].onsubmit({ target, preventDefault() {} });
  assert.deepEqual(lookups, ['/api/trace?code=BID-01', '/api/trace?code=CID-01']);
});

test('factory reports invalidate totals, in-flight requests and Excel when filters change', async () => {
  const app = await setup('', '/reports');
  await app.run('initializeFactoryReports()');
  const fields = app.nodes;
  let finish;
  app.context.pendingReport = () => new Promise(resolve => { finish = resolve; });
  fields['report-warehouse'].value = 'warehouse';
  fields['report-filters'].onchange();
  assert.equal(fields['report-export'].disabled, true);
  assert.equal(app.run('reportExport'), null);
  assert.equal(fields['report-totals'].textContent, '');
  assert.equal(fields['report-detail'].hidden, true);
  app.run('api = pendingReport');
  const pending = app.run('loadFactoryReport()');
  fields['report-from'].value = '2026-11-01';
  fields['report-filters'].oninput();
  finish({ warehouses: [], rows: [{ warehouseId: 'warehouse', dispatchDate: '2026-12-01' }] });
  await pending;
  assert.equal(fields['report-export'].disabled, true);
  assert.match(fields['report-status'].textContent, /Bộ lọc đã thay đổi/);
});

test('failed standards never enable saving, retry loads real rules and clearing a line requires consent', async () => {
  const app = await setup('', '/master-data');
  const n = app.nodes;
  const save = n['btn-save-line-skus'];
  app.run("api = async () => { throw new Error('503'); }");
  await app.run('loadProductStandards()');
  assert.equal(save.disabled, true);
  assert.equal(n['save-packaging'].disabled, true);
  assert.equal(n['line-rules-summary'].textContent, '');
  app.run("openLineSkuDialog('A')");
  assert.equal(n['line-sku-dialog'].open, false);
  const writes = [];
  app.context.mock = async (url, method, body) => {
    if (method === 'POST') { writes.push(body); return; }
    if (url === '/api/catalog/products') return [
      { id: '1', sku: 'SKU001', name: 'Sữa đậu', status: 'Published' },
      { id: '2', sku: 'SKU002', name: 'Trà xanh', status: 'Published' },
    ];
    return { packagingSpecs: [], lineRules: [{ productId: '1', productionLine: 'A', sku: 'SKU001' }] };
  };
  app.run('api = mock');
  await find(n['standards-status'], 'Thử lại').onclick();
  openActions(app, n['line-rules-summary']);
  await find(app.context.document.body, 'Cấu hình SKU').onclick();
  assert.equal(save.disabled, false);
  n['rule-sku-search'].value = 'sua dau';
  n['rule-sku-search'].oninput();
  assert.match(n['rule-skus-table'].textContent, /SKU001/);
  assert.doesNotMatch(n['rule-skus-table'].textContent, /SKU002/);
  const walk = node => [node, ...node.children.flatMap(walk)];
  assert.match(walk(n['rule-skus-table']).find(node => node.type === 'checkbox').attributes['aria-label'], /SKU001/);
  n['btn-rule-deselect-all'].onclick();
  n['btn-rule-select-all'].onclick();
  assert.equal(app.run('ruleDraftIds.size'), 1);
  n['btn-rule-deselect-all'].onclick();
  let pending = save.onclick();
  assert.match(n['confirm-body'].textContent, /Line A.*tất cả SKU/);
  n['confirm-cancel'].onclick();
  await pending;
  assert.equal(writes.length, 0);
  assert.equal(n['line-sku-dialog'].open, true);
  pending = save.onclick();
  n['confirm-ok'].onclick();
  await pending;
  assert.deepEqual(JSON.parse(JSON.stringify(writes)), [{ productionLine: 'A', productIds: [] }]);
});

test('packaging delete identifies the SKU and quantity and only submits on explicit confirmation', async () => {
  const app = await setup('', '/master-data');
  const n = app.nodes;
  const writes = [];
  app.context.mock = async (url, method) => {
    if (method === 'DELETE') { writes.push(url); return; }
    if (url === '/api/catalog/products') return [];
    return { packagingSpecs: writes.length ? [] : [{ productId: '1', sku: 'SKU001', productName: 'Sữa', unitsPerCarton: 24 }], lineRules: [] };
  };
  app.run('api = mock');
  await app.run('loadProductStandards()');
  openActions(app, n['packaging-specs-table']);
  const del = find(app.context.document.body, 'Xóa');
  let pending = del.onclick();
  assert.equal(n['confirm-cancel'].focused, true);
  assert.match(n['confirm-body'].textContent, /SKU001.*24 sản phẩm/);
  assert.equal(n['confirm-ok'].textContent, 'Xóa quy chuẩn');
  n['confirm-cancel'].onclick();
  await pending;
  assert.equal(writes.length, 0);
  pending = del.onclick();
  n['confirm-ok'].onclick();
  await pending;
  assert.deepEqual(writes, ['/api/standards/packaging/1']);
  assert.match(n.notice.textContent, /Đã xóa.*SKU001/);
});

test('production displays batch history without the summary dashboard', async () => {
  const app = await setup('', '/production');
  app.context.fixture = { batch, sku: 'SKU001', cartonCount: 150 };
  app.run("api = async url => url.startsWith('/api/batches/paged?') ? {items:[fixture],page:1,pageSize:10,totalCount:1,lines:['A']} : []");
  await app.run('refresh()');
  assert.equal(app.nodes.stats, undefined);
  assert.match(app.nodes['production-history'].textContent, /150 thùng/);
});

async function productionEntry(producedQuantity = 100) {
  const app = await setup('', '/production-schedules');
  const { nodes, run } = app;
  const schedule = schedulePlan();
  schedule.to = schedule.from;
  Object.assign(schedule.products[0], { productionScheduleId: 'plan-1', publishedVersion: 3, cartonCount: 120, producedQuantity });
  app.context.schedule = schedule;
  nodes['production-factory'].value = 'F01';
  run(`
    $('production-line').append(new Option('A', 'A'), new Option('B', 'B'));
    $('production-line').value = 'A';
    FormData = class {
      *[Symbol.iterator]() {
        for (const [key, id] of Object.entries({ factoryCode:'production-factory', productionLine:'production-line',
          productId:'products', productionDate:'production-date', expirationDate:'production-expiry', cartonCount:'production-carton-count' }))
          yield [key, $(id).value];
      }
    };
    globalThis.posts = [];
    const originalApi = api;
    api = async (path, method, data, key) => {
      if (path === '/api/catalog/products') return [{ id:'p1', sku:'SKU001', status:'Published', name:'Sữa', shelfLifeHours:2160 }];
      if (path === '/api/standards') return { packagingSpecs:[{ productId:'p1', unitsPerCarton:12 }], lineRules:[{ productionLine:'A', productId:'other' }] };
      if (path.startsWith('/api/production-schedules?')) return schedule;
      if (method === 'POST') {
        posts.push({ path, data, key });
        if (globalThis.failed) throw Object.assign(new Error('Lịch đã thay đổi.'), { status:failed });
        return { id:'${batchId}' };
      }
      return originalApi(path);
    };
  `);
  await run("openScheduleProduction(schedule.products[0], schedule.from, $('schedule-day'))");
  assert.equal(nodes['schedule-production-dialog'].open, true);
  assert.equal(nodes['production-line'].value, 'B');
  app.count = value => { nodes['production-carton-count'].value = String(value); nodes['production-form'].oninput(); };
  app.submit = () => nodes['production-form'].onsubmit({ target:nodes['production-form'], preventDefault() {} });
  return app;
}

test('daily entry splits 25 actual cartons into 20 scheduled and 5 replacement cartons behind a single request', async () => {
  const { nodes, count, run, submit } = await productionEntry();
  assert.equal(nodes['production-carton-count'].value, 20);
  assert.equal(nodes['production-carton-count'].max, 4166);
  count(25);
  assert.match(nodes['production-total'].textContent, /1 lô · 25 thùng · 300 sản phẩm/);
  assert.match(nodes['production-split'].textContent, /20 thùng theo lịch · 5 thùng bổ sung.*còn 0/);
  await submit();
  assert.equal(run('posts.length'), 0);
  nodes['supplement-reason'].value = 'replacement';
  nodes['supplement-reference'].value = '  BB-12  ';
  await submit();
  assert.equal(run('posts.length'), 1);
  const { path, data, key } = run('posts[0]');
  assert.equal(path, '/api/batches/simulate');
  assert.ok(key);
  assert.equal(data.productionScheduleId, 'plan-1');
  assert.equal(data.expectedPublishedVersion, 3);
  assert.equal(data.productionLine, 'B');
  assert.equal(data.cartonCount, 25);
  assert.equal(data.supplementalCartonCount, 5);
  assert.equal(data.supplementReason, 'replacement');
  assert.equal(data.supplementReference, 'BB-12');
  assert.equal(nodes['schedule-production-dialog'].open, false);
  assert.equal(nodes['batch-dialog'].open, true);
});

test('supplemental-only entry preserves remaining production and an already completed release stays actionable', async () => {
  for (const produced of [100, 120]) {
    const { nodes, count, submit, run } = await productionEntry(produced);
    assert.equal(nodes['production-fill'].hidden, produced === 120);
    if (produced === 100) nodes['supplement-only'].checked = true;
    count(8);
    assert.ok(nodes['production-split'].textContent.includes('0 thùng theo lịch · 8 thùng bổ sung · Sau lô này còn ' + (120 - produced)));
    nodes['supplement-reason'].value = 'reserve';
    await submit();
    assert.equal(run('posts[0].data.supplementalCartonCount'), 8);
  }
});

test('a correction drops stale supplement metadata and conflicts require a fresh schedule', async () => {
  const { nodes, count, submit, run } = await productionEntry();
  for (const bad of [-1, 0, 1.5, 4167]) { count(bad); await submit(); }
  assert.equal(run('posts.length'), 0);
  count(25);
  nodes['supplement-reason'].value = 'replacement';
  nodes['supplement-reference'].value = 'BB-12';
  count(18);
  run('globalThis.failed = 409');
  await submit();
  const body = run('posts[0].data');
  assert.equal(body.supplementalCartonCount, 0);
  assert.equal(body.supplementReason, undefined);
  assert.equal(body.supplementReference, undefined);
  assert.match(nodes['production-error'].textContent, /Lịch đã thay đổi/);
  count(20);
  await submit();
  assert.equal(run('posts.length'), 1);
  assert.equal(nodes['btn-simulate-production'].disabled, true);
});

test('production history and carton mapping distinguish a mixed lot from a second lot', async () => {
  const app = await setup('', '/production');
  const { nodes, run, context } = app;
  context.detailFixture = { batch: { ...batch, supplementalCartonCount:5, supplementReason:'replacement', supplementReference:'BB-14' },
    sku:'SKU001', productName:'Sữa', cartonCount:25, unitCount:300, pallets:[] };
  run(`api = async url => url.startsWith('/api/batches/paged?') ? {items:[detailFixture],totalCount:1,page:1,pageSize:10,lines:['A']} : url.includes('/mapping?')
    ? { page:1, pageSize:50, totalCount:1, items:[{ cartonCode:'CID-25', unitsInCarton:12, isSupplemental:true }] }
    : url.startsWith('/api/batches/') ? detailFixture : [];`);
  await run('refresh()');
  assert.match(nodes['production-history'].textContent, /25 thùng.*5 · Bù hàng/);
  openActions(app, nodes['production-history']);
  await find(context.document.body, 'Xem chi tiết').onclick();
  assert.match(nodes['batch-detail'].textContent, /20 thùng theo lịch · 5 thùng bổ sung.*BB-14/);
  assert.match(nodes['mapping-results'].textContent, /CID-25.*Bổ sung/);
  assert.equal(run('readyQuantity({ cartonCount: 11, supplementalCartonCount: 2 })'), '11 (gồm 2 bổ sung)');
});

test('login password visibility toggles without clearing the password and resets with the form', async () => {
  const { nodes } = await setup();
  const password = nodes['login-password'];
  const toggle = nodes['toggle-login-password'];
  password.value = 'sample password';
  assert.equal(password.type, 'password');
  toggle.onclick();
  assert.equal(password.type, 'text');
  assert.equal(password.value, 'sample password');
  assert.equal(toggle.attributes['aria-label'], 'Ẩn mật khẩu');
  toggle.onclick();
  assert.equal(password.type, 'password');
  toggle.onclick();
  nodes['login-form'].onreset();
  assert.equal(password.type, 'password');
  assert.equal(toggle.attributes['aria-label'], 'Hiện mật khẩu');
});

test('home opens the production schedule online and keeps manual production reachable offline', async () => {
  const { nodes, run } = await setup();
  assert.equal(nodes['production-schedules'].hidden, false);
  run("signedIn({name:'Admin',offline:true})");
  assert.equal(nodes.production.hidden, false);
  assert.equal(nodes['production-schedules'].hidden, true);
  nodes['start-manual-production'].onclick();
  assert.equal(nodes['schedule-production-dialog'].open, true);
  assert.equal(nodes['production-picker'].hidden, false);
});

test('quick fill only caps a large release at the physical code limit of one lot', async () => {
  const { nodes, run } = await productionEntry();
  run('scheduleEntry.publishedCartonCount = 6000; total()');
  assert.match(nodes['production-fill'].textContent, /4166/);
  nodes['production-fill'].onclick();
  assert.equal(nodes['production-carton-count'].value, 4166);
  assert.match(nodes['production-split'].textContent, /còn 1734 thùng/);
});

test('batch filters and page size are sent to the server, and export fetches all matching pages', async () => {
  const app = await setup('', '/production');
  app.run(`let batchRequests = [];
    api = async url => {
      batchRequests.push(url);
      const params = new URL(url, 'http://factory.test').searchParams;
      const page = Number(params.get('page')), size = Number(params.get('pageSize'));
      return {page,pageSize:size,totalCount:125,lines:['A','B'],items:Array.from({length:Math.min(size,125-(page-1)*size)}, (_,i) => ({
        batch:{...${JSON.stringify(batch)},code:'BID-' + ((page-1)*size+i+1)},sku:'SKU001',productName:'Sữa',cartonCount:10,unitCount:120
      }))};
    };`);
  await app.run('refresh(false)');
  const container = app.nodes['production-history'];
  await find(container, 'Sau').onclick();
  assert.equal(app.run("batchListPaging.production.page"), 2);
  app.nodes['production-search'].value = 'SKU001';
  await app.nodes['production-search'].oninput();
  assert.equal(app.run("batchListPaging.production.page"), 1);
  app.nodes['production-sort'].value = 'oldest'; await app.nodes['production-sort'].onchange();
  app.nodes['production-line-filter'].value = 'B'; await app.nodes['production-line-filter'].onchange();
  let params = new URL(app.run('batchRequests.at(-1)'), 'http://factory.test').searchParams;
  assert.equal(params.get('search'),'SKU001'); assert.equal(params.get('line'),'B');
  assert.equal(params.get('oldestFirst'),'true');
  const size = container.children[1].children.find(node => node.tagName === 'select');
  size.value = '20'; await size.onchange();
  params = new URL(app.run('batchRequests.at(-1)'), 'http://factory.test').searchParams;
  assert.equal(params.get('pageSize'), '20'); assert.equal(params.get('page'),'1');
  assert.equal(container.children[0].children[0].children[1].children.length,20);
  app.run('downloadReportWorkbook = (name, sheets) => { exportedRows = sheets[0][1].length - 1; }');
  await app.nodes['export-production'].onclick();
  assert.equal(app.run('exportedRows'),125);
  params = new URL(app.run('batchRequests.at(-1)'), 'http://factory.test').searchParams;
  assert.equal(params.get('page'),'2'); assert.equal(params.get('pageSize'),'100');
  assert.equal(params.get('search'),'SKU001'); assert.equal(params.get('line'),'B');
});

test('transport filters retain independent vehicle and driver searches and active state', async () => {
  const app = await setup('', '/master-data/transport'); await app.run('factoryTransport.load()');
  const search = app.nodes['transport-search'], status = app.nodes['transport-status-filter'];
  search.value = 'xe lanh'; search.oninput();
  assert.match(app.nodes['factory-transport-tables'].textContent, /59C-888/);
  assert.doesNotMatch(app.nodes['factory-transport-tables'].textContent, /59C-123/);
  app.nodes['transport-tab-drivers'].onclick();
  search.value = 'TAI XE BA'; search.oninput();
  assert.match(app.nodes['factory-transport-tables'].textContent, /TX01/);
  status.value = 'false'; status.onchange();
  assert.doesNotMatch(app.nodes['factory-transport-tables'].textContent, /TX01/);
  app.nodes['clear-transport-filters'].onclick();
  assert.match(app.nodes['factory-transport-tables'].textContent, /OLD/);
  app.nodes['transport-tab-vehicles'].onclick();
  assert.equal(search.value, 'xe lanh');
  assert.match(app.nodes['factory-transport-tables'].textContent, /59C-888/);
});

test('standards filters search codes and names, sort numerically and clear independently', async () => {
  const app = await setup('', '/master-data');
  app.run(`standards = {lines: [{code:'L10',name:'Line mười'},{code:'L2',name:'Line hai'}], lineRules: [],
    packagingSpecs: [{sku:'SKU002',productId:'p2',productName:'Sữa tươi',unitsPerCarton:12},
      {sku:'SKU010',productId:'p10',productName:'Bánh',unitsPerCarton:24}]}; renderStandardsDialog();`);
  app.nodes['lines-search'].value = 'MUOI'; app.nodes['lines-search'].oninput();
  assert.match(app.nodes['line-rules-summary'].textContent, /L10/);
  assert.doesNotMatch(app.nodes['line-rules-summary'].textContent, /L2/);
  app.nodes['standards-tab-packaging'].onclick();
  assert.equal(app.nodes['lines-filters'].hidden, true);
  assert.equal(app.nodes['packaging-filters'].hidden, false);
  app.nodes['packaging-search'].value = 'sua'; app.nodes['packaging-search'].oninput();
  assert.match(app.nodes['packaging-specs-table'].textContent, /SKU002/);
  assert.doesNotMatch(app.nodes['packaging-specs-table'].textContent, /SKU010/);
  app.nodes['clear-packaging-filters'].onclick();
  assert.match(app.nodes['packaging-specs-table'].textContent, /SKU010/);
  assert.equal(app.nodes['lines-search'].value, 'MUOI');
});

test('inspection search filters CID without hiding quarantined disposition or altering carton search', async () => {
  const app = await setup(); await app.run(`openBatch('${batchId}')`);
  app.context.inspection = JSON.stringify([
    {CartonCode:'CID-DAMAGED',Disposition:'Damaged',Reason:'Móp',QuarantineLocation:'Q1'},
    {CartonCode:'CID-MISSING',Disposition:'Missing',Reason:'Thiếu'}]);
  app.run('batchView.pallets[0].pallet.receiptInspectionJson = inspection; renderBatch()');
  app.nodes['batch-tab-inspection'].onclick();
  app.nodes['inspection-search'].value = 'cid-damaged';
  app.nodes['inspection-filter'].onsubmit({preventDefault() {}});
  assert.match(app.nodes['inspection-results'].textContent, /CID-DAMAGED.*Hỏng · cách ly/);
  assert.doesNotMatch(app.nodes['inspection-results'].textContent, /CID-MISSING/);
  assert.equal(app.nodes['mapping-search'].value, '');
  app.nodes['inspection-reset'].onclick();
  assert.match(app.nodes['inspection-results'].textContent, /CID-MISSING/);
});
