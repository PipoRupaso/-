// check.mjs — проверка просмотрщика без браузера (npm run check).
// ColladaLoader разбирает DAE «буханки» (DOMParser из @xmldom/xmldom), загрузка
// картинок подменена заглушкой. Проверяет то, на что опирается main.js: имена
// узлов, число треугольников, материалы -> текстуры, разнос деталей.
import { DOMParser } from "@xmldom/xmldom";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import * as THREE from "three";
import { ColladaLoader } from "three/examples/jsm/loaders/ColladaLoader.js";
import { applyMaterials, boxOf, buildTree, findRoot, flatten, makeExploder, ownBox } from "../src/parts.js";

globalThis.DOMParser = DOMParser;

const HERE = path.dirname(fileURLToPath(import.meta.url));
const MODEL = path.resolve(HERE, "../../../../Assets/WindTurbinePark/Vehicles/UAZ_Bukhanka");
const manifest = JSON.parse(fs.readFileSync(path.join(MODEL, "manifest.json"), "utf8"));

let fails = 0;
const ok = (cond, msg) => {
  console.log(`${cond ? "  ok  " : " FAIL "} ${msg}`);
  if (!cond) fails++;
};

// --- разбор DAE ------------------------------------------------------------
const requested = [];
THREE.TextureLoader.prototype.load = function (url) {
  requested.push(url);
  return new THREE.Texture();
};
const logged = [];
for (const k of ["warn", "error"]) {
  const orig = console[k];
  console[k] = (...a) => { logged.push(`${k}: ${a.join(" ")}`); };
  console[`_${k}`] = orig;
}

const daeText = fs.readFileSync(path.join(MODEL, manifest.model), "utf8");
const collada = new ColladaLoader().parse(daeText, "model/Models/");
const root = findRoot(collada.scene);
root.updateMatrixWorld(true);
console.log(`DAE: ${(daeText.length / 1024).toFixed(0)} КБ, сообщений загрузчика: ${logged.length}`);
for (const l of logged.slice(0, 5)) console.log("   ", l);

ok(root.name === "UAZ_Bukhanka", `корень модели: «${root.name}»`);

// --- дерево и треугольники -------------------------------------------------
const tree = buildTree(root);
const all = flatten(tree);                       // вместе со строками «оболочка»
const nodes = all.filter((n) => !n.synthetic);   // узлы модели, как в манифесте
const byName = new Map(nodes.map((n) => [n.name, n]));
ok(nodes.length === manifest.nodes.length, `узлов ${nodes.length} = в манифесте ${manifest.nodes.length}`);
ok(tree.total === manifest.triangles, `треугольников ${tree.total} = в манифесте ${manifest.triangles}`);
const wrong = manifest.nodes.filter((m) => !byName.has(m.name) || byName.get(m.name).own !== m.triangles);
ok(wrong.length === 0, `имена и число треугольников каждого узла совпадают с манифестом${wrong.length ? ": " + wrong.map((w) => w.name).join(", ") : ""}`);
const shells = all.filter((n) => n.synthetic).map((n) => n.parent.name);
ok(shells.length === 6 && shells.includes("body"), `узлов с «оболочкой» (геометрия + дети): ${shells.join(", ")}`);
for (const w of ["wheel_FL", "wheel_FR", "wheel_RL", "wheel_RR"]) {
  const n = byName.get(w);
  const kids = n ? n.children.map((c) => c.name.split("_")[0]).sort().join("+") : "нет";
  ok(kids === "hub+rim+tire", `${w}: ${kids}`);
}
ok(["body", "chassis", "bumper_front", "bumper_rear", "grille", "mirror_L", "mirror_R"].every((n) => byName.has(n)), "основные детали на месте");

// колёса стоят там, где сказано в манифесте (ловит транспонированные матрицы в DAE)
for (const [name, pos] of Object.entries(manifest.wheels)) {
  const p = byName.get(name).obj.getWorldPosition(new THREE.Vector3());
  const d = Math.hypot(p.x - pos[0], p.y - pos[1], p.z - pos[2]);
  ok(d < 1e-3, `${name} в мире (${p.x.toFixed(2)}, ${p.y.toFixed(2)}, ${p.z.toFixed(2)}), ожидается (${pos.join(", ")})`);
}

