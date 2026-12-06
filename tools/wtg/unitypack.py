"""
unitypack.py — архив папки Assets/WindTurbinePark для Unity.

Тот самый путь «без git»: пользователь скачивает zip и распаковывает его
в КОРЕНЬ папки проекта (туда, где лежат Assets, ProjectSettings, Packages) —
WinRAR/Explorer/Ark сами положат файлы в Assets/WindTurbinePark.

Раньше архив содержал папку WindTurbinePark без Assets/ и без .meta, и
распаковка «в проект» давала голую папку сбоку — Unity её не видела,
меню Tools не появлялось.

Внутри:
  • Assets/WindTurbinePark/... — ассеты и скрипты (без .meta: их Unity
    создаёт сама при первом импорте);
  • КАК-УСТАНОВИТЬ.txt — короткая шпаргалка наверху архива.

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
SKIP_EXT = {".pyc"}

README = """Nordwind NW-3 — парк из 9 ВЭУ для Unity
=====================================

ЧТО ДЕЛАТЬ (2 минуты)

 1. Создайте пустой проект Unity: New project -> 3D (Built-in или URP).
 2. Распакуйте ЭТОТ архив в КОРЕНЬ папки проекта — туда, где уже лежат
    папки Assets, ProjectSettings, Packages. Не внутрь Assets.
    (Годится и «Распаковать в текущую папку» для папки проекта.)
 3. Вернитесь в Unity, дождитесь импорта (1-3 минуты).
 4. Появится меню Tools -> ВЭУ. Нажмите
    «6. Собрать всё заново». Сцена соберётся сама, нажмите Play.

ЕСЛИ МЕНЮ Tools -> ВЭУ НЕТ

  * Проверьте в окне Project, что видна папка Assets/WindTurbinePark.
    Если её нет — архив распакован не туда: распакуйте в корень проекта.
  * Откройте Console (Ctrl+Shift+C). Скрипты пишут строку
    «[ВЭУ] скрипты загружены». Если её нет — папка не в Assets.
  * Красные ошибки компиляции в Console: пришлите текст, а не скриншот.

ЕСЛИ КРАСНАЯ ОШИБКА В CONSOLE

  Unity не компилирует проект целиком, пока есть хоть одна ошибка в
  скриптах — тогда меню Tools тоже может пропасть. Смотрите последнюю
  строку внизу окна Console и присылайте её ТЕКСТОМ.

  Сцена уже на месте? Откройте Assets/WindTurbinePark/Scenes/WindTurbinePark
  и нажмите Play — или пройдите меню 0 → 6.

УПРАВЛЕНИЕ

  WASD — идти, Shift — бег, ЛКМ/ПКМ — захват мыши,
  E — взяться за лестницу (наверху тоже), W/S — вверх/вниз,
  Esc — освободить курсор.

