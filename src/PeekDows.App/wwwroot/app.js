"use strict";

// Pure UI state: snapshot = last truth from C#, draft = editable copy.
const EDITABLE_KEYS = [
  "enabled", "autoArrange", "animate", "directionalFocus", "startWithWindows",
  "allowRepositionMaximized", "preset", "arrangeOnStartup",
  "showTrayNotifications", "thresholdPx",
  "ignoredProcesses", "ignoredClasses", "hotkeys", "appRules",
  "focusHintMode", "overlayShowIcons",
  "soundEnabled", "soundName", "soundAutoOffMinutes", "layoutMode", "customZones",
];

const state = { snapshot: null, draft: null, dirty: false };
let deferredSnapshot = null;
let runtimeStatus = null;
let pendingSave = null;
let nextSaveId = 0;
let reportedDirty = false;
let savedTimer;
const connected = !!window.chrome?.webview?.postMessage;

// User-imported sounds are refreshed independently from setting edits.
let userSounds = [];

// Read-only Windows rows, independent of the settings draft.
let windowsRows = null;
let windowsRequested = false;
let windowsFailed = false;

const $ = (id) => document.getElementById(id);
const post = (msg) => {
  if (window.chrome?.webview?.postMessage) window.chrome.webview.postMessage(msg);
};

function pick(snapshot) {
  const out = {};
  for (const k of EDITABLE_KEYS) {
    const v = snapshot[k];
    if (Array.isArray(v)) out[k] = [...v];
    else if (v !== null && typeof v === "object") out[k] = { ...v };
    else out[k] = v;
  }
  return out;
}

function differs(left, right) {
  return JSON.stringify(left) !== JSON.stringify(right);
}

// ---------- incoming messages ----------
window.chrome?.webview?.addEventListener("message", (event) => {
  const msg = event.data;
  if (!msg || typeof msg.type !== "string") return;

  if (msg.type === "settings" || msg.type === "externalChange") onExternalChange(msg.data);
  else if (msg.type === "applied") onApplied(msg);
  else if (msg.type === "runtimeStatus") updateRuntimeStatus(msg.data);
  else if (msg.type === "soundFile") onSoundFile(msg);
  else if (msg.type === "soundError") onSoundError(msg.operation);
  else if (msg.type === "error") {
    if (msg.code === "invalid-request-id" && pendingSave) {
      onApplied({ requestId: pendingSave.id, ok: false });
    } else if (msg.code?.startsWith("windows-")) {
      windowsRequested = false;
      windowsFailed = true;
      $("windowsEmpty").hidden = false;
      $("windowsEmpty").textContent = "Unable to load windows. Try Refresh.";
      renderIgnoredSearch();
    }
  }
  else if (msg.type === "windows") {
    windowsRequested = false;
    windowsFailed = false;
    windowsRows = msg.data ?? [];
    renderWindowsRows();
    renderIgnoredSearch();
  }
});

function adoptSnapshot(data, lateValues = {}, lateHotkeys = {}, runtime = data.runtime) {
  const refreshWindows = data !== state.snapshot &&
    (windowsRows !== null || windowsRequested || $("page-windows").classList.contains("active"));
  deferredSnapshot = null;
  $("externalBanner").hidden = true;
  state.snapshot = data;
  // Preference defaults on both copies: keeps dirty tracking exact even if an older
  // bridge ever omits this key (undefined vs default would read as dirty).
  state.snapshot.focusHintMode ??= "Overlay";
  state.snapshot.layoutMode ??= "Grid";
  state.snapshot.appRules ??= [];
  state.snapshot.customZones ??= { widthPercent: 60, splitSecondary: false, heightPercent: 50 };
  state.snapshot.overlayShowIcons ??= true;
  state.snapshot.soundName ??= "chime-soft";
  state.snapshot.soundAutoOffMinutes ??= 0;
  state.snapshot.ignoredProcesses ??= [];
  state.snapshot.ignoredClasses ??= [];
  state.snapshot.hotkeys ??= {};
  userSounds = data.userSounds ?? [];
  state.draft = pick(data);
  Object.assign(state.draft, lateValues);
  Object.assign(state.draft.hotkeys, lateHotkeys);
  updateRuntimeStatus(runtime);
  setControlsFrom(state.draft);
  syncDirty();
  $("versionLine").textContent = data.appVersion ? `v${data.appVersion} · settings schema v${data.version}` : "Preview only";
  renderPresetSelection(state.draft.preset);
  renderPreview(state.draft.preset, state.draft.layoutMode);
  renderLayoutModeSelection(state.draft.layoutMode);
  renderAppRules();
  renderWindowsRows();
  syncFocusPreview();
  renderHintModeSelection(state.draft.focusHintMode);
  renderSoundSelection(state.draft.soundName);
  renderUserSounds();
  if (refreshWindows) requestWindows();
}

function onSoundFile(msg) {
  if (!Array.isArray(msg.userSounds)) return;
  $("soundError").hidden = true;
  userSounds = msg.userSounds;
  const deleted = typeof msg.deletedName === "string" && typeof msg.soundName === "string";
  for (const snapshot of [state.snapshot, deferredSnapshot]) {
    if (!snapshot) continue;
    snapshot.userSounds = userSounds;
    if (deleted) snapshot.soundName = msg.soundName;
  }
  if (deleted && state.draft) {
    if (state.draft.soundName?.toLowerCase() === msg.deletedName.toLowerCase())
      state.draft.soundName = msg.soundName;
    renderSoundSelection(state.draft.soundName);
    syncDirty();
  }
  renderUserSounds();
}

