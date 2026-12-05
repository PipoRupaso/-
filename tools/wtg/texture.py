"""
texture.py — генератор тайлящихся ретро-текстур (PS1-стиль, но чище).

Принципы:
  * базовый размер 128x128 (крупные поверхности — 256);
  * периодический шум (текстура бесшовна при repeat);
  * ограниченная палитра: квантование до 5 бит на канал + упорядоченный
    дизеринг Байера 4x4 — «тот самый» вид PS1;
  * никакого сглаживания: рисунок рисуется попиксельно.

Каждый материал описывается в materials.py: имя, имя текстуры, сколько
метров поверхности занимает один тайл, металличность/шероховатость.
"""
from __future__ import annotations

import math
import os
from dataclasses import dataclass

import numpy as np
from PIL import Image

TEX_DIR = None  # задаётся из build.py

# --------------------------------------------------------------------------
#  Утилиты
# --------------------------------------------------------------------------
BAYER4 = np.array([
    [0, 8, 2, 10],
    [12, 4, 14, 6],
    [3, 11, 1, 9],
    [15, 7, 13, 5],
], dtype=np.float32) / 16.0


def bayer(shape):
    h, w = shape
    return np.tile(BAYER4, (h // 4 + 1, w // 4 + 1))[:h, :w]


def rng(seed: int) -> np.random.Generator:
    return np.random.default_rng(seed)


def periodic_noise(h: int, w: int, freq: int, seed: int, smooth: bool = True):
    """Периодический value-noise в диапазоне 0..1."""
    g = rng(seed).random((freq, freq)).astype(np.float32)
    ys = np.linspace(0, freq, h, endpoint=False)
    xs = np.linspace(0, freq, w, endpoint=False)
    y0 = np.floor(ys).astype(int)
    x0 = np.floor(xs).astype(int)
    fy = (ys - y0)[:, None]
    fx = (xs - x0)[None, :]
    if smooth:
        fy = fy * fy * (3 - 2 * fy)
        fx = fx * fx * (3 - 2 * fx)
    y1 = (y0 + 1) % freq
    x1 = (x0 + 1) % freq
    y0 %= freq
    x0 %= freq
    a = g[np.ix_(y0, x0)]
    b = g[np.ix_(y0, x1)]
    c = g[np.ix_(y1, x0)]
    d = g[np.ix_(y1, x1)]
    return (a * (1 - fx) * (1 - fy) + b * fx * (1 - fy) +
            c * (1 - fx) * fy + d * fx * fy)


def fbm(h, w, base_freq=4, octaves=4, seed=0, gain=0.5):
    out = np.zeros((h, w), dtype=np.float32)
    amp, f, norm = 1.0, base_freq, 0.0
    for o in range(octaves):
        out += amp * periodic_noise(h, w, f, seed + o * 101)
        norm += amp
        amp *= gain
        f *= 2
    return out / norm


def quantize(img: np.ndarray, levels: int = 32, dither: float = 1.0) -> np.ndarray:
    """Квантование с дизерингом (по умолчанию 5 бит/канал, как PS1)."""
    img = np.clip(img, 0, 255).astype(np.float32)
    step = 255.0 / (levels - 1)
    d = (bayer(img.shape[:2])[..., None] - 0.5) * step * dither
    q = np.round((img + d) / step) * step
    return np.clip(q, 0, 255).astype(np.uint8)


def hsv_shift(img, dh=0.0, ds=1.0, dv=1.0):
    from PIL import Image as _I
    im = _I.fromarray(img.astype(np.uint8), "RGB").convert("HSV")
    a = np.asarray(im).astype(np.float32)
    a[..., 0] = (a[..., 0] + dh * 255.0) % 255.0
    a[..., 1] = np.clip(a[..., 1] * ds, 0, 255)
    a[..., 2] = np.clip(a[..., 2] * dv, 0, 255)
    return np.asarray(_I.fromarray(a.astype(np.uint8), "HSV").convert("RGB")).copy()


def hex_rgb(h: str):
    h = h.lstrip("#")
    return np.array([int(h[i:i + 2], 16) for i in (0, 2, 4)], dtype=np.float32)


def mix(a, b, t):
    a = np.asarray(a, np.float32)
    b = np.asarray(b, np.float32)
    t = np.asarray(t, np.float32)
    if t.ndim:
        t = np.clip(t, 0, 1)[..., None]
    while t.ndim < max(a.ndim, b.ndim):
        t = t[..., None]
    return a * (1 - t) + b * t


def img_from(seed, shape=(128, 128)) -> np.ndarray:
    return np.zeros((shape[0], shape[1], 3), dtype=np.float32)


def vgrad(shape, top, bottom, power=1.0):
    h, w = shape
    top = np.asarray(top, np.float32)
    bottom = np.asarray(bottom, np.float32)
    t = (np.linspace(0, 1, h, dtype=np.float32) ** power)[:, None, None]
    out = top[None, None, :] * (1 - t) + bottom[None, None, :] * t
    return np.broadcast_to(out, (h, w, 3)).astype(np.float32)


def add_noise(img, amount=10.0, seed=0, freq=32, mono=True):
    h, w = img.shape[:2]
    if mono:
        n = periodic_noise(h, w, freq, seed, smooth=False) - 0.5
        return img + n[..., None] * amount * 2
    n = np.stack([periodic_noise(h, w, freq, seed + i) - 0.5 for i in range(3)], -1)
    return img + n * amount * 2


def rust_spots(img, amount: float, seed: int, color=(126, 66, 34), color2=(158, 96, 44),
               freq=8, threshold=0.55):
    h, w = img.shape[:2]
    n = fbm(h, w, freq, 4, seed)
    m = np.clip((n - threshold) / max(1e-3, (1 - threshold)), 0, 1) * amount
    n2 = fbm(h, w, freq * 2, 3, seed + 7)
    c = mix(np.array(color, np.float32), np.array(color2, np.float32), n2)
    return mix(img, c, m)


def rust_drips(img, amount, seed, color=(122, 62, 30), vertical=True, offset=0.0, length=0.6):
    """Потёки ржавчины сверху вниз (на тайле — непрерывные, повторяются)."""
    h, w = img.shape[:2]
    n = fbm(h, w, 24, 3, seed)
    cols = np.roll(n, int(offset * w), axis=1)
    colv = np.clip((cols.mean(axis=0) - 0.45) * 6, 0, 1)  # какие столбцы «текут»
    prog = (np.arange(h, dtype=np.float32) / h)[:, None]
    streak = np.clip(1.0 - prog / max(1e-3, length), 0, 1) ** 1.5
    m = colv[None, :] * streak * amount
    m *= (0.6 + 0.4 * periodic_noise(h, w, 64, seed + 3))
    return mix(img, np.array(color, np.float32), np.clip(m, 0, 1))


def _rect(img, x0, y0, x1, y1, color, amount=1.0):
    """Заливка прямоугольника (с обрезкой по границам, без «переползания»)."""
    h, w = img.shape[:2]
    x0, x1 = max(0, min(x0, x1)), min(w, max(x0, x1))
    y0, y1 = max(0, min(y0, y1)), min(h, max(y0, y1))
    if x1 <= x0 or y1 <= y0:
        return
    img[y0:y1, x0:x1] = mix(img[y0:y1, x0:x1],
                            np.array(color, np.float32), amount)


def panel_lines(img, spacing=32, thickness=1, color=(0, 0, 0), amount=0.35,
                axis="h", offset=0, jitter=0.0, seed=0):
    h, w = img.shape[:2]
    m = np.zeros((h, w), np.float32)
    r = rng(seed)
    if axis in ("h", "both"):
        for y in range(offset, h, spacing):
            yy = int(y + r.integers(-jitter, jitter + 1)) % h
            for t in range(thickness):
                m[(yy + t) % h, :] = 1.0
    if axis in ("v", "both"):
        for x in range(offset, w, spacing):
            xx = int(x + r.integers(-jitter, jitter + 1)) % w
            for t in range(thickness):
                m[:, (xx + t) % w] = 1.0
    return mix(img, np.array(color, np.float32), m * amount)


def rivets(img, spacing=16, r=1, color=(30, 30, 32), amount=0.5, offset=0, y_offset=0):
    h, w = img.shape[:2]
    m = np.zeros((h, w), np.float32)
    dy, dx = np.mgrid[-r:r + 1, -r:r + 1]
    disk = ((dy ** 2 + dx ** 2) <= r * r + 0.3)
    for y in range(y_offset, h, spacing):
        for x in range(offset, w, spacing):
            yy = (y + dy) % h
            xx = (x + dx) % w
            m[yy[disk], xx[disk]] = 1.0
    return mix(img, np.array(color, np.float32), m * amount)


def scratches(img, amount, seed, color=(200, 200, 195), length=24, count=40, angle_jitter=True):
    h, w = img.shape[:2]
    m = np.zeros((h, w), np.float32)
    r = rng(seed)
    for _ in range(count):
        x = int(r.integers(0, w))
        y = int(r.integers(0, h))
        L = int(r.integers(length // 2, length))
        dx = int(r.integers(-2, 3))
        for i in range(L):
            m[(y + i) % h, (x + i * dx // 4) % w] = 1.0
    return mix(img, np.array(color, np.float32), m * amount)


def dirt_gradient(img, amount=0.3, color=(84, 76, 60), axis="v", power=2.0, seed=0,
                  invert=False):
    h, w = img.shape[:2]
    n = fbm(h, w, 6, 3, seed) * 0.5 + 0.5
    if axis == "v":
        t = (np.linspace(0, 1, h, dtype=np.float32) ** power)[:, None]
    else:
        t = (np.linspace(0, 1, w, dtype=np.float32) ** power)[None, :]
    if invert:
        t = 1 - t
    return mix(img, np.array(color, np.float32), np.clip(t * amount * (0.6 + 0.8 * n), 0, 1))


def grime(img, amount=0.25, seed=0, color=(70, 66, 58)):
    h, w = img.shape[:2]
    n = fbm(h, w, 5, 4, seed)
    m = np.clip((n - 0.45) * 2.2, 0, 1) * amount
    return mix(img, np.array(color, np.float32), m)


def streaks_rain(img, amount=0.2, seed=0, color=(60, 58, 54), length=0.9):
    return rust_drips(img, amount, seed, color, length=length)


def hazard(img, color_a=(214, 170, 30), color_b=(28, 28, 30), thickness=16, angle=45,
           wear=0.0, seed=0, shape=(128, 128)):
    if img is None:
        img = np.zeros((shape[0], shape[1], 3), np.float32)
    h, w = img.shape[:2]
    y, x = np.mgrid[0:h, 0:w].astype(np.float32)
    t = ((x + y) * math.tan(math.radians(angle)) if angle == 45 else (x + y)) % (thickness * 2)
    m = (t < thickness).astype(np.float32)
    out = mix(np.array(color_a, np.float32) * np.ones((h, w, 1)),
              np.array(color_b, np.float32) * np.ones((h, w, 1)), m)
    if wear > 0:
        n = fbm(h, w, 10, 3, seed)
        out = mix(out, np.array([90, 84, 72], np.float32), np.clip((n - 0.55) * 3, 0, 1) * wear)
    return out


def text_stamp(img, text, x, y, scale, color=(20, 20, 22), alpha=1.0):
    """Крупные буквы 3x5 пикселей — читаемо на PS1-текстуре."""
    from PIL import ImageDraw, ImageFont
    im = Image.fromarray(np.clip(img, 0, 255).astype(np.uint8))
    d = ImageDraw.Draw(im)
    try:
        font = ImageFont.load_default()
        d.text((x, y), text, fill=tuple(int(c) for c in color), font=font)
    except Exception:
        pass
    out = np.asarray(im).astype(np.float32)
    return mix(img, out, alpha)


def save(img: np.ndarray, name: str, levels=32, dither=1.0, path_dir=None):
    d = path_dir or TEX_DIR
    os.makedirs(d, exist_ok=True)
    out = quantize(img, levels, dither)
    Image.fromarray(out, "RGB").save(os.path.join(d, f"{name}.png"), optimize=False)
    return out


def hazard_bar(img, x0, x1):
    """Косая предупреждающая полоса по вертикали (для бетонных тумб, настилов)."""
    h, w = img.shape[:2]
    x0, x1 = max(0, min(x0, x1)), min(w, max(x0, x1))
    y, x = np.mgrid[0:h, 0:w].astype(np.float32)
    stripe = ((x + y) % 20 < 10).astype(np.float32)[:, :, None]
    band = np.zeros((h, w, 1), np.float32)
    band[:, x0:x1] = 1.0
    col = stripe * np.array([196, 158, 34], np.float32) * band + \
          (1 - stripe) * np.array([34, 34, 36], np.float32) * band
    return np.where(band > 0, img * 0.15 + col, img)


# --------------------------------------------------------------------------
#  Крупные цифры (номер машины на корпусе)
# --------------------------------------------------------------------------
_DIG = {
    "0": ["01110", "10001", "10011", "10101", "11001", "10001", "01110"],
    "1": ["00100", "01100", "00100", "00100", "00100", "00100", "01110"],
    "2": ["01110", "10001", "00001", "00010", "00100", "01000", "11111"],
    "3": ["11110", "00001", "00001", "01110", "00001", "00001", "11110"],
    "4": ["00010", "00110", "01010", "10010", "11111", "00010", "00010"],
    "5": ["11111", "10000", "11110", "00001", "00001", "10001", "01110"],
    "6": ["00110", "01000", "10000", "11110", "10001", "10001", "01110"],
    "7": ["11111", "00001", "00010", "00100", "01000", "01000", "01000"],
    "8": ["01110", "10001", "10001", "01110", "10001", "10001", "01110"],
    "9": ["01110", "10001", "10001", "01111", "00001", "00010", "01100"],
    "-": ["00000", "00000", "00000", "11111", "00000", "00000", "00000"],
    "W": ["10001", "10001", "10001", "10101", "10101", "11011", "10001"],
}


def digit_mask(text: str, scale: int, gap: int = 2):
    """Растр «цифры в пикселях» -> булев массив, крупные пиксельные знаки."""
    cols = 0
    rows = 7
    shapes = []
    for ch in text.upper():
        g = _DIG.get(ch)
        if g is None:
            continue
        w = len(g[0])
        cols += w
        shapes.append((ch, g, w))
    if not shapes:
        return None
    cols += gap * (len(shapes) - 1)
    small = np.zeros((rows, cols), bool)
    x = 0
    for ch, g, w in shapes:
        for r, line in enumerate(g):
            for c, bit in enumerate(line):
                if bit == "1":
                    small[r, x + c] = True
        x += w + gap
    big = np.repeat(np.repeat(small, scale, axis=0), scale, axis=1)
    return big


def number_tex(wear: int, text: str, paint_img: np.ndarray, size=(128, 128),
               red=(176, 42, 30), outline=(96, 22, 16), scale=None):
    """Номер, «впечённый» в ту же текстуру краски.

    Фон — копия текстуры башни, поэтому панель с номером не выделяется
    прямоугольником: снаружи цифр рисунок краски совпадает с обечайкой.
    Цифры крупные, пиксельные (масштаб 9 px), красные с тёмной обводкой.
    """
    w, h = size
    src = np.asarray(paint_img, np.float32)
    if src.shape[0] != h or src.shape[1] != w:
        img = np.zeros((h, w, 3), np.float32)
        for y in range(h):
            for x in range(w):
                img[y, x] = src[int(y * src.shape[0] / h), int(x * src.shape[1] / w)]
    else:
        img = src.copy()

    if scale is None:  # цифра занимает почти всю высоту панели
        scale = max(3, int(h * 0.88 / 7))
    m = digit_mask(text, scale)
    if m is None:
        return img
    mh, mw = m.shape
    y0 = (h - mh) // 2
    x0 = (w - mw) // 2
    pad = max(2, scale // 4)
    big = np.zeros((h, w), bool)
    big[y0:y0 + mh, x0:x0 + mw] = m
    dil = big.copy()
    for dy in (-pad, 0, pad):
        for dx in (-pad, 0, pad):
            if dy == 0 and dx == 0:
                continue
            sh = np.zeros_like(big)
            ys = slice(max(0, y0 + dy), min(h, y0 + dy + mh))
            xs = slice(max(0, x0 + dx), min(w, x0 + dx + mw))
            my = slice(ys.start - (y0 + dy), ys.start - (y0 + dy) + (ys.stop - ys.start))
            mx = slice(xs.start - (x0 + dx), xs.start - (x0 + dx) + (xs.stop - xs.start))
            if ys.stop > ys.start and xs.stop > xs.start:
                sh[ys, xs] = m[my, mx]
            dil |= sh
    img = mix(img, np.array(outline, np.float32), (dil & ~big).astype(np.float32))
    img = mix(img, np.array(red, np.float32), big.astype(np.float32))

    # краска цифр стареет вместе с корпусом
    if wear >= 2:
        n2 = fbm(h, w, 14, 3, seed=3320 + wear)
        img = mix(img, np.array(red, np.float32) * 0.80,
                  big.astype(np.float32) * np.clip((n2 - 0.52) * 2, 0, 1) * 0.55)
    if wear >= 3:
        n3 = fbm(h, w, 20, 3, seed=3330 + wear)
        chipped = big & (n3 > 0.70)
        img = mix(img, np.array([150, 148, 140], np.float32), chipped.astype(np.float32) * 0.8)
    return img
