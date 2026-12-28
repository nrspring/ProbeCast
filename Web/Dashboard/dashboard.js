"use strict";

const colors = ["#ffc078", "#77daca", "#a9baff", "#f6a8d2", "#d2de88", "#8ac4ff"];
const windowMs = 30 * 60 * 1000;
const ui = Object.fromEntries([
  "connection", "cook-title", "last-update", "interval", "probe-count", "no-probes", "probes",
  "probe-template", "ambient-toggle", "ambient-key", "legend", "chart", "no-chart", "stopwatch-label", "stopwatch-time", "lost-banner", "lost-title", "lost-detail"
].map(id => [id, document.getElementById(id)]));
const timeLabel = new Intl.DateTimeFormat(undefined, { hour: "numeric", minute: "2-digit", second: "2-digit" });
const minuteLabel = new Intl.DateTimeFormat(undefined, { hour: "numeric", minute: "2-digit" });
const cards = new Map();
const points = new Map();
const colorById = new Map();
let probes = [];
let sharedTargets = true;
let stopwatch = {elapsed: 0, running: false, startedAt: 0};
let hostTime = 0;
const silenceMs = 6000;
const retryMs = 2000;
const openedAt = Date.now();
let socket = null;
let retryTimer;
let attemptAt = 0;
let lastMessageAt = 0;
let chartDrawQueued = false;
let legendSignature = "";

function colorIndex(id) {
  return colorById.get(id) ?? 0;
}

function setConnection(state, label) {
  ui.connection.dataset.state = state;
  ui.connection.textContent = label;
}

function showFrame(frame, freshConnection) {
  if (freshConnection) points.clear();
  updateStopwatch(frame.stopwatch);
  if (!frame.time) return;
  hostTime = frame.time;
  probes = frame.probes;
  for (const probe of probes) colorById.set(probe.id, probe.color);
  sharedTargets = frame.sharedTargets;
  ui["cook-title"].textContent = frame.cookTitle || "Live cook";
  ui["last-update"].textContent = "Updated " + timeLabel.format(hostTime);
  ui.interval.textContent = frame.pollIntervalSeconds === 60 ? " · every minute" :
    " · every " + frame.pollIntervalSeconds + " s";

  const cutoff = hostTime - windowMs;
  for (const point of frame.samples) {
    if (!points.has(point.id)) points.set(point.id, []);
    const series = points.get(point.id);
    if (!series.length || series[series.length - 1].time < point.time) series.push(point);
  }

  for (const [id, series] of points) {
    const first = series.findIndex(point => point.time >= cutoff);
    if (first < 0) points.delete(id);
    else if (first > 0) series.splice(0, first);
  }

  renderProbes();
  updateLegend();
  queueChart();
}

// Runs locally between frames. Small network delays are ignored so the seconds tick evenly.
function updateStopwatch({elapsed, running}) {
  const startedAt = Date.now() - elapsed;
  if (!running || !stopwatch.running || Math.abs(startedAt - stopwatch.startedAt) > 700) stopwatch = {elapsed, running, startedAt};
  ui["stopwatch-label"].textContent = !running && elapsed > 0 ? "Stopwatch · paused" : "Stopwatch";
  showStopwatch();
}

function showStopwatch() {
  const total = Math.max(0, Math.floor((stopwatch.running ? Date.now() - stopwatch.startedAt : stopwatch.elapsed) / 1000));
  const pad = value => String(value).padStart(2, "0");
  const hours = Math.floor(total / 3600), minutes = Math.floor(total / 60) % 60;
  ui["stopwatch-time"].textContent = (hours ? hours + ":" + pad(minutes) : minutes) + ":" + pad(total % 60);
}

