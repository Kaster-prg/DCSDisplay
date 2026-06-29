const dashboardEl = document.querySelector("#dashboard");
const serverStateEl = document.querySelector("#serverState");
const aircraftNameEl = document.querySelector("#aircraftName");
const aircraftSelectEl = document.querySelector("#aircraftSelect");
const systemListEl = document.querySelector("#systemList");
const widgetLabelEl = document.querySelector("#widgetLabel");
const widgetBindingEl = document.querySelector("#widgetBinding");
const flyModeButton = document.querySelector("#flyModeButton");
const editModeButton = document.querySelector("#editModeButton");
const fullscreenButton = document.querySelector("#fullscreenButton");
const kioskExitButton = document.querySelector("#kioskExitButton");

let socket;
let telemetry = {};
let aircraftProfiles = [];
let currentAircraftId = "mig-29a";
let currentProfile = null;
let selectedId = null;
let mode = "fly";

const defaultDashboard = {
  aircraft: "MiG-29A",
  name: "Fuel + RWR",
  widgets: [
    { id: "fuel-main", type: "gauge", label: "Fuel", binding: "fuel.totalKg", x: 36, y: 36, w: 260, h: 260 },
    { id: "rwr-main", type: "rwr", label: "RWR", binding: "rwr.contacts", x: 328, y: 28, w: 340, h: 340 },
    { id: "radar-main", type: "radar", label: "Radar", binding: "radar.contacts", x: 700, y: 290, w: 340, h: 260 },
    { id: "rpm-left", type: "bar", label: "Left RPM", binding: "engine.leftRpm", x: 36, y: 326, w: 280, h: 82 },
    { id: "rpm-right", type: "bar", label: "Right RPM", binding: "engine.rightRpm", x: 36, y: 424, w: 280, h: 82 },
    { id: "caution", type: "lamp", label: "Master Caution", binding: "warnings.masterCaution", x: 700, y: 44, w: 180, h: 94 },
    { id: "gear", type: "button", label: "Gear Toggle", binding: "virtual.gearToggle", x: 700, y: 166, w: 180, h: 94 }
  ]
};

let dashboard = loadDashboard();

function loadDashboard() {
  const saved = localStorage.getItem("dcsdisplay.dashboard");
  return saved ? JSON.parse(saved) : structuredClone(defaultDashboard);
}

function saveDashboard() {
  localStorage.setItem("dcsdisplay.dashboard", JSON.stringify(dashboard));
}

function connect() {
  const protocol = location.protocol === "https:" ? "wss" : "ws";
  socket = new WebSocket(`${protocol}://${location.host}/ws/dashboard`);

  socket.addEventListener("open", () => {
    serverStateEl.textContent = "Connected to dashboard server";
  });

  socket.addEventListener("message", event => {
    const message = JSON.parse(event.data);
    if (message.type === "telemetry") {
      currentAircraftId = message.payload.aircraftId;
      currentProfile = aircraftProfiles.find(profile => profile.id === currentAircraftId) ?? currentProfile;
      aircraftNameEl.textContent = message.payload.aircraft;
      telemetry = message.payload.values;
      applyTheme(String(telemetry["aircraft.theme"] ?? currentProfile?.theme ?? "soviet-green"));
      renderSystems(telemetry["aircraft.systems"] ?? currentProfile?.systems ?? []);
      render();
    }
  });

  socket.addEventListener("close", () => {
    serverStateEl.textContent = "Disconnected. Reconnecting...";
    setTimeout(connect, 900);
  });
}

async function loadAircraftProfiles() {
  const response = await fetch("/api/aircraft");
  aircraftProfiles = await response.json();
  currentProfile = aircraftProfiles.find(profile => profile.id === currentAircraftId) ?? aircraftProfiles[0];
  aircraftSelectEl.replaceChildren(...aircraftProfiles.map(profile => {
    const option = document.createElement("option");
    option.value = profile.id;
    option.textContent = `${profile.displayName} (${profile.collection})`;
    return option;
  }));
  aircraftSelectEl.value = currentProfile.id;
  renderBindingOptions();
  renderSystems(currentProfile.systems);
}

