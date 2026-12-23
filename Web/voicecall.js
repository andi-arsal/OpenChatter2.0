"use strict";

/* ================= Panggilan suara dengan avatar 3D =================
   Alur: dengarkan (deteksi diam) -> kenali suara (STT) -> kirim ke chat -> bacakan jawaban (TTS)
   sambil menggerakkan mulut avatar. Memakai app.js: call, run, send, state, t, toast, events. */

const vc = {
  active: false,
  phase: "",          // listening | thinking | speaking | muted
  avatar: null,
  scriptPromise: null,
  ctx: null,          // AudioContext khusus panggilan
  analyser: null,
  session: 0,         // naik setiap panggilan/giliran baru agar proses lama berhenti sendiri
  muted: false,
  heard: false,
  quietSince: 0,
  loudBlocks: 0,
  floor: 0.02,
  savedAutoRead: false,
  waitDone: null,
  playing: null,
};

const VC_AVATAR_KEY = "oc.avatar";
const VC_SILENCE_MS = 1100;   // diam selama ini = giliran bicara selesai
const VC_MIN_LEVEL = 0.1;

function vcLoadScript() {
  vc.scriptPromise ??= new Promise((resolve, reject) => {
    const script = document.createElement("script");
    script.src = "vendor/avatar3d.js";
    script.onload = resolve;
    script.onerror = () => { vc.scriptPromise = null; reject(new Error(t("call.webgl"))); };
    document.head.append(script);
  });
  return vc.scriptPromise;
}

function vcSetPhase(phase) {
  vc.phase = phase;
  $("callState").textContent = t("call." + phase);
  vc.avatar?.setState(phase === "listening" || phase === "thinking" || phase === "speaking" ? phase : "idle");
  $("callMute").classList.toggle("listening", phase === "listening");
  if (phase !== "listening") $("callMute").style.removeProperty("--level");
  $("callSkip").disabled = phase !== "speaking";
}

function vcCaption(text, mine) {
  $("callCaption").textContent = text;
  $("callCaption").classList.toggle("me", !!mine);
}

/* ---------- membuka & menutup ---------- */

async function openCall() {
  if (vc.active) return;
  if (state.status.state !== "ready") return toast(t("call.needModel"), true);
  if (state.generation) return toast(t("composer.busy"), true);
  const stt = state.settings.stt, speech = state.settings.speech;
  if (!stt?.installed) return installStt(stt?.model);
  if (!speech?.installed) return installSpeech();

  vc.active = true;
  const session = ++vc.session;
  vc.muted = false;
  vc.savedAutoRead = !!speech.autoRead;
  speech.autoRead = false; // jawaban dibacakan oleh avatar, bukan tombol baca
  stopSpeech();
  vc.ctx ??= new AudioContext();
  vc.ctx.resume().catch(() => {});
  vc.analyser = vc.ctx.createAnalyser();
  vc.analyser.fftSize = 1024;
  vc.analyser.smoothingTimeConstant = 0.4;
  vc.analyser.connect(vc.ctx.destination);

  $("callOverlay").hidden = false;
  $("callLoading").hidden = false;
  $("callLoading").textContent = t("call.loadingAvatar");
  vcSetPhase("thinking");
  vcCaption("");
  await run(() => call("call.mode", { on: true }));

  try {
    await vcLoadScript();
    const names = await call("avatar.list");
    if (!names.length) throw new Error(t("call.noAvatar"));
    const saved = localStorage.getItem(VC_AVATAR_KEY);
    const chosen = names.includes(saved) ? saved : names[0];
    $("callAvatar").replaceChildren(...names.map((n) => {
      const option = create("option", "", n.replace(/\.vrm$/i, ""));
      option.value = n;
      return option;
    }));
    $("callAvatar").value = chosen;
    try { vc.avatar = window.Avatar3D.create($("callCanvas")); }
    catch { throw new Error(t("call.webgl")); }
    vc.avatar.setAnalyser(vc.analyser);
    await vcLoadAvatar(chosen);
  } catch (error) {
    if (vc.session === session) {
      toast(error.message, true);
      endCall();
    }
    return;
  }
  if (vc.session !== session) return;
  $("callLoading").hidden = true;
  vcListen();
}

