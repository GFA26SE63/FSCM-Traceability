// Cùng một biểu mẫu cho lịch ngày và lô nhập thủ công. Số còn lại chỉ gợi ý, không giới hạn sản lượng.
let scheduleEntry = null;
let availablePlans = [], productionPlanProduct = null, productionPlanLoad = 0;
let loadingPlans = false, stalePlan = false;
// Yêu cầu sản xuất bù đang tạo lô; lô đã cấp mã nhưng chưa báo hoàn tất được giữ lại để thử hoàn tất lại, không tạo lô trùng.
let replenishmentContext = null;
const replenishmentBatches = new Map();
const productionToday = () => new Date().toLocaleDateString('sv-SE', { timeZone: 'Asia/Ho_Chi_Minh' });
const supplementReasons = { replacement: 'Bù hàng thiếu hoặc hỏng tại kho', reserve: 'Sản xuất dự phòng' };

function productionPlan() {
  if (scheduleEntry) return scheduleEntry;
  const id = $('production-plan').value;
  if (id) return availablePlans.find(p => p.id === id);
  const matches = availablePlans.filter(p => p.period === 'day' && p.startDate === $('production-date').value);
  return matches.length === 1 ? matches[0] : null;
}

function planBalance(plan) {
  return Math.max(0, plan.publishedCartonCount - plan.producedQuantity);
}

function splitProduction(plan, count, supplementalOnly) {
  const remaining = planBalance(plan);
  const planned = supplementalOnly ? 0 : Math.min(count, remaining);
  return { planned, extra: count - planned, after: remaining - planned };
}

async function loadProductionPlanOptions() {
  if (page !== 'production') return;
  const productId = $('products').value;
  if (productionPlanProduct === productId) return;
  const token = ++productionPlanLoad;
  productionPlanProduct = productId;
  const select = $('production-plan');
  select.replaceChildren(new Option('Tự liên kết kế hoạch trong ngày', ''));
  availablePlans = [];
  loadingPlans = !!productId;
  if (!productId) return;
  $('production-plan-hint').textContent = 'Đang tải lịch…';
  try {
    const rows = await api('/api/production-schedules/available?productId=' + encodeURIComponent(productId) + '&includeCompleted=true');
    if (token !== productionPlanLoad) return;
    availablePlans = rows;
    select.append(...rows.map(row => new Option(schedulePeriods[row.period] + ' ' + date(row.startDate)
      + ' · ' + (planBalance(row) ? planBalance(row) + ' thùng còn lại' : 'Đã đủ lịch') + ' · v' + row.publishedVersion, row.id)));
    $('production-plan-hint').textContent = 'Chọn lịch cụ thể khi sản xuất sớm hoặc trễ.';
  } catch (error) {
    if (token !== productionPlanLoad) return;
    $('production-plan-hint').textContent = 'Chưa tải được lịch. Hệ thống sẽ kiểm tra khi tạo lô. ' + error.message;
  } finally {
    if (token === productionPlanLoad) {
      loadingPlans = false;
      total();
    }
  }
}

function productionLimit(units) {
  return Math.min(9999, Math.floor(50000 / units));
}

function productionError(message) {
  if ($('schedule-production-dialog').open) $('production-error').textContent = message;
  else notice(message, true);
}

function resetSupplement() {
  $('supplement-only').checked = false;
  $('supplement-reason').value = '';
  $('supplement-reference').value = '';
}

function showProductionForm(entry) {
  scheduleEntry = entry;
  stalePlan = false;
  resetSupplement();
  const dialog = $('schedule-production-dialog');
  $('production-error').textContent = '';
  $('production-picker').hidden = $('production-plan-field').hidden = $('production-units-field').hidden = !!entry;
  $('production-context').hidden = !entry;
  $('production-date').max = $('production-date').value = productionToday();
  const count = $('production-carton-count');
  if (entry) {
    const remaining = planBalance(entry);
    $('production-title').textContent = remaining ? 'Ghi nhận sản xuất' : 'Sản xuất bổ sung';
    $('production-caption').textContent = 'Lịch ngày ' + date(entry.startDate) + ' · Phiên bản ' + entry.publishedVersion;
    $('production-product').textContent = entry.sku + ' · ' + entry.productName;
    $('production-progress').textContent = 'Kế hoạch ' + entry.publishedCartonCount + ' thùng · Đã tính vào lịch ' + entry.producedQuantity
      + (entry.supplementalQuantity ? ' · Đã bổ sung ' + entry.supplementalQuantity : '') + ' · ' + entry.unitsPerCarton + ' sản phẩm/thùng';
    count.value = remaining ? Math.min(remaining, productionLimit(entry.unitsPerCarton)) : '';
    setProductionSku(entry.productId);
  } else {
    $('production-caption').textContent = 'Sản xuất & đóng hàng';
    $('production-title').textContent = 'Tạo lô thủ công';
    $('production-plan').value = '';
    count.value = 1;
    productionPlanProduct = null;
    renderSkuOptionsForLine();
  }
  total();
  dialog.showModal();
  dialog.scrollTop = 0;
  if (entry) count.focus();
  else $('btn-pick-production-sku').focus();
}