function onSoundError(operation) {
  const message = $("soundError");
  message.textContent = operation === "delete"
    ? "Could not delete the sound. See the log for details."
    : "Could not add the sound. Choose an MP3 or WAV up to 5 MB, or see the log for details.";
  message.hidden = false;
}

function onExternalChange(data) {
  if (state.dirty || pendingSave) {
    updateRuntimeStatus(data.runtime);
    deferredSnapshot = data;
    $("externalBanner").hidden = false;
  } else {
    $("externalBanner").hidden = true;
    adoptSnapshot(data);
  }
}

function updateRuntimeStatus(runtime) {
  if (!runtime) return;
  runtimeStatus = runtime;
  const enabled = isRuntimeEnabled();
  $("statusFoot").textContent = !enabled ? "Disabled" :
    runtime.isPaused ? runtime.pauseDescription ?? "Paused" : "Running";
  $("statusFoot").parentElement.classList.toggle("inactive", !enabled || !!runtime.isPaused);
  $("pauseDuration").disabled = !enabled;
  $("pauseDuration").hidden = enabled && runtime.isPaused;
  $("pauseFor").hidden = enabled && runtime.isPaused;
  $("pauseFor").disabled = !enabled;
  $("resume").hidden = !enabled || !runtime.isPaused;
  syncLayoutActions();
}

function isRuntimeEnabled() {
  return runtimeStatus?.enabled ?? state.snapshot?.enabled ?? false;
}

function syncLayoutActions() {
  const locked = state.dirty || !!pendingSave || !state.snapshot || !connected;
  for (const id of ["editLayoutProfiles", "importLayout", "exportLayout"]) $(id).disabled = locked;
  const unavailable = !!runtimeStatus?.isPaused || !isRuntimeEnabled();
  $("previewArrange").disabled = locked || unavailable;
  $("cycleZoneWindow").disabled = locked || unavailable;
  const reason = !connected ? "Open PeekDows Settings to apply changes." :
    locked ? "Save or discard changes first." : unavailable ? "Enable or resume PeekDows first." : "";
  for (const id of ["previewArrange", "cycleZoneWindow", "editLayoutProfiles", "importLayout", "exportLayout"])
    $(id).title = $(id).disabled ? reason : "";
  $("layoutNote").textContent = reason;
}

function onApplied(msg) {
  if (!pendingSave || msg.requestId !== pendingSave.id) return;
  const sentDraft = pendingSave.draft;
  pendingSave = null;
  if (!msg.ok || !msg.data) {
    syncDirty();
    const messages = {
      "hotkey-conflict": "Shortcut already in use. Choose another hotkey.",
      "bad-gesture": "Unsupported shortcut. Try another key.",
      "sound-unavailable": "Sound unavailable. Choose another sound.",
      "startup-update-failed": "Could not update the Windows startup shortcut.",
      "invalid-zones": "Set zone sizes between 20% and 80%."
    };
    $("unsaved").classList.add("error");
    $("unsaved").textContent = messages[msg.error] ?? "Save failed. Your edits are still here.";
    $("unsaved").style.visibility = "visible";
    return;
  }
  const lateValues = Object.fromEntries(EDITABLE_KEYS
    .filter(key => key !== "hotkeys" && differs(state.draft[key], sentDraft[key]))
    .map(key => [key, state.draft[key]]));
  const lateHotkeys = Object.fromEntries(Object.entries(state.draft.hotkeys ?? {})
    .filter(([name, gesture]) => gesture !== sentDraft.hotkeys?.[name]));
  adoptSnapshot(msg.data, lateValues, lateHotkeys);
  const saved = $("savedMsg");
  clearTimeout(savedTimer);
  if (!state.dirty) saved.classList.add("show");
  savedTimer = setTimeout(() => saved.classList.remove("show"), 2200);
}

// ---------- control sync ----------
function setControlsFrom(data) {
  for (const el of document.querySelectorAll("input[type=checkbox][data-key]")) {
    el.checked = !!data[el.dataset.key];
  }
  $("threshold").value = data.thresholdPx;
  renderSoundDuration(data.soundAutoOffMinutes);
  renderIgnoredList();
  renderIgnoredSearch();
  const ic = $("ignoredClasses");
  if (ic) ic.value = (data.ignoredClasses ?? []).join("\n");
  const hk = data.hotkeys ?? {};
  for (const btn of document.querySelectorAll("button[data-hotkey]")) {
    if (hotkeyCapture?.button === btn) continue;
    const name = btn.dataset.hotkey;
    if (hk[name]) btn.textContent = hk[name];
  }
  // Window titles come from requestWindows only.
}

// ---------- dirty tracking ----------
function syncDirty() {
  state.dirty = !!state.snapshot && differs(state.draft, pick(state.snapshot));
  const busy = pendingSave !== null;
  if (!busy && !state.dirty && deferredSnapshot) {
    adoptSnapshot(deferredSnapshot, {}, {}, runtimeStatus);
    return;
  }
  const dirtyForClose = state.dirty || busy;
  if (dirtyForClose !== reportedDirty) {
    reportedDirty = dirtyForClose;
    post({ type: "dirtyChanged", value: dirtyForClose });
  }
  $("saveBtn").disabled = busy || !state.dirty || !connected;
  $("saveBtn").textContent = busy ? "Saving…" : "Save changes";
  $("cancelBtn").disabled = busy || !state.dirty;
  $("unsaved").classList.remove("error");
  const willArrange = state.draft && !runtimeStatus?.isPaused && state.draft.enabled &&
    (state.snapshot.layoutMode !== state.draft.layoutMode || state.snapshot.preset !== state.draft.preset ||
     (state.draft.layoutMode === "Custom" && differs(state.draft.customZones, state.snapshot.customZones)));
  $("unsaved").textContent = busy ? "Saving…" : !state.dirty ? "" :
    willArrange ? "Saving will rearrange windows." : "Unsaved changes";
  $("unsaved").style.visibility = "visible";
  if (dirtyForClose) $("savedMsg").classList.remove("show");
  syncFocusPreview();
  syncLayoutActions();
}

