/**
 * park.js — парк ВЭУ на карте поля: рельеф, дороги, все восемь машин,
 * ходьба по холмам, лазание по лестницам, миникарта и свободный полёт.
 *
 * Данные:
 *   ../Assets/WindTurbinePark/field.json        — рельеф, точки ВЭУ, дороги
 *   ../Assets/WindTurbinePark/wtg_manifest.json — модели, текстуры, лазание
 *
 * Управление: WASD/стрелки — идти, Shift — бег, ПКМ или перетаскивание —
 * обзор, E — на лестницу/с лестницы, 1..8 — перелететь к машине, M — карта,
 * F — свободный полёт, Space — прыжок (в полёте — вверх), Ctrl — вниз, R — сброс.
 */
import * as THREE from "three";
import { ColladaLoader } from "three/examples/jsm/loaders/ColladaLoader.js";
import { Field } from "./terrain.js";

const ROOT = "../Assets/WindTurbinePark/";
const app = document.getElementById("app");
const loading = document.getElementById("loading");
const loadFill = document.getElementById("load-fill");
const toastEl = document.getElementById("toast");
const mapWrap = document.getElementById("map-wrap");
const mapCanvas = document.getElementById("minimap");

// ---------------------------------------------------------------- рендерер
const renderer = new THREE.WebGLRenderer({ antialias: false, powerPreference: "high-performance" });
renderer.setPixelRatio(1);
const RENDER_SCALE = 0.62;
renderer.setSize(innerWidth * RENDER_SCALE, innerHeight * RENDER_SCALE, false);
renderer.domElement.style.width = "100%";
renderer.domElement.style.height = "100%";
renderer.outputColorSpace = THREE.SRGBColorSpace;
app.appendChild(renderer.domElement);

const scene = new THREE.Scene();
scene.background = new THREE.Color(0x9aa8b2);
scene.fog = new THREE.Fog(0xa8b4b8, 600, 2600);   // карта 6.4 км

const camera = new THREE.PerspectiveCamera(62, innerWidth / innerHeight, 0.08, 2600);

// ---------------------------------------------------------------- свет
const sun = new THREE.DirectionalLight(0xfff1d8, 1.35);
sun.position.set(-0.5, 0.78, 0.32).multiplyScalar(200);
scene.add(sun);
scene.add(new THREE.HemisphereLight(0xb4c8dc, 0x6a6450, 0.95));
const fill = new THREE.DirectionalLight(0x9ab0c8, 0.22);
fill.position.set(120, 60, -160);
scene.add(fill);

// небо
let skyMesh = null;
let skyMatRef = null;
{
  const skyMat = new THREE.ShaderMaterial({
    side: THREE.BackSide, depthWrite: false, fog: false,
    uniforms: {
      top: { value: new THREE.Color(0x5a7288) },
      mid: { value: new THREE.Color(0xb2bcbe) },
      bot: { value: new THREE.Color(0x77806e) },
      uOffset: { value: new THREE.Vector2(0, 0) },   // сдвиг облаков
      uTime: { value: 0 },
    },
    vertexShader: `varying vec3 vP; void main(){ vP = position; gl_Position = projectionMatrix * modelViewMatrix * vec4(position,1.0);} `,
    fragmentShader: `varying vec3 vP; uniform vec3 top, mid, bot;
      uniform vec2 uOffset; uniform float uTime;
      // дешёвый «шум» из синусов: две октавы наезжающих друг на друга
      float clouds(vec2 p){
        float a = sin(p.x * 2.1 + uTime * 0.07) * sin(p.y * 1.7 - uTime * 0.05);
        float b = sin((p.x + p.y) * 4.3 - uTime * 0.11) * 0.5;
        float c = sin(p.x * 7.7 + p.y * 5.9 + uTime * 0.17) * 0.25;
        return a * 0.6 + b + c;
      }
      void main(){ float h = normalize(vP).y;
        vec3 c = h > 0.0 ? mix(mid, top, pow(h, 0.65)) : mix(mid, bot, pow(-h, 0.45));
        // облака только над горизонтом
        if (h > 0.02) {
          vec2 p = vP.xz / max(1.0, length(vP.xz)) * 3.4 + uOffset;
          float n = clouds(p);
          float cov = smoothstep(0.15, 0.75, n);
          vec3 cl = mix(vec3(0.86, 0.88, 0.90), vec3(1.0), smoothstep(0.4, 0.9, n));
          c = mix(c, cl, cov * 0.75 * smoothstep(0.02, 0.35, h));
        }
        gl_FragColor = vec4(c, 1.0); }`,
  });
  skyMesh = new THREE.Mesh(new THREE.SphereGeometry(1800, 24, 16), skyMat);
  skyMatRef = skyMat;
  scene.add(skyMesh);
}

