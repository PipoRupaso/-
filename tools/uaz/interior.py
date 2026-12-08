"""
interior.py — салон «буханки»: обшивка, сиденья, тоннель мотора, торпедо с приборами, руль, педали, рычаги.

Обшивка — смещённая внутрь копия оболочки (те же кольца и станции, те же проёмы, нормали ВНУТРЬ). Кузов — тонкая
односторонняя оболочка (Cull Back), изнутри её не видно, поэтому без обшивки из салона был бы виден мир сквозь стены.
Вокруг каждого проёма (дверь, окна, лобовое) идут откосы — полосы между краской и обшивкой, иначе в проёме
была бы видна «бесконечно тонкая» кромка.

Подвижные части — отдельные узлы с вершинами сразу в координатах кузова (матрица узла единичная, она не теряется при
импорте): steering_wheel, pedal_gas / pedal_brake / pedal_clutch, speedo_needle, handbrake_lever. Точки и оси их
вращения — в dims.py; те же числа продублированы в Scripts/Vehicles/UazVehicleCockpit.cs (build.py сверяет).

Система координат: Y вверх, +Z — нос, +X — левый борт (там и водитель).
"""
from __future__ import annotations

import math

from geom import Node, Part, m_rot_x, vadd, vcross, vdot, vlen, vmul, vnorm, vsub

import body as B
import gx
from dims import *  # noqa: F401,F403

FLOOR_TAGS = {"under", "well_in", "well_ceil", "bot_bevel"}
PANEL_TAGS = {"wall_low", "wall_win", "wall_up"}


def _node(name: str, role: str = "") -> Node:
    n = Node(name)
    if role:
        n.meta["role"] = role
    return n


def _face(part: Part, pts, uvs=None, outward=None, uv_scale: float = 1.0):
    """add_face, не падающий на вырожденных четырёхугольниках (разбиваем на два треугольника)."""
    try:
        gx.add_face(part, pts, uvs, outward=outward, uv_scale=uv_scale)
    except ValueError:
        for tri in ((pts[0], pts[1], pts[2]), (pts[0], pts[2], pts[3])) if len(pts) == 4 else ():
            try:
                gx.add_face(part, list(tri), None, outward=outward, uv_scale=uv_scale)
            except ValueError:
                pass


# --------------------------------------------------------------------------
#  Обшивка
# --------------------------------------------------------------------------
def inset_ring(pts, d: float):
    """Кольцо (x, y) против часовой, смещённое внутрь на d (по биссектрисе; рёбра нулевой длины пропускаются)."""
    n = len(pts)

    def normal(i):
        a, b = pts[i], pts[(i + 1) % n]
        dx, dy = b[0] - a[0], b[1] - a[1]
        L = math.hypot(dx, dy)
        return None if L < 1e-9 else (-dy / L, dx / L)

    out = []
    for i in range(n):
        n1 = None
        k = (i - 1) % n
        for _ in range(n):
            n1 = normal(k)
            if n1 is not None:
                break
            k = (k - 1) % n
        n2 = None
        k = i
        for _ in range(n):
            n2 = normal(k)
            if n2 is not None:
                break
            k = (k + 1) % n
        den = max(0.25, 1.0 + n1[0] * n2[0] + n1[1] * n2[1])
        out.append((pts[i][0] + d * (n1[0] + n2[0]) / den, pts[i][1] + d * (n1[1] + n2[1]) / den))
    return out


