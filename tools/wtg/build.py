"""
build.py — сборка всех ассетов ВЭУ для Unity.

Что делает:
  1. генерирует текстуры (кэш по имени) в Assets/WindTurbinePark/Textures;
  2. для каждой из 8 вариаций собирает геометрию, применяет LOD,
     объединяет статику и пишет .dae;
  3. пишет манифест JSON (габариты, узлы для анимации, точки лазания,
     параметры материалов) — по нему работает визард в Unity;
  4. рисует обзорные превью в docs/preview (для документации и проверки).

Запуск:  python3 tools/wtg/build.py [--only 3] [--no-preview]
"""
from __future__ import annotations

import argparse
import json
import os
import sys
import time

import numpy as np

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
REPO = os.path.abspath(os.path.join(HERE, "..", ".."))
ASSETS = os.path.join(REPO, "Assets", "WindTurbinePark")
TEX_DIR = os.path.join(ASSETS, "Textures")
MODEL_DIR = os.path.join(ASSETS, "Models")
DOCS = os.path.join(REPO, "docs", "preview")

import collada
import materials as M
import preview as PV
import texture as T
import turbine as TB
import variants as V


def tex_size(name: str) -> tuple[int, int]:
    if name.startswith("blade_"):
        return (256, 256)
    if name.startswith("concrete_base"):
        return (256, 256)
    return (128, 128)


def build_textures(cache: dict) -> dict:
    os.makedirs(TEX_DIR, exist_ok=True)
    for v in V.VARIANTS:
        cat = M.build_catalog(v.wear, v.paint, v.paint2, v.number)
        for mname, info in cat.items():
            t = info["tex"]
            if t in cache:
                continue
            img = info["gen"]()
            out = T.quantize(img, levels=32, dither=1.0)
            cache[t] = out
            os.makedirs(TEX_DIR, exist_ok=True)
            from PIL import Image
            Image.fromarray(out, "RGB").save(os.path.join(TEX_DIR, f"{t}.png"))
    return cache


def node_tree_meta(root: TB.Node) -> list[dict]:
    """Иерархия узлов + ЛОКАЛЬНЫЕ матрицы.

    Матрицы нужны Unity: импортёр COLLADA не всегда правильно разбирает
    <matrix> и «роняет» гондолу с ротором к основанию башни. Вместо того
    чтобы полагаться на импортёр, редактор выставит позы узлов сам —
    из этих чисел.
    """
    out = []

    def rec(n, path):
        p = path + "/" + n.name if path else n.name
        entry = {"path": p, "name": n.name, "role": n.meta.get("role", ""),
                 "triangles": sum(q.tri_count() for q in n.parts),
                 "transform": [round(v, 6) for row in n.transform for v in row],
                 "meta": {k: v for k, v in n.meta.items()
                          if not isinstance(v, (dict,)) or k == "chassis"}}
        if n.meta.get("chassis"):
            entry["meta"]["chassis"] = n.meta["chassis"]
        if n.meta.get("ladders"):
            entry["meta"]["ladders"] = n.meta["ladders"]
        if n.meta.get("anchor"):
            entry["meta"]["anchor"] = n.meta["anchor"]
        out.append(entry)
        for c in n.children:
            rec(c, p)

    rec(root, "")
    return out


def bbox(root: TB.Node) -> dict:
    from geom import m_apply
    lo = [1e9] * 3
    hi = [-1e9] * 3
    for n in root.walk():
        M4 = n.world_matrix()
        for p in n.parts:
            for v in p.verts:
                w = m_apply(M4, v)
                for i in range(3):
                    lo[i] = min(lo[i], w[i])
                    hi[i] = max(hi[i], w[i])
    return {"min": [round(x, 3) for x in lo], "max": [round(x, 3) for x in hi],
            "size": [round(hi[i] - lo[i], 3) for i in range(3)]}


def ladders_of(root: TB.Node) -> list[dict]:
    """Все лестницы с параметрами для генератора лазания в Unity."""
    res = []
    for n in root.walk():
        for L in n.meta.get("ladders", []):
            # в JSON пишем "base" (как ждёт WtgManifest), а не "basePoint"
            e = dict(L)
            e["base"] = e.pop("base", None) or e.get("base")
            e.pop("basePoint", None)
            res.append(e)
        if n.meta.get("ladders"):
            n.meta.pop("ladders")
    return res