function renderProbes() {
  const ids = new Set(probes.map(probe => probe.id));
  for (const [id, card] of cards) {
    if (!ids.has(id)) {
      card.element.remove();
      cards.delete(id);
    }
  }

  for (const probe of probes) {
    let card = cards.get(probe.id);
    if (!card) {
      const element = ui["probe-template"].content.firstElementChild.cloneNode(true);
      element.classList.add("color-" + colorIndex(probe.id));
      card = {
        element,
        title: element.querySelector("h3"),
        state: element.querySelector(".probe-state"),
        drawing: element.querySelector(".probe-drawing"),
        foodTarget: element.querySelector('[data-target="food"]'),
        ambientTarget: element.querySelector('[data-target="ambient"]'),
        metrics: Object.fromEntries(Array.from(element.querySelectorAll("[data-field]"))
          .map(field => [field.dataset.field, field]))
      };
      cards.set(probe.id, card);
      ui.probes.append(element);
    }

    card.title.textContent = probe.name;
    card.element.dataset.stale = probe.stale ? "true" : "false";
    card.element.classList.toggle("weak", probe.weak);
    card.state.textContent = probe.weak ? "Weak signal" : probe.stale ? "Last seen " + timeLabel.format(probe.time) : "Receiving";
    showTarget(card.foodTarget, probe.foodTarget, probe.foodStatus);
    showTarget(card.ambientTarget, probe.ambientTarget, probe.ambientStatus);
    const values = {
      food: temperature(probe.food),
      ambient: temperature(probe.ambient),
      battery: "Battery " + (probe.battery === null ? "—" : probe.battery + "%"),
      electronics: "Electronics " + temperature(probe.electronics),
      signal: "Signal " + probe.signal + " dBm"
    };
    probe.tips.forEach((value, index) => { values["tip" + (index + 1)] = temperature(value); });
    card.drawing.hidden = !probe.tips.some(Number.isFinite);
    for (const [field, value] of Object.entries(values)) card.metrics[field].textContent = value;
  }

  ui["no-probes"].hidden = probes.length > 0;
  const live = probes.filter(probe => !probe.stale).length;
  ui["probe-count"].textContent = probes.length ? " · " + live + (live === 1 ? " probe live" : " probes live") : "";
}

function showTarget(element, text, status) {
  element.hidden = !text;
  element.textContent = text || "";
  element.dataset.status = status || "";
}

function targetBands(showAmbient) {
  const bands = [];
  for (const probe of sharedTargets ? probes.slice(0, 1) : probes) {
    const color = sharedTargets ? "#aab6c8" : colors[colorIndex(probe.id)];
    bands.push({name: "Internal", color, ...probe.targets.internal});
    if (showAmbient) bands.push({name: "Ambient", color, ...probe.targets.ambient});
  }
  return bands;
}

function drawTarget(ctx, band, box, y, labels) {
  ctx.strokeStyle = ctx.fillStyle = band.color;
  ctx.lineWidth = 1;
  if (Number.isFinite(band.low) && Number.isFinite(band.high)) {
    ctx.globalAlpha = .11;
    ctx.fillRect(box.left, y(band.high), box.right - box.left, y(band.low) - y(band.high));
    ctx.globalAlpha = 1;
  }
  const ambient = band.name === "Ambient";
  ctx.textAlign = ambient ? "right" : "left";
  for (const edge of ["low", "high"]) {
    const value = band[edge];
    if (!Number.isFinite(value)) continue;
    ctx.setLineDash(ambient ? [4, 4] : []);
    line(ctx, box.left, y(value), box.right, y(value));
    const labelY = y(value) + (edge === "high" ? -8 : 9);
    if (labels.some(label => label.ambient === ambient && Math.abs(label.y - labelY) < 13)) continue;
    labels.push({ambient, y: labelY});
    ctx.fillText(band.name + " " + edge + " " + value + "°", ambient ? box.right - 6 : box.left + 6, labelY);
  }
  ctx.setLineDash([]);
}

function temperature(value) {
  return Number.isFinite(value) ? value.toFixed(1) + "°" : "—";
}

function updateLegend() {
  const entries = probes.filter(probe => points.has(probe.id));
  const signature = JSON.stringify(entries.map(probe => [probe.id, probe.name]));
  if (legendSignature === signature) return;
  legendSignature = signature;
  ui.legend.replaceChildren(...entries.map(probe => {
    const item = document.createElement("li");
    item.classList.add("color-" + colorIndex(probe.id));
    item.textContent = probe.name;
    return item;
  }));
}

