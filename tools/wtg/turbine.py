"""
turbine.py — сборка ВЭУ-башни: фундамент, башня с фланцами, площадки,
лестница с обручем, гондола, ступица и лопасти.

Геометрия строится в «трубном» варианте: башня — коническая многосекционная
обечайка, гондола — корпус с обтекателем, лопасти — лофт по аэродинамическим
сечениям с круткой и комлем.

Дерево узлов (для анимации в Unity):
  root
   ├─ base            (фундамент, площадка, кран-козырёк, дверь)
   ├─ tower           (секции башни, фланцы, лестницы, площадки)
   ├─ yaw             (гондола: корпус, вал, детали)
   │   └─ rotor       (ступица + 3 * blade_i)
   │        ├─ blade_0 (pitch-узел)
   │        ...
"""
from __future__ import annotations

import math
from dataclasses import dataclass, field

from geom import (Node, Part, beam_between, box, bolt_ring, cylinder, disc, m_apply,
                  extrude, loft, m_compose, m_rot_y, m_translate, quad, revolve,
                  sphere, torus, torus_arc, tube, vadd, vcross, vlen, vlerp,
                  vmul, vnorm, vsub)
import kit


# ---------------------------------------------------------------------------
#  Параметры вариации
# ---------------------------------------------------------------------------
@dataclass
class Variant:
    idx: int
    name: str
    tower_h: float = 28.0
    tower_r0: float = 1.85
    tower_r1: float = 1.05
    sections: int = 4
    nacelle_len: float = 5.6
    nacelle_w: float = 2.2
    nacelle_h: float = 2.3
    rotor_r: float = 22.0
    blade_c: float = 1.55          # максимальная хорда
    blades: int = 3
    pitch_deg: float = 4.0
    cone_deg: float = 4.0
    paint: str = "offwhite"
    paint2: str = "grey"
    wear: int = 1                   # 0..3 пошарпанность
    number: str = "WTG-01"
    # внешние детали
    platforms: int = 3
    cage: bool = True
    helipad: bool = False
    ladder_side: int = 1            # +1/-1 — с какой стороны башни лестница
    door_side: int = 1
    railing_style: str = "galv"     # galv | yellow
    has_crane: bool = True
    has_anemo: bool = True
    has_vane: bool = True
    has_metmast: bool = False
    has_floodlights: bool = True
    has_solar: bool = False
    has_antenna: bool = False
    has_toolbox: bool = True
    has_spare_blade: bool = False
    has_ground_hatch: bool = False
    foundation: str = "pad"         # pad | pile | octagon | rock
    ground_decor: tuple = ("gravel", "fence", "signs")
    nacelle_kind: str = "can"       # can | boxy | short | long
    serrations: bool = False
    tip_fins: bool = False
    tarp_scene: bool = False        # тент/навес у входа (профилактика)
    notes: str = ""
    rotor_phase: float = 90.0      # угол ротора в кадре (град)
    yaw_deg: float = 0.0           # начальный поворот гондолы
    detail: int = 2                # 2 — полный, 1/0 — LOD
    rotor_axis: tuple = (0.0, 0.0, 1.0)


# ---------------------------------------------------------------------------
#  Лопасть
# ---------------------------------------------------------------------------
# Профиль NACA-подобный: (x/c, y/c) верх, затем низ
def _airfoil(thick=0.20, camber=0.030):
    """Выпукло-вогнутый профиль с небольшой кривизной; замкнутое кольцо."""
    xs = [0.0, 0.04, 0.10, 0.20, 0.33, 0.48, 0.63, 0.78, 0.90, 1.0]
    upper, lower = [], []
    for x in xs:
        yt = 5 * thick * (0.2969 * math.sqrt(x) - 0.1260 * x - 0.3516 * x ** 2
                          + 0.2843 * x ** 3 - 0.1036 * x ** 4)
        yc = camber * (1 - (2 * x - 1) ** 2) * 1.4
        upper.append((x, yc + yt))
        lower.append((x, yc - yt * 0.85))
    return upper + list(reversed(lower[1:-1]))


