"use strict";

/* ================= WhatsApp API ================= */

const wa = { tab: "conn", settings: null, status: null, timer: null, busy: false };

/** Penanda {0} dan kawan-kawan diisi oleh t() dari app.js. */
function waStatusText(status) {
  if (!status.enabled) return t("wa.stateDisabled");
  if (!status.running) return t(status.hasExe ? "wa.stateStopped" : "wa.noExe");
  if (status.qr) return t("wa.stateQr");
  if (status.loggedIn && status.connected) return t("wa.stateConnected", status.number);
  if (status.loggedIn) return t("wa.stateLinking", status.number);
  return t("wa.stateWaiting");
}

function renderWaStatus() {
  const status = wa.status;
  if (!status) return;
  const connected = status.loggedIn && status.connected;
  const linking = status.loggedIn && !status.connected;
  const pairing = status.running && !status.loggedIn;

  $("waPair").hidden = !pairing;
  $("waLink").hidden = pairing;
  $("waLink").className = "wa-link " + (connected ? "connected" : linking ? "linking" : "off");
  if (status.qr) $("waQr").src = status.qr;
  $("waQr").hidden = !status.qr;
  $("waQrWait").hidden = !!status.qr;
  $("waState").textContent = waStatusText(status);
  $("waState").className = "wa-state" + (connected ? " ok" : linking ? " pending" : "");

  $("waStart").hidden = status.running;
  $("waStart").disabled = wa.busy || !status.enabled || !status.hasExe;
  $("waStop").hidden = !status.running;
  $("waLogout").hidden = !status.loggedIn;
  $("waTestButton").disabled = !connected;

  const notice = !status.enabled ? "wa.stateDisabled"
    : status.assistant && !connected ? "wa.assistantNeedsLink"
    : status.assistant && !status.modelReady ? "wa.assistantNeedsModel" : "";
  $("waNotice").textContent = notice ? t(notice) : "";
  $("waNotice").hidden = !notice;
}

async function refreshWaStatus() {
  if (!$("waDialog").open) return;
  const status = await run(() => call("wa.status"), $("waError"));
  if (status) {
    wa.status = status;
    renderWaStatus();
  }
}

/** Status dipantau selama dialog terbuka agar QR berganti dan penautan langsung terlihat. */
function pollWa() {
  clearTimeout(wa.timer);
  wa.timer = setTimeout(async () => {
    if (!$("waDialog").open) return;
    if (!wa.busy) await refreshWaStatus();
    pollWa();
  }, 2500);
}

function fillWaSettings(settings) {
  wa.settings = settings;
  $("waEnabled").checked = settings.enabled;
  $("waPort").value = settings.port;
  $("waCountry").value = settings.countryCode;
  $("waAssistant").checked = settings.assistant;
  $("waInstructions").value = settings.instructions;
  $("waScope").value = settings.onlyAllowed ? "list" : "all";
  $("waAllow").value = settings.allowList;
  $("waIgnore").value = settings.ignoreList;
  $("waPause").value = settings.pauseMinutes;
  $("waMax").value = settings.maxPerHour;
  $("waAllowField").hidden = !settings.onlyAllowed;
  fillWaModels($("waModel"), "wa.modelFollow", settings.model);
  $("waRules").replaceChildren(...settings.rules.map(waRuleCard));
  $("waAddRule").disabled = settings.rules.length >= 10;
}

function fillWaModels(select, emptyKey, current) {
  optionList(select, [["", t(emptyKey)], ...wa.settings.models.map((m) => [m.path, m.name])], current);
  if (select.selectedIndex < 0) select.value = "";
}

/** Satu aturan: kapan dipakai, cara bertindak, dan modelnya. */
function waRuleCard(rule) {
  const card = create("div", "wa-rule");
  const field = (labelKey, key, element, placeholderKey) => {
    const label = create("label", "field");
    element.dataset.rule = key;
    element.value = rule[key] || "";
    if (placeholderKey) element.placeholder = t(placeholderKey);
    label.append(create("span", "", t(labelKey)), element);
    return label;
  };
  const input = (max) => {
    const element = create("input");
    element.type = "text";
    element.maxLength = max;
    return element;
  };
  const area = create("textarea");
  area.rows = 3;
  area.maxLength = 2000;
  const model = create("select");
  model.dataset.rule = "model";
  fillWaModels(model, "wa.ruleModelDefault", rule.model || "");
  const modelLabel = create("label", "field");
  modelLabel.append(create("span", "", t("wa.ruleModel")), model);

  const remove = button("button", t("wa.removeRule"), () => {
    card.remove();
    $("waAddRule").disabled = false;
  });
  card.append(
    field("wa.ruleName", "name", input(60), "wa.ruleNamePh"),
    field("wa.ruleKeywords", "keywords", input(500), "wa.ruleKeywordsPh"),
    field("wa.ruleWhen", "when", input(300), "wa.ruleWhenPh"),
    field("wa.ruleInstructions", "instructions", area, "wa.ruleInstructionsPh"),
    modelLabel, remove);
  return card;
}

function readWaRules() {
  return [...$("waRules").children].map((card) =>
    Object.fromEntries([...card.querySelectorAll("[data-rule]")].map((e) => [e.dataset.rule, e.value])));
}

async function saveWa(values) {
  const saved = await run(() => call("wa.save", values), $("waError"));
  if (!saved) return false;
  fillWaSettings(saved);
  toast(t("wa.saved"));
  await refreshWaStatus();
  return true;
}

