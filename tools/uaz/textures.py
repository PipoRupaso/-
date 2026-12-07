"""
textures.py — текстуры служебной «буханки» (УАЗ-452) в PS1-стиле парка.

Принципы те же, что у ВЭУ: квантование до 32 уровней на канал, упорядоченный
дизеринг Байера 4x4, никакого сглаживания (Nearest в Unity).

Крупные панели кузова (борт, крыша, нос, корма) текстурируются РАЗВЁРТКОЙ
(UV в 0..1 по габариту панели, mpt = 1.0): стыки панелей, порог и грязь лежат
ровно на своих местах. Мелкие детали — тайлы или полярные диски (колёса,
фары), у которых UV считается в метрах и делится на mpt при экспорте.

Палитра — средне-серая краска, как у второго референса (кузов ≈ #a0a0a0,
сверху чуть светлее, внизу темнее) с небольшой ржавчиной по кромкам: порог,
кромки арок, низ створок, стыки панелей и потёки от окон.
"""
from __future__ import annotations

import math

import numpy as np

import texture as T
from texture import (add_noise, digit_mask, dirt_gradient, fbm, hex_rgb, mix,
                     rust_spots, scratches, streaks_rain, vgrad)

from dims import (ARCH_R, FRONT_H, LEN, ROOF_XR, SIDE_H, SIDE_Y0, SPEEDO_UV, WHEEL_R, WHEEL_Z, Y_BELT,
                  Z_FRONT, Z_REAR)

SPEEDO_CENTER_PX = (SPEEDO_UV[0] * 128.0, (1.0 - SPEEDO_UV[1]) * 64.0)   # центр циферблата на текстуре щитка (x, y от верха)

# --------------------------------------------------------------------------
#  Палитра
# --------------------------------------------------------------------------
BODY_HI = "#b6b5b1"     # серая краска, верх кузова
BODY_MID = "#a09f9b"    # середина
BODY_LO = "#82817d"     # низ
DARK = "#2e3234"        # пластик, резина
ACCENT = "#a8503f"      # терракота парка (как у ВЭУ)
LIVERY = False          # служебная полоса по бортам убрана (True — вернуть)
RUST_A = (136, 80, 46)  # ржавчина: коричнево-оранжевая, приглушённая
RUST_B = (166, 102, 58)  # и посветлее
RUST_D = (84, 52, 38)   # тёмная кромка пятна

PX_W, PX_H = 512, 224   # развёртка борта: u — вдоль машины, v — по высоте


# --------------------------------------------------------------------------
#  Мелкие помощники
# --------------------------------------------------------------------------
def _rgb(color):
    return hex_rgb(color) if isinstance(color, str) else np.asarray(color, np.float32)


def _fill(h, w, color):
    return np.zeros((h, w, 3), np.float32) + _rgb(color)


def _rect(img, x0, y0, x1, y1, color, amount=1.0):
    h, w = img.shape[:2]
    x0, x1 = max(0, min(x0, x1)), min(w, max(x0, x1))
    y0, y1 = max(0, min(y0, y1)), min(h, max(y0, y1))
    if x1 <= x0 or y1 <= y0:
        return
    img[y0:y1, x0:x1] = mix(img[y0:y1, x0:x1], _rgb(color), amount)


def _vline(img, x, color, amount=0.6, th=1, y0=0, y1=None):
    _rect(img, x, y0, x + th, img.shape[0] if y1 is None else y1, color, amount)


def _hline(img, y, color, amount=0.6, th=1, x0=0, x1=None):
    _rect(img, x0, y, img.shape[1] if x1 is None else x1, y + th, color, amount)


def _sx(z):
    """z машины -> столбец развёртки борта (нос слева, как на виде слева)."""
    return int(round((Z_FRONT - z) / LEN * PX_W))


def _sy(y):
    """y машины -> строка развёртки борта (верх = крыша)."""
    return int(round((1.0 - (y - SIDE_Y0) / SIDE_H) * PX_H))


def _paint_base(h, w, wear, seed, lo_amt=0.55, dirt=0.30, streak=0.10):
    """Светлая краска: блик сверху, затемнение и грязь к низу."""
    hi, mid, lo = _rgb(BODY_HI), _rgb(BODY_MID), _rgb(BODY_LO)
    img = vgrad((h, w), hi, mid, 1.3)
    t = (np.linspace(0, 1, h, dtype=np.float32) ** 3.0)[:, None, None]
    img = img * (1 - lo_amt * t) + lo[None, None, :] * (lo_amt * t)
    n = fbm(h, w, 3, 3, seed=seed)
    img = mix(img, np.broadcast_to(mid, img.shape).copy(),
              np.clip(n - 0.35, 0, 1) * 0.35)
    img = dirt_gradient(img, dirt * (0.7 + 0.3 * wear), color=(122, 114, 98),
                        axis="v", power=2.6, seed=seed + 1)
    img = streaks_rain(img, streak, seed=seed + 2, length=0.9)
    return img