async function vcLoadAvatar(name) {
  $("callLoading").hidden = false;
  $("callLoading").textContent = t("call.loadingAvatar");
  try {
    await vc.avatar.load("avatars/" + encodeURIComponent(name), (p) =>
      ($("callLoading").textContent = t("call.loadingAvatar") + " " + Math.round(p * 100) + "%"));
    localStorage.setItem(VC_AVATAR_KEY, name);
  } catch (error) {
    toast(error.message || t("call.noAvatar"), true);
  }
  $("callLoading").hidden = true;
  vc.avatar?.setState(vc.phase === "listening" || vc.phase === "thinking" || vc.phase === "speaking" ? vc.phase : "idle");
}

async function endCall() {
  if (!vc.active) return;
  vc.active = false;
  vc.session++;
  vc.playing?.stop?.();
  vc.waitDone?.(null);
  await run(() => call("stt.stop", { cancel: true })).catch?.(() => {});
  if (state.generation) await run(() => call("chat.stop"));
  await run(() => call("call.mode", { on: false }));
  if (state.settings.speech) state.settings.speech.autoRead = vc.savedAutoRead;
  vc.avatar?.dispose();
  vc.avatar = null;
  vc.analyser?.disconnect();
  vc.analyser = null;
  $("callOverlay").hidden = true;
  vcCaption("");
}

/* ---------- mendengarkan ---------- */

async function vcListen() {
  if (!vc.active) return;
  const session = vc.session;
  if (vc.muted) return vcSetPhase("muted");
  vc.heard = false;
  vc.loudBlocks = 0;
  vc.quietSince = 0;
  try {
    await call("stt.start");
  } catch (error) {
    if (vc.session === session) {
      toast(error.message, true);
      endCall();
    }
    return;
  }
  if (vc.session !== session) {
    // Panggilan ditutup selagi mikrofon dibuka.
    call("stt.stop", { cancel: true }).catch(() => {});
    return;
  }
  vcSetPhase("listening");
  vc.avatar?.setMood("neutral");
}

/** Dipanggil tiap 100 ms dari event stt.level: mendeteksi mulai dan berhentinya orang bicara. */
function vcOnLevel(level) {
  if (!vc.active || vc.phase !== "listening") return;
  $("callMute").style.setProperty("--level", Math.min(1, level).toFixed(2));
  const threshold = Math.max(VC_MIN_LEVEL, vc.floor * 3);
  const now = performance.now();
  if (level > threshold) {
    vc.loudBlocks++;
    if (vc.loudBlocks >= 2) vc.heard = true;
    vc.quietSince = 0;
  } else {
    vc.loudBlocks = 0;
    if (!vc.heard) vc.floor = vc.floor * 0.95 + level * 0.05; // pelajari kebisingan latar
    else if (!vc.quietSince) vc.quietSince = now;
    else if (now - vc.quietSince > VC_SILENCE_MS) vcFinishTurn();
  }
}

async function vcFinishTurn() {
  if (vc.phase !== "listening") return;
  const session = vc.session;
  vcSetPhase("thinking"); // sekaligus mencegah vcOnLevel memanggil fungsi ini dua kali
  let result = null;
  try {
    result = await call("stt.stop", { cancel: false });
  } catch {
    // terlalu pendek / tidak ada ucapan: dengarkan lagi diam-diam
  }
  if (vc.session !== session) return;
  const text = result?.text?.trim();
  if (!text) return vcListen();
  vcCaption(text, true);
  await vcAsk(text, session);
}

/* ---------- bertanya & menjawab ---------- */

