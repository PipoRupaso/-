"""
field.py — карта поля: холмистый рельеф, площадки под ВЭУ и грунтовые дороги.

Генерируется один раз, результат кладётся в ассеты, чтобы превью и Unity
читали одно и то же:

  Assets/WindTurbinePark/field.json         — высоты (сетка), точки ВЭУ, дороги
  Assets/WindTurbinePark/Textures/field_*.png — трава, грунтовка, склон
  docs/preview/field_map.png                — карта сверху с номерами машин

Высоты в field.json — целые в дециметрах (значение 123 = 12.3 м), сетка
равномерная: 1 = 1 м, Y вверх, как у самих моделей.

Запуск: python3 tools/wtg/field.py
"""
from __future__ import annotations

import json
import math
import os
import sys

import numpy as np
from PIL import Image

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
REPO = os.path.abspath(os.path.join(HERE, "..", ".."))
ASSETS = os.path.join(REPO, "Assets", "WindTurbinePark")
TEX = os.path.join(ASSETS, "Textures")
DOCS = os.path.join(REPO, "docs", "preview")

import texture as T
import variants as V

# --- параметры поля --------------------------------------------------------
# МАСШТАБ ×10: карта выросла с 640 м до 6400 м по стороне, расстояния между
# машинами — с 108 м до 1080 м. Рельеф тоже растянут (см. heightmap), иначе
# поле выглядело бы плоским: те же 130 м перепада на 6.4 км — это ничто.
WORLD = 10.0           # общий множитель карты
FIELD = 640.0 * WORLD  # размер карты, м
GRID = 321             # узлов сетки по стороне (шаг 20 м)
PAD_R = 14.5           # ровная площадка под ВЭУ, радиус (не масштабируется)
BLEND_R = 24.5         # радиус сглаживания площадки в рельеф (14.5 ровно + 10 переход)
MIN_SPACING = 108.0 * WORLD   # минимальное расстояние между машинами, м
ROAD_HALF = 2.6        #半 ширина грунтовки, м
ROAD_LEVEL = 4.0       # в каком радиусе выравнивать полотно
REL_STEP = FIELD / (GRID - 1)   # шаг сетки, м


# ---------------------------------------------------------------------------
#  Шум: непериодический value-noise с гладкой интерполяцией
# ---------------------------------------------------------------------------
def _smooth(t):
    return t * t * (3.0 - 2.0 * t)


def _lattice(shape, cell_m, seed):
    """Случайная решётка с шагом cell_m (м) + билинейная гладкая выборка."""
    step = cell_m
    n = int(math.ceil(FIELD / step)) + 2
    r = np.random.default_rng(seed)
    g = r.random((n, n)).astype(np.float32)
    xs = np.arange(shape[1]) * (FIELD / (shape[1] - 1)) / step
    zs = np.arange(shape[0]) * (FIELD / (shape[0] - 1)) / step
    xi = np.floor(xs).astype(int)
    zi = np.floor(zs).astype(int)
    fx = _smooth(xs - xi).astype(np.float32)
    fz = _smooth(zs - zi).astype(np.float32)
    a = g[np.ix_(zi, xi)]
    b = g[np.ix_(zi, xi + 1)]
    c = g[np.ix_(zi + 1, xi)]
    d = g[np.ix_(zi + 1, xi + 1)]
    top = a * (1 - fx)[None, :] + b * fx[None, :]
    bot = c * (1 - fx)[None, :] + d * fx[None, :]
    return top * (1 - fz)[:, None] + bot * fz[:, None]


def heightmap(shape=(GRID, GRID)) -> np.ndarray:
    """Рельеф: пологие холмы + средние складки + мелкая рябь.

    Все «длины волн» и амплитуды умножены на WORLD: на карте 6.4 × 6.4 км
    холмы должны быть километровыми и высокими (до ~130 м), иначе поле
    выглядит плоским столом.
    """
    big = _lattice(shape, 168.0 * WORLD, 5501) - 0.5
    mid = _lattice(shape, 74.0 * WORLD, 5502) - 0.5
    small = _lattice(shape, 31.0 * WORLD, 5503) - 0.5
    h = big * 26.0 * WORLD + mid * 17.0 * WORLD + small * 5.0 * WORLD
    # «гребни»: мягкое возвышение над долинами, чтобы были читаемые холмы
    ridge = np.clip(np.abs(_lattice(shape, 120.0 * WORLD, 5504) - 0.5) * 2.0, 0, 1)
    h += (ridge ** 1.5) * 15.0 * WORLD
    # общий наклон: поле плавно поднимается к северо-востоку
    yy, xx = np.mgrid[0:shape[0], 0:shape[1]]
    u = xx / (shape[1] - 1)
    v = yy / (shape[0] - 1)
    h += (u * 0.45 + v * 0.30) * 7.0 * WORLD
    # края поля мягко опускаются — карта не «обрывается» стеной
    edge = np.minimum(np.minimum(u, 1 - u), np.minimum(v, 1 - v)) * 2.0
    h *= np.clip(edge * 1.7, 0.45, 1.0)
    return (h - h.mean()).astype(np.float32)