async function setAircraft(aircraftId) {
  await fetch(`/api/sim/aircraft/${encodeURIComponent(aircraftId)}`, { method: "POST" });
  currentAircraftId = aircraftId;
  currentProfile = aircraftProfiles.find(profile => profile.id === aircraftId) ?? currentProfile;
  aircraftSelectEl.value = aircraftId;
  renderBindingOptions();
  renderSystems(currentProfile?.systems ?? []);
}

function applyTheme(theme) {
  document.body.classList.remove("theme-soviet-green", "theme-soviet-analog", "theme-nato-modern", "theme-nato-attack", "theme-stealth-glass");
  document.body.classList.add(`theme-${theme}`);
}

function renderSystems(systems) {
  systemListEl.replaceChildren(...systems.map(system => {
    const chip = document.createElement("span");
    chip.className = "chip";
    chip.textContent = system;
    return chip;
  }));
}

function renderBindingOptions() {
  const labels = {
    "fuel.totalKg": "Fuel total",
    "flight.aoa": "Angle of attack",
    "flight.gLoad": "G load",
    "flight.iasKts": "Airspeed",
    "flight.altitudeFt": "Altitude",
    "engine.leftRpm": "Left engine RPM",
    "engine.rightRpm": "Right engine RPM",
    "warnings.masterCaution": "Master caution",
    "radar.contacts": "Radar contacts",
    "rwr.contacts": "RWR contacts",
    "virtual.gearToggle": "Virtual gear toggle"
  };

  const bindings = new Set([...(currentProfile?.bindings ?? []), "warnings.masterCaution", "virtual.gearToggle"]);
  widgetBindingEl.replaceChildren(...[...bindings].map(binding => {
    const option = document.createElement("option");
    option.value = binding;
    option.textContent = labels[binding] ?? binding;
    return option;
  }));
}

function sendCommand(action, target, value = null) {
  if (!socket || socket.readyState !== WebSocket.OPEN) return;
  socket.send(JSON.stringify({ action, target, value }));
}

function setMode(nextMode) {
  mode = nextMode;
  document.body.classList.toggle("editing", mode === "edit");
  flyModeButton.classList.toggle("active", mode === "fly");
  editModeButton.classList.toggle("active", mode === "edit");
}

async function enterKioskMode() {
  setMode("fly");
  try {
    await document.documentElement.requestFullscreen({ navigationUI: "hide" });
  } catch {
    document.body.classList.add("kiosk");
  }
  syncKioskMode();
}

async function exitKioskMode() {
  if (document.fullscreenElement) {
    await document.exitFullscreen();
  }
  document.body.classList.remove("kiosk");
  syncKioskMode();
}

function syncKioskMode() {
  const enabled = Boolean(document.fullscreenElement) || document.body.classList.contains("kiosk");
  document.body.classList.toggle("kiosk", enabled);
  fullscreenButton.textContent = enabled ? "Windowed" : "Fullscreen";
}

function selectWidget(id) {
  selectedId = id;
  const widget = dashboard.widgets.find(item => item.id === id);
  widgetLabelEl.value = widget?.label ?? "";
  widgetBindingEl.value = widget?.binding ?? "fuel.totalKg";
  render();
}

function render() {
  dashboardEl.replaceChildren(...dashboard.widgets.map(renderWidget));
}

function renderWidget(widget) {
  const el = document.createElement("article");
  el.className = `widget ${widget.id === selectedId ? "selected" : ""}`;
  el.style.left = `${widget.x}px`;
  el.style.top = `${widget.y}px`;
  el.style.width = `${widget.w}px`;
  el.style.height = `${widget.h}px`;
  el.dataset.id = widget.id;

  const title = document.createElement("div");
  title.className = "widget-title";
  title.textContent = widget.label;
  el.append(title);

  if (widget.type === "gauge") renderGauge(el, widget);
  if (widget.type === "bar") renderBar(el, widget);
  if (widget.type === "lamp") renderLamp(el, widget);
  if (widget.type === "button") renderButton(el, widget);
  if (widget.type === "rwr") renderRwr(el, widget);
  if (widget.type === "radar") renderRadar(el, widget);

  el.addEventListener("pointerdown", event => beginDrag(event, widget));
  el.addEventListener("click", event => {
    if (mode !== "edit") return;
    event.stopPropagation();
    selectWidget(widget.id);
  });

  return el;
}

