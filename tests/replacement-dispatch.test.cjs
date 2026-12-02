const { readFileSync } = require('node:fs');
const { join } = require('node:path');
const { test } = require('node:test');
const assert = require('node:assert/strict');

test('factory dispatch detail offers a linked replacement from the original shortage', () => {
  const app = readFileSync(join(__dirname, '../wwwroot/app.js'), 'utf8');
  assert.ok(app.includes('Tạo phiếu xuất bù'));
  assert.ok(app.includes('originalDispatchId: note.id'));
  assert.ok(app.includes('originalPalletId: row.originalPalletId'));
});
