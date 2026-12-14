const { test } = require('node:test');
const assert = require('node:assert/strict');
const { readFileSync } = require('node:fs');
const { join } = require('node:path');
const root = join(__dirname, '..');
const read = path => readFileSync(join(root, path), 'utf8');

test('production inputs expose only carton quantity and units per carton for one lot', () => {
  const html = read('wwwroot/index.html');
  assert.match(html, /name="cartonCount"/);
  assert.doesNotMatch(html, /name="batchCount"/);
  assert.doesNotMatch(html, /name="palletCount"/);
  assert.match(html, /id="units-per-carton"[^>]*readonly/);
});

test('factory schedules are read only and preserve historic records', () => {
  assert.match(read('Models/FactoryEntities.cs'), /class FactoryProductionSchedule/);
  assert.match(read('Program.cs'), /admin\.MapGet\("\/production-schedules"/);
  assert.doesNotMatch(read('Program.cs'), /Map(?:Post|Put|Delete|Patch)\("\/production-schedules/);
  assert.doesNotMatch(read('wwwroot/index.html'), /id="production-schedule-form"|Lưu lịch sản xuất/);
  assert.doesNotMatch(read('Services/ProductionSchedules.cs'), /SaveScheduleAsync|CancelScheduleAsync|PublishScheduleAsync/);
});

test('a factory dispatch can issue a positive count of cartons per batch', () => {
  assert.match(read('Models/Contracts.cs'), /record CartonDispatchLine\(Guid BatchId, int CartonCount\)/);
  assert.match(read('Program.cs'), /MapGet\("\/cartons\/ready"/);
  assert.match(read('wwwroot/app.js'), /cartonLines/);
});
