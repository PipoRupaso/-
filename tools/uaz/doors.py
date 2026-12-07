"""
doors.py — двери, стёкла, лобовое с дворниками.

Окна и дверь кабины — НАСТОЯЩИЕ проёмы в оболочке (body.skip_segment), сквозь которые виден салон. Поэтому здесь
больше нет «накладных» стёкол поверх краски (именно они рябили: стекло в 5 мм над краской, вершины которого
дрожали из-за снапа, спорило с ней за глубину):

  * стёкла — отдельные узлы-панели, лежащие на GLASS_DEPTH (18 мм) ГЛУБЖЕ наружной поверхности и перекрывающие
    проём с запасом: снаружи их кромка скрыта краской, с краской они ни в чём не пересекаются;
  * дверь кабины — один узел: наружная панель (накладка на 12 мм над бортом, перекрывает кромки проёма), рама окна
    с откосом, стекло «в шахте» двери (на 18 мм внутрь), внутренняя карта двери (на 35 мм внутрь, с вырезом под окно)
    и ручки. Открывается на петлях целиком (UazVehicleEntry) — виден салон, а сама дверь изнутри обшита;
  * окна «комби» — проём по сетке оболочки, острые углы закрыты заплатками на поверхности (body._corner_leaf).

Борт у кузова — «бочка» (dims.wall_x), поэтому всё ставится не на плоскость, а на поверхность: вершина за вершиной
по функции wall_x(y, z).
"""
from __future__ import annotations

import math

from geom import Node, Part, m_compose, m_rot_x, m_rot_y, vadd, vmul

import body as B
import gx
from body import uv_front, uv_rear, uv_side, uv_top
from dims import *  # noqa: F401,F403

THICK = 0.012
CARD_DEPTH = 0.035          # внутренняя карта двери: на столько глубже наружной поверхности борта


# --------------------------------------------------------------------------
def door_bottom(z: float) -> float:
    """Нижняя кромка передней двери: обходит арку с зазором и на 2,5 см перекрывает нижнюю кромку проёма."""
    base = Y_SILL + 0.07
    return max(base, arch_y(z, ARCH_R + 0.04, base)) - 0.025


def _pt(side, z, y, off=0.0):
    """Точка на поверхности борта (off — смещение наружу по X)."""
    return (side * (wall_x(y, z) + off), y, z)


# --------------------------------------------------------------------------
#  Листы на поверхности борта (стёкла, карта двери)
# --------------------------------------------------------------------------
def glass_surface(part: Part, side: int, z0: float, z1: float, bottom, top, nst: int = 6, ny: int = 4,
                  depth: float = GLASS_DEPTH, extra_z=(), uvfn=None, flip: bool = False):
    """Лист на поверхности борта между кривыми bottom(z) и top(z), смещённый на depth ВНУТРЬ (depth < 0 — наружу).

    Нормаль — наружу (flip=True — внутрь, для внутренних панелей). Сетка по z (nst шагов и extra_z) и по y (ny рядов)
    держит лист на «бочке»; кромка листа целиком лежит за краской, поэтому с ней нигде не совпадает."""
    zs = sorted(set([z0 + (z1 - z0) * k / nst for k in range(nst + 1)] + [z for z in extra_z if z0 <= z <= z1]))
    ylo = min(bottom(z) for z in zs)
    yhi = max(top(z) for z in zs)
    if uvfn is None:
        uvfn = lambda x, y, z: ((z - z0) / (z1 - z0), (y - ylo) / (yhi - ylo))     # noqa: E731

    def P(j, k):
        z = zs[j]
        b, t = bottom(z), top(z)
        y = b + (t - b) * k / ny
        return (side * (wall_x(y, z) - depth), y, z)

    hint = (-side if flip else side, 0.0, 0.0)
    for j in range(len(zs) - 1):
        for k in range(ny):
            pts = [P(j, k), P(j + 1, k), P(j + 1, k + 1), P(j, k + 1)]
            gx.add_face(part, pts, [uvfn(*p) for p in pts], outward=hint)


