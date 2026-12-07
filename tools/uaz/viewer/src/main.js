// main.js — браузерный просмотр «буханки»: вращение мышью, готовые виды, детали
// по одной (галочки), разнос деталей, подсветка под курсором.
// Страница, скачивание и рендеры — index.html + tools/uaz/serve.py; сюда они не
// входят, поэтому при сбое WebGL остальное на странице продолжает работать.
import * as THREE from "three";
import { OrbitControls } from "three/examples/jsm/controls/OrbitControls.js";
import { ColladaLoader } from "three/examples/jsm/loaders/ColladaLoader.js";
import { applyMaterials, boxOf, buildTree, findRoot, flatten, makeExploder } from "./parts.js";

const $ = (s) => document.querySelector(s);
const MODEL = "model/"; // serve.py: /model/ -> Assets/WindTurbinePark/Vehicles/UAZ_Bukhanka
const stage = $("#stage");
const canvas = $("#gl");
const tip = $("#tip");
const loading = $("#loading");
const esc = (s) => String(s).replace(/[&<>"]/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;" }[c]));
const fmt = (n) => Math.round(n).toLocaleString("ru-RU");

function fail(msg, err) {
  console.error(msg, err);
  loading.classList.remove("hidden");
  loading.innerHTML = `<div><b>3D-просмотр не запустился</b><br>${esc(msg)}<br><small>Рендеры и файлы ниже работают.</small></div>`;
}

// --- русские подписи деталей -----------------------------------------------
const BASE = {
  UAZ_Bukhanka: "вся машина", body: "кузов", windshield: "лобовое стекло", roof_ribs: "рёбра крыши",
  rain_gutters: "водостоки", sun_visor: "козырёк над лобовым", roof_vent: "люк в крыше", fuel_hatch: "лючок бака",
  chassis: "рама, мосты, рессоры", grille: "решётка радиатора", towbar: "фаркоп (шар и розетка)",
  interior_lining: "обшивка салона и пол", seat_driver: "сиденье водителя", seat_passenger: "сиденье пассажира",
  bench_middle: "средний диван", bench_rear: "задний диван", engine_tunnel: "кожух двигателя",
  dashboard: "торпедо", gauges: "щиток приборов", speedo_needle: "стрелка спидометра (крутится)",
  steering_column: "рулевая колонка", steering_wheel: "руль (крутится)", pedal_gas: "педаль газа (нажимается)",
  pedal_brake: "педаль тормоза (нажимается)", pedal_clutch: "педаль сцепления (нажимается)",
  handbrake_lever: "рычаг ручника (поднимается)", ceiling_fit: "плафон, козырьки, салонное зеркало",
};
const KIND = {
  door_front: "дверь кабины", door_rear: "задняя створка", handle_front: "ручка двери", handle_rear: "ручка створки",
  handle_inside: "ручка двери изнутри",
  hinge_front: "петля", hinge_rear: "петля", wiper: "дворник", window: "боковое окно",
  bumper_front: "бампер передний", bumper_rear: "бампер задний", plate_front: "номер передний", plate_rear: "номер задний",
  headlight: "фара", turn_signal: "указатель поворота", side_marker: "боковой габарит", taillight: "задний фонарь",
  mirror: "зеркало", wheel: "колесо", tire: "шина", rim: "диск", hub: "ступица",
};
const SIDE = { L: "лев.", R: "прав.", FL: "перед. лев.", FR: "перед. прав.", RL: "зад. лев.", RR: "зад. прав." };
function ru(name) {
  if (BASE[name]) return BASE[name];
  const t = name.split("_");
  let kind = KIND[t.slice(0, 2).join("_")] ? t.slice(0, 2).join("_") : t[0];
  let rest = t.slice(kind.split("_").length);
  if (!KIND[kind]) return "";
  const out = [KIND[kind]];
  for (const r of rest) {
    const m = /^(FL|FR|RL|RR|L|R)(\d+)?$/.exec(r);
    if (m) { out.push(SIDE[m[1]]); if (m[2]) out.push("№" + m[2]); }
    else if (/^\d+$/.test(r)) out.push("№" + (Number(r) + 1));
  }
  return out.join(" ");
}