def build_blade(node: Node, v: Variant, mat_root="blade_root", mat="blade",
                length=None, name="blade", segs=8, chord_scale=1.0):
    """Лопасть вдоль +Y от комля к концу: крутка, предызгиб, сужение."""
    L = length if length else v.rotor_r * 0.965
    p = node.part(name, mat, smooth=True)
    root_p = node.part(name + "_root", mat_root)

    prof = _airfoil()
    npts = len(prof)
    stations = [0.02, 0.05, 0.09, 0.14, 0.22, 0.32, 0.44, 0.56, 0.68, 0.79, 0.89, 0.96, 1.0]
    CMAX = v.blade_c * chord_scale

    def chord_at(t):
        if t < 0.05:
            return 0.66
        u = (t - 0.05) / 0.95
        base = 0.30 + 0.70 * math.sin(min(1.0, u * 1.65) * math.pi * 0.5)
        taper = 1.0 - 0.68 * u ** 1.9
        return CMAX * base * taper + 0.08

    def thick_at(t):
        return 1.0 if t < 0.10 else max(0.45, 1.0 - 0.58 * ((t - 0.10) / 0.90))

    def twist_at(t):
        return math.radians(15.0) * (1.0 - t) ** 1.35 + math.radians(1.5)

    def bend_at(t):
        return 0.30 * math.sin(t * math.pi * 0.85) * (L / 40.0)

    sections, uvs = [], []
    for t in stations:
        c, th, tw = chord_at(t), thick_at(t), twist_at(t)
        ring, ring_uv = [], []
        for (x, y) in prof:
            px = (x * c - 0.30 * c) * math.cos(tw) - (y * th * c) * math.sin(tw)
            pz = (x * c - 0.30 * c) * math.sin(tw) + (y * th * c) * math.cos(tw) + bend_at(t)
            ring.append((px, t * L, pz))
            ring_uv.append((x * c, t * L * 0.30))
        sections.append(ring)
        uvs.append(ring_uv)
    loft(p, sections, closed_ring=True, uvs=uvs, cap_start=True)

    tip = sections[-1]
    c_tip = (sum(q[0] for q in tip) / npts, L + 0.10, sum(q[2] for q in tip) / npts)
    for k in range(npts):
        p.add_tri(c_tip, tip[k], tip[(k + 1) % npts])

    root_r = 0.52
    cylinder(root_p, (0, -0.10, 0), (0, 1, 0), root_r, root_r * 0.98, 1.06, 10,
             cap_bottom=True, cap_top=False)
    ring0 = sections[0]
    cyl_ring = [(math.cos(2 * math.pi * k / 10) * root_r, 0.94,
                 math.sin(2 * math.pi * k / 10) * root_r) for k in range(10)]
    first10 = [ring0[int(round(i * (npts - 1) / 10)) % npts] for i in range(10)]
    for k in range(10):
        j = (k + 1) % 10
        p.add_quad(cyl_ring[k], cyl_ring[j], first10[j], first10[k],
                   (0, 0), (root_r, 0), (root_r, 0.2), (0, 0.2))
    cylinder(root_p, (0, 1.0, 0), (0, 1, 0), root_r, root_r * 0.62, 0.30, 10,
             cap_bottom=False, cap_top=False)
    cylinder(root_p, (0, -0.16, 0), (0, 1, 0), 0.64, 0.64, 0.12, 12,
             cap_bottom=True, cap_top=True)
    bolt_ring(root_p, (0, -0.05, 0), (0, 1, 0), 0.52, 10, 0.031, 0.05, 4)

    if v.tip_fins:
        fp = node.part(name + "_tipfin", mat)
        box(fp, (0, L * 0.92, 0.0), (0.05, L * 0.14, 0.36), uv_scale=1.0)

    if v.serrations:
        sp = node.part(name + "_serration", mat)
        for i in range(10):
            t = 0.52 + 0.042 * i
            c, th, tw = chord_at(t), thick_at(t), twist_at(t)
            y0 = -0.02 * c
            px = (c - 0.30 * c) * math.cos(tw) - (y0 * th * c) * math.sin(tw)
            pz = (c - 0.30 * c) * math.sin(tw) + (y0 * th * c) * math.cos(tw) + bend_at(t)
            sp.add_tri((px, t * L, pz), (px + 0.10, t * L + 0.26, pz),
                       (px + 0.02, t * L + 0.34, pz), (0, 0), (0.1, 0.1), (0, 0.1))
    return p


# ---------------------------------------------------------------------------
#  Ступица
# ---------------------------------------------------------------------------
def build_hub(node: Node, v: Variant):
    """Ступица-обтекатель вдоль +Z (ось ротора)."""
    p = node.part("hub", "nacelle", smooth=True)
    # тело вращения вокруг Z
    prof = [(0.0, -0.35), (0.55, -0.35), (0.86, 0.0), (0.92, 0.18),
            (0.80, 0.42), (0.55, 0.66), (0.0, 0.86)]
    revolve(p, prof, (0, 0, 0), axis=(0, 0, 1), segments=14)
    # ниша/шов обтекателя
    torus(p, (0, 0, 0.05), 0.90, 0.035, axis=(0, 0, 1), segments=14, sides=4)
    # болты ступицы
    bolt_ring(node.part("hub_bolts", "steel_dark"), (0, 0, 0.02), (0, 0, 1),
              0.80, 12, 0.032, 0.05, 4)
    # комлевой обтекатель (спиннер) отдельным конусом
    sp = node.part("spinner", "paint_acc", smooth=True)
    revolve(sp, [(0.0, 0.86), (0.30, 0.99), (0.55, 1.10), (0.0, 1.30)],
            (0, 0, 0), axis=(0, 0, 1), segments=14)
    return p