// ---------- control bindings ----------
for (const el of document.querySelectorAll("input[type=checkbox][data-key]")) {
  el.addEventListener("change", () => {
    if (!state.draft) return;
    state.draft[el.dataset.key] = el.checked;
    syncDirty();
  });
}

const threshold = $("threshold");
threshold.addEventListener("input", () => {
  if (!state.draft) return;
  state.draft.thresholdPx = parseInt(threshold.value, 10);
  syncDirty();
});

function syncFocusPreview() {
  if (!state.draft) return;
  const { thresholdPx = 50, directionalFocus, focusHintMode } = state.draft;
  $("thresholdValue").textContent = `${thresholdPx} px`;
  $("gestureDemo").style.setProperty?.("--distance", `${12 + thresholdPx / 7}%`);
  $("threshold").disabled = !directionalFocus;
  for (const btn of document.querySelectorAll("#hintmode .seg")) btn.disabled = !directionalFocus;
  for (const el of document.querySelectorAll('input[data-key="overlayShowIcons"]'))
    el.disabled = !directionalFocus || focusHintMode === "Off";
}

// ---------- ignored classes (one entry per line, cleaned C#-side on Save) ----------
for (const id of ["ignoredClasses"]) {
  const ta = $(id);
  if (!ta) continue;
  ta.addEventListener("input", () => {
    if (!state.draft) return;
    state.draft[id] = ta.value.split("\n");
    syncDirty();
  });
}

// ---------- ignored apps (search + check to ignore, uncheck asks to confirm) ----------
// Source of truth is state.draft.ignoredProcesses (persisted to settings.json on
// Save), independent from the transient windowsRows cache: entries survive app
// and PeekDows restarts. Arrays are always REPLACED (never mutated in place) so
// pick()'s copies keep dirty tracking exact.
const BUILTIN_PROCESSES = new Set([
  "searchhost.exe", "startmenuexperiencehost.exe", "shellexperiencehost.exe",
  "textinputhost.exe", "lockapp.exe",
]);

const sameProc = (a, b) => String(a).toLowerCase() === String(b).toLowerCase();

function isIgnoredInList(proc) {
  return (state.draft?.ignoredProcesses ?? []).some((p) => sameProc(p, proc));
}

function isIgnoreRule(rule, proc) {
  return ruleProcess(rule.process) === ruleProcess(proc) && String(rule.action).trim().toLowerCase() === "ignore";
}

function ruleProcess(proc) {
  return String(proc ?? "").trim().toLowerCase().replace(/\.exe$/, "").trim();
}

function isIgnoredByGlobalRule(proc) {
  return (state.draft?.appRules ?? []).some(rule => isIgnoreRule(rule, proc));
}

function isIgnored(proc) {
  return isIgnoredInList(proc) || isIgnoredByGlobalRule(proc);
}

function addIgnored(proc) {
  if (!state.draft || !proc || isIgnoredInList(proc)) return;
  state.draft.ignoredProcesses = [...(state.draft.ignoredProcesses ?? []), proc];
  syncDirty();
  renderIgnoredList();
  renderIgnoredSearch();
  renderWindowsRows();
}

let pendingUnignore = null; // { proc } while the confirm modal is open

function askUnignore(proc, trigger, removeGlobalRule = true) {
  pendingUnignore = { proc, trigger, removeGlobalRule };
  $("unignoreName").textContent = proc;
  $("settings").inert = true;
  $("unignoreModalBack").hidden = false;
  $("unignoreCancel").focus();
}

function closeUnignoreModal(restoreFocus = true) {
  const trigger = pendingUnignore?.trigger;
  pendingUnignore = null;
  $("settings").inert = false;
  $("unignoreModalBack").hidden = true;
  if (restoreFocus && trigger) {
    if (trigger.type === "checkbox") trigger.checked = true;
    const control = (trigger.id && $(trigger.id)) || trigger;
    if (control.isConnected === false) $("ignoredSearch").focus();
    else control.focus();
  }
}

function onIgnoredCheck(proc, checkbox) {
  if (!state.draft) return;
  if (checkbox.checked) addIgnored(proc);
  else {
    // Keep the box visually unchecked under the modal; Cancel re-renders it checked.
    askUnignore(proc, checkbox);
  }
}

function checkRow(proc, sub, checked) {
  const row = document.createElement("label");
  row.className = "checkrow";
  const box = document.createElement("input");
  box.type = "checkbox";
  box.checked = checked;
  box.addEventListener("change", () => onIgnoredCheck(proc, box));
  const txt = document.createElement("span");
  txt.className = "txt";
  txt.textContent = proc;
  row.append(box, txt);
  if (sub) {
    const s = document.createElement("span");
    s.className = "sub";
    s.textContent = sub;
    row.append(s);
  }
  return row;
}

