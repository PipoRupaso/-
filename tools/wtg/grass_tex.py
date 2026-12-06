"""
grass_tex.py — карточки травы и сорняков с альфой для Unity.

В наборе текстур `grass_*.png` — это бесшовный шум для газона, а не кустик.
Для «колышущейся травы» нужна карточка с прозрачным фоном: несколько
стеблей, жёсткая альфа (alpha test, как в PS1), тёмный низ и светлые кончики.

Запуск: python3 tools/wtg/grass_tex.py
Результат: Assets/WindTurbinePark/Textures/tuft_0…3.png (травинки),
           tuft_4…7.png (цветы: ромашка, василёк, лютик, клевер)
"""
from __future__ import annotations

import math
import os
import random

from PIL import Image, ImageDraw

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.abspath(os.path.join(HERE, "..", ".."))
TEX = os.path.join(REPO, "Assets", "WindTurbinePark", "Textures")

SIZE = 64


def blade(draw, x0, y_base, height, lean, width, colour):
    """Один стебель: сужается к кончику, чуть наклонён."""
    points = []
    steps = 7
    for i in range(steps + 1):
        t = i / steps
        y = y_base - height * t
        x = x0 + lean * (t ** 1.6)
        w = width * (1.0 - 0.85 * t)
        points.append((x, y, w))
    for i in range(len(points) - 1):
        x_a, y_a, w_a = points[i]
        x_b, y_b, w_b = points[i + 1]
        draw.polygon(
            [(x_a - w_a, y_a), (x_a + w_a, y_a), (x_b + w_b, y_b), (x_b - w_b, y_b)],
            fill=colour,
        )
    # кончик — ярче, чтобы читался силуэт
    x_t, y_t, _ = points[-1]
    draw.point((x_t, y_t), fill=(min(255, colour[0] + 40),
                                 min(255, colour[1] + 46),
                                 min(255, colour[2] + 22), 255))


def make_tuft(seed: int, blades: int = 9, height: int = 44) -> Image.Image:
    rng = random.Random(seed)
    img = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    base_y = SIZE - 2
    for i in range(blades):
        # ближе к центру — гуще и выше, по краям — ниже: получается кустик
        off = rng.uniform(-1.0, 1.0)
        x = SIZE * 0.5 + off * SIZE * 0.38
        h = rng.uniform(height * 0.35, height) * (1.0 - 0.35 * abs(off))
        lean = off * 14 + rng.uniform(-4, 4)
        w = rng.uniform(1.6, 3.1)
        # нижние стебли темнее, верхние светлее — объём без освещения
        shade = rng.randint(0, 3)
        colour = [(58, 78, 38, 255), (72, 94, 44, 255),
                  (86, 108, 50, 255), (104, 124, 60, 255)][shade]
        blade(d, x, base_y, h, lean, w, colour)
    return img