# ---------------------------------------------------------------------------
#  Гондола
# ---------------------------------------------------------------------------
def build_nacelle(node: Node, v: Variant):
    """Гондола вдоль +Z (к ротору), Y — вверх, X — влево/вправо."""
    L, W, H = v.nacelle_len, v.nacelle_w, v.nacelle_h
    p = node.part("nacelle_shell", "nacelle", smooth=True)
    z0, z1 = -L * 0.5, L * 0.5   # от хвоста к носу

    # основной корпус: лофт по сечениям (скруглённый прямоугольник)
    def ring_at(zz, w, h, r=0.5, n=12):
        pts = []
        # суперэллипс — «сглаженный» прямоугольник
        for i in range(n):
            a = 2 * math.pi * i / n + math.pi / n
            ca, sa = math.cos(a), math.sin(a)
            x = math.copysign(abs(ca) ** (2 / 3.6), ca) * w * 0.5
            y = math.copysign(abs(sa) ** (2 / 3.6), sa) * h * 0.5
            pts.append((x, y, zz))
        return pts

    if v.nacelle_kind == "boxy":
        secs = [(z0, W * 0.30, H * 0.34), (z0 + L * 0.10, W * 0.92, H * 0.86),
                (z1 - L * 0.22, W, H), (z1 + 0.10, W * 0.86, H * 0.84),
                (z1 + 0.50, W * 0.52, H * 0.50)]
    elif v.nacelle_kind == "short":
        secs = [(z0, W * 0.22, H * 0.26), (z0 + 0.45, W * 0.70, H * 0.66),
                (z1 - 0.5, W, H), (z1 + 0.08, W * 0.90, H * 0.88),
                (z1 + 0.40, W * 0.50, H * 0.48)]
    else:
        secs = [(z0, W * 0.26, H * 0.30), (z0 + L * 0.12, W * 0.84, H * 0.78),
                (z1 - 0.9, W, H), (z1 + 0.06, W * 0.90, H * 0.88),
                (z1 + 0.55, W * 0.44, H * 0.42)]
    loft(p, [ring_at(zz, w, h) for (zz, w, h) in secs], closed_ring=True,
         cap_start=False, cap_end=False)

    # хвостовой обтекатель (носок назад) — закрыть
    tail = ring_at(*secs[0])
    c = (0, secs[0][2] * 0.05, secs[0][0] - 0.55)
    for i in range(len(tail)):
        p.add_tri(c, tail[(i + 1) % len(tail)], tail[i])
    # скругление хвоста: ещё один пояс
    dome = [(secs[0][1] * 0.62, secs[0][0] + 0.02), (secs[0][1] * 0.30, secs[0][0] - 0.52)]
    revolve(node.part("nacelle_tailcap", "nacelle", smooth=True),
            dome, (0, secs[0][2] * 0.05, 0), axis=(0, 0, -1), segments=12,
            cap_ends=True)

    # нос (насадко на ступицу) — закрыт, ступица садится сверху
    nose = ring_at(*secs[-1])
    c = (0, secs[-1][2] * 0.08, secs[-1][0] + 0.30)
    for i in range(len(nose)):
        p.add_tri(c, nose[i], nose[(i + 1) % len(nose)])

    # «спина» гондолы: площадка обслуживания + поручни
    roof = H * 0.5
    box(node.part("nacelle_deck_base", "nacelle_panel"),
        (0, roof - 0.06, L * 0.02), (W * 0.70, 0.22, L * 0.36))
    kit.platform(node, "grate", (0, roof + 0.06, L * 0.02), (W * 0.68, L * 0.34), 0.06,
                 mat_frame="galv", name="nacelle_deck")
    for sign, nm in ((-1, "l"), (1, "r")):
        x = sign * W * 0.33
        # два отрезка перил с проёмом 0.7 м — можно сойти с площадки внутрь
        kit.railing(node, "rails", [(x, roof + 0.12, -L * 0.15), (x, roof + 0.12, -0.35)],
                    height=0.9, post_step=0.6, name=f"nacelle_rail_{nm}a", rails=(1.0,))
        kit.railing(node, "rails", [(x, roof + 0.12, 0.35), (x, roof + 0.12, L * 0.17)],
                    height=0.9, post_step=0.6, name=f"nacelle_rail_{nm}b", rails=(1.0,))
        # пруток-порог в проёме (чтобы читалось, что там вход)
        box(node.part(f"nacelle_gap_{nm}", "galv_fine"),
            (x, roof + 0.02, 0.0), (0.06, 0.05, 0.70))

    # люк на крыше (внутрь гондолы для лазания)
    kit.hatch(node, "hazard", (W * 0.10, roof + 0.05, -L * 0.10), (0.62, 0.62),
              name="nacelle_hatch", normal=(0, 1, 0))

    # решётка охлаждения генератора (сбоку/снизу)
    box(node.part("nacelle_grille_back", "steel_dark"),
        (W * 0.485, -H * 0.12, -L * 0.34 + 0.40), (0.03, 0.60, 1.00))
    gp = node.part("nacelle_grille", "steel_dark")
    for i in range(7):
        zz = -L * 0.34 + i * 0.13
        box(gp, (W * 0.5 + 0.01, -H * 0.12, zz), (0.04, 0.5, 0.07),
            skip="x")
    box(node.part("nacelle_grille_frame", "galv_fine"),
        (W * 0.5 + 0.015, -H * 0.12, -L * 0.34 + 3 * 0.13), (0.03, 0.62, 1.02))

    # вентиляционные «жабры» сверху у хвоста
    jp = node.part("nacelle_vents", "steel_dark")
    for i in range(3):
        box(jp, (0, roof - 0.05, z0 + 0.5 + i * 0.22), (W * 0.34, 0.05, 0.12))

    # кран-балка на крыше (поворотная)
    if v.has_crane:
        cp = node.part("crane_mast", "galv")
        cylinder(cp, (0, roof + 0.05, -L * 0.24), (0, 1, 0), 0.11, 0.09, 1.85, 8)
        boom = node.add("crane_boom", m_translate(0, roof + 1.75, -L * 0.24))
        boom.meta = {"role": "crane", "sweep": 70.0}
        bp = boom.part("crane_boom_geo", "galv")
        beam_between(bp, (0, 0.15, 0), (1.55, 0.35, 0.0), 0.13, 0.16)
        beam_between(bp, (0, 0.15, 0), (1.15, 0.0, 0.0), 0.06, 0.06)
        tube(bp, [(1.55, 0.32, 0), (1.55, -1.5, 0)], 0.012, sides=3, caps=False)
        # лебёдка и крюк
        box(bp, (1.5, 0.2, 0), (0.22, 0.20, 0.20))
        tube(bp, [(1.5, -1.5, 0), (1.5, -1.56, 0)], 0.045, sides=5)
        # поворотная платформа
        plat = boom.part("crane_plate", "galv")
        cylinder(plat, (0, -0.16, 0), (0, 1, 0), 0.26, 0.26, 0.14, 8)
        # противовес
        box(boom.part("crane_cw", "steel_dark"), (-0.45, 0.05, 0), (0.4, 0.24, 0.3))

    # метеостойка на хвосте
    if v.has_anemo:
        kit.anemometer(node, (0.0, roof + 0.02, z0 + 0.35), height=0.5)
    if v.has_vane:
        kit.wind_vane(node, (W * 0.26, roof + 0.02, z0 + 0.62), height=0.65)

    # молниеприёмник на носу гондолы
    lp = node.part("lightning_rod", "steel_dark")
    tube(lp, [(0, H * 0.42, z1 - 0.1), (0, H * 0.42 + 0.55, z1 + 0.35)], 0.02, sides=4)
    # авиационные огни
    kit.aviation_light(node, (0, roof + 0.14, z0 + 0.2), name="avlight_tail")
    kit.aviation_light(node, (0, H * 0.42 + 0.58, z1 + 0.38), name="avlight_nose")

    # сервисный фонарь на гондоле
    kit.floodlight(node, (W * 0.40, H * 0.16, L * 0.24), (1, -0.35, 0),
                   name="nacelle_lamp")
    box(node.part("nacelle_lamp_bracket", "galv_fine"),
        (W * 0.40, H * 0.20, L * 0.24), (0.34, 0.06, 0.10))

    # антенна
    if v.has_antenna:
        ap = node.part("antenna", "galv_fine")
        tube(ap, [(W * 0.3, roof, z0 + 0.9), (W * 0.3, roof + 0.9, z0 + 0.9)], 0.018, sides=4)
        box(ap, (W * 0.3, roof + 0.55, z0 + 0.9), (0.05, 0.5, 0.03))
    return p


