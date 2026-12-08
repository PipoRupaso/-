"""
details.py — навесные детали «буханки»: бамперы, фары, указатели, зеркала,
решётка, номерные знаки, фонари. Каждая — отдельный узел (Unity-роль в
meta["role"]), чтобы их можно было красить/включать по отдельности.

Всё строится через gx (нормали наружу). Передняя панель плоская и лежит на
z = Z_FRONT, задняя — на z = Z_REAR; дальше нос и корма скругляются в плане
(dims.plan_w), поэтому бамперы загнуты концами вдоль скруглений, а огни стоят
на плоской части панели.
"""
from __future__ import annotations

import math

from geom import Node, Part, m_rot_y, vadd, vmul

import gx
from dims import *  # noqa: F401,F403


def _node(name: str, role: str) -> Node:
    n = Node(name)
    n.meta["role"] = role
    return n


# --------------------------------------------------------------------------
#  Бамперы: прямая середина и концы, загнутые вдоль скруглений кузова
# --------------------------------------------------------------------------
def _bumper_bar(bar: Part, zc: float, sgn: int, half: float, ang: float, ln: float,
                y0: float = 0.640):
    """Средняя часть шириной 2·half и два конца длиной ln, отведённые назад на ang."""
    gx.bbox(bar, (0.0, y0, zc), (2 * half, 0.175, 0.132), 0.050)
    a = math.radians(ang)
    for s in (1, -1):
        phi = s * sgn * a                       # поворот вокруг Y: конец уходит назад
        cx = s * (half + 0.5 * ln * math.cos(a))
        cz = zc - sgn * 0.5 * ln * math.sin(a)
        gx.bbox(bar, (cx, y0, cz), (ln, 0.175, 0.132), 0.050, rot=m_rot_y(phi))
        ex = s * (half + ln * math.cos(a))
        ez = zc - sgn * ln * math.sin(a)
        gx.bbox(bar, (ex, y0, ez), (0.10, 0.20, 0.165), 0.045, rot=m_rot_y(phi))


def build_bumpers() -> list[Node]:
    out = []
    # передний
    n = _node("bumper_front", "bumper")
    bar = n.part("bar", "bumper")
    zc = Z_FRONT + 0.066
    _bumper_bar(bar, zc, 1, 0.56, 38.0, 0.36)
    for s in (1, -1):                           # буксирные проушины
        hook = n.part("tow_hook", "steel")
        gx.cyl(hook, (s * 0.46, 0.600, zc + 0.05), (s * 0.46, 0.600, zc + 0.15),
               0.026, 0.026, 6)
    out.append(n)
    # задний (на нём подножка)
    n = _node("bumper_rear", "bumper")
    bar = n.part("bar", "bumper")
    zc = Z_REAR - 0.066
    _bumper_bar(bar, zc, -1, 0.60, 30.0, 0.28)
    step = n.part("step", "steel")
    gx.box(step, (0.0, 0.738, zc - 0.012), (0.96, 0.030, 0.17), skip="y")
    out.append(n)
    return out


# --------------------------------------------------------------------------
#  Круглые световые приборы
# --------------------------------------------------------------------------
def _round_light(n: Node, c, axis, r_lens: float, r_ring: float, lens_mat: str,
                 polar_r: float, depth: float = 0.028, nseg: int = 14):
    ring = n.part("bezel", "chrome")
    lens = n.part("lens", lens_mat)
    gx.lathe(ring, c, axis, [(-0.02, r_ring), (depth * 0.55, r_ring),
                             (depth, r_ring - 0.012), (depth, r_lens)], nseg, uv="cyl")
    gx.disc_face(lens, vadd(c, vmul(axis, depth * 0.80)), axis, r_lens, nseg,
                 uv="polar", polar_r=polar_r)


HEAD_X, HEAD_Y = 0.57, 1.04              # было 0,50: фары разведены на 14 см (центры в 1,14 м друг от друга)
HEAD_R_LENS, HEAD_R_RING = 0.118, 0.146       # крупнее прежних 0,088 / 0,110