// ---------------------------------------------------------------- состояние
const state = {
  field: null,
  manifest: null,
  objects: [],          // по машине: { info, root, rotor, yaw, crane, blades, ladders, pos }
  current: null,
  pos: new THREE.Vector3(0, 2, 0),
  vel: new THREE.Vector3(),
  yaw: 0, pitch: -0.05,
  onGround: true,
  climbing: null,
  fly: false,
  keys: new Set(),
  showMap: false,
};

const EYE = 1.68;
const WALK = 5.0, RUN = 9.5, GRAV = 22.0, JUMP = 6.4, CLIMB = 2.2;
const FLY_SPEED = 55.0;
const NEAR = 40.0;   // радиус, внутри которого машина считается «своей»

function toast(msg, ms = 1600) {
  toastEl.textContent = msg;
  toastEl.classList.add("on");
  clearTimeout(toast._t);
  toast._t = setTimeout(() => toastEl.classList.remove("on"), ms);
}

// ---------------------------------------------------------------- загрузка
async function load() {
  const [fdata, manifest] = await Promise.all([
    fetch(ROOT + "field.json").then(r => r.json()),
    fetch(ROOT + "wtg_manifest.json").then(r => r.json()),
  ]);
  state.manifest = manifest;

  const field = new Field(fdata);
  state.field = field;

  const texLoader = new THREE.TextureLoader();
  const pix = (t) => {
    t.magFilter = THREE.NearestFilter;
    t.minFilter = THREE.NearestMipmapNearestFilter;
    t.generateMipmaps = true;
    t.wrapS = t.wrapT = THREE.RepeatWrapping;
    t.colorSpace = THREE.SRGBColorSpace;
    t.anisotropy = 1;
    return t;
  };
  const texGrass = pix(texLoader.load(ROOT + "Textures/field_grass.png"));
  const texTrack = pix(texLoader.load(ROOT + "Textures/field_track.png"));

  // рельеф + дороги
  scene.add(field.buildTerrain(texGrass, null, 1));
  scene.add(field.buildRoads(texTrack));

  // машины
  const loader = new ColladaLoader();
  const texCache = new Map();
  const total = manifest.turbines.length;
  const btns = document.getElementById("variants");

  for (const info of manifest.turbines) {
    const collada = await new Promise((res, rej) =>
      loader.load(ROOT + info.model, res, undefined,
        e => rej(new Error(info.model + ": " + (e?.message || e)))));
    const root = collada.scene;
    root.name = "WTG_" + info.id;

    const matByName = new Map();
    for (const m of info.materials) {
      const key = m.texture;
      if (!texCache.has(key)) {
        texCache.set(key, pix(texLoader.load(ROOT.replace("WindTurbinePark/", "") + m.texture)));
      }
      matByName.set(m.name, new THREE.MeshLambertMaterial({ map: texCache.get(key) }));
    }
    const tune = m => {
      if (!m) return;
      m.side = THREE.FrontSide;
      if (m.map) {
        m.map.magFilter = THREE.NearestFilter;
        m.map.minFilter = THREE.NearestMipmapNearestFilter;
        m.map.anisotropy = 1;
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
    });

    let rotor = null, yaw = null, crane = null;
    const blades = [];
    root.traverse(o => {
      if (/^rotor$/.test(o.name)) rotor = o;
      else if (/^yaw$/.test(o.name)) yaw = o;
      else if (/^crane_boom$/.test(o.name)) crane = o;
      else if (/^blade_\d$/.test(o.name)) blades.push(o);
    });

    scene.add(root);
    // площадки обслуживания: кольца вокруг обечайки, на них можно стоять
    const H = info.towerHeight;
    const rt0 = info.runtime;
    const platforms = [0, 1, 2].map(i => {
      const y = H * (0.26 + 0.22 * i);
      const rr = rt0.towerRadiusBottom +
        (rt0.towerRadiusTop - rt0.towerRadiusBottom) * Math.pow(y / H, 0.92);
      return { y, rIn: rr + 0.35, rOut: rr + 1.15 };
    });
    state.objects.push({
      info, root, rotor, yaw, crane, blades,
      ladders: info.runtime.ladders, pos: new THREE.Vector3(),
      spin: 0,
      rotorZ: rotor ? rotor.rotation.z : 0,
      platforms,
    });

    const b = document.createElement("button");
    b.textContent = `${info.id}. ${info.name}`;
    b.onclick = () => goTo(info.id - 1);
    btns.appendChild(b);

    loadFill.style.width = ((state.objects.length) / total * 100) + "%";
  }

  // расставить машины на карте
  for (const s of field.sites) {
    const e = state.objects.find(o => o.info.id === s.id);
    if (!e) continue;
    e.pos.set(s.x, s.y, s.z);
    e.site = s;
    e.root.position.set(s.x, s.y, s.z);
    e.root.rotation.y = THREE.MathUtils.degToRad(s.yaw || 0);
    // «пятачок» под машину уже выровнен в field.json
  }

  drawMinimapBase();
  updateHud();
  spawnAt(0);
  loading.style.opacity = 0;
  setTimeout(() => loading.remove(), 450);
}

