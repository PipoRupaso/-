"""
materials.py — каталог материалов ВЭУ и генераторы их текстур.

Каждый материал: имя текстуры, функция генерации от уровня износа wear (0..3),
размер ячейки атласа и физический масштаб (метров поверхности на тайл).
Уровень износа задаёт «пошарпанность» конкретной вариации ВЭУ.

UV в геометрии задаются в метрах, поэтому metres_per_tile=2.5 означает,
что текстура повторяется каждые 2.5 м поверхности.
"""
from __future__ import annotations

import numpy as np

import texture as T
from texture import (add_noise, digit_mask, dirt_gradient, fbm, grime, hex_rgb,
                     hazard, mix, number_tex, panel_lines, periodic_noise, quantize,
                     rivets, rust_drips, rust_spots, scratches, streaks_rain, vgrad)

# --------------------------------------------------------------------------
#  Палитры красок (ретро, чуть пыльные)
# --------------------------------------------------------------------------
PAINT = {
    # светло-серый корпус парка NW-3 (новый -> выгоревший)
    "offwhite": ("#dcdad2", "#c2c0b6", "#9d9a8e"),
    "grey": ("#c3c8c6", "#a3aaa8", "#7d8482"),
    "green": ("#9aa687", "#7d8a6c", "#5e6a50"),
    "blue": ("#8ba4b4", "#6c8494", "#4e6474"),
    "red": ("#b56456", "#93483d", "#6d342c"),
    "yellow": ("#d9bd52", "#b39b3c", "#8a772c"),
    "orange": ("#c98d4d", "#a56f38", "#7d5428"),
    "black": ("#5c6062", "#474b4d", "#303335"),
    "teal": ("#7ba6a2", "#5f8582", "#456463"),
    "lime": ("#b6bd62", "#939a4b", "#6d7237"),
}
# ЯРКО-БЕЛАЯ краска: по просьбе пользователя весь парк, кроме одной вышки,
# перекрашен в белый. Значения выше «offwhite» намеренно: на закатном свете
# белый читается белым, а не серым.
PAINT["brightwhite"] = ("#fbfbf8", "#eeeee8", "#cfcfc6")
PAINT["ivory"] = ("#f6efdd", "#e6dcc4", "#c3b79c")     # тёплая слоновая кость (уже не используется)
# №4 — СЕРАЯ. Раньше она была единственной тёплой («слоновая кость»), и на фоне
# белого парка читалась как «выбитая из ряда». Теперь наоборот: серая среди
# белых, спокойная и матовая, без тёплого желтоватого оттенка.
PAINT["grey"] = ("#9a9c9e", "#8b8d90", "#6f7275")

# тонкая акцентная полоса (одинаковая на всех машинах парка)
ACCENT = "#a8503f"


# --------------------------------------------------------------------------
#  Износ: единая шкала «свежести» 0..3
#  0 — только с завода, 1 — обкатана, 2 — потёрта, 3 — пора красить
# --------------------------------------------------------------------------
def wtab(wear: int, v0=0.0, v1=0.5, v2=1.0, v3=1.6):
    return (v0, v1, v2, v3)[max(0, min(3, int(wear)))]


def streak_amt(wear):
    return wtab(wear, 0.0, 0.10, 0.20, 0.30)


def rust_amt(wear):
    return wtab(wear, 0.0, 0.12, 0.34, 0.58)


def scuff_amt(wear):
    return wtab(wear, 0.0, 0.12, 0.26, 0.42)


def grime_amt(wear):
    return wtab(wear, 0.0, 0.12, 0.24, 0.38)


