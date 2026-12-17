const byId = (id) => document.getElementById(id);
const login = byId('login');
const message = byId('message');
const dashboard = byId('dashboard');
const refresh = byId('refresh');
const previous = byId('previous');
const next = byId('next');
const commandPrevious = byId('command-previous');
const commandNext = byId('command-next');
const toggle = byId('toggle');
const logout = byId('logout');
const testModeButton = byId('test-mode');
const mqttModeButton = byId('mqtt-mode');
const mqttStatus = byId('mqtt-status');
let mqttMode = false;
let canChangeMqttMode = false;
let changingMqttMode = false;
let testMode = false;
let testModeRevision = -1;
let monitorInstance;
let canTest = false;
let changingMode = false;
let stream;
let reloadRequested = false;
const dateFormat = new Intl.DateTimeFormat('vi-VN', {
  dateStyle: 'short', timeStyle: 'medium', timeZone: 'Asia/Ho_Chi_Minh',
});
const date = (value) => value ? dateFormat.format(new Date(value)) : '—';
const deliveryLabels = { MQTT: 'MQTT', DIRECT_SIMULATION: 'Mô phỏng trực tiếp' };
const labels = {
  Temperature: 'Nhiệt độ', SoilMoisture: 'Độ ẩm đất', AirHumidity: 'Độ ẩm không khí',
  LightIntensity: 'Ánh sáng', Ph: 'pH', Ec: 'EC', IrrigationPump: 'Bơm tưới',
  Fan: 'Quạt thông gió', Valve: 'Van tưới', Light: 'Đèn trợ sáng',
  TurnOn: 'Bật', TurnOff: 'Tắt',
};
let token;
let refreshToken;
let page = 1;
let pageCount = 1;
let commandPage = 1;
let commandPageCount = 1;
let auto = true;
let pending = false;
const zonePicker = byId('simulation-zone');
const parameterStatus = byId('parameter-status');
const nodeSignalStatus = byId('node-signal-status');
let selectedZoneId = '';
let changingParameter = false;
let changingNodeSignal = false;

zonePicker.addEventListener('change', () => {
  selectedZoneId = zonePicker.value;
  page = commandPage = 1;
  parameterStatus.textContent = 'Đang tải dữ liệu khu vực…';
  nodeSignalStatus.textContent = '';
  void load();
});

function nodeSignalButton(device, simulationEnabled) {
  if (!device.canSwitchSignal) return null;
  const button = document.createElement('button');
  button.type = 'button';
  const enable = device.status === 'Offline';
  button.textContent = enable ? 'Khôi phục tín hiệu' : 'Ngắt tín hiệu';
  button.setAttribute('aria-label', button.textContent + ' ' + device.hardwareAddress);
  button.disabled = !simulationEnabled || changingNodeSignal;
  button.addEventListener('click', async () => {
    if (changingNodeSignal) return;
    changingNodeSignal = true;
    zonePicker.disabled = true;
    for (const control of byId('simulation-devices').querySelectorAll('button')) control.disabled = true;
    const activeToken = token;
    const zoneId = selectedZoneId;
    nodeSignalStatus.textContent = 'Đang cập nhật tín hiệu cho ' + device.hardwareAddress + '…';
    try {
      const response = await fetch('/api/dev/simulation-monitor/zones/' + zoneId + '/nodes/' + device.id + '/signal', {
        method: 'PUT',
        headers: { Authorization: 'Bearer ' + activeToken, 'Content-Type': 'application/json' },
        body: JSON.stringify({ enabled: enable }),
      });
      if (!response.ok) {
        const problem = await response.json().catch(() => ({}));
        throw new Error(problem.message ?? 'Không cập nhật được tín hiệu (HTTP ' + response.status + ').');
      }
      if (token === activeToken) nodeSignalStatus.textContent =
        (enable ? 'Đã khôi phục tín hiệu cho ' : 'Đã ngắt tín hiệu của ') + device.hardwareAddress + '.';
    } catch (error) {
      if (token === activeToken) nodeSignalStatus.textContent = error.message;
    } finally {
      changingNodeSignal = false;
      if (token === activeToken) void load();
    }
  });
  return button;
}