function renderIgnoredList() {
  const box = $("ignoredList");
  if (!box || !state.draft) return;
  box.innerHTML = "";
  const list = state.draft.ignoredProcesses ?? [];
  if (list.length === 0) {
    box.innerHTML = '<div class="empty">No ignored apps yet. Search above to add one.</div>';
    return;
  }
  for (const name of [...list].sort((a, b) => String(a).localeCompare(String(b)))) {
    box.append(checkRow(name, null, true));
  }
}

function renderIgnoredSearch() {
  const input = $("ignoredSearch");
  const box = $("ignoredSearchResults");
  if (!input || !box) return;
  box.innerHTML = "";
  const q = input.value.trim().toLowerCase();
  if (!q) return;
  if (windowsFailed) {
    box.innerHTML = '<div class="empty">Could not read open windows. Try Refresh.</div>';
    return;
  }
  if (windowsRows === null) {
    box.innerHTML = '<div class="empty">Loading open windows…</div>';
    return;
  }
  const seen = new Set();
  const matches = [];
  for (const w of windowsRows) {
    const proc = String(w.process ?? "");
    const key = proc.toLowerCase();
    if (!proc || seen.has(key) || BUILTIN_PROCESSES.has(key)) continue;
    if (!key.includes(q) && !String(w.title ?? "").toLowerCase().includes(q)) continue;
    seen.add(key);
    matches.push({ process: proc, title: w.title });
  }
  if (matches.length === 0) {
    box.innerHTML = '<div class="empty">No running app matches — it will be searchable once open.</div>';
    return;
  }
  for (const m of matches.slice(0, 30)) {
    box.append(checkRow(m.process, m.title, isIgnored(m.process)));
  }
}

const ignoredSearch = $("ignoredSearch");
if (ignoredSearch) {
  ignoredSearch.addEventListener("input", () => {
    if (ignoredSearch.value.trim() && windowsRows === null && !windowsRequested) requestWindows();
    renderIgnoredSearch();
  });
  ignoredSearch.addEventListener("focus", () => {
    if (windowsRows === null) requestWindows();
  });
}

const unignoreConfirm = $("unignoreConfirm");
if (unignoreConfirm) unignoreConfirm.addEventListener("click", () => {
  if (pendingUnignore && state.draft) {
    const proc = pendingUnignore.proc;
    state.draft.ignoredProcesses =
      (state.draft.ignoredProcesses ?? []).filter((p) => !sameProc(p, proc));
    if (pendingUnignore.removeGlobalRule) {
      state.draft.appRules = (state.draft.appRules ?? []).filter(rule => !isIgnoreRule(rule, proc));
    }
    syncDirty();
    renderIgnoredList();
    renderIgnoredSearch();
    renderAppRules();
    renderWindowsRows();
  }
  closeUnignoreModal();
});
const unignoreCancel = $("unignoreCancel");
if (unignoreCancel) unignoreCancel.addEventListener("click", () => closeUnignoreModal());
const unignoreBack = $("unignoreModalBack");
if (unignoreBack) unignoreBack.addEventListener("click", (e) => {
  if (e.target === unignoreBack) closeUnignoreModal();
});
if (unignoreBack) unignoreBack.addEventListener("keydown", (e) => {
  if (e.key === "Escape") closeUnignoreModal();
  if (e.key === "Tab") {
    e.preventDefault();
    (document.activeElement === unignoreCancel ? unignoreConfirm : unignoreCancel).focus();
  }
});

// ---------- hotkeys ----------
const MODIFIER_KEYS = new Set(["Control", "Alt", "Shift", "Meta", "AltGraph"]);
let hotkeyCapture = null;

function gestureModifiers(e) {
  const parts = [];
  if (e.ctrlKey) parts.push("Ctrl");
  if (e.altKey) parts.push("Alt");
  if (e.shiftKey) parts.push("Shift");
  if (e.metaKey) parts.push("Win");
  return parts;
}

function buildGesture(e) {
  const parts = gestureModifiers(e);
  if (!parts.length || e.isComposing || e.location === 3 || e.getModifierState?.("AltGraph")) return null;
  const k = e.key;
  let last;
  if (k === " " || k === "Spacebar") last = "Space";
  else if (/^(?:[a-z0-9]|F(?:[1-9]|1[0-2]))$/i.test(k ?? "")) last = k.toUpperCase();
  else if (/^Digit[0-9]$/.test(e.code ?? "")) last = e.code.at(-1);
  else return null;
  parts.push(last);
  return parts.join("+");
}

function stopHotkeyCapture() {
  if (!hotkeyCapture) return;
  const { button, previous } = hotkeyCapture;
  hotkeyCapture = null;
  button.textContent = state.draft?.hotkeys?.[button.dataset.hotkey] ?? previous;
  button.setAttribute("aria-pressed", "false");
  $("hotkeyCaptureHint").hidden = true;
}

function beginHotkeyCapture(button) {
  if (!state.draft) return;
  stopHotkeyCapture();
  hotkeyCapture = { button, previous: button.textContent };
  button.setAttribute("aria-pressed", "true");
  button.textContent = "Press keys…";
  $("hotkeyCaptureHint").textContent = "Hold Ctrl, Alt, Shift or Win, then press a letter, digit, Space or F1–F12. Esc cancels.";
  $("hotkeyCaptureHint").hidden = false;
}

