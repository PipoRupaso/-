"""
geom.py — процедурное ядро геометрии для генератора ВЭУ.

Всё строится из примитивов (боксы, конусы-цилиндры, трубы по траектории,
тела вращения, лофт профилей лопасти). Части складываются в дерево Node,
чтобы при экспорте в Collada/glTF подвижные узлы (ступица, лопасти,
дверцы, кран-балка, анемометр) оставались отдельными объектами и могли
анимироваться в Unity.

Соглашения:
  * 1 единица = 1 метр;
  * Y — вверх, X — вправо, Z — на игрока (правая система, как в Unity);
  * обход треугольников CCW при взгляде снаружи;
  * UV частей задаются в МЕТРАХ физической поверхности; упаковка в атлас
    (сетка ячеек) делается на этапе экспорта — см. atlas.py.
"""
from __future__ import annotations

import math
from dataclasses import dataclass, field
from typing import Iterable, Sequence

Vec3 = tuple[float, float, float]
Vec2 = tuple[float, float]

EPS = 1e-9


# --------------------------------------------------------------------------
#  Матрицы 4x4 (column-major не нужен — храним построчно, умножаем сами)
# --------------------------------------------------------------------------
def m_identity() -> list[list[float]]:
    return [[1.0, 0.0, 0.0, 0.0],
            [0.0, 1.0, 0.0, 0.0],
            [0.0, 0.0, 1.0, 0.0],
            [0.0, 0.0, 0.0, 1.0]]


def m_mul(a, b):
    return [[sum(a[i][k] * b[k][j] for k in range(4)) for j in range(4)] for i in range(4)]


def m_translate(x: float, y: float, z: float):
    m = m_identity()
    m[0][3], m[1][3], m[2][3] = x, y, z
    return m


def m_scale(x: float, y: float = None, z: float = None):
    y = x if y is None else y
    z = x if z is None else z
    m = m_identity()
    m[0][0], m[1][1], m[2][2] = x, y, z
    return m


def m_rot_x(a: float):
    c, s = math.cos(a), math.sin(a)
    m = m_identity()
    m[1][1], m[1][2] = c, -s
    m[2][1], m[2][2] = s, c
    return m


def m_rot_y(a: float):
    c, s = math.cos(a), math.sin(a)
    m = m_identity()
    m[0][0], m[0][2] = c, s
    m[2][0], m[2][2] = -s, c
    return m


def m_rot_z(a: float):
    c, s = math.cos(a), math.sin(a)
    m = m_identity()
    m[0][0], m[0][1] = c, -s
    m[1][0], m[1][1] = s, c
    return m


def m_apply(m, p: Vec3) -> Vec3:
    x, y, z = p
    return (m[0][0] * x + m[0][1] * y + m[0][2] * z + m[0][3],
            m[1][0] * x + m[1][1] * y + m[1][2] * z + m[1][3],
            m[2][0] * x + m[2][1] * y + m[2][2] * z + m[2][3])


def m_apply_dir(m, p: Vec3) -> Vec3:
    x, y, z = p
    return (m[0][0] * x + m[0][1] * y + m[0][2] * z,
            m[1][0] * x + m[1][1] * y + m[1][2] * z,
            m[2][0] * x + m[2][1] * y + m[2][2] * z)


def m_compose(t: Vec3 = (0, 0, 0), rot: Vec3 = (0, 0, 0), s: Vec3 = (1, 1, 1)):
    """Масштаб -> поворот XYZ (в градусах) -> перенос."""
    return m_mul(m_translate(*t), m_mul(m_rot_z(math.radians(rot[2])),
                m_mul(m_rot_y(math.radians(rot[1])),
                      m_mul(m_rot_x(math.radians(rot[0])), m_scale(*s)))))


# --------------------------------------------------------------------------
#  Векторная математика
# --------------------------------------------------------------------------
def vadd(a: Vec3, b: Vec3) -> Vec3:
    return (a[0] + b[0], a[1] + b[1], a[2] + b[2])


def vsub(a: Vec3, b: Vec3) -> Vec3:
    return (a[0] - b[0], a[1] - b[1], a[2] - b[2])


def vmul(a: Vec3, k: float) -> Vec3:
    return (a[0] * k, a[1] * k, a[2] * k)