async function setParameter(parameter, enabled) {
  changingParameter = true;
  zonePicker.disabled = true;
  for (const input of byId('simulation-parameters').querySelectorAll('input')) input.disabled = true;
  const activeToken = token;
  try {
    const response = await fetch('/api/dev/simulation-monitor/zones/' + selectedZoneId + '/parameters', {
      method: 'PUT',
      headers: { Authorization: 'Bearer ' + activeToken, 'Content-Type': 'application/json' },
      body: JSON.stringify({ parameter, enabled }),
    });
    if (!response.ok) throw new Error('Không lưu được cấu hình chỉ số (HTTP ' + response.status + ').');
    if (token === activeToken) {
      parameterStatus.textContent = (enabled ? 'Đã bật ' : 'Đã tắt ') + labels[parameter] +
        '. Áp dụng từ chu kỳ tiếp theo.';
    }
  } catch (error) {
    if (token === activeToken) parameterStatus.textContent = error.message;
  } finally {
    changingParameter = false;
    if (token === activeToken) void load();
  }
}

function renderRows(id, entries, columns, empty) {
  const body = byId(id);
  const rows = entries.map((entry) => {
    const row = document.createElement('tr');
    for (const column of columns) {
      const cell = row.insertCell();
      const value = column(entry);
      if (value instanceof Node) cell.append(value);
      else cell.textContent = value ?? '—';
    }
    return row;
  });
  if (!rows.length) {
    const row = document.createElement('tr');
    const cell = row.insertCell();
    cell.colSpan = columns.length;
    cell.textContent = empty;
    rows.push(row);
  }
  body.replaceChildren(...rows);
}

function commandDetails(command) {
  const details = document.createElement('details');
  const summary = document.createElement('summary');
  summary.textContent = 'Xem sự kiện';
  details.append(summary);
  const lines = [
    'Mã lệnh ' + command.id,
    'Gửi lúc ' + date(command.sentAtUtc),
    'Xác nhận lúc ' + date(command.acknowledgedAtUtc),
    'Kết thúc lúc ' + date(command.executionEndsAtUtc),
    command.errorMessage,
    ...command.events.map((event) =>
      [date(event.occurredAtUtc), event.kind, event.status, event.observedState, event.detail]
        .filter(Boolean).join(' · ')),
  ];
  for (const line of lines.filter(Boolean)) {
    const paragraph = document.createElement('p');
    paragraph.textContent = line;
    details.append(paragraph);
  }
  return details;
}

function updateMode(data) {
  if (monitorInstance !== data.monitorInstance) {
    monitorInstance = data.monitorInstance;
    testModeRevision = -1;
  }
  if (data.testModeRevision < testModeRevision) return false;
  testMode = data.testMode;
  testModeRevision = data.testModeRevision;
  testModeButton.setAttribute('aria-pressed', String(testMode));
  testModeButton.textContent = testMode ? 'Tắt test bất thường' : 'Bật test bất thường';
  return true;
}

