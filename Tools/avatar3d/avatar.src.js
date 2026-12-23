// Penampil avatar VRM 3D: pose santai, napas, kedip, mengikuti kursor, ekspresi, dan lip-sync dari audio.
import * as THREE from "three";
import { GLTFLoader } from "three/examples/jsm/loaders/GLTFLoader.js";
import { VRMLoaderPlugin, VRMUtils } from "@pixiv/three-vrm";

const damp = (current, target, rate, dt) => current + (target - current) * (1 - Math.exp(-rate * dt));

/** Kata kunci sederhana untuk menebak ekspresi dari teks jawaban. */
const MOODS = [
  ["happy", /(haha|hehe|wkwk|senang|bagus|hebat|selamat|terima kasih|makasih|mantap|suka|great|glad|happy|awesome|thanks|love|wonderful|嬉しい|ありがとう|开心|谢谢|😊|😄|😂|🥰|!)/i],
  ["sad", /(maaf|sayang sekali|sedih|sayangnya|turut|sorry|unfortunately|sad|regret|apolog|ごめん|残念|抱歉|遗憾|😢|😞)/i],
  ["angry", /(marah|kesal|menyebalkan|angry|annoy|furious|怒)/i],
  ["relaxed", /(santai|tenang|pelan|calm|relax|take it easy)/i],
];

export function guessMood(text) {
  for (const [name, pattern] of MOODS)
    if (pattern.test(text)) return name;
  return "neutral";
}

class Avatar {
  constructor(canvas) {
    this.canvas = canvas;
    this.renderer = new THREE.WebGLRenderer({ canvas, alpha: true, antialias: true, powerPreference: "high-performance" });
    this.renderer.setPixelRatio(Math.min(window.devicePixelRatio || 1, 2));
    this.renderer.outputColorSpace = THREE.SRGBColorSpace;
    this.scene = new THREE.Scene();
    this.camera = new THREE.PerspectiveCamera(26, 1, 0.05, 20);
    const key = new THREE.DirectionalLight(0xffffff, Math.PI * 0.9);
    key.position.set(0.6, 1.2, 1.4);
    this.scene.add(key, new THREE.AmbientLight(0xffffff, 0.9));
    this.clock = new THREE.Clock();
    this.vrm = null;
    this.state = "idle";
    this.mood = "neutral";
    this.moodWeight = 0;
    this.mouth = { aa: 0, ih: 0, ou: 0, ee: 0, oh: 0 };
    this.analyser = null;
    this.buffer = null;
    this.spectrum = null;
    this.blinkAt = 2;
    this.blink = 0;
    this.pointer = { x: 0, y: 0 };
    this.look = { x: 0, y: 0 };
    this.time = 0;
    this.running = false;
    this.disposed = false;
    this.onPointer = (e) => {
      const rect = this.canvas.getBoundingClientRect();
      this.pointer.x = THREE.MathUtils.clamp(((e.clientX - rect.left) / rect.width) * 2 - 1, -1, 1);
      this.pointer.y = THREE.MathUtils.clamp(((e.clientY - rect.top) / rect.height) * 2 - 1, -1, 1);
    };
    window.addEventListener("pointermove", this.onPointer);
    this.resizer = new ResizeObserver(() => this.resize());
    this.resizer.observe(canvas);
    this.resize();
  }

  resize() {
    const w = Math.max(1, this.canvas.clientWidth), h = Math.max(1, this.canvas.clientHeight);
    this.renderer.setSize(w, h, false);
    this.camera.aspect = w / h;
    this.camera.updateProjectionMatrix();
  }

  async load(url, onProgress) {
    const loader = new GLTFLoader();
    loader.register((parser) => new VRMLoaderPlugin(parser));
    const gltf = await loader.loadAsync(url, (e) => e.total && onProgress?.(e.loaded / e.total));
    const vrm = gltf.userData.vrm;
    if (!vrm) throw new Error("Bukan file VRM.");
    if (this.disposed) { VRMUtils.deepDispose(gltf.scene); return; }
    VRMUtils.removeUnnecessaryVertices(gltf.scene);
    VRMUtils.combineSkeletons?.(gltf.scene);
    VRMUtils.rotateVRM0(vrm); // VRM 0.x menghadap -Z; samakan dengan 1.0
    for (const o of vrm.scene.children) o.traverse((n) => (n.frustumCulled = false));
    this.unload();
    this.vrm = vrm;
    this.scene.add(vrm.scene);
    this.relax();
    vrm.scene.updateMatrixWorld(true);
    const head = vrm.humanoid.getNormalizedBoneNode("head");
    const hp = head.getWorldPosition(new THREE.Vector3());
    // Bingkai setengah badan: wajah di sepertiga atas, dada terlihat.
    this.target = new THREE.Vector3(0, hp.y - 0.1, 0);
    this.camera.position.set(0, hp.y - 0.08, 1.9);
    this.camera.lookAt(this.target);
    this.start();
  }

  unload() {
    if (!this.vrm) return;
    this.scene.remove(this.vrm.scene);
    VRMUtils.deepDispose(this.vrm.scene);
    this.vrm = null;
  }

  /** Model VRM berpose T; turunkan lengan agar tampak santai. */
  relax() {
    const h = this.vrm.humanoid;
    const set = (bone, x, y, z) => {
      const n = h.getNormalizedBoneNode(bone);
      if (n) n.rotation.set(x, y, z);
    };
    this.rest = { leftUpperArm: [0.1, 0, 1.28], rightUpperArm: [0.1, 0, -1.28],
      leftLowerArm: [0, 0, 0.12], rightLowerArm: [0, 0, -0.12],
      leftHand: [0, 0, 0.08], rightHand: [0, 0, -0.08] };
    for (const [bone, r] of Object.entries(this.rest)) set(bone, ...r);
  }