def build_one(v: V.Variant, cache: dict) -> dict:
    t0 = time.time()
    root = TB.build_turbine(v)
    raw_tris = root.stats()[0]
    ladders = ladders_of(root)
    chassis = None
    for n in root.walk():
        if "chassis" in n.meta:
            chassis = n.meta.pop("chassis")
    TB.apply_lod(root, 2)
    TB.merge_static(root)
    tris = root.stats()[0]
    cat = M.build_catalog(v.wear, v.paint, v.paint2, v.number)
    # материалы для glTF/Unity
    for mname, info in cat.items():
        info["mpt"] = info["mpt"]
    fname = f"WTG_{v.idx:02d}.dae"
    path = os.path.join(MODEL_DIR, fname)
    # номер на башне — отдельный материал у каждой машины (иначе Unity
    # склеит их по имени и на всех башнях будет «1»)
    alias = {"number": f"number{chr(95)}{v.number}"}
    collada.write_dae(root, path, cat, tex_dir_rel="../Textures", alias=alias)
    info = {
        "id": v.idx,
        "name": v.name,
        "model": f"Models/{fname}",
        "notes": v.notes,
        "wear": v.wear,
        "paint": v.paint,
        "paint2": v.paint2,
        "number": v.number,
        "towerHeight": v.tower_h,
        "rotorDiameter": round(v.rotor_r * 2, 2),
        "blades": v.blades,
        "hubHeight": round(v.tower_h + v.nacelle_h * 0.5, 2),
        "bbox": bbox(root),
        "triangles": tris,
        "trianglesLod0": raw_tris,
        "runtime": {
            "chassisCenter": chassis["center"] if chassis else [0, 0, 0],
            "chassisRadius": 3.2,
            "ladders": ladders,
            "climbTopY": round(v.tower_h - 0.4, 2),
            "nacelleY": round(v.tower_h + 0.14, 2),
            "rotorRadius": round(v.rotor_r * 0.965, 2),
            "nominalRpm": 15.0,
            "towerRadiusBottom": round(v.tower_r0, 3),
            "towerRadiusTop": round(v.tower_r1, 3),
            "nacelleWidth": round(v.nacelle_w, 3),
            "nacelleLength": round(v.nacelle_len, 3),
            "nacelleHeight": round(v.nacelle_h, 3),
            "foundationRadius": round(v.tower_r0 + 1.75, 3),
            "yawAxis": "y",
        },
        "materials": [{"name": (f"number_{val['tex'].split('_')[1]}"
                                if k == "number" else k),
                       "texture": f"Textures/{val['tex']}.png",
                       "metresPerTile": val["mpt"],
                       "metallic": val["metallic"],
                       "smoothness": val["smoothness"]}
                      for k, val in cat.items()],
        "nodes": node_tree_meta(root),
    }
    print(f"  WTG_{v.idx:02d} {v.name:<14} {raw_tris:>6} -> {tris:>6} tris   "
          f"{time.time() - t0:.1f}s")
    return info


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--only", type=int, default=None)
    ap.add_argument("--no-preview", action="store_true")
    args = ap.parse_args()

    os.makedirs(MODEL_DIR, exist_ok=True)
    print("[1/3] текстур.")
    cache = build_textures({})
    print(f"  {len(cache)} уникальных текстур")
    # тайл земли перерисован в палитру травы (тёмно-зелёный, как низ травинки)
    # + в него вписан силуэт травы. Генерируем здесь, чтобы цвета земли и травы
    # менялись в одном проходе сборки.
    if not args.only:
        import field as F
        for name in ("field_grass", "field_rock"):
            img = T.quantize(F.grass_field_tex() if name == "field_grass"
                             else F.rock_field_tex())
            from PIL import Image
            Image.fromarray(img, "RGB").save(os.path.join(TEX_DIR, f"{name}.png"))
        print("  земля: field_grass, field_rock перерисованы в тон траве")

    print("[2/3] модели.")
    infos = []
    for v in V.VARIANTS:
        if args.only and v.idx != args.only:
            continue
        infos.append(build_one(v, cache))

    if not args.only:
        manifest = {
            "generated": time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime()),
            "units": "meters",
            "upAxis": "Y",
            "turbines": infos,
        }
        with open(os.path.join(ASSETS, "wtg_manifest.json"), "w") as f:
            json.dump(manifest, f, indent=2, ensure_ascii=False)
        print(f"  манифест: {len(infos)} машин")

    if not args.no_preview:
        print("[3/3] превью.")
        render_previews(infos)
    print("готово.")


def render_previews(infos):
    from PIL import Image
    os.makedirs(DOCS, exist_ok=True)
    tiles = []
    for info in infos:
        v = V.get(info["id"])
        root = TB.build_turbine(v)
        cat = M.build_catalog(v.wear, v.paint, v.paint2, v.number)
        teximgs = {}
        matmap = {}
        for k, val in cat.items():
            name = val["tex"]
            matmap[k] = {"tex": name, "mpt": val["mpt"]}
            if name not in teximgs:
                teximgs[name] = T.quantize(val["gen"]())
        # кадр должен вмещать ВСЮ машину по высоте: башня + ротор (≈136 м),
        # иначе лопасти и плита обрезаются краем кадра
        total_h = v.tower_h + v.rotor_r
        dist = max(v.rotor_r * 2.45 + 9.0, total_h * 1.45)
        eye = (dist * 0.50, total_h * 0.52, dist * 0.86)
        target = (0, total_h * 0.46, 0)
        cam = PV.Camera(eye, target, fov=47, w=820, h=760)
        img = PV.render(root, matmap, teximgs, cam, bg=None,
                        fog=(168, 172, 166), fog_start=v.tower_h * 2.2,
                        fog_end=v.tower_h * 9.0, ssao=True)
        tiles.append(np.clip(img, 0, 255).astype(np.uint8))
        Image.fromarray(tiles[-1]).save(os.path.join(DOCS, f"wtg_{v.idx:02d}.png"))
    # контактный лист 4x2
    h, w = tiles[0].shape[:2]
    sheet = Image.new("RGB", (w * 4, h * 2))
    for i, t in enumerate(tiles):
        sheet.paste(Image.fromarray(t), ((i % 4) * w, (i // 4) * h))
    sheet.resize((w * 2, h), Image.LANCZOS).save(os.path.join(DOCS, "overview.png"))
    print(f"  превью: {DOCS}")


if __name__ == "__main__":
    main()