function render(data) {
  const openCommands = new Set([...byId('commands').querySelectorAll('details[open]')]
    .map((details) => details.dataset.command));
  pageCount = Math.max(1, Math.ceil(data.total / data.pageSize));
  updateMode(data);
  canTest = data.enabled && (data.zones ?? []).some((zone) => zone.id === data.demoZoneId);
  testModeButton.disabled = !canTest || changingMode;
  byId('test-status').textContent = !canTest
    ? 'Bật bộ mô phỏng backend và chuẩn bị relay Lô C3 để chạy test.'
    : data.modePending || data.appliedTestModeRevision !== testModeRevision
      ? 'Backend đang chờ hoàn tất chu kỳ số đo mới.'
      : testMode
        ? 'Lô C3 đang phát độ ẩm đất thấp để test Alert và đề xuất tưới của AI.'
        : 'Lô C3 đang phát số đo bình thường.';
  const latest = new Map();
  const samples = data.latestParameters ?? [];
  const zoneName = data.selectedZone?.name;
  selectedZoneId = data.selectedZone?.id ?? '';
  const options = (data.zones ?? []).map((zone) => new Option(zone.name, zone.id));
  const choices = options.length ? options : [new Option('Chưa có khu vực mô phỏng', '')];
  if (zonePicker.options.length !== choices.length ||
      choices.some((option, index) => option.value !== zonePicker.options[index].value ||
        option.text !== zonePicker.options[index].text)) {
    zonePicker.replaceChildren(...choices);
  }
  zonePicker.value = selectedZoneId;
  zonePicker.disabled = changingParameter || changingNodeSignal || !options.length;
  if (parameterStatus.textContent === 'Đang tải dữ liệu khu vực…') {
    parameterStatus.textContent = 'Cấu hình áp dụng trong phiên backend hiện tại.';
  }
  byId('latest-title').textContent = zoneName ? 'Số đo mới nhất · ' + zoneName : 'Số đo mới nhất';
  byId('devices-title').textContent = zoneName ? 'Thiết bị · ' + zoneName : 'Thiết bị của khu vực';
  const parameterSettings = new Map((data.selectedParameters ?? []).map((item) => [item.parameter, item.enabled]));
  const settings = byId('simulation-parameters');
  if (!settings.children.length) {
    for (const parameter of parameterSettings.keys()) {
      const label = document.createElement('label');
      const input = document.createElement('input');
      input.type = 'checkbox';
      input.value = parameter;
      input.addEventListener('change', () => void setParameter(parameter, input.checked));
      label.append(input, labels[parameter] ?? parameter);
      settings.append(label);
    }
  }
  for (const input of settings.querySelectorAll('input')) {
    if (!changingParameter) input.checked = parameterSettings.get(input.value) === true;
    input.disabled = !selectedZoneId || !data.enabled || changingParameter;
  }
  for (const sample of samples) {
    if (!latest.has(sample.parameter)) latest.set(sample.parameter, sample);
  }
  const parameters = ['SoilMoisture', 'Temperature', 'AirHumidity', 'LightIntensity', 'Ph', 'Ec'];
  byId('latest-parameters').replaceChildren(...parameters.map((parameter) => {
    const sample = latest.get(parameter);
    const card = document.createElement('div');
    const label = document.createElement('span');
    label.textContent = labels[parameter];
    const value = document.createElement('strong');
    value.textContent = sample ? sample.value + ' ' + sample.unit : 'Chưa có số đo';
    const range = document.createElement('p');
    if (sample?.minValue != null && sample.maxValue != null) {
      range.textContent = 'Ngưỡng giai đoạn ' + sample.minValue + '–' + sample.maxValue + ' ' + sample.rangeUnit;
    }
    const time = document.createElement('p');
    time.textContent = selectedZoneId && parameterSettings.get(parameter) === false
      ? 'Đã tắt gửi' + (sample ? ' · Mẫu cuối ' + date(sample.capturedAtUtc) : '')
      : sample ? 'Đo lúc ' + date(sample.capturedAtUtc) : '';
    card.append(label, value, range, time);
    return card;
  }));
  const alert = data.alerts[0];
  byId('latest-alert').textContent = alert ? alert.status : 'Chưa có cảnh báo';
  byId('latest-alert-time').textContent = alert ? date(alert.updatedAtUtc ?? alert.createdAtUtc) + ' · ' + alert.title : '';
  renderRows('alerts', data.alerts, [
    (a) => date(a.updatedAtUtc ?? a.createdAtUtc), (a) => a.title, (a) => a.observedValue + ' ' + a.unit,
    (a) => a.minThreshold + '–' + a.maxThreshold + ' ' + a.unit, (a) => a.status,
  ], 'Chưa có cảnh báo ở Lô C3.');
  commandPageCount = Math.max(1, Math.ceil(data.commandTotal / data.commandPageSize));
  if (!changingMqttMode) mqttMode = data.mqttGatewayEnabled === true;
  canChangeMqttMode = data.enabled && (mqttMode || data.mqttGatewayConnected);
  mqttModeButton.disabled = !canChangeMqttMode || changingMqttMode;
  mqttModeButton.setAttribute('aria-pressed', String(mqttMode));
  mqttModeButton.textContent = mqttMode ? 'Tắt MQTT cho demo' : 'Bật MQTT cho demo';
  byId('simulation-state').textContent =
    (data.enabled ? 'Mô phỏng đang bật · Chu kỳ ' + data.intervalSeconds + ' giây' : 'Mô phỏng đang tắt') +
    (data.enabled
      ? mqttMode
        ? ' · Gateway MQTT ' + (data.mqttGatewayConnected ? 'đã kết nối' : 'chưa kết nối')
        : ' · Lệnh demo dùng mô phỏng trực tiếp'
      : '') +
    ' · Đồng bộ lúc ' + date(data.serverTimeUtc) + ' (giờ Việt Nam)';
  const number = new Intl.NumberFormat('vi-VN');
  byId('reading-summary').textContent = number.format(data.total) + ' số đo của khu vực' +
    (data.overallTotal == null ? '' : ' · ' + number.format(data.overallTotal) + ' số đo toàn hệ thống mô phỏng');
  byId('page').textContent = 'Trang ' + data.page + ' / ' + pageCount;
  byId('command-page').textContent = 'Trang ' + data.commandPage + ' / ' + commandPageCount;
  renderRows('readings', data.readings, [
    (r) => date(r.capturedAtUtc), (r) => date(r.receivedAtUtc), (r) => r.zone,
    (r) => r.device + ' / ' + r.gateway, (r) => labels[r.parameter] || r.parameter,
    (r) => r.value + ' ' + r.unit, (r) => r.isTestSample ? 'Test bất thường' : 'Mô phỏng',
    (r) => r.messageId,
  ], 'Backend chưa lưu số đo mô phỏng.');
  const deviceTypes = { SensorNode: 'Node cảm biến', ActuatorNode: 'Node điều khiển' };
  renderRows('simulation-devices', data.devices ?? [], [
    (d) => d.hardwareAddress, (d) => deviceTypes[d.deviceType] || d.deviceType, (d) => d.status,
    (d) => nodeSignalButton(d, data.enabled),
    (d) => d.batteryLevel == null ? '—' : d.batteryLevel + '%',
    (d) => d.rssi == null ? '—' : d.rssi + ' dBm',
    (d) => d.gatewaySerial + ' · ' + d.gatewayStatus,
    (d) => date(d.lastSeenAtUtc), (d) => date(d.lastSimulatedReadingUtc),
  ], 'Khu vực chưa có thiết bị được gán.');
  renderRows('relays', data.relays, [
    (r) => r.relayChannel, (r) => labels[r.actuatorType] || r.actuatorType, (r) => r.device,
    (r) => r.deviceStatus, (r) => r.gatewayStatus, (r) => date(r.gatewayLastSeenUtc),
  ], 'Khu vực chưa có relay được gán.');
  renderRows('commands', data.commands, [
    (c) => date(c.queuedAtUtc), (c) => c.relayChannel + ' · ' + (labels[c.actuatorType] || c.actuatorType),
    (c) => (labels[c.action] || c.action) + (c.action === 'TurnOn' ? ' · ' + c.durationSeconds + ' giây' : ''),
    (c) => c.source, (c) => deliveryLabels[c.deliveryPath] || (c.sentAtUtc ? 'Chưa ghi nhận' : 'Chưa gửi'),
    (c) => c.status, (c) => c.observedState,
    (c) => {
      const details = commandDetails(c);
      details.dataset.command = c.id;
      details.open = openCommands.has(c.id);
      return details;
    },
  ], 'Khu vực chưa có lệnh điều khiển.');
}