def paint_tex(base: str, wear: int, kind: str = "steel"):
    """Краска по металлу: швы панелей, точечная сварка, потёки, сколы."""
    hi, mid, lo = (hex_rgb(c) for c in PAINT[base])
    r = T.rng(hash((base, wear, kind)) & 0xFFFF)
    img = vgrad((128, 128), hi, mid, 1.3)
    # крупные пятна выцветания
    n = fbm(128, 128, 3, 4, seed=int(r.integers(0, 999)))
    img = mix(img, np.broadcast_to(mid, img.shape).copy(), np.clip(n - 0.35, 0, 1) * 0.55)
    # вертикальные потёки грязи
    img = streaks_rain(img, streak_amt(wear), seed=71 + wear, length=0.85)
    if kind == "steel":
        # сварные швы панелей обечайки
        img = panel_lines(img, spacing=64, thickness=1, color=(52, 52, 48),
                          amount=0.30, axis="h", offset=40)
        img = panel_lines(img, spacing=128, thickness=2, color=(66, 66, 60),
                          amount=0.18, axis="v", offset=8)
        img = rivets(img, spacing=32, r=1, color=(58, 58, 54), amount=0.28,
                     offset=16, y_offset=44)
        # мелкая сыпь и сколы до металла
        img = scratches(img, scuff_amt(wear) * 0.55, seed=13 + wear, color=lo * 1.25,
                        length=12, count=8 + 14 * wear)
        # ржавчина только у потёртых (2+) и то аккуратно: точки по клёпкам
        if wear >= 1:
            img = rust_spots(img, rust_amt(wear), seed=5 + wear, threshold=0.66,
                             freq=8, color=(140, 104, 74), color2=(166, 128, 92))
        img = dirt_gradient(img, grime_amt(wear), color=(112, 104, 88),
                            invert=True, seed=3 + wear, power=0.55)
    if kind == "band":
        # тонкая акцентная полоса вдоль обечайки (одна и та же на всех)
        img = T.hazard_bar(img, 60, 68) if False else img
        img = mix(img, hex_rgb(ACCENT), 0.0)
    img = add_noise(img, 4.0, seed=9 + wear)
    return img


def blade_tex(wear: int):
    """Лопасть: стеклопластик под краской, потёртая передняя кромка, грязь."""
    img = vgrad((128, 128), np.array([226, 223, 210], np.float32),
                np.array([186, 183, 170], np.float32), 1.1)
    # продольная текстура стеклоткани
    n = fbm(128, 128, 32, 2, seed=21)
    img = mix(img, np.array([166, 164, 152], np.float32), np.clip(n - 0.45, 0, 1) * 0.5)
    # потёртости у кромки (по кромке идёт полоса износа)
    n2 = fbm(128, 128, 12, 3, seed=33)
    img = mix(img, np.array([178, 176, 166], np.float32),
              np.clip((n2 - 0.62) * 2.5, 0, 1) * (0.10 + 0.10 * wear))
    if wear >= 1:
        img = rust_drips(img, 0.10 + 0.10 * wear, seed=44, color=(158, 150, 132),
                         length=0.55)
        # тёмная полоса по передней кромке (пыль и микроабразив)
        img = mix(img, np.array([170, 168, 158], np.float32),
                  (0.10 + 0.12 * wear))
    if wear >= 2:
        img = mix(img, np.array([134, 134, 114], np.float32),
                  np.clip((fbm(128, 128, 7, 4, seed=55) - 0.60) * 2.5, 0, 1) * 0.45)
    if wear >= 3:
        img = mix(img, np.array([108, 112, 96], np.float32),
                  np.clip((fbm(128, 128, 5, 3, seed=57) - 0.55) * 2.2, 0, 1) * 0.5)
    img = scratches(img, 0.03 + 0.03 * wear, seed=66, color=(246, 244, 238),
                    length=16, count=12 + 8 * wear)
    return add_noise(img, 4.0, seed=7)


def grass_tex(wear: int):
    """Почва/трава для подложки-«земли» под ВЭУ: дерновой слой с проплешинами."""
    s = 128
    img = vgrad((s, s), np.array([104, 108, 74], np.float32),
                np.array([84, 90, 62], np.float32), 1.0)
    n = fbm(s, s, 7, 4, seed=2101)
    img = mix(img, np.array([124, 126, 84], np.float32), np.clip((n - 0.45) * 2, 0, 1) * 0.5)
    n2 = fbm(s, s, 14, 3, seed=2111)
    img = mix(img, np.array([96, 84, 58], np.float32), np.clip((n2 - 0.58) * 3, 0, 1) * 0.45)
    blades = periodic_noise(s, s, 40, 2121, smooth=False)
    img = img * (0.90 + 0.20 * blades[..., None])
    if wear >= 2:
        img = mix(img, np.array([140, 134, 106], np.float32), 0.05 * wear)
    return add_noise(img, 6.0, seed=27)