def grid_to_world(ix, iz, shape=(GRID, GRID)):
    step = FIELD / (shape[1] - 1)
    return -FIELD * 0.5 + ix * step, -FIELD * 0.5 + iz * step


# ---------------------------------------------------------------------------
#  Точки установки ВЭУ
# ---------------------------------------------------------------------------
def pick_sites(h: np.ndarray, count: int = 9):
    """Девять площадок на возвышенностях, не ближе MIN_SPACING друг к другу."""
    n = h.shape[0]
    step = FIELD / (n - 1)
    cand = []
    margin = 70.0 * WORLD
    for iz in range(4, n - 4, 3):
        for ix in range(4, n - 4, 3):
            x, z = grid_to_world(ix, iz, h.shape)
            if abs(x) > FIELD * 0.5 - margin or abs(z) > FIELD * 0.5 - margin:
                continue
            # ровность места: на крутом склоне машину не ставят
            sl = abs(h[iz + 1, ix] - h[iz - 1, ix]) + abs(h[iz, ix + 1] - h[iz, ix - 1])
            score = h[iz, ix] - sl * 2.4
            cand.append((score, x, z))
    cand.sort(reverse=True)
    sites = []
    for score, x, z in cand:
        if all(math.hypot(x - s["x"], z - s["z"]) > MIN_SPACING for s in sites):
            sites.append({"x": x, "z": z})
        if len(sites) == count:
            break
    # разложить по порядку «юго-запад -> северо-восток», чтобы нумерация
    # на карте читалась как маршрут обхода
    sites.sort(key=lambda s: (round((s["z"] + FIELD * 0.5) / (140.0 * WORLD)), s["x"]))
    return sites


def flatten(h: np.ndarray, sites, shape=(GRID, GRID)):
    """Площадки: ровный пятачок под фундамент + плавный переход в рельеф."""
    out = h.copy()
    n = h.shape[0]
    step = FIELD / (n - 1)
    xs = np.arange(n) * step - FIELD * 0.5
    X, Z = np.meshgrid(xs, xs)
    for s in sites:
        d = np.hypot(X - s["x"], Z - s["z"])
        w = np.clip((BLEND_R - d) / (BLEND_R - PAD_R), 0, 1)
        w = _smooth(w)
        s["y"] = float(h[int((s["z"] + FIELD * 0.5) / step),
                         int((s["x"] + FIELD * 0.5) / step)])
        out = out * (1 - w) + s["y"] * w
    return out


# ---------------------------------------------------------------------------
#  Дороги: связное дерево между площадками + выход к краю карты
# ---------------------------------------------------------------------------
def build_roads(sites):
    pts = [(s["x"], s["z"]) for s in sites]
    # выход к южному краю — «въезд» на поле
    entry = (min(p[0] for p in pts) + 40.0, -FIELD * 0.5 + 6.0)
    nodes = pts + [entry]
    n = len(nodes)
    edges = []
    used = {len(nodes) - 1}
    while len(used) < n:
        best = None
        for i in used:
            for j in range(n):
                if j in used:
                    continue
                d = math.dist(nodes[i], nodes[j])
                if best is None or d < best[0]:
                    best = (d, i, j)
        d, i, j = best
        edges.append((i, j))
        used.add(j)
    polylines = []
    for i, j in edges:
        a = np.array(nodes[i], np.float64)
        b = np.array(nodes[j], np.float64)
        L = float(np.linalg.norm(b - a))
        k = max(2, int(L / 12.0))
        t = np.linspace(0, 1, k + 1)
        seg = a[None, :] * (1 - t)[:, None] + b[None, :] * t[:, None]
        # лёгкая кривизна, чтобы дорога не была линейкой
        nrm = np.array([-(b - a)[1], (b - a)[0]]) / max(1e-6, L)
        wob = np.sin(t * math.pi * (1.5 + (i + j) % 3)) * min(9.0, L * 0.05)
        seg = seg + nrm[None, :] * wob[:, None]
        polylines.append(seg)
    return polylines, entry


