"""
gx.py — примитивы «буханки» с ПРАВИЛЬНОЙ ориентацией нормалей.

Почему свой модуль. geom.box из генератора ВЭУ строит грани вывернутыми
внутрь (нормаль по обходу смотрит в центр). В превью ВЭУ это не видно —
там берётся |нормаль·свет|, — но в Unity такие грани освещаются наоборот и
отсекаются как задние. Здесь любая грань проходит через add_face: нормаль
считается по Ньюэллу и разворачивается наружу относительно подсказки
«outward» (вектор или функция от центра грани).

Все примитивы возвращают геометрию в Part (verts/faces/uv_faces) — тот же
формат, что у остального генератора, поэтому экспортёр COLLADA и растеризатор
работают без изменений.
"""
from __future__ import annotations

import math
from typing import Callable, Sequence

from geom import (Node, Part, Vec3, m_apply_dir, m_compose, ortho_basis, vadd,
                  vcross, vdot, vlen, vmul, vnorm, vsub)

EPS = 1e-9


# --------------------------------------------------------------------------
#  Грани
# --------------------------------------------------------------------------
def newell(pts: Sequence[Vec3]) -> Vec3:
    nx = ny = nz = 0.0
    n = len(pts)
    for i in range(n):
        x0, y0, z0 = pts[i]
        x1, y1, z1 = pts[(i + 1) % n]
        nx += (y0 - y1) * (z0 + z1)
        ny += (z0 - z1) * (x0 + x1)
        nz += (x0 - x1) * (y0 + y1)
    return (nx, ny, nz)


def centroid(pts: Sequence[Vec3]) -> Vec3:
    k = 1.0 / len(pts)
    return (sum(p[0] for p in pts) * k, sum(p[1] for p in pts) * k,
            sum(p[2] for p in pts) * k)


def planar_uv(p: Vec3, n: Vec3, scale: float = 1.0):
    """UV в метрах: проекция вдоль доминирующей оси нормали."""
    ax = max(range(3), key=lambda i: abs(n[i]))
    if ax == 0:
        return (p[2] * scale, p[1] * scale)
    if ax == 1:
        return (p[0] * scale, p[2] * scale)
    return (p[0] * scale, p[1] * scale)


def fan_start(pts: Sequence[Vec3], nn: Vec3, sin_min: float = 1e-6):
    """С какой вершины начинать полигон, чтобы веер триангуляции был верным.

    Экспортёр COLLADA (tools/wtg/collada.py) берёт нормаль ВСЕЙ грани по её
    первым трём вершинам. Если они лежат на одной прямой (у «пятиугольника»
    окна три точки верхней кромки, у лобовой панели — прямой участок контура),
    нормаль выходит нулевой у каждой вершины грани: Unity и Three.js освещают
    такую грань как чёрную. Растеризатор превью нормали вершин не читает, поэтому
    там дефект не виден.

    Возвращает индекс первой подходящей вершины (0 — порядок уже годится, тогда
    грань остаётся как была) или None, если веером полигон не разбить (вогнутый).
    Подходит вершина, если первый треугольник не вырожден и ни один треугольник
    веера не вывернут относительно нормали полигона.
    """
    m = len(pts)
    for s in range(m):
        q = [pts[(s + i) % m] for i in range(m)]
        a, b = vsub(q[1], q[0]), vsub(q[2], q[0])
        if vlen(vcross(a, b)) < sin_min * vlen(a) * vlen(b):
            continue
        if all(vdot(vcross(vsub(q[k], q[0]), vsub(q[k + 1], q[0])), nn) > -EPS
               for k in range(1, m - 1)):
            return s
    return None


def dedupe(pts, uvs, tol=1e-7):
    """Убрать подряд идущие совпадающие точки (вырожденные рёбра)."""
    op, ou = [], []
    for p, u in zip(pts, uvs):
        if op and vlen(vsub(p, op[-1])) < tol:
            continue
        op.append(p)
        ou.append(u)
    while len(op) > 1 and vlen(vsub(op[0], op[-1])) < tol:
        op.pop()
        ou.pop()
    return op, ou