/** Mở biểu mẫu "Tạo lô thủ công" với SKU và số thùng của yêu cầu bù; lô cấp xong sẽ tự báo hoàn tất yêu cầu. */
async function startReplenishmentBatch(item, onDone) {
  {
    await loadProductStandards();
    if (!standardsReady) throw new Error($('standards-status').textContent);
    const product = catalogProducts.find(p => p.sku === item.sku && p.status === 'Published');
    const line = product && Array.from($('production-line').options).map(option => option.value)
      .find(value => getAllowedSkusForLine(value).some(p => p.id === product.id));
    if (!line) throw new Error('SKU ' + item.sku + ' chưa có quy chuẩn đóng gói hoặc chưa được phép sản xuất trên line nào. Kiểm tra trong Master Data.');
    showProductionForm(null);
    replenishmentContext = { item, onDone };
    $('production-line').value = line;
    renderSkuOptionsForLine();
    setProductionSku(product.id);
    $('production-title').textContent = 'Tạo lô cho yêu cầu ' + item.code;
    $('production-caption').textContent = 'Sản xuất bù ' + item.quantity + ' thùng cho kho ' + item.warehouseCode;
    const count = $('production-carton-count');
    count.value = Math.min(item.quantity, Number(count.max) || item.quantity);
    updateProductionExpiry();
    total();
  }
}

async function finishReplenishmentBatch(ctx, batchId) {
  let batchCode = replenishmentBatches.get(ctx.item.id);
  try {
    if (!batchCode) {
      batchCode = (await api('/api/batches/' + encodeURIComponent(batchId))).batch.code;
      replenishmentBatches.set(ctx.item.id, batchCode);
    }
    await api('/api/replenishments/' + ctx.item.id + '/complete', 'POST', { factoryBatchCode: batchCode });
    replenishmentBatches.delete(ctx.item.id);
    notice('Đã cấp mã lô ' + batchCode + ' và hoàn tất yêu cầu ' + ctx.item.code + '.');
  } catch (error) {
    notice('Lô ' + (batchCode || '') + ' đã được cấp mã nhưng yêu cầu ' + ctx.item.code + ' chưa hoàn tất. Bấm "Hoàn tất với lô" để thử lại. ' + error.message, true);
  }
  await ctx.onDone();
}

function openScheduleProduction(p, day, trigger) {
  return run(async () => {
    await loadProductStandards();
    if (!standardsReady) throw new Error($('standards-status').textContent);
    if (trigger.isConnected === false) return;
    const line = $('production-line');
    for (const option of line.options)
      option.disabled = !getAllowedSkusForLine(option.value).some(sku => sku.id === p.productId);
    const firstAllowed = Array.from(line.options).find(option => !option.disabled);
    if (!firstAllowed) throw new Error('SKU chưa được phép sản xuất trên line nào. Kiểm tra quy chuẩn trong Master Data.');
    if (!Array.from(line.options).some(option => option.value === line.value && !option.disabled)) line.value = firstAllowed.value;
    const spec = standards.packagingSpecs.find(s => s.productId === p.productId);
    if (spec.unitsPerCarton !== p.unitsPerCarton) {
      await loadProductionSchedules();
      throw new Error('Quy cách đóng gói đã thay đổi. Vui lòng kiểm tra lại lịch vừa tải.');
    }
    showProductionForm({ ...p, id: p.productionScheduleId, startDate: day, publishedCartonCount: p.cartonCount });
  });
}

function total() {
  const plan = productionPlan();
  const remaining = plan ? planBalance(plan) : 0;
  const units = Number($('units-per-carton').value);
  const field = $('production-carton-count');
  const count = Number(field.value);
  const ready = !!$('products').value && Number.isInteger(units) && units > 0;
  const valid = ready && Number.isInteger(count) && count > 0;
  field.max = ready ? productionLimit(units) : 9999;
  const over = valid && count > field.max;
  $('production-limit').textContent = over ? 'Một lô với quy cách này cấp được tối đa ' + field.max + ' thùng. Hãy chia thành nhiều lô.' : '';
  $('production-fill').hidden = !remaining;
  $('production-fill').textContent = remaining > field.max ? 'Nhập ' + field.max + ' thùng' : 'Nhập số còn lại';
  $('production-remaining').textContent = !plan ? '' : remaining ? 'Còn ' + remaining + ' thùng theo lịch' : 'Đã đủ lịch';
  const day = $('production-date').value;
  const timing = $('production-timing');
  timing.hidden = !plan || !day || day === plan.startDate;
  timing.textContent = timing.hidden ? '' : 'Sản xuất ' + (day < plan.startDate ? 'sớm' : 'trễ') + ' · Ghi nhận theo lịch ' + date(plan.startDate);
  $('supplement-only-field').hidden = !remaining;
  const split = plan && valid && !over ? splitProduction(plan, count, $('supplement-only').checked) : null;
  const needsReason = !!split?.extra || (!!plan && (!remaining || $('supplement-only').checked));
  $('supplement-fields').hidden = !needsReason;
  $('supplement-reason').required = needsReason;
  $('supplement-hint').textContent = $('supplement-reason').value === 'replacement'
    ? 'Cấp mã xong, lập phiếu xuất bù riêng cho biên bản đủ điều kiện. Tham chiếu chỉ dùng để tra cứu.'
    : 'Hàng bổ sung được ghi riêng và không làm tăng kế hoạch giao kho.';
  $('production-total').textContent = valid && !over ? '1 lô · ' + count + ' thùng · ' + count * units + ' sản phẩm' : '';
  $('production-split').textContent = split
    ? split.planned + ' thùng theo lịch · ' + split.extra + ' thùng bổ sung · Sau lô này còn ' + split.after + ' thùng theo lịch'
    : '';
  $('btn-simulate-production').disabled = !ready || !$('production-expiry').value || over || loadingPlans || stalePlan;
  return split;
}