def vdot(a: Vec3, b: Vec3) -> float:
    return a[0] * b[0] + a[1] * b[1] + a[2] * b[2]


def vcross(a: Vec3, b: Vec3) -> Vec3:
    return (a[1] * b[2] - a[2] * b[1],
            a[2] * b[0] - a[0] * b[2],
            a[0] * b[1] - a[1] * b[0])


def vlen(a: Vec3) -> float:
    return math.sqrt(vdot(a, a))


def vnorm(a: Vec3) -> Vec3:
    L = vlen(a)
    return (a[0] / L, a[1] / L, a[2] / L) if L > EPS else (0.0, 0.0, 1.0)


def vlerp(a: Vec3, b: Vec3, t: float) -> Vec3:
    return (a[0] + (b[0] - a[0]) * t,
            a[1] + (b[1] - a[1]) * t,
            a[2] + (b[2] - a[2]) * t)


def ortho_basis(n: Vec3):
    """Два ортонормированных вектора, перпендикулярных n."""
    n = vnorm(n)
    helper = (0.0, 1.0, 0.0) if abs(n[1]) < 0.9 else (1.0, 0.0, 0.0)
    t = vnorm(vcross(helper, n))
    b = vcross(n, t)
    return t, b


# --------------------------------------------------------------------------
#  Часть — набор полигонов с материалом и UV
# --------------------------------------------------------------------------
@dataclass
class Part:
    """Полигоны в локальных координатах узла.

    uv — метры поверхности (u, v). При упаковке в атлас режем на тайлы
    по кромке, поэтому полигоны не «заворачиваются» через край ячейки.
    """
    name: str
    material: str
    smooth: bool = False
    verts: list[Vec3] = field(default_factory=list)
    faces: list[tuple[int, ...]] = field(default_factory=list)
    uv_faces: list[tuple[Vec2, ...]] = field(default_factory=list)
    # толщина «запечённой» грязи у основания, м (для покраски в текстуре)
    comment: str = ""

    # ----- низкоуровневые -----
    def add_poly(self, pts: Sequence[Vec3], uvs: Sequence[Vec2]):
        n = len(pts)
        if n < 3:
            return
        base = len(self.verts)
        self.verts.extend(tuple(p) for p in pts)
        self.faces.append(tuple(base + i for i in range(n)))
        self.uv_faces.append(tuple(uvs))

    def add_tri(self, a: Vec3, b: Vec3, c: Vec3,
                ua: Vec2 = (0, 0), ub: Vec2 = (0, 0), uc: Vec2 = (0, 0)):
        self.add_poly((a, b, c), (ua, ub, uc))

    def add_quad(self, a: Vec3, b: Vec3, c: Vec3, d: Vec3,
                 ua: Vec2 = (0, 0), ub: Vec2 = (0, 0),
                 uc: Vec2 = (0, 0), ud: Vec2 = (0, 0)):
        self.add_poly((a, b, c, d), (ua, ub, uc, ud))

    def merge(self, other: "Part"):
        base = len(self.verts)
        self.verts.extend(other.verts)
        for f, uv in zip(other.faces, other.uv_faces):
            self.faces.append(tuple(base + i for i in f))
            self.uv_faces.append(uv)

    def tri_count(self) -> int:
        return sum(len(f) - 2 for f in self.faces)


# --------------------------------------------------------------------------
#  Узел дерева сцены
# --------------------------------------------------------------------------
class Node:
    def __init__(self, name: str, parent: "Node | None" = None,
                 transform: list[list[float]] | None = None):
        self.name = name
        self.parent = parent
        self.children: list[Node] = []
        self.parts: list[Part] = []
        self.transform = transform if transform is not None else m_identity()
        # метаданные для Unity-визарда: {"role": "rotor", ...}
        self.meta: dict = {}
        if parent is not None:
            parent.children.append(self)

    # --- построение ---
    def add(self, name: str, transform=None) -> "Node":
        return Node(name, self, transform)

    def part(self, name: str, material: str, smooth: bool = False) -> Part:
        p = Part(name, material, smooth)
        self.parts.append(p)
        return p

    # --- обход ---
    def walk(self) -> Iterable["Node"]:
        yield self
        for c in self.children:
            yield from c.walk()

    def world_matrix(self):
        m = self.transform
        n = self.parent
        while n is not None:
            m = m_mul(n.transform, m)
            n = n.parent
        return m

    def find(self, name: str) -> "Node | None":
        for n in self.walk():
            if n.name == name:
                return n
        return None

    def stats(self):
        tris = 0
        verts = 0
        for n in self.walk():
            for p in n.parts:
                tris += p.tri_count()
                verts += len(p.verts)
        return tris, verts


