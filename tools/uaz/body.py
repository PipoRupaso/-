"""
body.py — оболочка кузова «буханки» и накладные элементы на крыше.

Оболочка — лофт по станциям Z. В каждой станции строится замкнутое кольцо
сечения, соседние кольца соединяются четырёхугольниками. Сечение — «бочка»:

  * борт — две параболы от самого широкого места (Y_BELLY): внизу порог
    подобран внутрь, вверху борт заваливается к крыше (dims.wall_x);
  * «плечо» — квадратичная кривая Безье от борта к выпуклой крыше
    (dims.shoulder), касательная к обоим;
  * крыша — парабола-«выпуклость» (dims.roof_y), к лобовому выпрямляется;
  * колёсные арки — «ступенька» в кольце: стенка ниши, свод и скруглённая
    кромка; вне арок ступенька схлопывается в пол, топология одна на весь кузов;
  * нос и корма скругляются в плане эллипсом plan_w(z), а в профиле — верхним
    контуром top_profile();
  * проёмы лобового стекла, окон «комби» и ДВЕРИ кабины прорезаются пропуском
    нужных сегментов кольца: это настоящие дыры (сквозь них виден салон). Стёкла
    лежат за кромкой проёма, на 18 мм глубже краски (doors.glass_surface), двери —
    накладками поверх проёма (doors.build_front_door); острые углы окон «комби»
    закрыты заплатками на поверхности борта (_corner_leaf) — окно остаётся скруглённым;

Все грани идут обходом кольца против часовой стрелки (если смотреть с +Z) от
задней станции к передней — нормали наружу без подсказок.
"""
from __future__ import annotations

import math

from geom import Node, Part, m_rot_x, vadd, vmul, vsub

import gx
from dims import *  # noqa: F401,F403

# сегментов в каждом участке полукольца
NB, NL, NW, NU, NS, NR = 3, 8, 2, 1, 4, 6
RING_TAGS = (["under", "well_in", "well_ceil"] + ["bot_bevel"] * NB +
             ["wall_low"] * NL + ["wall_win"] * NW + ["wall_up"] * NU +
             ["top_bevel"] * NS + ["roof"] * NR + ["divider"])
STEP_U = (0.2, 0.45, 0.7, 1.0)   # доли отрезка уступ→пояс, где ставятся точки сечения
DIV_X = 0.035            # полуширина центральной полосы крыши


# --------------------------------------------------------------------------
#  UV-развёртки (u,v = 0..1 по габариту — текстуры уникальные, не тайловые)
# --------------------------------------------------------------------------
def uv_side(x, y, z):
    # u одинаков для обоих бортов: стыки панелей лежат на одних и тех же z
    return ((Z_FRONT - z) / LEN, (y - SIDE_Y0) / SIDE_H)


def uv_top(x, y, z):
    return ((x + ROOF_XR) / (2 * ROOF_XR), (z - Z_REAR) / LEN)


def uv_front(x, y, z):
    return ((x + 1.1) / 2.2, (y - SIDE_Y0) / FRONT_H)


def uv_rear(x, y, z):
    return ((-x + 1.1) / 2.2, (y - SIDE_Y0) / SIDE_H)


# --------------------------------------------------------------------------
#  Кольцо сечения
# --------------------------------------------------------------------------
def _bez2(p0, q, p1, n):
    """n точек квадратичной кривой Безье (без p0, последняя = p1)."""
    out = []
    for k in range(1, n + 1):
        t = k / n
        a, b, c = (1 - t) ** 2, 2 * t * (1 - t), t * t
        out.append((a * p0[0] + b * q[0] + c * p1[0], a * p0[1] + b * q[1] + c * p1[1]))
    return out


