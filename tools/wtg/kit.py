"""
kit.py — типовые конструкции для ВЭУ: лестницы с обручами, ограждения,
площадки-настилы, стремянки, трапы, кабельные лотки, петли, болты.
"""
from __future__ import annotations

import math

from geom import (Node, Part, beam_between, box, cylinder, ortho_basis, quad,
                  revolve, sphere, torus_arc, tube, vadd, vcross, vlen, vmul,
                  vnorm, vsub)

# ---------------------------------------------------------------------------
#  Лестница (вертикальная), с обручем безопасности
# ---------------------------------------------------------------------------
def ladder(node: Node, mat: str, base: tuple[float, float, float],
           height: float, facing: tuple[float, float, float] = (0, 0, 1),
           width: float = 0.44, rung_step: float = 0.31, cage: bool = True,
           side_rails: bool = True, rail_r: float = 0.028,
           stile_mat: str | None = None, cage_from: float = 2.2,
           anchor_to=None, name="ladder",
           axis: tuple[float, float, float] = (0, 1, 0)):
    """Лестница: два профиля-тетивы, ступени, при желании — обруч-клетка.

    base — точка нижней ступени; facing — куда смотрит лицевая сторона
    (спина к стене); axis — вдоль тетивы (по умолчанию вертикально).
    Ось НУЖНА для конической башни: вертикальная лестница на радиусе
    основания отходит от сужающейся башни на метры и «висит в воздухе».
    """
    node.meta.setdefault("ladders", []).append({
        "base": [float(x) for x in base], "height": float(height),
        "width": float(width), "face": [float(x) for x in vnorm(facing)],
        "cage": bool(cage), "name": name,
        # низ и верх тетивы: по ним игрок лазает вдоль наклонной лестницы
        "top": [float(base[i] + vnorm(axis)[i] * height) for i in range(3)],
        "axis": [float(x) for x in vnorm(axis)]})
    p = node.part(name, mat)
    f = vnorm(facing)
    up = vnorm(axis)
    right = vnorm(vcross(up, f))
    # facing должен быть перпендикулярен оси: у наклонной лестницы
    # «вперёд» = от стены в плоскости, перпендикулярной тетиве
    f = vnorm(vcross(right, up))
    stile_mat = stile_mat or mat

    half = width * 0.5
    rt = rail_r
    # тетивы (два профиля по краям)
    for s in (-1, 1):
        x = s * half
        a = vadd(base, vmul(right, x))
        b = vadd(a, vmul(up, height))
        tube(p, [a, b], rt, sides=4, caps=False)

    # ступени — рисуем только лицевую и верхнюю грани, этого достаточно
    n = max(1, int(round(height / rung_step)))
    step = height / n
    for i in range(1, n):
        y = i * step
        a = vadd(vadd(base, vmul(up, y)), vmul(right, -half))
        b = vadd(vadd(base, vmul(up, y)), vmul(right, half))
        rung_r = 0.019
        p.add_quad(
            vadd(a, vmul(f, rung_r)), vadd(b, vmul(f, rung_r)),
            vadd(vadd(b, vmul(up, rung_r * 2)), vmul(f, rung_r)),
            vadd(vadd(a, vmul(up, rung_r * 2)), vmul(f, rung_r)),
            (0, 0), (width, 0), (width, 0.04), (0, 0.04))
        p.add_quad(
            vadd(a, vmul(f, rung_r)), vadd(b, vmul(f, rung_r)),
            vadd(b, vmul(f, -rung_r)), vadd(a, vmul(f, -rung_r)),
            (0, 0), (width, 0), (width, -0.04), (0, -0.04))

    if cage:
        cage_part = node.part(name + "_cage", mat)
        # обруч — полукольцо вокруг лестницы: в горизонтальной плоскости,
        # от тетивы к тетиве через «спину» (в сторону facing)
        cr = 0.38

        def ring_pt(t, y):
            return (vadd(vadd(vadd(base, vmul(up, y)),
                              vmul(right, math.cos(t) * cr)),
                         vmul(f, math.sin(t) * cr)))

        # продольные прутки (вдоль полукольца)
        for ang in (math.radians(25), math.radians(90), math.radians(155)):
            a0 = ring_pt(ang, cage_from)
            a1 = ring_pt(ang, height)
            tube(cage_part, [a0, a1], 0.014, sides=3, caps=False)
        # полукольца через 1.05 м
        y = cage_from
        while y <= height + 1e-4:
            pts = [ring_pt(math.pi * k / 8, y) for k in range(9)]
            tube(cage_part, pts, 0.016, sides=3, caps=False)
            y += 1.05
    return p