def add_face(part: Part, pts: Sequence[Vec3], uvs=None, outward=None,
             uv_scale: float = 1.0, uvfn: Callable | None = None):
    """Добавить многоугольник; нормаль — наружу относительно outward."""
    pts = [tuple(p) for p in pts]
    n = newell(pts)
    if vlen(n) < 1e-10:
        return False
    if outward is not None:
        o = outward(centroid(pts)) if callable(outward) else outward
        if vdot(n, o) < 0:
            pts.reverse()
            if uvs is not None:
                uvs = list(uvs)[::-1]
            n = (-n[0], -n[1], -n[2])
    nn = vnorm(n)
    if uvs is None:
        if uvfn is not None:
            uvs = [uvfn(p, nn) for p in pts]
        else:
            uvs = [planar_uv(p, nn, uv_scale) for p in pts]
    pts, uvs = dedupe(pts, list(uvs))
    if len(pts) < 3:
        return False
    st = fan_start(pts, nn)
    if st is None:
        raise ValueError(f"{part.name}: полигон из {len(pts)} вершин нельзя разбить веером "
                         f"(вогнутый или вырожденный) — разбей его на части")
    if st:
        pts, uvs = pts[st:] + pts[:st], uvs[st:] + uvs[:st]
    part.add_poly(pts, uvs)
    return True


# --------------------------------------------------------------------------
#  Боксы
# --------------------------------------------------------------------------
def box(part: Part, center: Vec3, size: Vec3, uv_scale: float = 1.0,
        skip: str = "", rot=None):
    """Ориентированный по осям бокс. skip: 'x' = грань −X, 'X' = +X, y/Y, z/Z.
    rot — матрица 4x4 (только поворот), применяется вокруг center."""
    hx, hy, hz = (s * 0.5 for s in size)
    spec = [
        ("X", (1, 0, 0), [(hx, -hy, -hz), (hx, hy, -hz), (hx, hy, hz), (hx, -hy, hz)]),
        ("x", (-1, 0, 0), [(-hx, -hy, hz), (-hx, hy, hz), (-hx, hy, -hz), (-hx, -hy, -hz)]),
        ("Y", (0, 1, 0), [(-hx, hy, -hz), (-hx, hy, hz), (hx, hy, hz), (hx, hy, -hz)]),
        ("y", (0, -1, 0), [(-hx, -hy, hz), (-hx, -hy, -hz), (hx, -hy, -hz), (hx, -hy, hz)]),
        ("Z", (0, 0, 1), [(hx, -hy, hz), (hx, hy, hz), (-hx, hy, hz), (-hx, -hy, hz)]),
        ("z", (0, 0, -1), [(-hx, -hy, -hz), (-hx, hy, -hz), (hx, hy, -hz), (hx, -hy, -hz)]),
    ]
    for key, nrm, loc in spec:
        if key in skip:
            continue
        uvs = [planar_uv(p, nrm, uv_scale) for p in loc]
        if rot is not None:
            pts = [vadd(center, m_apply_dir(rot, p)) for p in loc]
        else:
            pts = [vadd(center, p) for p in loc]
        part.add_poly(pts, uvs)


