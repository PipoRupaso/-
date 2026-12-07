"""
prender.py — программный рендер «буханки» с перспективно-корректными UV.

Растеризатор tools/wtg/preview.py интерполирует UV в экранном пространстве
(как PS1): на длинных полигонах, увиденных под углом, текстура «плывёт» —
прямая полоса по борту изгибается. В Unity так не будет, а по превью надо
оценивать форму и расположение деталей, поэтому здесь UV интерполируются
по 1/z. Всё остальное (камера, сбор треугольников, освещение, туман, AO по
высоте, фон) берётся из preview.py без изменений.
"""
from __future__ import annotations

import math

import numpy as np

import preview as PV


def render(node, mats, texes, cam, bg=None, fog=(130, 140, 150), fog_start=60.0,
           fog_end=400.0, ambient=0.42, light=(0.45, 0.82, 0.35), ssao=0.0,
           cull=False, alpha=None):
    """cull — отсекать задние грани, как Unity (Cull Back): без этого превью показывает салон «сквозь»
    односторонние стенки и не ловит грани с нормалью не в ту сторону. alpha — {материал: непрозрачность}:
    такие треугольники рисуются после остальных смешиванием, глубину не пишут (как стекло в игре)."""
    img = PV.bg_gradient(cam) if bg is None else np.zeros((cam.h, cam.w, 3), np.float32)
    if bg is not None:
        img[:] = np.array(bg, np.float32)
    zbuf = np.full((cam.h, cam.w), 1e30, np.float64)
    tris, uvs, tidx, mnames, nrm = [], [], [], [], []
    PV.gather(node, None, mats, tris, uvs, tidx, mnames, nrm)
    if not tris:
        return img
    V = np.array(tris, np.float64)
    UV = np.array(uvs, np.float64)
    N = len(tris)
    P = cam.project(V.reshape(-1, 3)).reshape(N, 3, 3)
    ok = (P[:, :, 2] > 0.08).all(axis=1)
    nrm = np.array(nrm, np.float64)
    shade = np.abs(nrm @ np.array(light, np.float64))
    shade = ambient + (1 - ambient) * shade
    hgt = V[:, :, 1].mean(axis=1)
    ao = np.clip(0.80 + hgt / 5.0, 0.80, 1.0) if ssao else 1.0
    shade = shade * (ao if ssao else 1.0)
    if cull:
        to_cam = cam.eye[None, :] - V[:, 0, :]
        ok &= (nrm * to_cam).sum(axis=1) > 0.0
    alpha = alpha or {}
    a_of = [alpha.get(m) for m in mnames] if mnames else [alpha.get(m) for m in tidx]
    order = [i for i in range(N) if a_of[i] is None] + [i for i in range(N) if a_of[i] is not None]

    for i in order:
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
        # перспективно-корректная интерполяция: линейно по 1/z
        i0, i1, i2 = 1.0 / p0[2], 1.0 / p1[2], 1.0 / p2[2]
        iz = w0 * i0 + w1 * i1 + w2 * i2
        iz = np.where(inside, np.maximum(iz, 1e-12), 1.0)
        z = np.where(inside, 1.0 / iz, 1e30)
        mask = inside & (z < sub)
        if not mask.any():
            continue
        u = (w0 * uv0[0] * i0 + w1 * uv1[0] * i1 + w2 * uv2[0] * i2) / iz
        v = (w0 * uv0[1] * i0 + w1 * uv1[1] * i1 + w2 * uv2[1] * i2) / iz
        tex_img = texes.get(mats[tidx[i]]["tex"])
        if tex_img is None:
            col = np.array([200, 200, 200], np.float32)
        else:
            th, tw = tex_img.shape[:2]
            ix = (np.mod(u, 1.0) * (tw - 1)).astype(int)
            iy = ((1.0 - np.mod(v, 1.0)) * (th - 1)).astype(int)   # V: 0 — низ картинки
            col = tex_img[iy, ix].astype(np.float32)
        lit = col * shade[i]
        zz = z[mask]
        f = np.clip((zz - fog_start) / max(1e-3, fog_end - fog_start), 0, 1) ** 0.8
        lit = lit[mask] * (1 - f[:, None]) + np.array(fog, np.float32)[None, :] * f[:, None]
        reg = img[ymin:ymax + 1, xmin:xmax + 1]
        if a_of[i] is None:
            reg[mask] = lit
            sub[mask] = z[mask]
        else:
            reg[mask] = reg[mask] * (1.0 - a_of[i]) + lit * a_of[i]
    return img
