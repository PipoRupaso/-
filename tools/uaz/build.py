"""
build.py — сборка служебной «буханки» УАЗ-452: текстуры -> геометрия ->
COLLADA -> рендеры со всех сторон + лист текстур.

Запуск:  python3 tools/uaz/build.py [--no-render] [--spare] [--views a,b,c]
Выход:   Assets/WindTurbinePark/Vehicles/UAZ_Bukhanka/{Textures,Models,manifest.json}
         docs/preview/uaz/*.png  (рендеры и лист текстур — вне Assets)

Размеры и контур — в dims.py, примитивы с правильными нормалями — в gx.py.
"""
from __future__ import annotations

import argparse
import json
import math
import os
import sys
import time

import numpy as np
from PIL import Image, ImageDraw

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
sys.path.insert(0, os.path.join(HERE, "..", "wtg"))
REPO = os.path.abspath(os.path.join(HERE, "..", ".."))
OUT = os.path.join(REPO, "Assets", "WindTurbinePark", "Vehicles", "UAZ_Bukhanka")
TEX_DIR = os.path.join(OUT, "Textures")
MODEL_DIR = os.path.join(OUT, "Models")
# превью — рядом с превью ВЭУ (docs/preview), а не в Assets: Unity импортировал бы их как текстуры
PREVIEW_DIR = os.path.join(REPO, "docs", "preview", "uaz")

import body as B
import chassis as CH
import collada


def _mat_floats_rowmajor(m) -> str:
    """COLLADA <matrix>: 16 чисел ПО СТРОКАМ, перенос — элементы 3, 7, 11.

    collada._mat_floats из tools/wtg пишет по столбцам (перенос в 12..14): так
    ColladaLoader (Three.js) и любой читатель по стандарту теряют перенос — колёса
    оказываются в начале координат. tools/wtg не трогаем, подменяем у себя.
    """
    return " ".join(f"{m[r][c]:.6g}" for r in range(4) for c in range(4))


collada._mat_floats = _mat_floats_rowmajor


def verify_faces(root) -> None:
    """Каждая грань годится для экспортёра: первые три вершины не на одной прямой.

    collada.add_part берёт нормаль грани по ним; на прямой — нулевая нормаль у всей
    грани, и в Unity/Three.js она чёрная (растеризатор превью этого не показывает).
    """
    import math
    bad = []
    for n in root.walk():
        for p in n.parts:
            for f in p.faces:
                a = [p.verts[f[1]][i] - p.verts[f[0]][i] for i in range(3)]
                b = [p.verts[f[2]][i] - p.verts[f[0]][i] for i in range(3)]
                c = (a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0])
                cl = math.sqrt(sum(x * x for x in c))
                if cl < 1e-9 or cl < 1e-6 * math.sqrt(sum(x * x for x in a)) * math.sqrt(sum(x * x for x in b)):
                    bad.append(f"{n.name}/{p.name} ({len(f)} верш.)")
    if bad:
        raise SystemExit("грани с нулевой нормалью в экспорте: " + ", ".join(bad[:8]))


def verify_dae_matrices(path: str, root) -> None:
    """Самопроверка: матрицы узлов в DAE совпадают с Node.transform (по строкам)."""
    import re
    text = open(path, encoding="utf-8").read()
    bad = []
    for n in root.walk():
        m = re.search(r'<node id="n_%s"[^>]*>\s*<matrix sid="transform">([^<]+)</matrix>'
                      % re.escape(n.name), text)
        if not m:
            bad.append(f"{n.name}: нет матрицы")
            continue
        got = [float(x) for x in m.group(1).split()]
        want = [n.transform[r][c] for r in range(4) for c in range(4)]
        if max(abs(a - b) for a, b in zip(got, want)) > 1e-4:
            bad.append(n.name)
    if bad:
        raise SystemExit("DAE: матрицы узлов не совпадают с моделью: " + ", ".join(bad[:6]))