def bbox(part: Part, center: Vec3, size: Vec3, bevel: float, rot=None,
         uv_scale: float = 1.0, skip: str = ""):
    """Бокс со срезанными (фаска) рёбрами: мягкие «игрушечные» формы."""
    hx, hy, hz = (s * 0.5 for s in size)
    b = min(bevel, hx, hy, hz) * 0.98

    def vx(sx, sy, sz):
        return (sx * hx, sy * (hy - b), sz * (hz - b))

    def vy(sx, sy, sz):
        return (sx * (hx - b), sy * hy, sz * (hz - b))

    def vz(sx, sy, sz):
        return (sx * (hx - b), sy * (hy - b), sz * hz)

    def put(loc, hint):
        if rot is not None:
            h = m_apply_dir(rot, hint)
            pts = [vadd(center, m_apply_dir(rot, p)) for p in loc]
        else:
            h = hint
            pts = [vadd(center, p) for p in loc]
        nn = vnorm(newell(loc))
        uvs = [planar_uv(p, nn, uv_scale) for p in loc]
        # ориентацию проверяем по локальным данным, затем применяем поворот
        if vdot(newell(loc), hint) < 0:
            pts.reverse()
            uvs.reverse()
        part.add_poly(pts, uvs)

    S = (-1, 1)
    for sx in S:
        if ("X" if sx > 0 else "x") not in skip:
            put([vx(sx, -1, -1), vx(sx, 1, -1), vx(sx, 1, 1), vx(sx, -1, 1)], (sx, 0, 0))
    for sy in S:
        if ("Y" if sy > 0 else "y") not in skip:
            put([vy(-1, sy, -1), vy(1, sy, -1), vy(1, sy, 1), vy(-1, sy, 1)], (0, sy, 0))
    for sz in S:
        if ("Z" if sz > 0 else "z") not in skip:
            put([vz(-1, -1, sz), vz(1, -1, sz), vz(1, 1, sz), vz(-1, 1, sz)], (0, 0, sz))
    for sy in S:
        for sz in S:
            put([vy(-1, sy, sz), vy(1, sy, sz), vz(1, sy, sz), vz(-1, sy, sz)], (0, sy, sz))
    for sx in S:
        for sz in S:
            put([vx(sx, -1, sz), vx(sx, 1, sz), vz(sx, 1, sz), vz(sx, -1, sz)], (sx, 0, sz))
    for sx in S:
        for sy in S:
            put([vx(sx, sy, -1), vx(sx, sy, 1), vy(sx, sy, 1), vy(sx, sy, -1)], (sx, sy, 0))
    for sx in S:
        for sy in S:
            for sz in S:
                put([vx(sx, sy, sz), vy(sx, sy, sz), vz(sx, sy, sz)], (sx, sy, sz))


# --------------------------------------------------------------------------
#  Тела вращения и трубы
# --------------------------------------------------------------------------
def lathe(part: Part, origin: Vec3, axis: Vec3, profile: Sequence[tuple],
          segments: int = 20, uv: str = "cyl", polar_r: float = 0.5,
          uv_scale: float = 1.0, center: Vec3 | None = None,
          outward: Callable | None = None, angle0: float = 0.0):
    """Тело вращения вокруг оси axis, проходящей через origin.

    profile — [(t, r)]: t вдоль оси, r радиус. center — «внутренняя» точка
    для ориентации граней наружу (по умолчанию origin).
    uv: 'cyl' (u — длина дуги, v — длина профиля) | 'polar' (диск, центр
    текстуры = центр диска; polar_r — радиус в метрах для (0.5, 0.5)·mpt).
    """
    n = vnorm(axis)
    ta, ba = ortho_basis(n)
    seg = max(3, segments)
    ctr = center if center is not None else origin
    path = [0.0]
    for (t0, r0), (t1, r1) in zip(profile, profile[1:]):
        path.append(path[-1] + math.hypot(t1 - t0, r1 - r0))

    def pt(t, r, a):
        rad = vadd(vmul(ta, math.cos(a)), vmul(ba, math.sin(a)))
        return vadd(vadd(origin, vmul(n, t)), vmul(rad, r))

    for k in range(len(profile) - 1):
        (t0, r0), (t1, r1) = profile[k], profile[k + 1]
        for i in range(seg):
            a0 = angle0 + 2 * math.pi * i / seg
            a1 = angle0 + 2 * math.pi * (i + 1) / seg
            pts = [pt(t0, r0, a0), pt(t0, r0, a1), pt(t1, r1, a1), pt(t1, r1, a0)]
            if uv == "polar":
                uvs = [(polar_r + r * math.cos(a), polar_r + r * math.sin(a))
                       for (r, a) in ((r0, a0), (r0, a1), (r1, a1), (r1, a0))]
                uvs = [(u * uv_scale, v * uv_scale) for u, v in uvs]
            else:
                uvs = [(a0 * r0 * uv_scale, path[k] * uv_scale),
                       (a1 * r0 * uv_scale, path[k] * uv_scale),
                       (a1 * r1 * uv_scale, path[k + 1] * uv_scale),
                       (a0 * r1 * uv_scale, path[k + 1] * uv_scale)]
            add_face(part, pts, uvs, outward=(outward or (lambda c: vsub(c, ctr))))


