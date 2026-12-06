"""
grass_tex.py — карточки травы и сорняков с альфой для Unity.

В наборе текстур `grass_*.png` — это бесшовный шум для газона, а не кустик.
Для «колышущейся травы» нужна карточка с прозрачным фоном: несколько
стеблей, жёсткая альфа (alpha test, как в PS1), тёмный низ и светлые кончики.

Запуск: python3 tools/wtg/grass_tex.py
Результат: Assets/WindTurbinePark/Textures/tuft_0.png … tuft_2.png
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


def main():
    os.makedirs(TEX, exist_ok=True)
    made = []
    for i in range(3):
        img = make_tuft(seed=1000 + i, blades=14 + i * 4, height=46 + i * 3)
        path = os.path.join(TEX, f"tuft_{i}.png")
        img.save(path)
        made.append(os.path.basename(path))
    print(f"grass_tex: {len(made)} карточки -> {', '.join(made)}")


if __name__ == "__main__":
    main()