// --- рендерер, небо, земля --------------------------------------------------
let renderer;
try {
  renderer = new THREE.WebGLRenderer({ canvas, antialias: true, powerPreference: "high-performance" });
} catch (e) {
  fail("WebGL недоступен в этом браузере.", e);
  throw e;
}
renderer.outputColorSpace = THREE.SRGBColorSpace;
renderer.setClearColor(0xb0b6b4, 1);

const HORIZON = 0xb0b6b4;
const scene = new THREE.Scene();
scene.fog = new THREE.Fog(HORIZON, 16, 110);

function makeSky() {
  const R = 300;
  const g = new THREE.SphereGeometry(R, 24, 16);
  const pos = g.attributes.position;
  const col = new Float32Array(pos.count * 3);
  const zen = new THREE.Color(0x445e86), hor = new THREE.Color(HORIZON), c = new THREE.Color();
  for (let i = 0; i < pos.count; i++) {
    c.copy(hor).lerp(zen, Math.pow(Math.max(0, pos.getY(i) / R), 0.55));
    col.set([c.r, c.g, c.b], i * 3);
  }
  g.setAttribute("color", new THREE.BufferAttribute(col, 3));
  const m = new THREE.MeshBasicMaterial({ vertexColors: true, side: THREE.BackSide, depthWrite: false, fog: false });
  const sky = new THREE.Mesh(g, m);
  sky.renderOrder = -2;
  return sky;
}
const sky = makeSky();
scene.add(sky);

const ground = new THREE.Mesh(new THREE.CircleGeometry(260, 48), new THREE.MeshBasicMaterial({ color: 0x767660 }));
ground.rotation.x = -Math.PI / 2;
scene.add(ground);

const grid = new THREE.GridHelper(24, 24, 0x000000, 0x000000);
grid.material.transparent = true;
grid.material.opacity = 0.1;
grid.position.y = 0.004;
grid.visible = false;
scene.add(grid);

function makeBlob() {
  const c = document.createElement("canvas");
  c.width = c.height = 128;
  const x = c.getContext("2d");
  const g = x.createRadialGradient(64, 64, 8, 64, 64, 62);
  g.addColorStop(0, "rgba(0,0,0,.62)");
  g.addColorStop(0.62, "rgba(0,0,0,.40)");
  g.addColorStop(1, "rgba(0,0,0,0)");
  x.fillStyle = g;
  x.fillRect(0, 0, 128, 128);
  const m = new THREE.Mesh(
    new THREE.PlaneGeometry(1, 1),
    new THREE.MeshBasicMaterial({ map: new THREE.CanvasTexture(c), transparent: true, depthWrite: false, fog: false }),
  );
  m.rotation.x = -Math.PI / 2;
  m.scale.set(3.5, 6.1, 1); // по X — поперёк машины, по Z — вдоль
  m.position.y = 0.012;
  m.renderOrder = -1;
  return m;
}
scene.add(makeBlob());

// свет: те же направления, что у превью на Python (0.55, 0.80, 0.40)
scene.add(new THREE.HemisphereLight(0xdce6f5, 0x8a8470, 2.0));
const sun = new THREE.DirectionalLight(0xfff1d8, 2.0);
sun.position.set(5.5, 8.0, 4.0);
scene.add(sun);
const fill = new THREE.DirectionalLight(0x9ab0c8, 0.35);
fill.position.set(-6, 3, -5);
scene.add(fill);

// --- камера и управление ----------------------------------------------------
const camera = new THREE.PerspectiveCamera(32, 1, 0.1, 700);
const TARGET = new THREE.Vector3(0, 1.0, 0);
camera.position.set(5.4, 2.4, 6.3);
const controls = new OrbitControls(camera, canvas);
controls.target.copy(TARGET);
controls.enableDamping = true;
controls.dampingFactor = 0.09;
controls.minDistance = 1.2;
controls.maxDistance = 24;
controls.maxPolarAngle = Math.PI * 0.51;
controls.autoRotate = true;
controls.autoRotateSpeed = 1.2;
controls.update();