  setState(state) { this.state = state; }
  setMood(mood) { this.mood = mood; }
  setAnalyser(analyser) {
    this.analyser = analyser;
    this.buffer = analyser ? new Float32Array(analyser.fftSize) : null;
    this.spectrum = analyser ? new Uint8Array(analyser.frequencyBinCount) : null;
  }

  start() {
    if (this.running) return;
    this.running = true;
    this.clock.start();
    const frame = () => {
      if (!this.running) return;
      requestAnimationFrame(frame);
      this.update(Math.min(this.clock.getDelta(), 0.1));
      this.renderer.render(this.scene, this.camera);
    };
    frame();
  }

  stop() { this.running = false; }

  /** Dari audio yang sedang diputar: seberapa terbuka mulut dan bentuk vokalnya. */
  mouthTarget() {
    const out = { aa: 0, ih: 0, ou: 0, ee: 0, oh: 0 };
    if (!this.analyser || this.state !== "speaking") return out;
    this.analyser.getFloatTimeDomainData(this.buffer);
    let sum = 0;
    for (const v of this.buffer) sum += v * v;
    const rms = Math.sqrt(sum / this.buffer.length);
    const open = THREE.MathUtils.clamp((rms - 0.012) * 7, 0, 1);
    if (open <= 0.02) return out;
    this.analyser.getByteFrequencyData(this.spectrum);
    const hz = this.analyser.context.sampleRate / this.analyser.fftSize;
    let total = 0, weighted = 0;
    for (let i = 2; i < this.spectrum.length; i++) {
      const f = i * hz;
      if (f > 4000) break;
      total += this.spectrum[i];
      weighted += this.spectrum[i] * f;
    }
    const centroid = total > 0 ? weighted / total : 800;
    // Pusat energi rendah: o/u; menengah: a; tinggi: i/e.
    if (centroid < 650) { out.ou = open * 0.7; out.oh = open * 0.4; }
    else if (centroid < 1150) { out.aa = open; out.oh = open * 0.2; }
    else if (centroid < 1700) { out.aa = open * 0.6; out.ee = open * 0.5; }
    else { out.ih = open * 0.7; out.ee = open * 0.4; }
    return out;
  }

  update(dt) {
    const vrm = this.vrm;
    if (!vrm) return;
    this.time += dt;
    const t = this.time;
    const h = vrm.humanoid;
    const bone = (n) => h.getNormalizedBoneNode(n);
    const ex = vrm.expressionManager;

    // Mulut
    const target = this.mouthTarget();
    for (const k of Object.keys(this.mouth)) {
      this.mouth[k] = damp(this.mouth[k], target[k], 28, dt);
      ex.setValue(k, this.mouth[k]);
    }

    // Kedip acak
    this.blinkAt -= dt;
    if (this.blinkAt <= 0) { this.blink = 1; this.blinkAt = 2 + Math.random() * 3.5; }
    const blinkValue = this.blink > 0 ? Math.sin((1 - this.blink) * Math.PI) : 0;
    this.blink = Math.max(0, this.blink - dt * 7);
    ex.setValue("blink", blinkValue);

    // Ekspresi: berubah halus dan kembali netral saat tidak berbicara
    const wanted = this.state === "speaking" ? this.mood : "neutral";
    for (const name of ["happy", "sad", "angry", "relaxed"]) {
      const goal = wanted === name ? (name === "happy" ? 0.55 : 0.45) : 0;
      const value = damp(ex.getValue(name) || 0, goal, 4, dt);
      ex.setValue(name, value);
    }

    // Napas dan gerak badan
    const breath = Math.sin(t * 1.9);
    const chest = bone("chest") || bone("spine");
    if (chest) chest.rotation.x = breath * 0.012;
    const spine = bone("spine");
    if (spine) spine.rotation.z = Math.sin(t * 0.55) * 0.015;
    const sh = this.rest;
    for (const side of ["left", "right"]) {
      const n = bone(side + "UpperArm");
      if (n) n.rotation.z = sh[side + "UpperArm"][2] + breath * 0.012 * (side === "left" ? 1 : -1);
    }

    // Arah pandang dan kepala
    this.look.x = damp(this.look.x, this.pointer.x, 3, dt);
    this.look.y = damp(this.look.y, this.pointer.y, 3, dt);
    let yaw = this.look.x * 0.35, pitch = this.look.y * 0.22, roll = Math.sin(t * 0.7) * 0.025;
    if (this.state === "listening") { roll += 0.07 + Math.sin(t * 1.3) * 0.02; pitch -= 0.03; }
    else if (this.state === "thinking") { yaw += 0.22; pitch -= 0.14; roll -= 0.05; }
    else if (this.state === "speaking") {
      const energy = (this.mouth.aa + this.mouth.oh + this.mouth.ee) * 0.5;
      pitch += Math.sin(t * 3.1) * 0.025 * (0.4 + energy);
      yaw += Math.sin(t * 1.7) * 0.05;
    }
    const neck = bone("neck"), head = bone("head");
    if (neck) neck.rotation.set(pitch * 0.4, yaw * 0.4, roll * 0.4);
    if (head) head.rotation.set(pitch * 0.6, yaw * 0.6, roll * 0.6);
    for (const side of ["left", "right"]) {
      const eye = bone(side + "Eye");
      if (eye) eye.rotation.set(this.look.y * 0.12, this.look.x * 0.18, 0);
    }
    vrm.update(dt);
  }

  dispose() {
    this.disposed = true;
    this.running = false;
    window.removeEventListener("pointermove", this.onPointer);
    this.resizer.disconnect();
    this.unload();
    this.renderer.dispose();
  }
}

window.Avatar3D = { create: (canvas) => new Avatar(canvas), guessMood };
