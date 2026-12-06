"""
preview.py — программный рендер собранной модели (для проверки геометрии
и проверки UV). Собственный растеризатор с z-буфером, ближним туманом и
постоянной подсветкой — визуально близко к тому, как модель будет в Unity.
"""
from __future__ import annotations

import math

import numpy as np
from PIL import Image

from geom import Node, m_identity, m_mul, m_apply, vcross, vsub, vnorm, vdot, m_compose
import texture as T


class Camera:
    def __init__(self, eye, target, up=(0, 1, 0), fov=55.0, w=960, h=720):
        self.eye = np.array(eye, np.float64)
        f = np.array(target, np.float64) - self.eye
        f /= np.linalg.norm(f)
        up = np.array(up, np.float64)
        s = np.cross(f, up)
        s /= np.linalg.norm(s)
        u = np.cross(s, f)
        self.f, self.s, self.u = f, s, u
        self.fov = math.radians(fov)
        self.w, self.h = w, h
        self.focal = (h * 0.5) / math.tan(self.fov * 0.5)

    def project(self, pts):
        pts = np.asarray(pts, np.float64) - self.eye
        x = pts @ self.s
        y = pts @ self.u
        z = pts @ self.f
        zz = np.maximum(z, 1e-4)
        sx = self.w * 0.5 + x / zz * self.focal
        sy = self.h * 0.5 - y / zz * self.focal
        return np.stack([sx, sy, z], -1)


def gather(node: Node, mat_tex: dict, mats: dict, out_tris, out_uv, out_tex, out_mat, out_norm):
    """Собрать треугольники мира + UV + индекс текстуры + материал."""
    stack = [(node, m_identity())]
    W = m_identity()
    while stack:
        n, parent = stack.pop()
        M = m_mul(parent, n.transform)
        for p in n.parts:
            info = mats.get(p.material)
            if info is None:
                continue
            tex = info["tex"]
            tex_of_mat = tex
            mpt = info["mpt"]
            V = np.array([m_apply(M, v) for v in p.verts], np.float64) if p.verts else None
            if V is None:
                continue
            # нормали вершин (с усреднением для сглаженных частей)
            vn = np.zeros_like(V)
            for f in p.faces:
                for k in range(1, len(f) - 1):
                    a, b, c = f[0], f[k], f[k + 1]
                    _n = np.cross(V[b] - V[a], V[c] - V[a])
                    vn[a] += _n; vn[b] += _n; vn[c] += _n
            ln = np.linalg.norm(vn, axis=1, keepdims=True)
            ln[ln < 1e-9] = 1
            vn /= ln
            for f, uvf in zip(p.faces, p.uv_faces):
                uvs = np.array(uvf, np.float64) / mpt
                fn = np.cross(V[f[1]] - V[f[0]], V[f[2]] - V[f[0]])
                fnn = fn / max(1e-9, np.linalg.norm(fn))
                for k in range(1, len(f) - 1):
                    out_tris.append((V[f[0]], V[f[k]], V[f[k + 1]]))
                    out_uv.append((uvs[0], uvs[k], uvs[k + 1]))
                    out_tex.append(p.material)
                    out_mat.append(p.material)
                    if p.smooth:
                        nv = vn[f[0]] + vn[f[k]] + vn[f[k + 1]]
                        nv = nv / max(1e-9, np.linalg.norm(nv))
                        out_norm.append(nv)
                    else:
                        out_norm.append(fnn)
        for c in n.children:
            stack.append((c, M))