# --------------------------------------------------------------------------
#  Примитивы
# --------------------------------------------------------------------------
def box(part: Part, center: Vec3, size: Vec3, uv_scale: float = 1.0,
        skip: str = "", rot=None):
    """Ориентированный по осям бокс. skip — какие грани не рисовать:
    'x'/'X' — минус/плюс X, так же для y и z.
    rot — матрица поворота 4x4, применяется вокруг center."""
    cx, cy, cz = center
    hx, hy, hz = (s * 0.5 for s in size)
    faces = {
        "x": ((-1, 0, 0), (hz * 2, hy * 2)),
        "-x": ((-1, 0, 0), (hz * 2, hy * 2)),
        "X": ((1, 0, 0), (hz * 2, hy * 2)),
        "+x": ((1, 0, 0), (hz * 2, hy * 2)),
        "y": ((0, -1, 0), (hx * 2, hz * 2)),
        "-y": ((0, -1, 0), (hx * 2, hz * 2)),
        "Y": ((0, 1, 0), (hx * 2, hz * 2)),
        "+y": ((0, 1, 0), (hx * 2, hz * 2)),
        "z": ((0, 0, -1), (hx * 2, hy * 2)),
        "-z": ((0, 0, -1), (hx * 2, hy * 2)),
        "Z": ((0, 0, 1), (hx * 2, hy * 2)),
        "+z": ((0, 0, 1), (hx * 2, hy * 2)),
    }
    local = [((-hx, -hy, -hz), (hx, -hy, -hz), (hx, hy, -hz), (-hx, hy, -hz)),
             ((hx, -hy, hz), (-hx, -hy, hz), (-hx, hy, hz), (hx, hy, hz)),
             ((hx, -hy, -hz), (hx, -hy, hz), (hx, hy, hz), (hx, hy, -hz)),
             ((-hx, -hy, hz), (-hx, -hy, -hz), (-hx, hy, -hz), (-hx, hy, hz)),
             ((-hx, hy, -hz), (hx, hy, -hz), (hx, hy, hz), (-hx, hy, hz)),
             ((-hx, -hy, hz), (hx, -hy, hz), (hx, -hy, -hz), (-hx, -hy, -hz))]
    if any(c in skip for c in "xXyYzZ"):
        import itertools
        pass
    for quad in local:
        # нормаль по первым трём точкам
        n = vnorm(vcross(vsub(quad[1], quad[0]), vsub(quad[2], quad[0])))
        key = ("X" if n[0] > 0.5 else "x" if n[0] < -0.5 else
               "Y" if n[1] > 0.5 else "y" if n[1] < -0.5 else
               "Z" if n[2] > 0.5 else "z")
        if key in skip:
            continue
        axis = key.lower()
        w_axis = {"x": "z", "y": "x", "z": "x"}[axis]
        h_axis = {"x": "y", "y": "z", "z": "y"}[axis]
        dims = {"x": hx, "y": hy, "z": hz}
        w = dims[w_axis] * 2 * uv_scale
        h = dims[h_axis] * 2 * uv_scale
        if rot is not None:
            quad = [vadd((cx, cy, cz), m_apply_dir(rot, p)) for p in quad]
        else:
            quad = [vadd((cx, cy, cz), p) for p in quad]
        part.add_quad(quad[0], quad[1], quad[2], quad[3],
                      (0, 0), (w, 0), (w, h), (0, h))


def box_simple(part: Part, center: Vec3, size: Vec3, skip: str = "",
               uv_scale: float = 1.0, uv_offset: Vec2 = (0.0, 0.0)):
    return box(part, center, size, uv_scale, skip)