def concrete_tex(wear: int):
    img = vgrad((128, 128), np.array([168, 162, 150], np.float32),
                np.array([124, 120, 110], np.float32), 0.8)
    n = fbm(128, 128, 24, 4, seed=101)
    img = mix(img, np.array([96, 92, 84], np.float32), np.clip((n - 0.52) * 3, 0, 1) * 0.6)
    # мелкий заполнитель
    sp = periodic_noise(128, 128, 96, 202, smooth=False)
    img = img * (0.92 + 0.16 * sp[..., None])
    img = rust_drips(img, 0.04 + 0.09 * wear, seed=131, color=(126, 104, 84), length=0.8)
    img = mix(img, np.array([92, 100, 66], np.float32),
              np.clip((fbm(128, 128, 6, 3, seed=141) - 0.55) * 3, 0, 1) * (0.04 + 0.22 * wear))
    return add_noise(img, 5.0, seed=11)


def apron_tex(wear: int):
    """Сборная бетонная площадка: стыки плит, гравий, масляные пятна."""
    img = concrete_tex(wear)
    h, w = img.shape[:2]
    T.panel_lines(img, spacing=64, thickness=2, color=(82, 78, 70), amount=0.55,
                  axis="both", offset=0)
    n = fbm(h, w, 9, 4, seed=2211)
    img = mix(img, np.array([88, 84, 74], np.float32),
              np.clip((n - 0.64) * 4, 0, 1) * (0.12 + 0.22 * wear))
    # трещины
    r = T.rng(2221)
    for _ in range(1 + wear):
        x = int(r.integers(4, w - 4))
        y = int(r.integers(4, h - 4))
        for k in range(20):
            if 0 <= y < h and 0 <= x < w:
                img[y, x] = img[y, x] * 0.55
            x += int(r.integers(-1, 2))
            y += 1
    return add_noise(img, 4.0, seed=28)


def galv_tex(wear: int, cell_size=128, mpt_hint=None):
    """Оцинковка с «морозным узором» и рыжими точками, плюс мелкая сетка."""
    img = vgrad((cell_size, cell_size), np.array([178, 182, 184], np.float32),
                np.array([138, 143, 146], np.float32), 1.2)
    n = fbm(cell_size, cell_size, 10, 3, seed=301)
    img = mix(img, np.array([200, 204, 206], np.float32), np.clip((n - 0.5) * 2.2, 0, 1) * 0.5)
    n2 = periodic_noise(cell_size, cell_size, 20, 302, smooth=False)
    img = img * (0.94 + 0.10 * n2[..., None])
    img = rust_spots(img, rust_amt(wear) * 0.75, seed=311 + wear, threshold=0.68, freq=10,
                     color=(148, 106, 70), color2=(168, 126, 84))
    img = scratches(img, 0.03, seed=321, color=(224, 228, 230), length=16, count=16)
    img = dirt_gradient(img, grime_amt(wear) * 0.55, color=(104, 100, 88),
                        invert=True, seed=331)
    return add_noise(img, 4.0, seed=12)


def grate_tex(wear: int):
    """Площадка/настил: перфорированный лист с ромбическим рифлением."""
    s = 128
    img = np.zeros((s, s, 3), np.float32) + np.array([104, 108, 110], np.float32)
    y, x = np.mgrid[0:s, 0:s]
    # отверстия 6x6 с шагом 16
    hx = (x % 16) - 8
    hy = (y % 16) - 8
    hole = (np.abs(hx) + np.abs(hy) < 5)
    img[hole] = np.array([36, 38, 40], np.float32)
    # рифление
    rib = ((x + y) % 8 < 2)
    img[rib] = np.array([140, 144, 146], np.float32)
    edge = (np.abs(hx) + np.abs(hy) >= 5) & (np.abs(hx) + np.abs(hy) < 7)
    img[edge] = np.array([150, 154, 156], np.float32)
    img = rust_spots(img, rust_amt(wear) * 0.7, seed=401 + wear, threshold=0.66, freq=9)
    img = grime(img, grime_amt(wear) * 0.7, seed=411)
    return add_noise(img, 5.0, seed=14)