# ---------------------------------------------------------------------------
#  Башня
# ---------------------------------------------------------------------------
def build_tower(node: Node, v: Variant):
    H, r0, r1 = v.tower_h, v.tower_r0, v.tower_r1
    n = max(2, v.sections)
    p = node.part("tower_shell", "tower", smooth=True)

    def prof(t):
        return (r0 + (r1 - r0) * t ** 0.92, H * t)

    rows = 4 * n + 1
    cylinder(p, (0, 0, 0), (0, 1, 0), r0, r1, H, 18,
             cap_bottom=False, cap_top=False,
             profile=[prof(i / rows) for i in range(rows + 1)])
    # фланцы секций + болты
    for s_i in range(1, n):
        yy = H * s_i / n
        rr = r0 + (r1 - r0) * (s_i / n) ** 0.92
        fp = node.part("tower_flange", "galv")
        cylinder(fp, (0, yy - 0.055, 0), (0, 1, 0), rr + 0.055, rr + 0.055, 0.11,
                 18, cap_bottom=True, cap_top=True)
        bolt_ring(node.part("tower_bolts", "steel_dark"), (0, yy + 0.06, 0),
                  (0, 1, 0), rr + 0.03, 14, 0.03, 0.045, 4)
    # единая акцентная полоса парка: тонкий красный пояс у основания
    acc = node.part("tower_accent_band", "paint_red")
    for (yb, hh) in ((3.05, 0.26), (4.55, 0.12)):
        rb = r0 + (r1 - r0) * (yb / H) ** 0.92
        cylinder(acc, (0, yb, 0), (0, 1, 0), rb + 0.006, rb + 0.004, hh, 18,
                 cap_bottom=False, cap_top=False)
    # декоративные горизонтальные швы (тонкие полосы)
    band = node.part("tower_bands", "galv_fine")
    for s_i in range(1, n):
        yy = H * s_i / n
        rr = r0 + (r1 - r0) * (s_i / n) ** 0.92
        cylinder(band, (0, yy + 0.12, 0), (0, 1, 0), rr + 0.015, rr + 0.012, 0.05, 18,
                 cap_bottom=False, cap_top=False)
    # основание башни — утолщение (юбка)
    skirt = node.part("tower_skirt", "tower", smooth=True)
    cylinder(skirt, (0, 0.10, 0), (0, 1, 0), r0 + 0.10, r0 + 0.02, 0.55, 18,
             cap_bottom=False, cap_top=False)

    # верхний фланец башни (стык с гондолой) — зубчатый венец поворота
    fp = node.part("yaw_bearing", "steel_dark")
    cylinder(fp, (0, H - 0.02, 0), (0, 1, 0), r1 + 0.10, r1 + 0.05, 0.16, 20,
             cap_bottom=True, cap_top=True)
    bolt_ring(node.part("yaw_bolts", "steel_dark"), (0, H + 0.14, 0), (0, 1, 0),
              r1 - 0.10, 16, 0.028, 0.05, 4)
    # зубья венца
    zp = node.part("yaw_teeth", "steel_dark")
    for i in range(24):
        a = 2 * math.pi * i / 24
        cylinder(zp, (math.cos(a) * (r1 + 0.13), H - 0.10, math.sin(a) * (r1 + 0.13)),
                 (0, 1, 0), 0.045, 0.04, 0.10, 4, cap_bottom=False, cap_top=True)

    # лестница: ВСЕГДА сбоку от двери (иначе перекрывает вход)
    side = 1 if v.ladder_side >= 0 else -1
    if side == (1 if v.door_side >= 0 else -1):
        side = -side
    facing = (0.0, 0.0, float(side))
    ladder_base = (0.0, 0.55, side * (r0 + 0.30))
    kit.ladder(node, "galv", ladder_base, H - 1.1, facing=facing,
               width=0.46, rung_step=0.30, cage=v.cage,
               cage_from=min(3.0, max(1.8, H * 0.12)), name="tower_ladder")
    # тумбы-отбойники и настил у подножия лестницы
    lp0 = node.part("ladder_apron", "concrete_base")
    box(lp0, (0.0, 0.05, side * (r0 + 0.55)), (1.4, 0.10, 1.3))
    for sx in (-0.75, 0.75):
        tube(node.part("ladder_bollards", "paint_yellow"),
             [(sx, 0.0, side * (r0 + 1.15)), (sx, 0.75, side * (r0 + 1.15))],
             0.055, sides=6)
        box(node.part("ladder_bollard_cap", "paint_black"),
            (sx, 0.78, side * (r0 + 1.15)), (0.13, 0.06, 0.13))
    # крепление лестницы к башне (скобы)
    sp = node.part("ladder_brackets", "galv")
    y = 1.2
    while y < H - 1.2:
        rr = r0 + (r1 - r0) * (y / H) ** 0.92
        beam_between(sp, (0, y, side * (rr - 0.02)), (0, y, side * (rr + 0.30)),
                     0.05, 0.05)
        beam_between(sp, (-0.20, y, side * (rr + 0.30)), (0.20, y, side * (rr + 0.30)),
                     0.05, 0.05)
        y += 1.55

    # площадки-отдыха вокруг башни (кольцо с проёмом под лестницу)
    rails_mat = "paint_yellow" if v.railing_style == "yellow" else "rails"
    side_deg = 90.0 if side > 0 else 270.0
    gap = (math.radians(side_deg) - 0.30, math.radians(side_deg) + 0.30)
    for i in range(v.platforms):
        fy = H * (0.26 + 0.22 * i)
        rr = r0 + (r1 - r0) * (fy / H) ** 0.92
        kit.annular_deck(node, "grate", fy, rr + 0.04, rr + 1.05,
                         segments=12, name=f"platform_{i}")
        kit.annular_railing(node, rails_mat, fy + 0.02, rr + 1.0, segments=12,
                            height=1.05, gap=gap, name=f"platform_rail_{i}")
        # раскосы
        bp = node.part(f"platform_braces_{i}", "galv")
        for k in range(4):
            a = math.pi * 0.25 + k * math.pi / 2
            p0 = (math.cos(a) * (rr + 0.95), fy - 0.06, math.sin(a) * (rr + 0.95))
            p1 = (math.cos(a) * (rr + 0.10), fy - 1.15, math.sin(a) * (rr + 0.10))
            beam_between(bp, p0, p1, 0.06, 0.06)
        # прожектор на площадке
        if v.has_floodlights:
            a = math.pi * 0.5 * -side
            kit.floodlight(node, (math.cos(a) * (rr + 1.02), fy + 1.35,
                                  math.sin(a) * (rr + 1.02)),
                           (0, -1, 0), name=f"flood_{i}")

    # наружный кабель-лоток: на «глухой» стороне, без конфликта с лестницей
    tray_pts = []
    ty = 0.9
    while ty <= H - 0.6:
        rr = r0 + (r1 - r0) * (ty / H) ** 0.92
        tray_pts.append((side * (rr + 0.10), ty, 0.0))
        ty += 2.0
    if len(tray_pts) >= 2:
        kit.cable_tray(node, "galv_fine", tray_pts, 0.24, name="cable_tray")

    # крупный красный номер на обечайке — с лицевой стороны, над входом
    num_ang = math.radians(90.0 if (1 if v.door_side >= 0 else -1) > 0 else 270.0)
    # Пропорционально высоте башни: на 30-метровой это было 10.25..12.95,
    # на 85-метровой иначе уезжает под лопасти
    y_num0 = H * 0.34
    y_num1 = H * 0.43
    def _rad(y):
        return r0 + (r1 - r0) * (y / H) ** 0.92

    span = (y_num1 - y_num0) / _rad((y_num0 + y_num1) / 2)   # квадратная панель: цифра не растянута
    from geom import curved_panel

    # Обечайка — 18-гранная призма, а панель номера — ДУГА. Раньше отступ был
    # ровно 0.030 м при радиусе ~2.9 м, а «стрелка» одной грани при 18 гранях
    # равна r*(1-cos(π/18)) ≈ 0.044 м — то есть половина панели оказывалась
    # ВНУТРИ корпуса, отсюда рябь и «цифра почти в модельке».
    # Теперь отступ считается от описанного многоугольника: панель нигде
    # не пересекает грани, а стоит на 1.2 см снаружи вершин.
    faces = 18
    def _out(y):
        return _rad(y) * (1.0 - math.cos(math.pi / faces)) + 0.012

    lp = node.part("tower_number", "number")
    # a0 -> a1 по убыванию угла: так картинка не зеркалится при взгляде снаружи
    curved_panel(lp, y_num0, y_num1, _rad(y_num0) + _out(y_num0),
                 num_ang + span / 2, num_ang - span / 2, segments=10,
                 uv_v=(1.0, 0.0), radius1=_rad(y_num1) + _out(y_num1))

    # знак электрической опасности — сбоку от двери, не на створке
    sp2 = node.part("tower_signs", "sign_elec")
    ds = 1 if v.door_side >= 0 else -1
    # табличка висит на грани призмы (18 граней) — отступ от описанной
    # окружности, иначе край таблички утопает в корпусе
    rrd = r0 * math.cos(math.pi / 18) + 0.012
    quad(sp2, (0.78, 2.30, ds * (rrd + 0.012)), (1.10, 2.30, ds * (rrd + 0.012)),
         (1.10, 1.98, ds * (rrd + 0.012)), (0.78, 1.98, ds * (rrd + 0.012)),
         uv_scale=0.32)
    return p