# --------------------------------------------------------------------------
#  Панели кузова (развёртки 0..1)
# --------------------------------------------------------------------------
def _smooth(x):
    x = np.clip(x, 0.0, 1.0)
    return x * x * (3 - 2 * x)


def _edge_mask(prox, seed, thr=0.50, gain=2.4, freq=9):
    """Маска ржавчины 0..1: у самой кромки (prox → 1) пятна почти сплошные,
    дальше — только там, где шум выше порога; вдали от кромок — редкие крапинки."""
    h, w = prox.shape
    n = fbm(h, w, freq, 4, seed)
    m = np.clip((n - thr) * gain + (prox - 0.5) * 0.8, 0.0, 1.0)
    return m * _smooth(prox / 0.10)           # без резкого обреза на краю зоны


def _rust(img, mask, seed, strength=1.0):
    """Нанести ржавчину по маске: два оттенка и тёмная кайма у границы пятна."""
    h, w = mask.shape
    n = fbm(h, w, 16, 3, seed + 3)
    col = mix(np.array(RUST_A, np.float32), np.array(RUST_B, np.float32),
              np.clip(n * 1.6 - 0.25, 0.0, 1.0))
    m = np.clip(mask * strength * 0.85, 0.0, 1.0)
    rim = np.clip(1.0 - np.abs(m - 0.30) * 5.0, 0.0, 1.0) * (m > 0.04)
    out = mix(img, col, m)
    return mix(out, np.array(RUST_D, np.float32), rim * 0.40)


def _arch_y_np(z):
    """Высота свода колёсных арок (как dims.arch_y) для массива z."""
    best = np.full_like(z, 0.54)
    for zc in WHEEL_Z:
        dz = z - zc
        inside = np.abs(dz) < ARCH_R
        top = WHEEL_R + np.sqrt(np.maximum(ARCH_R ** 2 - dz ** 2, 0.0))
        best = np.where(inside, np.maximum(best, top), best)
    return best


def paint_side_tex(wear=1):
    """Борт 512x224. Одинаков для обоих бортов (u — от носа к корме)."""
    W, H = PX_W, PX_H
    img = _paint_base(H, W, wear, 5101)
    # порог: тёмная полоса и ребро жёсткости
    y_hi, y_lo = _sy(0.70), _sy(0.50)
    _rect(img, 0, y_hi, W, y_lo, (104, 104, 100), 0.55)
    _hline(img, y_hi, (62, 62, 60), 0.55, 1)
    _hline(img, y_hi + 1, (214, 214, 208), 0.30, 1)
    # стыки панелей между окнами: тёмная линия + блик рядом
    for z in (0.28, -0.68, -1.63):
        x = _sx(z)
        _vline(img, x, (58, 58, 56), 0.60, 1, _sy(2.20), y_hi)
        _vline(img, x + 1, (216, 216, 212), 0.26, 1, _sy(2.20), y_hi)
    # штамповка на заднем крыле (на референсе — глухая панель вместо окна):
    # рамка с тёмным верхом и светлым низом, углы срезаны
    xa, xb = _sx(-1.72), _sx(-1.93)
    ya, yb3 = _sy(1.93), _sy(1.50)
    _hline(img, ya, (58, 58, 56), 0.55, 1, xa + 2, xb - 2)
    _vline(img, xa, (58, 58, 56), 0.45, 1, ya + 2, yb3 - 2)
    _hline(img, yb3, (222, 222, 218), 0.42, 1, xa + 2, xb - 2)
    _vline(img, xb, (222, 222, 218), 0.36, 1, ya + 2, yb3 - 2)
    for (cx, cy, c, a) in ((xa + 1, ya + 1, (58, 58, 56), 0.45), (xb - 1, ya + 1, (140, 140, 136), 0.40),
                           (xa + 1, yb3 - 1, (140, 140, 136), 0.40), (xb - 1, yb3 - 1, (222, 222, 218), 0.40)):
        _rect(img, cx, cy, cx + 1, cy + 1, c, a)
    # линия пояса — светлое ребро под окнами и тень под ним
    yb = _sy(1.50)
    _hline(img, yb - 1, (222, 222, 218), 0.35, 1)
    _hline(img, yb + 2, (84, 84, 80), 0.25, 1)
    if LIVERY:                                  # служебная полоса под окнами
        ya, yb2 = _sy(1.22), _sy(1.14)
        xa, xb2 = _sx(1.78), _sx(-2.02)
        _rect(img, xa, ya, xb2, yb2, ACCENT, 0.96)
        _hline(img, ya, (226, 150, 124), 0.55, 1, xa, xb2)
        _hline(img, yb2 - 1, (104, 44, 34), 0.70, 1, xa, xb2)
    if wear >= 1:
        yy, xx = np.mgrid[0:H, 0:W].astype(np.float32)
        z = Z_FRONT - (xx + 0.5) / W * LEN
        y = SIDE_Y0 + (1.0 - (yy + 0.5) / H) * SIDE_H
        # (а) порог и нижний пояс бортов
        prox = np.clip(1.0 - (y - 0.50) / 0.24, 0.0, 1.0)
        # (б) кромки колёсных арок: чем ближе к своду, тем ржавее
        d = y - _arch_y_np(z)
        near_arch = np.zeros_like(z)
        for zc in WHEEL_Z:
            near_arch = np.maximum(near_arch, (np.abs(z - zc) < ARCH_R + 0.10).astype(np.float32))
        prox = np.maximum(prox, np.clip(1.0 - d / 0.11, 0.0, 1.0) * (d > -0.02) * near_arch)
        # (в) стык у задней кромки двери кабины и нижние углы панелей
        for zs in (0.85, 0.28, -0.68):
            prox = np.maximum(prox, 0.6 * np.clip(1.0 - np.abs(z - zs) / 0.04, 0.0, 1.0) *
                              np.clip(1.0 - (y - 0.65) / 0.25, 0.0, 1.0))
        img = _rust(img, _edge_mask(prox, 5141 + wear), 5151)
        # (г) потёки под нижними углами окон
        r = np.random.default_rng(5161)
        for z0 in (0.74, 0.24, -0.48, -0.72):
            x = _sx(z0)
            ln = int(r.integers(8, 18))
            for k in range(ln):
                a = 0.26 * (1.0 - k / ln)
                _rect(img, x, _sy(1.50) + 2 + k, x + 2, _sy(1.50) + 3 + k, RUST_A, a)
        # (д) редкие крапинки по всему борту
        img = rust_spots(img, 0.05, seed=5121 + wear, threshold=0.80, freq=9,
                         color=RUST_A, color2=RUST_B)
    return add_noise(img, 3.0, seed=5131)


