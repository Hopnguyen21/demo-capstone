// Inventory supplies labels and availability, never evidence of assignment.
const sameCode = (a: unknown, b: unknown) => String(a ?? '').trim().toUpperCase() === String(b ?? '').trim().toUpperCase();
const stockCode = (item: any) => item.code || item.serialNumber || item.name;

export function restoreNodeConfiguration(deviceId: string, device: any, components: any[], stock: { sensors: any[]; actuators: any[]; components: any[] }) {
  if (String(device?.deviceId).toLowerCase() !== deviceId.toLowerCase()) throw new Error('Cấu hình trả về không thuộc Node đang chọn.');
  if (!Array.isArray(device.sensorConfigurations) || !Array.isArray(device.actuatorConfigurations))
    throw new Error('Backend chưa trả về chi tiết cấu hình Node. Cần cập nhật backend trước khi chỉnh sửa.');
  if (!Array.isArray(components) || components.some(item => String(item.deviceId).toLowerCase() !== deviceId.toLowerCase()))
    throw new Error('Danh sách vật tư không thuộc Node đang chọn.');

  const sensors = device.sensorConfigurations;
  const actuators = device.actuatorConfigurations;
  const sensorOptions = sensors.map((sensor: any) => {
    const inventory = stock.sensors.find(item => sameCode(stockCode(item), sensor.sensorType));
    return { ...inventory, ...sensor, code: `sensor:${sensor.id}`, name: inventory?.name || sensor.sensorType, quantityInStock: inventory?.quantityInStock ?? 0, persisted: true };
  });
  stock.sensors.filter(item => !sensors.some((sensor: any) => sameCode(stockCode(item), sensor.sensorType))).forEach(item => {
    sensorOptions.push({ ...item, code: `stock:${stockCode(item)}`, sensorType: stockCode(item), persisted: false });
  });
  const selectedSensors = sensors.map((sensor: any) => `sensor:${sensor.id}`);
  const selectedActuators = actuators.map((actuator: any) => ({ ...actuator, selectionKey: `actuator:${actuator.id}` }));
  const actuatorOptions = actuators.map((actuator: any) => {
    const inventory = stock.actuators.find(item => sameCode(stockCode(item), actuator.actuatorType));
    return { ...inventory, ...actuator, code: `actuator:${actuator.id}`, name: inventory?.name || actuator.actuatorType, quantityInStock: inventory?.quantityInStock ?? 0, persisted: true };
  });
  stock.actuators.filter(item => !actuators.some((actuator: any) => sameCode(stockCode(item), actuator.actuatorType))).forEach(item => {
    actuatorOptions.push({ ...item, code: `stock:${stockCode(item)}`, actuatorType: stockCode(item), persisted: false });
  });
  const componentOptions = stock.components.map(item => ({ ...item, id: String(item.hardwareItemId || item.id) }));
  const quantities: Record<string, number> = {};
  components.forEach(item => {
    const id = String(item.hardwareItemId);
    quantities[id] = (quantities[id] || 0) + Number(item.quantity);
    const index = componentOptions.findIndex(option => sameCode(option.id, id));
    const inventory = index >= 0 ? componentOptions[index] : undefined;
    const option = { ...inventory, ...item, id, category: item.componentType, persisted: true, quantityInStock: inventory?.quantityInStock ?? 0 };
    if (index >= 0) componentOptions[index] = option;
    else componentOptions.push(option);
  });
  return { sensorOptions, selectedSensors, actuatorOptions, selectedActuators, componentOptions, quantities };
}

export function sensorPayload(option: any) {
  return { sensorType: option.sensorType, pin: option.pin, model: option.model, interface: option.interface, unit: option.unit ?? '', minValue: option.minValue, maxValue: option.maxValue, samplingIntervalSec: option.samplingIntervalSec ?? 60 };
}

export function actuatorPayload(item: any) {
  return { actuatorType: item.actuatorType, relayChannel: Number(item.relayChannel), ratedPowerWatt: item.ratedPowerWatt, flowRateLitersPerMinute: item.flowRateLitersPerMinute, maxDurationMinutes: Number(item.maxDurationMinutes) };
}

export function sameSelections(left: string[], right: string[]) {
  return JSON.stringify([...left].sort()) === JSON.stringify([...right].sort());
}

export function sameActuators(left: any[], right: any[]) {
  const normalize = (rows: any[]) => rows.map(actuatorPayload).sort((a, b) => a.relayChannel - b.relayChannel);
  return JSON.stringify(normalize(left)) === JSON.stringify(normalize(right));
}

export function sameQuantities(left: Record<string, number>, right: Record<string, number>) {
  const normalize = (rows: Record<string, number>) => Object.entries(rows).filter(([, quantity]) => quantity > 0).sort(([a], [b]) => a.localeCompare(b));
  return JSON.stringify(normalize(left)) === JSON.stringify(normalize(right));
}