function renderGauge(el, widget) {
  const value = Number(telemetry[widget.binding] ?? 0);
  const capacity = Number(telemetry["fuel.capacityKg"] ?? 3500);
  const scales = {
    "fuel.totalKg": capacity / 100,
    "flight.aoa": 25 / 100,
    "flight.gLoad": 9 / 100,
    "flight.iasKts": 700 / 100,
    "flight.altitudeFt": 50000 / 100
  };
  const units = {
    "fuel.totalKg": "KG",
    "flight.aoa": "AOA",
    "flight.gLoad": "G",
    "flight.iasKts": "KTS",
    "flight.altitudeFt": "FT"
  };
  const scale = scales[widget.binding] ?? 1;
  const percent = Math.max(0, Math.min(100, value / scale));
  const gauge = document.createElement("div");
  gauge.className = "gauge";
  gauge.style.setProperty("--value", `${percent}%`);
  gauge.innerHTML = `<div class="gauge-value">${formatGaugeValue(widget.binding, value)}</div><div class="gauge-unit">${units[widget.binding] ?? ""}</div>`;
  el.append(gauge);
}

function formatGaugeValue(binding, value) {
  if (binding === "flight.aoa" || binding === "flight.gLoad") return value.toFixed(1);
  if (binding === "flight.altitudeFt") return `${Math.round(value / 100)}`;
  return `${Math.round(value)}`;
}

function renderBar(el, widget) {
  const value = Number(telemetry[widget.binding] ?? 0);
  const percent = Math.max(0, Math.min(100, value));
  el.insertAdjacentHTML("beforeend", `
    <div class="bar-value">${value.toFixed(1)}%</div>
    <div class="bar-track"><div class="bar-fill" style="--value:${percent}%"></div></div>
  `);
}

function renderLamp(el, widget) {
  const on = Boolean(telemetry[widget.binding]);
  const lamp = document.createElement("div");
  lamp.className = `lamp-dot ${on ? "on" : ""}`;
  el.append(lamp);
}

function renderButton(el, widget) {
  const button = document.createElement("button");
  button.className = "command-button";
  button.textContent = widget.label;
  button.addEventListener("pointerdown", event => {
    if (mode === "edit") return;
    event.stopPropagation();
    sendCommand("press", widget.binding, "down");
  });
  button.addEventListener("pointerup", event => {
    if (mode === "edit") return;
    event.stopPropagation();
    sendCommand("press", widget.binding, "up");
  });
  el.append(button);
}

function renderRwr(el, widget) {
  const contacts = telemetry[widget.binding] ?? [];
  const scope = document.createElement("div");
  scope.className = "rwr-scope";
  contacts.forEach(contact => {
    const marker = document.createElement("div");
    marker.className = `rwr-contact ${contact.locked ? "locked" : ""}`;
    marker.textContent = contact.label;
    const radius = 47 * Number(contact.strength ?? 0.45);
    const radians = (Number(contact.bearingDeg) - 90) * Math.PI / 180;
    marker.style.left = `${50 + Math.cos(radians) * radius}%`;
    marker.style.top = `${50 + Math.sin(radians) * radius}%`;
    scope.append(marker);
  });
  el.append(scope);
}