import dims
import details as D
import gx
import doors as DR
import interior as IN
import preview as PV
import prender as PR
import texture as T
import textures as TX
import wheel as WH
from dims import (WHEEL_R, WHEEL_X, WHEEL_Z, WHEEL_W, Z_REAR, LEAN_Y0, LEAN_Z_NONE, lean)
from geom import Node, m_compose

WEAR = 1
WHEEL_POS = {
    "wheel_FL": (WHEEL_X, WHEEL_Z[0]),
    "wheel_FR": (-WHEEL_X, WHEEL_Z[0]),
    "wheel_RL": (WHEEL_X, WHEEL_Z[1]),
    "wheel_RR": (-WHEEL_X, WHEEL_Z[1]),
}


# --------------------------------------------------------------------------
#  Текстуры
# --------------------------------------------------------------------------
COCKPIT_CS = os.path.join(REPO, "Assets", "WindTurbinePark", "Scripts", "Vehicles", "UazVehicleCockpit.cs")


def verify_cockpit_constants() -> None:
    """Числа салона в dims.py и в Scripts/Vehicles/UazVehicleCockpit.cs должны совпадать: код вращает руль и педали
    вокруг ТЕХ ЖЕ точек, где их нарисовал генератор. Разошлись — сборка модели останавливается."""
    import re
    if not os.path.exists(COCKPIT_CS):
        print("  (!) нет UazVehicleCockpit.cs — константы салона не сверены")
        return
    text = open(COCKPIT_CS, encoding="utf-8").read()

    def num(name: str):
        m = re.search(r"\b%s\s*=\s*(-?[0-9.]+)f\b" % re.escape(name), text)
        return float(m.group(1)) if m else None

    def vec(name: str):
        m = re.search(r"\b%s\s*=\s*new Vector3\(\s*(-?[0-9.]+)f\s*,\s*(-?[0-9.]+)f\s*,\s*(-?[0-9.]+)f\s*\)" % re.escape(name), text)
        return tuple(float(x) for x in m.groups()) if m else None

    want = {
        "Eye": dims.EYE, "WheelHub": dims.STEER_HUB, "WheelPhiDeg": dims.STEER_PHI,
        "GasPivot": dims.PEDALS["gas"]["pivot"], "BrakePivot": dims.PEDALS["brake"]["pivot"],
        "ClutchPivot": dims.PEDALS["clutch"]["pivot"],
        "GasTravelDeg": dims.PEDALS["gas"]["travel"], "BrakeTravelDeg": dims.PEDALS["brake"]["travel"],
        "ClutchTravelDeg": dims.PEDALS["clutch"]["travel"],
        "ClusterX0": dims.CLUSTER["x0"], "ClusterX1": dims.CLUSTER["x1"],
        "ClusterY0": dims.CLUSTER["y0"], "ClusterY1": dims.CLUSTER["y1"],
        "ClusterZ0": dims.CLUSTER["z0"], "ClusterZ1": dims.CLUSTER["z1"],
        "SpeedoU": dims.SPEEDO_UV[0], "SpeedoV": dims.SPEEDO_UV[1],
        "SpeedoMaxKmh": dims.SPEEDO_MAX_KMH, "SpeedoSweepDeg": dims.SPEEDO_SWEEP,
        "HandbrakePivot": dims.HANDBRAKE_PIVOT, "HandbrakeTravelDeg": dims.HANDBRAKE_TRAVEL,
        "wheelTurns": dims.STEER_TURNS,
    }
    bad = []
    for name, v in want.items():
        got = vec(name) if isinstance(v, (tuple, list)) else num(name)
        if got is None:
            bad.append(f"{name}: нет в UazVehicleCockpit.cs")
            continue
        a = list(got) if isinstance(got, tuple) else [got]
        b = list(v) if isinstance(v, (tuple, list)) else [v]
        if len(a) != len(b) or max(abs(x - y) for x, y in zip(a, b)) > 1e-6:
            bad.append(f"{name}: C# {got}, dims.py {v}")
    # знаки педалей в C# не заданы числом — выбираются по геометрии; здесь проверим, что dims.py не поменял их смысл
    for k, sgn in (("gas", 1.0), ("brake", -1.0), ("clutch", -1.0)):
        if dims.PEDALS[k]["sign"] != sgn:
            bad.append(f"PEDALS[{k}].sign = {dims.PEDALS[k]['sign']}: код ожидает {sgn} (направление нажатия выбирается по геометрии, но проверь)")
    if bad:
        raise SystemExit("Салон: числа dims.py и UazVehicleCockpit.cs разошлись:\n  " + "\n  ".join(bad))
    print(f"  константы салона сверены с UazVehicleCockpit.cs ({len(want)} шт.)")