# ---------------------------------------------------------------------------
#  Фундамент и площадка у подножия
# ---------------------------------------------------------------------------
def build_base(node: Node, v: Variant):
    r0 = v.tower_r0
    kind = v.foundation
    # подложка: газон + сборная бетонная площадка (нужно, чтобы не было дыр
    # под моделью в игре и чтобы лужи/грязь читались)
    # газон и площадка лежат НИЖЕ уровня земли: рельеф их перекрывает,
    # поэтому нет наложения двух поверхностей и «дрожащих» пикселей
    gp0 = node.part("ground_grass", "grass")
    disc(gp0, (0, -0.34, 0), (0, 1, 0), 11.5, 22, uv_scale=0.4)
    ap = node.part("ground_apron", "apron")
    # отмостка — плоский «пятак» вокруг плиты, на 14 см НИЖЕ уровня земли:
    # рельеф её перекрывает, поэтому нет со-плоской пары и мерцания
    disc(ap, (0, -0.14, 0), (0, 1, 0), r0 + 4.3, 20, uv_scale=0.5)
    p = node.part("foundation", "concrete_base")
    if kind == "octagon":
        # Фундамент ЦЕЛИКОМ под землёй: верх плиты ровно на y = 0, иначе
        # он торчит из травы и «взаимодействует» с рельефом (z-fighting).
        cylinder(p, (0, -1.45, 0), (0, 1, 0), r0 + 1.55, r0 + 1.25, 1.45, 8,
                 cap_bottom=False, cap_top=False)
        cylinder(p, (0, -0.30, 0), (0, 1, 0), r0 + 1.20, r0 + 0.95, 0.30, 8,
                 cap_bottom=False, cap_top=True)
    elif kind == "pile":
        cylinder(p, (0, -2.6, 0), (0, 1, 0), r0 + 0.35, r0 + 0.35, 2.7, 12,
                 cap_bottom=False, cap_top=False)
        plate = node.part("pile_plate", "galv")
        cylinder(plate, (0, 0.15, 0), (0, 1, 0), r0 + 0.7, r0 + 0.7, 0.14, 12,
                 cap_bottom=True, cap_top=True)
        # грунтовый воротник
        cylinder(p, (0, -0.25, 0), (0, 1, 0), r0 + 1.35, r0 + 0.62, 0.55, 14,
                 cap_bottom=False, cap_top=False)
    elif kind == "rock":
        cylinder(p, (0, -0.9, 0), (0, 1, 0), r0 + 1.9, r0 + 1.35, 1.05, 9,
                 cap_bottom=False, cap_top=False)
        for i in range(7):
            a = 2 * math.pi * i / 7 + 0.3
            rr = r0 + 1.5 + 0.25 * ((i * 7) % 3)
            sphere(p, (math.cos(a) * rr, -0.1, math.sin(a) * rr), 0.55 + 0.15 * (i % 3),
                   rings=4, segments=6, scale=(1.0, 0.55, 0.9))
    else:  # pad
        # ступенчатая плита; край «ступеньки» НИЖЕ земли (-0.02),
        # иначе его кромка совпадает с рельефом и мигает
        cylinder(p, (0, -1.15, 0), (0, 1, 0), r0 + 1.75, r0 + 1.75, 1.13, 14,
                 cap_bottom=False, cap_top=False)
        cylinder(p, (0, -0.02, 0), (0, 1, 0), r0 + 0.78, r0 + 0.62, 0.36, 14,
                 cap_bottom=False, cap_top=True)

    # отсыпку и кольцевой настил убрали: они лежали в одной плоскости
    # с плитой и рельефом — это и давало мерцание текстур у подножия

    # дверь
    side = 1 if v.door_side >= 0 else -1
    rr = r0 + 0.03
    door_c = (0.0, 1.30, side * rr)
    kit.door(node, "paint_acc", "galv", door_c, (0.82, 1.55),
             normal=(0, 0, side), name="tower_door", sign_mat="sign_info")

    # козырёк над дверью
    cp = node.part("door_canopy", "galv")
    box(cp, (0.0, 2.42, side * (rr + 0.28)), (1.15, 0.06, 0.62))
    for sx in (-0.5, 0.5):
        beam_between(cp, (sx, 2.39, side * (rr + 0.55)),
                     (sx, 1.95, side * (rr + 0.02)), 0.04, 0.04)
    # фонарь над дверью
    lamp = node.part("door_lamp", "plastic")
    box(lamp, (0.0, 2.30, side * (rr + 0.10)), (0.16, 0.10, 0.10))

    # ступень перед дверью
    st = node.part("door_step", "galv")
    box(st, (0.0, 0.50, side * (r0 + 0.42)), (0.95, 0.10, 0.55))
    for sx in (-0.42, 0.42):
        box(st, (sx, 0.26, side * (r0 + 0.42)), (0.06, 0.42, 0.5))
    # ящик/шкаф снаружи
    if v.has_toolbox:
        tp = node.part("toolbox", "paint_yellow")
        box(tp, (-1.35, 0.72, side * (r0 + 0.55)), (0.75, 1.0, 0.45))
        box(tp, (-1.35, 1.25, side * (r0 + 0.55)), (0.80, 0.06, 0.50))
        box(node.part("toolbox_door", "paint_yellow"),
            (-1.35, 0.72, side * (r0 + 0.79)), (0.62, 0.86, 0.03))
        cylinder(node.part("toolbox_handle", "steel_dark"),
                 (-1.55, 0.72, side * (r0 + 0.80)), (0, 0, 1), 0.02, 0.02, 0.05, 5)

    # знаки у подножия
    ds = 1 if v.door_side >= 0 else -1
    signs = node.part("signs", "sign_warn")
    sx0 = 1.9
    post = node.part("sign_posts", "galv_fine")
    for i, (sm, txt) in enumerate(((None, "warn"),)):
        x = sx0 + i * 0.9
        zz = side * 2.15
        tube(post, [(x, 0.0, zz), (x, 1.62, zz)], 0.035, sides=5)
        back = node.part("signs_back", "galv_fine")
        box(back, (x, 1.32, zz), (0.52, 0.52, 0.03))
        quad(signs, (x - 0.24, 1.56, zz + side * 0.017), (x + 0.24, 1.56, zz + side * 0.017),
             (x + 0.24, 1.08, zz + side * 0.017), (x - 0.24, 1.08, zz + side * 0.017),
             uv_scale=1.0)
    # табличка с электрической опасностью
    sp = node.part("sign_elec_plate", "sign_elec")
    x = sx0 + 0.95
    zz = side * 2.15
    tube(post, [(x, 0.0, zz), (x, 1.58, zz)], 0.035, sides=5)
    box(node.part("sign_elec_back", "galv_fine"), (x, 1.28, zz), (0.48, 0.52, 0.03))
    quad(sp, (x - 0.22, 1.52, zz + side * 0.017), (x + 0.22, 1.52, zz + side * 0.017),
         (x + 0.22, 1.04, zz + side * 0.017), (x - 0.22, 1.04, zz + side * 0.017),
         uv_scale=1.0)

    # наземный люк кабельного ввода (вплотную к фундаменту)
    if v.has_ground_hatch:
        gp2 = node.part("ground_hatch", "steel_dark")
        box(gp2, (r0 + 1.35, 0.035, ds * 0.55), (0.6, 0.06, 0.6))