// ---------------------------------------------------------------- игрок
function spawnAt(i) {
  const e = state.objects[i];
  if (!e) return;
  const s = e.site;
  const yaw = THREE.MathUtils.degToRad(s.yaw || 0);
  // встать перед дверью: дверь смотрит по +Z модели
  const off = new THREE.Vector3(0, 0, 1).applyAxisAngle(new THREE.Vector3(0, 1, 0), yaw);
  const px = s.x + off.x * 9.0 + 4.0;
  const pz = s.z + off.z * 9.0 + 4.0;
  state.pos.set(px, state.field.heightAt(px, pz) + EYE, pz);
  state.vel.set(0, 0, 0);
  state.yaw = Math.atan2(s.x - px, s.z - pz) + Math.PI;
  state.pitch = -0.10;
  state.climbing = null;
  state.current = e;
}

function goTo(i) {
  spawnAt(i);
  const e = state.objects[i];
  if (e) toast(`${e.info.id}. ${e.info.name} · ${e.info.notes.slice(0, 60)}…`, 2600);
  document.querySelectorAll("#variants button").forEach((b, k) => b.classList.toggle("on", k === i));
  updateHud();
}

/** выбирать «свою» машину по расстоянию — для столкновений и лазания */
function nearestTurbine(p) {
  let best = null, bd = Infinity;
  for (const e of state.objects) {
    const d = Math.hypot(e.pos.x - p.x, e.pos.z - p.z);
    if (d < bd) { bd = d; best = e; }
  }
  return { e: best, d: bd };
}

// ---------------------------------------------------------------- ввод
addEventListener("keydown", ev => {
  state.keys.add(ev.code);
  if (ev.code === "KeyE") toggleClimb();
  if (ev.code === "KeyR") spawnAt(Math.max(0, state.objects.indexOf(state.current)));
  if (ev.code === "KeyM") { state.showMap = !state.showMap; mapWrap.classList.toggle("on", state.showMap); }
  if (ev.code === "KeyF") {
    state.fly = !state.fly;
    state.climbing = null;
    toast(state.fly ? "свободный полёт: Space — вверх, Ctrl — вниз" : "ходьба по рельефу");
  }
  if (ev.code.startsWith("Digit")) {
    const n = parseInt(ev.code.slice(5), 10);
    if (n >= 1 && n <= state.objects.length) goTo(n - 1);
  }
  if (ev.code === "Space") ev.preventDefault();
});
addEventListener("keyup", ev => state.keys.delete(ev.code));