def ladder_horizontal(node: Node, mat: str, a, b, width=0.5, step=0.3, name="walkway_ladder"):
    """Горизонтальная/наклонная стремянка между двумя точками (трап)."""
    p = node.part(name, mat)
    d = vnorm(vsub(b, a))
    L = vlen(vsub(b, a))
    up = (0.0, 1.0, 0.0)
    if abs(d[1]) > 0.99:
        up = (0.0, 0.0, 1.0)
    side = vnorm(vcross(d, up))
    nrm = vnorm(vcross(side, d))
    for s in (-1, 1):
        o = vmul(side, s * width * 0.5)
        tube(p, [vadd(a, o), vadd(b, o)], 0.024, sides=4, caps=False)
    n = max(1, int(L / step))
    for i in range(1, n):
        t = i / n
        c = vadd(a, vmul(vsub(b, a), t))
        o0 = vmul(side, -width * 0.5)
        o1 = vmul(side, width * 0.5)
        r = 0.017
        p.add_quad(vadd(vadd(c, o0), vmul(nrm, r)), vadd(vadd(c, o1), vmul(nrm, r)),
                   vadd(vadd(vadd(c, o1), vmul(up, 0.02)), vmul(nrm, r)),
                   vadd(vadd(vadd(c, o0), vmul(up, 0.02)), vmul(nrm, r)),
                   (0, 0), (width, 0), (width, 0.03), (0, 0.03))
        p.add_quad(vadd(vadd(c, o0), vmul(nrm, r)), vadd(vadd(c, o1), vmul(nrm, r)),
                   vadd(vadd(c, o1), vmul(nrm, -r)), vadd(vadd(c, o0), vmul(nrm, -r)),
                   (0, 0), (width, 0), (width, 0.04), (0, 0.04))


# ---------------------------------------------------------------------------
#  Ограждения и поручни
# ---------------------------------------------------------------------------
def railing(node: Node, mat: str, points, height=1.1, post_step=1.4,
            post_r=0.032, rails=(0.5, 1.0), name="railing", toe_board=None):
    """Поручни по ломаной. points — [(x,y,z), ...] по уровню пола."""
    p = node.part(name, mat)
    pts = [tuple(map(float, q)) for q in points]
    # стойки
    for i in range(len(pts) - 1):
        a, b = pts[i], pts[i + 1]
        L = vlen(vsub(b, a))
        cnt = max(1, int(round(L / post_step)))
        for k in range(cnt + 1):
            if i > 0 and k == 0:
                continue
            t = k / cnt
            q = vadd(a, vmul(vsub(b, a), t))
            tube(p, [q, vadd(q, (0, height, 0))], post_r, sides=4, caps=False)
    # поручни
    for h in rails:
        for i in range(len(pts) - 1):
            a = vadd(pts[i], (0, height * h, 0))
            b = vadd(pts[i + 1], (0, height * h, 0))
            tube(p, [a, b], 0.026 if h >= 1.0 else 0.02, sides=4, caps=False)
    if toe_board:
        tp = node.part(name + "_toe", toe_board)
        for i in range(len(pts) - 1):
            a, b = pts[i], pts[i + 1]
            d = vsub(b, a)
            nrm = vnorm(vcross((0, 1, 0), d))
            for s in (1, -1):
                pass
            quad(tp, vadd(vadd(a, vmul(nrm, 0.0)), (0, 0.0, 0)),
                 vadd(vadd(b, vmul(nrm, 0.0)), (0, 0.0, 0)),
                 vadd(vadd(b, vmul(nrm, 0.0)), (0, 0.10, 0)),
                 vadd(vadd(a, vmul(nrm, 0.0)), (0, 0.10, 0)))
    return p