SIM_CS = os.path.join(REPO, "tools", "csharp", "sim", "UazSim.cs")


def verify_sim_centers(root) -> None:
    """Симулятор без Unity (tools/csharp/sim, BuildCar) ставит на место мешей салона точки — центры настоящих мешей.
    Модель поменяли, а числа в симуляторе нет — тест вращал бы не то. Сверяем, допуск 2 мм."""
    import re
    if not os.path.exists(SIM_CS):
        return
    text = open(SIM_CS, encoding="utf-8").read()
    found = re.findall(r'AddCockpitNode\(model, "(\w+)", new Vector3\((-?[0-9.]+)f, (-?[0-9.]+)f, (-?[0-9.]+)f\), sx\)', text)
    if not found:
        print("  (!) в симуляторе нет AddCockpitNode — центры не сверены")
        return
    bad = []
    for name, x, y, z in found:
        node = root.find(name)
        if node is None:
            bad.append(f"{name}: нет такого узла в модели")
            continue
        vs = [v for p in node.parts for v in p.verts]
        c = [(min(v[i] for v in vs) + max(v[i] for v in vs)) / 2 for i in range(3)]
        got = (float(x), float(y), float(z))
        if max(abs(a - b) for a, b in zip(c, got)) > 0.002:
            bad.append(f"{name}: в модели ({c[0]:.4f}, {c[1]:.4f}, {c[2]:.4f}), в симуляторе {got}")
    if bad:
        raise SystemExit("Симулятор: центры узлов салона в tools/csharp/sim/UazSim.cs (BuildCar) устарели:\n  " + "\n  ".join(bad))
    print(f"  центры узлов салона в симуляторе сверены с моделью ({len(found)} шт.)")


def build_textures(cache: dict) -> dict:
    os.makedirs(TEX_DIR, exist_ok=True)
    cat = TX.build_catalog(WEAR)
    keep = {info["tex"] + ".png" for info in cat.values()}
    for f in os.listdir(TEX_DIR):                       # остатки прошлых версий генератора
        if f.lower().endswith(".png") and f not in keep:
            os.remove(os.path.join(TEX_DIR, f))
    for key, info in cat.items():
        name = info["tex"]
        if name in cache:
            continue
        out = T.quantize(info["gen"](), levels=32, dither=1.0)
        cache[name] = out
        Image.fromarray(out, "RGB").save(os.path.join(TEX_DIR, f"{name}.png"))
    return cache


# --------------------------------------------------------------------------
#  Дерево
# --------------------------------------------------------------------------
def attach(parent: Node, child: Node) -> Node:
    child.parent = parent
    parent.children.append(child)
    return child


SHEAR_STEP = 0.06       # шаг разбиения больших граней по высоте перед сдвигом, м