# --------------------------------------------------------------------------
#  Рама окна двери: «бублик» между внешним контуром и контуром окна, лежащий на борту
# --------------------------------------------------------------------------
def _ray_hit(c, p, poly):
    """Пересечение луча из c через p с выпуклым многоугольником poly (CCW) -> (точка, номер ребра)."""
    dx, dy = p[0] - c[0], p[1] - c[1]
    best = None
    n = len(poly)
    for i in range(n):
        a, b = poly[i], poly[(i + 1) % n]
        ex, ey = b[0] - a[0], b[1] - a[1]
        den = dx * ey - dy * ex
        if abs(den) < 1e-12:
            continue
        t = ((a[0] - c[0]) * ey - (a[1] - c[1]) * ex) / den
        u = ((a[0] - c[0]) * dy - (a[1] - c[1]) * dx) / den
        if t > 1e-9 and -1e-9 <= u <= 1 + 1e-9 and (best is None or t < best[0]):
            best = (t, (c[0] + dx * t, c[1] + dy * t), i)
    assert best is not None, "луч не пересёк внешний контур рамы"
    return best[1], best[2]


def frame_chain(inner, outer_poly):
    """Опорные точки рамы: список (внешняя точка, опорная внутренняя точка).

    Каждой точке контура окна соответствует точка внешнего контура на луче из центра окна; если соседние точки
    попали на разные стороны внешнего контура, между ними вставляются его углы — рама обходит их без разрывов."""
    cx = sum(p[0] for p in inner) / len(inner)
    cy = sum(p[1] for p in inner) / len(inner)
    hits = [_ray_hit((cx, cy), p, outer_poly) for p in inner]
    chain = []
    n = len(inner)
    m = len(outer_poly)
    for k in range(n):
        pt, e = hits[k]
        chain.append((pt, inner[k]))
        pt2, e2 = hits[(k + 1) % n]
        if e2 != e:
            i = (e + 1) % m
            while True:
                chain.append((outer_poly[i], inner[k]))
                if i == e2:
                    break
                i = (i + 1) % m
    return chain, (cx, cy)


def door_frame(part: Part, card: Part, reveal: Part, side: int, inner, outer_poly, thick: float = THICK,
               bevel: float = 0.010, card_depth: float = CARD_DEPTH, glass_depth: float = GLASS_DEPTH):
    """Рама окна двери снаружи (на thick над бортом, с фаской наружу), откос окна до стекла и внутренняя карта вокруг окна."""
    chain, c = frame_chain(inner, outer_poly)
    M = len(chain)

    def S(p, off):
        return _pt(side, p[0], p[1], off)

    def toward(p, k):
        dx, dy = c[0] - p[0], c[1] - p[1]
        d = math.hypot(dx, dy) or 1.0
        return (p[0] + dx / d * k, p[1] + dy / d * k)

    for m in range(M):
        (o0, a0), (o1, a1) = chain[m], chain[(m + 1) % M]
        i0, i1 = toward(o0, bevel), toward(o1, bevel)
        # лицевая поверхность рамы
        pts = [S(i0, thick), S(i1, thick), S(a1, thick), S(a0, thick)]
        gx.add_face(part, pts, [uv_side(*p) for p in pts], outward=(side, 0.0, 0.0))
        # фаска по внешнему краю
        pts = [S(o0, 0.0), S(o1, 0.0), S(i1, thick), S(i0, thick)]
        gx.add_face(part, pts, [uv_side(*p) for p in pts], outward=(side, 0.0, 0.0))
        # внутренняя карта вокруг окна (смотрит в салон)
        pts = [S(o0, -card_depth), S(o1, -card_depth), S(a1, -card_depth), S(a0, -card_depth)]
        gx.add_face(card, pts, None, outward=(-side, 0.0, 0.0), uv_scale=1.0)

    # откос окна: от кромки рамы до стекла (и дальше — до карты)
    n = len(inner)
    for k in range(n):
        a, b = inner[k], inner[(k + 1) % n]
        pts = [S(a, thick), S(b, thick), S(b, -glass_depth), S(a, -glass_depth)]
        mid = ((a[0] + b[0]) * 0.5, (a[1] + b[1]) * 0.5)
        to_c = (c[0] - mid[0], c[1] - mid[1])
        gx.add_face(reveal, pts, [uv_side(*p) for p in pts], outward=(0.0, to_c[1], to_c[0]))
        pts = [S(a, -glass_depth), S(b, -glass_depth), S(b, -card_depth), S(a, -card_depth)]
        gx.add_face(card, pts, None, outward=(0.0, to_c[1], to_c[0]), uv_scale=1.0)