function queueChart() {
  if (chartDrawQueued) return;
  chartDrawQueued = true;
  requestAnimationFrame(() => {
    chartDrawQueued = false;
    drawChart();
  });
}

function drawChart() {
  const canvas = ui.chart;
  const {width, height} = canvas.getBoundingClientRect();
  if (width < 70 || height < 55) return;
  const dpi = window.devicePixelRatio || 1;
  const pixelWidth = Math.round(width * dpi);
  const pixelHeight = Math.round(height * dpi);
  if (canvas.width !== pixelWidth) canvas.width = pixelWidth;
  if (canvas.height !== pixelHeight) canvas.height = pixelHeight;
  const ctx = canvas.getContext("2d");
  if (!ctx) return;
  ctx.setTransform(dpi, 0, 0, dpi, 0, 0);
  ctx.clearRect(0, 0, width, height);

  const showAmbient = ui["ambient-toggle"].checked;
  ui["ambient-key"].hidden = !showAmbient;
  const channels = showAmbient ? ["food", "ambient"] : ["food"];
  const box = {left: 41, right: width - 11, top: 12, bottom: height - 31};
  let min = Infinity, max = -Infinity, first = Infinity;
  for (const series of points.values()) {
    for (const point of series) {
      for (const channel of channels) {
        const value = point[channel];
        if (!Number.isFinite(value)) continue;
        min = Math.min(min, value);
        max = Math.max(max, value);
        first = Math.min(first, point.time);
      }
    }
  }

  const hasData = Number.isFinite(first);
  const bands = targetBands(showAmbient);
  if (hasData) {
    for (const value of bands.flatMap(band => [band.low, band.high]).filter(Number.isFinite)) {
      min = Math.min(min, value);
      max = Math.max(max, value);
    }
  }
  ui["no-chart"].hidden = hasData;
  let bottom = 0, top = 300, step = 75;
  if (hasData) {
    const rough = Math.max(25, max - min + 12) / 5;
    const order = 10 ** Math.floor(Math.log10(rough));
    const multiplier = [1, 2, 5, 10].find(value => rough <= value * order);
    step = order * multiplier;
    bottom = Math.floor((min - step * .4) / step) * step;
    top = Math.ceil((max + step * .4) / step) * step;
  }

  const y = value => box.bottom - (value - bottom) / (top - bottom) * (box.bottom - box.top);
  ctx.font = "11px 'Segoe UI', system-ui, sans-serif";
  ctx.textBaseline = "middle";
  ctx.fillStyle = "#aab6c8";
  ctx.strokeStyle = "#212b3a";
  ctx.lineWidth = 1;

  for (let value = bottom; value <= top; value += step) {
    const position = y(value);
    line(ctx, box.left, position, box.right, position);
    ctx.textAlign = "right";
    ctx.fillText(value + "°", box.left - 7, position);
  }

  if (!hasData) return;

  const start = Math.max(hostTime - windowMs, Math.min(first, hostTime - 60_000));
  const span = Math.max(1, hostTime - start);
  const x = time => box.left + (time - start) / span * (box.right - box.left);
  const ticks = Math.max(2, Math.min(7, Math.floor(width / 100)));
  const format = span < 4 * 60_000 ? timeLabel : minuteLabel;
  ctx.textAlign = "center";
  for (let index = 0; index <= ticks; index++) {
    const time = start + span * index / ticks;
    const position = x(time);
    const label = format.format(time);
    const half = ctx.measureText(label).width / 2;
    ctx.fillText(label, Math.max(half, Math.min(width - half, position)), box.bottom + 15);
  }

  ctx.save();
  ctx.beginPath();
  ctx.rect(box.left, box.top, box.right - box.left, box.bottom - box.top);
  ctx.clip();
  const labels = [];
  for (const band of bands) drawTarget(ctx, band, box, y, labels);
  for (const [id, series] of points) {
    for (const channel of channels) drawSeries(ctx, series, channel, colors[colorIndex(id)], x, y);
  }
  ctx.restore();
}

function line(ctx, x1, y1, x2, y2) {
  ctx.beginPath();
  ctx.moveTo(x1, y1);
  ctx.lineTo(x2, y2);
  ctx.stroke();
}