def half_ring(z: float, combi: bool):
    """Правая (+X) половина кольца: от дна по оси до вершины крыши по оси."""
    W = plan_w(z)
    yt = y_top(z)
    ya = arch_y(z)
    rb = R_BOTTOM
    x_in = W - WELL_DEPTH
    (xA, yA), (xB, yB), Q = shoulder(z)

    # низ: пол → стенка ниши → свод → скругление кромки
    y0 = ya + rb
    x0 = wall_x(y0, z)
    pts = [(0.0, Y_SILL), (x_in, Y_SILL), (x_in, ya), (x0 - rb, ya)]
    pts += _bez2((x0 - rb, ya), (x0, ya), (x0, y0), NB)

    # стенка: уровни пояса и верха окон (у носа сжимаются под низкую крышу)
    top = max(y0 + 1e-4, yA)
    belt = min(max(Y_BELT, y0), top)
    win = min(max(Y_WIN_TOP, belt), top) if combi else belt
    # ниже пояса: ровные шаги до начала «поясного» уступа, затем частые уровни на самом уступе
    y1 = min(max(BELT_Y0 - 0.04, y0), belt)
    n1 = NL - len(STEP_U)
    levels = ([lerp(y0, y1, k / n1) for k in range(1, n1 + 1)] +
              [lerp(y1, belt, u) for u in STEP_U] +
              [lerp(belt, win, k / NW) for k in range(1, NW + 1)] +
              [lerp(win, top, k / NU) for k in range(1, NU + 1)])
    for y in levels:
        pts.append((wall_x(y, z), y))
    pts[-1] = (xA, top)

    # «плечо» и выпуклая крыша
    pts += _bez2((xA, yA), Q, (xB, yB), NS)
    C = crown(z)
    xe = x_edge(z)
    for k in range(1, NR + 1):
        x = lerp(xB, DIV_X, k / NR)
        pts.append((x, yt - C * (x / xe) ** 2))
    pts.append((0.0, yt))
    assert len(pts) == len(RING_TAGS) + 1, (len(pts), len(RING_TAGS))
    return pts


def ring_points(z: float, combi: bool):
    """Полное кольцо (ось Z вдоль машины) и список тегов рёбер."""
    half = half_ring(z, combi)
    ring = list(half)
    for k in range(len(half) - 2, 0, -1):
        ring.append((-half[k][0], half[k][1]))
    n = len(RING_TAGS)
    edge_tags = [RING_TAGS[i] if i < n else RING_TAGS[n - 1 - (i - n)]
                 for i in range(2 * n)]
    return ring, edge_tags


def stations(combi: bool):
    zs = set()
    for z, _ in top_profile():
        zs.add(round(z, 5))
    for z in arch_stations():
        zs.add(round(z, 5))
    for z in plan_stations():
        zs.add(round(z, 5))
    zs.update([DOOR_Z0, DOOR_Z1, WS_Z0, WS_Z1, Z_REAR, Z_FRONT])
    for k in range(1, 8):                 # скат лобового: рамка и «плечи» ложатся на одни и те же z
        zs.add(round(WS_Z0 + (WS_Z1 - WS_Z0) * k / 8, 5))
    if combi:
        for a, b in COMBI_GLASS:
            zs.update([a, b])
    # длинные пролёты крыши и бортов дробим — грани «живее», UV ровнее
    zs = sorted(zs)
    out = [zs[0]]
    for z in zs[1:]:
        gap = z - out[-1]
        if gap > 0.60:
            k = int(gap / 0.45) + 1
            base = out[-1]
            for m in range(1, k):
                out.append(base + gap * m / k)
        out.append(z)
    return sorted(set(round(z, 5) for z in out))


def skip_segment(tag: str, zm: float, combi: bool) -> bool:
    """Нет ли в этом месте проёма: дверь кабины (от свода арки до плеча), окна «комби», лобовое."""
    if tag in ("wall_low", "wall_win", "wall_up") and DOOR_Z0 < zm < DOOR_Z1:
        return True
    if combi and tag == "wall_win":
        for a, b in COMBI_GLASS:
            if a < zm < b:
                return True
    if tag in ("roof", "divider") and WS_Z0 < zm < WS_Z1:
        return True
    return False