function endSession() {
  stream?.abort();
  stream = undefined;
  token = undefined;
  refreshToken = undefined;
  monitorInstance = undefined;
  testModeRevision = -1;
  mqttStatus.hidden = true;
  dashboard.hidden = true;
  logout.hidden = true;
  login.hidden = false;
}

async function load() {
  if (!token) return;
  if (pending) {
    reloadRequested = true;
    return;
  }
  const activeToken = token;
  const requestedZoneId = selectedZoneId;
  pending = true;
  refresh.disabled = previous.disabled = next.disabled = commandPrevious.disabled = commandNext.disabled = true;
  try {
    const query = new URLSearchParams({ page, commandPage });
    if (requestedZoneId) query.set('zoneId', requestedZoneId);
    const response = await fetch('/api/dev/simulation-monitor?' + query, {
      headers: { Authorization: 'Bearer ' + activeToken },
    });
    if (token !== activeToken || requestedZoneId !== selectedZoneId) return;
    if (response.status === 401 || response.status === 403) {
      endSession();
      message.textContent = response.status === 403
        ? 'Trang giám sát yêu cầu tài khoản Platform Admin.' : 'Phiên đã hết hạn. Hãy đăng nhập lại.';
      return;
    }
    if (response.status === 404 && requestedZoneId) {
      selectedZoneId = '';
      page = commandPage = 1;
      reloadRequested = true;
      return;
    }
    if (response.status === 404) {
      throw new Error('Backend không có API giám sát mô phỏng (HTTP 404). Cần chạy bản SmartFarm API có route /api/dev/simulation-monitor ở môi trường Development.');
    }
    if (!response.ok) throw new Error('Không tải được dữ liệu mô phỏng (HTTP ' + response.status + ').');
    const data = await response.json();
    if (token !== activeToken || requestedZoneId !== selectedZoneId) return;
    render(data);
    message.textContent = '';
  } catch (error) {
    if (token === activeToken && requestedZoneId === selectedZoneId) {
      canTest = canChangeMqttMode = false;
      testModeButton.disabled = mqttModeButton.disabled = zonePicker.disabled = true;
      for (const control of dashboard.querySelectorAll('#simulation-parameters input, #simulation-devices button')) {
        control.disabled = true;
      }
      byId('simulation-state').textContent = 'Mất kết nối với API giám sát. Dữ liệu bên dưới là lần tải thành công gần nhất.';
      message.textContent = error.message || 'Không đọc được dữ liệu từ backend.';
    }
  } finally {
    pending = false;
    refresh.disabled = false;
    previous.disabled = page <= 1;
    next.disabled = page >= pageCount;
    commandPrevious.disabled = commandPage <= 1;
    commandNext.disabled = commandPage >= commandPageCount;
    if (reloadRequested) {
      reloadRequested = false;
      void load();
    }
  }
}