// top: камера чуть со стороны кормы, иначе нос окажется внизу кадра
const VIEWS = {
  front: [0, 1.25, 7.2], rear: [0, 1.25, -7.2], left: [7.6, 1.15, 0], right: [-7.6, 1.15, 0],
  top: [0, 10.5, -0.01], front3: [5.4, 2.4, 6.3], rear3: [-5.2, 2.4, -6.1],
};
let anim = null;
// разнос деталей: камера отъезжает пропорционально, иначе крайние детали уходят из кадра
let zoomK = 1;
let fit = 1;   // >1 на узком экране (телефон): камера дальше, чтобы машина влезала по ширине
function zoomForExplode(k) {
  const want = 1 + 0.55 * k, ratio = want / zoomK;
  zoomK = want;
  if (anim) { anim.s0.radius *= ratio; anim.s1.radius *= ratio; return; }
  const off = camera.position.clone().sub(controls.target);
  const r = THREE.MathUtils.clamp(off.length() * ratio, controls.minDistance, controls.maxDistance);
  camera.position.copy(controls.target).addScaledVector(off.normalize(), r);
}
function flyTo(name) {
  const p = VIEWS[name];
  if (!p) return;
  setRotate(false);
  const p0 = camera.position.clone(), t0 = controls.target.clone();
  const p1 = new THREE.Vector3(...p), t1 = TARGET.clone();
  const s0 = new THREE.Spherical().setFromVector3(p0.clone().sub(t0));
  const s1 = new THREE.Spherical().setFromVector3(p1.clone().sub(t1));
  s1.radius *= zoomK * fit; // при разнесённых деталях и на узком экране виды берутся с запасом
  const dth = Math.atan2(Math.sin(s1.theta - s0.theta), Math.cos(s1.theta - s0.theta)); // короткий путь
  anim = { t: performance.now(), dur: 750, s0, s1, dth, t0, t1 };
}
const _sph = new THREE.Spherical(), _v = new THREE.Vector3();
function stepAnim(now) {
  if (!anim) return;
  const k = Math.min(1, (now - anim.t) / anim.dur);
  const e = k < 0.5 ? 2 * k * k : 1 - Math.pow(-2 * k + 2, 2) / 2;
  controls.target.lerpVectors(anim.t0, anim.t1, e);
  _sph.set(
    anim.s0.radius + (anim.s1.radius - anim.s0.radius) * e,
    anim.s0.phi + (anim.s1.phi - anim.s0.phi) * e,
    anim.s0.theta + anim.dth * e,
  );
  camera.position.copy(controls.target).add(_v.setFromSpherical(_sph));
  if (k >= 1) anim = null;
}

function setRotate(on) {
  controls.autoRotate = on;
  $("#opt-rotate").checked = on;
}
controls.addEventListener("start", () => { anim = null; setRotate(false); });

// --- размер и режим «пикселей» ----------------------------------------------
let pixelMode = false;
function resize() {
  const w = stage.clientWidth, h = stage.clientHeight;
  if (!w || !h) return;
  renderer.setPixelRatio(pixelMode ? 0.4 : Math.min(window.devicePixelRatio || 1, 2));
  renderer.setSize(w, h, false);
  camera.aspect = w / h;
  camera.updateProjectionMatrix();
  const f = Math.max(1, 1.2 / camera.aspect);
  if (Math.abs(f - fit) > 1e-3) {
    const off = camera.position.clone().sub(controls.target);
    const r = THREE.MathUtils.clamp(off.length() * f / fit, controls.minDistance, 24 * f);
    camera.position.copy(controls.target).addScaledVector(off.normalize(), r);
    if (anim) { anim.s0.radius *= f / fit; anim.s1.radius *= f / fit; }
    controls.maxDistance = 24 * f;
    fit = f;
  }
}
new ResizeObserver(resize).observe(stage);
resize();