def build_decor(node: Node, v: Variant):
    """Минимум вокруг машины: только то, что относится к эксплуатации.

    Забор, ворота, бочки и прочий антураж убраны: внимание должно быть
    на самой ВЭУ. Осталось: отбойники у входа, тент на профилактике,
    сорняки/лужа у уставших машин.
    """
    ds = 1 if v.door_side >= 0 else -1

    # зона шасси в метаданных: где ставить игрока, чтобы не проваливаться
    node.meta["chassis"] = {
        "center": [0.0, 0.0, ds * (v.tower_r0 + 2.1)],
        "radius": 3.2,
        "ground_y": 0.0,
        "square": [-3.4, -3.4, 3.4, 3.4],
    }

    # отбойники у входа (две тумбы со стороны двери)
    bp = node.part("bollards", "hazard")
    for sx in (-1.35, 1.35):
        cylinder(bp, (sx, 0.0, ds * (v.tower_r0 + 1.9)), (0, 1, 0),
                 0.10, 0.07, 0.9, 6)
        box(node.part("bollard_caps", "paint_black"),
            (sx, 0.93, ds * (v.tower_r0 + 1.9)), (0.18, 0.05, 0.18))

    # пучки травы у фундамента (только у потёртых машин)
    if "weeds" in v.ground_decor:
        wp = node.part("weeds", "grass")
        r = 3.6
        for i in range(10):
            a = 2 * math.pi * i / 10 * 1.37
            rr = r + 0.3 * (i % 4)
            x, z = math.cos(a) * rr, math.sin(a) * rr
            h = 0.30 + 0.08 * (i % 3)
            for k in range(3):
                ang = 2 * math.pi * k / 3 + a
                dx, dz = math.cos(ang) * 0.10, math.sin(ang) * 0.10
                quad(wp, (x - dx, 0.0, z - dz), (x + dx, 0.0, z + dz),
                     (x + dx * 0.5, h, z + dz * 0.5), (x - dx * 0.5, h, z - dz * 0.5),
                     uv_scale=1.0)

    # лужа у бетона
    if "puddle" in v.ground_decor:
        pp = node.part("puddle", "glass")
        disc(pp, (2.1, 0.018, -1.7), (0, 1, 0), 0.8, 9)
        disc(pp, (2.7, 0.018, -1.2), (0, 1, 0), 0.42, 8)