async function connectStream() {
  if (!token || stream || !auto || document.hidden) return;
  const connection = new AbortController();
  stream = connection;
  try {
    const response = await fetch('/api/dev/simulation-monitor/events', {
      headers: { Authorization: 'Bearer ' + token }, signal: connection.signal,
    });
    if (!response.ok || !response.body) return;
    const reader = response.body.pipeThrough(new TextDecoderStream()).getReader();
    let buffer = '';
    try {
      while (!connection.signal.aborted) {
        const { done, value } = await reader.read();
        if (done) break;
        buffer += value;
        const end = buffer.lastIndexOf('\n\n');
        if (end < 0) continue;
        buffer = buffer.slice(end + 2);
        void load();
      }
    } finally {
      reader.releaseLock();
    }
  } catch {
    // The refresh timer reconnects after a browser or network interruption.
  } finally {
    if (stream === connection) stream = undefined;
  }
}

login.addEventListener('submit', async (event) => {
  event.preventDefault();
  const submit = login.querySelector('button');
  const fields = new FormData(login);
  submit.disabled = true;
  message.textContent = 'Đang đăng nhập…';
  try {
    const response = await fetch('/api/v1/auth/login', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ email: fields.get('email'), password: fields.get('password') }),
    });
    if (!response.ok) throw new Error('Đăng nhập thất bại (HTTP ' + response.status + ').');
    const session = await response.json();
    token = session.accessToken;
    refreshToken = session.refreshToken;
    login.reset();
    page = 1;
    pageCount = 1;
    commandPage = commandPageCount = 1;
    dashboard.hidden = logout.hidden = false;
    login.hidden = true;
    await load();
    void connectStream();
  } catch (error) {
    endSession();
    message.textContent = error.message || 'Không kết nối được backend.';
  } finally {
    submit.disabled = false;
  }
});