def cap_strips(part: Part, ring, outward, uvfn=None):
    """Торец сечения — полосы между парами точек кольца на одной высоте (outward — куда смотрит торец).

    Корма потом наклоняется сдвигом по z, зависящим только от y (build.shear_tree):
    каждая полоса сдвигается целиком и остаётся плоской, а один большой многоугольник
    стал бы изогнутым и получил бы неверную нормаль в экспорте."""
    m = len(ring) // 2
    right = [ring[k] for k in range(m + 1)]
    left = [ring[0]] + [ring[2 * m - k] for k in range(1, m)] + [ring[m]]
    for k in range(m):
        pts = [right[k], right[k + 1], left[k + 1], left[k]]
        uniq = []
        for p in pts:
            if not uniq or max(abs(p[i] - uniq[-1][i]) for i in range(3)) > 1e-9:
                uniq.append(p)
        if len(uniq) > 1 and max(abs(uniq[0][i] - uniq[-1][i]) for i in range(3)) <= 1e-9:
            uniq.pop()
        if len(uniq) < 3 or max(p[1] for p in uniq) - min(p[1] for p in uniq) < 1e-9:
            continue
        gx.add_face(part, uniq, [uvfn(*p) for p in uniq] if uvfn else None, outward=outward)


def _rear_cap(part: Part, ring):
    """Задняя стенка оболочки (нормаль −Z)."""
    cap_strips(part, ring, (0.0, 0.0, -1.0), uv_rear)


def grid(combi: bool = True):
    """Сетка оболочки: станции z, кольца точек (x, y, z) на каждой станции и теги рёбер кольца."""
    zs = stations(combi)
    rings = []
    for z in zs:
        ring, _tags = ring_points(z, combi)
        rings.append([(x, y, z) for x, y in ring])
    _, etags = ring_points(zs[0], combi)
    return zs, rings, etags


def _corner_leaf(part: Part, side: int, zc: float, yc: float, sz: int, sy: int,
                 r: float = 0.052, n: int = 4):
    """Заплатка в углу проёма окна: закрывает острый угол сетки, оставляя видимым скруглённый контур.

    Лежит НА поверхности борта и входит в оболочку (общая вершина с её сеткой в углу проёма), поэтому ни с чем
    не накладывается. (zc, yc) — угол проёма, sz/sy — куда от угла лежит окно (±1)."""
    def P(z, y):
        return (side * wall_x(y, z), y, z)

    pts = [P(zc, yc)]
    for k in range(n + 1):
        th = math.radians(90.0 * k / n)
        pts.append(P(zc + sz * r * (1 - math.sin(th)), yc + sy * r * (1 - math.cos(th))))
    gx.add_face(part, pts, [uv_side(*p) for p in pts], outward=(side, 0.0, 0.0))