def platform(node: Node, mat_deck: str, center, size, thickness=0.07,
             mat_frame: str | None = None, name="platform", holes=None):
    """Настил-площадка (решетчатый) с рамкой по периметру."""
    p = node.part(name, mat_deck)
    cx, cy, cz = center
    w, d = size
    # верх настила
    a = (cx - w / 2, cy, cz - d / 2)
    b = (cx + w / 2, cy, cz - d / 2)
    c = (cx + w / 2, cy, cz + d / 2)
    e = (cx - w / 2, cy, cz + d / 2)
    p.add_quad(a, b, c, e, (0, 0), (w, 0), (w, d), (0, d))
    # низ
    p.add_quad(a, e, c, b, (0, 0), (d, 0), (d, w), (0, w))
    # борта
    for (p0, p1) in ((a, b), (b, c), (c, e), (e, a)):
        q0 = (p0[0], p0[1] - thickness, p0[2])
        q1 = (p1[0], p1[1] - thickness, p1[2])
        p.add_quad(p0, p1, q1, q0, (0, 0), (1, 0), (1, 0.08), (0, 0.08))
    if mat_frame:
        fp = node.part(name + "_frame", mat_frame)
        for (p0, p1) in ((a, b), (b, c), (c, e), (e, a)):
            beam_between(fp, (p0[0], cy - thickness - 0.04, p0[2]),
                         (p1[0], cy - thickness - 0.04, p1[2]), 0.09, 0.11)
    if holes:
        for (hx, hz, hw, hd) in holes:
            pass
    return p


def stairs(node: Node, mat: str, base, width, steps: int, rise: float, run: float,
           direction=(0, 0, 1), name="stairs", mat_frame=None):
    """Прямой марш: ступени + тетивы."""
    p = node.part(name, mat)
    d = vnorm(direction)
    right = vnorm(vcross((0, 1, 0), d))
    for i in range(steps):
        y = base[1] + (i + 1) * rise
        z = base[2] + i * run
        c = (base[0], y - rise * 0.5, z + run * 0.5)
        size = (width if abs(right[0]) > 0.5 else run * 1.05,
                rise * 0.28,
                run * 1.05 if abs(right[0]) > 0.5 else width)
        box(p, c, size, uv_scale=1.0)
        # подступенок
        if i > 0:
            box(p, (base[0], y - rise * 0.85, z + 0.02),
                (width if abs(right[0]) > 0.5 else 0.05, rise * 0.7,
                 run * 0.1 if abs(right[0]) > 0.5 else width), skip="")
    if mat_frame:
        fp = node.part(name + "_stringer", mat_frame)
        L = math.hypot(steps * rise, steps * run)
        for s in (-1, 1):
            o = vmul(right, s * width * 0.5)
            a = vadd(vadd(base, o), (0, 0, 0))
            b = vadd(vadd(base, o), (0, steps * rise, steps * run))
            beam_between(fp, vadd(a, (0, -0.05, 0)), vadd(b, (0, -0.02, 0)), 0.08, 0.16)