def grating_rail_tex(wear: int):
    """Пруток решётки ограждения: плоский прокат, лёгкая коррозия."""
    s = 64
    img = vgrad((s, s), np.array([176, 180, 182], np.float32),
                np.array([128, 132, 134], np.float32), 1.0)
    img = rust_spots(img, rust_amt(wear) * 0.6, seed=501 + wear, threshold=0.70, freq=10)
    return add_noise(img, 5.0, seed=15)


def steel_dark_tex(wear: int):
    img = vgrad((128, 128), np.array([92, 96, 99], np.float32),
                np.array([62, 66, 69], np.float32), 1.0)
    n = fbm(128, 128, 12, 3, seed=601)
    img = mix(img, np.array([44, 46, 48], np.float32), np.clip((n - 0.5) * 2, 0, 1) * 0.5)
    img = rust_spots(img, rust_amt(wear) * 0.7, seed=611 + wear, threshold=0.70)
    img = scratches(img, 0.04, seed=621, color=(160, 164, 166), length=12, count=18)
    return add_noise(img, 4.0, seed=16)


def rust_heavy_tex(wear: int):
    base = np.array([122, 82, 48], np.float32) * np.ones((128, 128, 3), np.float32)
    n = fbm(128, 128, 8, 5, seed=701)
    img = mix(np.array([84, 54, 32], np.float32) * np.ones((128, 128, 3), np.float32),
              np.array([156, 100, 52], np.float32) * np.ones((128, 128, 3), np.float32), n)
    img = mix(img, np.array([62, 44, 30], np.float32), np.clip((fbm(128, 128, 24, 3, seed=711) - 0.5) * 2, 0, 1) * 0.5)
    img = mix(img, np.array([110, 116, 96], np.float32),
              np.clip((fbm(128, 128, 5, 3, seed=721) - 0.6) * 3, 0, 1) * 0.35)
    return add_noise(img, 7.0, seed=17)


def rubber_tex(wear: int):
    img = np.zeros((64, 64, 3), np.float32) + np.array([38, 38, 40], np.float32)
    y, x = np.mgrid[0:64, 0:64]
    rib = (y % 8 < 3)
    img[rib] = np.array([56, 56, 58], np.float32)
    img = add_noise(img, 4.0, seed=18)
    return img


def glass_tex(wear: int):
    img = vgrad((64, 64), np.array([46, 62, 74], np.float32),
                np.array([18, 24, 30], np.float32), 1.0)
    # отражение неба полосой
    n = fbm(64, 64, 4, 2, seed=801)
    img = mix(img, np.array([104, 128, 140], np.float32), np.clip((n - 0.55) * 2.2, 0, 1) * 0.6)
    if wear >= 2:
        img = mix(img, np.array([92, 88, 74], np.float32),
                  np.clip((fbm(64, 64, 14, 3, seed=811) - 0.62) * 2, 0, 1) * 0.18 * wear / 3)
    return add_noise(img, 3.0, seed=19)


def plastic_white_tex(wear: int):
    img = np.ones((64, 64, 3), np.float32) * np.array([196, 196, 190], np.float32)
    n = fbm(64, 64, 8, 3, seed=901)
    img = mix(img, np.array([160, 160, 152], np.float32), np.clip((n - 0.5) * 2, 0, 1) * 0.4)
    if wear:
        img = mix(img, np.array([128, 116, 88], np.float32),
                  np.clip((fbm(64, 64, 10, 3, seed=911) - 0.68) * 3, 0, 1) * 0.16 * wear / 3)
    return add_noise(img, 3.0, seed=20)


def solar_tex(wear: int):
    s = 128
    img = np.zeros((s, s, 3), np.float32) + np.array([24, 30, 46], np.float32)
    y, x = np.mgrid[0:s, 0:s]
    cell = ((x % 16 < 15) & (y % 16 < 15))
    img[cell] = np.array([34, 44, 70], np.float32)
    diag = ((x + y) % 16 < 3) & cell
    img[diag] = np.array([58, 74, 106], np.float32)
    frame = ((x % 16 == 15) | (y % 16 == 15))
    img[frame] = np.array([148, 152, 154], np.float32)
    if wear:
        img = mix(img, np.array([150, 154, 156], np.float32),
                  np.clip((fbm(s, s, 12, 3, seed=1001) - 0.62) * 3, 0, 1) * 0.3 * wear / 3)
    return add_noise(img, 3.0, seed=21)


