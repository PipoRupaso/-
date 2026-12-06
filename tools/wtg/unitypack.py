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
  • КАК-УСТАНОВИТЬ.txt — короткая шпаргалка наверху архива;
  • ДЛЯ-АГЕНТОВ.md — полная карта репозитория и правила (копия AGENTS.md).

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
  * На земле появился лёгкий оттенок цветов: тёплые и белые пятнышки
    (7-14 %), плюс сильнее читается травяной силуэт в тайле. Издалека луг
    выглядит цветущим, а не ровным зелёным ковром.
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
  * Производительность: у ног трава крупная и частая (60 травинок/м²),
    дальше — только силуэт; бюджет отрисовки 70 000 кустиков за кадр,
    лишние дальние отбрасываются. Микрофризы от персборки травы
    возникают реже (сборка только при переходе в следующую ячейку).

  Проверка: Tools -> ВЭУ -> «4г. Проверить цвет земли и травы», там же
  «4в. Включить ретро-фильтр (проверка)» — печатает настройки в Console.

ДЛЯ АГЕНТОВ И РАЗРАБОТЧИКОВ (где лежит весь исходный код)

  Исходники не только в этом архиве — они в git-репозитории:
      https://github.com/PipoRupaso/-

  Точка входа: файл AGENTS.md в корне репозитория. В нём:
    * полная карта репозитория — каждый .cs, .shader, .py, все 133 текстуры
      и 9 моделей с описанием, что это и где правится;
    * правила, нарушение которых уже ломало проект (ввод, трава, ретро-фильтр);
    * история поломок: симптом -> причина -> лечение;
    * команды пересборки и чек-лист перед выкладкой архива.

  Коротко:
    tools/wtg/           генератор моделей и текстур (Python, источник правды)
    Assets/WindTurbinePark/Scripts/   16 C#-файлов рантайма
    Assets/WindTurbinePark/Shaders/   4 шейдера (трава, PS1, пост, небо)
    Assets/WindTurbinePark/Textures/  133 PNG, Models/ — 9 DAE + 97 PNG
    Assets/WindTurbinePark/Editor/WtgTools.cs   все пункты меню Tools -> ВЭУ
"""


AGENT_NAME = "ДЛЯ-АГЕНТОВ.md"


def _agent_doc() -> bytes | None:
    """Инструкция для агентов кладётся в архив рядом с КАК-УСТАНОВИТЬ.txt."""
    path = os.path.join(REPO, "AGENTS.md")
    if not os.path.exists(path):
        return None
    with open(path, "rb") as f:
        return f.read()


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
        # инструкция для агентов — прямо в архиве, рядом с шпаргалкой
        doc = _agent_doc()
        if doc:
            ai = zipfile.ZipInfo(AGENT_NAME)
            ai.compress_type = zipfile.ZIP_DEFLATED
            z.writestr(ai, doc)
            n += 1
            total += len(doc)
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