let dragging = false;
renderer.domElement.addEventListener("mousedown", ev => {
  dragging = true;
  if (ev.button === 2) { try { renderer.domElement.requestPointerLock?.(); } catch (_) {} }
});
addEventListener("mouseup", () => { dragging = false; });
addEventListener("contextmenu", ev => ev.preventDefault());
addEventListener("mousemove", ev => {
  const free = document.pointerLockElement;
  if (free || dragging) {
    const k = free ? 0.0022 : 0.0035;
    state.yaw -= (ev.movementX || 0) * k;
    state.pitch = Math.max(-1.35, Math.min(1.25, state.pitch - (ev.movementY || 0) * k));
  }
});
renderer.domElement.addEventListener("click", () => renderer.domElement.focus());
addEventListener("resize", () => {
  camera.aspect = innerWidth / innerHeight;
  camera.updateProjectionMatrix();
  renderer.setSize(innerWidth * RENDER_SCALE, innerHeight * RENDER_SCALE, false);
});

// ---------------------------------------------------------------- лестницы
function ladderAt(p) {
  for (const e of state.objects) {
    const d0 = Math.hypot(e.pos.x - p.x, e.pos.z - p.z);
    if (d0 > 12) continue;
    for (const L of e.ladders) {
      const ca = Math.cos(e.root.rotation.y), sa = Math.sin(e.root.rotation.y);
      // локальная точка относительно машины (с учётом поворота площадки)
      const dx = p.x - e.pos.x, dz = p.z - e.pos.z;
      const lx = dx * ca - dz * sa;      // = dot(d, right)
      const lz = dx * sa + dz * ca;      // = dot(d, forward) для yaw
      const base = new THREE.Vector3(L.base[0], L.base[1], L.base[2]);
      // локальные оси: face — куда смотрит лестница
      const face = L.face;
      const rx = -face[2], rz = face[0];       // right = up × face
      const along = (lx * face[0] + lz * face[2]);
      const across = (lx * rx + lz * rz);
      const yy = p.y - (e.pos.y + base.y);
      if (yy > -0.6 && yy < L.height + 0.6 && Math.abs(across) < L.width * 0.5 + 0.6
          && along > -0.35 && along < 1.1) {
        return {
          e, L, base: new THREE.Vector3(
            e.pos.x + (base.x * ca + base.z * sa),
            e.pos.y + base.y,
            e.pos.z + (-base.x * sa + base.z * ca)),
          faceWorld: new THREE.Vector3(face[0] * ca + face[2] * sa, 0,
            -face[0] * sa + face[2] * ca).normalize(),
          y: THREE.MathUtils.clamp(yy, 0, L.height),
        };
      }
    }
  }
  return null;
}

function toggleClimb() {
  if (state.climbing) {
    const cl = state.climbing;
    // если мы на уровне площадки — сойти на настил, а не падать вниз
    const target = cl.e.platforms.find(pf => Math.abs(pf.y - cl.y) < 1.1);
    if (target) {
      const d = (target.rIn + target.rOut) * 0.5;
      const dir = cl.faceWorld.clone().multiplyScalar(-1);
      state.pos.set(cl.base.x + dir.x * (d - 1.6), cl.e.pos.y + target.y + EYE,
        cl.base.z + dir.z * (d - 1.6));
      state.vel.set(0, 0, 0);
      toast("вы на площадке обслуживания · E у лестницы — обратно");
    }
    state.climbing = null;
    return;
  }
  const hit = ladderAt(state.pos);
  if (hit) {
    state.climbing = hit;
    state.vel.set(0, 0, 0);
    state.current = hit.e;
    updateHud();
    toast("лестница · W/S — вверх-вниз · E — отпустить");
  }
}