# --------------------------------------------------------------------------
#  Дверь кабины
# --------------------------------------------------------------------------
DOOR_ZB, DOOR_ZF = 0.86, 1.78         # габарит панели двери по z (проём чуть уже: DOOR_Z0…DOOR_Z1)
WIN_Z0 = 0.93                         # задняя кромка окна двери
WIN_ZT = 1.395                        # где верхняя кромка окна начинает скос к передней стойке
WIN_Z1 = 1.545                        # передний нижний угол окна
WIN_LO = Y_BELT + 0.016               # низ окна: на 1,2 см выше панели — между ними остаётся полоска рамы
WIN_HI = 1.915                        # верх окна
WIN_R = 0.052                         # скругление заднего угла окна


def window_outline(n: int = 3):
    """Контур окна двери в (z, y), против часовой: задний угол скруглён, спереди скос к стойке."""
    r = WIN_R
    pts = [(WIN_Z0 + r, WIN_LO), (WIN_Z1, WIN_LO), (WIN_ZT, WIN_HI), (WIN_Z0 + r, WIN_HI)]
    for k in range(1, n + 1):                  # верхний задний угол: (Z0+r, HI) → (Z0, HI−r)
        th = math.radians(90.0 * k / n)
        pts.append((WIN_Z0 + r * (1 - math.sin(th)), WIN_HI - r * (1 - math.cos(th))))
    for k in range(n, 0, -1):                  # нижний задний угол: (Z0, LO+r) → к старту (Z0+r, LO)
        th = math.radians(90.0 * k / n)
        pts.append((WIN_Z0 + r * (1 - math.sin(th)), WIN_LO + r * (1 - math.cos(th))))
    return pts


def door_outer_polygon():
    """Внешний контур рамы двери выше пояса: низ — верх панели, верх — по линии плеча кузова."""
    zs_top = [DOOR_ZF, 1.72, 1.65, 1.58, 1.565, 1.30, DOOR_ZB]
    top = [(z, wall_top_y(z) + 0.010) for z in zs_top]
    return [(DOOR_ZB, Y_BELT + 0.004), (DOOR_ZF, Y_BELT + 0.004)] + top