// --- текстуры ПС1: точечная фильтрация, мипы без сглаживания ----------------
const texLoader = new THREE.TextureLoader();
function loadTexture(rel) {
  const t = texLoader.load(MODEL + rel);
  t.magFilter = THREE.NearestFilter;
  t.minFilter = THREE.NearestMipmapNearestFilter;
  t.wrapS = t.wrapT = THREE.RepeatWrapping;
  t.colorSpace = THREE.SRGBColorSpace;
  t.anisotropy = 1;
  return t;
}

// --- модель -----------------------------------------------------------------
let tree = null, modelRoot = null, materials = [], setExplode = () => {};
const nodeOf = new Map();   // Object3D -> узел дерева
const rowOf = new Map();    // узел -> <li> в списке
const hl = new THREE.Box3Helper(new THREE.Box3(), 0xffc857);
hl.visible = false;
hl.material.depthTest = false;
hl.renderOrder = 10;
scene.add(hl);
let hovered = null, selected = null;

function showHighlight() {
  const n = hovered || selected;
  if (!n) { hl.visible = false; return; }
  boxOf(n.obj, hl.box);
  hl.visible = true;
}
function labelOf(n) {
  const base = n.synthetic ? n.parent : n;
  const r = ru(base.name);
  return `<b>${esc(base.name)}</b>${n.synthetic ? " · оболочка" : ""}${r ? `<br><span>${esc(r)}</span>` : ""}<br><span>${fmt(n.synthetic ? n.own : n.total)} тр.</span>`;
}

function buildList() {
  const host = $("#parts");
  host.innerHTML = "";
  const mk = (n) => {
    const li = document.createElement("li");
    const label = document.createElement("label");
    const cb = document.createElement("input");
    cb.type = "checkbox";
    cb.checked = true;
    cb.addEventListener("change", () => { n.obj.visible = cb.checked; });
    const name = document.createElement("span");
    name.className = "nm";
    name.textContent = n.name;
    const r = n.synthetic ? "корпус без вложенных деталей" : ru(n.name);
    const sub = document.createElement("span");
    sub.className = "ru";
    sub.textContent = r;
    const tri = document.createElement("i");
    tri.textContent = `${fmt(n.synthetic ? n.own : n.total)} тр.`;
    label.append(cb, name, sub, tri);
    for (const ev of ["mouseenter", "mouseleave"]) {
      label.addEventListener(ev, () => { hovered = ev === "mouseenter" ? n : null; showHighlight(); });
    }
    rowOf.set(n, li);
    if (!n.children.length) { li.appendChild(label); return li; }
    const d = document.createElement("details");
    const sm = document.createElement("summary");
    sm.appendChild(label);
    const ul = document.createElement("ul");
    for (const ch of n.children) ul.appendChild(mk(ch));
    d.append(sm, ul);
    li.appendChild(d);
    return li;
  };
  const ul = document.createElement("ul");
  for (const ch of tree.children) ul.appendChild(mk(ch));
  host.appendChild(ul);
  $("#parts-count").textContent = `${flatten(tree).filter((n) => !n.synthetic).length - 1} узла, ${fmt(tree.total)} тр.`;
}

function select(n) {
  if (selected && rowOf.get(selected)) rowOf.get(selected).classList.remove("sel");
  selected = n;
  const li = n && rowOf.get(n);
  if (li) {
    li.classList.add("sel");
    for (let p = li.parentElement; p; p = p.parentElement) if (p.tagName === "DETAILS") p.open = true;
    li.scrollIntoView({ block: "nearest" });
  }
  showHighlight();
}