def cylinder(part: Part, base: Vec3, axis: Vec3, r0: float, r1: float,
             height: float, segments: int = 16, cap_bottom: bool = True,
             cap_top: bool = True, uv_arc_scale: float = 1.0,
             smooth: bool | None = None, angle_offset: float = 0.0,
             cap_material_skip: bool = False, profile=None):
    """Конус/цилиндр произвольной ориентации.

    base — центр нижнего торца, axis — направление вверх (нормализуется).
    profile(len t in [0,1]) -> (r, y) позволяет делать криволинейные башни.
    """
    n = vnorm(axis)
    t_axis, b_axis = ortho_basis(n)
    seg = max(3, segments)

    def ring(t: float, r: float):
        pts = []
        circ = 0.0
        origin = vadd(base, vmul(n, height * t))
        for i in range(seg):
            a = angle_offset + 2.0 * math.pi * i / seg
            radial = vadd(vmul(t_axis, math.cos(a)), vmul(b_axis, math.sin(a)))
            pts.append(vadd(origin, vmul(radial, r)))
        return pts, origin

    rows = []
    if profile is not None:
        steps = len(profile)
        for i in range(steps):
            t = i / (steps - 1)
            if callable(profile):
                r, y = profile(t)
            else:
                r, y = profile[i]
            rows.append((t, r, y))
    else:
        for i in range(2):
            t = float(i)
            rows.append((t, r0 + (r1 - r0) * t, height * t))

    # боковая поверхность
    prev = None
    for (t, r, y) in rows:
        circ = 2.0 * math.pi * r
        ring_pts = []
        origin = vadd(base, vmul(n, y))
        for i in range(seg + 1):
            a = angle_offset + 2.0 * math.pi * i / seg
            radial = vadd(vmul(t_axis, math.cos(a)), vmul(b_axis, math.sin(a)))
            ring_pts.append((vadd(origin, vmul(radial, r)),
                             (circ * i / seg * uv_arc_scale, y * uv_arc_scale)))
        if prev is not None:
            for i in range(seg):
                a0, uv0 = prev[i]
                a1, uv1 = prev[i + 1]
                b0, uv2 = ring_pts[i]
                b1, uv3 = ring_pts[i + 1]
                part.add_quad(a0, a1, b1, b0, uv0, uv1, uv3, uv2)
        prev = ring_pts

    # крышки
    if cap_bottom:
        _, r, y = rows[0]
        origin = vadd(base, vmul(n, y))
        center = origin
        for i in range(seg):
            a0 = angle_offset + 2.0 * math.pi * i / seg
            a1 = angle_offset + 2.0 * math.pi * (i + 1) / seg
            p0 = vadd(origin, vadd(vmul(t_axis, math.cos(a0) * r), vmul(b_axis, math.sin(a0) * r)))
            p1 = vadd(origin, vadd(vmul(t_axis, math.cos(a1) * r), vmul(b_axis, math.sin(a1) * r)))
            part.add_tri(center, p1, p0,
                         (0, 0),
                         (math.cos(a1) * r, math.sin(a1) * r),
                         (math.cos(a0) * r, math.sin(a0) * r))
    if cap_top:
        _, r, y = rows[-1]
        origin = vadd(base, vmul(n, y))
        for i in range(seg):
            a0 = angle_offset + 2.0 * math.pi * i / seg
            a1 = angle_offset + 2.0 * math.pi * (i + 1) / seg
            p0 = vadd(origin, vadd(vmul(t_axis, math.cos(a0) * r), vmul(b_axis, math.sin(a0) * r)))
            p1 = vadd(origin, vadd(vmul(t_axis, math.cos(a1) * r), vmul(b_axis, math.sin(a1) * r)))
            part.add_tri(origin, p0, p1,
                         (0, 0),
                         (math.cos(a0) * r, math.sin(a0) * r),
                         (math.cos(a1) * r, math.sin(a1) * r))