async function vcAsk(text, session) {
  $("input").value = text;
  await send();
  if (vc.session !== session) return;
  const generation = state.generation;
  if (!generation) { // gagal terkirim; pesannya sudah ditampilkan sebagai toast
    $("input").value = "";
    return vcListen();
  }
  const done = await new Promise((resolve) => { vc.waitDone = resolve; });
  vc.waitDone = null;
  if (vc.session !== session) return;
  const message = done?.message;
  if (!message || message.note || !message.content?.trim()) {
    if (message?.note) toast(message.note, true);
    return vcListen();
  }
  await vcSpeak(message.content, session);
  if (vc.session === session) vcListen();
}

async function vcSpeak(text, session) {
  vcSetPhase("speaking");
  vc.avatar?.setMood(window.Avatar3D.guessMood(text));
  vcCaption(text.replace(/[*_`#>]/g, "").trim());
  const turn = { cancelled: false, source: null, stop() { turn.cancelled = true; try { turn.source?.stop(); } catch { /* selesai */ } } };
  vc.playing = turn;
  try {
    await vc.ctx.resume();
    const plan = await call("speech.prepare", { text });
    const make = async (chunk) => {
      const result = await call("speech.synthesize", { text: chunk, language: plan.language });
      const bytes = Uint8Array.from(atob(result.audio), (c) => c.charCodeAt(0));
      return vc.ctx.decodeAudioData(bytes.buffer);
    };
    let next = make(plan.chunks[0]);
    for (let i = 0; i < plan.chunks.length && !turn.cancelled && vc.session === session; i++) {
      const buffer = await next;
      if (turn.cancelled || vc.session !== session) break;
      if (i + 1 < plan.chunks.length) {
        next = make(plan.chunks[i + 1]);
        next.catch(() => {});
      }
      await new Promise((resolve) => {
        const source = vc.ctx.createBufferSource();
        source.buffer = buffer;
        source.connect(vc.analyser);
        source.onended = resolve;
        turn.source = source;
        source.start();
      });
    }
  } catch (error) {
    if (!turn.cancelled && !error.cancelled && vc.session === session) toast(error.message, true);
  }
  if (vc.playing === turn) vc.playing = null;
}

/* ---------- kontrol ---------- */

async function vcToggleMute() {
  if (!vc.active) return;
  vc.muted = !vc.muted;
  $("callMute").classList.toggle("on", vc.muted);
  $("callMute").replaceChildren(icon(vc.muted ? "mic-off" : "mic"));
  if (vc.muted && vc.phase === "listening") {
    vc.session++; // hentikan giliran sekarang
    await run(() => call("stt.stop", { cancel: true }));
    vcSetPhase("muted");
  } else if (!vc.muted && vc.phase === "muted") {
    vcListen();
  }
}

function vcInterrupt() {
  if (vc.phase === "speaking") vc.playing?.stop(); // vcAsk lalu lanjut mendengarkan
}

// Menyambungkan ke event app.js tanpa mengubah kodenya.
{
  const wrap = (name, after) => {
    const original = events[name];
    events[name] = (data) => { original?.(data); after(data); };
  };
  wrap("stt.level", ({ level }) => vcOnLevel(level));
  wrap("stt.limit", () => {
    // Batas rekaman: tutup giliran sekarang dengan apa yang sudah terdengar.
    if (vc.active && vc.phase === "listening") vcFinishTurn();
  });
  wrap("generation.done", (data) => {
    if (vc.active && vc.waitDone && state.generation === null) vc.waitDone(data);
  });
  wrap("generation.discarded", () => vc.waitDone?.(null));
}

$("callButton").addEventListener("click", openCall);
$("callEnd").addEventListener("click", endCall);
$("callClose").addEventListener("click", endCall);
$("callMute").addEventListener("click", vcToggleMute);
$("callSkip").addEventListener("click", vcInterrupt);
$("callCanvas").addEventListener("click", vcInterrupt);
$("callFolder").addEventListener("click", () => run(() => call("open.avatarsFolder")));
$("callAvatar").addEventListener("change", () => vc.avatar && vcLoadAvatar($("callAvatar").value));
document.addEventListener("keydown", (e) => {
  if (e.key === "Escape" && vc.active && !document.querySelector("dialog[open]")) endCall();
});