def disc_face(part: Part, center: Vec3, normal: Vec3, radius: float,
              segments: int = 16, uv: str = "polar", polar_r: float | None = None,
              uv_scale: float = 1.0, start: float = 0.0):
    """Плоский диск, нормаль наружу вдоль normal (веер)."""
    n = vnorm(normal)
    ta, ba = ortho_basis(n)
    pr = polar_r if polar_r is not None else radius
    for i in range(segments):
        a0 = start + 2 * math.pi * i / segments
        a1 = start + 2 * math.pi * (i + 1) / segments
        p0 = vadd(center, vadd(vmul(ta, math.cos(a0) * radius), vmul(ba, math.sin(a0) * radius)))
        p1 = vadd(center, vadd(vmul(ta, math.cos(a1) * radius), vmul(ba, math.sin(a1) * radius)))
        uvs = [(pr * uv_scale, pr * uv_scale),
               ((pr + radius * math.cos(a0)) * uv_scale, (pr + radius * math.sin(a0)) * uv_scale),
               ((pr + radius * math.cos(a1)) * uv_scale, (pr + radius * math.sin(a1)) * uv_scale)]
        add_face(part, [center, p0, p1], uvs, outward=n)


def cyl(part: Part, a: Vec3, b: Vec3, r0: float, r1: float | None = None,
        segments: int = 12, caps: bool = True, uv_scale: float = 1.0):
    """Цилиндр/конус от точки a до точки b (радиусы r0 у a и r1 у b)."""
    r1 = r0 if r1 is None else r1
    axis = vsub(b, a)
    L = vlen(axis)
    if L < EPS:
        return
    mid = vmul(vadd(a, b), 0.5)
    lathe(part, a, axis, [(0.0, r0), (L, r1)], segments=segments, uv="cyl",
          uv_scale=uv_scale, center=mid)
    if caps:
        n = vnorm(axis)
        if r0 > 0:
            disc_face(part, a, vmul(n, -1), r0, segments, uv_scale=uv_scale)
        if r1 > 0:
            disc_face(part, b, n, r1, segments, uv_scale=uv_scale)


def pipe(part: Part, pts: Sequence[Vec3], radius: float, sides: int = 8,
         caps: bool = True, uv_scale: float = 1.0):
    """Труба вдоль ломаной (выхлоп, тяги): кольца в плоскостях-биссектрисах."""
    pts = [tuple(p) for p in pts]
    if len(pts) < 2:
        return
    rings = []
    for i, p in enumerate(pts):
        if i == 0:
            t = vnorm(vsub(pts[1], pts[0]))
        elif i == len(pts) - 1:
            t = vnorm(vsub(pts[-1], pts[-2]))
        else:
            t = vnorm(vadd(vnorm(vsub(pts[i], pts[i - 1])), vnorm(vsub(pts[i + 1], pts[i]))))
        ta, ba = ortho_basis(t)
        ring = []
        for k in range(sides):
            a = 2 * math.pi * k / sides
            ring.append(vadd(p, vadd(vmul(ta, math.cos(a) * radius), vmul(ba, math.sin(a) * radius))))
        rings.append((p, ring))
    dist = 0.0
    for i in range(len(rings) - 1):
        (p0, r0), (p1, r1) = rings[i], rings[i + 1]
        d0, d1 = dist, dist + vlen(vsub(p1, p0))
        for k in range(sides):
            k2 = (k + 1) % sides
            quad = [r0[k], r0[k2], r1[k2], r1[k]]
            c = centroid(quad)
            mid = vmul(vadd(p0, p1), 0.5)
            add_face(part, quad,
                     [(k / sides * 2 * math.pi * radius * uv_scale, d0 * uv_scale),
                      ((k + 1) / sides * 2 * math.pi * radius * uv_scale, d0 * uv_scale),
                      ((k + 1) / sides * 2 * math.pi * radius * uv_scale, d1 * uv_scale),
                      (k / sides * 2 * math.pi * radius * uv_scale, d1 * uv_scale)],
                     outward=lambda c, m=mid: vsub(c, m))
        dist = d1
    if caps:
        for idx, sgn in ((0, -1), (len(rings) - 1, 1)):
            p, ring = rings[idx]
            ax = vsub(pts[1], pts[0]) if idx == 0 else vsub(pts[-1], pts[-2])
            n = vmul(vnorm(ax), sgn)
            add_face(part, ring, None, outward=n, uv_scale=uv_scale)


