/**
 * preview.js — интерактивный осмотр ВЭУ в браузере.
 *
 * Грузит те же .dae и текстуры, что лежат в Assets/WindTurbinePark, поэтому
 * превью честно показывает то, что увидит Unity. Управление: WASD, ПКМ —
 * обзор, E — лазать по лестнице (высоты берутся из манифеста генератора),
 * 1..8 — переключение между восьмью вариациями.
 */
import * as THREE from "three";
import { ColladaLoader } from "three/examples/jsm/loaders/ColladaLoader.js";

const ROOT = "../Assets/WindTurbinePark/";
const app = document.getElementById("app");
const loading = document.getElementById("loading");
const loadFill = document.getElementById("load-fill");

// ---------------------------------------------------------------- рендерер
const renderer = new THREE.WebGLRenderer({ antialias: false, powerPreference: "high-performance" });
renderer.setPixelRatio(1);
renderer.setSize(innerWidth, innerHeight);
renderer.outputColorSpace = THREE.SRGBColorSpace;
// «низкое» внутреннее разрешение — ретро-вид
const RENDER_SCALE = 0.62;
renderer.setPixelRatio(1);
renderer.setSize(innerWidth * RENDER_SCALE, innerHeight * RENDER_SCALE, false);
renderer.domElement.style.width = "100%";
renderer.domElement.style.height = "100%";
app.appendChild(renderer.domElement);

const scene = new THREE.Scene();
scene.background = new THREE.Color(0x8c9aa6);
scene.fog = new THREE.Fog(0x9aa6ac, 120, 780);

const camera = new THREE.PerspectiveCamera(62, innerWidth / innerHeight, 0.08, 1400);

// ---------------------------------------------------------------- свет
const sun = new THREE.DirectionalLight(0xfff3dd, 1.55);
sun.position.set(-0.55, 0.75, 0.35).multiplyScalar(100);
scene.add(sun);
const hemi = new THREE.HemisphereLight(0xa8c0d8, 0x5d5847, 0.85);
scene.add(hemi);
const fill = new THREE.DirectionalLight(0x9ab0c8, 0.25);
fill.position.set(60, 30, -70);
scene.add(fill);

// небо-градиент (плоскость за камерой не нужна — сфера)
{
  const skyGeo = new THREE.SphereGeometry(900, 16, 10);
  const skyMat = new THREE.ShaderMaterial({
    side: THREE.BackSide, depthWrite: false, fog: false,
    uniforms: {
      top: { value: new THREE.Color(0x5d7086) },
      mid: { value: new THREE.Color(0xa9b2b4) },
      bot: { value: new THREE.Color(0x6a6a58) },
    },
    vertexShader: `varying vec3 vP; void main(){ vP = position; gl_Position = projectionMatrix * modelViewMatrix * vec4(position,1.0);} `,
    fragmentShader: `varying vec3 vP; uniform vec3 top, mid, bot;
      void main(){ float h = normalize(vP).y;
        vec3 c = h > 0.0 ? mix(mid, top, pow(h, 0.7)) : mix(mid, bot, pow(-h, 0.5));
        gl_FragColor = vec4(c, 1.0); }`,
  });
  scene.add(new THREE.Mesh(skyGeo, skyMat));
}

// земля (грубая плита + газон), чтобы не было пустоты под ногами
{
  const g = new THREE.PlaneGeometry(1600, 1600, 1, 1);
  const m = new THREE.MeshLambertMaterial({ color: 0x6d7358 });
  const mesh = new THREE.Mesh(g, m);
  mesh.rotation.x = -Math.PI / 2;
  mesh.position.y = -0.04;
  scene.add(mesh);
}

// ---------------------------------------------------------------- состояние
const state = {
  manifest: null,
  current: null,        // { info, root, ladders, yawNode, rotorNode, blades }
  pos: new THREE.Vector3(14, 1.7, 18),
  vel: new THREE.Vector3(),
  yaw: 0.0, pitch: -0.06,
  onGround: true,
  climbing: null,       // { base: Vector3, face: Vector3, height, t }
  keys: new Set(),
  locked: false,
  objects: [],
};

const EYE = 1.68;
const WALK = 4.2, RUN = 7.4, GRAV = 22.0, JUMP = 6.4;
const CLIMB = 2.0;