def cable_tray(node: Node, mat: str, points, width=0.30, name="tray", mat_cable="rubber"):
    """Кабельный лоток с пучком кабелей."""
    p = node.part(name, mat)
    cp = node.part(name + "_cables", mat_cable)
    pts = [tuple(map(float, q)) for q in points]
    for i in range(len(pts) - 1):
        a, b = pts[i], pts[i + 1]
        d = vnorm(vsub(b, a))
        up = (0.0, 1.0, 0.0)
        side = vnorm(vcross(d, up))
        nrm = vnorm(vcross(side, d))
        # дно лотка
        for s in (-1, 1):
            o = vmul(side, s * width * 0.5)
            quad(p, vadd(a, vadd(o, vmul(nrm, -0.03))), vadd(b, vadd(o, vmul(nrm, -0.03))),
                 vadd(b, vadd(o, vmul(nrm, 0.03))), vadd(a, vadd(o, vmul(nrm, 0.03))))
        # борта
        for s in (-1, 1):
            o = vmul(side, s * width * 0.5)
            quad(p, vadd(a, o), vadd(b, o),
                 vadd(b, vadd(o, vmul(nrm, 0.09))), vadd(a, vadd(o, vmul(nrm, 0.09))))
        # кабели
        for j, off in enumerate((-0.09, 0.0, 0.09)):
            o = vmul(side, off)
            tube(cp, [vadd(a, vadd(o, vmul(nrm, 0.03))),
                      vadd(b, vadd(o, vmul(nrm, 0.03)))], 0.021, sides=4, caps=False)


def door(node: Node, mat_leaf: str, mat_frame: str, center, size, normal=(0, 0, 1),
         name="door", hinge_left=True, handle=True, sign_mat=None):
    """Створка двери как отдельный узел (для анимации) + неподвижная рама.

    Геометрия в МИРОВЫХ осях узла-родителя: створка всегда стоит ровно в
    проёме, а узел-шарнир смещается к краю и ставится в нужную плоскость.

    Раньше створка была смещена: узел ставился в центр ШАРНИРА, а сама
    створка — в (w/2, 0, 0), т.е. по мировой оси X. Для двери с нормалью ±Z
    это совпадало, а вот центр проёма оказывался сдвинут на пол-ширины
    вправо от оси башни — отсюда «дверь смещена вправо».
    """
    from geom import m_translate, m_mul, m_rot_y
    w, h = size
    n = vnorm(normal)
    up = (0.0, 1.0, 0.0)
    # правая ось проёма В КАРТИНКЕ (смотрим снаружи на нормаль)
    right = vnorm(vcross(n, up)) if abs(n[1]) < 0.9 else (1.0, 0.0, 0.0)
    # ось створки в мировых координатах: вдоль проёма
    side = right if abs(right[1]) < 0.9 else (1.0, 0.0, 0.0)

    # Профили и створка ориентированы ПО ПЛОСКОСТИ грани, а не по осям мира.
    rot = m_rot_y(math.atan2(n[0], n[2]))
    fp = node.part(name + "_frame", mat_frame)
    t = 0.08
    # боковые стойки рамы
    for s_sign in (-1, 1):
        c = vadd(center, vmul(side, s_sign * (w * 0.5 + t * 0.5)))
        box(fp, c, (t, h + t * 2, 0.1), rot=rot)
    box(fp, vadd(center, (0, h * 0.5 + t * 0.5, 0)), (w + t * 2, t, 0.1), rot=rot)
    box(fp, vadd(center, (0, -h * 0.5, 0)), (w + t * 2, 0.06, 0.14), rot=rot)

    # узел-шарнир: середина створки (у края проёма), в плоскости двери
    hinge_side = -1.0 if hinge_left else 1.0
    hinge_pos = vadd(center, vmul(side, hinge_side * w * 0.5))
    hinge_pos = vadd(hinge_pos, vmul(n, 0.03))
    dn = node.add(name, m_translate(*hinge_pos))
    dn.meta = {"role": "door", "open_angle": 95.0, "axis": "y",
               "sign": 1 if hinge_left else -1}

    # створка стоит в ПРОЁМЕ: от шарнира до середины проёма (-hinge_side*w/2)
    leaf_c = vmul(side, -hinge_side * w * 0.5)
    lp = dn.part(name + "_leaf", mat_leaf)
    box(lp, leaf_c, (w, h, 0.05), rot=rot)

    # ручка — у противоположного края створки
    if handle:
        hp = dn.part(name + "_handle", "steel_dark")
        hc = vadd(vmul(side, -hinge_side * (w - 0.10)), vmul(n, 0.05))
        hc = vadd(hc, (0.0, -h * 0.05, 0.0))
        cylinder(hp, hc, n, 0.03, 0.022, 0.10, 6)

    # табличка по центру створки
    if sign_mat:
        sp = dn.part(name + "_sign", sign_mat)
        c0 = vadd(leaf_c, vmul(n, 0.032))
        # UV строго 0..1: текстура таблички должна лечь ЦЕЛИКОМ, без обрезки
        # (quad() считает UV в метрах и при metresPerTile=1 показывал кусок)
        sp.add_quad(vadd(c0, vadd(vmul(side, -0.10), (0, 0.15, 0))),
                    vadd(c0, vadd(vmul(side, 0.10), (0, 0.15, 0))),
                    vadd(c0, vadd(vmul(side, 0.10), (0, -0.13, 0))),
                    vadd(c0, vadd(vmul(side, -0.10), (0, -0.13, 0))),
                    (0, 0), (1, 0), (1, 1), (0, 1))
    return dn