def hazard_tex(wear: int, color_a="#c9a12c", color_b="#232526"):
    img = hazard(None, hex_rgb(color_a), hex_rgb(color_b), thickness=14, angle=45,
                 wear=0.15 + 0.2 * wear, seed=1101)
    img = dirt_gradient(img, 0.10 + 0.10 * wear, color=(72, 66, 54), invert=True, seed=1111)
    return add_noise(img, 5.0, seed=22)


def wood_tex(wear: int):
    img = np.ones((128, 128, 3), np.float32) * np.array([142, 112, 72], np.float32)
    r = T.rng(1201)
    for plank in range(4):
        y0 = plank * 32
        shade = 1.0 + (r.random() - 0.5) * 0.22
        img[y0:y0 + 32] *= shade
        img[y0 + 30:y0 + 32] = np.array([86, 66, 42], np.float32)  # шов
        for _ in range(3):
            gx = r.integers(0, 128)
            img[y0:y0 + 30, gx:gx + 1] *= 0.86  # волокно
    grain = fbm(128, 128, 6, 4, seed=1211)
    img = mix(img, np.array([112, 86, 54], np.float32), np.clip((grain - 0.45) * 1.6, 0, 1) * 0.5)
    if wear:
        img = mix(img, np.array([110, 112, 86], np.float32),
                  np.clip((fbm(128, 128, 8, 3, seed=1221) - 0.7) * 3, 0, 1) * 0.15)
    return add_noise(img, 5.0, seed=23)


def tarp_tex(wear: int):
    img = np.ones((128, 128, 3), np.float32) * np.array([74, 96, 128], np.float32)
    y, x = np.mgrid[0:128, 0:128]
    weave = ((x % 4 < 2) ^ (y % 4 < 2)).astype(np.float32)
    img = img * (0.94 + 0.09 * weave[..., None])
    folds = fbm(128, 128, 5, 3, seed=1301)
    img = mix(img, np.array([44, 58, 80], np.float32), np.clip((folds - 0.5) * 1.8, 0, 1) * 0.6)
    if wear:
        img = mix(img, np.array([132, 128, 116], np.float32),
                  np.clip((fbm(128, 128, 9, 3, seed=1311) - 0.68) * 3, 0, 1) * 0.15)
    return add_noise(img, 4.0, seed=24)


def sign_tex(wear: int, kind="warn"):
    """Табличка: жёлтый треугольник / красный круг / синяя табличка."""
    s = 64
    img = np.zeros((s, s, 3), np.float32) + np.array([186, 184, 176], np.float32)
    y, x = np.mgrid[0:s, 0:s].astype(np.float32)
    cx = cy = s / 2.0
    img[0:2, :] = np.array([120, 120, 112], np.float32)
    img[-2:, :] = np.array([120, 120, 112], np.float32)
    if kind == "warn":
        # треугольник
        tri = (y > 12) & (np.abs(x - cx) < (y - 12) * 0.72) & (y < 52)
        inner = (y > 18) & (np.abs(x - cx) < (y - 18) * 0.62) & (y < 46)
        img[tri] = np.array([30, 30, 30], np.float32)
        img[inner] = np.array([206, 168, 40], np.float32)
        bar = (np.abs(x - cx) < 3) & (y > 26) & (y < 40)
        dot = ((x - cx) ** 2 + (y - 43) ** 2) < 6
        img[bar | dot] = np.array([28, 26, 22], np.float32)
    elif kind == "elec":
        tri = (y > 12) & (np.abs(x - cx) < (y - 12) * 0.72) & (y < 52)
        img[tri] = np.array([206, 168, 40], np.float32)
        # молния
        bolt = ((x - cx) > -2) & ((x - cx) < 8) & (y > 22) & (y < 34)
        bolt2 = ((x - cx) < 2) & ((x - cx) > -9) & (y > 33) & (y < 45)
        img[bolt | bolt2] = np.array([26, 24, 20], np.float32)
    elif kind == "noentry":
        disc = ((x - cx) ** 2 + (y - cy) ** 2) < 24 ** 2
        img[disc] = np.array([160, 44, 40], np.float32)
        bar = (np.abs(y - cy) < 4) & (np.abs(x - cx) < 20)
        img[bar] = np.array([226, 222, 210], np.float32)
    elif kind == "info":
        img[:] = np.array([38, 62, 104], np.float32)
        img[8:20, 8:56] = np.array([210, 208, 198], np.float32)
        img[24:28, 12:52] = np.array([160, 158, 150], np.float32)
        img[32:36, 12:40] = np.array([160, 158, 150], np.float32)
    img = dirt_gradient(img, 0.03 + 0.05 * wear, color=(120, 112, 94), invert=True, seed=1401)
    return add_noise(img, 4.0, seed=25)