window.addEventListener("keydown", (e) => {
  if (!hotkeyCapture) return;
  if (e.key === "Tab") { stopHotkeyCapture(); return; }
  e.preventDefault();
  e.stopPropagation();
  if (e.key === "Escape") { stopHotkeyCapture(); return; }
  if (e.repeat) return;
  const { button } = hotkeyCapture;
  if (MODIFIER_KEYS.has(e.key)) {
    button.textContent = [...gestureModifiers(e), "…"].join("+");
    return;
  }
  const gesture = buildGesture(e);
  if (!gesture) {
    $("hotkeyCaptureHint").textContent = "Use a modifier with a letter, digit, Space or F1–F12. Esc cancels.";
    return;
  }
  state.draft.hotkeys ??= {};
  state.draft.hotkeys[button.dataset.hotkey] = gesture;
  stopHotkeyCapture();
  syncDirty();
}, true);
window.addEventListener("blur", stopHotkeyCapture);

for (const btn of document.querySelectorAll("button[data-hotkey]")) {
  btn.addEventListener("click", () => beginHotkeyCapture(btn));
  btn.addEventListener("blur", () => {
    if (hotkeyCapture?.button === btn) stopHotkeyCapture();
  });
}

const hotkeysReset = $("hotkeysReset");
if (hotkeysReset) {
  hotkeysReset.addEventListener("click", () => {
    if (!state.draft) return;
    stopHotkeyCapture();
    state.draft.hotkeys ??= {};
    state.draft.hotkeys.arrangeNow = "Ctrl+Alt+Space";
    state.draft.hotkeys.pauseResume = "Ctrl+Alt+P";
    for (const btn of document.querySelectorAll("button[data-hotkey]")) {
      const v = state.draft.hotkeys[btn.dataset.hotkey];
      if (v) btn.textContent = v;
    }
    syncDirty();
  });
}

// ---------- windows snapshot (read-only + "copy process to draft") ----------
function requestWindows() {
  if (windowsRequested || !connected) return;
  windowsRequested = true;
  windowsFailed = false;
  post({ type: "requestWindows" });
}

function renderWindowsRows() {
  const filterEl = $("windowsFilter");
  const q = ((filterEl && filterEl.value) || "").toLowerCase();
  const tb = document.querySelector("#windowsTable tbody");
  if (!tb) return;
  tb.innerHTML = "";
  const occupied = collectPinnedSlots();
  for (const w of windowsRows ?? []) {
    if (q && !((w.title + " " + w.process).toLowerCase().includes(q))) continue;
    const tr = document.createElement("tr");
    const tdT = document.createElement("td"); tdT.textContent = w.title;
    const tdP = document.createElement("td"); tdP.textContent = w.process;
    const tdE = document.createElement("td");
    tdE.textContent = windowEligibilityLabel(w);
    const tdB = document.createElement("td");
    tdB.append(renderIgnoreButton(w));
    const tdPin = document.createElement("td");
    if (w.process && !BUILTIN_PROCESSES.has(String(w.process).toLowerCase()) && w.reason !== "system")
      tdPin.append(renderPinMap(w.process, occupied, w.hwnd));
    tr.append(tdT, tdP, tdE, tdPin, tdB);
    tb.appendChild(tr);
  }
  $("windowsEmpty").hidden = tb.children.length > 0;
  $("windowsEmpty").textContent = q ? "No matching windows." :
    windowsRows ? "No windows found. Open an app and refresh." : "Looking for windows…";
}

function isWindowProcessIgnored(w) {
  return isIgnoredInList(w.process) || (!w.hasProfileRule && isIgnoredByGlobalRule(w.process));
}

function windowEligibilityLabel(w) {
  if (w.reason === "system") return w.reason;
  if (isWindowProcessIgnored(w)) return "Ignored";
  if (w.reason === "ignored-by-profile") return "Ignored by display profile";
  if (w.reason === "ignored-by-rule" ||
      (w.reason === "ignored-process" && !BUILTIN_PROCESSES.has(String(w.process).toLowerCase())))
    return "Check after Save";
  if (w.reason === "maximized") return "Maximized";
  if (w.reason === "monitor-unavailable") return "Display unavailable";
  return w.eligible ? "Yes" : w.reason || "No";
}

function renderIgnoreButton(w) {
  const locked = !w.process || BUILTIN_PROCESSES.has(String(w.process).toLowerCase()) || w.reason === "system";
  const ignored = locked ? !!w.process : isWindowProcessIgnored(w);
  const button = document.createElement("button");
  if (w.hwnd) button.id = `ignore-${w.hwnd}`;
  button.className = "btn ignore-toggle";
  button.disabled = locked;
  button.textContent = locked ? (ignored ? "System" : "—") : ignored ? "Ignored ↶" : "Ignore";
  button.title = locked ? "Protected or unavailable process" :
    ignored ? "Stop ignoring this process" : "Ignore this process";
  button.setAttribute("aria-label", `${button.title}: ${w.process}`);
  button.setAttribute("aria-pressed", String(ignored));
  button.addEventListener("click", () => {
    if (locked) return;
    if (isWindowProcessIgnored(w)) askUnignore(w.process, button, !w.hasProfileRule);
    else addIgnored(w.process);
  });
  return button;
}

// ---------- per-app rules (pin to a Grid slot; arrays REPLACED, never mutated) ----------
const sameRuleProcess = (a, b) => ruleProcess(a) === ruleProcess(b);
const PIN_SLOTS = ["A", "B", "C", "D", "E", "F", "G", "H"];
const PIN_MAP_ORDER = ["A", "E", "C", "H", "Off", "G", "D", "F", "B"];