// ---------------------------------------------------------------- загрузка
async function load() {
  const manifest = await fetch(ROOT + "wtg_manifest.json").then(r => r.json());
  state.manifest = manifest;

  const loader = new ColladaLoader();
  const texLoader = new THREE.TextureLoader();
  const texCache = new Map();

  let done = 0;
  const total = manifest.turbines.length;
  const btns = document.getElementById("variants");
  const list = [];

  for (const info of manifest.turbines) {
    const collada = await new Promise((res, rej) =>
      loader.load(ROOT + info.model, res, undefined, e => rej(new Error(info.model + ": " + e))));
    const root = collada.scene;
    root.name = "WTG_" + info.id;
    root.visible = false;
    scene.add(root);

    // материалы: точка + текстура из манифеста
    const matByName = new Map();
    for (const m of info.materials) {
      if (!texCache.has(m.texture)) {
        const t = texLoader.load(ROOT.replace("WindTurbinePark/", "") + m.texture);
        t.magFilter = THREE.NearestFilter;
        t.minFilter = THREE.NearestMipmapNearestFilter;
        t.generateMipmaps = true;
        t.wrapS = t.wrapT = THREE.RepeatWrapping;
        t.colorSpace = THREE.SRGBColorSpace;
        texCache.set(m.texture, t);
      }
      const mat = new THREE.MeshLambertMaterial({
        map: texCache.get(m.texture),
        color: 0xffffff,
        side: THREE.FrontSide,
      });
      matByName.set(m.name, mat);
    }
    // ColladaLoader отдаёт на один объект массив материалов (по группам
    // полигонов); правим текстурные фильтры у каждого, чтобы был чёткий
    // пиксель-арт без сглаживания.
    const tune = m => {
      if (!m) return;
      m.side = THREE.FrontSide;
      if (m.map) {
        m.map.magFilter = THREE.NearestFilter;
        m.map.minFilter = THREE.NearestMipmapNearestFilter;
        m.map.generateMipmaps = true;
        if (m.map.anisotropy !== undefined) m.map.anisotropy = 1;
        m.map.needsUpdate = true;
      } else {
        const alt = matByName.get((m.name || "").trim());
        if (alt && alt.map) { m.map = alt.map; m.needsUpdate = true; }
      }
    };
    root.traverse(o => {
      if (!o.isMesh) return;
      if (Array.isArray(o.material)) o.material.forEach(tune);
      else tune(o.material);
      o.frustumCulled = true;
    });

    // найти узлы анимации
    let rotor = null, yaw = null, crane = null;
    const blades = [];
    root.traverse(o => {
      if (/^(rotor)$/.test(o.name)) rotor = o;
      else if (/^(yaw)$/.test(o.name)) yaw = o;
      else if (/^crane_boom$/.test(o.name)) crane = o;
      else if (/^blade_\d$/.test(o.name)) blades.push(o);
    });

    const entry = { info, root, rotor, yaw, crane, blades, ladders: info.runtime.ladders };
    list.push(entry);

    const b = document.createElement("button");
    b.textContent = `${info.id}. ${info.name}`;
    b.onclick = () => select(info.id - 1);
    btns.appendChild(b);

    done++;
    loadFill.style.width = (done / total * 100) + "%";
  }
  state.objects = list;
  select(0);
  loading.style.opacity = 0;
  setTimeout(() => loading.remove(), 450);
}

// ---------------------------------------------------------------- выбор ВЭУ
function select(i) {
  const e = state.objects[i];
  if (!e) return;
  state.objects.forEach(o => (o.root.visible = false));
  e.root.visible = true;
  state.current = e;
  state.climbing = null;

  // поставить игрока к двери, рядом
  const c = e.info.runtime.chassisCenter;
  state.pos.set(c[0] + 6.5, EYE, c[2] + 8.5);
  state.yaw = Math.PI + Math.atan2(c[0] - state.pos.x, c[2] - state.pos.z);
  state.pitch = -0.12;

  document.querySelectorAll("#variants button").forEach((b, k) => b.classList.toggle("on", k === i));

  const hud = (id, v) => (document.getElementById(id).textContent = v);
  hud("hud-name", `${e.info.id}. ${e.info.name}`);
  hud("hud-height", `${e.info.towerHeight} м`);
  hud("hud-rotor", `${e.info.rotorDiameter} м · ${e.info.blades} лоп.`);
  hud("hud-wear", ["новая", "обкатана", "потёрта", "пора красить"][e.info.wear] + ` (${e.info.wear}/3)`);
  hud("hud-tris", e.info.triangles.toLocaleString("ru-RU"));
}

