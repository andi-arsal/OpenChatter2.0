"use strict";

const $ = (id) => document.getElementById(id);

const state = {
  chats: [],
  chatId: null,        // null = chat baru yang belum disimpan
  view: 0,             // naik setiap ganti chat, untuk mengabaikan balasan yang sudah basi
  messageCount: 0,
  generation: null,    // { chatId, status, text }
  pending: null,       // elemen jawaban yang sedang ditulis
  sending: false,
  models: { items: [] },
  settings: {},
  status: { state: "offline", text: "Offline" },
  recommended: [],
  download: null,
  image: null,
  chatsFolder: "",
  language: "id",
  strings: {},
  engineBuild: "",
  speech: null,        // pemutaran yang sedang berjalan
  rec: null,           // perekaman suara masuk: { phase, started, levels, timer }
};

/* ================= bahasa ================= */

/** Teks antarmuka; {0}, {1} diisi dari argumen. */
function t(key, ...args) {
  return (state.strings[key] ?? key).replace(/\{(\d)\}/g, (match, i) => (i < args.length ? args[i] : match));
}

function applyLanguage(language) {
  state.language = language.code;
  state.strings = Object.fromEntries(language.strings);
  document.documentElement.lang = language.code;
  document.documentElement.dir = language.rtl ? "rtl" : "ltr";
  for (const [attribute, property] of [["data-i18n", "textContent"], ["data-i18n-title", "title"],
    ["data-i18n-placeholder", "placeholder"], ["data-i18n-alt", "alt"]]) {
    for (const element of document.querySelectorAll(`[${attribute}]`))
      element[property] = t(element.getAttribute(attribute));
  }
  $("serverPathLabel").textContent = t("settings.serverPath", state.engineBuild);
  $("hfStatus").textContent = t("models.hfHint");
}

/* ================= jembatan ke C# ================= */

const bridge = window.chrome?.webview;
const waiting = new Map();
let nextId = 1;

function call(command, args) {
  return new Promise((resolve, reject) => {
    const id = nextId++;
    waiting.set(id, { resolve, reject });
    bridge.postMessage({ id, command, args: args || {} });
  });
}

/** Untuk aksi tombol: error ditampilkan sebagai toast atau di elemen yang diberikan. */
async function run(action, errorElement) {
  if (errorElement) errorElement.hidden = true;
  try {
    return await action();
  } catch (error) {
    if (error.cancelled) return undefined;
    if (errorElement) {
      errorElement.textContent = error.message;
      errorElement.hidden = false;
    } else {
      toast(error.message, true);
    }
    return undefined;
  }
}

bridge?.addEventListener("message", ({ data }) => {
  if (data.type === "reply") {
    const request = waiting.get(data.id);
    if (!request) return;
    waiting.delete(data.id);
    if (data.ok) request.resolve(data.data);
    else request.reject(Object.assign(new Error(data.error), { cancelled: data.cancelled }));
  } else if (data.type === "event") {
    events[data.name]?.(data.data);
  }
});

const events = {
  async language({ language, recommended }) {
    applyLanguage(language);
    state.recommended = recommended;
    renderRecommended();
    renderModels();
    renderStatus();
    renderDownload();
    renderChatList();
    if (state.chatId && !state.generation) await openChat(state.chatId);
  },
  status(status) {
    state.status = status;
    renderStatus();
  },
  models(models) {
    state.models = models;
    renderModels();
  },
  download(download) {
    state.download = download.active ? download : null;
    renderDownload();
  },
  speech(speech) {
    state.settings.speech = speech;
  },
  "stt.level"({ level }) {
    if (state.rec?.phase === "recording") pushLevel(level);
  },
  "stt.limit"({ minutes }) {
    if (state.rec?.phase !== "recording") return;
    toast(t("stt.limit", minutes));
    finishRecording(false);
  },
  toast: (text) => toast(text),
  error: (text) => toast(text, true),
  "generation.status"({ chatId, text }) {
    if (state.generation?.chatId !== chatId) return;
    Object.assign(state.generation, { status: text, text: "" });
    renderPending();
  },
  "generation.update"({ chatId, text }) {
    if (state.generation?.chatId !== chatId) return;
    Object.assign(state.generation, { status: "", text });
    renderPending();
  },
  "generation.done"({ chatId, message, summary }) {
    if (state.generation?.chatId !== chatId) return;
    state.generation = null;
    updateSummary(summary);
    if (state.chatId === chatId) {
      const follow = nearBottom();
      const element = messageElement(message);
      if (state.pending) state.pending.replaceWith(element);
      else $("messages").append(element);
      state.pending = null;
      if (follow) scrollToEnd();
      const speech = state.settings.speech;
      if (speech?.autoRead && speech.installed && !message.note && message.content)
        element.querySelector(".speak")?.click();
    }
    renderComposer();
  },
  "chat.titled"(summary) {
    // Jangan menggambar ulang daftar saat pengguna sedang mengetik nama chat.
    if (document.activeElement?.closest("#chatList") && document.activeElement.tagName === "INPUT") return;
    updateSummary(summary);
  },
  "generation.discarded"(chatId) {
    if (state.generation?.chatId === chatId) state.generation = null;
    renderComposer();
  },
};

/* ================= util tampilan ================= */

function create(tag, className, text) {
  const element = document.createElement(tag);
  if (className) element.className = className;
  if (text !== undefined) element.textContent = text;
  return element;
}

function icon(name) {
  const ns = "http://www.w3.org/2000/svg";
  const svg = document.createElementNS(ns, "svg");
  const use = document.createElementNS(ns, "use");
  use.setAttribute("href", "#i-" + name);
  svg.append(use);
  return svg;
}

function button(className, text, onClick) {
  const element = create("button", className, text);
  element.type = "button";
  element.addEventListener("click", onClick);
  return element;
}