// ---------------------------------------------------------------- физика
function resolveCollisions(p) {
  for (const e of state.objects) {
    const rt = e.info.runtime;
    const dx = p.x - e.pos.x, dz = p.z - e.pos.z;
    const d = Math.hypot(dx, dz);
    if (d > 14) continue;
    const y = p.y - e.pos.y - EYE;
    // башня — конус
    if (y > 0.0 && y < rt.nacelleY) {
      const t = Math.min(1, y / (rt.nacelleY - rt.nacelleHeight * 0.5));
      const r = rt.towerRadiusBottom
        + (rt.towerRadiusTop - rt.towerRadiusBottom) * Math.pow(t, 0.92);
      const rr = r + 0.55;
      if (d < rr && d > 1e-3) {
        p.x = e.pos.x + dx / d * rr;
        p.z = e.pos.z + dz / d * rr;
      }
    }
  }
}

function groundAt(p) {
  let g = state.field.heightAt(p.x, p.z);
  const feet = p.y - EYE;
  for (const e of state.objects) {
    const d = Math.hypot(e.pos.x - p.x, e.pos.z - p.z);
    if (d > 40) continue;
    const rt = e.info.runtime;
    // фундамент: плита 0.45 м с плавным съездом на отмостку
    const fR = rt.towerRadiusBottom + 1.25;
    if (d < fR) {
      g = Math.max(g, e.pos.y + 0.45);
    } else if (d < fR + 0.9) {
      const t = 1 - (d - fR) / 0.9;
      g = Math.max(g, e.pos.y + 0.45 * t * t * (3 - 2 * t));
    } else if (d < rt.foundationRadius + 4.4) {
      g = Math.max(g, e.pos.y + 0.02);
    }
    // площадки-кольца на башне
    for (const pf of e.platforms) {
      if (d > pf.rIn - 0.15 && d < pf.rOut + 0.12) {
        const py = e.pos.y + pf.y;
        if (feet > py - 0.45 && feet < py + 0.9) g = Math.max(g, py);
      }
    }
  }
  return g;
}

// ---------------------------------------------------------------- апдейт
let last = performance.now();
let fpsAcc = 0, fpsN = 0, hudTick = 0;