# --------------------------------------------------------------------------
#  Накладные панели (двери и т. п.) на плоскости x = ±X
# --------------------------------------------------------------------------
def region_slab(part: Part, plane_x, side: int, z0: float, z1: float,
                bottom: Callable, top: Callable, nst: int, thick: float,
                bevel: float, uvfn: Callable, extra_z: Sequence[float] = (),
                ny: int = 1):
    """Накладка между кривыми bottom(z) и top(z) на борту side·plane_x.

    plane_x — число (плоский борт) или функция (y, z) -> полуширина поверхности
    (борт-«бочка»). Лицевая поверхность поднята на thick наружу и обрамлена
    фаской bevel; ny — число рядов по высоте (на кривом борту ряды держат
    накладку на поверхности). uvfn(x, y, z) -> (u, v). Задняя грань не строится.
    """
    xf = plane_x if callable(plane_x) else (lambda y, z, _p=plane_x: _p)
    zs = sorted(set([z0 + (z1 - z0) * k / nst for k in range(nst + 1)] +
                    [z for z in extra_z if z0 <= z <= z1]))
    m = len(zs)
    L = z1 - z0
    sc = (L - 2 * bevel) / L
    sx = float(side)
    hint = (sx, 0.0, 0.0)

    def zi(z):
        return z0 + bevel + (z - z0) * sc

    def y_out(j, k):
        b, t = bottom(zs[j]), top(zs[j])
        return b + (t - b) * k / ny

    def y_in(j, k):
        b, t = bottom(zs[j]), top(zs[j])
        return b + bevel + (t - b - 2 * bevel) * k / ny

    def P_out(j, k):
        y, z = y_out(j, k), zs[j]
        return (side * xf(y, z), y, z)

    def P_in(j, k):
        y, z = y_in(j, k), zi(zs[j])
        return (side * (xf(y, z) + thick), y, z)

    ring = [(j, 0) for j in range(m)]
    ring += [(m - 1, k) for k in range(1, ny)]
    ring += [(j, ny) for j in range(m - 1, -1, -1)]
    ring += [(0, k) for k in range(ny - 1, 0, -1)]
    outer = [P_out(j, k) for j, k in ring]
    inner = [P_in(j, k) for j, k in ring]

    def face(pts):
        add_face(part, pts, [uvfn(*p) for p in pts], outward=hint)

    for j in range(m - 1):                        # лицевая поверхность
        for k in range(ny):
            face([P_in(j, k), P_in(j + 1, k), P_in(j + 1, k + 1), P_in(j, k + 1)])
    n = len(ring)
    for i in range(n):                            # фаска
        i2 = (i + 1) % n
        face([outer[i], outer[i2], inner[i2], inner[i]])


def plane_slab(part: Part, outline: Sequence[tuple], z: float, facing: int,
               thick: float, bevel: float, uvfn: Callable):
    """Накладка на плоскость z = const: outline — выпуклый контур [(x, y)].

    facing = +1/−1 — куда смотрит лицевая сторона (нос / корма). Лицевая грань
    поднята на thick и обрамлена фаской bevel (вершины сдвигаются к центру)."""
    cx = sum(p[0] for p in outline) / len(outline)
    cy = sum(p[1] for p in outline) / len(outline)
    inner = []
    for x, y in outline:
        dx, dy = cx - x, cy - y
        d = math.hypot(dx, dy) or 1.0
        inner.append((x + dx / d * bevel, y + dy / d * bevel))
    O = [(x, y, z) for x, y in outline]
    I = [(x, y, z + facing * thick) for x, y in inner]
    add_face(part, I, [uvfn(*p) for p in I], outward=(0.0, 0.0, float(facing)))
    n = len(outline)
    for i in range(n):
        j = (i + 1) % n
        pts = [O[i], O[j], I[j], I[i]]
        mx = 0.5 * (outline[i][0] + outline[j][0]) - cx
        my = 0.5 * (outline[i][1] + outline[j][1]) - cy
        add_face(part, pts, [uvfn(*p) for p in pts], outward=(mx, my, 0.6 * facing))