def build_lining(combi: bool = True) -> Node:
    """Обшивка салона с откосами проёмов. Нормали смотрят внутрь салона."""
    node = _node("interior_lining", "interior")
    P = {
        "floor": node.part("floor", "int_floor"),
        "panel": node.part("panel", "int_panel"),
        "roof": node.part("roof", "int_roof"),
        "jamb": node.part("jamb", "trim"),
    }
    zs, rings, etags = B.grid(combi)
    last = max(j for j, z in enumerate(zs) if z <= DASH_Z + 1e-6)     # обшивка кончается у передней стенки салона
    m = len(rings[0])
    inner = []
    for j in range(last + 1):
        xy = [(x, y) for (x, y, _z) in rings[j]]
        inner.append([(x, y, zs[j]) for (x, y) in inset_ring(xy, LINING)])
    skipped = [[B.skip_segment(etags[i], 0.5 * (zs[j] + zs[j + 1]), combi) for i in range(m)] for j in range(last)]

    for j in range(last):
        A, Bq = inner[j], inner[j + 1]
        for i in range(m):
            if skipped[j][i]:
                continue
            tag = etags[i]
            part = P["floor"] if tag in FLOOR_TAGS else (P["panel"] if tag in PANEL_TAGS else P["roof"])
            i2 = (i + 1) % m
            _face(part, [Bq[i], Bq[i2], A[i2], A[i]])          # обратный обход оболочки: нормаль внутрь

    # откосы: каждое ребро между «есть обшивка» и «проём»
    def centre(j, i):
        i2 = (i + 1) % m
        pts = [rings[j][i], rings[j][i2], rings[j + 1][i2], rings[j + 1][i]]
        return tuple(sum(p[k] for p in pts) / 4.0 for k in range(3))

    for j in range(last):
        for i in range(m):
            if skipped[j][i]:
                continue
            i2, i0 = (i + 1) % m, (i - 1) % m
            edges = []                                          # (вершина a, вершина b, сосед-проём)
            if skipped[j][i2]:
                edges.append(((j, i2), (j + 1, i2), (j, i2)))
            if skipped[j][i0]:
                edges.append(((j + 1, i), (j, i), (j, i0)))
            if j + 1 < last and skipped[j + 1][i]:
                edges.append(((j + 1, i2), (j + 1, i), (j + 1, i)))
            if j - 1 >= 0 and skipped[j - 1][i]:
                edges.append(((j, i), (j, i2), (j - 1, i)))
            for (ja, ia), (jb, ib), (js, is_) in edges:
                ao, bo = rings[ja][ia], rings[jb][ib]
                ai, bi = inner[ja][ia], inner[jb][ib]
                c = centre(js, is_)
                mid = tuple(0.5 * (ao[k] + bo[k]) for k in range(3))
                _face(P["jamb"], [ao, bo, bi, ai], None, outward=vsub(c, mid))

    # торцы: задняя стенка (нормаль +Z) и передняя стенка салона (нормаль −Z)
    B.cap_strips(P["panel"], inner[0], (0.0, 0.0, 1.0))
    B.cap_strips(P["panel"], inner[last], (0.0, 0.0, -1.0))
    return node


# --------------------------------------------------------------------------
#  Мебель
# --------------------------------------------------------------------------
def _prism_yz(part: Part, x0: float, x1: float, prof):
    """Призма: выпуклый профиль (y, z) против часовой, выдавленный по X от x0 до x1 (нормали наружу)."""
    cy = sum(p[0] for p in prof) / len(prof)
    cz = sum(p[1] for p in prof) / len(prof)
    xm = 0.5 * (x0 + x1)
    for x, sx in ((x1, 1.0), (x0, -1.0)):
        _face(part, [(x, y, z) for (y, z) in prof], None, outward=(sx, 0.0, 0.0))
    n = len(prof)
    for i in range(n):
        (ya, za), (yb, zb) = prof[i], prof[(i + 1) % n]
        mid = (0.5 * (ya + yb), 0.5 * (za + zb))
        _face(part, [(x0, ya, za), (x1, ya, za), (x1, yb, zb), (x0, yb, zb)], None,
              outward=(0.0, mid[0] - cy, mid[1] - cz))