def make_blade(seed: int, height: float = 0.94, curve: float = 0.16) -> Image.Image:
    """ОДНА травинка: узкий изогнутый стебель от низа карточки до верха.

    Карточка 64×128: четверть ширины — сам стебель, остальное — прозрачный
    запас, чтобы наклон и изгиб не обрезались. Текстура не «пучок», поэтому
    каждая травинка в поле выглядит самостоятельной.
    """
    rng = random.Random(seed)
    W, H = 64, 128
    img = Image.new("RGBA", (W, H), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    base_y = H - 1
    top_y = int(H * (1.0 - height))
    # наклон: чем ближе к кончику, тем сильнее уводит в сторону
    bend = rng.choice((-1, 1)) * curve * W
    x0 = W * 0.5 + rng.uniform(-2.0, 2.0)
    steps = 26
    prev = None
    for i in range(steps + 1):
        t = i / steps
        y = base_y - (base_y - top_y) * t
        x = x0 + bend * (t ** 1.8)
        # ширина: у корня толстая, к кончику тонкая
        # толще: на карточке 64 px стебель был ~2.6 px, теперь ~6 px
        # (визуально ширина выросла втрое вместе с квадом)
        w = (6.2 - 4.9 * t) * rng.uniform(0.92, 1.08)
        # цвет: тёмный низ, светлее к кончику, лёгкий разброс по травинке
        k = 0.55 + 0.45 * t
        col = (int(46 + 62 * k + rng.uniform(-4, 4)),
               int(74 + 70 * k + rng.uniform(-4, 4)),
               int(30 + 34 * k + rng.uniform(-3, 3)), 255)
        col = tuple(max(0, min(255, c)) for c in col[:3]) + (255,)
        if prev is not None:
            px, py, pw = prev
            d.polygon([(px - pw, py), (px + pw, py), (x + w, y), (x - w, y)], fill=col)
        prev = (x, y, w)
    # кончик светлее — читаемый силуэт
    if prev:
        px, py, _ = prev
        d.point((int(px), int(py)), fill=(140, 168, 92, 255))
    return img


def make_flower(seed: int, petal, centre, petals: int = 9,
                head: float = 0.80) -> Image.Image:
    """Цветок: тонкий стебель + розетка лепестков у верха карточки.

    Карточка та же 64×128, что у травинки, поэтому цветок рисуется тем же
    мешем и тем же шейдером — меняется только слот текстуры (вариант 4…7).
    """
    rng = random.Random(seed)
    W, H = 64, 128
    img = Image.new("RGBA", (W, H), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    base_y = H - 1
    top_y = int(H * (1.0 - head))
    x0 = W * 0.5 + rng.uniform(-3.0, 3.0)
    bend = rng.choice((-1, 1)) * rng.uniform(2.0, 6.0)
    # стебель: тонкий, зеленее травы — цветок должен читаться на её фоне
    steps = 22
    prev = None
    for i in range(steps + 1):
        t = i / steps
        y = base_y - (base_y - top_y) * t
        x = x0 + bend * (t ** 1.7)
        w = 1.7 - 0.7 * t
        col = (int(52 + 34 * t), int(78 + 46 * t), int(34 + 20 * t), 255)
        if prev is not None:
            px, py, pw = prev
            d.polygon([(px - pw, py), (px + pw, py), (x + w, y), (x - w, y)], fill=col)
        prev = (x, y, w)
    # пара листиков у корня
    for side in (-1, 1):
        ly = base_y - (base_y - top_y) * rng.uniform(0.35, 0.5)
        lx = x0 + side * rng.uniform(4, 8)
        d.polygon([(x0, ly + 3), (lx, ly - 4), (x0 + side * 4, ly + 6)],
                  fill=(44, 70, 30, 255))
    # розетка лепестков
    cx = x0 + bend
    cy = top_y + rng.uniform(1.0, 3.0)
    r_out = rng.uniform(7.0, 9.5)
    for i in range(petals):
        a = math.pi * 2 * i / petals + rng.uniform(-0.12, 0.12)
        # лепестки разнесены по радиусу: иначе розетка сливается в круглый комок
        px = cx + math.cos(a) * r_out * 0.74
        py = cy + math.sin(a) * r_out * 0.72
        rr = r_out * rng.uniform(0.34, 0.42)
        shade = rng.uniform(0.88, 1.06)
        c = tuple(max(0, min(255, int(ch * shade))) for ch in petal) + (255,)
        d.ellipse([px - rr, py - rr, px + rr, py + rr], fill=c)
    # серединка поверх лепестков
    cr = rng.uniform(2.6, 3.4)
    d.ellipse([cx - cr, cy - cr, cx + cr, cy + cr], fill=centre + (255,))
    return img


def main():
    os.makedirs(TEX, exist_ok=True)
    made = []
    for i in range(4):
        img = make_blade(seed=4200 + i * 37, height=0.88 + 0.03 * i,
                         curve=0.12 + 0.04 * i)
        path = os.path.join(TEX, f"tuft_{i}.png")
        img.save(path)
        made.append(os.path.basename(path))
    # 4…7 — цветы: ромашка, василёк, лютик, клевер
    flowers = (
        ((250, 248, 238), (240, 196, 60), 11),   # ромашка
        ((120, 150, 226), (206, 214, 240), 8),   # василёк
        ((246, 214, 74),  (240, 150, 46), 7),    # лютик
        ((232, 146, 178), (250, 232, 238), 9),   # клевер
    )
    for i, (petal, centre, petals) in enumerate(flowers):
        img = make_flower(seed=8100 + i * 53, petal=petal, centre=centre,
                          petals=petals, head=0.74 + 0.05 * i)
        path = os.path.join(TEX, f"tuft_{4 + i}.png")
        img.save(path)
        made.append(os.path.basename(path))
    print(f"grass_tex: {len(made)} карточек (4 травинки + 4 цветка) -> "
          f"{', '.join(made)}")


if __name__ == "__main__":
    main()