def hull_parts(combi: bool = False, closed: bool = False):
    """Части оболочки: словарь имя -> Part. closed=True — без проёмов (для проверок)."""
    P = {
        "shell_side": Part("shell_side", "paint_side"),
        "shell_top": Part("shell_top", "paint_top"),
        "shell_front": Part("shell_front", "paint_front"),
        "shell_rear": Part("shell_rear", "paint_rear"),
        "underside": Part("underside", "underbody"),
        "wells": Part("wells", "wheel_well"),
    }
    zs, rings, etags = grid(combi)
    n = len(rings[0])

    side_tags = {"wall_low", "wall_win", "wall_up", "bot_bevel"}
    top_tags = {"top_bevel", "roof", "divider"}

    for j in range(len(zs) - 1):
        A, B = rings[j], rings[j + 1]
        zm = 0.5 * (zs[j] + zs[j + 1])
        for i in range(n):
            tag = etags[i]
            if not closed and skip_segment(tag, zm, combi):
                continue
            i2 = (i + 1) % n
            pts = [A[i], A[i2], B[i2], B[i]]
            if tag in side_tags:
                part, fn = P["shell_side"], uv_side
            elif tag in top_tags:
                part, fn = P["shell_top"], uv_top
            elif tag == "under":
                part, fn = P["underside"], None
            else:
                part, fn = P["wells"], None
            if fn is not None:
                uvs = [fn(*p) for p in pts]
                gx.add_face(part, pts, uvs)
            else:
                nn = gx.vnorm(gx.newell(pts)) if gx.vlen(gx.newell(pts)) > 1e-12 else (0, 1, 0)
                uvs = [gx.planar_uv(p, nn, 0.8) for p in pts]
                gx.add_face(part, pts, uvs)

    # заплатки в углах окон «комби»: скруглённый контур вместо острого проёма
    if combi and not closed:
        for side in (1, -1):
            for a, b in COMBI_GLASS:
                for zc, sz in ((a, 1), (b, -1)):
                    _corner_leaf(P["shell_side"], side, zc, Y_BELT, sz, 1)
                    _corner_leaf(P["shell_side"], side, zc, Y_WIN_TOP, sz, -1)

    # торцы: передний (нормаль +Z) и задний (нормаль −Z)
    front = rings[-1]
    uvs = [uv_front(*p) for p in front]
    gx.add_face(P["shell_front"], front, uvs)
    _rear_cap(P["shell_rear"], rings[0])
    return P


# --------------------------------------------------------------------------
#  Накладные элементы крыши
# --------------------------------------------------------------------------
def _retexture(part: Part, fn):
    """Пересчитать UV части по функции положения (x, y, z) -> (u, v)."""
    new = []
    for f in part.faces:
        new.append(tuple(fn(*part.verts[k]) for k in f))
    part.uv_faces = new


def uv_side_part(x, y, z):
    return uv_side(x, y, z)


def _rib(part: Part, zc: float, hz: float = 0.085, h: float = 0.016,
         bev: float = 0.024, nx: int = 12):
    """Поперечное ребро жёсткости: полоса, повторяющая выпуклость крыши."""
    xr = min(shoulder_x(zc) - 0.012, 0.80)
    xs = [-xr + 2 * xr * k / nx for k in range(nx + 1)]

    def lo(x, z):
        return (x, roof_y(x, z) - 0.003, z)

    def hi(x, z):
        return (x, roof_y(x, z) + h, z)

    z0, z1 = zc - hz, zc + hz
    for k in range(nx):
        a, b = xs[k], xs[k + 1]
        for pts, hint in (
            ([hi(a, z0 + bev), hi(b, z0 + bev), hi(b, z1 - bev), hi(a, z1 - bev)], (0, 1, 0)),
            ([lo(a, z1), lo(b, z1), hi(b, z1 - bev), hi(a, z1 - bev)], (0, 0.5, 1)),
            ([lo(a, z0), lo(b, z0), hi(b, z0 + bev), hi(a, z0 + bev)], (0, 0.5, -1)),
        ):
            gx.add_face(part, pts, outward=hint)
    for sx, xe in ((1, xs[-1]), (-1, xs[0])):
        gx.add_face(part, [lo(xe, z0), lo(xe, z1), hi(xe, z1 - bev), hi(xe, z0 + bev)],
                    outward=(sx, 0, 0))