function update(dt) {
  if (!state.field) return;

  // роторы крутятся у всех машин, кран покачивается
  const rpm = 15.0;
  for (const e of state.objects) {
    const d = Math.hypot(e.pos.x - state.pos.x, e.pos.z - state.pos.z);
    if (d > 520) continue;     // далёкие не тратим
    if (e.rotor) {
      e.spin += (rpm * 6 * Math.PI / 180) * dt * 0.9;
      e.rotor.rotation.z = e.rotorZ - e.spin;
    }
    if (e.crane) e.crane.rotation.y = Math.sin(performance.now() * 0.0004 + e.info.id) * 0.9;
  }

  const k = state.keys;
  const run = k.has("ShiftLeft") || k.has("ShiftRight");
  const fwd = new THREE.Vector3(-Math.sin(state.yaw), 0, -Math.cos(state.yaw));
  const right = new THREE.Vector3(Math.cos(state.yaw), 0, -Math.sin(state.yaw));

  // --- лестница
  if (state.climbing) {
    const cl = state.climbing;
    const target = cl.base.clone()
      .add(new THREE.Vector3(0, cl.y, 0))
      .add(cl.faceWorld.clone().multiplyScalar(0.30));
    state.pos.lerp(target, 1 - Math.pow(0.0001, dt));
    state.pos.y = cl.base.y + cl.y + EYE * 0.62;
    let dir = 0;
    if (k.has("KeyW") || k.has("ArrowUp")) dir += 1;
    if (k.has("KeyS") || k.has("ArrowDown")) dir -= 1;
    cl.y = THREE.MathUtils.clamp(cl.y + dir * CLIMB * dt, 0, cl.L.height);
    if (cl.y >= cl.L.height - 0.02 && dir > 0 && !cl.topWarn) {
      cl.topWarn = true;
      const near = cl.e.platforms.find(pf => Math.abs(pf.y - cl.y) < 1.4);
      toast(near ? "верх лестницы · E — сойти на площадку"
                 : "верх лестницы · E — отпустить, S — вниз");
    } else if (cl.y <= 0.02 && dir < 0) {
      state.climbing = null;
    }
    document.getElementById("ladder").style.display = "block";
    document.getElementById("ladder").textContent = "W/S — вверх/вниз · E — отпустить";
    const meter = document.getElementById("climb-meter");
    meter.style.display = "block";
    meter.firstElementChild.style.height = (cl.y / cl.L.height * 100) + "%";
    updateHud();
    return;
  }
  document.getElementById("climb-meter").style.display = "none";

  // --- свободный полёт
  if (state.fly) {
    const dir = new THREE.Vector3();
    camera.getWorldDirection(dir);
    const sp = run ? FLY_SPEED * 2.2 : FLY_SPEED;
    const wish = new THREE.Vector3();
    if (k.has("KeyW") || k.has("ArrowUp")) wish.add(dir);
    if (k.has("KeyS") || k.has("ArrowDown")) wish.sub(dir);
    if (k.has("KeyD") || k.has("ArrowRight")) wish.add(right);
    if (k.has("KeyA") || k.has("ArrowLeft")) wish.sub(right);
    if (k.has("Space")) wish.y += 1;
    if (k.has("ControlLeft") || k.has("ControlRight")) wish.y -= 1;
    if (wish.lengthSq() > 0) wish.normalize().multiplyScalar(sp);
    state.pos.addScaledVector(wish, dt);
    state.pos.y = Math.max(state.pos.y, state.field.heightAt(state.pos.x, state.pos.z) + 1.2);
    document.getElementById("ladder").style.display = "none";
    updateHud();
    return;
  }

  // --- ходьба
  const near = ladderAt(state.pos);
  const lad = document.getElementById("ladder");
  lad.style.display = near ? "block" : "none";
  if (near) lad.textContent = "E — взобраться";

  const wish = new THREE.Vector3();
  if (k.has("KeyW") || k.has("ArrowUp")) wish.add(fwd);
  if (k.has("KeyS") || k.has("ArrowDown")) wish.sub(fwd);
  if (k.has("KeyD") || k.has("ArrowRight")) wish.add(right);
  if (k.has("KeyA") || k.has("ArrowLeft")) wish.sub(right);
  const speed = run ? RUN : WALK;
  if (wish.lengthSq() > 0) wish.normalize().multiplyScalar(speed);

  // на склоне скорость падает — подъём в горку заметен
  const gy0 = groundAt(state.pos);
  const ahead = state.pos.clone().addScaledVector(wish.clone().normalize(), 1.2);
  const slope = wish.lengthSq() > 0 ? (groundAt(ahead) - gy0) / 1.2 : 0;
  const k_slope = THREE.MathUtils.clamp(1.0 - slope * 1.6, 0.35, 1.25);

  state.pos.x += wish.x * dt * k_slope;
  state.pos.z += wish.z * dt * k_slope;
  resolveCollisions(state.pos);

  state.vel.y -= GRAV * dt;
  state.pos.y += state.vel.y * dt;
  const gy = groundAt(state.pos) + EYE;
  if (state.pos.y <= gy) {
    state.pos.y = gy;
    state.vel.y = 0;
    state.onGround = true;
  } else state.onGround = false;
  if (k.has("Space") && state.onGround) state.vel.y = JUMP;

  // мягкое «подтягивание» к склону, чтобы не залипать на ступеньках рельефа
  if (state.onGround) {
    const g = groundAt(state.pos) + EYE;
    if (Math.abs(state.pos.y - g) < 1.2) state.pos.y += (g - state.pos.y) * Math.min(1, dt * 12);
  }

  // «своя» машина — ближайшая; HUD обновляем не чаще 4 раз в секунду
  const nt = nearestTurbine(state.pos);
  if (nt.e && nt.d < NEAR && state.current !== nt.e) {
    state.current = nt.e;
    updateHud();
    hudTick = 0;
  }
  hudTick += dt;
  if (hudTick > 0.25) { hudTick = 0; updateHud(); }
}