def render(node: Node, mats: dict, texes: dict, cam: Camera, bg=None,
           fog=(130, 140, 150), fog_start=60.0, fog_end=400.0, ambient=0.42,
           light=(0.45, 0.82, 0.35), ssao=0.0, wire=False):
    img = bg_gradient(cam) if bg is None else np.zeros((cam.h, cam.w, 3), np.float32)
    if bg is not None:
        img[:] = np.array(bg, np.float32)
    zbuf = np.full((cam.h, cam.w), 1e30, np.float64)
    tris, uvs, tidx, mnames, nrm = [], [], [], [], []
    gather(node, None, mats, tris, uvs, tidx, mnames, nrm)
    if not tris:
        return img
    V = np.array(tris, np.float64)          # (N,3,3)
    UV = np.array(uvs, np.float64)          # (N,3,2)
    N = len(tris)
    P = cam.project(V.reshape(-1, 3)).reshape(N, 3, 3)
    # отсечение: все три вершины за камерой -> пропуск
    ok = (P[:, :, 2] > 0.08).all(axis=1)
    # нормали
    nrm = np.array(nrm, np.float64)
    shade = np.abs(nrm @ np.array(light, np.float64))
    shade = ambient + (1 - ambient) * shade
    # простая имитация AO по высоте (у земли темнее)
    hgt = V[:, :, 1].mean(axis=1)
    ao = np.clip(0.80 + hgt / 5.0, 0.80, 1.0) if ssao else 1.0
    shade = shade * (ao if ssao else 1.0)
    s = np.eye(3)
    # растеризация
    for i in range(N):
        if not ok[i]:
            continue
        uv0, uv1, uv2 = UV[i]
        p0, p1, p2 = P[i]
        xmin = int(max(0, math.floor(min(p0[0], p1[0], p2[0]))))
        xmax = int(min(cam.w - 1, math.ceil(max(p0[0], p1[0], p2[0]))))
        ymin = int(max(0, math.floor(min(p0[1], p1[1], p2[1]))))
        ymax = int(min(cam.h - 1, math.ceil(max(p0[1], p1[1], p2[1]))))
        if xmin > xmax or ymin > ymax:
            continue
        area = (p1[0] - p0[0]) * (p2[1] - p0[1]) - (p2[0] - p0[0]) * (p1[1] - p0[1])
        if abs(area) < 1e-9:
            continue
        sub = zbuf[ymin:ymax + 1, xmin:xmax + 1]
        xs = np.arange(xmin, xmax + 1, dtype=np.float64)
        ys = np.arange(ymin, ymax + 1, dtype=np.float64)
        gx, gy = np.meshgrid(xs + 0.5, ys + 0.5)
        inv = 1.0 / area
        w0 = ((p1[0] - gx) * (p2[1] - gy) - (p2[0] - gx) * (p1[1] - gy)) * inv
        w1 = ((p2[0] - gx) * (p0[1] - gy) - (p0[0] - gx) * (p2[1] - gy)) * inv
        w2 = 1 - w0 - w1
        inside = (w0 >= -0.002) & (w1 >= -0.002) & (w2 >= -0.002)
        if not inside.any():
            continue
        z = np.where(inside, w0 * p0[2] + w1 * p1[2] + w2 * p2[2], 1e30)
        mask = inside & (z < sub)
        if not mask.any():
            continue
        u = w0 * uv0[0] + w1 * uv1[0] + w2 * uv2[0]
        v = w0 * uv0[1] + w1 * uv1[1] + w2 * uv2[1]
        tex_img = texes.get(mats[tidx[i]]["tex"])
        if tex_img is None:
            col = np.array([200, 200, 200], np.float32)
        else:
            th, tw = tex_img.shape[:2]
            ix = (np.mod(u, 1.0) * (tw - 1)).astype(int)
            # V в Unity/COLLADA: 0 — НИЗ картинки, а строка 0 массива — её верх.
            # Раньше здесь не было переворота: превью показывало перевёрнутые
            # надписи, и по нему нельзя было проверить номер на башне.
            iy = ((1.0 - np.mod(v, 1.0)) * (th - 1)).astype(int)
            col = tex_img[iy, ix].astype(np.float32)
        lit = col * shade[i]
        # туман
        zz = z[mask]
        f = np.clip((zz - fog_start) / max(1e-3, fog_end - fog_start), 0, 1) ** 0.8
        lit = lit[mask] * (1 - f[:, None]) + np.array(fog, np.float32)[None, :] * f[:, None]
        reg = img[ymin:ymax + 1, xmin:xmax + 1]
        reg[mask] = lit
        sub[mask] = z[mask]
    return img


def sky(img, horizon=(174, 180, 178), zenith=(70, 96, 136), ground=(120, 118, 96)):
    """Фон: небо + земля, только там, где нет геометрии (альфа-маска не нужна —
    просто градиент подставляется до рендера)."""
    return img


def bg_gradient(cam: Camera, horizon=(176, 182, 180), zenith=(68, 94, 134),
                ground=(118, 116, 94)):
    h, w = cam.h, cam.w
    t = np.arange(h, dtype=np.float32) / h
    top = np.array(zenith, np.float32)
    mid = np.array(horizon, np.float32)
    bot = np.array(ground, np.float32)
    col = np.where((t < 0.55)[:, None], mid * (1 - (t / 0.55)[:, None]) + top * (t / 0.55)[:, None],
                   mid * (1 - ((t - 0.55) / 0.45)[:, None]) + bot * ((t - 0.55) / 0.45)[:, None])
    return np.broadcast_to(col[:, None, :], (h, w, 3)).copy()