def _seat(name: str, cx: float, cz: float, headrest: bool = True) -> Node:
    n = _node(name, "seat")
    cu = n.part("cushion", "int_fabric")
    gx.bbox(cu, (cx, 0.890, cz), (0.40, 0.120, 0.46), 0.045)
    bk = n.part("back", "int_fabric")
    gx.bbox(bk, (cx, 1.235, cz - 0.255), (0.40, 0.580, 0.100), 0.040, rot=m_rot_x(math.radians(-12.0)))
    for s in (1, -1):                                               # боковые валики
        gx.bbox(cu, (cx + s * 0.185, 0.960, cz - 0.02), (0.050, 0.100, 0.40), 0.020)
    if headrest:
        hr = n.part("headrest", "int_fabric")
        gx.bbox(hr, (cx, 1.610, cz - 0.320), (0.210, 0.150, 0.085), 0.035, rot=m_rot_x(math.radians(-12.0)))
    base = n.part("base", "steel")
    gx.bbox(base, (cx, 0.710, cz - 0.02), (0.30, 0.250, 0.32), 0.030)
    return n


def _bench(name: str, z_front: float, depth: float, half: float, back_z: float) -> Node:
    """Поперечный диван: подушка, спинка (позади сидящих, лицом вперёд) и каркас."""
    n = _node(name, "seat")
    cu = n.part("cushion", "int_fabric")
    zc = z_front - depth / 2
    gx.bbox(cu, (0.0, 0.790, zc), (2 * half, 0.110, depth), 0.040)
    bk = n.part("back", "int_fabric")
    gx.bbox(bk, (0.0, 1.150, back_z), (2 * half, 0.600, 0.100), 0.040, rot=m_rot_x(math.radians(-8.0)))
    base = n.part("base", "steel")
    gx.bbox(base, (0.0, 0.680, zc), (2 * half - 0.10, 0.200, depth - 0.06), 0.030)
    return n


def build_seats() -> list[Node]:
    out = [_seat("seat_driver", SEAT_X, 1.10), _seat("seat_passenger", -SEAT_X, 1.10)]
    out.append(_bench("bench_middle", -0.16, 0.46, 0.80, -0.64))
    out.append(_bench("bench_rear", -1.56, 0.38, 0.80, -1.94))
    return out


def build_tunnel() -> Node:
    """Кожух мотора между передними сиденьями, рычаги КПП и раздатки."""
    n = _node("engine_tunnel", "tunnel")
    t = n.part("tunnel", "int_panel")
    gx.bbox(t, (0.0, 0.800, 1.285), (0.26, 0.425, 1.03), 0.055)
    mat = n.part("mat", "int_floor")
    gx.bbox(mat, (0.0, 1.012, 1.285), (0.215, 0.012, 0.90), 0.004)
    # рычаги: основание на кожухе, шар на конце
    st = n.part("levers", "steel")
    kn = n.part("knobs", "trim")
    for (x, z0, z1, h, r) in ((0.015, 1.40, 1.30, 0.20, 0.028), (-0.050, 1.50, 1.45, 0.13, 0.020)):
        gx.cyl(st, (x, 1.012, z0), (x, 1.012 + h, z1), 0.011, 0.008, 6)
        c = (x, 1.012 + h + r * 0.6, z1)
        gx.bbox(kn, c, (2 * r, 2 * r, 2 * r), r * 0.7)
    # резиновый чехол у основания
    bt = n.part("boot", "rubber")
    gx.cyl(bt, (0.0, 1.012, 1.40), (0.0, 1.052, 1.39), 0.060, 0.034, 8)
    return n


