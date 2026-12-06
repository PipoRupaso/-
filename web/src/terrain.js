/**
 * terrain.js — рельеф поля из field.json (генерируется tools/wtg/field.py).
 *
 * field.json хранит высоты сетки в дециметрах (целые), 1 единица = 1 метр.
 * Модуль даёт: сетку-меш для рендера, билинейную высоту под ногами,
 * ленты дорог и позиции всех восьми ВЭУ.
 */
import * as THREE from "three";

// размер карты по умолчанию; реальный берётся из field.json (сейчас 6400 м)
export const FIELD = 6400;

export class Field {
  constructor(data) {
    this.data = data;
    this.size = data.size ?? FIELD;
    this.n = data.grid;
    this.step = data.spacing ?? this.size / (this.n - 1);
    this.heights = data.heights.map(v => v / 10);   // дм -> м
    this.sites = data.sites;
    this.roads = data.roads;
    this.roadHalf = data.roadHalfWidth ?? 2.6;
    this.entry = data.entry;
  }

  /** билинейная высота в метрах; за пределами поля — край */
  heightAt(x, z) {
    const n = this.n;
    const fx = Math.min(n - 1.001, Math.max(0, (x + this.size / 2) / this.step));
    const fz = Math.min(n - 1.001, Math.max(0, (z + this.size / 2) / this.step));
    const ix = Math.floor(fx), iz = Math.floor(fz);
    const tx = fx - ix, tz = fz - iz;
    const h = this.heights;
    const a = h[iz * n + ix] * (1 - tx) + h[iz * n + ix + 1] * tx;
    const b = h[(iz + 1) * n + ix] * (1 - tx) + h[(iz + 1) * n + ix + 1] * tx;
    return a * (1 - tz) + b * tz;
  }

  /** нормаль поверхности — для наклона камеры у кромки и мелочей */
  normalAt(x, z) {
    const e = this.step;
    const hx = this.heightAt(x + e, z) - this.heightAt(x - e, z);
    const hz = this.heightAt(x, z + e) - this.heightAt(x, z - e);
    return new THREE.Vector3(-hx, 2 * e, -hz).normalize();
  }

  /** сетка рельефа: stride=1 все узлы, больше — грубее */
  buildTerrain(texGrass, texRock, stride = 1) {
    const n = this.n, st = this.step * stride;
    const cols = Math.floor((n - 1) / stride) + 1;
    const pos = new Float32Array(cols * cols * 3);
    const uv = new Float32Array(cols * cols * 2);
    const idx = [];
    let p = 0, u = 0;
    for (let jz = 0; jz < cols; jz++) {
      for (let jx = 0; jx < cols; jx++) {
        const x = -this.size / 2 + jx * st;
        const z = -this.size / 2 + jz * st;
        pos[p++] = x;
        pos[p++] = this.heightAt(x, z);
        pos[p++] = z;
        uv[u++] = x / 8;      // тайл травы 8 м
        uv[u++] = z / 8;
      }
    }
    for (let jz = 0; jz < cols - 1; jz++) {
      for (let jx = 0; jx < cols - 1; jx++) {
        const a = jz * cols + jx, b = a + 1, c = a + cols + 1, d = a + cols;
        idx.push(a, b, c, a, c, d);
      }
    }
    const g = new THREE.BufferGeometry();
    g.setAttribute("position", new THREE.BufferAttribute(pos, 3));
    g.setAttribute("uv", new THREE.BufferAttribute(uv, 2));
    g.setIndex(idx);
    g.computeVertexNormals();
    const mat = new THREE.MeshLambertMaterial({ map: texGrass });
    const mesh = new THREE.Mesh(g, mat);
    mesh.name = "terrain";
    mesh.receiveShadow = false;
    return mesh;
  }

  /** дороги: ленты по рельефу, слегка приподнятые над травой */
  buildRoads(texTrack) {
    const group = new THREE.Group();
    group.name = "roads";
    const pos = [], uv = [], idx = [];
    let base = 0;
    const push = (x, z, u, v) => {
      pos.push(x, this.heightAt(x, z) + 0.10, z);
      uv.push(u, v);
    };
    for (const line of this.roads) {
      for (let k = 0; k < line.length - 1; k++) {
        const [ax, az] = line[k];
        const [bx, bz] = line[k + 1];
        const dx = bx - ax, dz = bz - az;
        const L = Math.hypot(dx, dz);
        if (L < 1e-4) continue;
        const nx = (-dz / L) * this.roadHalf;
        const nz = (dx / L) * this.roadHalf;
        const v0 = k * 0.5, v1 = (k + 1) * 0.5;
        push(ax + nx, az + nz, 0, v0);
        push(ax - nx, az - nz, 1, v0);
        push(bx - nx, bz - nz, 1, v1);
        push(bx + nx, bz + nz, 0, v1);
        idx.push(base, base + 1, base + 2, base, base + 2, base + 3);
        base += 4;
      }
    }
    const g = new THREE.BufferGeometry();
    g.setAttribute("position", new THREE.Float32BufferAttribute(pos, 3));
    g.setAttribute("uv", new THREE.Float32BufferAttribute(uv, 2));
    g.setIndex(idx);
    g.computeVertexNormals();
    // полигон-оффсет: полотно не мерцает на траве
    const mat = new THREE.MeshLambertMaterial({
      map: texTrack, polygonOffset: true, polygonOffsetFactor: -2, polygonOffsetUnits: -2,
    });
    const mesh = new THREE.Mesh(g, mat);
    mesh.name = "road_mesh";
    group.add(mesh);
    return group;
  }
}