def build_lights() -> list[Node]:
    out = []
    zf = Z_FRONT
    for s, tag in ((1, "L"), (-1, "R")):
        # фары: большая линза в хромированном ободе и тёмном «кармане» панели
        n = _node(f"headlight_{tag}", "headlight")
        c = (s * HEAD_X, HEAD_Y, zf)
        pocket = n.part("pocket", "trim")
        gx.lathe(pocket, c, (0, 0, 1), [(-0.030, 0.168), (0.010, 0.168), (0.010, HEAD_R_RING - 0.004)],
                 20, uv="cyl")
        _round_light(n, c, (0, 0, 1), HEAD_R_LENS, HEAD_R_RING, "headlight", 0.14,
                     depth=0.020, nseg=20)
        out.append(n)
        # указатель поворота у кромки носа, под фарой
        t = _node(f"turn_signal_{tag}", "signal")
        _round_light(t, (s * 0.665, 0.840, zf - 0.004), (0, 0, 1), 0.040, 0.058, "signal",
                     0.05, depth=0.024, nseg=12)
        out.append(t)
        # боковой повторитель — на стойке между дверью кабины и первым окном, на «плече»
        zm = 0.78
        px, py, nx, ny = shoulder_at(zm, 0.30)
        m = _node(f"side_marker_{tag}", "signal")
        _round_light(m, (s * px, py, zm), (s * nx, ny, 0.0), 0.032, 0.046,
                     "signal", 0.05, depth=0.020, nseg=10)
        out.append(m)
        # задний фонарь (вертикальный) на угловой стойке
        tl = _node(f"taillight_{tag}", "taillight")
        c = (s * 0.84, 1.02, Z_REAR + 0.030)
        h = tl.part("housing", "trim")
        gx.bbox(h, c, (0.130, 0.400, 0.070), 0.016)
        lens = tl.part("lens", "taillight")
        zl = Z_REAR - 0.0065
        pts = [(c[0] - 0.052, c[1] - 0.170, zl), (c[0] + 0.052, c[1] - 0.170, zl),
               (c[0] + 0.052, c[1] + 0.170, zl), (c[0] - 0.052, c[1] + 0.170, zl)]
        gx.add_face(lens, pts, [(0, 0), (1, 0), (1, 1), (0, 1)], outward=(0, 0, -1))
        xs = c[0] + s * 0.0655                     # боковая грань корпуса
        side = [(xs, c[1] - 0.170, c[2] - 0.028), (xs, c[1] - 0.170, c[2] + 0.028),
                (xs, c[1] + 0.170, c[2] + 0.028), (xs, c[1] + 0.170, c[2] - 0.028)]
        gx.add_face(lens, side, [(0, 0), (1, 0), (1, 1), (0, 1)], outward=(s, 0, 0))
        out.append(tl)
    return out


# --------------------------------------------------------------------------
#  Решётка радиатора — трапеция со скосами (как на чертеже) и табличка над ней
# --------------------------------------------------------------------------
GRILLE_Y0, GRILLE_Y1 = 0.748, 0.945      # на чертеже решётка стоит на бампере, верх — ниже центров фар
GRILLE = [(-0.360, GRILLE_Y0), (0.360, GRILLE_Y0), (0.326, 0.870), (0.262, GRILLE_Y1),
          (-0.262, GRILLE_Y1), (-0.326, 0.870)]       # ниже шире, верхние углы срезаны


def _inset(poly, d):
    cx = sum(p[0] for p in poly) / len(poly)
    cy = sum(p[1] for p in poly) / len(poly)
    out = []
    for x, y in poly:
        dx, dy = cx - x, cy - y
        L = math.hypot(dx, dy) or 1.0
        out.append((x + dx / L * d, y + dy / L * d))
    return out


def build_grille() -> Node:
    n = _node("grille", "grille")
    zf = Z_FRONT
    outer = [(x, y, zf) for x, y in GRILLE]
    inner_xy = _inset(GRILLE, 0.030)
    inner = [(x, y, zf) for x, y in inner_xy]
    fr = n.part("frame", "trim")
    gx.ring_frame(fr, outer, inner, (0, 0, 1), 0.026, 0.30, reveal=0.014,
                  uvfn=lambda p: (p[0], p[1]))
    # сетка — чуть утоплена относительно рамки
    g = n.part("slats", "grille")
    mesh = [(x, y, zf + 0.010) for x, y in inner_xy]
    gx.add_face(g, mesh, [(x, y) for x, y, _ in mesh], outward=(0, 0, 1))
    # табличка над решёткой (на панели штампованное углубление) и значок
    pl = n.part("nameplate", "trim")
    gx.plane_slab(pl, gx.rounded_rect(-0.215, 1.030, 0.215, 1.125, 0.030, 2), zf, 1, 0.010, 0.008,
                  lambda x, y, z: (x * 2.0, y * 2.0))
    b = n.part("badge", "chrome")
    gx.plane_slab(b, gx.rounded_rect(-0.10, 1.063, 0.10, 1.092, 0.012, 2), zf + 0.010, 1, 0.008, 0.005,
                  lambda x, y, z: (x * 2.0, y * 2.0))
    return n


# --------------------------------------------------------------------------
#  Фаркоп — шаровое прицепное устройство под задним бампером
# --------------------------------------------------------------------------
HITCH_Y = 0.470                     # ось поперечины — низ лонжеронов
HITCH_Z = Z_REAR - 0.205            # шар стоит за бампером (его задняя грань на Z_REAR − 0,132)
SOCKET_X = 0.17                     # розетка прицепа — слева от шара, выхлоп уходит вправо