// ---------------------------------------------------------------- HUD
function updateHud() {
  const me = document.getElementById("hud-mode");
  if (me) me.textContent = state.fly ? "полёт" : (state.climbing ? "лестница" : "ходьба");
  const e = state.current;
  const hud = (id, v) => { const el = document.getElementById(id); if (el) el.textContent = v; };
  if (!e) return;
  hud("hud-name", `${e.info.id}. ${e.info.name}`);
  hud("hud-height", `${e.info.towerHeight} м${e.site ? ` · подошва ${e.site.y.toFixed(0)} м` : ""}`);
  hud("hud-rotor", `${e.info.rotorDiameter} м · ${e.info.blades} лоп.`);
  hud("hud-wear", ["новая", "обкатана", "потёрта", "пора красить"][e.info.wear] + ` (${e.info.wear}/3)`);
  hud("hud-tris", e.info.triangles.toLocaleString("ru-RU"));
}

// ---------------------------------------------------------------- миникарта
let mapBase = null;

function drawMinimapBase() {
  const S = mapCanvas.width;
  const c = document.createElement("canvas");
  c.width = S; c.height = S;
  const g = c.getContext("2d");
  const f = state.field;
  const n = f.n;
  const hs = f.heights;
  let lo = Infinity, hi = -Infinity;
  for (const v of hs) { if (v < lo) lo = v; if (v > hi) hi = v; }
  const img = g.createImageData(S, S);
  for (let py = 0; py < S; py++) {
    for (let px = 0; px < S; px++) {
      const ix = Math.min(n - 1, Math.round(px / S * (n - 1)));
      const iz = Math.min(n - 1, Math.round(py / S * (n - 1)));
      const h = hs[iz * n + ix];
      const t = (h - lo) / Math.max(1e-6, hi - lo);
      // освещение по градиенту
      const hx = hs[iz * n + Math.min(n - 1, ix + 1)] - hs[iz * n + Math.max(0, ix - 1)];
      const hz = hs[Math.min(n - 1, iz + 1) * n + ix] - hs[Math.max(0, iz - 1) * n + ix];
      const sh = Math.max(0, Math.min(1.4, 0.95 - hx * 0.06 - hz * 0.05));
      const r = (86 + t * 96) * sh;
      const gg = (100 + t * 88) * sh;
      const b = (60 + t * 62) * sh;
      const o = (py * S + px) * 4;
      img.data[o] = Math.max(0, Math.min(255, r));
      img.data[o + 1] = Math.max(0, Math.min(255, gg));
      img.data[o + 2] = Math.max(0, Math.min(255, b));
      img.data[o + 3] = 255;
    }
  }
  g.putImageData(img, 0, 0);

  // дороги
  const toPx = (x, z) => [(x + f.size / 2) / f.size * S, (z + f.size / 2) / f.size * S];
  g.strokeStyle = "rgba(190,168,132,.85)";
  g.lineWidth = 1.6;
  for (const line of f.roads) {
    g.beginPath();
    line.forEach(([x, z], i) => {
      const [px, py] = toPx(x, z);
      if (i === 0) g.moveTo(px, py); else g.lineTo(px, py);
    });
    g.stroke();
  }
  mapBase = c;
  drawMinimap();
}