def _clip_y(pts, uvs, y_ref, keep_above):
    """Часть выпуклого многоугольника по одну сторону плоскости y = y_ref (UV интерполируются)."""
    out_p, out_u = [], []
    n = len(pts)
    for i in range(n):
        a, b = pts[i], pts[(i + 1) % n]
        ua, ub = uvs[i], uvs[(i + 1) % n]
        ina = a[1] >= y_ref if keep_above else a[1] <= y_ref
        inb = b[1] >= y_ref if keep_above else b[1] <= y_ref
        if ina:
            out_p.append(a)
            out_u.append(ua)
        if ina != inb:
            t = (y_ref - a[1]) / (b[1] - a[1])
            out_p.append(tuple(a[k] + (b[k] - a[k]) * t for k in range(3)))
            out_u.append(tuple(ua[k] + (ub[k] - ua[k]) * t for k in range(len(ua))))
    return out_p, out_u


def _split_for_shear(pts, uvs):
    """Большая грань в зоне наклона режется горизонтальными слоями: иначе плоский
    многоугольник тянулся бы между двумя вершинами, а не повторял гладкий изгиб."""
    ys = [p[1] for p in pts]
    in_zone = min(p[2] for p in pts) < LEAN_Z_NONE + 0.02 and max(ys) > LEAN_Y0
    if not in_zone or max(ys) - min(ys) <= 1.7 * SHEAR_STEP:
        return [(pts, uvs)]
    out = []
    k0 = int(math.floor(min(ys) / SHEAR_STEP))
    k1 = int(math.ceil(max(ys) / SHEAR_STEP))
    for k in range(k0, k1):
        lo, hi = k * SHEAR_STEP, (k + 1) * SHEAR_STEP
        if hi <= min(ys) + 1e-9 or lo >= max(ys) - 1e-9:
            continue
        p1, u1 = _clip_y(pts, uvs, lo, True)
        if len(p1) < 3:
            continue
        p2, u2 = _clip_y(p1, u1, hi, False)
        if len(p2) < 3:
            continue
        nrm = gx.newell(p2)
        if gx.vlen(nrm) < 1e-10:
            continue
        st = gx.fan_start(p2, gx.vnorm(nrm))
        if st:
            p2, u2 = p2[st:] + p2[:st], u2[st:] + u2[:st]
        out.append((p2, u2))
    return out


def shear_tree(root: Node) -> None:
    """Наклон кормы: сдвиг всех точек вперёд на dims.lean(y, z).

    Кузов и накладки строятся с отвесной задней стенкой; здесь верх зада плавно
    уходит вперёд, как на референсе. Сдвиг зависит от y (и затухает по z), поэтому
    двери, фонари, водосток и рёбра крыши наклоняются вместе с оболочкой и не
    расходятся с ней; большие грани (створки) перед сдвигом режутся по высоте.
    Колёса не трогаем: они ниже 1 м, где сдвиг нулевой, а их узлы повёрнуты."""
    for n in root.walk():
        if n.name.startswith(("wheel_", "tire_", "rim_", "hub_", "spare")):
            continue
        for p in n.parts:
            nv, nf, nu = [], [], []
            for f, uv in zip(p.faces, p.uv_faces):
                pts = [p.verts[i] for i in f]
                for q, qu in _split_for_shear(pts, list(uv)):
                    base = len(nv)
                    nv.extend((x, y, z + lean(y, z)) for (x, y, z) in q)
                    nf.append(tuple(range(base, base + len(q))))
                    nu.append(tuple(qu))
            p.verts, p.faces, p.uv_faces = nv, nf, nu