def build_front_door(side: int) -> Node:
    tag = "L" if side > 0 else "R"
    door = Node(f"door_front_{tag}")
    door.meta["role"] = "door"
    # панель (нижняя часть двери до пояса)
    skin = door.part("skin", "paint_side")
    gx.region_slab(skin, lambda y, z: wall_x(y, z), side, DOOR_ZB, DOOR_ZF, door_bottom,
                   lambda z: Y_BELT + 0.004, 18, THICK, 0.010,
                   lambda x, y, z: uv_side(x, y, z),
                   extra_z=[1.15 + ARCH_R + 0.04, 1.15 - 0.0], ny=5)
    # рама окна, откос окна, внутренняя карта
    frame = door.part("frame", "paint_side")
    reveal = door.part("reveal", "paint_side")             # откос — краской кузова: тёмный откос читался бы как обводка окна
    card = door.part("card", "int_door")
    door_frame(frame, card, reveal, side, window_outline(), door_outer_polygon())
    # нижняя часть карты: под окном, до пояса
    glass_surface(card, side, DOOR_ZB, DOOR_ZF, door_bottom, lambda z: Y_BELT + 0.004, nst=12, ny=4,
                  depth=CARD_DEPTH, flip=True,
                  uvfn=lambda x, y, z: (z * 1.2, y * 1.2))
    # стекло «в шахте» двери: больше окна, под рамой и картой
    glass = door.part("glass", "glass")
    glass_surface(glass, side, WIN_Z0 - 0.03, WIN_Z1 + 0.02, lambda z: WIN_LO - 0.02, lambda z: WIN_HI + 0.03,
                  nst=6, ny=3, depth=GLASS_DEPTH)

    # ручка (хром на тёмной накладке)
    hnd = Node(f"handle_front_{tag}", door)
    hnd.meta["role"] = "handle"
    yh, zh = 1.31, 0.97
    xb = side * (wall_x(yh, zh) + THICK)
    base = hnd.part("base", "trim")
    gx.bbox(base, (xb + side * 0.007, yh, zh), (0.014, 0.062, 0.205), 0.005)
    bar = hnd.part("grip", "chrome")
    gx.bbox(bar, (xb + side * 0.026, yh, zh), (0.026, 0.030, 0.150), 0.009)
    # замок под ручкой
    lock = hnd.part("lock", "trim")
    xl = side * (wall_x(1.24, 1.08) + THICK)
    gx.cyl(lock, (xl, 1.24, 1.08), (xl + side * 0.012, 1.24, 1.08), 0.016, 0.014, 8)

    # внутренняя ручка и подлокотник на карте (в салоне)
    inn = Node(f"handle_inside_{tag}", door)
    inn.meta["role"] = "handle_inside"
    xi = side * (wall_x(1.18, 1.05) - CARD_DEPTH)
    ph = inn.part("pull", "trim")
    gx.bbox(ph, (xi - side * 0.022, 1.20, 1.00), (0.044, 0.050, 0.150), 0.014)
    pk = inn.part("knob", "chrome")
    gx.bbox(pk, (xi - side * 0.014, 1.40, 0.96), (0.020, 0.024, 0.036), 0.007)
    ar = inn.part("armrest", "int_door")
    gx.bbox(ar, (xi - side * 0.034, 1.04, 1.30), (0.068, 0.060, 0.560), 0.022)

    # петли — чёрные литые блоки на передней кромке
    for k, yy in enumerate((1.34, 0.80)):
        h = Node(f"hinge_front_{tag}_{k}", door)
        h.meta["role"] = "hinge"
        hp = h.part("hinge", "trim")
        gx.bbox(hp, (side * (wall_x(yy, 1.755) + 0.030), yy, 1.755), (0.040, 0.085, 0.150), 0.014)
    return door


# --------------------------------------------------------------------------
#  Задняя дверь (створка)
# --------------------------------------------------------------------------
REAR_X0, REAR_X1 = 0.014, 0.675       # створка от центра до боковой кромки
REAR_Y0 = 0.80                        # низ створок (над ступенью бампера)
REAR_TOP = 1.90                       # верх створок: ровная линия под скруглением крыши
REAR_T = 0.012


def rear_door_outline():
    """Контур створки (x > 0): прямой низ и верх, скруглённые внешние углы."""
    r = 0.05
    pts = []
    for k in range(3):                                   # скругление внизу у кромки
        a = math.radians(-90 + 90 * k / 2)
        pts.append((REAR_X1 - r + r * math.cos(a), REAR_Y0 + r + r * math.sin(a)))
    for k in range(3):                                   # и вверху
        a = math.radians(90 * k / 2)
        pts.append((REAR_X1 - r + r * math.cos(a), REAR_TOP - r + r * math.sin(a)))
    pts.append((REAR_X0, REAR_TOP))
    pts.append((REAR_X0, REAR_Y0))
    return pts


def build_rear_door(side: int) -> Node:
    tag = "L" if side > 0 else "R"
    door = Node(f"door_rear_{tag}")
    door.meta["role"] = "door"
    skin = door.part("skin", "paint_rear")
    outline = [(side * x, y) for x, y in rear_door_outline()]
    gx.plane_slab(skin, outline, Z_REAR, -1, REAR_T, 0.009, uv_rear)
    # штамповка на верхней половине (как на чертеже: скруглённый прямоугольник)
    st = [(side * x, y) for x, y in gx.rounded_rect(0.085, 1.53, 0.615, 1.83, 0.045, 2)]
    gx.plane_slab(skin, st, Z_REAR - REAR_T, -1, 0.006, 0.006, uv_rear)

    # наружная ручка-замок
    zf = Z_REAR - REAR_T
    hnd = Node(f"handle_rear_{tag}", door)
    hnd.meta["role"] = "handle"
    base = hnd.part("base", "trim")
    xh = side * 0.085
    gx.bbox(base, (xh, 1.28, zf - 0.006), (0.070, 0.110, 0.012), 0.005)
    grip = hnd.part("grip", "chrome")
    gx.bbox(grip, (xh, 1.28, zf - 0.018), (0.030, 0.085, 0.016), 0.006)

    # петли у боковой кромки
    for k, yy in enumerate((1.80, 1.03)):
        h = Node(f"hinge_rear_{tag}_{k}", door)
        h.meta["role"] = "hinge"
        hp = h.part("hinge", "trim")
        gx.bbox(hp, (side * (REAR_X1 + 0.004), yy, Z_REAR - 0.012), (0.075, 0.090, 0.040), 0.012)
    return door