// ---------------------------------------------------------------- ввод
addEventListener("keydown", e => {
  state.keys.add(e.code);
  if (e.code === "KeyE") toggleClimb();
  if (e.code === "KeyR") resetPlayer();
  if (e.code.startsWith("Digit")) {
    const n = parseInt(e.code.slice(5), 10);
    if (n >= 1 && n <= state.objects.length) select(n - 1);
  }
  if (e.code === "Space") e.preventDefault();
});
addEventListener("keyup", e => state.keys.delete(e.code));
let dragging = false;
renderer.domElement.addEventListener("mousedown", e => {
  dragging = true;
  if (e.button === 2) { try { renderer.domElement.requestPointerLock?.(); } catch (_) {} }
});
addEventListener("mouseup", () => { dragging = false; });
addEventListener("contextmenu", e => e.preventDefault());
addEventListener("mousemove", e => {
  // работает и с захватом курсора, и перетаскиванием (если iframe запрещает
  // pointer lock), и по ПКМ
  const free = document.pointerLockElement;
  if (free || dragging) {
    const k = free ? 0.0022 : 0.0035;
    state.yaw -= (e.movementX || 0) * k;
    state.pitch = Math.max(-1.35, Math.min(1.25, state.pitch - (e.movementY || 0) * k));
  }
});
// клик по канвасу — фокус для клавиатуры
renderer.domElement.addEventListener("click", () => renderer.domElement.focus());
addEventListener("resize", () => {
  camera.aspect = innerWidth / innerHeight;
  camera.updateProjectionMatrix();
  renderer.setSize(innerWidth * RENDER_SCALE, innerHeight * RENDER_SCALE, false);
});

function resetPlayer() {
  const c = state.current.info.runtime.chassisCenter;
  state.pos.set(c[0] + 6.5, EYE, c[2] + 8.5);
  state.climbing = null;
}

// ---------------------------------------------------------------- лестницы
function ladderAt(p) {
  for (const L of state.current.ladders) {
    const base = new THREE.Vector3(...L.base);
    const face = new THREE.Vector3(...L.face).normalize();
    const right = new THREE.Vector3().crossVectors(new THREE.Vector3(0, 1, 0), face);
    const d = new THREE.Vector3().subVectors(p, base);
    const y = d.y, x = d.dot(right), z = d.dot(face);
    if (y > -0.4 && y < L.height + 0.4 && Math.abs(x) < L.width * 0.5 + 0.55 && z > -0.25 && z < 0.95) {
      return { L, base, face, y: THREE.MathUtils.clamp(y, 0, L.height) };
    }
  }
  return null;
}

function toggleClimb() {
  if (state.climbing) { state.climbing = null; return; }
  const hit = ladderAt(state.pos);
  if (hit) state.climbing = hit;
}

// ---------------------------------------------------------------- столкновения
// Грубая, но честная физика: цилиндр башни + фундамент + площадки.
function collide(p) {
  const rt = state.current.info.runtime;
  const r0 = rt.towerRadiusBottom;
  const r1 = rt.towerRadiusTop;
  const baseR = rt.foundationRadius;
  const y = p.y - EYE;

  // фундамент
  const fd = Math.hypot(p.x, p.z);
  if (fd < baseR && y < 0.9) {
    const k = baseR / Math.max(fd, 0.001);
    p.x *= k; p.z *= k;
  }
  // башня (конус) — не пройти сквозь
  if (y > 0.2 && y < rt.nacelleY) {
    const t = Math.min(1, y / (rt.nacelleY - rt.nacelleHeight * 0.5));
    const r = r0 + (r1 - r0) * Math.pow(t, 0.92);
    const d = Math.hypot(p.x, p.z);
    if (d < r + 0.55) {
      const k = (r + 0.55) / Math.max(d, 0.001);
      p.x *= k; p.z *= k;
    }
  }
  return p;
}

function groundHeight(p) {
  const baseR = state.current.info.runtime.foundationRadius;
  // фундамент/площадка у основания
  if (d < baseR + 1.2) return 0.45;
  return 0.0;
}

// ---------------------------------------------------------------- апдейт
let last = performance.now();
let fpsAcc = 0, fpsN = 0;