def build_dash() -> list[Node]:
    out = []
    n = _node("dashboard", "dash")
    top = n.part("top", "int_panel")
    gx.bbox(top, (0.0, 1.385, 1.737), (1.64, 0.060, 0.194), 0.024)                # полка под лобовым (ниже линии взгляда на приборы)
    gx.bbox(top, (0.33, 1.403, 1.668), (0.52, 0.030, 0.090), 0.012)                # козырёк над приборами
    c = CLUSTER
    box = n.part("cluster_box", "int_panel")
    _prism_yz(box, c["x0"] - 0.02, c["x1"] + 0.02,
              [(c["y0"] - 0.02, c["z0"] - 0.0067 + 0.006), (c["y0"] - 0.02, DASH_Z - 0.001), (c["y1"] + 0.02, DASH_Z - 0.001),
               (c["y1"] + 0.02, c["z1"] + 0.0067 + 0.006)])      # клин щитка до передней стенки; лицо на 6 мм позади панели приборов
    stack = n.part("stack", "int_panel")
    gx.bbox(stack, (-0.24, 1.180, 1.770), (0.66, 0.400, 0.130), 0.030)             # центральная консоль
    gx.bbox(stack, (-0.69, 1.220, 1.770), (0.26, 0.330, 0.130), 0.030)             # бардачок
    radio = n.part("radio", "trim")
    gx.bbox(radio, (-0.24, 1.255, 1.698), (0.30, 0.100, 0.020), 0.006)
    gx.bbox(radio, (-0.24, 1.105, 1.698), (0.34, 0.120, 0.020), 0.006)             # панель отопителя
    knob = n.part("knobs", "chrome")
    for x in (-0.36, -0.30, -0.24, -0.18, -0.12):
        gx.cyl(knob, (x, 1.105, 1.688), (x, 1.105, 1.673), 0.014, 0.012, 8)
    out.append(n)

    # приборы: лицевая панель с текстурой, наклонена к водителю (верх дальше, низ ближе)
    g = _node("gauges", "gauges")
    face = g.part("face", "int_gauges")
    pts = [(c["x1"], c["y0"], c["z0"]), (c["x0"], c["y0"], c["z0"]), (c["x0"], c["y1"], c["z1"]), (c["x1"], c["y1"], c["z1"])]
    gx.add_face(face, pts, [(0, 0), (1, 0), (1, 1), (0, 1)], outward=(0.0, 0.3, -1.0))
    out.append(g)

    # стрелка спидометра: отдельный узел, шарнир в центре циферблата (пока без поворота — «ноль» слева-снизу)
    nd = _node("speedo_needle", "needle")
    out.append(nd)
    cx, cy, cz, right_d, up_c, n_c = cluster_frame()
    pivot = vadd((cx, cy, cz), vmul(n_c, 0.004))
    th0 = math.radians(-SPEEDO_SWEEP / 2)                            # «ноль» — слева-снизу: −135° от вертикали по часовой
    d0 = vnorm(vadd(vmul(up_c, math.cos(th0)), vmul(right_d, math.sin(th0))))
    L = SPEEDO_R * 0.92
    needle = nd.part("needle", "int_needle")
    ax = vnorm(vcross(d0, n_c))                                      # поперёк стрелки в плоскости щитка
    base = vadd(pivot, vmul(d0, -0.012))
    tip = vadd(pivot, vmul(d0, L))
    pw = 0.0035
    q = [vadd(base, vmul(ax, pw)), vadd(base, vmul(ax, -pw)), vadd(tip, vmul(ax, -0.0012)), vadd(tip, vmul(ax, 0.0012))]
    gx.add_face(needle, q, [(0, 0), (1, 0), (1, 1), (0, 1)], outward=n_c)
    cap = nd.part("cap", "trim")
    gx.cyl(cap, pivot, vadd(pivot, vmul(n_c, 0.008)), 0.011, 0.008, 8)
    return out


def cluster_frame():
    """Центр циферблата спидометра и базис щитка (в системе кузова): вправо для водителя, вверх по панели, нормаль на водителя."""
    c = CLUSTER
    u, v = SPEEDO_UV
    x = c["x1"] + (c["x0"] - c["x1"]) * u                 # u растёт вправо для водителя, то есть к меньшему X
    y = c["y0"] + (c["y1"] - c["y0"]) * v
    z = c["z0"] + (c["z1"] - c["z0"]) * v
    up_c = vnorm((0.0, c["y1"] - c["y0"], c["z1"] - c["z0"]))
    right_d = (-1.0, 0.0, 0.0)
    n_c = vnorm(vcross(up_c, right_d))                    # на водителя
    if n_c[2] > 0:
        n_c = vmul(n_c, -1.0)
    return x, y, z, right_d, up_c, n_c