function renderRadar(el, widget) {
  const contacts = telemetry[widget.binding] ?? [];
  const radarMode = String(telemetry["radar.mode"] ?? "soviet-hdd");
  const scope = document.createElement("div");
  scope.className = `radar-scope ${radarMode}`;

  contacts.forEach(contact => {
    const marker = document.createElement("div");
    marker.className = `radar-contact ${contact.kind ?? "unknown"} ${contact.locked ? "locked" : ""} ${contact.datalink ? "datalink" : ""}`;
    marker.textContent = contact.label;
    const x = Math.max(8, Math.min(92, 50 + Number(contact.azimuthDeg)));
    const y = Math.max(8, Math.min(92, 92 - Number(contact.rangeNm)));
    marker.style.left = `${x}%`;
    marker.style.top = `${y}%`;
    scope.append(marker);
  });

  el.append(scope);
}

function beginDrag(event, widget) {
  if (mode !== "edit") return;
  event.preventDefault();
  selectWidget(widget.id);
  const startX = event.clientX;
  const startY = event.clientY;
  const originalX = widget.x;
  const originalY = widget.y;
  event.currentTarget.setPointerCapture(event.pointerId);

  const onMove = moveEvent => {
    widget.x = Math.max(0, Math.round(originalX + moveEvent.clientX - startX));
    widget.y = Math.max(0, Math.round(originalY + moveEvent.clientY - startY));
    render();
  };

  const onUp = () => {
    window.removeEventListener("pointermove", onMove);
    window.removeEventListener("pointerup", onUp);
    saveDashboard();
  };

  window.addEventListener("pointermove", onMove);
  window.addEventListener("pointerup", onUp);
}

function addWidget(type) {
  const bindingByType = {
    gauge: "fuel.totalKg",
    lamp: "warnings.masterCaution",
    button: "virtual.gearToggle",
    radar: "radar.contacts"
  };

  const widget = {
    id: crypto.randomUUID(),
    type,
    label: type === "button" ? "Command" : "New Widget",
    binding: bindingByType[type] ?? "fuel.totalKg",
    x: 80,
    y: 80,
    w: type === "gauge" ? 220 : 170,
    h: type === "gauge" ? 220 : 94
  };

  dashboard.widgets.push(widget);
  saveDashboard();
  selectWidget(widget.id);
}

flyModeButton.addEventListener("click", () => setMode("fly"));
editModeButton.addEventListener("click", () => setMode("edit"));
fullscreenButton.addEventListener("click", () => {
  if (document.body.classList.contains("kiosk") || document.fullscreenElement) {
    exitKioskMode();
  } else {
    enterKioskMode();
  }
});
kioskExitButton.addEventListener("click", () => exitKioskMode());
document.addEventListener("fullscreenchange", syncKioskMode);
document.querySelector("#addGaugeButton").addEventListener("click", () => addWidget("gauge"));
document.querySelector("#addLampButton").addEventListener("click", () => addWidget("lamp"));
document.querySelector("#addRadarButton").addEventListener("click", () => addWidget("radar"));
document.querySelector("#addButtonButton").addEventListener("click", () => addWidget("button"));
aircraftSelectEl.addEventListener("change", event => setAircraft(event.target.value));
document.querySelector("#resetButton").addEventListener("click", () => {
  dashboard = structuredClone(defaultDashboard);
  selectedId = null;
  saveDashboard();
  render();
});
document.querySelector("#deleteWidgetButton").addEventListener("click", () => {
  dashboard.widgets = dashboard.widgets.filter(widget => widget.id !== selectedId);
  selectedId = null;
  saveDashboard();
  render();
});
dashboardEl.addEventListener("click", () => {
  if (mode === "edit") selectWidget(null);
});
widgetLabelEl.addEventListener("input", () => {
  const widget = dashboard.widgets.find(item => item.id === selectedId);
  if (!widget) return;
  widget.label = widgetLabelEl.value;
  saveDashboard();
  render();
});
widgetBindingEl.addEventListener("change", () => {
  const widget = dashboard.widgets.find(item => item.id === selectedId);
  if (!widget) return;
  widget.binding = widgetBindingEl.value;
  saveDashboard();
  render();
});

setMode("fly");
loadAircraftProfiles().then(() => {
  render();
  connect();
});