def label_tex(wear: int, text="WTG-01"):
    """Трафаретная надпись на баке/двери."""
    s = 128
    img = np.ones((s, s, 3), np.float32) * np.array([206, 204, 192], np.float32)
    img = T.text_stamp(img, text[:3], 12, 30, 1, (30, 32, 34))
    # крупные пиксельные цифры вручную, чтобы читалось
    digits = {c: _GLYPH.get(c) for c in text if c in _GLYPH}
    y0 = 46
    x = 14
    for ch in text:
        g = _GLYPH.get(ch)
        if not g:
            x += 6
            continue
        for row, bits in enumerate(g):
            for col, b in enumerate(bits):
                if b:
                    img[y0 + row * 9:y0 + row * 9 + 8, x + col * 9:x + col * 9 + 8] = \
                        np.array([34, 34, 36], np.float32)
        x += 4 * 9 + 5
    img = dirt_gradient(img, 0.03 + 0.05 * wear, color=(120, 112, 94), invert=True, seed=1501)
    return add_noise(img, 4.0, seed=26)


_GLYPH = {
    "0": ["111", "101", "101", "101", "111"],
    "1": ["010", "110", "010", "010", "111"],
    "2": ["111", "001", "111", "100", "111"],
    "3": ["111", "001", "111", "001", "111"],
    "4": ["101", "101", "111", "001", "001"],
    "5": ["111", "100", "111", "001", "111"],
    "6": ["111", "100", "111", "101", "111"],
    "7": ["111", "001", "010", "010", "010"],
    "8": ["111", "101", "111", "101", "111"],
    "9": ["111", "101", "111", "001", "111"],
    "-": ["000", "000", "111", "000", "000"],
    "W": ["101", "101", "111", "111", "101"],
    "T": ["111", "010", "010", "010", "010"],
    "G": ["111", "100", "101", "101", "111"],
}


# --------------------------------------------------------------------------
#  Каталог
# --------------------------------------------------------------------------
def _spec(texname, gen, mpt, metallic=0.0, smoothness=0.4, cell=128, key=None):
    """Описание материала: уникальное имя текстуры + фабрика изображения.

    key — по какому имени склеивать в один материал между машинами.
    По умолчанию это имя материала; для номеров башни он свой у каждой
    машины (см. «number» в build_catalog).
    """
    return dict(tex=texname, gen=gen, mpt=mpt, metallic=metallic,
                smoothness=smoothness, cell=cell, key=key or None)