def grade_roads(h: np.ndarray, polylines):
    """Срезать полотно: в коридоре дороги высота тянется к высоте трассы."""
    n = h.shape[0]
    step = FIELD / (n - 1)
    out = h.copy()
    for line in polylines:
        # высота вдоль трассы — сглаженная выборка рельефа
        ys = []
        for x, z in line:
            ix = int(np.clip((x + FIELD * 0.5) / step, 0, n - 1))
            iz = int(np.clip((z + FIELD * 0.5) / step, 0, n - 1))
            ys.append(out[iz, ix])
        ys = np.array(ys, np.float32)
        k = 5
        pad = np.pad(ys, k, mode="edge")
        ker = np.ones(2 * k + 1, np.float32) / (2 * k + 1)
        ys = np.convolve(pad, ker, mode="same")[k:-k]
        for (x, z), y in zip(line, ys):
            r0 = ROAD_LEVEL + ROAD_HALF
            ix0 = int(np.clip((x - r0 + FIELD * 0.5) / step, 0, n - 1))
            ix1 = int(np.clip((x + r0 + FIELD * 0.5) / step, 0, n - 1))
            iz0 = int(np.clip((z - r0 + FIELD * 0.5) / step, 0, n - 1))
            iz1 = int(np.clip((z + r0 + FIELD * 0.5) / step, 0, n - 1))
            if ix1 <= ix0 or iz1 <= iz0:
                continue
            xs = np.arange(ix0, ix1 + 1) * step - FIELD * 0.5
            zs = np.arange(iz0, iz1 + 1) * step - FIELD * 0.5
            X, Z = np.meshgrid(xs, zs)
            d = np.hypot(X - x, Z - z)
            w = _smooth(np.clip((r0 - d) / (r0 - ROAD_HALF * 0.6), 0, 1))
            blk = out[iz0:iz1 + 1, ix0:ix1 + 1]
            out[iz0:iz1 + 1, ix0:ix1 + 1] = blk * (1 - w) + y * w
    return out