# --------------------------------------------------------------------------
#  Лобовое стекло (одно, как на чертеже) за проёмом и дворники над ним
# --------------------------------------------------------------------------
WS_SLOPE = (1.97 - 1.446) / (WS_Z1 - WS_Z0)          # |dy/dz| лобового
_WS_N = gx.vnorm((0.0, 1.0, WS_SLOPE))               # внешняя нормаль ската
_WS_ANGLE = math.degrees(math.atan(WS_SLOPE))        # наклон к горизонту


def ws_y(z: float) -> float:
    return 1.97 - WS_SLOPE * (z - WS_Z0)


def _wp(x, z, off=0.0):
    return (x, ws_y(z) + _WS_N[1] * off, z + _WS_N[2] * off)


def build_windshield() -> Node:
    ws = Node("windshield")
    ws.meta["role"] = "windshield"
    glass = ws.part("glass", "glass")
    # лист на скате, на GLASS_DEPTH глубже: шире проёма на 2,5 см у стоек и на 2 см по z — кромки скрыты краской
    zt, zb = WS_Z0 - 0.02, WS_Z1 + 0.02
    nz, nx = 8, 8
    xi = lambda z: shoulder_x(min(max(z, WS_Z0), WS_Z1)) + 0.025       # noqa: E731

    def P(j, k):
        z = zt + (zb - zt) * j / nz
        x = -xi(z) + 2 * xi(z) * k / nx
        return _wp(x, z, -GLASS_DEPTH)

    for j in range(nz):
        for k in range(nx):
            pts = [P(j, k), P(j, k + 1), P(j + 1, k + 1), P(j + 1, k)]
            uvs = [((p[0] + 1.0) / 2.0, 1.0 - (p[2] - zt) / (zb - zt)) for p in pts]
            gx.add_face(glass, pts, uvs, outward=_WS_N)

    # дворники
    for sx, nm in ((1, "wiper_L"), (-1, "wiper_R")):
        w = Node(nm, ws)
        w.meta["role"] = "wiper"
        p = w.part("wiper", "rubber")
        tilt = m_rot_x(math.radians(_WS_ANGLE))
        zc = WS_Z1 - 0.030
        cx = sx * 0.46
        c = _wp(cx, zc, 0.020)
        gx.box(p, c, (0.50, 0.010, 0.032), rot=tilt)                 # щётка
        arm_c = _wp(cx - sx * 0.04, zc + 0.045, 0.026)
        gx.box(p, arm_c, (0.46, 0.008, 0.016), rot=tilt)             # поводок
        pv = w.part("pivot", "trim")
        gx.cyl(pv, _wp(sx * 0.70, WS_Z1 - 0.004, 0.004), _wp(sx * 0.70, WS_Z1 - 0.004, 0.040),
               0.017, 0.013, 8)
    return ws


# --------------------------------------------------------------------------
#  Боковые окна «комби»: стекло за проёмом
# --------------------------------------------------------------------------
def build_side_windows() -> list[Node]:
    """Стекло — лист за проёмом (проём по сетке оболочки, скруглён заплатками). Шире проёма на 3 см по периметру."""
    out = []
    for side, tag in ((1, "L"), (-1, "R")):
        for k, (z0, z1) in enumerate(COMBI_GLASS):
            n = Node(f"window_{tag}{k + 1}")
            n.meta["role"] = "window"
            glass_surface(n.part("glass", "glass"), side, z0 - 0.03, z1 + 0.03,
                          lambda z: Y_BELT - 0.03, lambda z: Y_WIN_TOP + 0.03, nst=6, ny=4)
            out.append(n)
    return out
