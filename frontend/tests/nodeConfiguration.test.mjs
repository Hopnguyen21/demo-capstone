import { test } from 'node:test';
import assert from 'node:assert/strict';
import { restoreNodeConfiguration, sensorPayload, actuatorPayload, sameSelections, sameActuators, sameQuantities } from '../src/components/control/nodeConfiguration.ts';

const stock = {
  sensors: [{ code: 'DHT11', name: 'DHT11', quantityInStock: 4 }],
  actuators: [{ code: 'RELAY', name: 'Relay', quantityInStock: 2 }],
  components: [{ id: 'stock-a', code: 'LORA', quantityInStock: 3 }, { id: 'stock-b', code: 'LORA', quantityInStock: 0 }],
};
const device = (sensors = [], actuators = []) => ({ deviceId: 'node-a', sensorConfigurations: sensors, actuatorConfigurations: actuators });

test('uncheck then recheck does not rewrite unchanged assignments or actuator IDs', () => {
  assert.equal(sameSelections(['s2', 's1'], ['s1', 's2']), true);
  const rows = [{ actuatorType: 'RELAY', relayChannel: 3, maxDurationMinutes: 12 }, { actuatorType: 'RELAY', relayChannel: 7, maxDurationMinutes: 8 }];
  assert.equal(sameActuators([...rows].reverse(), rows), true);
  assert.equal(sameActuators([{ ...rows[0], relayChannel: 4 }, rows[1]], rows), false);
  assert.equal(sameQuantities({ a: 2, b: 0 }, { a: 2 }), true);
});

test('does not infer DHT11 assignment from a temperature parameter or inventory', () => {
  const result = restoreNodeConfiguration('node-a', device([{ id: 's1', sensorType: 'Temperature' }]), [], stock);
  assert.equal(result.selectedSensors.length, 1);
  assert.equal(result.sensorOptions.find(item => item.code === result.selectedSensors[0]).sensorType, 'Temperature');
  assert.ok(!result.selectedSensors.includes('stock:DHT11'));
});

test('preserves separate sensor records of the same type and their settings', () => {
  const sensors = [
    { id: 's1', sensorType: 'DHT11', pin: 'GPIO4', unit: 'C', samplingIntervalSec: 120, minValue: -10, maxValue: 80 },
    { id: 's2', sensorType: 'DHT11', pin: 'GPIO5', samplingIntervalSec: 90 },
  ];
  const result = restoreNodeConfiguration('node-a', device(sensors), [], stock);
  assert.equal(result.selectedSensors.length, 2);
  assert.equal(new Set(result.selectedSensors).size, 2);
  assert.equal(sensorPayload(result.sensorOptions[0]).samplingIntervalSec, 120);
  assert.equal(sensorPayload(result.sensorOptions[1]).pin, 'GPIO5');
  assert.equal(sensorPayload(result.sensorOptions[0]).minValue, -10);
});

test('preserves same-type actuators on actual channels without invented ratings', () => {
  const actuators = [
    { id: 'a1', actuatorType: 'RELAY', relayChannel: 3, ratedPowerWatt: 750, flowRateLitersPerMinute: 25, maxDurationMinutes: 12 },
    { id: 'a2', actuatorType: 'RELAY', relayChannel: 7, ratedPowerWatt: null, flowRateLitersPerMinute: null, maxDurationMinutes: 8 },
  ];
  const result = restoreNodeConfiguration('node-a', device([], actuators), [], stock);
  assert.equal(result.actuatorOptions.length, 2);
  assert.deepEqual(result.selectedActuators.map(item => item.relayChannel), [3, 7]);
  assert.equal(new Set(result.selectedActuators.map(item => item.selectionKey)).size, 2);
  assert.equal(actuatorPayload(result.selectedActuators[1]).ratedPowerWatt, null);
  assert.equal(actuatorPayload(result.selectedActuators[0]).maxDurationMinutes, 12);
});

test('selects components by hardware ID even when codes match or stock disappeared', () => {
  const rows = [
    { deviceId: 'node-a', hardwareItemId: 'stock-b', code: 'LORA', quantity: 2 },
    { deviceId: 'node-a', hardwareItemId: 'gone', code: 'WIRE', quantity: 4, unit: 'm', notes: 'installed' },
  ];
  const result = restoreNodeConfiguration('node-a', device(), rows, stock);
  assert.deepEqual(result.quantities, { 'stock-b': 2, gone: 4 });
  assert.equal(result.componentOptions.length, 3);
  assert.equal(result.componentOptions.find(item => item.id === 'gone').notes, 'installed');
  assert.equal(result.quantities['stock-a'], undefined);
});

test('empty Node has no selected items and rejects wrong-node or incomplete responses', () => {
  const result = restoreNodeConfiguration('node-a', device(), [], stock);
  assert.deepEqual(result.selectedSensors, []);
  assert.deepEqual(result.selectedActuators, []);
  assert.deepEqual(result.quantities, {});
  assert.throws(() => restoreNodeConfiguration('node-b', device(), [], stock));
  assert.throws(() => restoreNodeConfiguration('node-a', { deviceId: 'node-a', sensors: ['DHT11'] }, [], stock));
  assert.throws(() => restoreNodeConfiguration('node-a', device(), [{ deviceId: 'node-b', hardwareItemId: 'stock-b', quantity: 1 }], stock));
});