def rounded_rect(x0: float, y0: float, x1: float, y1: float, r: float, n: int = 2):
    """Контур скруглённого прямоугольника [(x, y)] против часовой стрелки."""
    pts = []
    for (cx, cy, a0) in ((x1 - r, y0 + r, -90), (x1 - r, y1 - r, 0),
                         (x0 + r, y1 - r, 90), (x0 + r, y0 + r, 180)):
        for k in range(n + 1):
            a = math.radians(a0 + 90.0 * k / n)
            pts.append((cx + r * math.cos(a), cy + r * math.sin(a)))
    return pts


def ring_frame(part: Part, outer: Sequence[Vec3], inner: Sequence[Vec3],
               outward: Vec3, thick: float, bevel_f: float = 0.3,
               reveal: float = 0.0, uvfn: Callable | None = None,
               uv_scale: float = 1.0):
    """Рамка между двумя четырёхугольниками (outer охватывает inner).

    outer/inner лежат в одной плоскости. Рамка приподнята на thick по
    outward; внешняя кромка скошена; reveal > 0 — «внутренняя стенка» (откос
    проёма), уходящая внутрь на reveal.
    """
    nrm = vnorm(outward)
    up = vmul(nrm, thick)
    n = len(outer)
    oi = [vadd(vadd(o, vmul(vsub(i, o), bevel_f)), up) for o, i in zip(outer, inner)]
    ii = [vadd(i, up) for i in inner]
    ideep = [vsub(i, vmul(nrm, reveal)) for i in inner]

    def face(pts):
        add_face(part, pts, None if uvfn is None else [uvfn(p) for p in pts],
                 outward=outward, uv_scale=uv_scale)

    for k in range(n):
        j = (k + 1) % n
        face([outer[k], outer[j], oi[j], oi[k]])      # скос
        face([oi[k], oi[j], ii[j], ii[k]])            # лицевая поверхность
        if reveal > 0:
            face_pts = [ii[k], ii[j], ideep[j], ideep[k]]
            # откос смотрит внутрь проёма: к центру рамки
            c_in = centroid(inner)
            add_face(part, face_pts,
                     None if uvfn is None else [uvfn(p) for p in face_pts],
                     outward=lambda c, ci=c_in: vsub(ci, c), uv_scale=uv_scale)


def glass_quad(part: Part, pts: Sequence[Vec3], outward: Vec3, uv_unit=True):
    """Стекло: один четырёхугольник, UV 0..1 по панели."""
    uvs = [(0, 0), (1, 0), (1, 1), (0, 1)]
    add_face(part, pts, uvs, outward=outward)


# --------------------------------------------------------------------------
#  Прочее
# --------------------------------------------------------------------------
def orient_outward(part: Part, center: Vec3):
    """Страховка: развернуть все грани части наружу от точки center."""
    for i, f in enumerate(part.faces):
        pts = [part.verts[k] for k in f]
        n = newell(pts)
        c = centroid(pts)
        if vdot(n, vsub(c, center)) < 0:
            part.faces[i] = tuple(reversed(f))
            part.uv_faces[i] = tuple(reversed(part.uv_faces[i]))


def mirror_x(part_src: Part, part_dst: Part):
    """Зеркало по X (с разворотом обхода) — для парных деталей."""
    for f, uvf in zip(part_src.faces, part_src.uv_faces):
        pts = [part_src.verts[k] for k in f]
        pts = [(-p[0], p[1], p[2]) for p in pts][::-1]
        part_dst.add_poly(pts, list(uvf)[::-1])


def signed_volume(part: Part) -> float:
    """Ориентированный объём (>0 — нормали наружу у замкнутой части)."""
    v = 0.0
    V = part.verts
    for f in part.faces:
        for k in range(1, len(f) - 1):
            a, b, c = V[f[0]], V[f[k]], V[f[k + 1]]
            v += (a[0] * (b[1] * c[2] - b[2] * c[1]) -
                  a[1] * (b[0] * c[2] - b[2] * c[0]) +
                  a[2] * (b[0] * c[1] - b[1] * c[0])) / 6.0
    return v


def node(name: str, parent: Node | None = None, t=(0, 0, 0), rot=(0, 0, 0)) -> Node:
    n = Node(name, parent, m_compose(t=t, rot=rot))
    return n