def steer_basis():
    """Базис плоскости руля: вправо-влево, вверх по плоскости и ось (на водителя и вверх)."""
    phi = math.radians(STEER_PHI)
    n = (0.0, math.sin(phi), -math.cos(phi))
    u = (0.0, math.cos(phi), math.sin(phi))
    r = (1.0, 0.0, 0.0)
    return r, u, n


def _rot_from_basis(r, u, n):
    """Матрица 4x4: локальные оси бокса (X, Y, Z) -> r, u, n."""
    return [[r[0], u[0], n[0], 0.0], [r[1], u[1], n[1], 0.0], [r[2], u[2], n[2], 0.0], [0.0, 0.0, 0.0, 1.0]]


def build_steering() -> list[Node]:
    out = []
    r, u, n = steer_basis()
    H = STEER_HUB
    R = STEER_R

    def W(a, b, c):
        return vadd(H, vadd(vmul(r, a), vadd(vmul(u, b), vmul(n, c))))

    # рулевая колонка (не вращается): кожух от щитка к ступице
    col = _node("steering_column", "column")
    cp = col.part("cover", "trim")
    f = vmul(n, -1.0)
    z_wall = DASH_Z - LINING - 0.02
    t_end = (z_wall - H[2]) / f[2]
    gx.cyl(cp, vadd(H, vmul(n, -0.05)), vadd(H, vmul(f, t_end)), 0.040, 0.050, 10)
    sw = col.part("stalks", "trim")                                  # подрулевые рычаги
    gx.bbox(sw, W(0.07, -0.02, -0.12), (0.13, 0.020, 0.020), 0.006, rot=_rot_from_basis(r, u, n))
    gx.bbox(sw, W(-0.07, -0.02, -0.12), (0.13, 0.020, 0.020), 0.006, rot=_rot_from_basis(r, u, n))
    out.append(col)

    wheel = _node("steering_wheel", "steering")
    rim = wheel.part("rim", "rubber")
    rho = 0.0175
    prof = [(rho * math.sin(math.radians(a)), R + rho * math.cos(math.radians(a))) for a in range(0, 361, 45)]

    def tor_out(c):
        v = vsub(c, H)
        t = vdot(v, n)
        inpl = vsub(v, vmul(n, t))
        L = vlen(inpl) or 1.0
        return vsub(c, vadd(H, vmul(inpl, R / L)))

    gx.lathe(rim, H, n, prof, 20, uv="cyl", outward=tor_out)
    spokes = wheel.part("spokes", "trim")
    rot = _rot_from_basis(r, u, n)
    gx.bbox(spokes, W(-0.115, -0.008, -0.004), (0.185, 0.028, 0.016), 0.006, rot=rot)
    gx.bbox(spokes, W(0.115, -0.008, -0.004), (0.185, 0.028, 0.016), 0.006, rot=rot)
    gx.bbox(spokes, W(0.0, -0.115, -0.004), (0.030, 0.185, 0.016), 0.006, rot=rot)
    hub = wheel.part("hub", "trim")
    gx.cyl(hub, W(0, 0, -0.022), W(0, 0, 0.040), 0.052, 0.040, 12)
    horn = wheel.part("horn", "chrome")
    gx.cyl(horn, W(0, 0, 0.040), W(0, 0, 0.046), 0.030, 0.026, 12)
    out.append(wheel)
    return out