async function renderWaLog() {
  const entries = await run(() => call("wa.log"), $("waError"));
  if (!entries) return;
  const rows = entries.map((entry) => {
    const card = create("div", "card");
    const info = create("div", "info");
    info.append(create("strong", "", entry.name ? `${entry.name} (${entry.number})` : entry.number || "-"),
      create("small", "", [new Date(entry.time).toLocaleString(state.language), t("wa.kind." + entry.kind),
        entry.rule, entry.model].filter(Boolean).join(" • ")));
    if (entry.error) info.append(create("small", "wa-fail", entry.error));
    card.append(info, create("span", "wa-badge " + (entry.ok ? "ok" : "bad"), t(entry.ok ? "wa.sent" : "wa.failed")));
    return card;
  });
  $("waLog").replaceChildren(...(rows.length ? rows : [create("p", "muted", t("wa.logEmpty"))]));
}

function showWaTab(name) {
  wa.tab = name;
  for (const tab of document.querySelectorAll("[data-wa-tab]")) tab.classList.toggle("active", tab.dataset.waTab === name);
  for (const panel of document.querySelectorAll("[data-wa-panel]")) panel.hidden = panel.dataset.waPanel !== name;
  $("waError").hidden = true;
  if (name === "log") renderWaLog();
}

async function openWhatsApp() {
  const settings = await run(() => call("wa.settings"), $("settingsError"));
  if (!settings) return;
  fillWaSettings(settings);
  $("waError").hidden = true;
  $("waDialog").showModal();
  showWaTab(settings.enabled ? "conn" : "config");
  await refreshWaStatus();
  pollWa();
}

/** Tombol dikunci selama perintah berjalan agar tidak diklik dua kali. */
async function waAction(element, action) {
  if (wa.busy) return;
  wa.busy = true;
  element.disabled = true;
  $("waError").hidden = true;
  await run(action, $("waError"));
  wa.busy = false;
  element.disabled = false;
  await refreshWaStatus();
}

function wireWhatsApp() {
  $("openWhatsApp").addEventListener("click", openWhatsApp);
  $("waDialog").addEventListener("close", () => clearTimeout(wa.timer));
  for (const tab of document.querySelectorAll("[data-wa-tab]"))
    tab.addEventListener("click", () => showWaTab(tab.dataset.waTab));

  $("waStart").addEventListener("click", (e) => waAction(e.currentTarget, () => call("wa.start")));
  $("waStop").addEventListener("click", async (e) => {
    const element = e.currentTarget;
    if (!(await ask(t("wa.stop"), t("wa.stopText"), t("wa.stop")))) return;
    waAction(element, () => call("wa.stop"));
  });
  $("waLogout").addEventListener("click", async (e) => {
    const element = e.currentTarget;
    if (!(await ask(t("wa.logout"), t("wa.logoutText", wa.status?.number || ""), t("wa.logout"), true))) return;
    waAction(element, () => call("wa.logout"));
  });

  $("waTestForm").addEventListener("submit", async (e) => {
    e.preventDefault();
    const number = $("waTestNumber").value.trim();
    const target = number || "+" + (wa.status?.number || "");
    if (!(await ask(t("wa.test"), t("wa.confirmSend", target), t("composer.send")))) return;
    waAction($("waTestButton"), async () => {
      await call("wa.test", { number });
      toast(t("wa.sentDone"));
    });
  });

  $("waSendForm").addEventListener("submit", async (e) => {
    e.preventDefault();
    const values = { number: $("waNumber").value.trim(), name: $("waName").value.trim(), message: $("waMessage").value };
    if (!values.number || !values.message.trim()) return;
    if (!(await ask(t("wa.tabSend"), t("wa.confirmSend", values.number), t("composer.send")))) return;
    waAction($("waSendButton"), async () => {
      await call("wa.send", values);
      $("waMessage").value = "";
      toast(t("wa.sentDone"));
    });
  });

  $("waScope").addEventListener("change", () => ($("waAllowField").hidden = $("waScope").value !== "list"));
  $("waAssistantForm").addEventListener("submit", async (e) => {
    e.preventDefault();
    const on = $("waAssistant").checked;
    if (on && !wa.settings.assistant &&
      !(await ask(t("wa.assistantConfirmTitle"), t("wa.assistantConfirmText"), t("wa.assistantConfirmYes")))) return;
    await saveWa({
      assistant: on,
      instructions: $("waInstructions").value,
      model: $("waModel").value,
      rules: readWaRules(),
      onlyAllowed: $("waScope").value === "list",
      allowList: $("waAllow").value,
      ignoreList: $("waIgnore").value,
      pauseMinutes: Number($("waPause").value) || 0,
      maxPerHour: Number($("waMax").value) || 15,
    });
  });

  $("waAddRule").addEventListener("click", () => {
    const card = waRuleCard({});
    $("waRules").append(card);
    $("waAddRule").disabled = $("waRules").children.length >= 10;
    card.querySelector("input").focus();
  });

  $("waConfigForm").addEventListener("submit", async (e) => {
    e.preventDefault();
    const saved = await saveWa({
      enabled: $("waEnabled").checked,
      port: Number($("waPort").value) || 0,
      countryCode: $("waCountry").value,
    });
    if (saved && wa.settings.enabled) showWaTab("conn");
  });
}

wireWhatsApp();