def paint_top_tex(wear=1):
    """Крыша 256x512: u — поперёк (x = −0.95…+0.95), v — вдоль (верх = нос)."""
    W, H = 256, 512
    img = _paint_base(H, W, wear, 5201, lo_amt=0.10, dirt=0.07, streak=0.10)
    xx = (np.arange(W, dtype=np.float32) + 0.5) / W * (2 * ROOF_XR) - ROOF_XR
    col = lambda x: int(round((x + ROOF_XR) / (2 * ROOF_XR) * W))     # noqa: E731
    for sx in (-1, 1):
        _rect(img, min(col(sx * 0.80), W), 0, max(col(sx * 0.95), 0), H, (140, 140, 136), 0.45)
        _vline(img, col(sx * 0.775), (60, 60, 58), 0.40, 1)
    if wear >= 1:
        yy = np.mgrid[0:H, 0:W][0].astype(np.float32)
        z = Z_REAR + (1.0 - (yy + 0.5) / H) * LEN
        ax = np.broadcast_to(np.abs(xx)[None, :], (H, W))
        prox = 0.6 * _smooth((ax - 0.74) / 0.16)                     # плечи: водосток, швы
        prox = np.maximum(prox, _smooth(1.0 - np.hypot(ax / 0.30, (z - 0.07) / 0.27)) * 0.5)   # люк
        prox = prox * ((z > -1.70) & (z < 1.20))                    # на скруглениях UV растянуты
        img = _rust(img, _edge_mask(prox, 5241 + wear, thr=0.52, gain=2.2), 5251)
        img = rust_spots(img, 0.04, seed=5221 + wear, threshold=0.82, freq=8,
                         color=RUST_A, color2=RUST_B)
    return add_noise(img, 3.0, seed=5231)


def paint_front_tex(wear=1):
    """Нос 256x128: u — поперёк (−X…+X), v — по высоте (y 0.50…1.25 м)."""
    W, H = 256, 128

    def row(y):
        return int(round((1.0 - (y - SIDE_Y0) / FRONT_H) * H))

    img = _paint_base(H, W, wear, 5301, lo_amt=0.30, dirt=0.20)
    _rect(img, 0, row(0.66), W, H, (96, 96, 92), 0.55)                   # нижняя юбка темнее
    if wear >= 1:
        yy, xx = np.mgrid[0:H, 0:W].astype(np.float32)
        y = SIDE_Y0 + (1.0 - (yy + 0.5) / H) * FRONT_H
        x = (xx + 0.5) / W * 2.2 - 1.1
        prox = 0.8 * np.clip(1.0 - (y - 0.54) / 0.22, 0.0, 1.0)       # нижняя кромка панели
        prox = np.maximum(prox, 0.55 * _smooth((np.abs(x) - 0.50) / 0.14) *   # щёки
                          np.clip(1.0 - (y - 0.60) / 0.30, 0.0, 1.0))
        img = _rust(img, _edge_mask(prox, 5341 + wear), 5351)
        img = rust_spots(img, 0.05, seed=5321 + wear, threshold=0.78, freq=8,
                         color=RUST_A, color2=RUST_B)
    return add_noise(img, 3.0, seed=5331)


