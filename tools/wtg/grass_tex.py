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


def make_flower(seed: int, kind: int) -> Image.Image:
    """Одна карточка полевого цветка, четыре детерминированные вариации каждого вида."""
    rng = random.Random(seed)
    W, H = 64, 128
    img = Image.new("RGBA", (W, H), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    x0 = 32 + rng.randint(-3, 3)
    cx = x0 + rng.randint(-6, 6)
    cy = rng.randint(19, 30)
    d.line([(x0, 127), (x0 + (cx-x0)*0.35, 78), (cx, cy)], fill=(63, 96, 43, 255), width=3)
    d.line([(x0, 127), (cx, cy)], fill=(105, 133, 60, 255), width=1)
    for side, y in [(-1, 86), (1, 69), (-1, 55)]:
        x = x0 + (cx-x0)*(127-y)/(127-cy)
        tip = (x + side*rng.randint(10, 16), y-rng.randint(10, 17))
        d.polygon([(x,y+5), tip, (x+side*6,y-3)], fill=(58,100,43,255))
        d.line([(x,y+2), tip], fill=(104,140,62,255), width=1)
    if kind == 3:  # клевер: множество отдельных трубчатых цветков
        for j in range(75):
            a = rng.uniform(0, 2*math.pi)
            r = math.sqrt(rng.random()) * 9
            x, y = cx + math.cos(a)*r, cy + math.sin(a)*r*0.8
            col = rng.choice([(193,102,137,255),(223,137,165,255),(239,170,184,255),(178,90,124,255)])
            d.line([(x,y+2),(x+rng.uniform(-1,1),y-2)], fill=col, width=2)
    else:
        petals = (15, 11, 7)[kind]
        palette = [(232,231,211), (72,118,190), (230,191,43)]
        for i in range(petals):
            a = 2*math.pi*i/petals + rng.uniform(-0.08,0.08)
            length = rng.uniform(8, 11) if kind != 2 else rng.uniform(7, 9)
            r0 = 3 if kind != 2 else 2.5
            # узкие вытянутые лепестки, с более тёмным основанием
            dx,dy = math.cos(a),math.sin(a)*0.75
            px,py = -math.sin(a), math.cos(a)*0.75
            w = (2.0 if kind == 0 else 2.5 if kind == 1 else 3.3)
            shade = rng.uniform(0.87, 1.08)
            col = tuple(min(255,int(c*shade)) for c in palette[kind])+(255,)
            points=[(cx+dx*r0+px*w*0.5,cy+dy*r0+py*w*0.5),
                    (cx+dx*length+px*w*0.65,cy+dy*length+py*w*0.65),
                    (cx+dx*(length+1),cy+dy*(length+1)),
                    (cx+dx*length-px*w*0.65,cy+dy*length-py*w*0.65),
                    (cx+dx*r0-px*w*0.5,cy+dy*r0-py*w*0.5)]
            d.polygon(points, fill=col)
        center = [(210,157,38,255),(38,66,127,255),(176,124,27,255)][kind]
        d.ellipse((cx-3,cy-2,cx+3,cy+2),fill=center)
        for j in range(9):
            dx,dy=rng.randint(-2,2),rng.randint(-1,1)
            d.point((cx+dx,cy+dy),fill=(240,201,77,255) if kind != 1 else (116,150,205,255))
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
    # Каждый из четырёх слотов — атлас четырёх разных силуэтов одного вида.
    for i in range(4):
        atlas = Image.new("RGBA", (256, 128), (0, 0, 0, 0))
        for variant in range(4):
            atlas.paste(make_flower(8100 + i * 197 + variant * 53, i), (variant * 64, 0))
        path = os.path.join(TEX, f"tuft_{4 + i}.png")
        atlas.save(path)
        made.append(os.path.basename(path))
    effects = os.path.join(REPO, "Assets", "WindTurbinePark", "Resources", "GrassEffects")
    os.makedirs(effects, exist_ok=True)
    make_blade(seed=4200).save(os.path.join(effects, "tuft_fx_blade.png"))
    make_flower(seed=8100, kind=0).save(os.path.join(effects, "tuft_fx_flower.png"))
    dirt = Image.new("RGBA", (32, 32), (0, 0, 0, 0))
    draw = ImageDraw.Draw(dirt)
    draw.ellipse((3, 3, 28, 28), fill=(157, 121, 81, 255))
    draw.ellipse((6, 5, 19, 17), fill=(190, 155, 108, 255))
    dirt.save(os.path.join(effects, "tuft_fx_dirt.png"))
    print(f"grass_tex: {len(made)} карточек (4 травинки + 4 цветка) -> "
          f"{', '.join(made)}")


if __name__ == "__main__":
    main()