def tube(part: Part, points: Sequence[Vec3], radius: float, sides: int = 6,
         caps: bool = True, uv_scale: float = 1.0, taper_end: float | None = None):
    """Труба (круглая или гранёная) вдоль ломаной — поручни, кабели, стойки."""
    if len(points) < 2:
        return
    sides = max(3, sides)
    rings = []
    dist = 0.0
    for i, p in enumerate(points):
        if i == 0:
            tangent = vnorm(vsub(points[1], points[0]))
        elif i == len(points) - 1:
            tangent = vnorm(vsub(points[-1], points[-2]))
        else:
            tangent = vnorm(vadd(vnorm(vsub(points[i], points[i - 1])),
                                 vnorm(vsub(points[i + 1], points[i]))))
        if i > 0:
            dist += vlen(vsub(points[i], points[i - 1]))
        r = radius
        if taper_end is not None and i == len(points) - 1:
            r = radius * taper_end
        t_a, b_a = ortho_basis(tangent)
        ring = []
        for k in range(sides + 1):
            a = 2.0 * math.pi * k / sides
            off = vadd(vmul(t_a, math.cos(a) * r), vmul(b_a, math.sin(a) * r))
            ring.append((vadd(p, off), (2.0 * math.pi * r * k / sides * uv_scale,
                                        dist * uv_scale)))
        rings.append(ring)
    for i in range(len(rings) - 1):
        for k in range(sides):
            p00, uv00 = rings[i][k]
            p01, uv01 = rings[i][k + 1]
            p11, uv11 = rings[i + 1][k + 1]
            p10, uv10 = rings[i + 1][k]
            part.add_quad(p00, p01, p11, p10, uv00, uv01, uv11, uv10)
    if caps:
        p0, _ = rings[0][0]
        c0 = points[0]
        p1, _ = rings[-1][0]
        c1 = points[-1]
        for k in range(sides):
            a0, _ = rings[0][k]
            a1, _ = rings[0][k + 1]
            part.add_tri(c0, a1, a0)
            b0, _ = rings[-1][k]
            b1, _ = rings[-1][k + 1]
            part.add_tri(c1, b0, b1)


def torus_arc(part: Part, center: Vec3, radius: float, tube_r: float,
              axis: Vec3 = (0, 1, 0), segments: int = 16, sides: int = 6,
              a0: float = 0.0, a1: float = 2.0 * math.pi):
    """Дуга тора — обручи клетки лестницы, хомуты, кольца фланцев."""
    n = vnorm(axis)
    t_a, b_a = ortho_basis(n)
    if abs(a1 - a0) >= 2.0 * math.pi - 1e-6:
        closed = True
        count = segments
    else:
        closed = False
        count = segments + 1
    rings = []
    for i in range(count):
        a = a0 + (a1 - a0) * (i / segments if segments else 0)
        radial = vadd(vmul(t_a, math.cos(a)), vmul(b_a, math.sin(a)))
        c = vadd(center, vmul(radial, radius))
        tangent = vnorm(vcross(n, radial))
        u_a, v_a = ortho_basis(tangent)
        ring = []
        for k in range(sides + 1):
            b = 2.0 * math.pi * k / sides
            off = vadd(vmul(u_a, math.cos(b) * tube_r), vmul(v_a, math.sin(b) * tube_r))
            ring.append((vadd(c, off), (2 * math.pi * tube_r * k / sides,
                                        radius * (a - a0))))
        rings.append(ring)
    lim = len(rings) if closed else len(rings) - 1
    for i in range(lim):
        r0 = rings[i]
        r1 = rings[(i + 1) % len(rings)]
        for k in range(sides):
            part.add_quad(r0[k][0], r0[k + 1][0], r1[k + 1][0], r1[k][0],
                          r0[k][1], r0[k + 1][1], r1[k + 1][1], r1[k][1])


def sphere(part: Part, center: Vec3, radius: float, rings: int = 8,
           segments: int = 12, scale: Vec3 = (1, 1, 1), uv_scale: float = 1.0):
    sx, sy, sz = scale
    pts = []
    for i in range(rings + 1):
        v = i / rings
        phi = math.pi * v
        row = []
        for k in range(segments + 1):
            u = k / segments
            th = 2 * math.pi * u
            x = math.sin(phi) * math.cos(th) * radius * sx
            y = math.cos(phi) * radius * sy
            z = math.sin(phi) * math.sin(th) * radius * sz
            row.append((vadd(center, (x, y, z)),
                        (u * 2 * math.pi * radius * uv_scale, v * math.pi * radius * uv_scale)))
        pts.append(row)
    for i in range(rings):
        for k in range(segments):
            a0, u0 = pts[i][k]
            a1, u1 = pts[i][k + 1]
            b0, u2 = pts[i + 1][k]
            b1, u3 = pts[i + 1][k + 1]
            part.add_quad(a0, a1, b1, b0, u0, u1, u3, u2)


