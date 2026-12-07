// parts.js — «детали» модели без DOM и WebGL: дерево узлов, треугольники,
// материалы по manifest.json и разнесение деталей. Это отдельный модуль, чтобы
// те же функции гонялись и в браузере (main.js), и в Node (test/check.mjs).
import * as THREE from "three";

/** Треугольники собственной геометрии узла (без детей). */
export function ownTris(o) {
  const g = o.geometry;
  if (!g) return 0;
  return Math.round((g.index ? g.index.count : g.attributes.position.count) / 3);
}

/** Рамка собственной геометрии узла в мировых координатах (null у узла-группы). */
export function ownBox(o, out = new THREE.Box3()) {
  const g = o.geometry;
  if (!g) return null;
  if (!g.boundingBox) g.computeBoundingBox();
  return out.copy(g.boundingBox).applyMatrix4(o.matrixWorld);
}

/** Рамка узла для подсветки: своя геометрия, а у группы — всё поддерево. */
export function boxOf(o, out = new THREE.Box3()) {
  return ownBox(o, out) || out.setFromObject(o);
}

/** Корень машины в загруженной сцене. */
export function findRoot(scene) {
  return scene.getObjectByName("UAZ_Bukhanka") || scene;
}

/**
 * Дерево узлов {name, obj, parent, depth, own, total, synthetic, children[]}
 * (камеры и свет пропускаем). own — треугольники собственной геометрии узла,
 * total — всего в поддереве.
 *
 * Тонкость ColladaLoader: у узла COLLADA, где есть и геометрия, и дочерние узлы
 * (кузов, двери, лобовое), получается Group, а собственная геометрия узла
 * кладётся в БЕЗЫМЯННЫЙ Mesh внутри него. Такой Mesh показываем отдельной
 * строкой «оболочка» (synthetic) — её можно скрыть отдельно от дверей и стёкол.
 */
export function buildTree(root) {
  const walk = (o, depth, parent, synthetic = false) => {
    const node = { name: o.name || "(без имени)", obj: o, parent, depth, own: ownTris(o), total: 0, children: [], synthetic };
    for (const c of o.children) {
      if (c.isCamera || c.isLight) continue;
      if (c.isMesh && !c.name) {
        const sh = walk(c, depth + 1, node, true);
        sh.name = "оболочка";
        node.children.unshift(sh);
        node.own += sh.own;
      } else {
        node.children.push(walk(c, depth + 1, node));
      }
    }
    node.total = ownTris(o) + node.children.reduce((a, c) => a + c.total, 0);
    return node;
  };
  return walk(root, 0, null);
}

/** Плоский список всех узлов дерева (корень первым). */
export function flatten(tree, out = []) {
  out.push(tree);
  for (const c of tree.children) flatten(c, out);
  return out;
}

/**
 * Заменяет материалы ColladaLoader на MeshLambertMaterial (без бликов, как в
 * превью ВЭУ). Текстуру берём из manifest.materials — разбор эффектов COLLADA
 * у ColladaLoader местами теряет map (в web/ та же страховка). Запасной путь —
 * map, который всё-таки разобрал загрузчик; нет и его — пурпурный цвет-«крик».
 *
 * loadTexture(путь_из_манифеста) -> THREE.Texture  (в браузере TextureLoader)
 */
export function applyMaterials(root, manifest, loadTexture) {
  const info = new Map((manifest.materials || []).map((m) => [m.name, m]));
  const made = new Map();
  const texCache = new Map();
  const missing = new Set();

  const pick = (src) => {
    const key = ((src && src.name) || "").trim().replace(/^mat_/, "");
    if (made.has(key)) return made.get(key);
    const mi = info.get(key);
    let map = null;
    if (mi) {
      if (!texCache.has(mi.texture)) texCache.set(mi.texture, loadTexture(mi.texture));
      map = texCache.get(mi.texture);
    } else if (src && src.map) {
      map = src.map;
    }
    if (!map) missing.add(key || "(без имени)");
    const m = new THREE.MeshLambertMaterial(map ? { map } : { color: 0xff00ff });
    m.name = key;
    made.set(key, m);
    return m;
  };

  root.traverse((o) => {
    if (!o.isMesh) return;
    o.material = Array.isArray(o.material) ? o.material.map(pick) : pick(o.material);
  });
  return { materials: [...made.values()], textures: [...texCache.values()], missing: [...missing] };
}

/**
 * Разнос деталей: каждая деталь уезжает от центра модели пропорционально своему
 * смещению от него; диск и ступица колеса дополнительно уходят наружу по оси,
 * иначе три соосные детали остались бы на одном месте. Вся модель приподнимается
 * ровно настолько, чтобы нижняя деталь не ушла под землю.
 *
 * Возвращает setExplode(k), k от 0 (исходное положение) до 1.
 */
export function makeExploder(tree, { spread = 0.9, axial = { rim: 0.34, hub: 0.62 } } = {}) {
  const root = tree.obj;
  root.updateMatrixWorld(true);
  const C = new THREE.Box3().setFromObject(root).getCenter(new THREE.Vector3());

  const items = [];
  const dw = new Map(); // node -> смещение в мировых координатах при k = 1
  let minY = Infinity;

  const visit = (node) => {
    const o = node.obj;
    if (node !== tree) {
      const b = boxOf(o);
      const c = b.getCenter(new THREE.Vector3());
      const d = c.clone().sub(C).multiplyScalar(spread);
      const ax = axial[(/^(rim|hub)_/.exec(node.name) || [])[1]];
      if (ax) d.x += (c.x >= 0 ? 1 : -1) * ax;
      dw.set(node, d);
      minY = Math.min(minY, b.min.y + d.y);
    } else {
      dw.set(node, new THREE.Vector3());
    }
    for (const ch of node.children) visit(ch);
  };
  visit(tree);

  // общий подъём: у родителя и ребёнка он одинаков, поэтому в локальных смещениях сокращается
  const lift = Math.max(0, 0.03 - minY);
  for (const d of dw.values()) d.y += lift;
  dw.get(tree).set(0, 0, 0);

  const q = new THREE.Quaternion();
  const link = (node, parent) => {
    if (parent) {
      parent.obj.getWorldQuaternion(q).invert();
      const local = dw.get(node).clone().sub(dw.get(parent)).applyQuaternion(q);
      items.push({ obj: node.obj, orig: node.obj.position.clone(), local });
    }
    for (const ch of node.children) link(ch, node);
  };
  link(tree, null);

  return function setExplode(k) {
    for (const it of items) it.obj.position.copy(it.orig).addScaledVector(it.local, k);
    root.updateMatrixWorld(true);
  };
}