function drawSeries(ctx, series, channel, color, x, y) {
  ctx.strokeStyle = color;
  ctx.fillStyle = color;
  ctx.lineWidth = channel === "ambient" ? 1.4 : 2.2;
  ctx.setLineDash(channel === "ambient" ? [4, 4] : []);
  ctx.beginPath();
  let previous = null;
  const markers = [];
  for (const point of series) {
    const value = point[channel];
    if (!Number.isFinite(value)) {
      previous = null;
      continue;
    }

    const gap = previous && point.time - previous.time >
      Math.max(45, 1.5 * Math.max(point.interval, previous.interval)) * 1000;
    const px = x(point.time);
    const py = y(value);
    if (!previous || gap) {
      ctx.moveTo(px, py);
      markers.push([px, py]);
    } else {
      ctx.lineTo(px, py);
    }
    previous = point;
  }
  ctx.stroke();

  for (const [px, py] of markers) {
    ctx.beginPath();
    ctx.arc(px, py, 2.3, 0, Math.PI * 2);
    ctx.fill();
  }
  ctx.setLineDash([]);
}

function connect() {
  clearTimeout(retryTimer);
  const url = new URL("/live", window.location.href);
  url.protocol = url.protocol === "https:" ? "wss:" : "ws:";
  const current = socket = new WebSocket(url);
  attemptAt = Date.now();
  let firstMessage = true;

  current.addEventListener("message", event => {
    if (socket !== current) return;
    lastMessageAt = Date.now();
    showFrame(JSON.parse(event.data), firstMessage);
    firstMessage = false;
    updateConnection();
  });
  current.addEventListener("close", () => {
    if (socket === current) dropSocket();
  });
}

function dropSocket() {
  const old = socket;
  socket = null;
  old?.close();
  clearTimeout(retryTimer);
  retryTimer = setTimeout(connect, retryMs);
  updateConnection();
}

// A phone can lose Wi-Fi without the browser closing the socket, so silence counts as a lost connection.
// The laptop sends a frame every second.
function checkConnection() {
  if (socket && Date.now() - Math.max(lastMessageAt, attemptAt) > silenceMs) dropSocket();
  else updateConnection();
}

function updateConnection() {
  const now = Date.now();
  const live = socket && lastMessageAt >= attemptAt && now - lastMessageAt <= silenceMs;
  const lost = !live && (lastMessageAt > 0 || now - openedAt > silenceMs);
  setConnection(live ? "live" : lost ? "lost" : "waiting", live ? "Connected" : lost ? "Disconnected" : "Connecting");
  document.body.classList.toggle("lost", lost);
  document.title = lost ? "⚠ Disconnected · ProbeCast" : "ProbeCast";
  ui["lost-banner"].hidden = !lost;
  // Announce the loss once. The running timer sits outside the alert region.
  const title = !lost ? "" : lastMessageAt ? "Connection lost. These readings are old." : "Can't reach the laptop.";
  if (ui["lost-title"].textContent !== title) ui["lost-title"].textContent = title;
  if (lost) ui["lost-detail"].textContent = (lastMessageAt ? "Last update " + elapsed(now - lastMessageAt) + " ago. " : "") +
    "Reconnecting… Check that ProbeCast is running and this device is on the same Wi-Fi.";
}

function elapsed(ms) {
  const seconds = Math.round(ms / 1000);
  if (seconds < 60) return seconds + " s";
  const minutes = Math.floor(seconds / 60);
  return minutes < 60 ? minutes + " min " + seconds % 60 + " s" : Math.floor(minutes / 60) + " h " + minutes % 60 + " min";
}

// Reconnect right away when the phone wakes or rejoins the network.
function reconnectNow() {
  if (document.visibilityState !== "visible") return;
  if (!socket) connect();
  else checkConnection();
}

document.addEventListener("visibilitychange", reconnectNow);
window.addEventListener("online", reconnectNow);
setInterval(checkConnection, 1000);
setInterval(showStopwatch, 200);
ui["ambient-toggle"].addEventListener("change", queueChart);
new ResizeObserver(queueChart).observe(ui.chart);
connect();