def build_catalog(wear: int, paint_base: str, paint_second: str, number: str):
    """Словарь материалов вариации. Текстуры общие по (имя, износ, цвет),
    поэтому кэш в build.py переиспользует их между вариациями."""
    w = wear
    pf = f"{paint_base}_{w}"
    ps = f"{paint_second}_{w}"
    return {
        "tower": _spec(f"paint_{pf}", lambda: paint_tex(paint_base, w), 3.0, 0.15, 0.35),
        "nacelle": _spec(f"paint_{ps}", lambda: paint_tex(paint_second, w), 2.5, 0.15, 0.35),
        "nacelle_panel": _spec(f"panel_{ps}",
                               lambda: paint_tex(paint_second, w, kind="panel"), 1.6, 0.2, 0.3),
        "blade": _spec(f"blade_{w}", lambda: blade_tex(w), 4.0, 0.0, 0.25),
        # комель лопасти — в цвет башни этой машины (раньше всегда offwhite,
        # из-за чего у перекрашенных вышек комель выглядел «чужим»)
        "blade_root": _spec(f"paint_{pf}", lambda: paint_tex(paint_base, w), 1.5, 0.05, 0.3),
        "concrete": _spec(f"concrete_{w}", lambda: concrete_tex(w), 3.0, 0.0, 0.2),
        "grass": _spec(f"grass_{w}", lambda: grass_tex(w), 2.5, 0.0, 0.15),
        "apron": _spec(f"apron_{w}", lambda: apron_tex(w), 2.0, 0.0, 0.2),
        "concrete_base": _spec(f"concrete_base_{w}",
                               lambda: concrete_tex(min(3, w + 1)), 4.0, 0.0, 0.15),
        "galv": _spec(f"galv_{w}", lambda: galv_tex(w), 2.0, 0.75, 0.45),
        "galv_fine": _spec(f"galv_fine_{w}", lambda: galv_tex(w, 64), 1.0, 0.75, 0.45),
        "steel_dark": _spec(f"steel_dark_{w}", lambda: steel_dark_tex(w), 1.5, 0.6, 0.35),
        "grate": _spec(f"grate_{w}", lambda: grate_tex(w), 1.0, 0.8, 0.5),
        "rails": _spec(f"rails_{w}", lambda: grating_rail_tex(w), 1.0, 0.8, 0.5),
        "hazard": _spec(f"hazard_{w}", lambda: hazard_tex(w), 1.0, 0.2, 0.35),
        "rust": _spec(f"rust_{w}", lambda: rust_heavy_tex(w), 1.5, 0.5, 0.3),
        "rubber": _spec(f"rubber_{w}", lambda: rubber_tex(w), 0.6, 0.0, 0.2),
        "glass": _spec(f"glass_{w}", lambda: glass_tex(w), 1.0, 0.7, 0.75),
        "plastic": _spec(f"plastic_{w}", lambda: plastic_white_tex(w), 0.8, 0.0, 0.4),
        "solar": _spec(f"solar_{w}", lambda: solar_tex(w), 1.0, 0.4, 0.7),
        "wood": _spec(f"wood_{w}", lambda: wood_tex(w), 1.0, 0.0, 0.3),
        "tarp": _spec(f"tarp_{w}", lambda: tarp_tex(w), 1.0, 0.0, 0.2),
        "paint_acc": _spec(f"paint_{ps}", lambda: paint_tex(paint_second, w), 1.0, 0.15, 0.35),
        "paint_red": _spec(f"paint_red_{w}", lambda: paint_tex("red", w), 1.0, 0.15, 0.35),
        "paint_yellow": _spec(f"paint_yellow_{w}", lambda: paint_tex("yellow", w), 1.0, 0.15, 0.35),
        "paint_black": _spec(f"paint_black_{w}", lambda: paint_tex("black", w), 1.0, 0.15, 0.3),
        "label": _spec(f"label_{number}_{w}", lambda: label_tex(w, number), 1.0, 0.0, 0.3),
        # номер «впечён» в копию текстуры краски башни (без шва по краю панели)
        # ИМЯ материала уникально для каждой машины (number_1, number_2 …).
        # Иначе Unity склеивает материалы по имени и всем машинам достаётся
        # текстура первой — на всех башнях была «1».
        "number": _spec(f"number_{number}_{w}",
                        lambda: number_tex(w, number, paint_tex(paint_base, w)),
                        1.0, 0.0, 0.3, cell=128, key=f"number{number}"),
        # ВНИМАНИЕ: у табличек UV уже в 0..1 (см. kit.door/curved_panel),
        # поэтому metresPerTile должен быть ровно 1.0. Было 0.5 — текстура
        # накладывалась ДВАЖДЫ и «ломалась» (рваные огромные наклейки).
        "sign_warn": _spec(f"sign_warn_{w}", lambda: sign_tex(w, "warn"), 1.0, 0.0, 0.35),
        "sign_elec": _spec(f"sign_elec_{w}", lambda: sign_tex(w, "elec"), 1.0, 0.0, 0.35),
        "sign_info": _spec(f"sign_info_{w}", lambda: sign_tex(w, "info"), 1.0, 0.0, 0.35),
    }
