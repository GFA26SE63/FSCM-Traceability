const factoryTransport = (() => {
  let catalog = { vehicles: [], drivers: [] }, error = '', loaded = false;
  const active = key => catalog[key].filter(item => item.isActive);
  function fill(select, key, label) {
    const value = select.value;
    select.replaceChildren(new Option(
      !loaded ? 'Đang tải danh mục…' : error ? 'Chưa tải được danh mục' : active(key).length ? 'Chọn ' + label : 'Chưa có ' + label + ' đang hoạt động', ''
    ), ...active(key).map(item => new Option(
      key === 'vehicles' ? item.plateNumber + ' · ' + item.vehicleType : item.code + ' · ' + item.fullName + ' · ' + item.phone, item.id)));
    select.required = true;
    select.disabled = !loaded || !!error || active(key).length === 0;
    select.value = active(key).some(item => item.id === value) ? value : '';
  }
  function hint() {
    const text = el('p', null, 'muted transport-hint');
    text.append(document.createTextNode(error || 'Xe và tài xế được quản lý tại '), link('Master Data', '/master-data#factory-transport', '_self'));
    if (error) text.append(button('Thử tải lại', load, 'btn-sm'));
    return text;
  }
  function fields() {
    const vehicle = el('select'), driver = el('select');
    vehicle.setAttribute('data-transport-options', 'vehicles');
    driver.setAttribute('data-transport-options', 'drivers');
    fill(vehicle, 'vehicles', 'xe'); fill(driver, 'drivers', 'tài xế');
    const vehicleLabel = el('label', 'Biển số xe (*)'), driverLabel = el('label', 'Tài xế (*)');
    vehicleLabel.append(vehicle); driverLabel.append(driver);
    const help = el('div', null, 'transport-hint');
    help.setAttribute('data-transport-hint', '');
    help.append(hint());
    return { vehicle, driver, nodes: [vehicleLabel, driverLabel, help] };
  }
  function read(vehicle, driver) {
    const v = active('vehicles').find(item => item.id === vehicle.value);
    const d = active('drivers').find(item => item.id === driver.value);
    if (!v || !d || error) throw new Error('Chọn xe và tài xế đang hoạt động trong Master Data trước khi phát hành.');
    return { vehicleId: v.id, driverId: d.id, description: v.plateNumber + ' · ' + d.fullName };
  }
  function ready() {
    if ($('ready-vehicle-number')) fill($('ready-vehicle-number'), 'vehicles', 'xe');
    if ($('ready-driver-name')) fill($('ready-driver-name'), 'drivers', 'tài xế');
    if ($('ready-transport-hint')) $('ready-transport-hint').replaceChildren(hint());
  }
  function render() {
    ready();
    for (const select of document.querySelectorAll?.('[data-transport-options]') ?? [])
      fill(select, select.getAttribute('data-transport-options'), select.getAttribute('data-transport-options') === 'vehicles' ? 'xe' : 'tài xế');
    for (const help of document.querySelectorAll?.('[data-transport-hint]') ?? []) help.replaceChildren(hint());
    const container = $('factory-transport-tables');
    if (!container) return;
    if (error) { container.replaceChildren(el('p', error, 'error'), button('Thử tải lại', load)); return; }
    const actions = (kind, item) => {
      const row = el('div', null, 'row-actions');
      row.append(button('Sửa', () => edit(kind, item), 'btn-sm'));
      return row;
    };
    container.replaceChildren(
      el('h4', 'Xe vận chuyển'),
      table(['Biển số', 'Loại xe', 'Sức chứa (thùng)', 'Trạng thái', 'Thao tác'],
        catalog.vehicles.map(item => [item.plateNumber, item.vehicleType, item.capacity.toLocaleString('vi-VN'), item.isActive ? 'Hoạt động' : 'Ngừng sử dụng', actions('vehicles', item)])),
      el('h4', 'Tài xế'),
      table(['Mã', 'Họ tên', 'Điện thoại', 'Giấy phép lái xe', 'Trạng thái', 'Thao tác'],
        catalog.drivers.map(item => [item.code, item.fullName, item.phone, item.licenseNumber, item.isActive ? 'Hoạt động' : 'Ngừng sử dụng', actions('drivers', item)])));
  }
  async function load() {
    error = '';
    try {
      const data = await api('/api/transport');
      if (!Array.isArray(data.vehicles) || !Array.isArray(data.drivers)) throw new Error('Danh mục không hợp lệ.');
      catalog = data;
    } catch {
      catalog = { vehicles: [], drivers: [] };
      error = 'Chưa tải được danh mục xe và tài xế. Vui lòng thử lại. ';
    }
    loaded = true; render();
  }
  function edit(kind, item = null) {
    const dialog = $('transport-dialog'), form = $('transport-form'), content = $('transport-fields');
    const vehicle = kind === 'vehicles';
    $('transport-title').textContent = (item ? 'Sửa ' : 'Thêm ') + (vehicle ? 'xe vận chuyển' : 'tài xế');
    const definitions = vehicle
      ? [['plateNumber', 'Biển số xe', 30], ['vehicleType', 'Loại xe', 50], ['capacity', 'Sức chứa (thùng)', null]]
      : [['code', 'Mã tài xế', 20], ['fullName', 'Họ tên', 100], ['phone', 'Số điện thoại', 30], ['licenseNumber', 'Số giấy phép lái xe', 80]];
    const controls = {};
    content.replaceChildren();
    for (const [key, title, max] of definitions) {
      const label = el('label', title), input = el('input');
      input.required = true; input.name = key; input.value = item?.[key] ?? '';
      if (max) input.maxLength = max;
      if (key === 'capacity') { input.type = 'number'; input.min = '1'; input.max = '2147483647'; input.step = '1'; }
      if (key === 'phone') input.type = 'tel';
      if (item && (key === 'plateNumber' || key === 'code')) input.readOnly = true;
      label.append(input); content.append(label); controls[key] = input;
    }
    const state = el('select'), stateLabel = el('label', 'Trạng thái');
    state.append(new Option('Hoạt động', 'true'), new Option('Ngừng sử dụng', 'false'));
    state.value = String(item?.isActive ?? true);
    stateLabel.append(state); content.append(stateLabel);
    $('transport-form-notice').textContent = '';
    let saving = false;
    form.onsubmit = async event => {
      event.preventDefault();
      if (saving) return;
      saving = true; $('transport-save').disabled = true;
      try {
        const request = Object.fromEntries(Object.entries(controls).map(([key, input]) => [key, key === 'capacity' ? Number(input.value) : input.value.trim()]));
        request.isActive = state.value === 'true';
        await api('/api/transport/' + kind + (item ? '/' + item.id : ''), 'POST', request);
        dialog.close();
        await load();
        notice('Đã lưu danh mục ' + (vehicle ? 'xe.' : 'tài xế.'));
      } catch (failure) { $('transport-form-notice').textContent = failure.message; }
      finally { saving = false; $('transport-save').disabled = false; }
    };
    $('transport-cancel').onclick = () => { if (!saving) dialog.close(); };
    dialog.oncancel = event => { if (saving) event.preventDefault(); };
    dialog.showModal();
    controls[vehicle ? (item ? 'vehicleType' : 'plateNumber') : (item ? 'fullName' : 'code')].focus();
  }
  return { load, fields, read, ready, edit };
})();