def build_tree(spare: bool = False) -> Node:
    root = Node("UAZ_Bukhanka")
    root.meta.update(role="vehicle", kind="uaz_452", wear=WEAR)
    root.meta["wheels"] = {k: [x, WHEEL_R, z] for k, (x, z) in WHEEL_POS.items()}

    # кузов — отдельный узел; двери, стёкла, рёбра крыши — его дети
    body = attach(root, Node("body"))
    body.meta["role"] = "body"
    hp = B.hull_parts(combi=True, closed=False)     # с проёмами: дверь, окна «комби», лобовое — сквозь них виден салон
    for key in ("shell_side", "shell_top", "shell_front", "shell_rear",
                "underside", "wells"):
        body.parts.append(hp[key])
    kids = [DR.build_front_door(1), DR.build_front_door(-1),
            DR.build_rear_door(1), DR.build_rear_door(-1),
            DR.build_windshield(), *DR.build_side_windows(),
            *B.build_roof_details(), B.build_fuel_hatch()]
    for k in kids:
        attach(body, k)

    attach(root, CH.build_chassis())
    for n in IN.build_interior():
        attach(root, n)
    for n in (D.build_bumpers() + D.build_lights() + [D.build_grille()] +
              D.build_plates() + D.build_mirrors() + [D.build_towbar()]):
        attach(root, n)
    for w in WH.build_wheels():
        attach(root, w)

    if spare:                       # опция: запаска на задней двери
        sp = WH.build_wheel("SP", 1, 0.0)
        sp.name = "spare_wheel"
        sp.meta["role"] = "spare"
        sp.transform = m_compose(t=(0.0, 1.30, Z_REAR - 0.19), rot=(0, 90, 0))
        attach(root, sp)
    shear_tree(root)
    return root


def materials_for(cat: dict):
    matmap, teximgs = {}, {}
    for key, info in cat.items():
        name = info["tex"]
        matmap[key] = {"tex": name, "mpt": info["mpt"]}
        if name not in teximgs:
            teximgs[name] = T.quantize(info["gen"]())
    return matmap, teximgs


# --------------------------------------------------------------------------
#  Рендеры
# --------------------------------------------------------------------------
TARGET = (0.0, 1.05, 0.0)
VIEWS = [
    ("front",       (0.0, 1.25, 5.00)),
    ("rear",        (0.0, 1.25, -5.00)),
    # +X — левый (водительский) борт: камера на +X видит левый борт, нос слева в кадре
    ("left",        (6.0, 1.15, 0.0)),
    ("right",       (-6.0, 1.15, 0.0)),
    ("front_left",  (4.4, 1.90, 4.4)),
    ("front_right", (-4.4, 1.90, 4.4)),
    ("rear_left",   (4.4, 1.90, -4.4)),
    ("rear_right",  (-4.4, 1.90, -4.4)),
    ("top",         (0.01, 8.2, 0.0)),
    ("low",         (3.8, 0.38, 3.8)),
]
RENDER = dict(bg=None, fog=(170, 176, 174), fog_start=18.0, fog_end=55.0,
              ambient=0.50, light=(0.55, 0.80, 0.40), ssao=True,
              cull=True, alpha={"glass": 0.42})        # как в игре: задние грани отсекаются, стёкла полупрозрачны

# виды ИЗ САЛОНА (камера в глазах водителя или на заднем сиденье) и с открытой дверью: (имя, глаз, цель, fov)
CAB_VIEWS = [
    ("cab_front", dims.EYE, (0.32, 1.40, 3.2), 72),
    ("cab_wheel", dims.EYE, (dims.STEER_HUB[0], dims.STEER_HUB[1] - 0.05, dims.STEER_HUB[2]), 52),
    ("cab_left", dims.EYE, (2.2, 1.30, 1.10), 78),
    ("cab_right", dims.EYE, (-2.2, 1.30, 1.10), 78),
    ("cab_back", dims.EYE, (0.1, 1.25, -2.5), 80),
    ("cab_floor", dims.EYE, (0.30, 0.35, 1.55), 70),
    ("rear_seat", (0.0, 1.55, -1.05), (0.0, 1.30, 1.6), 78),
    ("rear_door", (0.0, 1.50, 0.35), (0.0, 1.20, -2.4), 75),
]
OPEN_VIEWS = [
    ("door_open", (3.7, 1.75, 2.9), (0.6, 1.20, 1.0), 40),
    ("door_open_in", (2.6, 1.55, 0.3), (0.2, 1.10, 1.2), 55),
]