def revolve(part: Part, profile: Sequence[tuple[float, float]], origin: Vec3,
            axis: Vec3 = (0, 1, 0), segments: int = 16, uv_scale: float = 1.0,
            cap_ends: bool = False):
    """Тело вращения вокруг axis. profile — [(radius, height), ...] снизу вверх."""
    n = vnorm(axis)
    t_a, b_a = ortho_basis(n)
    # длина профиля для V
    dist = [0.0]
    for i in range(1, len(profile)):
        r0, y0 = profile[i - 1]
        r1, y1 = profile[i]
        dist.append(dist[-1] + math.hypot(r1 - r0, y1 - y0))
    rows = []
    for i, (r, y) in enumerate(profile):
        origin_w = vadd(origin, vmul(n, y))
        row = []
        for k in range(segments + 1):
            a = 2 * math.pi * k / segments
            radial = vadd(vmul(t_a, math.cos(a)), vmul(b_a, math.sin(a)))
            row.append((vadd(origin_w, vmul(radial, r)),
                        (2 * math.pi * r * k / segments * uv_scale, dist[i] * uv_scale)))
        rows.append(row)
    for i in range(len(rows) - 1):
        for k in range(segments):
            if profile[i][0] < EPS and profile[i + 1][0] < EPS:
                continue
            part.add_quad(rows[i][k][0], rows[i][k + 1][0],
                          rows[i + 1][k + 1][0], rows[i + 1][k][0],
                          rows[i][k][1], rows[i][k + 1][1],
                          rows[i + 1][k + 1][1], rows[i + 1][k][1])
    if cap_ends:
        for idx, flip in ((0, False), (-1, True)):
            r, y = profile[idx]
            origin_w = vadd(origin, vmul(n, y))
            if r < EPS:
                continue
            for k in range(segments):
                a0 = 2 * math.pi * k / segments
                a1 = 2 * math.pi * (k + 1) / segments
                p0 = vadd(origin_w, vadd(vmul(t_a, math.cos(a0) * r), vmul(b_a, math.sin(a0) * r)))
                p1 = vadd(origin_w, vadd(vmul(t_a, math.cos(a1) * r), vmul(b_a, math.sin(a1) * r)))
                if flip:
                    part.add_tri(origin_w, p0, p1)
                else:
                    part.add_tri(origin_w, p1, p0)


def quad(part: Part, a: Vec3, b: Vec3, c: Vec3, d: Vec3,
         uv_scale: float = 1.0, uv_offset: Vec2 = (0.0, 0.0)):
    """Плоский четырёхугольник с UV по фактическим размерам."""
    w = vlen(vsub(b, a))
    h = vlen(vsub(d, a))
    part.add_quad(a, b, c, d,
                  uv_offset,
                  (uv_offset[0] + w * uv_scale, uv_offset[1]),
                  (uv_offset[0] + w * uv_scale, uv_offset[1] + h * uv_scale),
                  (uv_offset[0], uv_offset[1] + h * uv_scale))


def plane_xz(part: Part, center: Vec3, size: Vec2, uv_tile: float = 1.0, up=True):
    cx, cy, cz = center
    sx, sz = size[0] / 2, size[1] / 2
    a = (cx - sx, cy, cz - sz)
    b = (cx + sx, cy, cz - sz)
    c = (cx + sx, cy, cz + sz)
    d = (cx - sx, cy, cz + sz)
    w, h = size[0] / uv_tile, size[1] / uv_tile
    if up:
        part.add_quad(a, b, c, d, (0, 0), (w, 0), (w, h), (0, h))
    else:
        part.add_quad(a, d, c, b, (0, 0), (h, 0), (h, w), (0, w))


