"""
wheel.py — колесо «буханки»: шина, стальной диск, ступица.

Колёса намеренно крупнее настоящих (R 0,46 вместо ≈0,38): толстая шина с
грунтозацепами и светлый штампованный диск читаются главным «героем» силуэта.
Колесо строится вокруг оси X, наружная сторона — +X; правое колесо
разворачивается на 180° вокруг Y, а не зеркалится (обход граней сохраняется).

Узел колеса состоит из отдельных дочерних узлов: tire / rim / hub.
"""
from __future__ import annotations

import math

from geom import Node, m_compose, m_rot_x

import gx
from dims import WHEEL_R, WHEEL_W, RIM_R, WHEEL_X, WHEEL_Z

SEG = 16
W_BASE = 0.30                  # ширина, под которую нарисованы профили шины/диска/ступицы
K_W = WHEEL_W / W_BASE         # во сколько раз колесо шире (по оси X)
R_TREAD = 0.445                # основание протектора (зацепы добавляют ~1,5 см)
LUG_H = WHEEL_R - R_TREAD


def _tire(parent: Node, tag: str):
    n = Node(f"tire_{tag}", parent)
    n.meta["role"] = "tire"
    wall = n.part("sidewalls", "tire_wall")
    half = [(0.138, RIM_R), (0.154, 0.340), (0.150, 0.405), (0.120, 0.437),
            (0.095, R_TREAD)]
    for s in (1, -1):
        prof = [(s * t, r) for t, r in half]
        if s < 0:
            prof = prof[::-1]
        gx.lathe(wall, (0, 0, 0), (1, 0, 0), prof, SEG, uv="polar",
                 polar_r=WHEEL_R)
    tread = n.part("tread", "tire_tread")
    gx.lathe(tread, (0, 0, 0), (1, 0, 0), [(-0.095, R_TREAD), (0.095, R_TREAD)],
             SEG, uv="cyl", uv_scale=1.0)
    # грунтозацепы: по одному на сегмент, чуть шире протектора
    # внешний угол зацепа не должен выходить за R = WHEEL_R (иначе колесо «проваливается»)
    tang = 2 * math.pi * R_TREAD / SEG * 0.56
    lug_h = LUG_H + 0.004
    rc = math.sqrt(max(WHEEL_R ** 2 - (tang / 2) ** 2, 0.0)) - lug_h / 2 - 0.0005
    for i in range(SEG):
        a = 2 * math.pi * (i + 0.5) / SEG
        c = (0.0, rc * math.cos(a), rc * math.sin(a))
        gx.box(tread, c, (0.188, lug_h, tang), skip="y", rot=m_rot_x(a))
    return n


def _rim(parent: Node, tag: str):
    n = Node(f"rim_{tag}", parent)
    n.meta["role"] = "rim"
    face = n.part("disc", "rim_face")
    prof = [(0.150, 0.289), (0.158, 0.273), (0.140, 0.262), (0.113, 0.246),
            (0.108, 0.160), (0.116, 0.082), (0.124, 0.0)]
    gx.lathe(face, (0, 0, 0), (1, 0, 0), prof[::-1], SEG, uv="polar",
             polar_r=0.30)
    back = n.part("back", "rim_back")
    gx.disc_face(back, (-0.125, 0, 0), (-1, 0, 0), 0.272, SEG, uv="polar",
                 polar_r=0.30)
    lip = n.part("lip", "rim_back")
    gx.lathe(lip, (0, 0, 0), (1, 0, 0), [(-0.125, 0.272), (-0.138, 0.289),
                                         (0.150, 0.289)][::-1], SEG, uv="cyl")
    return n


def _hub(parent: Node, tag: str):
    n = Node(f"hub_{tag}", parent)
    n.meta["role"] = "hub"
    cap = n.part("cap", "chrome")
    gx.lathe(cap, (0, 0, 0), (1, 0, 0),
             [(0.110, 0.080), (0.148, 0.080), (0.162, 0.060), (0.166, 0.0)][::-1],
             SEG, uv="cyl", uv_scale=2.0)
    nuts = n.part("lug_nuts", "steel")
    for i in range(5):
        a = math.pi / 2 + 2 * math.pi * i / 5
        y, z = math.cos(a) * 0.118, math.sin(a) * 0.118
        gx.cyl(nuts, (0.108, y, z), (0.134, y, z), 0.021, 0.018, 6, caps=True,
               uv_scale=3.0)
    inner = n.part("axle_end", "steel")
    gx.cyl(inner, (-0.125, 0, 0), (-0.250, 0, 0), 0.085, 0.060, 8, uv_scale=2.0)
    return n


def build_wheel(tag: str, side: int, z: float) -> Node:
    """tag: FL/FR/RL/RR; side: +1 левый борт, −1 правый."""
    w = Node(f"wheel_{tag}")
    w.meta["role"] = "wheel"
    w.meta["radius"] = WHEEL_R
    w.meta["width"] = WHEEL_W
    _tire(w, tag)
    _rim(w, tag)
    _hub(w, tag)
    if abs(K_W - 1.0) > 1e-9:       # шире вдоль оси: растягиваем только X (радиусы не меняются)
        for n in w.walk():
            for part in n.parts:
                part.verts = [(x * K_W, y, z) for (x, y, z) in part.verts]
    w.transform = m_compose(t=(side * WHEEL_X, WHEEL_R, z),
                            rot=(0, 0 if side > 0 else 180, 0))
    return w


def build_wheels() -> list[Node]:
    out = []
    for zi, zt in zip(WHEEL_Z, ("F", "R")):
        for side, st in ((1, "L"), (-1, "R")):
            out.append(build_wheel(zt + st, side, zi))
    return out