function initProductionForm() {
  const dialog = $('schedule-production-dialog');
  const form = $('production-form');
  $('production-date').value = productionToday();
  $('start-manual-production').onclick = () => showProductionForm(null);
  $('close-production').onclick = () => dialog.close();
  dialog.oncancel = event => { if (busy) event.preventDefault(); };
  dialog.addEventListener('close', () => {
    scheduleEntry = null;
    replenishmentContext = null;
    if (stalePlan && loadProductionSchedules) void loadProductionSchedules();
  });
  form.oninput = () => {
    if (!stalePlan) $('production-error').textContent = '';
    updateProductionExpiry();
    total();
  };
  $('production-plan').onchange = () => { resetSupplement(); total(); };
  $('production-date').onchange = () => {
    if (!scheduleEntry && !$('production-plan').value) resetSupplement();
    total();
  };
  $('production-line').onchange = () => renderSkuOptionsForLine();
  $('production-fill').onclick = () => {
    const field = $('production-carton-count');
    field.value = Math.min(planBalance(productionPlan()), field.max);
    resetSupplement();
    total();
  };
  form.onsubmit = submitProduction;
  renderSkuOptionsForLine();
}

function submitProduction(event) {
  event.preventDefault();
  const productId = $('products').value;
  const product = getAllowedSkusForLine($('production-line').value || 'A').find(p => p.id === productId);
  if (!product || (scheduleEntry && scheduleEntry.productId !== productId))
    return productionError('Vui lòng chọn SKU được phép trên Line và đã có quy chuẩn đóng gói.');
  if (!$('production-expiry').value)
    return productionError('Không xác định được HSD. Kiểm tra ngày sản xuất và thời hạn chuẩn của SKU.');
  const split = total();
  const plan = productionPlan();
  if (loadingPlans || stalePlan || $('btn-simulate-production').disabled) return;
  const data = Object.fromEntries(new FormData(event.target));
  data.cartonCount = Number(data.cartonCount);
  if (!Number.isInteger(data.cartonCount) || data.cartonCount < 1 || data.cartonCount > $('production-carton-count').max)
    return productionError('Kiểm tra số thùng thực tế của lô.');
  if (plan) {
    data.productionScheduleId = plan.id;
    data.expectedPublishedVersion = plan.publishedVersion;
    data.supplementalCartonCount = split.extra;
    if (split.extra) {
      data.supplementReason = $('supplement-reason').value || (replenishmentContext ? 'replacement' : '');
      if (!Object.hasOwn(supplementReasons, data.supplementReason)) return productionError('Chọn lý do sản xuất bổ sung.');
      const reference = $('supplement-reference').value.trim();
      if (reference) data.supplementReference = reference;
      else if (replenishmentContext) data.supplementReference = replenishmentContext.item.code;
    }
  }
  return run(async () => {
    const fingerprint = JSON.stringify(data);
    if (operation?.fingerprint !== fingerprint) operation = { fingerprint, key: crypto.randomUUID() };
    $('production-error').textContent = '';
    let result;
    try {
      result = await api('/api/batches/simulate', 'POST', data, operation.key);
    } catch (error) {
      if (Number.isInteger(error.currentShelfLifeHours)) {
        product.shelfLifeHours = error.currentShelfLifeHours;
        updateProductionExpiry();
      } else if (error.status === 409 && plan) {
        stalePlan = true;
        $('btn-simulate-production').disabled = true;
        return productionError(error.message + ' Đóng cửa sổ và chọn lại lịch để kiểm tra trước khi ghi nhận.');
      }
      return productionError(error.message);
    }
    operation = null;
    const replenishment = replenishmentContext;
    $('schedule-production-dialog').close();
    if (replenishment) return finishReplenishmentBatch(replenishment, result.id);
    try {
      if (loadProductionSchedules) {
        await loadProductionSchedules();
        document.querySelector?.('[data-produce="' + CSS.escape(plan.sku) + '"]')?.focus({ preventScroll: true });
      } else await refresh();
      await openBatch(result.id);
      notice('Đã cấp mã lô, thùng carton và serial sản phẩm.');
    } catch (error) {
      notice('Lô đã được cấp mã. Mở Lô đã sản xuất để xem lại. ' + error.message, true);
    }
  });
}