function update(dt) {
  const cur = state.current;
  if (!cur) return;

  // анимации: ротор, лопасти, кран
  const wind = 0.85;
  if (cur.rotor) cur.rotor.rotation.z -= (cur.info.runtime.nominalRpm * 6 * Math.PI / 180) * dt * wind;
  if (cur.crane) cur.crane.rotation.y = Math.sin(performance.now() * 0.0004) * 0.9;

  // ввод
  const k = state.keys;
  const fwd = new THREE.Vector3(-Math.sin(state.yaw), 0, -Math.cos(state.yaw));
  const right = new THREE.Vector3(Math.cos(state.yaw), 0, -Math.sin(state.yaw));
  const run = k.has("ShiftLeft") || k.has("ShiftRight");
  const speed = run ? RUN : WALK;

  if (state.climbing) {
    const cl = state.climbing;
    // прилипание к лестнице
    const target = cl.base.clone().add(new THREE.Vector3(0, cl.y, 0)).add(cl.face.clone().multiplyScalar(0.30));
    state.pos.lerp(target, 1 - Math.pow(0.0001, dt));
    let dir = 0;
    if (k.has("KeyW") || k.has("ArrowUp")) dir += 1;
    if (k.has("KeyS") || k.has("ArrowDown")) dir -= 1;
    cl.y = THREE.MathUtils.clamp(cl.y + dir * CLIMB * dt, 0, cl.L.height);
    if (cl.y >= cl.L.height - 0.01 && dir > 0) {
      // выйти на площадку
      state.pos.set(cl.base.x - cl.face.x * 1.1, cl.L.height + EYE, cl.base.z - cl.face.z * 1.1);
      state.climbing = null;
    } else if (cl.y <= 0.01 && dir < 0) {
      state.climbing = null;
    }
    state.pos.y = cl.base.y + cl.y + EYE * 0.65;

    document.getElementById("ladder").style.display = "block";
    document.getElementById("ladder").textContent = "W/S — вверх/вниз · E — отпустить";
    const meter = document.getElementById("climb-meter");
    meter.style.display = "block";
    meter.firstElementChild.style.height = (cl.y / cl.L.height * 100) + "%";
    return;
  }

  document.getElementById("climb-meter").style.display = "none";
  const near = ladderAt(state.pos);
  document.getElementById("ladder").style.display = near ? "block" : "none";
  if (near) document.getElementById("ladder").textContent = "E — взобраться";

  // движение
  const wish = new THREE.Vector3();
  if (k.has("KeyW") || k.has("ArrowUp")) wish.add(fwd);
  if (k.has("KeyS") || k.has("ArrowDown")) wish.sub(fwd);
  if (k.has("KeyD") || k.has("ArrowRight")) wish.add(right);
  if (k.has("KeyA") || k.has("ArrowLeft")) wish.sub(right);
  if (wish.lengthSq() > 0) wish.normalize().multiplyScalar(speed);

  state.pos.x += wish.x * dt;
  state.pos.z += wish.z * dt;
  collide(state.pos);

  // гравитация
  state.vel.y -= GRAV * dt;
  state.pos.y += state.vel.y * dt;
  const gy = groundHeight(state.pos) + EYE;
  if (state.pos.y <= gy) {
    state.pos.y = gy;
    state.vel.y = 0;
    state.onGround = true;
  } else state.onGround = false;
  if (k.has("Space") && state.onGround) { state.vel.y = JUMP; }
}

function frame(now) {
  const dt = Math.min(0.05, (now - last) / 1000);
  last = now;
  update(dt);

  camera.position.copy(state.pos);
  camera.rotation.set(state.pitch, state.yaw, 0, "YXZ");
  renderer.render(scene, camera);

  fpsAcc += dt; fpsN++;
  if (fpsAcc > 0.4) {
    document.getElementById("hud-fps").textContent = Math.round(fpsN / fpsAcc);
    document.getElementById("hud-alt").textContent = (state.pos.y - EYE).toFixed(1) + " м";
    fpsAcc = 0; fpsN = 0;
  }
  requestAnimationFrame(frame);
}

load().then(() => requestAnimationFrame(frame)).catch(err => {
  loading.innerHTML = `<div style="color:#e08a7a;max-width:520px;text-align:center">
    Не удалось загрузить модели.<br><br><code>${err.message}</code><br><br>
    Нужно запускать через HTTP-сервер из корня репозитория (см. README).</div>`;
  console.error(err);
});