function collectPinnedSlots() {
  const occupied = new Map();
  for (const rule of state.draft?.appRules ?? []) {
    const slot = String(rule.slot ?? "").toUpperCase();
    if (String(rule.action).toLowerCase() !== "pin" || !PIN_SLOTS.includes(slot)) continue;
    if (!occupied.has(slot)) occupied.set(slot, []);
    occupied.get(slot).push(rule.process);
  }
  return occupied;
}

function renderPinMap(proc, occupied, hwnd) {
  const map = document.createElement("div");
  map.className = "pin-map";
  const grid = document.createElement("div");
  grid.className = "pin-grid";
  grid.setAttribute("role", "group");
  grid.setAttribute("aria-label", `Grid pin for ${proc}`);
  const selected = pinnedSlotFor(proc);
  for (const slot of PIN_MAP_ORDER) {
    const button = document.createElement("button");
    const others = (occupied.get(slot) ?? []).filter(name => !sameRuleProcess(name, proc));
    const description = slot === "Off" ? "Unpin" :
      others.length ? `Slot ${slot} · pinned to ${others.join(", ")}` : `Slot ${slot}`;
    button.className = others.length ? "pin-cell occupied" : "pin-cell";
    button.textContent = slot === "Off" ? "×" : slot;
    button.title = description;
    button.setAttribute("aria-label", description);
    button.setAttribute("aria-pressed", String(selected === slot));
    if (hwnd) button.id = `pin-${hwnd}-${slot}`;
    button.addEventListener("click", () => {
      setPin(proc, slot);
      if (hwnd) $(button.id)?.focus();
    });
    grid.append(button);
  }
  map.append(grid);
  const reserved = [...occupied].filter(([, owners]) => owners.some(name => !sameRuleProcess(name, proc)));
  if (reserved.length) {
    const caption = document.createElement("small");
    caption.className = "pin-owners";
    caption.textContent = reserved.map(([slot, owners]) =>
      `${slot} · ${owners.filter(name => !sameRuleProcess(name, proc)).join(", ")}`).join(" / ");
    caption.title = caption.textContent;
    map.append(caption);
  }
  return map;
}

function pinnedSlotFor(proc) {
  const rule = (state.draft?.appRules ?? []).find((r) => sameRuleProcess(r.process, proc) && String(r.action).toLowerCase() === "pin");
  const slot = rule ? String(rule.slot || "").toUpperCase() : "";
  return PIN_SLOTS.includes(slot) ? slot : "Off";
}

function setPin(proc, slot) {
  if (!state.draft || !proc) return;
  if (pinnedSlotFor(proc) === slot) return;
  const rest = (state.draft.appRules ?? []).filter((r) => !sameRuleProcess(r.process, proc));
  state.draft.appRules = slot === "Off" ? rest : [...rest, { process: proc, action: "pin", slot }];
  syncDirty();
  renderIgnoredList();
  renderIgnoredSearch();
  renderAppRules();
  renderWindowsRows();
}

function renderAppRules() {
  const box = $("appRulesList");
  if (!box || !state.draft) return;
  box.innerHTML = "";
  const list = [...(state.draft.appRules ?? [])].sort((a, b) => String(a.process).localeCompare(String(b.process)));
  if (list.length === 0) {
    box.innerHTML = '<div class="empty">No rules yet. Pin an app from the table above.</div>';
    return;
  }
  for (const rule of list) {
    const row = document.createElement("div");
    row.className = "checkrow";
    const txt = document.createElement("span");
    txt.className = "txt";
    txt.textContent = `${rule.process} → ${String(rule.action).toLowerCase() === "ignore" ? "ignored" : "slot " + rule.slot}`;
    const btn = document.createElement("button");
    btn.className = "btn";
    btn.textContent = isIgnoreRule(rule, rule.process) ? "Stop ignoring" : "Unpin";
    btn.addEventListener("click", () => {
      if (isIgnoreRule(rule, rule.process)) { askUnignore(rule.process, btn); return; }
      if (!confirm(`Remove rule for "${rule.process}"?`)) return;
      state.draft.appRules = (state.draft.appRules ?? []).filter((r) => !sameRuleProcess(r.process, rule.process));
      syncDirty();
      renderAppRules();
      renderWindowsRows();
    });
    row.append(txt, btn);
    box.append(row);
  }
}

$("ignoredRefresh").addEventListener("click", requestWindows);
const windowsRefresh = $("windowsRefresh");
if (windowsRefresh) windowsRefresh.addEventListener("click", requestWindows);
const windowsFilter = $("windowsFilter");
if (windowsFilter) windowsFilter.addEventListener("input", renderWindowsRows);

for (const btn of document.querySelectorAll("#preset .seg")) {
  btn.addEventListener("click", () => {
    if (!state.draft) return;
    state.draft.preset = btn.dataset.preset;
    renderPresetSelection(btn.dataset.preset);
    renderPreview(btn.dataset.preset, state.draft?.layoutMode);
    syncDirty();
  });
}

function selectButton(button, selected) {
  button.classList.toggle("sel", selected);
  button.setAttribute("aria-pressed", String(selected));
}

function renderPresetSelection(preset) {
  for (const b of document.querySelectorAll("#preset .seg"))
    selectButton(b, b.dataset.preset === preset);
}

for (const btn of document.querySelectorAll("#hintmode .seg")) {
  btn.addEventListener("click", () => {
    if (!state.draft) return;
    state.draft.focusHintMode = btn.dataset.hintmode;
    renderHintModeSelection(btn.dataset.hintmode);
    syncDirty();
  });
}