// наведение / клик по детали на картинке
const ray = new THREE.Raycaster();
const ndc = new THREE.Vector2();
function visibleDeep(o) {
  for (let p = o; p; p = p.parent) if (!p.visible) return false;
  return true;
}
function pickAt(ev) {
  if (!modelRoot) return null;
  const r = canvas.getBoundingClientRect();
  ndc.set(((ev.clientX - r.left) / r.width) * 2 - 1, -((ev.clientY - r.top) / r.height) * 2 + 1);
  ray.setFromCamera(ndc, camera);
  for (const h of ray.intersectObject(modelRoot, true)) {
    if (!visibleDeep(h.object)) continue;
    const n = nodeOf.get(h.object);
    if (n) return n;
  }
  return null;
}
let pending = null, down = null;
canvas.addEventListener("pointermove", (ev) => {
  if (ev.buttons) { tip.hidden = true; return; }
  pending = ev;
});
canvas.addEventListener("pointerleave", () => { pending = null; hovered = null; tip.hidden = true; showHighlight(); });
canvas.addEventListener("pointerdown", (ev) => { down = { x: ev.clientX, y: ev.clientY, t: performance.now() }; });
canvas.addEventListener("pointerup", (ev) => {
  if (!down) return;
  const moved = Math.hypot(ev.clientX - down.x, ev.clientY - down.y);
  const quick = performance.now() - down.t < 450;
  down = null;
  if (moved < 5 && quick) select(pickAt(ev));
});
function processHover() {
  if (!pending) return;
  const ev = pending;
  pending = null;
  const n = pickAt(ev);
  hovered = n;
  if (n) {
    const r = stage.getBoundingClientRect();
    tip.innerHTML = labelOf(n);
    tip.hidden = false;
    tip.style.transform = `translate(${Math.min(ev.clientX - r.left + 14, r.width - 190)}px, ${ev.clientY - r.top + 16}px)`;
  } else {
    tip.hidden = true;
  }
  showHighlight();
}

async function load() {
  const manifest = await fetch(MODEL + "manifest.json").then((r) => {
    if (!r.ok) throw new Error(`manifest.json: HTTP ${r.status}`);
    return r.json();
  });
  const collada = await new Promise((res, rej) =>
    new ColladaLoader().load(MODEL + manifest.model, res, undefined,
      (e) => rej(new Error(`${manifest.model}: ${(e && e.message) || e}`))));
  modelRoot = findRoot(collada.scene);
  const fixed = applyMaterials(modelRoot, manifest, loadTexture);
  if (fixed.missing.length) console.warn("материалы без текстуры:", fixed.missing);
  materials = fixed.materials;
  scene.add(collada.scene);
  collada.scene.updateMatrixWorld(true);

  tree = buildTree(modelRoot);
  for (const n of flatten(tree)) nodeOf.set(n.obj, n);
  setExplode = makeExploder(tree);
  buildList();
  window.__uaz = { THREE, scene, camera, controls, tree, flyTo, setExplode, select, ready: false };
}

// --- панель управления ------------------------------------------------------
$("#views").addEventListener("click", (e) => {
  const b = e.target.closest("button[data-view]");
  if (b) flyTo(b.dataset.view);
});
$("#opt-rotate").addEventListener("change", (e) => { anim = null; controls.autoRotate = e.target.checked; });
$("#opt-wire").addEventListener("change", (e) => { for (const m of materials) m.wireframe = e.target.checked; });
$("#opt-pixel").addEventListener("change", (e) => { pixelMode = e.target.checked; resize(); });
$("#opt-grid").addEventListener("change", (e) => { grid.visible = e.target.checked; });
$("#explode").addEventListener("input", (e) => {
  const k = e.target.value / 100;
  setExplode(k);
  zoomForExplode(k);
  $("#explode-val").textContent = k ? `${Math.round(k * 100)} %` : "выкл.";
  showHighlight();
});
$("#showall").addEventListener("click", () => {
  if (!tree) return;
  for (const n of flatten(tree)) n.obj.visible = true;
  for (const cb of document.querySelectorAll("#parts input[type=checkbox]")) cb.checked = true;
});

// --- цикл -------------------------------------------------------------------
let firstFrame = true;
function frame(now) {
  requestAnimationFrame(frame);
  stepAnim(now);
  controls.update();
  sky.position.copy(camera.position);
  processHover();
  renderer.render(scene, camera);
  if (firstFrame && modelRoot) {
    firstFrame = false;
    loading.classList.add("hidden");
    if (window.__uaz) window.__uaz.ready = true;
  }
}
requestAnimationFrame(frame);

load().catch((e) => fail(String((e && e.message) || e), e));