ЧТО НОВОГО В ЭТОЙ СБОРКЕ

  * Земля перекрашена в тон травы: раньше поле было заметно светлее и
    желтее кустиков. Теперь у земли та же палитра, что у низа травинки,
    и в тайл вписан силуэт травы — вдали поле не выглядит лысым.
  * Трава гуще (18 травинок на м² у ног вместо 12) и тянется до 110 м
    тремя кольцами плотности.
  * Травинки разной высоты и толщины (±42%), попадаются совсем низкие.
  * На лугу растут цветы: ромашка, василёк, лютик, клевер (~7% от травы).
  * Трава не прорастает сквозь дороги и бетонные площадки.
  * Ретро-фильтр: зерно и размытие по краям на максимуме, добавлен
    мощный блум — светлые участки пересвечиваются в белый.
  * ИСПРАВЛЕНО: ретро-фильтр вообще не включался в URP — камера не
    начинала рендерить в RenderTexture (в проверке требовался RawImage,
    которого больше нет). Теперь эффект работает с первого кадра.
  * ИСПРАВЛЕНО: цветы рисовались травой (вариант текстуры терялся при
    упаковке) — теперь на лугу видны ромашка, василёк, лютик, клевер.
  * ИСПРАВЛЕНО: плашка «Display 1 · No cameras rendering» в Game-окне.
    Фильтр рендерит камеру в RenderTexture, поэтому для Unity она «ничего
    не выводит». Теперь фильтр заводит служебную пустую камеру — плашка
    исчезает, картинка не меняется. Если что-то пойдёт не так:
    Tools -> ВЭУ -> 4д (выключит фильтр, камера снова рисует напрямую).
  * ИСПРАВЛЕНО: фриз при переходе границы зон. Раньше при каждом шаге
    через границу ячейки 12 м трава собиралась заново целиком (сотни
    тысяч операций в одном кадре) — отсюда рывок. Теперь поле разбито на
    13x13 участков (~23 м): при переходе собирается один-два участка,
    остальные просто меняют номер, а данные в видеопамяти не трогаются
    вообще (у каждого участка свой постоянный диапазон в общем буфере —
    буфер не пересоздаётся и не копируется).
  * Дальний ярус-силуэт: редкие крупные кустики до 150 м. Именно они
    убирают «лысину» на холмах вдали. В бюджет отрисовки (70 000) они не
    входят, поэтому кадры не проседают.
  * На земле появился лёгкий оттенок цветов — тёплые и белые пятнышки
    на уровне 7-14 %. Издалека луг читается как цветущий, а не как
    ровный зелёный ковёр.

  Проверка: Tools -> ВЭУ -> «4г. Проверить цвет земли и травы», там же
  «4в. Включить ретро-фильтр (проверка)» — печатает настройки в Console.
"""


def _readme_name() -> bytes:
    # в Windows имя файла в zip должно быть в UTF-8 с флагом 0x800,
    # иначе кириллица превращается в кракозябры в проводнике
    return README.encode("utf-8")


def sync_resources():
    """Копия tuft_*.png в Resources/Grass: трава подхватывает их сама."""
    src = os.path.join(SRC, "Textures")
    dst = os.path.join(SRC, "Resources", "Grass")
    if not os.path.isdir(src):
        return 0
    os.makedirs(dst, exist_ok=True)
    n = 0
    for f in sorted(os.listdir(src)):
        if f.startswith("tuft_") and f.endswith(".png"):
            with open(os.path.join(src, f), "rb") as a, \
                 open(os.path.join(dst, f), "wb") as b:
                b.write(a.read())
            n += 1
    return n


def main():
    # .meta НЕ кладём: Unity создаёт их сама при первом импорте, и чужие
    # GUID от другой копии проекта только мешают
    print(f"  текстур травы в Resources: {sync_resources()}")
    n = 0
    total = 0
    with zipfile.ZipFile(OUT, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as z:
        info = zipfile.ZipInfo("КАК-УСТАНОВИТЬ.txt")
        info.compress_type = zipfile.ZIP_DEFLATED
        z.writestr(info, _readme_name())
        for root, dirs, files in os.walk(SRC):
            dirs[:] = [d for d in dirs if d not in SKIP_DIRS]
            for f in sorted(files):
                if os.path.splitext(f)[1].lower() in SKIP_EXT:
                    continue
                path = os.path.join(root, f)
                rel = os.path.relpath(path, SRC)
                # ВАЖНО: префикс Assets/ — тогда архив распаковывается
                # в корень проекта, а Unity видит Assets/WindTurbinePark
                z.write(path, "Assets/WindTurbinePark/" + rel.replace(os.sep, "/"))
                n += 1
                total += os.path.getsize(path)
    print(f"  файлов: {n}, распакованный объём: {total / 1e6:.1f} МБ")
    print(f"  архив: {OUT} ({os.path.getsize(OUT) / 1e6:.1f} МБ)")
    return OUT


if __name__ == "__main__":
    main()