function renderHintModeSelection(mode) {
  for (const b of document.querySelectorAll("#hintmode .seg"))
    selectButton(b, b.dataset.hintmode === mode);
}

for (const btn of document.querySelectorAll("#layoutmode .seg")) {
  btn.addEventListener("click", () => {
    if (!state.draft) return;
    state.draft.layoutMode = btn.dataset.layoutmode;
    renderLayoutModeSelection(btn.dataset.layoutmode);
    renderPreview(state.draft.preset, btn.dataset.layoutmode);
    syncDirty();
  });
}
$("editLayoutProfiles")?.addEventListener("click", () => post({ type: "openLayoutProfiles" }));
$("exportLayout").addEventListener("click", () => post({ type: "exportLayoutSettings" }));
$("importLayout").addEventListener("click", () => post({ type: "importLayoutSettings" }));
$("previewArrange").addEventListener("click", () => {
  $("layoutNote").textContent = "Reading displays and windows…";
  post({ type: "previewArrange" });
});
$("cycleZoneWindow").addEventListener("click", () => post({ type: "cycleZoneWindow" }));
$("pauseFor").addEventListener("click", () => post({ type: "pauseFor", duration: $("pauseDuration").value }));
$("resume").addEventListener("click", () => post({ type: "resume" }));

function renderLayoutModeSelection(mode) {
  for (const slot of document.querySelectorAll(".slot")) {
    slot.disabled = mode !== "Grid";
    slot.setAttribute("aria-pressed", String(mode === "Grid" && slot.id === "slotA"));
  }
  for (const b of document.querySelectorAll("#layoutmode .seg"))
    selectButton(b, b.dataset.layoutmode === mode);
  // The size preset only applies to Grid mode: hide its card otherwise
  // (the stored value is kept and re-applied when back on Grid).
  const presetCard = $("presetCard");
  if (presetCard) presetCard.style.display = mode === "Grid" ? "" : "none";
  $("zoneControls").hidden = mode !== "Custom";
  $("columnControls").hidden = !["Halves", "Thirds"].includes(mode);
  $("columnTitle").textContent = mode === "Thirds" ? "Three columns" : "Two columns";
}

for (const slot of document.querySelectorAll(".slot")) {
  slot.addEventListener("click", () => {
    for (const other of document.querySelectorAll(".slot"))
      other.setAttribute("aria-pressed", String(other === slot));
  });
}

for (const id of ["zoneWidth", "zoneHeight", "splitRight"]) {
  $(id).addEventListener("input", () => {
    if (!state.draft) return;
    state.draft.customZones = {
      widthPercent: Number($("zoneWidth").value),
      splitSecondary: $("splitRight").checked,
      heightPercent: Number($("zoneHeight").value)
    };
    renderPreview(state.draft.preset, state.draft.layoutMode);
    syncDirty();
  });
}

// ---------- arrange sound ----------
for (const btn of document.querySelectorAll("#sounds .seg")) {
  btn.addEventListener("click", () => {
    if (!state.draft) return;
    state.draft.soundName = btn.dataset.sound;
    renderSoundSelection(btn.dataset.sound);
    renderUserSounds();
    post({ type: "previewSound", name: btn.dataset.sound });
    syncDirty();
  });
}

function renderSoundSelection(name) {
  for (const b of document.querySelectorAll("#sounds .seg"))
    selectButton(b, b.dataset.sound === name);
}

function renderUserSounds() {
  const box = $("userSounds");
  if (!box) return;
  box.innerHTML = "";
  if (!userSounds || userSounds.length === 0) {
    box.innerHTML = '<div class="empty">No custom sounds yet. Add an MP3 or WAV.</div>';
    return;
  }
  for (const name of userSounds) {
    const row = document.createElement("div");
    row.className = "checkrow";
    const txt = document.createElement("span");
    txt.className = "txt";
    txt.textContent = name;
    if (state.draft && state.draft.soundName === name) {
      txt.style.fontWeight = "bold";
    }
    const play = document.createElement("button");
    play.className = "btn";
    play.textContent = "▶";
    play.title = "Select and preview";
    play.setAttribute("aria-label", "Select and preview " + name);
    play.setAttribute("aria-pressed", String(state.draft?.soundName === name));
    play.addEventListener("click", () => {
      if (!state.draft) return;
      state.draft.soundName = name;
      renderSoundSelection(name);
      renderUserSounds();
      post({ type: "previewSound", name });
      syncDirty();
    });
    const del = document.createElement("button");
    del.className = "btn";
    del.textContent = "Delete";
    del.setAttribute("aria-label", "Delete " + name);
    del.addEventListener("click", () => {
      if (!confirm(`Delete "${name}" from your PeekDows library now? This cannot be undone.`)) return;
      $("soundError").hidden = true;
      post({ type: "deleteSoundFile", name });
    });
    row.append(txt, play, del);
    box.append(row);
  }
}

const addSound = $("addSound");
if (addSound) addSound.addEventListener("click", () => {
  $("soundError").hidden = true;
  post({ type: "pickSoundFile" });
});

// Native selects keep the saved duration even when this page has no layout box.
for (const [id, count] of [["durH", 24], ["durM", 60]]) {
  const select = $(id);
  for (let i = 0; i < count; i++) {
    const option = document.createElement("option");
    option.value = String(i);
    option.textContent = String(i).padStart(2, "0");
    select.append(option);
  }
  select.addEventListener("change", () => {
    if (!state.draft) return;
    state.draft.soundAutoOffMinutes = Number($("durH").value) * 60 + Number($("durM").value);
    syncDirty();
  });
}

