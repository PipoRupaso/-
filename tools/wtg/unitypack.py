"""
unitypack.py — архив папки Assets/WindTurbinePark для Unity.

Тот самый путь «без git»: пользователь скачивает zip, распаковывает внутрь
папки Assets своего Unity-проекта и всё. Внутри — точно та же папка, что
в репозитории, включая field.json, текстуры и скрипты меню.

Запуск: python3 tools/wtg/unitypack.py
Результат: docs/WTG-WindTurbinePark-Unity.zip
"""
from __future__ import annotations

import os
import zipfile

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.abspath(os.path.join(HERE, "..", ".."))
SRC = os.path.join(REPO, "Assets", "WindTurbinePark")
OUT = os.path.join(REPO, "docs", "WTG-WindTurbinePark-Unity.zip")

SKIP_DIRS = {"__pycache__", ".git", "Library", "Temp", "obj"}
SKIP_EXT = {".pyc", ".meta"}


def main():
    n = 0
    total = 0
    with zipfile.ZipFile(OUT, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as z:
        for root, dirs, files in os.walk(SRC):
            dirs[:] = [d for d in dirs if d not in SKIP_DIRS]
            for f in sorted(files):
                if os.path.splitext(f)[1].lower() in SKIP_EXT:
                    continue
                path = os.path.join(root, f)
                rel = os.path.relpath(path, SRC)
                # в архиве корень уже называется WindTurbinePark — его и
                # кладут в Assets, поэтому префикс не дублируем
                z.write(path, os.path.join("WindTurbinePark", rel))
                n += 1
                total += os.path.getsize(path)
    print(f"  файлов: {n}, распакованный объём: {total / 1e6:.1f} МБ")
    print(f"  архив: {OUT} ({os.path.getsize(OUT) / 1e6:.1f} МБ)")
    return OUT


if __name__ == "__main__":
    main()
