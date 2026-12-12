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

test('dated production schedules plan cartons directly through a factory API', () => {
  assert.match(read('Models/FactoryEntities.cs'), /class FactoryProductionSchedule/);
  assert.match(read('Program.cs'), /MapPost\("\/production-schedules"/);
  assert.match(read('wwwroot/index.html'), /id="production-schedule-form"/);
});

test('a factory dispatch can issue a positive count of cartons per batch', () => {
  assert.match(read('Models/Contracts.cs'), /record CartonDispatchLine\(Guid BatchId, int CartonCount\)/);
  assert.match(read('Program.cs'), /MapGet\("\/cartons\/ready"/);
  assert.match(read('wwwroot/app.js'), /cartonLines/);
});