function drawMinimap() {
  if (!mapBase || !state.field) return;
  const S = mapCanvas.width;
  const g = mapCanvas.getContext("2d");
  g.drawImage(mapBase, 0, 0);
  const f = state.field;
  const toPx = (x, z) => [(x + f.size / 2) / f.size * S, (z + f.size / 2) / f.size * S];

  for (const e of state.objects) {
    const [px, py] = toPx(e.pos.x, e.pos.z);
    const active = e === state.current;
    // радиус ротора
    g.strokeStyle = active ? "rgba(255,240,220,.55)" : "rgba(220,225,210,.22)";
    g.lineWidth = 1;
    g.beginPath();
    g.arc(px, py, e.info.rotorDiameter / 2 / f.size * S, 0, Math.PI * 2);
    g.stroke();
    g.beginPath();
    g.arc(px, py, active ? 4.4 : 3.2, 0, Math.PI * 2);
    g.fillStyle = `rgb(${150 + e.info.wear * 26}, ${44 - e.info.wear * 6}, ${34 - e.info.wear * 4})`;
    g.fill();
    g.strokeStyle = active ? "#fff6e8" : "rgba(240,240,230,.55)";
    g.lineWidth = active ? 2 : 1;
    g.stroke();
    if (active) {
      g.fillStyle = "#fff6e8";
      g.font = "bold 10px ui-monospace, monospace";
      g.fillText(String(e.info.id), px + 6, py - 6);
    }
  }
  // игрок + направление взгляда
  const [ppx, ppy] = toPx(state.pos.x, state.pos.z);
  const dirx = -Math.sin(state.yaw), dirz = -Math.cos(state.yaw);
  g.strokeStyle = "#9fe0b0";
  g.lineWidth = 1.6;
  g.beginPath();
  g.moveTo(ppx, ppy);
  g.lineTo(ppx + dirx * 11, ppy + dirz * 11);
  g.stroke();
  g.beginPath();
  g.arc(ppx, ppy, 2.6, 0, Math.PI * 2);
  g.fillStyle = "#c9f0d2";
  g.fill();
}

// ---------------------------------------------------------------- кадр
function frame(now) {
  let dt = (now - last) / 1000;
  last = now;
  if (!Number.isFinite(dt) || dt < 0) dt = 0;
  dt = Math.min(0.05, dt);
  update(dt);

  camera.position.copy(state.pos);
  camera.rotation.set(state.pitch, state.yaw, 0, "YXZ");
  if (skyMesh) skyMesh.position.copy(state.pos);   // небо всегда вокруг игрока
  // облака едут по ветру — тем же направлением, что вращает роторы
  if (skyMatRef) {
    // ветер здесь тот же, что поворачивает гондолы: они смотрят по ветру
    const yaw = state.objects.length ? state.objects[0].root.rotation.y : 0;
    const u = skyMatRef.uniforms;
    const t = now / 1000;
    u.uTime.value = t;
    u.uOffset.value.x = -Math.sin(yaw) * t * 0.02;
    u.uOffset.value.y = -Math.cos(yaw) * t * 0.02;
  }
  // дальность тумана зависит от того, идём мы или летим
  const fog = scene.fog;
  if (fog) {
    const far = state.fly ? 5200 : 2600;
    fog.near = state.fly ? 1200 : 600;
    fog.far = far;
    // карта 6.4 км: с высоты полёта должно быть видно весь парк
    camera.far = state.fly ? 7500 : 6000;
    camera.updateProjectionMatrix();
  }
  renderer.render(scene, camera);

  fpsAcc += dt; fpsN++;
  if (fpsAcc > 0.4) {
    const hp = document.getElementById("hud-fps");
    if (hp) hp.textContent = Math.round(fpsN / fpsAcc);
    const ha = document.getElementById("hud-alt");
    if (ha) {
      ha.textContent = state.field
        ? (state.pos.y - EYE - state.field.heightAt(state.pos.x, state.pos.z)).toFixed(1) + " м над землёй"
        : "—";
    }
    fpsAcc = 0; fpsN = 0;
    if (state.showMap) drawMinimap();
  }
  requestAnimationFrame(frame);
}

load().then(() => requestAnimationFrame(frame)).catch(err => {
  console.error(err);
  loading.innerHTML = `<div style="color:#e08a7a;max-width:560px;text-align:center">
    Не удалось загрузить поле или модели.<br><br><code>${err.message}</code><br><br>
    Запустите <code>python3 tools/serve.py</code> из корня репозитория.</div>`;
});