# ---------------------------------------------------------------------------
#  Полная ВЭУ
# ---------------------------------------------------------------------------
def build_turbine(v: Variant) -> Node:
    root = Node(f"WTG_{v.idx:02d}")
    root.meta = {"variant": v.name, "idx": v.idx,
                 "tower_h": v.tower_h, "rotor_r": v.rotor_r,
                 "paint": v.paint, "wear": v.wear, "notes": v.notes}

    base = root.add("base")
    build_base(base, v)
    build_decor(base, v)

    tower = root.add("tower")
    build_tower(tower, v)

    # гондола на вершине, поворотный узел (yaw)
    yaw_y = v.tower_h + 0.16 + v.nacelle_h * 0.5 - 0.32
    yaw = root.add("yaw", m_compose((0, yaw_y, 0), (0, v.yaw_deg, 0)))
    yaw.meta = {"role": "yaw"}
    build_nacelle(yaw, v)

    # ротор: ось +Z, чуть под наклоном (cone)
    H = v.tower_h
    axis = (0.0, math.sin(math.radians(v.cone_deg * 0.6)),
            math.cos(math.radians(v.cone_deg * 0.6)))
    rotor = yaw.add("rotor", m_translate(0, v.nacelle_h * 0.06, v.nacelle_len * 0.5 + 0.55))
    rotor.meta = {"role": "rotor", "rpm": 15.0, "axis": "z"}
    build_hub(rotor, v)

    for i in range(v.blades):
        ang = 2 * math.pi * i / v.blades + math.radians(v.rotor_phase)
        blade_pivot = rotor.add(f"blade_{i}")
        # поворот вокруг Z (ось ротора) + pitch вокруг оси лопасти (Y)
        blade_pivot.transform = m_compose((0, 0, 0), (0, 0, math.degrees(ang)))
        blade_pivot.meta = {"role": "pitch", "pitch": v.pitch_deg}
        # комель лопасти крепится к ступице на радиусе
        holder = blade_pivot.add(f"blade_{i}_holder",
                                 m_compose((0, 0.86, 0), (v.pitch_deg, 0, 0)))
        build_blade(holder, v, name=f"blade_{i}")
        # гладкий кожух-переход от ступицы к комлю лопасти
        # кожух комля: профиль повторяет сферу ступицы, но чуть больше её,
        # поэтому поверхности не пересекаются (раньше давали z-fighting)
        cuff = blade_pivot.part(f"blade_{i}_cuff", "nacelle_panel", smooth=True)
        prof = []
        for k in range(6):
            y = 0.16 + 0.72 * k / 5
            hubr = 0.95 * math.sqrt(max(0.05, 1.0 - (y / 0.94) ** 2))
            prof.append((max(0.60, hubr + 0.025), y))
        prof.insert(0, (prof[0][0] + 0.05, 0.10))
        revolve(cuff, prof, (0, 0, 0), axis=(0, 1, 0), segments=14, cap_ends=False)
        # тонкий буртик по низу кожуха — только чтобы читался стык
        torus(blade_pivot.part(f"blade_{i}_cuff_ring", "galv_fine"),
              (0, 0.12, 0), prof[0][0] - 0.01, 0.018, axis=(0, 1, 0), segments=14, sides=3)
    return root