def hatch(node: Node, mat: str, center, size, name="hatch", normal=(0, 0, 1)):
    """Люк/крышка как отдельный узел с петлёй по краю."""
    from geom import m_translate
    w, h = size
    dn = node.add(name)
    dn.transform = m_translate(center[0], center[1], center[2])
    dn.meta = {"role": "hinge", "open_angle": 80.0, "axis": "x"}
    p = dn.part(name + "_leaf", mat)
    box(p, (0, 0, 0), (w, 0.05, h), uv_scale=1.0)
    # ручка
    cylinder(dn.part(name + "_handle", "steel_dark"), (w * 0.3, 0.04, -h * 0.35),
             (0, 1, 0), 0.02, 0.02, 0.1, 6)
    return dn


def floodlight(node: Node, center, direction=(0, -1, 0), name="floodlight"):
    """Прожектор на кронштейне: корпус, стекло, козырёк."""
    n = vnorm(direction)
    p = node.part(name, "galv_fine")
    box(p, center, (0.30, 0.24, 0.20))
    gp = node.part(name + "_glass", "glass")
    c = vadd(center, vmul(n, 0.11))
    # наклонная площадка стекла
    from geom import disc
    disc(gp, c, n, 0.11, 8)
    box(node.part(name + "_hood", "galv_fine"), vadd(center, vadd(vmul(n, 0.10), (0, 0.12, 0))),
        (0.34, 0.06, 0.26))


def aviation_light(node: Node, center, name="avlight", mat="paint_red"):
    p = node.part(name, mat)
    sphere(p, center, 0.11, rings=4, segments=6)
    base = node.part(name + "_base", "steel_dark")
    cylinder(base, vadd(center, (0, -0.10, 0)), (0, 1, 0), 0.07, 0.09, 0.10, 6)
    return p


def anemometer(node: Node, center, name="anemometer", height=0.55):
    """Анемометр с вращающимися чашками (отдельный узел)."""
    from geom import m_translate
    p = node.part(name, "galv_fine")
    tube(p, [center, vadd(center, (0, height, 0))], 0.028, sides=4, caps=False)
    rot = node.add(name + "_rotor")
    rot.transform = m_translate(center[0], center[1] + height, center[2])
    rot.meta = {"role": "spin", "axis": "y", "speed": 40.0}
    rp = rot.part(name + "_cups", "galv_fine")
    for i in range(3):
        a = 2 * math.pi * i / 3
        arm = (math.cos(a) * 0.16, 0.0, math.sin(a) * 0.16)
        tube(rp, [(0, 0, 0), arm], 0.012, sides=3, caps=False)
        c = (arm[0] * 1.25, 0.0, arm[2] * 1.25)
        sphere(rp, c, 0.055, rings=3, segments=5, scale=(1, 0.55, 1))
    return rot