# ---------------------------------------------------------------------------
#  Текстуры поля
# ---------------------------------------------------------------------------
def grass_field_tex(seed=7101):
    """Земля в тон траве: тот же зелёный, что у кустиков.

    Раньше тайл был светлее и сильно «синее» кустиков: на стыке получалась
    выжженная серая земля с зелёными пучками. Теперь палитра снята прямо с
    шейдера травы: у травинки в кадре средний альбедо ≈ (0.06, 0.16, 0.01) в
    линейном пространстве, значит и земля должна быть тёмной и насыщенно
    зелёной, с очень малым синим.

    В тайл добавлен СИЛУЭТ травы: пятна-кустики 2–4 м и штрихи одиночных
    травинок 0.5–1.4 м. Вдали, где instanced-трава уже не рисуется, поле
    выглядит заросшим, а не лысым.
    """
    s = 256
    # базовый тон: как низ травинки, но чуть светлее — иначе поле «проваливается»
    img = T.vgrad((s, s), np.array([74, 116, 40], np.float32),
                  np.array([62, 100, 34], np.float32), 1.0)
    # крупные пятна: где трава гуще (светлее) и где реже (темнее)
    n = T.fbm(s, s, 5, 4, seed=seed)
    img = T.mix(img, np.array([92, 140, 50], np.float32),
                np.clip((n - 0.46) * 2.1, 0, 1) * 0.55)
    img = T.mix(img, np.array([46, 82, 26], np.float32),
                np.clip((0.46 - n) * 2.1, 0, 1) * 0.45)
    # сухие проплешины — редко и мягко, иначе снова «выжженное поле»
    n3 = T.fbm(s, s, 3, 3, seed=seed + 23)
    img = T.mix(img, np.array([104, 102, 60], np.float32),
                np.clip((n3 - 0.76) * 4, 0, 1) * 0.20)
    # ---- силуэт травы ------------------------------------------------
    # пятна-кустики 2…4 м: тайл 8 м, значит пятно ~0.2 его ширины
    c = T.fbm(s, s, 9, 3, seed=seed + 57)
    clump = np.clip((c - 0.52) * 3.4, 0, 1)
    img = T.mix(img, np.array([104, 152, 58], np.float32), clump * 0.40)
    c2 = T.fbm(s, s, 15, 2, seed=seed + 71)
    img = T.mix(img, np.array([50, 86, 28], np.float32),
                np.clip((0.44 - c2) * 3.2, 0, 1) * 0.30)
    # ---- штрих настоящих травинок -----------------------------------
    # Короткие вертикальные штрихи с переносом через край тайла (иначе на
    # стыках видна сетка). Тайл 8 м => 1 px ≈ 3 см, штрих 18–46 px — это
    # 0.5–1.4 м, ровно высота травинки в поле.
    r = np.random.default_rng(seed + 91)
    strokes = np.zeros((s, s), np.float32)
    for _ in range(2600):          # было 1500: вдали силуэт не читался
        bx = int(r.integers(0, s))
        by = int(r.integers(0, s))
        hgt = int(r.integers(26, 74))   # 0.8–2.3 м вместо 0.5–1.4
        lean = int(r.integers(-4, 5))
        bright = 1.0 if r.random() > 0.42 else -1.0            # светлее/темнее
        thick = 1 if r.random() > 0.35 else 2
        for k in range(hgt):
            t = k / max(1, hgt - 1)
            x = bx + int(round(lean * t * t))
            y = (by - k) % s                                   # перенос по Y
            w = max(1, int(round(thick * (1.0 - 0.8 * t))))
            for dx in range(-(w // 2), w // 2 + 1):
                xx = (x + dx) % s
                a = (1.0 - 0.55 * t) * (0.55 + 0.45 * (bright * 0.5 + 0.5))
                strokes[y, xx] = max(strokes[y, xx], a)
    up = np.clip(strokes, 0, 1)
    img = T.mix(img, np.array([124, 176, 70], np.float32), up * 0.55)   # светлее
    down = np.clip(1.0 - strokes * 1.6, 0, 1)
    img = T.mix(img, np.array([38, 68, 22], np.float32), down * 0.26)   # темнее

    # ---- оттенок цветов ------------------------------------------------
    # Прошлая правка сделала землю ровно в тон траве, и вдали поле стало
    # однородным зелёным. Добавляем едва заметные пятна тёплых и белых
    # оттенков — те же цвета, что у ромашки, лютика и клевера. Пятна мелкие
    # и очень слабые (6–9 %), поэтому это читается как «луг в цвету», а не
    # как цветные кляксы на земле.
    warm = T.fbm(s, s, 24, 3, seed=seed + 131)      # мелкие пятна ~0.3–0.7 м
    patch = np.clip((warm - 0.62) * 3.6, 0, 1)
    img = T.mix(img, np.array([199, 190, 118], np.float32), patch * 0.14)

    warm2 = T.fbm(s, s, 11, 2, seed=seed + 149)     # пятна покрупнее, ~1.5 м
    patch2 = np.clip((warm2 - 0.66) * 3.4, 0, 1)
    img = T.mix(img, np.array([216, 208, 152], np.float32), patch2 * 0.11)

    # редкие «ромашковые» точки: белые, 1–2 px, чтобы на дальнем плане поле
    # слегка рябило светлым — именно это видно с холмов
    r2 = np.random.default_rng(seed + 167)
    white = np.array([238, 234, 200], np.float32)
    for _ in range(240):
        # пятнышко 2×2, а не одиночный пиксель: одиночный съедается мип-уровнем
        # и вдали просто исчезает
        px = int(r2.integers(0, s - 1))
        py = int(r2.integers(0, s - 1))
        img[py:py + 2, px:px + 2] = img[py:py + 2, px:px + 2] * 0.35 + white * 0.65
    return T.add_noise(img, 3.0, seed=41)


def track_field_tex(seed=7201):
    """Грунтовка: две колеи, гравий, пыль."""
    s = 256
    img = T.vgrad((s, s), np.array([126, 116, 96], np.float32),
                  np.array([104, 96, 80], np.float32), 0.6)
    n = T.fbm(s, s, 9, 4, seed=seed)
    img = T.mix(img, np.array([88, 82, 70], np.float32),
                np.clip((n - 0.52) * 2.4, 0, 1) * 0.5)
    s2 = T.periodic_noise(s, s, 128, seed + 7, smooth=False)
    img = img * (0.90 + 0.20 * s2[..., None])
    # колеи вдоль V
    v = np.arange(s, dtype=np.float32)[:, None]
    for c in (s * 0.34, s * 0.66):
        w = np.clip(1.0 - np.abs(v - c) / 9.0, 0, 1)
        img = T.mix(img, img * 0.74, w * 0.85)
    # камешки
    r = np.random.default_rng(seed + 3)
    for _ in range(140):
        x = int(r.integers(0, s))
        y = int(r.integers(0, s))
        c = 1.35 if r.random() > 0.5 else 0.68
        img[y:y + 2, x:x + 2] *= c
    return T.add_noise(img, 4.0, seed=42)


def rock_field_tex(seed=7301):
    """Крутые склоны: дернина с камнями, чтобы холмы не были однотонными."""
    img = grass_field_tex(seed)
    s = img.shape[0]
    n = T.fbm(s, s, 7, 4, seed=seed + 5)
    img = T.mix(img, np.array([124, 120, 108], np.float32),
                np.clip((n - 0.58) * 3, 0, 1) * 0.55)
    return T.add_noise(img, 4.0, seed=43)


def far_meadow_tex(seed=7400):
    """Дальний луг: ЗАПЕЧЁННАЯ и РАЗМЫТАЯ плитка 8×8 м для дальней травы.

    Зачем. Настоящий кустик на 200–700 м занимает меньше пикселя, а стоит
    столько же, сколько ближний: вершины, выборка текстуры, альфа-отсечка.
    Поэтому дальше ~200 м трава превращается в редкую рябь, а поле за ней —
    в плоскую заливку земли с резкой границей.

    Здесь тот же луг, но нарисованный ЗАРАНЕЕ: 256 px на 8 м (1 px ≈ 3 см),
    травинки и куртины 0.5–2 м, мягкие пятна густоты. Рисуется крупно (1024)
    и уменьшается Ланцошем — это и есть запечённое размытие: альфа-края
    перемешаны с фоном. Вдали плитка ложится ровным ковром, и её не отличить
    от instanced-травы рядом (усреднённый цвет совпадает с тайлом земли,
    иначе на стыке будет шов).

    Плитка бесшовная: всё, что выходит за край, переносится на другую сторону.
    Генерируется здесь, а не в grass_tex.py, потому что это текстура ПОЛЯ:
    та же палитра, что у field_grass (иначе ковёр и земля разного тона).
    """
    rng = np.random.default_rng(seed)
    S = 1024
    from PIL import ImageDraw, ImageFilter
    base = Image.new("RGB", (S, S), (74, 112, 44))
    # пятна густоты рисуем НА ОТДЕЛЬНОМ СЛОЕ с полупрозрачностью и размываем:
    # иначе после уменьшения видны отдельные кружки («пузыри»), а нам нужен
    # именно запечённый, мягкий переход между густой и редкой травой
    layer = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    d = ImageDraw.Draw(layer)

    # 1. пятна густоты: каждое собрано из десятка наложенных кружков — край
    #    рваный, как у куртины
    for _ in range(46):
        cx, cy = rng.uniform(0, S), rng.uniform(0, S)
        brighter = rng.random() > 0.45
        col_base = (100, 144, 60) if brighter else (50, 82, 31)
        alpha = int(rng.uniform(120, 210))
        for _k in range(int(rng.integers(7, 15))):
            a = rng.uniform(0, 6.2832)
            dist = rng.uniform(0, 0.055) * S
            bx, by = cx + math.cos(a) * dist, cy + math.sin(a) * dist * 0.8
            r = rng.uniform(0.02, 0.06) * S
            shade = rng.uniform(0.94, 1.06)
            col = tuple(min(255, int(c * shade)) for c in col_base) + (alpha,)
            for ox in (-S, 0, S):
                for oy in (-S, 0, S):
                    x, y = bx + ox, by + oy
                    if x < -r or x > S + r or y < -r or y > S + r:
                        continue
                    d.ellipse((x - r, y - r * 0.8, x + r, y + r * 0.8), fill=col)
    layer = layer.filter(ImageFilter.GaussianBlur(14))
    base = Image.alpha_composite(base.convert("RGBA"), layer).convert("RGB")
    d = ImageDraw.Draw(base)

    # 2. травинки: короткие штрихи 0.3–0.8 м с переносом через край
    for _ in range(520):
        x, y = rng.uniform(0, S), rng.uniform(0, S)
        hgt = rng.uniform(0.03, 0.10) * S
        lean = rng.uniform(-0.02, 0.02) * S
        w = rng.uniform(0.003, 0.009) * S
        straw = rng.random() < 0.12
        low = (56, 90, 37)
        high = (166, 168, 106) if straw else (134, 178, 86)
        prev = None
        for j in range(6):
            t = j / 5.0
            px, py = x + lean * t * t, y - hgt * t
            pw = max(1.0, w * (1.0 - 0.7 * t))
            col = tuple(int(low[c] + (high[c] - low[c]) * t) for c in range(3))
            if prev is not None:
                x0, y0, pw0 = prev
                for ox in (0, -S, S):
                    for oy in (0, -S, S):
                        d.polygon([(x0 + ox - pw0, y0 + oy), (x0 + ox + pw0, y0 + oy),
                                   (px + ox + pw, py + oy), (px + ox - pw, py + oy)], fill=col)
            prev = (px, py, pw)

    # 3. редкие светлые точки: вдали кончики «рябят» на солнце — без них ковёр
    #    выглядит крашеным в один цвет
    for _ in range(420):
        x, y = rng.uniform(0, S), rng.uniform(0, S)
        r = rng.uniform(0.002, 0.005) * S
        d.ellipse((x - r, y - r, x + r, y + r), fill=(152, 188, 106))

    # лёгкое размытие ПЕРЕД уменьшением: у травинок нет резкой кромки, и на
    # дальнем плане плитка сливается, а не «звенит» пикселями
    base = base.filter(ImageFilter.GaussianBlur(2.5))
    img = np.asarray(base.resize((256, 256), Image.LANCZOS)).astype(np.float32)

    # ТОН ПОД ЗЕМЛЮ. На стыке ковра и земли (а он проходит прямо через кадр)
    # разница среднего цвета в 10 % читается полосой. Поэтому приводим
    # средний цвет плитки к среднему цвету тайла земли той же карты: тон
    # совпадает по построению, а не «на глаз по скриншоту».
    ground = grass_field_tex()
    a = img.reshape(-1, 3).mean(axis=0)
    b = ground.reshape(-1, 3).mean(axis=0)
    gain = np.clip(b / np.maximum(a, 1.0), 0.75, 1.35)
    return np.clip(img * gain, 0, 255)


def write_textures():
    os.makedirs(TEX, exist_ok=True)
    out = {}
    for name, fn in (("field_grass", grass_field_tex),
                     ("field_track", track_field_tex),
                     ("field_rock", rock_field_tex),
                     ("field_meadow_far", far_meadow_tex)):
        img = T.quantize(fn())
        Image.fromarray(img, "RGB").save(os.path.join(TEX, name + ".png"))
        out[name] = f"Textures/{name}.png"
    return out


# ---------------------------------------------------------------------------
#  Карта сверху (hillshade + номера)
# ---------------------------------------------------------------------------
def draw_map(h, sites, polylines, path, contours=True):
    n = h.shape[0]
    px = 900
    hs = h - h.min()
    hs = hs / max(1e-6, hs.max())
    # освещение с северо-запада; усиленное, чтобы рельеф читался на карте
    gy, gx = np.gradient(h, FIELD / (n - 1))
    shade = np.clip(0.86 + (-gx * 1.05 - gy * 0.85) * 0.55, 0.62, 1.28)
    base = np.zeros((n, n, 3), np.float32)
    lowc = np.array([116, 128, 78], np.float32)
    hic = np.array([196, 194, 148], np.float32)
    base = lowc[None, None, :] * (1 - hs[..., None]) + hic[None, None, :] * hs[..., None]
    img = base * shade[..., None]
    # вода/низины чуть темнее
    img = T.mix(img, np.array([104, 122, 108], np.float32), np.clip((0.14 - hs) * 4, 0, 1) * 0.45)
    # горизонтали через 5 м — читаемость склонов
    if contours:
        step_c = 5.0
        # горизонтали считаем по сглаженному рельефу: на срезах дороги
        # иначе получаются тёмные кляксы вместо линий
        hh = h.copy()
        for _ in range(2):
            hh = (hh + np.roll(hh, 1, 0) + np.roll(hh, -1, 0)
                  + np.roll(hh, 1, 1) + np.roll(hh, -1, 1)) / 5.0
        k = np.round(hh / step_c)
        edge = np.zeros_like(h, bool)
        edge[:, :-1] |= k[:, :-1] != k[:, 1:]
        edge[:-1, :] |= k[:-1, :] != k[1:, :]
        edge[:, 1:] |= k[:, 1:] != k[:, :-1]
        edge[1:, :] |= k[1:, :] != k[:-1, :]
        img[edge] = img[edge] * 0.80 + np.array([84, 92, 62], np.float32) * 0.20
    im = Image.fromarray(np.clip(img, 0, 255).astype(np.uint8)).resize((px, px), Image.BICUBIC)

    from PIL import ImageDraw, ImageFont
    d = ImageDraw.Draw(im)
    fpath = "/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf"
    f_big = ImageFont.truetype(fpath, 15) if os.path.exists(fpath) else None
    f_small = ImageFont.truetype(fpath, 12) if os.path.exists(fpath) else None

    def to_px(x, z):
        return ((x + FIELD * 0.5) / FIELD * px, (z + FIELD * 0.5) / FIELD * px)

    # дороги
    for line in polylines:
        pts = [to_px(x, z) for x, z in line]
        d.line(pts, fill=(150, 132, 104), width=5, joint="curve")
    # площадки и номера
    for s in sites:
        cx, cy = to_px(s["x"], s["z"])
        r = PAD_R / FIELD * px
        d.ellipse([cx - r, cy - r, cx + r, cy + r], fill=(186, 178, 158),
                  outline=(88, 84, 72), width=2)
        # ротор (схематично)
        rr = 21.0 / FIELD * px
        d.ellipse([cx - rr, cy - rr, cx + rr, cy + rr], outline=(120, 116, 104), width=1)
        d.line([cx - rr, cy, cx + rr, cy], fill=(120, 116, 104), width=1)
        d.line([cx, cy - rr, cx, cy + rr], fill=(120, 116, 104), width=1)
        d.ellipse([cx - 11, cy - 11, cx + 11, cy + 11], fill=(150, 40, 30),
                  outline=(245, 240, 230), width=2)
        num = str(s["id"])
        tw = d.textlength(num, font=f_big) if f_big else d.textlength(num)
        d.text((cx - tw / 2, cy - 8), num, fill=(255, 250, 240), font=f_big)
    # масштабная линейка
    sx, sy = 24, px - 30
    L = 500.0 / FIELD * px   # 500 м
    d.rectangle([sx, sy, sx + L, sy + 5], fill=(240, 236, 226))
    d.text((sx, sy - 18), "500 м", fill=(240, 236, 226), font=f_small)
    d.text((px - 214, 18), f"поле {FIELD/1000:g} × {FIELD/1000:g} км",
           fill=(238, 234, 224), font=f_small)
    d.text((18, 18), "N", fill=(238, 234, 224), font=f_big)
    d.line([24, 46, 24, 34], fill=(238, 234, 224), width=2)
    d.polygon([(24, 26), (20, 36), (28, 36)], fill=(238, 234, 224))
    os.makedirs(os.path.dirname(path), exist_ok=True)
    im.save(path)


# ---------------------------------------------------------------------------
#  3D-обзор поля (наш собственный растеризатор, то же, что в DOCX)
# ---------------------------------------------------------------------------
def render_overview(h, sites, polylines, path):
    import preview as PV
    import turbine as TB
    import materials as M
    from geom import Node, Part

    root = Node("field")
    terr = root.add("terrain")
    part = terr.part("terrain_mesh", "field_grass", smooth=True)
    n = h.shape[0]
    step = FIELD / (n - 1)
    # для обзора хватает каждого второго узла: 10 000 полигонов вместо 40 000
    stride = 2
    # треугольники сетки; UV в метрах (тайл 8 м задаётся mpt)
    Vg = np.zeros((n, n, 3), np.float32)
    for iz in range(n):
        for ix in range(n):
            Vg[iz, ix] = (ix * step - FIELD * 0.5, h[iz, ix], iz * step - FIELD * 0.5)
    pos = {}
    for iz in range(0, n, stride):
        for ix in range(0, n, stride):
            pos[(ix, iz)] = tuple(float(q) for q in Vg[iz, ix])
    for iz in range(0, n - 1, stride):
        for ix in range(0, n - 1, stride):
            q = [pos[(ix, iz)], pos[(ix + stride, iz)],
                 pos[(ix + stride, iz + stride)], pos[(ix, iz + stride)]]
            part.add_poly(q, [(a[0] / 8.0, a[2] / 8.0) for a in q])
    # дороги — лента по рельефу
    road = terr.part("road_mesh", "field_track", smooth=True)

    def h_at(x, z):
        # билинейно: иначе полотно дороги идёт «ступеньками» по сетке 3.2 м
        fx = float(np.clip((x + FIELD * 0.5) / step, 0, n - 1.001))
        fz = float(np.clip((z + FIELD * 0.5) / step, 0, n - 1.001))
        ix, iz = int(fx), int(fz)
        tx, tz = fx - ix, fz - iz
        a = h[iz, ix] * (1 - tx) + h[iz, ix + 1] * tx
        b = h[iz + 1, ix] * (1 - tx) + h[iz + 1, ix + 1] * tx
        return float(a * (1 - tz) + b * tz) + 0.16

    for line in polylines:
        # сгущаем: полотно должно повторять рельеф, иначе «лестница»
        dense = []
        for k in range(len(line) - 1):
            a = np.array(line[k], np.float64)
            b = np.array(line[k + 1], np.float64)
            L = float(np.linalg.norm(b - a))
            m = max(1, int(L / 2.5))
            for q in range(m):
                dense.append(a + (b - a) * (q / m))
        dense.append(np.array(line[-1], np.float64))
        for k in range(len(dense) - 1):
            a = dense[k]
            b = dense[k + 1]
            dvec = b - a
            L = float(np.linalg.norm(dvec))
            if L < 1e-3:
                continue
            nrm = np.array([-dvec[1], dvec[0]]) / L * ROAD_HALF
            q = [(a[0] + nrm[0], h_at(a[0] + nrm[0], a[1] + nrm[1]), a[1] + nrm[1]),
                 (a[0] - nrm[0], h_at(a[0] - nrm[0], a[1] - nrm[1]), a[1] - nrm[1]),
                 (b[0] - nrm[0], h_at(b[0] - nrm[0], b[1] - nrm[1]), b[1] - nrm[1]),
                 (b[0] + nrm[0], h_at(b[0] + nrm[0], b[1] + nrm[1]), b[1] + nrm[1])]
            road.add_quad(q[0], q[1], q[2], q[3],
                          (0, 0), (ROAD_HALF * 2 / 4.0, 0),
                          (ROAD_HALF * 2 / 4.0, L / 4.0), (0, L / 4.0))

    mats = {
        "field_grass": {"tex": "field_grass", "mpt": 8.0},
        "field_track": {"tex": "field_track", "mpt": 6.0},
    }
    texes = {"field_grass": T.quantize(grass_field_tex()),
             "field_track": T.quantize(track_field_tex())}

    # машины: LOD1, чтобы рендер не считался минутами
    for s in sites:
        v = V.get(s["id"])
        one = TB.build_turbine(v)
        TB.apply_lod(one, 1)
        TB.merge_static(one)
        # вставить узлы модели с поворотом площадки и посадкой на рельеф
        from geom import m_compose, m_mul
        Mx = m_compose((s["x"], s["y"], s["z"]), (0, s["yaw"], 0))
        stack = [(c, m_mul(Mx, c.transform)) for c in one.children]
        while stack:
            node, MT = stack.pop()
            for p in node.parts:
                np_ = Part(p.name, p.material, p.smooth)
                from geom import m_apply
                np_.verts = [m_apply(MT, q) for q in p.verts]
                np_.faces = list(p.faces)
                np_.uv_faces = list(p.uv_faces)
                holder = root.find("site_" + str(s["id"]))
            if holder is None:
                holder = root.add("site_" + str(s["id"]))
            holder.parts.append(np_)
            for c in node.children:
                stack.append((c, m_mul(MT, c.transform)))
        # материалы машины уже в каталоге генератора
        cat = M.build_catalog(v.wear, v.paint, v.paint2, v.number)
        for k, val in cat.items():
            mats[k] = {"tex": val["tex"], "mpt": val["mpt"]}
            if val["tex"] not in texes:
                texes[val["tex"]] = T.quantize(val["gen"]())

    # подложка вокруг поля: без неё карта «висит» в воздухе
    outer = root.add("outer").part("outer_mesh", "field_grass")
    e = FIELD * 0.62
    yml = float(h.min()) - 0.6
    outer.add_quad((-e, yml, -e), (e, yml, -e), (e, yml, e), (-e, yml, e),
                   (0, 0), (e * 2 / 8, 0), (e * 2 / 8, e * 2 / 8), (0, e * 2 / 8))

    cam = PV.Camera((-148.0, 62.0, 152.0), (10.0, 30.0, -12.0),
                    fov=54, w=1280, h=760)
    img = PV.render(root, mats, texes, cam, bg=None, fog=(178, 186, 186),
                    fog_start=420.0, fog_end=1500.0, ambient=0.56, ssao=True)
    Image.fromarray(np.clip(img, 0, 255).astype(np.uint8)).save(path)


# ---------------------------------------------------------------------------
def main():
    h = heightmap()
    sites = pick_sites(h)
    h = flatten(h, sites)
    polylines, entry = build_roads(sites)
    h = grade_roads(h, polylines)
    h = flatten(h, sites)   # площадки снова ровные после планировки дорог
    # лёгкое сглаживание: убирает «стенки» по краям полотна и шипы шума
    for _ in range(3):
        h = (h * 4.0 + np.roll(h, 1, 0) + np.roll(h, -1, 0)
             + np.roll(h, 1, 1) + np.roll(h, -1, 1)) / 8.0

    # номера состояний, поворот, состояние
    for i, s in enumerate(sites, start=1):
        v = V.get(i)
        s["id"] = i
        s["name"] = v.name
        s["wear"] = v.wear
        # машины стоят «по ветру» каждая со своим малым отклонением
        s["yaw"] = round(((i * 47) % 360) - 180.0 + 12.0, 1)

    tex = write_textures()
    data = {
        "units": "metres",
        "size": FIELD,
        "grid": GRID,
        "spacing": FIELD / (GRID - 1),
        "heightUnit": "decimetres",
        "heights": np.round(h * 10).astype(int).ravel().tolist(),
        "textures": tex,
        "roadHalfWidth": ROAD_HALF,
        "roads": [[[round(float(x), 1), round(float(z), 1)] for x, z in line]
                  for line in polylines],
        "sites": [{k: (round(v, 2) if isinstance(v, float) else v)
                   for k, v in s.items()} for s in sites],
        "entry": [round(entry[0], 1), round(entry[1], 1)],
    }
    with open(os.path.join(ASSETS, "field.json"), "w") as f:
        json.dump(data, f, ensure_ascii=False, separators=(",", ":"))

    draw_map(h, sites, polylines, os.path.join(DOCS, "field_map.png"))
    render_overview(h, sites, polylines, os.path.join(DOCS, "field_overview.png"))
    print(f"  поле: {FIELD:.0f}×{FIELD:.0f} м, сетка {GRID}×{GRID}")
    for s in sites:
        print(f"   WTG_{s['id']:02d}  x {s['x']:7.1f}  z {s['z']:7.1f}  "
              f"y {s['y']:6.1f}  yaw {s['yaw']:6.1f}°  износ {s['wear']}")
    print("  field.json + текстуры поля + field_map.png + field_overview.png — готово")
    return data


if __name__ == "__main__":
    main()