function toast(text, isError) {
  const box = $("toasts");
  const element = create("div", "toast" + (isError ? " error" : ""), text);
  box.append(element);
  // Dibuka ulang agar berada di atas dialog yang sedang tampil.
  if (box.matches(":popover-open")) box.hidePopover();
  box.showPopover();
  setTimeout(() => {
    element.remove();
    if (!box.children.length && box.matches(":popover-open")) box.hidePopover();
  }, isError ? 7000 : 4000);
}

function ask(title, text, yesLabel, danger) {
  const dialog = $("confirmDialog");
  $("confirmTitle").textContent = title;
  $("confirmText").textContent = text;
  const yes = $("confirmYes");
  yes.textContent = yesLabel;
  yes.className = "button " + (danger ? "danger" : "primary");
  dialog.returnValue = "";
  dialog.showModal();
  return new Promise((resolve) =>
    dialog.addEventListener("close", () => resolve(dialog.returnValue === "yes"), { once: true }));
}

function copyButton(label, getText) {
  const element = button("", label, async () => {
    await run(async () => {
      await navigator.clipboard.writeText(getText());
      element.textContent = t("msg.copied");
      setTimeout(() => (element.textContent = label), 1800);
    });
  });
  return element;
}

/* ================= markdown ================= */

/**
 * Teks dari model dan hasil pencarian tidak dipercaya: selalu disaring sebelum
 * menjadi HTML, agar tidak bisa menjalankan skrip yang memanggil jembatan aplikasi.
 */