def _shot(root, matmap, teximgs, eye, tgt, fov, w, h, **kw):
    cam = PV.Camera(eye, tgt, fov=fov, w=w, h=h)
    opts = dict(RENDER)
    opts.update(kw)
    img = PR.render(root, matmap, teximgs, cam, **opts)
    return np.clip(img, 0, 255).astype(np.uint8)


def wall_x_hinge() -> float:
    """X оси петель двери (по петлям hinge_front_*)."""
    return dims.wall_x(1.0, 1.755) + 0.030


def render_views(root, matmap, teximgs, only=None):
    os.makedirs(PREVIEW_DIR, exist_ok=True)
    tiles = []
    for name, eye in VIEWS:
        if only and name not in only:
            continue
        arr = _shot(root, matmap, teximgs, eye, TARGET, 38, 800, 600)
        Image.fromarray(arr).save(os.path.join(PREVIEW_DIR, f"{name}.png"))
        tiles.append((name, arr))
        print(f"  {name}.png")
    if not only:
        h, w = tiles[0][1].shape[:2]
        sheet = Image.new("RGB", (w * 5, h * 2))
        for i, (_, t) in enumerate(tiles):
            sheet.paste(Image.fromarray(t), ((i % 5) * w, (i // 5) * h))
        sheet.save(os.path.join(PREVIEW_DIR, "all_sides.png"))
        print("  all_sides.png")

    # из салона
    for name, eye, tgt, fov in CAB_VIEWS:
        if only is not None and name not in only:
            continue
        arr = _shot(root, matmap, teximgs, eye, tgt, fov, 800, 600, fog_start=30.0, fog_end=90.0)
        Image.fromarray(arr).save(os.path.join(PREVIEW_DIR, f"{name}.png"))
        print(f"  {name}.png")

    # дверь открыта: виден салон
    from geom import m_mul, m_rot_y, m_translate
    door = root.find("door_front_L")
    keep = [row[:] for row in door.transform]
    pivot = (wall_x_hinge(), 1.755)
    door.transform = m_mul(m_translate(pivot[0], 0.0, pivot[1]),
                           m_mul(m_rot_y(math.radians(-66.0)), m_translate(-pivot[0], 0.0, -pivot[1])))
    for name, eye, tgt, fov in OPEN_VIEWS:
        if only is not None and name not in only:
            continue
        arr = _shot(root, matmap, teximgs, eye, tgt, fov, 800, 600, fog_start=30.0, fog_end=90.0)
        Image.fromarray(arr).save(os.path.join(PREVIEW_DIR, f"{name}.png"))
        print(f"  {name}.png")
    door.transform = keep

    details = [
        ("detail_wheel", (WHEEL_X + 1.7, 0.80, WHEEL_Z[0] + 1.7), (WHEEL_X, 0.55, WHEEL_Z[0])),
        ("detail_front", (2.3, 1.45, 4.1), (0.2, 1.05, 2.0)),
        ("detail_rear", (-2.3, 1.45, -4.1), (-0.2, 1.05, -2.0)),
        ("detail_door", (3.2, 1.55, 3.3), (0.95, 1.30, 1.15)),
    ]
    dt = []
    for name, eye, tgt in details:
        if only and name not in only:
            continue
        arr = _shot(root, matmap, teximgs, eye, tgt, 34, 700, 520,
                    fog_start=12.0, fog_end=40.0)
        Image.fromarray(arr).save(os.path.join(PREVIEW_DIR, f"{name}.png"))
        dt.append(arr)
        print(f"  {name}.png")
    if dt and not only:
        h2, w2 = dt[0].shape[:2]
        sheet = Image.new("RGB", (w2 * 2, h2 * 2))
        for i, t in enumerate(dt):
            sheet.paste(Image.fromarray(t), ((i % 2) * w2, (i // 2) * h2))
        sheet.save(os.path.join(PREVIEW_DIR, "details.png"))
        print("  details.png")


def render_texture_sheet(cat: dict):
    """Лист текстур — то, что уедет в Unity (с подписями, пропорции сохранены)."""
    items = [(info["tex"], T.quantize(info["gen"]())) for info in cat.values()]
    cols, cw, ch = 5, 200, 170
    rows = (len(items) + cols - 1) // cols
    sheet = Image.new("RGB", (cw * cols, ch * rows), (24, 24, 26))
    dr = ImageDraw.Draw(sheet)
    for i, (name, im) in enumerate(items):
        h, w = im.shape[:2]
        sc = min((cw - 8) / w, (ch - 24) / h)
        tw, th = max(1, int(w * sc)), max(1, int(h * sc))
        p = Image.fromarray(im).resize((tw, th), Image.NEAREST)
        x0, y0 = (i % cols) * cw, (i // cols) * ch
        sheet.paste(p, (x0 + (cw - tw) // 2, y0 + 4))
        dr.text((x0 + 6, y0 + ch - 16), f"{name} {w}x{h}", fill=(200, 200, 196))
    sheet.save(os.path.join(PREVIEW_DIR, "textures.png"))
    print(f"  textures.png ({len(items)} текстур)")


# --------------------------------------------------------------------------
def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--no-render", action="store_true")
    ap.add_argument("--spare", action="store_true", help="добавить запаску на заднюю дверь")
    ap.add_argument("--views", default="", help="только эти виды (через запятую)")
    args = ap.parse_args()

    t0 = time.time()
    verify_cockpit_constants()
    print("[1/3] текстуры.")
    cache = build_textures({})
    print(f"  {len(cache)} текстур")

    print("[2/3] модель.")
    root = build_tree(args.spare)
    verify_faces(root)
    verify_sim_centers(root)
    cat = TX.build_catalog(WEAR)
    matmap, teximgs = materials_for(cat)
    os.makedirs(MODEL_DIR, exist_ok=True)
    path = os.path.join(MODEL_DIR, "UAZ_Bukhanka.dae")
    collada.write_dae(root, path, cat, tex_dir_rel="../Textures")
    verify_dae_matrices(path, root)
    tris = sum(p.tri_count() for n in root.walk() for p in n.parts)
    print(f"  UAZ_Bukhanka.dae: {tris} треугольников")

    manifest = {
        "generated": time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime()),
        "name": "UAZ-452 «Буханка»",
        "kind": "service_vehicle",
        "wear": WEAR,
        "units": "meters",
        "upAxis": "Y",
        "triangles": tris,
        "model": "Models/UAZ_Bukhanka.dae",
        "textures": [f"{k}.png" for k in cache],
        # материал DAE -> файл текстуры (как materials в wtg_manifest.json); по нему
        # браузерный просмотр (tools/uaz/viewer) не зависит от разбора эффектов COLLADA
        "materials": [
            {"name": key, "texture": f"Textures/{info['tex']}.png",
             "metresPerTile": info["mpt"]}
            for key, info in cat.items()
        ],
        "wheels": {k: [x, WHEEL_R, z] for k, (x, z) in WHEEL_POS.items()},
        "wheelRadius": WHEEL_R,
        "wheelWidth": WHEEL_W,
        "track": WHEEL_X * 2,
        "wheelbase": WHEEL_Z[0] - WHEEL_Z[1],
        "nodes": [
            {"name": n.name, "role": n.meta.get("role", ""),
             "triangles": sum(p.tri_count() for p in n.parts)}
            for n in root.walk()
        ],
    }
    with open(os.path.join(OUT, "manifest.json"), "w", encoding="utf-8") as f:
        json.dump(manifest, f, indent=2, ensure_ascii=False)

    if not args.no_render:
        print("[3/3] рендеры.")
        only = {v for v in args.views.split(",") if v} or None
        render_views(root, matmap, teximgs, only)
        if not only:
            render_texture_sheet(cat)
    print(f"готово за {time.time() - t0:.1f}с -> {OUT}")


if __name__ == "__main__":
    main()