def loft(part: Part, sections: Sequence[Sequence[Vec3]], closed_ring: bool = True,
         cap_start: bool = False, cap_end: bool = False,
         uvs: Sequence[Sequence[Vec2]] | None = None):
    """Лофт между сечениями (одинаковое число точек) — лопасти, обводы."""
    rings = [list(s) for s in sections]
    npts = len(rings[0])
    for r in rings:
        assert len(r) == npts
    for i in range(len(rings) - 1):
        for k in range(npts if closed_ring else npts - 1):
            k2 = (k + 1) % npts
            a, b = rings[i][k], rings[i][k2]
            c, d = rings[i + 1][k2], rings[i + 1][k]
            if uvs:
                u00, u01 = uvs[i][k], uvs[i][k2]
                u11, u10 = uvs[i + 1][k2], uvs[i + 1][k]
            else:
                u00 = (k, i); u01 = (k + 1, i); u10 = (k, i + 1); u11 = (k + 1, i + 1)
            part.add_quad(a, b, c, d, u00, u01, u11, u10)
    if cap_start:
        ring = rings[0]
        c = (sum(p[0] for p in ring) / npts, sum(p[1] for p in ring) / npts,
             sum(p[2] for p in ring) / npts)
        for k in range(npts):
            part.add_tri(c, ring[(k + 1) % npts], ring[k])
    if cap_end:
        ring = rings[-1]
        c = (sum(p[0] for p in ring) / npts, sum(p[1] for p in ring) / npts,
             sum(p[2] for p in ring) / npts)
        for k in range(npts):
            part.add_tri(c, ring[k], ring[(k + 1) % npts])


def extrude(part: Part, polygon: Sequence[Vec2], axis: Vec3, height: float,
            origin: Vec3 = (0, 0, 0), uv_scale: float = 1.0,
            cap_start: bool = True, cap_end: bool = True):
    """Выдавливание плоского контура (в плоскости, задаваемой axis)."""
    n = vnorm(axis)
    t_a, b_a = ortho_basis(n)
    base = [vadd(origin, vadd(vmul(t_a, p[0]), vmul(b_a, p[1]))) for p in polygon]
    top = [vadd(p, vmul(n, height)) for p in base]
    cnt = len(polygon)
    # боковые стенки с UV по периметру
    peri = [0.0]
    for i in range(1, cnt + 1):
        p0 = polygon[i - 1]
        p1 = polygon[i % cnt]
        peri.append(peri[-1] + math.hypot(p1[0] - p0[0], p1[1] - p0[1]))
    for i in range(cnt):
        a, b = base[i], base[(i + 1) % cnt]
        c, d = top[(i + 1) % cnt], top[i]
        u0, u1 = peri[i] * uv_scale, peri[i + 1] * uv_scale
        part.add_quad(a, b, c, d, (u0, 0), (u1, 0), (u1, height * uv_scale),
                      (u0, height * uv_scale))
    if cap_end:
        c_top = top[0]
        for i in range(1, cnt - 1):
            part.add_tri(c_top, top[i + 1], top[i])
    if cap_start:
        c_bot = base[0]
        for i in range(1, cnt - 1):
            part.add_tri(c_bot, base[i], base[i + 1])


def disc(part: Part, center: Vec3, normal: Vec3, radius: float, segments: int = 16,
         uv_scale: float = 1.0):
    n = vnorm(normal)
    t_a, b_a = ortho_basis(n)
    for k in range(segments):
        a0 = 2 * math.pi * k / segments
        a1 = 2 * math.pi * (k + 1) / segments
        p0 = vadd(center, vadd(vmul(t_a, math.cos(a0) * radius), vmul(b_a, math.sin(a0) * radius)))
        p1 = vadd(center, vadd(vmul(t_a, math.cos(a1) * radius), vmul(b_a, math.sin(a1) * radius)))
        part.add_tri(center, p0, p1,
                     (0, 0), (math.cos(a0) * radius * uv_scale, math.sin(a0) * radius * uv_scale),
                     (math.cos(a1) * radius * uv_scale, math.sin(a1) * radius * uv_scale))


def torus(part: Part, center: Vec3, R: float, r: float, axis: Vec3 = (0, 1, 0),
          segments: int = 20, sides: int = 8):
    torus_arc(part, center, R, r, axis, segments, sides)