# ---------------------------------------------------------------------------
#  LOD и объединение статики
# ---------------------------------------------------------------------------
import re as _re

_FINE = ("bolts", "rivet", "weeds", "puddle", "gravel", "serration", "_bracket",
         "cable", "sign", "antenna", "tipfin", "lamp", "handle", "cuff")
_MED = ("cage", "tray", "grate", "rail", "platform", "brace", "ladder", "bands",
        "flange", "teeth", "deck", "bollard")


def apply_lod(root: Node, level: int):
    """Грубое, но предсказуемое упрощение: убираем мелкие детали по имени."""
    if level >= 2:
        return root
    drop = _FINE if level == 1 else _FINE + _MED
    for n in root.walk():
        keep = []
        for p in n.parts:
            lname = p.name.lower()
            if any(k in lname for k in drop):
                continue
            keep.append(p)
        n.parts = keep
    return root


def _is_dynamic(node: Node) -> bool:
    cur = node
    while cur is not None:
        role = cur.meta.get("role")
        if role in ("rotor", "yaw", "pitch", "door", "hinge", "spin", "crane"):
            return True
        cur = cur.parent
    return False


def merge_static(root: Node, name="Static") -> Node:
    """Собрать неподвижные части в один узел, сохранив анимируемые поддеревья.

    Анимация (ротор, лопасти, дверцы, кран, анемометр) остаётся отдельными
    узлами. Это режет число объектов в Unity примерно с 60 до 8 на ВЭУ.
    """
    from geom import m_identity, m_mul
    dynamic = []      # (node, мировая матрица относительно root)
    static_geo = []   # (part, мировая матрица)
    for p in root.parts:
        static_geo.append((p, m_identity()))
    root.parts = []
    stack = [(c, c.transform) for c in root.children]
    while stack:
        n, M = stack.pop()
        if _is_dynamic(n):
            dynamic.append((n, M))
            continue
        for p in n.parts:
            static_geo.append((p, M))
        for c in n.children:
            stack.append((c, m_mul(M, c.transform)))

    st = Node(name)
    st.meta = {"role": "static"}
    for src, M in static_geo:
        np_ = Part(src.name, src.material, src.smooth)
        np_.verts = [m_apply(M, v) for v in src.verts]
        np_.faces = list(src.faces)
        np_.uv_faces = list(src.uv_faces)
        st.parts.append(np_)

    root.children = [st] + [n for n, _ in dynamic]
    st.parent = root
    for n, M in dynamic:
        n.parent = root
        n.transform = M
    return root