function renderSoundDuration(totalMinutes) {
  const hours = Math.floor(totalMinutes / 60);
  const select = $("durH");
  if (hours >= 24 && !Array.from(select.children).some(o => o.value === String(hours))) {
    const extra = document.createElement("option");
    extra.value = extra.textContent = String(hours);
    select.append(extra);
  }
  select.value = String(hours);
  $("durM").value = String(totalMinutes % 60);
}

// ---------- footer actions ----------
$("saveBtn").addEventListener("click", () => {
  if (!connected || !state.dirty || pendingSave) return;
  const sentDraft = JSON.parse(JSON.stringify(state.draft));
  const changes = {};
  for (const key of EDITABLE_KEYS) {
    const value = sentDraft[key];
    if (key === "hotkeys") {
      const hotkeys = Object.fromEntries(Object.entries(value ?? {})
        .filter(([name, gesture]) => gesture !== state.snapshot.hotkeys?.[name]));
      if (Object.keys(hotkeys).length) changes.hotkeys = hotkeys;
    } else if (differs(value, state.snapshot[key])) {
      changes[key] = value;
    }
  }
  pendingSave = { id: ++nextSaveId, draft: sentDraft };
  syncDirty();
  post({ type: "apply", requestId: pendingSave.id, data: changes });
});
$("cancelBtn").addEventListener("click", () => {
  if (pendingSave) return;
  stopHotkeyCapture();
  if (pendingUnignore) closeUnignoreModal(false);
  // These snapshots may predate a pause or resume received while editing.
  if (state.snapshot) adoptSnapshot(deferredSnapshot ?? state.snapshot, {}, {}, runtimeStatus);
});

$("openLog").addEventListener("click", () => post({ type: "openLogFile" }));
$("openLogsFolder").addEventListener("click", () => post({ type: "openLogsFolder" }));
$("openSettingsFolder").addEventListener("click", () => post({ type: "openSettingsFolder" }));

// ---------- live slot preview (same math as LayoutEngine.CreateSlotRectsUncached) ----------
const PRESET_RATIO = { Small: 0.90, Medium: 0.95, Large: 0.98 };

function renderPreview(preset, mode) {
  const show = (id, visible) => {
    const s = $(id);
    if (s) s.style.display = visible ? "" : "none";
  };
  const place = (id, left, top, width, height) => {
    const s = $(id);
    if (!s) return;
    s.style.left = `${left}%`;
    s.style.top = `${top}%`;
    s.style.width = `${width}%`;
    s.style.height = `${height}%`;
  };
  const custom = state.draft?.customZones ?? state.snapshot?.customZones;
  if (custom) {
    $("zoneWidth").value = String(custom.widthPercent);
    $("zoneHeight").value = String(custom.heightPercent);
    $("zoneWidthValue").textContent = custom.widthPercent + "%";
    $("zoneHeightValue").textContent = custom.heightPercent + "%";
    $("splitRight").checked = custom.splitSecondary;
    $("heightControl").hidden = !custom.splitSecondary;
  }
  const grid = mode !== "Halves" && mode !== "Thirds" && mode !== "Custom";
  show("slotC", grid || mode === "Thirds" || (mode === "Custom" && custom?.splitSecondary === true));
  show("slotD", grid);
  let pct;
  if (mode === "Halves") {
    place("slotA", 0, 0, 50, 100);
    place("slotB", 50, 0, 50, 100);
    pct = 50;
  } else if (mode === "Thirds") {
    place("slotA", 0, 0, 100 / 3, 100);
    place("slotB", 100 / 3, 0, 100 / 3, 100);
    place("slotC", 200 / 3, 0, 100 / 3, 100);
    pct = 33;
  } else if (mode === "Custom") {
    const left = Math.min(80, Math.max(20, custom?.widthPercent ?? 60));
    const top = Math.min(80, Math.max(20, custom?.heightPercent ?? 50));
    place("slotA", 0, 0, left, 100);
    place("slotB", left, 0, 100 - left, custom?.splitSecondary ? top : 100);
    if (custom?.splitSecondary) place("slotC", left, top, 100 - left, 100 - top);
    pct = left;
  } else {
    const ratio = PRESET_RATIO[preset] ?? 0.90;
    const span = ratio * 100;
    const off = 100 - span;
    const pos = {
      slotA: [0, 0], slotC: [off, 0], slotD: [0, off], slotB: [off, off],
    };
    for (const [id, [left, top]] of Object.entries(pos)) {
      place(id, left, top, span, span);
    }
    pct = Math.round(ratio * 100);
  }
  $("monitor").setAttribute("aria-label", grid ? `Overlapping windows at ${pct}% of the display width and height` :
    mode === "Custom" ? `Left zone ${pct}%, right zone ${100-pct}%${custom?.splitSecondary ? ", split at " + custom.heightPercent + "%" : ""}` :
    mode === "Halves" ? "Two equal columns" : "Three equal columns");
}

// ---------- boot ----------
if (connected) {
  post({ type: "requestSnapshot" });
} else {
  // Standalone visual preview has no access to Windows or saved preferences.
  adoptSnapshot({ preset: "Small", animate: true, directionalFocus: true, enabled: true, thresholdPx: 50 });
  $("statusFoot").textContent = "Preview only";
  for (const id of ["openLog", "openLogsFolder", "openSettingsFolder", "addSound", "ignoredRefresh", "windowsRefresh"])
    $(id).disabled = true;
}