def bolt_ring(part: Part, center: Vec3, axis: Vec3, radius: float, count: int,
              bolt_r: float = 0.035, bolt_h: float = 0.06, sides: int = 5):
    """Кольцо болтов фланца. Болт — две грани (торец + боковина): на PS1-разрешении
    этого достаточно, а стоит втрое дешевле цилиндра."""
    n = vnorm(axis)
    t_a, b_a = ortho_basis(n)
    for i in range(count):
        a = 2 * math.pi * i / count
        radial = vadd(vmul(t_a, math.cos(a)), vmul(b_a, math.sin(a)))
        pos = vadd(center, vmul(radial, radius))
        top = vadd(pos, vmul(n, bolt_h))
        part.add_quad(vadd(pos, vmul(t_a, -bolt_r)), vadd(pos, vmul(t_a, bolt_r)),
                      vadd(top, vmul(t_a, bolt_r)), vadd(top, vmul(t_a, -bolt_r)),
                      (0, 0), (bolt_r * 2, 0), (bolt_r * 2, bolt_h), (0, bolt_h))
        o0 = vadd(top, vmul(radial, -bolt_r * 0.0))
        part.add_quad(vadd(vadd(pos, vmul(b_a, -bolt_r)), vmul(radial, bolt_r * 0.9)),
                      vadd(vadd(pos, vmul(b_a, bolt_r)), vmul(radial, bolt_r * 0.9)),
                      vadd(vadd(top, vmul(b_a, bolt_r)), vmul(radial, bolt_r * 0.9)),
                      vadd(vadd(top, vmul(b_a, -bolt_r)), vmul(radial, bolt_r * 0.9)),
                      (0, 0), (bolt_r * 2, 0), (bolt_r * 2, bolt_h), (0, bolt_h))


def beam_between(part: Part, a: Vec3, b: Vec3, w: float, h: float,
                 uv_scale: float = 1.0):
    """Брус/уголок между двумя точками (стойки перил, раскосы, рёбра)."""
    d = vnorm(vsub(b, a))
    t_a, b_a = ortho_basis(d)
    L = vlen(vsub(b, a))
    # строим бокс в системе (t_a, b_a, d) и переносим
    hw, hh = w * 0.5, h * 0.5
    corners = [vadd(vmul(t_a, sx * hw), vmul(b_a, sy * hh))
               for sx, sy in ((-1, -1), (1, -1), (1, 1), (-1, 1))]
    ring_a = [vadd(a, c) for c in corners]
    ring_b = [vadd(b, c) for c in corners]
    for i in range(4):
        j = (i + 1) % 4
        part.add_quad(ring_a[i], ring_a[j], ring_b[j], ring_b[i],
                      (0, 0), (w * uv_scale, 0), (w * uv_scale, L * uv_scale),
                      (0, L * uv_scale))
    part.add_quad(ring_a[0], ring_a[1], ring_a[2], ring_a[3],
                  (0, 0), (w, 0), (w, h), (0, h))
    part.add_quad(ring_b[0], ring_b[3], ring_b[2], ring_b[1],
                  (0, 0), (h, 0), (h, w), (0, w))


def curved_panel(part: Part, y0: float, y1: float, radius: float, a0: float,
                 a1: float, segments: int = 8, uv_u=(0.0, 1.0), uv_v=(0.0, 1.0),
                 radius1: float | None = None):
    """Панель по дуге конуса (номер/надпись на обечайке башни).

    radius — радиус на y0, radius1 — на y1 (по умолчанию равен radius).
    Панель повторяет наклон обечайки, поэтому не прорезает корпус и не
    «выпирает» плоским прямоугольником.
    """
    if radius1 is None:
        radius1 = radius
    for i in range(segments):
        t0 = i / segments
        t1 = (i + 1) / segments
        aa0 = a0 + (a1 - a0) * t0
        aa1 = a0 + (a1 - a0) * t1
        p0 = (math.cos(aa0) * radius, y0, math.sin(aa0) * radius)
        p1 = (math.cos(aa1) * radius, y0, math.sin(aa1) * radius)
        p2 = (math.cos(aa1) * radius1, y1, math.sin(aa1) * radius1)
        p3 = (math.cos(aa0) * radius1, y1, math.sin(aa0) * radius1)
        u0 = uv_u[0] + (uv_u[1] - uv_u[0]) * t0
        u1 = uv_u[0] + (uv_u[1] - uv_u[0]) * t1
        part.add_quad(p0, p1, p2, p3,
                      (u0, uv_v[0]), (u1, uv_v[0]), (u1, uv_v[1]), (u0, uv_v[1]))