def build_towbar() -> Node:
    n = _node("towbar", "towbar")
    zc = -1.990                                     # поперечина сразу за концами лонжеронов (z = −1,95)
    mount = n.part("mount", "steel")
    gx.box(mount, (0.0, HITCH_Y, zc), (0.94, 0.070, 0.070))               # поперечина
    for s in (1, -1):                                                      # накладки на лонжероны
        gx.box(mount, (s * 0.517, HITCH_Y, zc + 0.06), (0.014, 0.150, 0.200))
    tongue = n.part("tongue", "steel")
    gx.box(tongue, (0.0, HITCH_Y, 0.5 * (zc + HITCH_Z) - 0.02), (0.075, 0.050, abs(HITCH_Z - zc) + 0.04))
    gx.box(tongue, (0.0, HITCH_Y + 0.0335, HITCH_Z), (0.130, 0.017, 0.120))   # площадка под шар
    yb = HITCH_Y + 0.0420                                                  # верх площадки
    ball = n.part("ball", "chrome")
    gx.cyl(ball, (0.0, yb, HITCH_Z), (0.0, yb + 0.034, HITCH_Z), 0.017, 0.013, 8)   # шейка
    yc, r = yb + 0.034 + 0.020, 0.026                                      # шар Ø 52 мм
    prof = [(r * math.sin(math.radians(a)), r * math.cos(math.radians(a))) for a in range(-90, 91, 30)]
    gx.lathe(ball, (0.0, yc, HITCH_Z), (0, 1, 0), prof, 12, uv="cyl", uv_scale=2.0)
    # розетка прицепа: колодка на поперечине и откидная крышка
    sock = n.part("socket", "trim")
    zs = zc - 0.035
    gx.box(sock, (SOCKET_X, HITCH_Y, zs + 0.005), (0.075, 0.075, 0.030))
    gx.cyl(sock, (SOCKET_X, HITCH_Y + 0.010, zs - 0.010), (SOCKET_X, HITCH_Y + 0.010, zs - 0.058),
           0.034, 0.034, 10)
    lid = n.part("lid", "rubber")
    gx.cyl(lid, (SOCKET_X, HITCH_Y + 0.010, zs - 0.058), (SOCKET_X, HITCH_Y + 0.010, zs - 0.074),
           0.030, 0.026, 10)
    return n


# --------------------------------------------------------------------------
#  Номерные знаки
# --------------------------------------------------------------------------
def _plate(name: str, c, facing: int, w=0.34, h=0.17) -> Node:
    n = _node(name, "plate")
    back = n.part("backing", "trim")
    gx.bbox(back, c, (w + 0.02, h + 0.02, 0.012), 0.004)
    face = n.part("plate", "plate")
    zf = c[2] + facing * 0.0066
    x0, x1 = c[0] - w / 2, c[0] + w / 2
    y0, y1 = c[1] - h / 2, c[1] + h / 2
    if facing > 0:              # смотрим с носа: вправо — +X
        uvs = [(0, 0), (1, 0), (1, 1), (0, 1)]
    else:                       # смотрим с кормы: вправо — −X
        uvs = [(1, 0), (0, 0), (0, 1), (1, 1)]
    pts = [(x0, y0, zf), (x1, y0, zf), (x1, y1, zf), (x0, y1, zf)]
    gx.add_face(face, pts, uvs, outward=(0, 0, facing))
    return n


def build_plates() -> list[Node]:
    return [_plate("plate_front", (0.0, 0.640, Z_FRONT + 0.138), 1, 0.30, 0.13),
            _plate("plate_rear", (0.0, 0.835, Z_REAR - REAR_PLATE_Z), -1)]


REAR_PLATE_Z = 0.018        # номер лежит на створках (их лицо на 1,2 см за кормой)


# --------------------------------------------------------------------------
#  Зеркала: прямоугольные, на двух кронштейнах, близко к кузову
# --------------------------------------------------------------------------
def build_mirrors() -> list[Node]:
    out = []
    for s, tag in ((1, "L"), (-1, "R")):
        n = _node(f"mirror_{tag}", "mirror")
        hx, hy, hz = s * 1.100, 1.540, 1.800
        arm = n.part("arm", "trim")
        # планка на стойке и два кронштейна к корпусу
        yb, zb = 1.50, 1.760
        gx.bbox(arm, (s * (wall_x(yb, zb) + 0.016), yb, zb), (0.036, 0.250, 0.050), 0.012)
        top = (s * (wall_x(1.62, zb) + 0.020), 1.62, zb)
        low = (s * (wall_x(1.38, zb) + 0.020), 1.38, zb)
        gx.cyl(arm, top, (hx - s * 0.060, hy + 0.070, hz + 0.012), 0.015, 0.013, 6)
        gx.cyl(arm, low, (hx - s * 0.060, hy - 0.070, hz + 0.012), 0.015, 0.013, 6)
        shell = n.part("housing", "trim")
        gx.bbox(shell, (hx, hy, hz), (0.170, 0.215, 0.075), 0.034)
        glass = n.part("glass", "mirror")
        zg = hz - 0.0385
        pts = [(hx + s * 0.070, hy - 0.092, zg), (hx - s * 0.070, hy - 0.092, zg),
               (hx - s * 0.070, hy + 0.092, zg), (hx + s * 0.070, hy + 0.092, zg)]
        gx.add_face(glass, pts, [(0, 0), (1, 0), (1, 1), (0, 1)], outward=(0, 0, -1))
        out.append(n)
    return out
