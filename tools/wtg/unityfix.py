"""
unityfix.py — привести папку Assets/WindTurbinePark в вид, который Unity 6
импортирует без сюрпризов.

Проблемы, которые решает:
  1. В COLLADA-моделях <init_from> указывает на «../Textures/*.png». Unity 6
     такой путь вне папки модели не грузит — материалы получаются серыми, без
     текстуры. Правим на «Textures/<имя>.png» и кладём копию текстур внутрь
     папки Models (Unity подхватывает их как ассеты рядом с моделью).
  2. В поле bbox модели низ уходит на -1.4 м (основание) — при постановке на
     высоту сайта оно уходит в землю на 1.4 м. Пишем в манифест высоту
     «footprint» и сдвиг, чтобы префаб садился подошвой на 0.
  3. Дописываем в манифест, какие материалы у каждой модели реально есть.

Запуск: python3 tools/wtg/unityfix.py
Идемпотентно: повторный запуск ничего не ломает.
"""
from __future__ import annotations

import json
import os
import re
import shutil

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.abspath(os.path.join(HERE, "..", ".."))
ROOT = os.path.join(REPO, "Assets", "WindTurbinePark")
MODELS = os.path.join(ROOT, "Models")
TEX = os.path.join(ROOT, "Textures")
MANIFEST = os.path.join(ROOT, "wtg_manifest.json")


def fix_dae_texture_paths() -> int:
    """../Textures/x.png -> Textures/x.png, плюс копия текстуры в Models/Textures."""
    changed = 0
    inner = os.path.join(MODELS, "Textures")
    os.makedirs(inner, exist_ok=True)
    for name in sorted(os.listdir(MODELS)):
        if not name.lower().endswith(".dae"):
            continue
        path = os.path.join(MODELS, name)
        src = open(path, encoding="utf-8").read()
        new = src.replace("../Textures/", "Textures/")
        if new != src:
            open(path, "w", encoding="utf-8").write(new)
            changed += 1
        # копируем только те текстуры, на которые модель ссылается
        for tex in set(re.findall(r"<init_from>Textures/([\w\-\.]+)</init_from>", new)):
            s = os.path.join(TEX, tex)
            d = os.path.join(inner, tex)
            if os.path.exists(s) and not os.path.exists(d):
                shutil.copy2(s, d)
    return changed


def fix_axis_offsets() -> int:
    """В манифест: baseOffsetY (низ модели) и axisSigns для анимации.

    В COLLADA модель стоит «подошвой» на y=-1.4. Unity ставит префаб прямо в
    точку сайта, поэтому основание уходит в землю. Пишем сдвиг, чтобы код
    редактора мог поставить корень на нужную высоту.
    """
    data = json.load(open(MANIFEST, encoding="utf-8"))
    changed = 0
    for t in data["turbines"]:
        low = t.get("bbox", {}).get("min", [0, 0, 0])[1]
        rt = t["runtime"]
        if rt.get("baseOffsetY") != low:
            rt["baseOffsetY"] = low
            changed += 1
        # ось ротора и лопастей — Z (по данным модели), а не X/Y
        rt.setdefault("rotorAxis", "z")
        rt.setdefault("bladeAxis", "y")
        t["materialsInModel"] = [m["name"] for m in t.get("materials", [])]
    if changed:
        json.dump(data, open(MANIFEST, "w", encoding="utf-8"),
                  ensure_ascii=False, indent=1)
    return changed


def main():
    print("unityfix: собираю папку ассетов для Unity 6")
    n = fix_dae_texture_paths()
    print(f"  моделей с исправленными путями к текстурам: {n}")
    m = fix_axis_offsets()
    print(f"  полей baseOffsetY обновлено: {m}")
    inner = os.path.join(MODELS, "Textures")
    print(f"  текстур рядом с моделями: {len(os.listdir(inner)) if os.path.isdir(inner) else 0}")


if __name__ == "__main__":
    main()