logout.addEventListener('click', () => {
  const activeToken = token;
  const activeRefreshToken = refreshToken;
  endSession();
  message.textContent = '';
  void fetch('/api/v1/auth/logout', {
    method: 'POST',
    headers: { Authorization: 'Bearer ' + activeToken, 'Content-Type': 'application/json' },
    body: JSON.stringify({ refreshToken: activeRefreshToken, revokeAllDevices: false }),
  }).catch(() => {});
});
refresh.addEventListener('click', load);
mqttModeButton.addEventListener('click', async () => {
  if (!token || changingMqttMode || !canChangeMqttMode) return;
  const activeToken = token;
  changingMqttMode = true;
  mqttModeButton.disabled = true;
  mqttStatus.hidden = true;
  try {
    const response = await fetch('/api/dev/simulation-monitor/mqtt-mode', {
      method: 'PUT',
      headers: { Authorization: 'Bearer ' + activeToken, 'Content-Type': 'application/json' },
      body: JSON.stringify({ enabled: !mqttMode }),
    });
    const data = await response.json().catch(() => null);
    if (token !== activeToken) return;
    if (!response.ok) {
      const explanation = {
        401: 'Phiên đã hết hạn. Hãy đăng nhập lại.',
        403: 'Cần tài khoản Platform Admin để đổi chế độ MQTT.',
        404: 'Backend đang chạy thiếu API đổi chế độ MQTT cho mô phỏng.',
        405: 'Backend chưa hỗ trợ thao tác đổi chế độ MQTT từ trang này.',
        409: 'Backend từ chối đổi chế độ. Kiểm tra bộ mô phỏng và kết nối gateway MQTT demo với broker.',
      }[response.status];
      throw new Error((data?.message || data?.detail || explanation || 'Không chuyển được chế độ MQTT.') + ' (HTTP ' + response.status + ')');
    }
    if (typeof data?.mqttGatewayEnabled !== 'boolean') {
      throw new Error('API chưa xác nhận chế độ MQTT. Trạng thái hiển thị vẫn là trạng thái đã xác nhận gần nhất.');
    }
    mqttMode = data.mqttGatewayEnabled;
    mqttModeButton.setAttribute('aria-pressed', String(mqttMode));
    mqttModeButton.textContent = mqttMode ? 'Tắt MQTT cho demo' : 'Bật MQTT cho demo';
    await load();
  } catch (error) {
    if (token === activeToken) {
      mqttStatus.textContent = error.message;
      mqttStatus.hidden = false;
    }
  } finally {
    changingMqttMode = false;
    mqttModeButton.disabled = !canChangeMqttMode;
  }
});
testModeButton.addEventListener('click', async () => {
  if (!token || changingMode || !canTest) return;
  const activeToken = token;
  const nextMode = !testMode;
  changingMode = true;
  testModeButton.disabled = true;
  try {
    const response = await fetch('/api/dev/simulation-monitor/test-mode', {
      method: 'PUT',
      headers: { Authorization: 'Bearer ' + activeToken, 'Content-Type': 'application/json' },
      body: JSON.stringify({ enabled: nextMode }),
    });
    const data = await response.json().catch(() => null);
    if (token !== activeToken) return;
    if (!response.ok) throw new Error(data?.message || 'Không đổi được chế độ test (HTTP ' + response.status + ').');
    if (updateMode(data)) {
      byId('test-status').textContent = 'Backend đang chờ hoàn tất chu kỳ số đo mới.';
    }
    page = commandPage = 1;
    await load();
  } catch (error) {
    if (token === activeToken) message.textContent = error.message;
  } finally {
    changingMode = false;
    testModeButton.disabled = !canTest;
  }
});
previous.addEventListener('click', () => { if (page > 1) { page--; void load(); } });
next.addEventListener('click', () => { if (page < pageCount) { page++; void load(); } });
commandPrevious.addEventListener('click', () => { if (commandPage > 1) { commandPage--; void load(); } });
commandNext.addEventListener('click', () => { if (commandPage < commandPageCount) { commandPage++; void load(); } });
toggle.addEventListener('click', () => {
  auto = !auto;
  toggle.textContent = auto ? 'Tạm dừng tự cập nhật' : 'Bật tự cập nhật';
  if (auto) void connectStream();
  else stream?.abort();
});
document.addEventListener('visibilitychange', () => {
  if (document.hidden) stream?.abort();
  else void connectStream();
});
window.setInterval(() => {
  if (auto && !stream && !document.hidden) {
    void load();
    void connectStream();
  }
}, 5000);