def wind_vane(node: Node, center, name="vane", height=0.75):
    """Флюгер: вращающаяся стрелка."""
    from geom import m_translate
    p = node.part(name, "galv_fine")
    tube(p, [center, vadd(center, (0, height, 0))], 0.024, sides=4, caps=False)
    rot = node.add(name + "_rotor")
    rot.transform = m_translate(*vadd(center, (0, height, 0)))
    rot.meta = {"role": "spin", "axis": "y", "speed": -18.0}
    rp = rot.part(name + "_arrow", "galv_fine")
    quad(rp, (0.30, 0.0, 0), (-0.30, 0.0, 0), (-0.30, 0.0, 0.03), (0.30, 0.0, 0.03))
    quad(rp, (0.30, 0.0, 0), (0.30, 0.0, 0.03), (-0.30, 0.0, 0.03), (-0.30, 0.0, 0))
    box(rp, (-0.22, 0.0, 0), (0.18, 0.02, 0.06))
    box(rp, (0.28, 0.0, 0), (0.10, 0.02, 0.10))
    return rot


def bolts_flange(node: Node, center, axis, r, n, mat="steel_dark", bolt=0.028):
    from geom import bolt_ring
    p = node.part("bolts", mat)
    bolt_ring(p, center, axis, r, n, bolt, 0.05, 5)


def annular_deck(node: Node, mat_deck: str, y: float, r_in: float, r_out: float,
                 segments: int = 12, thickness: float = 0.08,
                 r_gap: tuple = None, name="annular_deck"):
    """Круглая площадка-кольцо вокруг башни с проёмом под лестницу."""
    from geom import m_apply
    p = node.part(name, mat_deck)
    for i in range(segments):
        a0 = 2 * math.pi * i / segments
        a1 = 2 * math.pi * (i + 1) / segments
        if r_gap is not None:
            am = (a0 + a1) * 0.5
            g0, g1 = r_gap
            while am < g0:
                am += 2 * math.pi
            if g0 <= (am % (2 * math.pi)) <= g1:
                continue
        for (rr, yy, flip) in ((None, y, False), (None, y - thickness, True)):
            pass
        A = (math.cos(a0) * r_in, y, math.sin(a0) * r_in)
        B = (math.cos(a0) * r_out, y, math.sin(a0) * r_out)
        C = (math.cos(a1) * r_out, y, math.sin(a1) * r_out)
        D = (math.cos(a1) * r_in, y, math.sin(a1) * r_in)
        u = (r_out - r_in)
        # Порядок вершин даёт нормаль ВВЕРХ: по настилу можно ходить,
        # а односторонний MeshCollider ловит падение сверху.
        p.add_quad(D, C, B, A, (0, r_out * (a1 - a0)), (u, r_out * (a1 - a0)), (u, 0), (0, 0))
        # борт
        A2 = (A[0], y - thickness, A[2])
        B2 = (B[0], y - thickness, B[2])
        C2 = (C[0], y - thickness, C[2])
        D2 = (D[0], y - thickness, D[2])
        p.add_quad(B, C, C2, B2, (0, 0), (1, 0), (1, 0.1), (0, 0.1))
        p.add_quad(A2, B2, B, A, (0, 0), (1, 0), (1, 0.1), (0, 0.1))
        p.add_quad(D, C, C2, D2, (0, 0), (1, 0), (1, 0.1), (0, 0.1))
    return p


def annular_railing(node: Node, mat: str, y: float, radius: float, segments: int = 12,
                    height: float = 1.05, gap: tuple = None, name="annular_rail"):
    """Ограждение по кругу с проёмом (для выхода с лестницы)."""
    p = node.part(name, mat)
    for i in range(segments):
        a0 = 2 * math.pi * i / segments
        a1 = 2 * math.pi * (i + 1) / segments
        am = (a0 + a1) * 0.5
        if gap is not None:
            g = am % (2 * math.pi)
            if gap[0] <= g <= gap[1]:
                continue
        for aa in (a0, a1):
            base = (math.cos(aa) * radius, y, math.sin(aa) * radius)
            tube(p, [base, vadd(base, (0, height, 0))], 0.03, sides=4, caps=False)
        for hh in (height, height * 0.5):
            p0 = (math.cos(a0) * radius, y + hh, math.sin(a0) * radius)
            p1 = (math.cos(a1) * radius, y + hh, math.sin(a1) * radius)
            tube(p, [p0, p1], 0.024, sides=4, caps=False)
    return p
