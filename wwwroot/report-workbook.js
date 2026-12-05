function downloadReportWorkbook(filename, sheets) {
  const workbook = createReportWorkbook(sheets);
  const url = URL.createObjectURL(workbook);
  const link = document.createElement('a');
  link.href = url;
  link.download = filename;
  try {
    link.click();
  } finally {
    setTimeout(() => URL.revokeObjectURL(url), 1000);
  }
}

function createReportWorkbook(sheets) {
  const spreadsheet = 'http://schemas.openxmlformats.org/spreadsheetml/2006/main';
  const relationships = 'http://schemas.openxmlformats.org/officeDocument/2006/relationships';
  const packageNamespace = 'http://schemas.openxmlformats.org/package/2006';
  const partType = 'application/vnd.openxmlformats-officedocument.spreadsheetml';
  const rel = (id, type, target) => '<Relationship Id="rId' + id + '" Type="' + relationships + '/' + type + '" Target="' + target + '"/>';
  const rels = content => '<Relationships xmlns="' + packageNamespace + '/relationships">' + content + '</Relationships>';
  const parts = [
    ['[Content_Types].xml', '<Types xmlns="' + packageNamespace + '/content-types">'
      + '<Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>'
      + '<Override PartName="/xl/workbook.xml" ContentType="' + partType + '.sheet.main+xml"/>'
      + sheets.map((_, i) => '<Override PartName="/xl/worksheets/sheet' + (i + 1) + '.xml" ContentType="' + partType + '.worksheet+xml"/>').join('')
      + '</Types>'],
    ['_rels/.rels', rels(rel(1, 'officeDocument', 'xl/workbook.xml'))],
    ['xl/workbook.xml', '<workbook xmlns="' + spreadsheet + '" xmlns:r="' + relationships + '"><sheets>'
      + sheets.map(([name], i) => '<sheet name="' + reportXmlText(name) + '" sheetId="' + (i + 1) + '" r:id="rId' + (i + 1) + '"/>').join('')
      + '</sheets></workbook>'],
    ['xl/_rels/workbook.xml.rels', rels(sheets.map((_, i) => rel(i + 1, 'worksheet', 'worksheets/sheet' + (i + 1) + '.xml')).join(''))],
  ];
  for (const [index, [, rows]] of sheets.entries()) {
    if (rows.length > 1_048_576) throw new Error('Báo cáo vượt giới hạn số dòng của Excel. Hãy chọn khoảng ngày ngắn hơn.');
    const widths = [];
    const sheetData = rows.map(row => '<row>' + row.map((value, column) => {
      widths[column] = Math.max(widths[column] || 14, Math.min(72, String(value).length + 3));
      return typeof value === 'number'
        ? '<c><v>' + value + '</v></c>'
        : '<c t="inlineStr"><is><t xml:space="preserve">' + reportXmlText(value) + '</t></is></c>';
    }).join('') + '</row>').join('');
    const columns = widths.map((width, i) => '<col min="' + (i + 1) + '" max="' + (i + 1) + '" width="' + width + '" customWidth="1"/>').join('');
    parts.push(['xl/worksheets/sheet' + (index + 1) + '.xml', '<worksheet xmlns="' + spreadsheet + '"><cols>'
      + columns + '</cols><sheetData>' + sheetData + '</sheetData></worksheet>']);
  }
  return new Blob(zipReportParts(parts), { type: partType + '.sheet' });
}

function reportXmlText(value) {
  const escapes = { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' };
  return String(value ?? '').replace(/[\u0000-\u0008\u000b\u000c\u000e-\u001f\ufffe\uffff]/g, '')
    .replace(/_x[0-9a-f]{4}_/gi, code => '_x005F_' + code.slice(1))
    .replace(/[&<>"]/g, character => escapes[character]);
}

// XLSX packages use ZIP. These entries are stored without compression.
function zipReportParts(parts) {
  const encoder = new TextEncoder();
  const files = [];
  const directory = [];
  let offset = 0;
  let directorySize = 0;
  const crcTable = Uint32Array.from({ length: 256 }, (_, byte) => {
    for (let bit = 0; bit < 8; bit++) byte = (byte >>> 1) ^ (byte & 1 ? 0xedb88320 : 0);
    return byte;
  });
  function entryHeader(size, signature, versionOffset) {
    const header = new DataView(new ArrayBuffer(size));
    header.setUint32(0, signature, true);
    header.setUint16(versionOffset, 20, true);
    header.setUint16(versionOffset + 8, 33, true); // ZIP date 1980-01-01.
    return header;
  }

  for (const [path, xml] of parts) {
    const name = encoder.encode(path);
    const data = encoder.encode('<?xml version="1.0" encoding="UTF-8"?>' + xml);
    let crc = 0xffffffff;
    for (const byte of data) crc = (crc >>> 8) ^ crcTable[(crc ^ byte) & 0xff];
    const local = entryHeader(30, 0x04034b50, 4);
    const central = entryHeader(46, 0x02014b50, 6);
    central.setUint16(4, 20, true);
    for (const [header, position] of [[local, 14], [central, 16]]) {
      header.setUint32(position, crc ^ 0xffffffff, true);
      header.setUint32(position + 4, data.length, true);
      header.setUint32(position + 8, data.length, true);
      header.setUint16(position + 12, name.length, true);
    }
    central.setUint32(42, offset, true);
    files.push(local.buffer, name, data);
    directory.push(central.buffer, name);
    offset += local.byteLength + name.length + data.length;
    directorySize += central.byteLength + name.length;
  }

  const end = new DataView(new ArrayBuffer(22));
  end.setUint32(0, 0x06054b50, true);
  end.setUint16(8, parts.length, true);
  end.setUint16(10, parts.length, true);
  end.setUint32(12, directorySize, true);
  end.setUint32(16, offset, true);
  return [...files, ...directory, end.buffer];
}