function renderMarkdown(target, markdown) {
  const html = marked.parse(markdown || "", { gfm: true, breaks: true });
  target.innerHTML = DOMPurify.sanitize(html, {
    USE_PROFILES: { html: true },
    FORBID_TAGS: ["img", "style", "form", "input", "button", "textarea", "select", "dialog", "audio", "video"],
    FORBID_ATTR: ["style", "id", "name", "popover"],
  });

  for (const pre of target.querySelectorAll("pre")) {
    const code = pre.querySelector("code");
    if (!code) continue;
    const language = /language-([\w+#-]+)/.exec(code.className)?.[1] || "";
    if (language && !hljs.getLanguage(language)) code.className = "language-plaintext";
    hljs.highlightElement(code);

    const block = create("div", "code-block");
    const head = create("div", "code-head");
    head.append(create("span", "", language || t("msg.code")), copyButton(t("msg.copyCode"), () => code.textContent));
    pre.replaceWith(block);
    block.append(head, pre);
  }
  for (const table of target.querySelectorAll("table")) {
    const wrap = create("div", "table-wrap");
    table.replaceWith(wrap);
    wrap.append(table);
  }
  // Arah teks mengikuti isi tiap blok, jadi jawaban Arab dan Latin sama-sama terbaca benar.
  for (const element of target.querySelectorAll("p, li, h1, h2, h3, h4, blockquote, ul, ol, th, td"))
    element.dir = "auto";
}

/* ================= pesan ================= */

function assistantShell() {
  const element = create("div", "message assistant");
  const avatar = create("img", "avatar");
  avatar.src = "ai.jpeg";
  avatar.alt = "AI";
  element.append(avatar, create("div", "content"));
  return element;
}

/** Gambar hasil pencarian: file lokal dari aplikasi; klik membuka halaman sumbernya di browser. */
function imageGallery(images) {
  const gallery = create("div", "gallery");
  for (const item of images) {
    const link = create("a");
    link.href = item.link;
    link.target = "_blank";
    link.rel = "noopener noreferrer";
    link.title = item.title || "";
    const image = create("img");
    image.src = "img/" + item.file;
    image.alt = item.title || "";
    image.loading = "lazy";
    image.addEventListener("load", () => state.stick && scrollToEnd());
    image.addEventListener("error", () => link.remove()); // file sudah dibersihkan dari cache
    link.append(image);
    gallery.append(link);
  }
  return gallery;
}

function messageElement(message) {
  if (message.role === "user") {
    const element = create("div", "message user");
    if (message.image && message.image.startsWith("data:image/")) {
      const image = create("img");
      image.src = message.image;
      image.alt = t("msg.attachedImage");
      image.addEventListener("load", () => state.stick && scrollToEnd());
      image.addEventListener("click", () => {
        $("imageViewerImage").src = message.image;
        $("imageViewer").hidden = false;
      });
      element.append(image);
    }
    if (message.content) {
      const bubble = create("div", "bubble", message.content);
      bubble.dir = "auto";
      element.append(bubble);
    }
    return element;
  }

  const element = assistantShell();
  const content = element.querySelector(".content");
  if (message.content) {
    const body = create("div", "markdown");
    renderMarkdown(body, message.content);
    content.append(body);
  }
  if (message.images?.length) content.append(imageGallery(message.images));
  if (message.note) content.append(create("div", "note", "⚠ " + message.note));
  if (message.content) {
    const tools = create("div", "message-tools");
    tools.append(copyButton(t("msg.copyAnswer"), () => message.content), speakButton(message));
    content.append(tools);
  }
  return element;
}

function nearBottom() {
  const box = $("chatScroll");
  return box.scrollHeight - box.scrollTop - box.clientHeight < 80;
}

function scrollToEnd() {
  const box = $("chatScroll");
  box.scrollTop = box.scrollHeight;
}

function renderPending() {
  const generation = state.generation;
  if (!generation || generation.chatId !== state.chatId) return;
  const follow = nearBottom();
  if (!state.pending?.isConnected) {
    state.pending = assistantShell();
    state.pending.classList.add("enter");
    $("messages").append(state.pending);
  }
  const content = state.pending.querySelector(".content");
  if (generation.text) {
    let body = content.querySelector(".markdown");
    if (!body) {
      body = create("div", "markdown");
      content.replaceChildren(body);
    }
    renderMarkdown(body, generation.text);
  } else if (generation.status) {
    content.replaceChildren(create("div", "gen-status", generation.status));
  } else {
    const typing = create("div", "typing");
    typing.append(create("span"), create("span"), create("span"));
    content.replaceChildren(typing);
  }
  if (follow) scrollToEnd();
}

function showMessages(messages) {
  stopSpeech();
  state.pending = null;
  state.messageCount = messages.length;
  $("messages").replaceChildren(...messages.map(messageElement));
  $("welcome").hidden = messages.length > 0;
}

/* ================= daftar chat ================= */

function newChat() {
  state.view++;
  state.chatId = null;
  showMessages([]);
  renderChatList();
  renderComposer();
  closeSidebarOnNarrow();
  $("input").focus();
}

async function openChat(id) {
  const view = ++state.view;
  const result = await run(() => call("chat.open", { id }));
  if (!result || view !== state.view) return;
  state.chatId = id;
  showMessages(result.chat.messages);
  if (result.generating) {
    state.generation = { chatId: id, ...result.generating };
    renderPending();
  }
  renderChatList();
  renderComposer();
  closeSidebarOnNarrow();
  scrollToEnd();
  $("input").focus();
}

function updateSummary(summary) {
  state.chats = [summary, ...state.chats.filter((c) => c.id !== summary.id)];
  state.chats.sort((a, b) => new Date(b.updatedAt) - new Date(a.updatedAt));
  renderChatList();
}

function groupName(date) {
  const day = (d) => new Date(d.getFullYear(), d.getMonth(), d.getDate()).getTime();
  const age = Math.round((day(new Date()) - day(date)) / 86400000);
  if (age <= 0) return t("date.today");
  if (age === 1) return t("date.yesterday");
  if (age <= 7) return t("date.week");
  if (age <= 30) return t("date.month");
  return date.toLocaleDateString(state.language, { month: "long", year: "numeric" });
}

function renderChatList() {
  const list = $("chatList");
  if (list.querySelector("input")) return; // jangan ganggu saat judul sedang diedit
  const filter = $("chatFilter").value.trim().toLowerCase();
  const nodes = [];
  let group = "";
  for (const chat of state.chats) {
    if (filter && !chat.title.toLowerCase().includes(filter)) continue;
    const name = groupName(new Date(chat.updatedAt));
    if (name !== group) nodes.push(create("div", "group-title", (group = name)));

    const item = create("div", "chat-item");
    if (chat.id === state.chatId) item.classList.add("active");
    if (chat.id === state.generation?.chatId) item.classList.add("generating");
    const title = button("title", chat.title, () => openChat(chat.id));
    title.title = chat.title;
    title.dir = "auto";

    const rename = button("icon-button tool", undefined, () => startRename(item, chat));
    rename.title = t("chat.rename");
    rename.append(icon("edit"));
    const remove = button("icon-button tool", undefined, () => deleteChat(chat));
    remove.title = t("chat.delete");
    remove.append(icon("trash"));

    item.append(title, rename, remove);
    nodes.push(item);
  }
  if (!nodes.length) nodes.push(create("div", "group-title", t(filter ? "chat.notFound" : "chat.empty")));
  list.replaceChildren(...nodes);
}

function startRename(item, chat) {
  const input = create("input");
  input.type = "text";
  input.value = chat.title;
  input.maxLength = 80;
  let finished = false;
  const finish = async (save) => {
    if (finished) return;
    finished = true;
    const title = input.value.trim();
    input.remove();
    if (save && title && title !== chat.title) {
      const chats = await run(() => call("chat.rename", { id: chat.id, title }));
      if (chats) state.chats = chats;
    }
    renderChatList();
  };
  input.addEventListener("keydown", (e) => {
    if (e.key === "Enter") finish(true);
    if (e.key === "Escape") finish(false);
  });
  input.addEventListener("blur", () => finish(true));
  item.replaceChildren(input);
  input.focus();
  input.select();
}

async function deleteChat(chat) {
  if (!(await ask(t("chat.deleteTitle"), t("chat.deleteText", chat.title), t("common.delete"), true))) return;
  const chats = await run(() => call("chat.delete", { id: chat.id }));
  if (!chats) return;
  state.chats = chats;
  if (state.chatId === chat.id) newChat();
  else renderChatList();
}

/* ================= kirim ================= */

function renderComposer() {
  const generating = !!state.generation;
  const here = generating && state.generation.chatId === state.chatId;
  const ready = state.status.state === "ready";
  const hasText = $("input").value.trim().length > 0 || !!state.image;

  const send = $("sendButton");
  send.replaceChildren(icon(here ? "stop" : "send"));
  send.title = t(here ? "composer.stop" : "composer.send");
  send.disabled = here ? false : generating || state.sending || !ready || !hasText;

  $("composerHint").textContent = generating && !here ? t("composer.busy") : "";
  $("modelSelect").disabled = generating || state.status.state === "loading" || !state.models.items.length;
  $("reloadButton").disabled = generating || state.status.state === "loading";
}

async function send() {
  if (state.generation) {
    if (state.generation.chatId === state.chatId) await run(() => call("chat.stop"));
    return;
  }
  const text = $("input").value.trim();
  const image = state.image;
  if (state.sending || state.status.state !== "ready" || (!text && !image)) return;

  const view = state.view;
  stopSpeech();
  state.sending = true;
  renderComposer();
  const result = await run(() => call("chat.send", { chatId: state.chatId, text, image }));
  state.sending = false;
  if (!result) {
    renderComposer();
    return;
  }

  $("input").value = "";
  resizeInput();
  setImage(null);
  state.generation = { chatId: result.summary.id, status: "", text: "" };

  if (view === state.view) {
    // Pengguna belum pindah chat selama pesan dikirim.
    state.chatId = result.summary.id;
    $("welcome").hidden = true;
    const element = messageElement(result.message);
    element.classList.add("enter");
    $("messages").append(element);
    renderPending();
    scrollToEnd();
  }
  updateSummary(result.summary);
  renderComposer();
}

function resizeInput() {
  const input = $("input");
  input.style.height = "auto";
  input.style.height = Math.min(input.scrollHeight, 190) + "px";
}

/* ================= gambar ================= */

function setImage(dataUrl) {
  state.image = dataUrl;
  $("attachment").hidden = !dataUrl;
  if (dataUrl) $("attachmentImage").src = dataUrl;
  else $("fileInput").value = "";
  renderComposer();
}

/** Diperkecil ke maksimal 1280 px supaya hemat konteks dan memori. */
async function attachFile(file) {
  if (!file || !file.type.startsWith("image/")) return;
  if (!state.status.vision) {
    toast(t("image.noVision"), true);
    return;
  }
  await run(async () => {
    let bitmap;
    try {
      bitmap = await createImageBitmap(file);
    } catch {
      throw new Error(t("image.cantOpen"));
    }
    const scale = Math.min(1, 1280 / Math.max(bitmap.width, bitmap.height));
    const canvas = create("canvas");
    canvas.width = Math.max(1, Math.round(bitmap.width * scale));
    canvas.height = Math.max(1, Math.round(bitmap.height * scale));
    const context = canvas.getContext("2d");
    context.fillStyle = "#fff";
    context.fillRect(0, 0, canvas.width, canvas.height);
    context.drawImage(bitmap, 0, 0, canvas.width, canvas.height);
    bitmap.close();
    setImage(canvas.toDataURL("image/jpeg", 0.9));
  });
}

/* ================= status & model ================= */

function renderStatus() {
  const { state: kind, text } = state.status;
  $("status").className = "status " + kind;
  $("statusText").textContent = text;
  $("status").title = text;

  const banner = $("banner");
  banner.hidden = kind !== "engine-missing" && kind !== "no-model";
  if (kind === "engine-missing") {
    $("bannerText").textContent = t("banner.engineSize", text);
    $("bannerButton").textContent = t("banner.installEngine");
  } else if (kind === "no-model") {
    $("bannerText").textContent = t("banner.noModel");
    $("bannerButton").textContent = t("banner.openModels");
  }
  $("bannerButton").disabled = !!state.download;
  renderComposer();
}

function gigabytes(bytes) {
  return (bytes / 1073741824).toLocaleString(state.language, { minimumFractionDigits: 2, maximumFractionDigits: 2 }) + " GB";
}

function renderModels() {
  const { items, current, loaded, ramTotal, ramFree } = state.models;

  const select = $("modelSelect");
  select.replaceChildren(...items.map((model) => {
    const option = create("option", "", model.name + (model.vision ? "  [vision]" : ""));
    option.value = model.path;
    return option;
  }));
  if (!items.length) select.append(create("option", "", t("models.none")));
  else if (items.some((m) => m.path === current)) select.value = current;

  if (ramTotal) {
    const format = (n) => n.toLocaleString(state.language, { maximumFractionDigits: 1 });
    $("ramInfo").textContent = t("models.ram", format(ramTotal), format(ramFree));
  }

  const rows = items.map((model) => {
    const card = create("div", "card");
    const info = create("div", "info");
    const title = create("strong", "", model.name);
    if (model.customized) title.append(create("span", "badge", t("profile.badge")));
    info.append(title,
      create("small", "", gigabytes(model.size) + (model.vision ? " • vision" : "") + " • " + model.path));
    const use = button("button primary", t(model.path === loaded ? "models.inUse" : "models.use"), () => useModel(model.path));
    use.disabled = model.path === loaded;
    const remove = button("button", t("common.delete"), async () => {
      const text = t("models.deleteText") + "\n" + model.path;
      if (!(await ask(t("models.deleteTitle"), text, t("common.delete"), true))) return;
      const models = await run(() => call("model.delete", { path: model.path }), $("modelsError"));
      if (models) events.models(models);
    });
    const customize = button("button", t("profile.customize"), () => openProfile(model.path));
    card.append(info, use, customize, remove);
    return card;
  });
  $("localList").replaceChildren(...(rows.length ? rows : [create("p", "muted", t("models.noneInFolder"))]));
  renderComposer();
}

/* ================= profil model ================= */

function optionList(select, entries, current) {
  select.replaceChildren(...entries.map(([value, label]) => {
    const option = create("option", "", label);
    option.value = value;
    return option;
  }));
  select.value = String(current);
}

async function openProfile(path) {
  const p = await run(() => call("profile.get", { path }), $("modelsError"));
  if (!p) return;
  state.profilePath = path;
  $("profileTitle").textContent = t("profile.title") + ": " + p.name;
  $("pfSystem").value = p.systemPrompt;
  $("pfSystem").placeholder = t("profile.systemPromptPh");
  $("pfTemperature").value = p.temperature;
  $("pfTopP").value = p.topP;
  $("pfTopK").value = p.topK;
  $("pfRepeat").value = p.repeatPenalty;
  $("pfMaxTokens").value = p.maxTokens;
  const follow = t("profile.useGlobal");
  optionList($("pfContext"), [[0, follow + " (" + p.globalContext + ")"], ...p.contextSizes.map((n) => [n, String(n)])], p.contextSize);
  optionList($("pfThreads"), [[0, follow + " (" + p.globalThreads + ")"],
    ...Array.from({ length: p.maxThreads }, (_, i) => [i + 1, String(i + 1)])], p.threads);
  optionList($("pfGpu"), [[0, follow + " (" + (p.globalGpu ? "GPU" : "CPU") + ")"], [1, t("profile.gpuOn")], [2, t("profile.gpuOff")]], p.gpu);
  $("pfLora").value = p.loraPath;
  $("pfLoraScale").value = p.loraScale;
  $("profileError").hidden = true;
  $("profileDialog").showModal();
}

async function saveProfile(event) {
  event.preventDefault();
  const num = (id) => Number($(id).value) || 0;
  const save = $("pfSave");
  save.disabled = true;
  const result = await run(() => call("profile.save", {
    path: state.profilePath,
    systemPrompt: $("pfSystem").value,
    temperature: $("pfTemperature").value === "" ? 0.7 : Number($("pfTemperature").value),
    topP: num("pfTopP"),
    topK: Math.round(num("pfTopK")),
    repeatPenalty: num("pfRepeat"),
    maxTokens: Math.round(num("pfMaxTokens")),
    contextSize: Number($("pfContext").value),
    threads: Number($("pfThreads").value),
    gpu: Number($("pfGpu").value),
    loraPath: $("pfLora").value,
    loraScale: $("pfLoraScale").value === "" ? 1 : Number($("pfLoraScale").value),
  }), $("profileError"));
  save.disabled = false;
  if (!result) return;
  $("profileDialog").close();
  toast(t("profile.saved"));
}

async function resetProfile() {
  const result = await run(() => call("profile.reset", { path: state.profilePath }), $("profileError"));
  if (!result) return;
  $("profileDialog").close();
  toast(t("profile.resetDone"));
}

async function useModel(path) {
  if ($("modelsDialog").open) $("modelsDialog").close();
  const models = await run(() => call("model.load", { path }));
  if (models) events.models(models);
}

async function installEngine() {
  await run(() => call("engine.install"));
}

function startDownload(repo, file, mmproj) {
  return run(async () => {
    const models = await call("download.start", { repo, file, mmproj });
    events.models(models);
  }, $("modelsError"));
}

function renderDownload() {
  const download = state.download;
  for (const box of [$("downloadMini"), $("downloadFull")]) {
    box.hidden = !download;
    if (!download) {
      box.replaceChildren();
      continue;
    }
    if (!box.firstChild) {
      const line = create("div", "line");
      line.append(create("span", "label"), button("button", "", () => run(() => call("download.cancel"))));
      const bar = create("progress");
      bar.max = 100;
      box.append(line, bar);
    }
    let text = download.status;
    if (download.total > 1)
      text += ` • ${gigabytes(download.received)} / ${gigabytes(download.total)} • ${(download.speed / 1048576).toFixed(1)} MB/s`;
    box.querySelector(".label").textContent = text;
    box.querySelector("button").textContent = t("common.cancel");
    box.querySelector("progress").value = download.percent;
  }
  for (const element of document.querySelectorAll(".download-start")) element.disabled = !!download;
  $("bannerButton").disabled = !!download;
}

function renderRecommended() {
  $("recommendedList").replaceChildren(...state.recommended.map((model) => {
    const card = create("div", "card");
    const info = create("div", "info");
    info.append(create("strong", "", model.name), create("div", "", model.description),
      create("small", "", `${model.repo} • ${model.file} • ±${model.gb.toLocaleString(state.language)} GB`));
    const get = button("button primary download-start", t("common.download"), () => startDownload(model.repo, model.file, model.mmproj));
    get.disabled = !!state.download;
    card.append(info, get);
    return card;
  }));
}

/* ================= pencarian Hugging Face ================= */

let hfRequest = 0;

async function searchHuggingFace(query) {
  const request = ++hfRequest;
  $("hfRepos").replaceChildren();
  $("hfFiles").replaceChildren();
  if (/^[\w.-]+\/[\w.-]+$/.test(query)) {
    showRepos([query]);
    showFiles(query);
    return;
  }
  $("hfStatus").textContent = t("models.searching");
  const repos = await run(() => call("hf.search", { query }), $("modelsError"));
  if (request !== hfRequest) return;
  $("hfStatus").textContent = repos ? t("models.found", repos.length) : t("models.searchFailed");
  showRepos(repos || []);
}

function showRepos(repos) {
  $("hfRepos").replaceChildren(...repos.map((repo) => {
    const item = button("", repo, () => {
      for (const other of $("hfRepos").children) other.classList.remove("active");
      item.classList.add("active");
      showFiles(repo);
    });
    return item;
  }));
}

async function showFiles(repo) {
  const request = ++hfRequest;
  $("hfFiles").replaceChildren();
  $("hfStatus").textContent = t("models.fetchingFiles", repo);
  const files = await run(() => call("hf.files", { repo }), $("modelsError"));
  if (request !== hfRequest || !files) return;
  const models = files.filter((f) => !/mmproj/i.test(f.path));
  $("hfStatus").textContent = t("models.fileCount", repo, models.length);
  $("hfFiles").replaceChildren(...models.map((file) => {
    const item = button("download-start", `${gigabytes(file.size)}  •  ${file.path}`, async () => {
      if (await ask(t("models.downloadTitle"), `${repo}\n${file.path}\n${gigabytes(file.size)}`, t("common.download")))
        startDownload(repo, file.path, null);
    });
    item.disabled = !!state.download;
    return item;
  }));
}

/* ================= suara ================= */

let audioContext = null;

function setSpeakLabel(element, key) {
  element.replaceChildren(icon(key === "tts.speak" ? "speaker" : "stop"), create("span", "", t(key)));
}

function speakButton(message) {
  const element = button("speak", undefined, () => {
    if (state.speech?.element === element) stopSpeech();
    else speak(message.content, element);
  });
  setSpeakLabel(element, "tts.speak");
  return element;
}

function stopSpeech() {
  const current = state.speech;
  if (!current) return;
  state.speech = null;
  current.cancelled = true;
  current.finish?.();
  current.element.classList.remove("speaking");
  setSpeakLabel(current.element, "tts.speak");
}

/** Suara dibuat per potongan: potongan berikutnya disiapkan selagi yang sekarang diputar. */
async function speak(text, element) {
  if (!state.settings.speech?.installed) {
    installSpeech();
    return;
  }
  stopSpeech();
  const current = { element, cancelled: false, finish: null };
  state.speech = current;
  element.classList.add("speaking");
  setSpeakLabel(element, "tts.preparing");
  // AudioContext dibuat dari klik pengguna agar boleh memutar suara.
  audioContext ??= new AudioContext();
  try {
    await audioContext.resume();
    const plan = await call("speech.prepare", { text });
    const make = async (chunk) => {
      const result = await call("speech.synthesize", { text: chunk, language: plan.language });
      const bytes = Uint8Array.from(atob(result.audio), (c) => c.charCodeAt(0));
      return audioContext.decodeAudioData(bytes.buffer);
    };
    let next = make(plan.chunks[0]);
    for (let i = 0; i < plan.chunks.length && !current.cancelled; i++) {
      const buffer = await next;
      if (current.cancelled) break;
      if (i + 1 < plan.chunks.length) {
        next = make(plan.chunks[i + 1]);
        next.catch(() => {}); // kesalahannya ditangani saat ditunggu di putaran berikutnya
      }
      setSpeakLabel(element, "tts.stop");
      await play(buffer, current);
    }
  } catch (error) {
    if (!current.cancelled && !error.cancelled) toast(error.message, true);
  }
  if (state.speech === current) stopSpeech();
}

function play(buffer, current) {
  return new Promise((resolve) => {
    const source = audioContext.createBufferSource();
    source.buffer = buffer;
    source.connect(audioContext.destination);
    current.finish = () => {
      current.finish = null;
      source.onended = null;
      try { source.stop(); } catch { /* sudah selesai */ }
      resolve();
    };
    source.onended = () => current.finish?.();
    source.start();
  });
}

async function installSpeech() {
  const speech = state.settings.speech;
  if (!speech.supported) {
    toast(t("tts.unsupportedSystem"), true);
    return;
  }
  if (state.download) {
    toast(t("err.downloadBusy"), true);
    return;
  }
  const accepted = ask(t("tts.licenseTitle"), t("tts.licenseText"), t("tts.accept"));
  const link = create("a", "license-link", t("tts.licenseLink"));
  link.href = speech.licenseUrl;
  $("confirmText").append(create("br"), create("br"), link);
  if (!(await accepted)) return;
  if ($("settingsDialog").open) $("settingsDialog").close();
  const result = await run(() => call("speech.install"));
  if (result) state.settings.speech = result;
}

function renderTtsProvider() {
  const online = $("setTtsProvider").value === "online";
  $("ttsOnlineBox").hidden = !online;
  $("ttsLocalBox").hidden = online;
}

function renderSpeechSettings(speech) {
  $("setTtsProvider").value = speech.provider;
  $("setTtsUrl").value = speech.online.url;
  $("setTtsKey").value = "";
  $("setTtsKey").placeholder = speech.online.hasKey ? "••••••••" : "";
  $("setTtsKeyClear").checked = false;
  $("setTtsModel").value = speech.online.model;
  $("setTtsVoice").value = speech.online.voice;
  renderTtsProvider();
  $("speechState").textContent = t(!speech.supported ? "tts.unsupportedSystem"
    : speech.localInstalled ? "tts.installed" : "tts.notInstalled");
  $("speechInstallButton").hidden = speech.localInstalled || !speech.supported;
  const voices = speech.voices.map((voice) => {
    const option = create("option", "", t("tts.voiceName", voice));
    option.value = voice;
    return option;
  });
  $("setSpeechVoice").replaceChildren(...voices);
  $("setSpeechVoice").value = speech.voice;
  fillSelect($("setSpeechSpeed"), speech.speeds, speech.speed);
  for (const option of $("setSpeechSpeed").options)
    option.textContent = Number(option.value).toLocaleString(state.language) + "×";
  $("setSpeechAutoRead").checked = speech.autoRead;
  $("speechLicense").href = speech.licenseUrl;
}

/* ================= suara masuk ================= */

const BAR_COUNT = 28;

function renderRecorder() {
  const rec = state.rec;
  $("recorder").hidden = !rec;
  $("input").hidden = !!rec;
  $("micButton").classList.toggle("recording", rec?.phase === "recording");
  $("micButton").disabled = rec?.phase === "recognizing";
  $("recCancel").hidden = rec?.phase !== "recording";
  $("recDone").hidden = rec?.phase !== "recording";
  if (rec?.phase === "recognizing") $("recStatus").textContent = t("stt.recognizing");
}

function pushLevel(level) {
  const rec = state.rec;
  rec.levels.push(Math.min(1, level));
  if (rec.levels.length > BAR_COUNT) rec.levels.shift();
  const bars = $("recBars").children;
  rec.levels.forEach((value, i) => (bars[BAR_COUNT - rec.levels.length + i].style.height = 4 + value * 26 + "px"));
}

function tickRecorder() {
  const seconds = Math.floor((Date.now() - state.rec.started) / 1000);
  $("recStatus").textContent = t("stt.recording") + " " + Math.floor(seconds / 60) + ":" + String(seconds % 60).padStart(2, "0");
}

async function toggleMic() {
  if (state.rec?.phase === "recording") return finishRecording(false);
  if (state.rec) return;
  const stt = state.settings.stt;
  if (!stt.installed) return installStt(stt.model);

  stopSpeech(); // jangan merekam suara dari speaker
  const started = await run(async () => {
    await call("stt.start");
    return true;
  });
  if (!started) return;
  $("recBars").replaceChildren(...Array.from({ length: BAR_COUNT }, () => create("span")));
  state.rec = { phase: "recording", started: Date.now(), levels: [], timer: setInterval(tickRecorder, 250) };
  tickRecorder();
  renderRecorder();
}

async function finishRecording(cancel) {
  const rec = state.rec;
  if (rec?.phase !== "recording") return;
  clearInterval(rec.timer);
  rec.phase = cancel ? "cancelling" : "recognizing";
  renderRecorder();
  const result = await run(() => call("stt.stop", { cancel }));
  state.rec = null;
  renderRecorder();
  if (cancel || !result) return;
  const input = $("input");
  input.value = (input.value.trim() ? input.value.trimEnd() + " " : "") + result.text;
  resizeInput();
  renderComposer();
  input.focus();
  if (state.settings.stt.autoSend) send();
}

async function installStt(modelId) {
  if (state.download) {
    toast(t("err.downloadBusy"), true);
    return;
  }
  const stt = state.settings.stt;
  if (!stt.supported) {
    toast(t("tts.unsupportedSystem"), true);
    return;
  }
  const model = stt.models.find((m) => m.id === modelId) || stt.models[0];
  if (!(await ask(t("stt.installTitle"), t("stt.installText", model.mb), t("common.download")))) return;
  if ($("settingsDialog").open) $("settingsDialog").close();
  const result = await run(() => call("stt.install", { model: model.id }));
  if (result) state.settings.stt = result;
}

function renderSttSettings(stt) {
  const models = stt.models.map((model) => {
    const option = create("option", "", model.name + (model.installed ? " ✓" : ""));
    option.value = model.id;
    return option;
  });
  $("setSttModel").replaceChildren(...models);
  $("setSttModel").value = stt.model;
  const languages = [["ui", t("stt.languageUi")], ["auto", t("stt.languageAuto")], ...stt.languages.map((l) => [l.code, l.name])];
  $("setSttLanguage").replaceChildren(...languages.map(([value, text]) => {
    const option = create("option", "", text);
    option.value = value;
    return option;
  }));
  $("setSttLanguage").value = stt.language;
  $("setSttDevice").replaceChildren(...["", ...stt.devices].map((name) => {
    const option = create("option", "", name || t("stt.deviceDefault"));
    option.value = name;
    return option;
  }));
  $("setSttDevice").value = stt.device;
  $("setSttAutoSend").checked = stt.autoSend;
  renderSttState();
}

function renderSttState() {
  const stt = state.settings.stt;
  const chosen = stt.models.find((m) => m.id === $("setSttModel").value);
  $("sttState").textContent = t(!stt.supported ? "tts.unsupportedSystem" : chosen?.installed ? "stt.installed" : "stt.notInstalled");
  $("sttInstallButton").hidden = !stt.supported || !!chosen?.installed;
}

/* ================= pengaturan ================= */

function fillSelect(select, values, current) {
  const all = values.includes(current) ? values : [...values, current];
  select.replaceChildren(...all.map((value) => {
    const option = create("option", "", String(value));
    option.value = value;
    return option;
  }));
  select.value = current;
}

async function openSettings() {
  const settings = await run(() => call("settings.get"));
  if (!settings) return;
  state.settings = settings;
  $("setLanguage").replaceChildren(...settings.languages.map((language) => {
    const option = create("option", "", language.name);
    option.value = language.code;
    option.lang = language.code;
    return option;
  }));
  $("setLanguage").value = settings.language;
  renderSpeechSettings(settings.speech);
  renderSttSettings(settings.stt);
  $("setGpu").checked = settings.useGpu;
  $("setThinking").checked = settings.thinking;
  fillSelect($("setContext"), settings.contextSizes, settings.contextSize);
  fillSelect($("setThreads"), Array.from({ length: settings.maxThreads }, (_, i) => i + 1), settings.threads);
  $("setModelsFolder").value = settings.modelsFolder;
  $("setServerPath").value = settings.serverPath || "";
  $("settingsError").hidden = true;
  $("settingsDialog").showModal();
}

async function saveSettings(event) {
  event.preventDefault();
  const save = $("saveSettingsButton");
  save.disabled = true;
  save.textContent = t("common.saving");
  const result = await run(() => call("settings.save", {
    language: $("setLanguage").value,
    speechVoice: Number($("setSpeechVoice").value),
    speechSpeed: Number($("setSpeechSpeed").value),
    speechAutoRead: $("setSpeechAutoRead").checked,
    ttsProvider: $("setTtsProvider").value,
    ttsUrl: $("setTtsUrl").value,
    ttsKey: $("setTtsKey").value,
    ttsKeyClear: $("setTtsKeyClear").checked,
    ttsModel: $("setTtsModel").value,
    ttsVoice: $("setTtsVoice").value,
    sttModel: $("setSttModel").value,
    sttLanguage: $("setSttLanguage").value,
    sttDevice: $("setSttDevice").value,
    sttAutoSend: $("setSttAutoSend").checked,
    useGpu: $("setGpu").checked,
    thinking: $("setThinking").checked,
    contextSize: Number($("setContext").value),
    threads: Number($("setThreads").value),
    modelsFolder: $("setModelsFolder").value,
    serverPath: $("setServerPath").value,
  }), $("settingsError"));
  save.disabled = false;
  save.textContent = t("common.save");
  if (!result) return;
  state.settings = result;
  $("settingsDialog").close();
  toast(t("settings.saved"));
}

/* ================= pasang event ================= */

function closeSidebarOnNarrow() {
  if (window.innerWidth <= 720) $("app").classList.add("sidebar-closed");
}

function showTab(name) {
  for (const tab of document.querySelectorAll("[data-tab]")) tab.classList.toggle("active", tab.dataset.tab === name);
  for (const panel of document.querySelectorAll("[data-panel]")) panel.hidden = panel.dataset.panel !== name;
}

async function openModels() {
  $("modelsError").hidden = true;
  $("modelsDialog").showModal();
  const models = await run(() => call("models.list"), $("modelsError"));
  if (models) events.models(models);
}

function wire() {
  $("newChatButton").addEventListener("click", newChat);
  $("chatFilter").addEventListener("input", renderChatList);
  $("sidebarToggle").addEventListener("click", () => $("app").classList.toggle("sidebar-closed"));
  $("modelsButton").addEventListener("click", openModels);
  $("settingsButton").addEventListener("click", openSettings);
  $("folderButton").addEventListener("click", () => run(() => call("open.chatsFolder")));
  $("aboutButton").addEventListener("click", () => $("aboutDialog").showModal());
  $("modelSelect").addEventListener("change", (e) => useModel(e.target.value));
  $("reloadButton").addEventListener("click", async () => {
    const models = await run(() => call("models.reload"));
    if (models) events.models(models);
  });
  $("bannerButton").addEventListener("click", () =>
    state.status.state === "engine-missing" ? installEngine() : openModels());

  $("sendButton").addEventListener("click", send);
  $("input").addEventListener("input", () => {
    resizeInput();
    renderComposer();
  });
  $("input").addEventListener("keydown", (e) => {
    if (e.key === "Enter" && !e.shiftKey && !e.isComposing) {
      e.preventDefault();
      if (!state.generation) send();
    }
  });
  $("input").addEventListener("paste", (e) => {
    const item = [...e.clipboardData.items].find((i) => i.type.startsWith("image/"));
    if (!item) return;
    e.preventDefault();
    attachFile(item.getAsFile());
  });
  $("attachButton").addEventListener("click", () => $("fileInput").click());
  $("fileInput").addEventListener("change", (e) => attachFile(e.target.files[0]));
  $("attachmentRemove").addEventListener("click", () => setImage(null));
  window.addEventListener("dragover", (e) => {
    e.preventDefault();
    $("composer").classList.add("dragging");
  });
  window.addEventListener("dragleave", (e) => {
    if (!e.relatedTarget) $("composer").classList.remove("dragging");
  });
  window.addEventListener("drop", (e) => {
    e.preventDefault();
    $("composer").classList.remove("dragging");
    attachFile(e.dataTransfer.files[0]);
  });
  $("searchMode").addEventListener("change", (e) =>
    run(() => call("settings.setSearchMode", { mode: Number(e.target.value) })));

  $("agentMode").addEventListener("change", (e) =>
    run(() => call("settings.setAgent", { on: e.target.checked })));
  $("agentToggle").addEventListener("contextmenu", (e) => {
    e.preventDefault();
    run(() => call("open.agentFolder"));
  });

  for (const tab of document.querySelectorAll("[data-tab]"))
    tab.addEventListener("click", () => showTab(tab.dataset.tab));
  for (const close of document.querySelectorAll("[data-close]"))
    close.addEventListener("click", () => close.closest("dialog").close());
  $("confirmNo").addEventListener("click", () => $("confirmDialog").close("no"));
  $("confirmYes").addEventListener("click", () => $("confirmDialog").close("yes"));

  $("hfForm").addEventListener("submit", (e) => {
    e.preventDefault();
    const query = $("hfQuery").value.trim();
    if (query) searchHuggingFace(query);
  });
  $("modelsFolderButton").addEventListener("click", () => run(() => call("open.modelsFolder"), $("modelsError")));

  $("settingsForm").addEventListener("submit", saveSettings);
  $("speechInstallButton").addEventListener("click", installSpeech);
  $("setTtsProvider").addEventListener("change", renderTtsProvider);
  $("sttInstallButton").addEventListener("click", () => installStt($("setSttModel").value));
  $("setSttModel").addEventListener("change", () => {
    const stt = state.settings.stt;
    const copy = { ...stt, model: $("setSttModel").value };
    $("sttInstallButton").hidden = !stt.supported || !!stt.models.find((m) => m.id === copy.model)?.installed;
    $("sttState").textContent = t(stt.models.find((m) => m.id === copy.model)?.installed ? "stt.installed" : "stt.notInstalled");
  });
  $("micButton").addEventListener("click", toggleMic);
  $("recDone").addEventListener("click", () => finishRecording(false));
  $("recCancel").addEventListener("click", () => finishRecording(true));
  $("pickModelsFolder").addEventListener("click", async () => {
    const path = await run(() => call("dialog.modelsFolder"), $("settingsError"));
    if (path) $("setModelsFolder").value = path;
  });
  $("pickServerPath").addEventListener("click", async () => {
    const path = await run(() => call("dialog.serverPath"), $("settingsError"));
    if (path) $("setServerPath").value = path;
  });
  $("profileForm").addEventListener("submit", saveProfile);
  $("pfReset").addEventListener("click", resetProfile);
  $("pfPickLora").addEventListener("click", async () => {
    const path = await run(() => call("dialog.loraFile"), $("profileError"));
    if (path) $("pfLora").value = path;
  });
  $("pfClearLora").addEventListener("click", () => ($("pfLora").value = ""));
  $("clearServerPath").addEventListener("click", () => ($("setServerPath").value = ""));

  $("imageViewer").addEventListener("click", () => ($("imageViewer").hidden = true));
  document.addEventListener("keydown", (e) => {
    if (e.key === "Escape") {
      $("imageViewer").hidden = true;
      if (state.rec?.phase === "recording") finishRecording(true);
    }
    if (e.key === "Enter" && state.rec?.phase === "recording") {
      e.preventDefault();
      finishRecording(false);
    }
    if (e.ctrlKey && e.key.toLowerCase() === "n") {
      e.preventDefault();
      if (!document.querySelector("dialog[open]")) newChat();
    }
  });
  // Link dibuka di browser biasa; halaman aplikasi tidak pernah berpindah.
  document.addEventListener("click", (e) => {
    const link = e.target.closest("a");
    if (!link) return;
    e.preventDefault();
    run(() => call("open.link", { url: link.href }));
  });
  document.addEventListener("auxclick", (e) => e.target.closest("a") && e.preventDefault());
}

async function start() {
  wire();
  closeSidebarOnNarrow();
  const data = await run(() => call("init"));
  if (!data) return;
  Object.assign(state, {
    chats: data.chats,
    chatsFolder: data.chatsFolder,
    recommended: data.recommended,
    settings: data.settings,
    models: data.models,
    status: data.status,
    engineBuild: data.engineBuild,
  });
  applyLanguage(data.language);
  $("searchMode").value = data.settings.searchMode;
  $("agentMode").checked = data.settings.agent;
  $("aboutBuild").textContent = data.engineBuild;
  $("aboutChatsFolder").textContent = data.chatsFolder;
  renderRecommended();
  renderModels();
  renderStatus();
  renderChatList();
  if (data.generatingChatId) {
    state.generation = { chatId: data.generatingChatId, status: "", text: "" };
    await openChat(data.generatingChatId);
  }
  $("input").focus();
  await run(() => call("ready"));
}

start();