def paint_rear_tex(wear=1):
    """Корма 256x256: u — поперёк (от наблюдателя за кормой), v — высота."""
    W, H = 256, 256
    img = _paint_base(H, W, wear, 5401, lo_amt=0.35, dirt=0.26)
    _vline(img, W // 2 - 1, (52, 52, 50), 0.65, 2)                       # стык створок
    _rect(img, 0, int(0.93 * H), W, H, (96, 96, 92), 0.55)
    if wear >= 1:
        yy, xx = np.mgrid[0:H, 0:W].astype(np.float32)
        y = SIDE_Y0 + (1.0 - (yy + 0.5) / H) * SIDE_H
        x = np.abs((xx + 0.5) / W * 2.2 - 1.1)
        prox = 0.8 * np.clip(1.0 - (y - 0.55) / 0.26, 0.0, 1.0)       # низ створок
        prox = np.maximum(prox, 0.5 * np.clip(1.0 - np.abs(x - 0.66) / 0.03, 0.0, 1.0) *
                          np.clip(1.0 - (y - 0.60) / 0.40, 0.0, 1.0))   # боковые кромки
        prox = np.maximum(prox, 0.6 * _smooth((x - 0.62) / 0.12) *
                          np.clip(1.0 - (y - 0.55) / 0.35, 0.0, 1.0))   # нижние углы
        img = _rust(img, _edge_mask(prox, 5441 + wear), 5451)
        img = rust_spots(img, 0.06, seed=5421 + wear, threshold=0.78, freq=8,
                         color=RUST_A, color2=RUST_B)
    return add_noise(img, 3.0, seed=5431)


def _mud(color, seed, size=64, spots=0.35):
    img = _fill(size, size, color)
    n = fbm(size, size, 4, 3, seed=seed)
    img = mix(img, _fill(size, size, (88, 76, 60)), np.clip(n - 0.45, 0, 1) * spots * 2.0)
    return add_noise(img, 5.0, seed=seed + 7)


def underbody_tex(wear=1):
    return _mud((58, 54, 50), 5501)


def wheel_well_tex(wear=1):
    return _mud((34, 32, 30), 5511, spots=0.45)


# --------------------------------------------------------------------------
#  Стекло, пластик, металл
# --------------------------------------------------------------------------
def glass_tex(wear=1):
    """Тёмное стекло 64x64: ровный вертикальный градиент без бликов и бликов-имитаций
    (по просьбе — чистое стекло); UV — 0..1 по панели."""
    h = w = 64
    img = vgrad((h, w), np.array([46, 60, 70], np.float32),
                np.array([16, 22, 28], np.float32), 1.0)
    return add_noise(img, 2.0, seed=5621)


def trim_tex(wear=1):
    return add_noise(_fill(64, 64, (48, 50, 52)), 5.0, seed=5701)


def rubber_tex(wear=1):
    return add_noise(_fill(32, 32, (22, 24, 26)), 4.0, seed=5711)


def chrome_tex(wear=1):
    img = vgrad((32, 32), np.array([226, 230, 232], np.float32),
                np.array([108, 114, 118], np.float32), 1.0)
    _hline(img, 15, (58, 64, 70), 0.85, 3)
    _hline(img, 12, (250, 252, 252), 0.60, 1)
    return add_noise(img, 3.0, seed=5721)


def bumper_tex(wear=1):
    img = vgrad((64, 64), np.array([52, 54, 56], np.float32),
                np.array([26, 28, 30], np.float32), 1.0)
    img = scratches(img, 0.05, seed=5731, color=(120, 122, 124), length=12, count=14)
    img = rust_spots(img, 0.05 + 0.06 * wear, seed=5741 + wear, threshold=0.70, freq=8,
                     color=(120, 90, 64), color2=(148, 112, 80))
    return add_noise(img, 4.0, seed=5751)


def steel_tex(wear=1):
    img = vgrad((128, 128), np.array([96, 100, 102], np.float32),
                np.array([58, 62, 64], np.float32), 1.0)
    n = fbm(128, 128, 12, 3, seed=5801)
    img = mix(img, np.array([40, 42, 44], np.float32), np.clip((n - 0.5) * 2, 0, 1) * 0.5)
    img = scratches(img, 0.05, seed=5811, color=(150, 154, 156), length=14, count=20)
    img = rust_spots(img, 0.10 + 0.12 * wear, seed=5821 + wear, threshold=0.66, freq=9,
                     color=(138, 104, 72), color2=(164, 128, 90))
    return add_noise(img, 5.0, seed=5831)


def mirror_tex(wear=1):
    img = vgrad((64, 64), np.array([176, 192, 200], np.float32),
                np.array([110, 128, 140], np.float32), 1.0)
    img[0:3, :] = np.array([40, 42, 44], np.float32)
    return add_noise(img, 3.0, seed=5931)


def grille_tex(wear=1):
    """Решётка радиатора: горизонтальные щели, период 16 px = 6 см."""
    img = _fill(64, 64, (60, 62, 64))
    y = np.mgrid[0:64, 0:64][0]
    slot = (y % 16) < 10
    img[slot] = np.array([14, 14, 16], np.float32)
    img[(y % 16) == 10] = np.array([112, 114, 116], np.float32)
    return add_noise(img, 4.0, seed=6001)


# --------------------------------------------------------------------------
#  Колесо: боковина, протектор, диск
# --------------------------------------------------------------------------
def tire_wall_tex(wear=1):
    """Боковина 128x128, mpt 0.92 м (полярная развёртка), центр = ось."""
    S = 128
    yy, xx = np.mgrid[0:S, 0:S].astype(np.float32)
    c = (S - 1) / 2.0
    r = np.hypot(xx - c, yy - c) * (0.92 / S)
    a = np.arctan2(yy - c, xx - c)
    img = _fill(S, S, (36, 36, 38))
    img[(r > 0.285) & (r < 0.312)] = np.array([22, 22, 24], np.float32)   # тень у обода
    img[np.abs(r - 0.372) < 0.006] = np.array([56, 56, 58], np.float32)   # ребро
    img[np.abs(r - 0.418) < 0.005] = np.array([50, 50, 52], np.float32)
    dash = (np.floor((a + math.pi) / (2 * math.pi) * 40) % 2 == 0) & (np.abs(r - 0.336) < 0.011)
    img[dash] = np.array([64, 64, 66], np.float32)                         # «надпись»
    img[r > 0.440] = np.array([26, 26, 28], np.float32)
    img = add_noise(img, 5.0, seed=6101)
    if wear:
        n = fbm(S, S, 6, 3, seed=6111)
        img = mix(img, np.array([92, 86, 72], np.float32),
                  np.clip((n - 0.58) * 2.2, 0, 1) * 0.22 * wear)
    return img


def tire_tread_tex(wear=1):
    """Протектор 64x64, mpt 0.20: тёмная резина + центральная канавка."""
    img = _fill(64, 64, (26, 26, 28))
    img[:, 30:34] = np.array([14, 14, 16], np.float32)
    img = add_noise(img, 5.0, seed=6201)
    if wear:
        n = fbm(64, 64, 6, 3, seed=6211)
        img = mix(img, np.array([90, 84, 68], np.float32),
                  np.clip((n - 0.58) * 2.2, 0, 1) * 0.28 * wear)
    return img


def rim_face_tex(wear=1):
    """Диск 128x128, mpt 0.60 м: светлый стальной диск с 6 отверстиями."""
    S = 128
    yy, xx = np.mgrid[0:S, 0:S].astype(np.float32)
    c = (S - 1) / 2.0
    m = 0.60 / S
    r = np.hypot(xx - c, yy - c) * m
    img = vgrad((S, S), np.array([196, 196, 192], np.float32),
                np.array([160, 160, 156], np.float32), 1.0)
    img[(r >= 0.250) & (r < 0.280)] = np.array([206, 206, 202], np.float32)  # борт диска
    img[r >= 0.280] = np.array([64, 64, 62], np.float32)
    img[(r > 0.165) & (r < 0.176)] = np.array([120, 120, 116], np.float32)   # у колпака
    for k in range(6):
        ang = math.pi / 6 + k * math.pi / 3
        hx = c + math.cos(ang) * 0.205 / m
        hy = c + math.sin(ang) * 0.205 / m
        d = np.hypot(xx - hx, yy - hy) * m
        img[d < 0.050] = np.array([118, 118, 114], np.float32)               # фаска
        img[d < 0.040] = np.array([28, 28, 30], np.float32)                  # отверстие
    img = rust_spots(img, 0.08 + 0.08 * wear, seed=6301 + wear, threshold=0.70, freq=9,
                     color=(140, 106, 74), color2=(166, 130, 92))
    return add_noise(img, 4.0, seed=6311)


def rim_back_tex(wear=1):
    return add_noise(_fill(32, 32, (70, 72, 74)), 5.0, seed=6321)


# --------------------------------------------------------------------------
#  Световые приборы
# --------------------------------------------------------------------------
def headlight_tex(wear=1):
    """Круглая фара 64x64, mpt 0.20 (полярная, центр = ось), линза r < 28 px."""
    img = _fill(64, 64, (70, 70, 66))
    y, x = np.mgrid[0:64, 0:64]
    r = np.hypot(x - 31.5, y - 31.5)
    img[r < 28] = np.array([236, 232, 212], np.float32)
    img[r < 21] = np.array([208, 208, 198], np.float32)
    img[r < 12] = np.array([244, 242, 226], np.float32)
    ring = ((r.astype(int) % 6) < 2) & (r < 28)
    img[ring] = img[ring] * 0.88
    return add_noise(img, 3.0, seed=6401)


def taillight_tex(wear=1):
    """Вертикальный задний фонарь 32x64, UV 0..1: янтарь / красный / белый."""
    img = _fill(64, 32, (52, 48, 46))
    img[4:22, 4:28] = np.array([214, 150, 44], np.float32)
    img[22:46, 4:28] = np.array([182, 40, 32], np.float32)
    img[46:60, 4:28] = np.array([214, 214, 206], np.float32)
    img[6:20, 8:16] = np.array([236, 184, 80], np.float32)
    img[24:44, 8:16] = np.array([214, 64, 48], np.float32)
    return add_noise(img, 3.0, seed=6411)


def signal_tex(wear=1):
    img = _fill(64, 64, (70, 66, 60))
    y, x = np.mgrid[0:64, 0:64]
    r = np.hypot(x - 31.5, y - 31.5)
    img[r < 28] = np.array([206, 148, 44], np.float32)
    img[r < 18] = np.array([232, 178, 66], np.float32)
    return add_noise(img, 3.0, seed=6421)


# --------------------------------------------------------------------------
#  Номерной знак — 128x64, UV 0..1
# --------------------------------------------------------------------------
def plate_tex(wear=1, text="W-452"):
    edge = np.array([90, 88, 80], np.float32)
    img = _fill(64, 128, (222, 220, 210))
    img[0:3, :] = edge
    img[-3:, :] = edge
    img[:, 0:3] = edge
    img[:, -3:] = edge
    m = digit_mask(text, 3, gap=2)
    if m is not None:
        mh, mw = m.shape
        y0, x0 = (64 - mh) // 2, (128 - mw) // 2
        big = np.zeros((64, 128), bool)
        big[y0:y0 + mh, x0:x0 + mw] = m
        img[big] = np.array([26, 28, 30], np.float32)
    img = dirt_gradient(img, 0.10 + 0.06 * wear, color=(120, 110, 90), invert=False, seed=6501)
    return add_noise(img, 4.0, seed=6511)


# --------------------------------------------------------------------------
#  Салон
# --------------------------------------------------------------------------
def int_panel_tex(wear=1):
    """Обшивка стен: тёмно-серый окрашенный металл/пластик с лёгкой потёртостью."""
    img = _fill(64, 64, (78, 78, 74))
    n = fbm(64, 64, 4, 3, seed=7101)
    img = mix(img, _fill(64, 64, (58, 58, 56)), np.clip(n - 0.45, 0, 1) * 1.2)
    img = scratches(img, 0.04, seed=7111, color=(122, 120, 112), length=10, count=10)
    if wear:
        img = rust_spots(img, 0.04, seed=7121, threshold=0.78, freq=7, color=(120, 86, 58), color2=(140, 100, 66))
    return add_noise(img, 4.0, seed=7131)


def int_roof_tex(wear=1):
    """Обшивка потолка: светлый серо-бежевый дерматин с пятнами."""
    img = _fill(64, 64, (168, 162, 148))
    n = fbm(64, 64, 3, 3, seed=7201)
    img = mix(img, _fill(64, 64, (140, 134, 120)), np.clip(n - 0.40, 0, 1) * 0.9)
    if wear:
        img = dirt_gradient(img, 0.10, color=(112, 100, 80), axis="v", power=2.0, seed=7211)
    return add_noise(img, 3.0, seed=7221)


def int_floor_tex(wear=1):
    """Резиновый коврик с рубчиком и грязью."""
    img = _fill(64, 64, (38, 38, 36))
    yy = np.arange(64)[:, None]
    ribs = ((yy % 4) < 2).astype(np.float32)
    img = img * (0.78 + 0.30 * ribs[:, :, None] * np.ones((1, 64, 1), np.float32))
    n = fbm(64, 64, 4, 3, seed=7301)
    img = mix(img, _fill(64, 64, (84, 72, 58)), np.clip(n - 0.52, 0, 1) * 0.8 * (0.6 + 0.4 * wear))
    return add_noise(img, 3.0, seed=7311)


def int_fabric_tex(wear=1):
    """Обивка сидений: коричнево-серая ткань, диагональная строчка, затёртые места."""
    img = _fill(64, 64, (96, 82, 66))
    yy, xx = np.mgrid[0:64, 0:64]
    seam = ((xx + yy) % 16 == 0) | ((xx - yy) % 16 == 0)
    img[seam] = np.array([58, 48, 38], np.float32)
    weave = ((xx + yy) % 2 == 0)
    img[weave] = img[weave] * 0.94
    n = fbm(64, 64, 4, 3, seed=7401)
    img = mix(img, _fill(64, 64, (128, 112, 90)), np.clip(n - 0.55, 0, 1) * 0.9 * (0.5 + 0.5 * wear))
    return add_noise(img, 4.0, seed=7411)


def int_door_tex(wear=1):
    """Карта двери и подлокотник: светло-серая обивка с горизонтальным тиснением."""
    img = _fill(64, 64, (122, 118, 106))
    yy = np.arange(64)[:, None]
    ribs = ((yy % 8) < 1).astype(np.float32)
    img = img * (1.0 - 0.18 * ribs[:, :, None] * np.ones((1, 64, 1), np.float32))
    n = fbm(64, 64, 3, 3, seed=7501)
    img = mix(img, _fill(64, 64, (96, 92, 82)), np.clip(n - 0.45, 0, 1) * 0.9)
    if wear:
        img = dirt_gradient(img, 0.12, color=(90, 78, 60), axis="v", power=2.4, seed=7511)
    return add_noise(img, 4.0, seed=7521)


def int_gauges_tex(wear=1):
    """Щиток приборов 128x64, UV 0..1 по панели: спидометр в центре (центр u=0.5, v=0.56), два малых прибора по краям.

    Нулевая отметка спидометра — слева-снизу, дальше по часовой до 120 км/ч (ход 270°); стрелка — узел speedo_needle."""
    W, H = 128, 64
    img = _fill(H, W, (30, 32, 34))
    img = add_noise(img, 3.0, seed=7601)
    yy, xx = np.mgrid[0:H, 0:W].astype(np.float32)

    def dial(cx, cy, r, ticks, long_every, r_in=0.78, sweep=270.0):
        d = np.hypot(xx - cx, yy - cy)
        img[d < r] = np.array([214, 210, 190], np.float32)          # светлый циферблат
        img[(d < r) & (d > r - 1.6)] = np.array([84, 86, 88], np.float32)
        img[d < r - 1.6] = np.array([20, 22, 24], np.float32)       # тёмная середина
        for k in range(ticks + 1):
            a = math.radians(-sweep / 2 + sweep * k / ticks)        # от вертикали по часовой
            r0 = r * (r_in - (0.10 if k % long_every == 0 else 0.0))
            r1 = r * 0.93
            steps = max(2, int((r1 - r0) * 2))
            for q in range(steps + 1):
                rr = r0 + (r1 - r0) * q / steps
                px, py = cx + rr * math.sin(a), cy - rr * math.cos(a)
                ix, iy = int(round(px)), int(round(py))
                if 0 <= ix < W and 0 <= iy < H:
                    img[iy, ix] = np.array([232, 228, 206], np.float32) if k % long_every == 0 else np.array([160, 156, 140], np.float32)

    cx, cy = SPEEDO_CENTER_PX
    dial(cx, cy, 20.0, 12, 2)                                       # спидометр: метки каждые 10 км/ч, длинные каждые 20
    dial(24, 33, 10.0, 6, 3, r_in=0.70, sweep=200.0)                # топливо/температура слева
    dial(104, 33, 10.0, 6, 3, r_in=0.70, sweep=200.0)               # давление масла справа
    # красная зона и стрелки малых приборов
    for (mx, my, ang) in ((24, 33, -30.0), (104, 33, 20.0)):
        a = math.radians(ang)
        for q in range(0, 8):
            ix, iy = int(round(mx + q * math.sin(a))), int(round(my - q * math.cos(a)))
            img[iy, ix] = np.array([220, 70, 44], np.float32)
    # контрольные лампы внизу: красная, зелёная, янтарная
    for k, col in enumerate(((210, 52, 44), (60, 190, 90), (226, 160, 48), (210, 52, 44), (90, 150, 220))):
        x0 = 44 + k * 10
        img[56:60, x0:x0 + 5] = np.array(col, np.float32)
    # рамка щитка
    img[0:2, :] = np.array([12, 12, 14], np.float32)
    img[-2:, :] = np.array([12, 12, 14], np.float32)
    img[:, 0:2] = np.array([12, 12, 14], np.float32)
    img[:, -2:] = np.array([12, 12, 14], np.float32)
    return img


def int_needle_tex(wear=1):
    """Стрелка прибора: оранжево-красная."""
    return add_noise(_fill(16, 16, (222, 86, 40)), 3.0, seed=7701)


# --------------------------------------------------------------------------
#  Каталог
# --------------------------------------------------------------------------
def _spec(texname, gen, mpt, metallic=0.0, smoothness=0.4, cell=128):
    return dict(tex=texname, gen=gen, mpt=mpt, metallic=metallic,
                smoothness=smoothness, cell=cell, key=None)


def build_catalog(wear=1):
    """Материалы буханки. mpt — метров поверхности на тайл.

    У панелей кузова, стёкол, номеров и фонарей UV уже в 0..1 (mpt = 1.0).
    """
    w = wear
    return {
        "paint_side": _spec("uaz_paint_side", lambda: paint_side_tex(w), 1.0, 0.10, 0.35, 512),
        "paint_top": _spec("uaz_paint_top", lambda: paint_top_tex(w), 1.0, 0.10, 0.35, 512),
        "paint_front": _spec("uaz_paint_front", lambda: paint_front_tex(w), 1.0, 0.10, 0.35, 256),
        "paint_rear": _spec("uaz_paint_rear", lambda: paint_rear_tex(w), 1.0, 0.10, 0.35, 256),
        "underbody": _spec("uaz_underbody", lambda: underbody_tex(w), 1.0, 0.0, 0.15, 64),
        "wheel_well": _spec("uaz_wheel_well", lambda: wheel_well_tex(w), 1.0, 0.0, 0.10, 64),
        "glass": _spec("uaz_glass", lambda: glass_tex(w), 1.0, 0.65, 0.75, 64),
        "tire_wall": _spec("uaz_tire_wall", lambda: tire_wall_tex(w), 0.92, 0.0, 0.15, 128),
        "tire_tread": _spec("uaz_tire_tread", lambda: tire_tread_tex(w), 0.20, 0.0, 0.10, 64),
        "rim_face": _spec("uaz_rim_face", lambda: rim_face_tex(w), 0.60, 0.70, 0.45, 128),
        "rim_back": _spec("uaz_rim_back", lambda: rim_back_tex(w), 0.50, 0.50, 0.30, 32),
        "headlight": _spec("uaz_headlight", lambda: headlight_tex(w), 0.28, 0.20, 0.60, 64),
        "taillight": _spec("uaz_taillight", lambda: taillight_tex(w), 1.0, 0.20, 0.60, 64),
        "signal": _spec("uaz_signal", lambda: signal_tex(w), 0.10, 0.20, 0.60, 64),
        "steel": _spec("uaz_steel", lambda: steel_tex(w), 1.0, 0.60, 0.35, 128),
        "trim": _spec("uaz_trim", lambda: trim_tex(w), 0.5, 0.0, 0.30, 64),
        "rubber": _spec("uaz_rubber", lambda: rubber_tex(w), 0.5, 0.0, 0.15, 32),
        "chrome": _spec("uaz_chrome", lambda: chrome_tex(w), 0.3, 0.90, 0.70, 32),
        "bumper": _spec("uaz_bumper", lambda: bumper_tex(w), 0.5, 0.40, 0.30, 64),
        "mirror": _spec("uaz_mirror", lambda: mirror_tex(w), 0.5, 0.80, 0.80, 64),
        "grille": _spec("uaz_grille", lambda: grille_tex(w), 0.25, 0.60, 0.40, 64),
        "plate": _spec("uaz_plate", lambda: plate_tex(w), 1.0, 0.0, 0.35, 128),
        # салон
        "int_panel": _spec("uaz_int_panel", lambda: int_panel_tex(w), 0.5, 0.0, 0.25, 64),
        "int_roof": _spec("uaz_int_roof", lambda: int_roof_tex(w), 0.5, 0.0, 0.20, 64),
        "int_floor": _spec("uaz_int_floor", lambda: int_floor_tex(w), 0.4, 0.0, 0.10, 64),
        "int_fabric": _spec("uaz_int_fabric", lambda: int_fabric_tex(w), 0.3, 0.0, 0.10, 64),
        "int_door": _spec("uaz_int_door", lambda: int_door_tex(w), 0.5, 0.0, 0.20, 64),
        "int_gauges": _spec("uaz_int_gauges", lambda: int_gauges_tex(w), 1.0, 0.0, 0.50, 128),
        "int_needle": _spec("uaz_int_needle", lambda: int_needle_tex(w), 0.1, 0.0, 0.30, 16),
    }