def _visor(part: Part, w: float, nx: int = 12, z0: float = 1.552, z1: float = 1.668,
           th: float = 0.022):
    """Козырёк: пластина-дуга (в центре выше на 5 см), передняя кромка чуть опущена."""
    xr = 0.5 * w
    xs = [-xr + w * k / nx for k in range(nx + 1)]
    yv = lambda x: 2.035 - 0.050 * (x / xr) ** 2            # noqa: E731
    dz, zb = 0.012, z1 - 0.006
    for k in range(nx):
        a, b = xs[k], xs[k + 1]
        gx.add_face(part, [(a, yv(a), z0), (b, yv(b), z0), (b, yv(b) - dz, z1), (a, yv(a) - dz, z1)],
                    outward=(0, 1, 0))
        gx.add_face(part, [(a, yv(a) - dz, z1), (b, yv(b) - dz, z1),
                           (b, yv(b) - dz - th, zb), (a, yv(a) - dz - th, zb)], outward=(0, -0.2, 1))
        gx.add_face(part, [(a, yv(a) - th, z0), (b, yv(b) - th, z0),
                           (b, yv(b) - dz - th, zb), (a, yv(a) - dz - th, zb)], outward=(0, -1, 0))
    for sx, xe in ((1, xs[-1]), (-1, xs[0])):
        gx.add_face(part, [(xe, yv(xe), z0), (xe, yv(xe) - dz, z1), (xe, yv(xe) - dz - th, zb),
                           (xe, yv(xe) - th, z0)], outward=(sx, 0, 0))


def build_roof_details() -> list[Node]:
    out: list[Node] = []

    ribs = Node("roof_ribs")
    p = ribs.part("roof_ribs", "paint_top")
    for z in RIB_Z:
        _rib(p, z)
    _retexture(p, uv_top)
    out.append(ribs)

    # водостоки — круглая труба по «плечу» (повторяет борт и опускается к лобовому)
    rails = Node("rain_gutters")
    p = rails.part("gutter", "paint_side")
    zs = [-1.94, -1.88, -1.82, -1.76] + [-1.70 + (1.30 + 1.70) * k / 10 for k in range(11)]
    for s in (1, -1):
        path = []
        for z in zs:
            yc = wall_top_y(z) + 0.012
            path.append((s * (wall_x(yc, z) + 0.004), yc, z))
        # передний конец уходит в кузов (труба не торчит над стойкой)
        yc = wall_top_y(1.38) + 0.012
        path.append((s * (wall_x(yc, 1.38) - 0.026), yc, 1.38))
        gx.pipe(p, path, 0.019, 8)
    _retexture(p, uv_side_part)
    out.append(rails)

    # козырёк над лобовым: узкая дуга по ширине крыши, края на уровне кромки (не «крылья»)
    visor = Node("sun_visor")
    p = visor.part("visor", "paint_top")
    _visor(p, 2 * (x_edge(1.52) + 0.004))
    _retexture(p, uv_top)
    out.append(visor)

    # вентиляционный люк в крыше (на чертеже — овальный горб между рёбрами)
    vent = Node("roof_vent")
    vent.meta["role"] = "vent"
    p = vent.part("hatch", "paint_top")
    zc = 0.07
    gx.bbox(p, (0.0, roof_y(0.0, zc) + 0.010, zc), (0.36, 0.052, 0.30), 0.022)
    _retexture(p, uv_top)
    q = vent.part("slot", "trim")
    gx.bbox(q, (0.0, roof_y(0.0, zc) + 0.038, zc), (0.26, 0.012, 0.18), 0.005)
    out.append(vent)
    return out


# --------------------------------------------------------------------------
#  Боковые мелочи кузова
# --------------------------------------------------------------------------
def build_fuel_hatch() -> Node:
    n = Node("fuel_hatch")
    yc, zc = 0.94, 0.0
    x = wall_x(yc, zc) + 0.010
    p = n.part("flap", "paint_side")
    gx.bbox(p, (x, yc, zc), (0.020, 0.215, 0.165), 0.008)
    _retexture(p, uv_side)
    q = n.part("recess", "trim")
    gx.bbox(q, (x + 0.011, yc - 0.04, zc), (0.010, 0.13, 0.115), 0.004)
    c = n.part("cap", "chrome")
    gx.cyl(c, (x + 0.016, yc - 0.04, zc), (x + 0.040, yc - 0.04, zc), 0.034, 0.030, 10)
    return n