def build_pedals() -> list[Node]:
    out = []
    for name, p in PEDALS.items():
        x, y0, z0 = p["pivot"]
        n = _node(f"pedal_{name}", "pedal")
        n.meta["pivot"] = [x, y0, z0]
        rb = n.part("arm", "steel")
        pad = n.part("pad", "rubber")
        if name == "gas":
            # напольная: шарнир у пятки, площадка поднимается вперёд-вверх
            a = math.radians(38.0)
            d = (0.0, math.sin(a), math.cos(a))
            L = 0.17
            c = vadd((x, y0, z0), vmul(d, L * 0.5))
            gx.bbox(pad, c, (0.075, 0.014, L), 0.005, rot=m_rot_x(-a))
            gx.cyl(rb, (x, y0, z0), (x, y0 + 0.020, z0 + 0.012), 0.012, 0.012, 6)
        else:
            # подвесная: рычаг вниз-назад от шарнира на передней стенке, площадка в конце
            a = math.radians(14.0)
            d = (0.0, -math.cos(a), -math.sin(a))
            L = 0.265
            end = vadd((x, y0, z0), vmul(d, L))
            gx.cyl(rb, (x, y0, z0), end, 0.011, 0.011, 6)
            gx.bbox(pad, vadd(end, (0.0, -0.01, -0.012)), (0.085, 0.075, 0.016), 0.006, rot=m_rot_x(-a * 0.6))
            gx.cyl(rb, (x - 0.035, y0, z0), (x + 0.035, y0, z0), 0.014, 0.014, 6)
        out.append(n)
    return out


def build_levers() -> list[Node]:
    """Ручной тормоз: рычаг качается вокруг оси X (скрипт поднимает его при Handbrake)."""
    n = _node("handbrake_lever", "handbrake")
    n.meta["pivot"] = list(HANDBRAKE_PIVOT)
    x, y, z = HANDBRAKE_PIVOT
    a = math.radians(28.0)                        # в покое лежит почти горизонтально, ручкой назад
    d = (0.0, math.sin(a), -math.cos(a))
    L = 0.27
    tip = vadd((x, y, z), vmul(d, L))
    rod = n.part("rod", "steel")
    gx.cyl(rod, (x, y, z), tip, 0.011, 0.010, 6)
    grip = n.part("grip", "rubber")
    gx.cyl(grip, vadd((x, y, z), vmul(d, L * 0.6)), vadd(tip, vmul(d, 0.035)), 0.020, 0.018, 8)
    return [n]


def build_ceiling() -> list[Node]:
    out = []
    n = _node("ceiling_fit", "interior")
    lamp = n.part("dome", "int_roof")
    roof_y = Y_ROOF - 0.045
    gx.bbox(lamp, (0.0, roof_y - 0.012, 0.35), (0.20, 0.026, 0.12), 0.010)
    lens = n.part("lens", "chrome")
    gx.bbox(lens, (0.0, roof_y - 0.026, 0.35), (0.15, 0.008, 0.08), 0.003)
    # козырьки от солнца у лобового (оба откинуты вверх)
    for s in (1, -1):
        vis = n.part("visor", "int_fabric")
        gx.bbox(vis, (s * 0.34, 2.040, 1.470), (0.38, 0.016, 0.20), 0.007, rot=m_rot_x(math.radians(8.0)))
    # салонное зеркало на кронштейне у верхнего края лобового
    mr = n.part("mirror_back", "trim")
    gx.bbox(mr, (0.0, 1.925, 1.560), (0.24, 0.075, 0.034), 0.014)
    mg = n.part("mirror_glass", "mirror")
    pts = [(0.108, 1.892, 1.5425), (-0.108, 1.892, 1.5425), (-0.108, 1.958, 1.5425), (0.108, 1.958, 1.5425)]
    gx.add_face(mg, pts, [(0, 0), (1, 0), (1, 1), (0, 1)], outward=(0, 0, -1))
    arm = n.part("mirror_arm", "steel")
    gx.cyl(arm, (0.0, 2.060, 1.500), (0.0, 1.965, 1.555), 0.008, 0.008, 6)
    out.append(n)
    return out


def build_interior() -> list[Node]:
    """Все узлы салона (дети корня модели)."""
    out = [build_lining()]
    out += build_seats()
    out.append(build_tunnel())
    out += build_dash()
    out += build_steering()
    out += build_pedals()
    out += build_levers()
    out += build_ceiling()
    return out