// --- габариты --------------------------------------------------------------
const box = new THREE.Box3().setFromObject(root);
const size = box.getSize(new THREE.Vector3());
console.log(`габариты: x[${box.min.x.toFixed(3)} ${box.max.x.toFixed(3)}] y[${box.min.y.toFixed(3)} ${box.max.y.toFixed(3)}] z[${box.min.z.toFixed(3)} ${box.max.z.toFixed(3)}]`);
ok(Math.abs(box.min.x + box.max.x) < 1e-3, "симметрия по X");
ok(box.min.y > -0.01 && box.min.y < 0.02, "колёса стоят на земле (y≈0)");
ok(size.z > 4.4 && size.z < 4.8 && size.y > 2.0 && size.y < 2.3, `размеры ${size.x.toFixed(2)}×${size.y.toFixed(2)}×${size.z.toFixed(2)} м`);

// --- нормали вершин --------------------------------------------------------
// Нулевая нормаль даёт чёрную грань в Unity и Three.js. Растеризатор превью нормали
// вершин не читает, так что только здесь это и видно (так нашлись окно левой двери
// и лобовая панель кузова, у которых первые три вершины полигона лежали на прямой).
{
  const badBy = new Map();
  root.traverse((o) => {
    if (!o.isMesh) return;
    const N = o.geometry.attributes.normal;
    let bad = 0;
    for (let k = 0; k < N.count; k++) {
      const l = Math.hypot(N.getX(k), N.getY(k), N.getZ(k));
      if (!isFinite(l) || Math.abs(l - 1) > 0.02) bad++;
    }
    if (bad) badBy.set(o.name || `${o.parent.name}/оболочка`, bad);
  });
  ok(badBy.size === 0, `нормали всех вершин единичные${badBy.size ? ": " + [...badBy].map(([k, v]) => `${k} (${v})`).join(", ") : ""}`);
}

// --- материалы -------------------------------------------------------------
const texPaths = [];
const res = applyMaterials(root, manifest, (p) => { texPaths.push(p); return new THREE.Texture(); });
ok(res.missing.length === 0, `у всех материалов есть текстура${res.missing.length ? " (нет: " + res.missing.join(", ") + ")" : ""}`);
const noFile = texPaths.filter((p) => !fs.existsSync(path.join(MODEL, p)));
ok(noFile.length === 0, `${texPaths.length} текстур из манифеста, все файлы на диске${noFile.length ? ": " + noFile.join(", ") : ""}`);
let meshes = 0, bad = 0;
root.traverse((o) => {
  if (!o.isMesh) return;
  meshes++;
  for (const m of [].concat(o.material)) if (!m.isMeshLambertMaterial) bad++;
});
ok(bad === 0, `${meshes} мешей, у всех Lambert-материалы`);

// --- разнос ----------------------------------------------------------------
const explode = makeExploder(tree);
const rest = all.map((n) => n.obj.position.clone());
explode(1);
root.updateMatrixWorld(true);
let moved = 0, lowest = Infinity, nan = 0;
all.forEach((n, i) => {
  if (n.obj.position.distanceTo(rest[i]) > 1e-6) moved++;
  const b = ownBox(n.obj);
  if (b) {
    lowest = Math.min(lowest, b.min.y);
    if (!isFinite(b.min.x + b.max.x + b.min.y + b.max.y + b.min.z + b.max.z)) nan++;
  }
});
ok(moved >= all.length - 3, `при k=1 сдвинуто ${moved} из ${all.length} узлов`);
ok(lowest > -0.005, `ниже земли ничего не уходит (низ ${lowest.toFixed(3)} м)`);
ok(nan === 0, "в рамках деталей нет NaN");
const big = new THREE.Box3().setFromObject(root).getSize(new THREE.Vector3());
console.log(`   разнесено: ${big.x.toFixed(2)}×${big.y.toFixed(2)}×${big.z.toFixed(2)} м (было ${size.x.toFixed(2)}×${size.y.toFixed(2)}×${size.z.toFixed(2)})`);
// колесо: диск и ступица отходят от шины наружу
const wl = byName.get("wheel_FL"), wr = byName.get("wheel_FR");
const cx = (n, pre) => boxOf(n.children.find((c) => c.name.startsWith(pre)).obj).getCenter(new THREE.Vector3()).x;
ok(cx(wl, "hub") - cx(wl, "tire") > 0.3 && cx(wr, "tire") - cx(wr, "hub") > 0.3, "ступица левого колеса ушла к +X, правого — к −X");
explode(0);
root.updateMatrixWorld(true);
const back = all.every((n, i) => n.obj.position.distanceTo(rest[i]) < 1e-9);
ok(back, "при k=0 всё возвращается на места");

console.log(fails ? `\nпроблем: ${fails}` : "\nвсё в порядке");
process.exit(fails ? 1 : 0);
