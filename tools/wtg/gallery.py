"""
gallery.py — рендер «витрины»: детали конструкций и лист текстур для docs.
Запуск: python3 tools/wtg/gallery.py
"""
from __future__ import annotations

import os
import sys

import numpy as np
from PIL import Image

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
REPO = os.path.abspath(os.path.join(HERE, "..", ".."))
DOCS = os.path.join(REPO, "docs", "preview")

import materials as M
import preview as PV
import texture as T
import turbine as TB
import variants as V


def build_mats(v):
    cat = M.build_catalog(v.wear, v.paint, v.paint2, v.number)
    teximgs, matmap = {}, {}
    for k, val in cat.items():
        n = val["tex"]
        matmap[k] = {"tex": n, "mpt": val["mpt"]}
        if n not in teximgs:
            teximgs[n] = T.quantize(val["gen"]())
    return matmap, teximgs


def shot(root, matmap, teximgs, eye, tgt, fov, size, name, fog=(168, 172, 166),
         fog_start=250, fog_end=900):
    cam = PV.Camera(eye, tgt, fov=fov, w=size[0], h=size[1])
    img = PV.render(root, matmap, teximgs, cam, bg=None, fog=fog,
                    fog_start=fog_start, fog_end=fog_end, ssao=True)
    Image.fromarray(np.clip(img, 0, 255).astype(np.uint8)).save(os.path.join(DOCS, name))
    return img


def main():
    os.makedirs(DOCS, exist_ok=True)
    # 1. детали: лестница с обручем, вход, площадка на башне, гондола
    v = V.get(5)
    root = TB.build_turbine(v)
    matmap, teximgs = build_mats(v)
    H = v.tower_h
    R = v.tower_r0
    # лестницу снимаем СБОКУ и целиком: важно видеть, что она идёт по
    # конусу башни, а не висит в воздухе
    shot(root, matmap, teximgs, (-16.0, H * 0.30, -R - 14.0),
         (0, H * 0.30, -R * 0.55), 52, (900, 640),
         "detail_ladder.png", fog_start=H * 0.9, fog_end=H * 3.2)
    # камера смотрит на дверь: она теперь на середине грани (90°+10°),
    # поэтому целимся по нормали двери, а не строго по +Z
    import math as _m
    _a = _m.radians(90.0 + 360.0 / 18.0 * 0.5)
    shot(root, matmap, teximgs,
         (_m.cos(_a) * (R + 9.0), 2.6, _m.sin(_a) * (R + 9.0)),
         (_m.cos(_a) * R, 1.9, _m.sin(_a) * R), 50, (900, 640),
         "detail_door.png", fog_start=60, fog_end=300)
    # номер на корпусе крупным планом
    shot(root, matmap, teximgs, (2.0, H * 0.385, 16.0), (0, H * 0.385, 0), 34,
         (900, 640), "detail_number.png", fog_start=200, fog_end=700)
    shot(root, matmap, teximgs, (7.0, H * 0.31 + 2.2, 7.5), (0, H * 0.30, R), 46,
         (900, 640), "detail_platform.png", fog_start=60, fog_end=300)
    shot(root, matmap, teximgs, (12.0, H + 2.0, 10.0), (0, H + 0.6, 2.0), 42,
         (900, 640), "detail_nacelle.png", fog_start=120, fog_end=500)
    # низ лестницы: видно, примыкает ли она к бетону и к башне
    shot(root, matmap, teximgs, (3.2, 2.4, -R - 9.0), (0, 1.2, -R - 0.6), 55,
         (900, 640), "detail_ladder_base.png", fog_start=40, fog_end=220)
    # верх: площадка у выхода с лестницы
    shot(root, matmap, teximgs, (6.0, H - 0.6, -R - 7.0), (0, H - 1.2, -3.0), 55,
         (900, 640), "detail_ladder_top.png", fog_start=120, fog_end=500)

    # 2. лист текстур: по одному представителю каждого семейства
    names = ["paint_offwhite_2", "paint_red_2", "blade_2", "concrete_2", "apron_2",
             "galv_2", "grate_2", "hazard_2", "rust_3", "solar_1", "label_WTG-01_2",
             "sign_warn_2", "sign_elec_2", "wood_3", "grass_2", "plastic_1"]
    v2 = V.get(2)
    cat2 = M.build_catalog(2, v2.paint, v2.paint2, v2.number)
    cat3 = M.build_catalog(3, v2.paint, v2.paint2, v2.number)
    cat1 = M.build_catalog(1, v2.paint, v2.paint2, v2.number)
    allcat = dict(cat2); allcat.update(cat1); allcat.update(cat3)
    by_tex = {val["tex"]: val for val in allcat.values()}
    tiles = []
    for n in names:
        if n in by_tex:
            tiles.append((n, T.quantize(by_tex[n]["gen"]())))
    cols = 4
    cell = 132
    rows = (len(tiles) + cols - 1) // cols
    sheet = Image.new("RGB", (cell * cols + 8, cell * rows + 8), (18, 20, 24))
    for i, (n, im) in enumerate(tiles):
        sheet.paste(Image.fromarray(im).resize((128, 128), Image.NEAREST),
                    ((i % cols) * cell + 6, (i // cols) * cell + 6))
    sheet.save(os.path.join(DOCS, "textures.png"))

    # 3. лист состояний: одна и та же машина с разным износом (со стороны номера)
    tiles = []
    for idx in (1, 3, 5, 8):
        vv = V.get(idx)
        rt = TB.build_turbine(vv)
        mm, ti = build_mats(vv)
        cam = PV.Camera((2.6, 8.2, 21.0), (0, 7.4, 0), fov=50, w=430, h=600)
        im = PV.render(rt, mm, ti, cam, bg=None, fog=(168, 172, 166),
                       fog_start=40, fog_end=220, ssao=True)
        tiles.append(np.clip(im, 0, 255).astype(np.uint8))
    hh, ww = tiles[0].shape[:2]
    st = Image.new("RGB", (ww * 4 + 12, hh + 8), (18, 20, 24))
    for i, t in enumerate(tiles):
        st.paste(Image.fromarray(t), (i * (ww + 4) + 2, 4))
    st.save(os.path.join(DOCS, "states.png"))
    print("gallery ok:", DOCS)


if __name__ == "__main__":
    main()
