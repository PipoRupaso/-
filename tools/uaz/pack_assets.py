#!/usr/bin/env python3
"""
pack_assets.py — архив «WindTurbinePark» для распаковки в папку Assets проекта Unity.

Чем отличается от tools/wtg/unitypack.py
  • unitypack.py кладёт файлы под Assets/WindTurbinePark/… и два файла в корень архива (КАК-УСТАНОВИТЬ.txt,
    ДЛЯ-АГЕНТОВ.md); его распаковывают в КОРЕНЬ проекта, иначе Unity папку не увидит;
  • этот архив имеет единственный корень WindTurbinePark/…, его распаковывают в Assets/ (или перетаскивают
    в Assets): в самой папке Assets не появится ничего, кроме WindTurbinePark.
  Оба архива собираются обходом одной и той же папки Assets/WindTurbinePark, так что буханка (Vehicles/,
  Scripts/Vehicles/, Editor/UazBuilder.cs) попадает в оба; отличается только корень и служебные файлы.

Что внутри
  • весь Assets/WindTurbinePark: ВЭУ, текстуры, шейдер, скрипты, Editor, а также Vehicles/UAZ_Bukhanka
    (модель, текстуры, manifest.json), Scripts/Vehicles (14 файлов) и Editor/UazBuilder.cs, а с v6 ещё и
    Scripts/GrassCells.cs (кэш травы) и Shaders/RetroGlass.shader (стёкла);
  • WindTurbinePark/README-UAZ.txt — короткая памятка (установка и управление).
  • БЕЗ .meta: их Unity создаёт сама при первом импорте. Если положить чужие .meta поверх проекта, у скриптов и
    материалов поменяются GUID, и сцена потеряет ссылки.
  • БЕЗ префаба машины: Resources/Vehicles/UAZ_Bukhanka.prefab собирает сам редактор после импорта модели
    (Editor/UazBuilder.cs) — меню Tools → ВЭУ → 8 делает то же вручную.

Запуск:  python3 tools/uaz/pack_assets.py [--out путь.zip] [--check]
  --check — ничего не писать, только проверить, что содержимое уже существующего архива совпадает с исходниками.
Результат: docs/WindTurbinePark-Assets.zip. Архив детерминирован: две сборки подряд дают одинаковые байты.
"""
from __future__ import annotations

import argparse
import hashlib
import os
import sys
import zipfile

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.abspath(os.path.join(HERE, "..", ".."))
SRC = os.path.join(REPO, "Assets", "WindTurbinePark")
OUT = os.path.join(REPO, "docs", "WindTurbinePark-Assets.zip")
ROOT = "WindTurbinePark"

SKIP_DIRS = {"__pycache__", ".git", "Library", "Temp", "obj", ".vs", ".idea"}
SKIP_EXT = {".pyc", ".meta"}
SKIP_NAMES = {".DS_Store", "Thumbs.db", "desktop.ini"}
FIXED_TIME = (1980, 1, 1, 0, 0, 0)

README_NAME = "README-UAZ.txt"
README = """\ufeffБуханка (УАЗ-452) для парка ВЭУ: физика, подвеска, салон, посадка по F, езда на WASD
=======================================================================================

УСТАНОВКА (2 минуты)

 1. Распакуйте архив в папку Assets вашего проекта Unity, чтобы получилось
    Assets/WindTurbinePark/...   (или перетащите папку WindTurbinePark в окно Project, в Assets).
    Папка уже есть? Согласитесь на замену файлов. Файлов .meta в архиве нет нарочно:
    Unity создаст их сама, ваши сцены и ссылки не пострадают.
 2. Вернитесь в Unity и дождитесь импорта и компиляции (до пары минут).
    В Console появится «[Буханка] префаб собран» - это редактор сам собрал машину.
 3. Нажмите Play. Машина появится рядом с игроком, водительской дверью к нему.
    Подойдите ближе 3 м и нажмите F.

 Машины нет или в Console пишут «префаба нет в Resources»:
    меню Tools -> ВЭУ -> 8. Буханка: собрать и поставить в сцену (потом Play).
 Сцены парка ещё нет: Tools -> ВЭУ -> 6 (собрать всё), потом Play. Пункт 6 теперь ставит и машину.

ЧТО НОВОГО (v14)

 * Тело техника УБРАНО полностью: вид строго от первого лица, никаких рук, ног и комбинезона в кадре.
   Скрипт FirstPersonBody удалён; FirstPersonRig сам снимает остатки старого тела со сцены.
 * Пикселизация стала НАСТОЯЩЕЙ и гораздо сильнее:
     - кадр рисуется в половинном разрешении (Render Scale 0.5) и растягивается целыми квадратами
       с точечной фильтрацией — квадрат ≈10 экранных пикселей;
     - цвет квантуется до 20 уровней на канал с дизерингом Байера (как на PS1);
     - красный и синий каналы сдвигаются на целые пиксели — цветная кайма у предметов;
     - размытие по краям и зерно считаются тоже в пикселях кадра, а не экрана.
     - причина прошлой «невидимой» пикселизации: в URP кадр показывается через DrawTexture, и
       _MainTex_TexelSize там не выставляется — шейдер считал сетку равной одному пикселю.
   Настройка: выделите камеру игрока -> RetroPost (Pixel Size, Render Scale, Color Steps, Pixel Chroma)
   или компонент RetroPixelBoost рядом с ним. Меню 4в пересобирает эти значения принудительно.

 В Unity v14 не проверялась: нужны проверка шейдера, вида пикселей, FPS и того, что тело не появилось.

ЧТО НОВОГО (v13)

 * Исправлена ошибка привязки материалов номера внутри DAE: имена символов и целей теперь совпадают для всех 9 ВЭУ.
   После импорта необходимы меню 1 и 2 и замена старых экземпляров новыми префабами (сначала копия сцены).
 * На лестнице мышь меняет только вертикальный взгляд; перестали пересоздавать CharacterController каждый кадр.
 * Туман: линейная дымка плюс ограниченные облачка частиц, которые ветер перемещает и автомобиль расталкивает.
   5 включает/выключает тестовый туман. Это приближённый эффект, а не физическая объёмная симуляция.

ЧТО НОВОГО (v12)

 * Пересобраны ВЭУ: отверстия под лестницу во внутренних кольцах площадок; внешний проход расширен
   за габарит гондолы. Исправлена длина наклонной лестницы и изменена нижняя дверь.
   Назначение материалов номера дополнительно учитывает префикс M_. Визуальная проверка в Unity нужна.
 * При взгляде вниз — простое низкополигональное тело техника в сером комбинезоне (без головы).
 * Ночь затемнена; на небе процедурные луна, звёзды и редкий метеор. У солнца — лучи.
 * Утренний туман; 5 принудительно включает/выключает его. Туман — обычный линейный, не объёмный.
 * Мелкая пикселизация, мягкое включение/выключение фар, солнечный блик металла слабее вдвое.
 * Трава больше не вырезается под ногами и кузовом, а прижимается; у ног возможны пересечения с телом.
 * Постэффект делает вдвое меньше выборок bloom; устранён лишний поиск лестниц. FPS не измерен.
 * Тени и свет фар зависят от URP Asset (дополнительные источники света Per Pixel и Shadow Distance).
   Проблема пропадающей тени и свет фар на башне не подтверждена исправленной в Unity.

 ВАЖНО: архив не проверен в Unity. Для обновления моделей в старой сцене сохраните резервную копию,
 запустите пункты меню 1 и 2, замените старые экземпляры новыми префабами. Пункты 3/6 создают новую сцену.

ЧТО НОВОГО (v11)

 * Небольшое зерно, мягкое размытие при движении и повороте камеры; блики фар приближены к линзам.
 * Трава: одинаковые кустики не меняют положение и размеры между LOD, убраны резкие отсечки ярусов,
   добавлен плавный переход плотности. Есть лимиты генерации и дальности — полностью исключить проявление
   травы при быстрой езде или телепорте без теста в Unity нельзя.
 * Модели девяти ВЭУ пересобраны: разные номера, ориентированная дверь, верхняя площадка;
   лестница следует за положением и поворотом ВЭУ, E — взяться, W/S — лезть.
 * Чтобы обновить ВЭУ в существующем проекте: сделайте резервную копию сцены, дождитесь импорта,
   выберите Tools -> ВЭУ -> 1, затем 2. Уже стоящие несвязанные со своим префабом экземпляры сами
   не заменятся. Меню 3 и 6 создают НОВУЮ сцену и не сохраняют индивидуальную расстановку старой.
   Визуальные эффекты, коллайдеры и работа лестницы в реальном Unity требуют проверки.

ЧТО НОВОГО (v10)

 * Свечение фар и bloom нейтрально белые, цветная засветка от травы убрана; цвета текстур сохранены.
 * Мягкое небольшое размытие всего кадра, едва заметное зерно; полосы и сдвиг цветовых каналов выключены.
 * Дрожание вершин RetroPS1 по умолчанию отключено. Старые стандартные настройки фильтра обновляются автоматически;
   индивидуально изменённые настройки сохраняются. Визуальный результат требует проверки в Unity.

ЧТО НОВОГО (v9)

 * 1 — утро, 2 — день, 3 — вечер, 4 — ночь. Выбранное время остаётся фиксированным.
 * Более длинные лучи фар; металлические поверхности дают яркие солнечные блики под bloom ретро-фильтра.
 * Вдали на рельефе плавно появляется мягкий рисунок травы и цветочных полян без новых кустиков и чанков.
 * Шейдеры, вид и производительность требуют проверки в Unity.

ЧТО НОВОГО (v8)

 * При взгляде на включённые фары видно мягкий ореол и расходящиеся лучи; яркость headlightGlare в UazVehicleVisuals.
   Края светового конуса стали мягче; динамические тени двух фар по умолчанию выключены ради производительности.
 * Трава: первичная сборка ограничена бюджетом, при переходе границы массивы выделяются постепенно;
   дорожные сегменты отбираются по пространственному индексу, маски ячеек сохраняются при смене плотности.
   Тесты симулятора не измеряют FPS и не заменяют проверку в Unity.

ЧТО НОВОГО (v7)

 * Цветы: четыре вида, по четыре варианта, плотность меняется плавными полянами.
 * Колёса приминают траву, следы выпрямляются за 25 секунд. Карта следов ограничена окном вокруг машины.
 * При юзе задних колёс на траве или грунте вылетает грязь; на траве также летят травинки и цветы.
 * Белые фары освещают RetroPS1-поверхности в URP (Additional Lights Per Pixel) и траву отдельным конусом.
   Тени на траве приближённые: она подсвечивается без теней. Эффекты в Unity не проверены.

ЧТО НОВОГО (v6)

 * Салон прорисован внутри: обшивка, сиденья, торпедо со щитком приборов, руль, педали, рычаг ручника, плафон.
   Он виден через стёкла, в открытую дверь и из кабины.
 * Руль крутится вслед за колёсами (полный ход 1,5 оборота), педали газа, тормоза и сцепления нажимаются, стрелка
   спидометра показывает скорость (0-120 км/ч), рычаг ручника поднимается. Это скрипт UazVehicleCockpit.
 * Когда садишься в машину, всегда включается вид из кабины (мышь захватывается). Мышь поворачивает голову: вбок до
   150 градусов, вниз 65, вверх 70. В движении взгляд сам возвращается вперёд, если мышь не трогали 2,4 с; на стоянке
   остаётся где оставили.
 * C - вид снаружи: камера крутится вокруг ЦЕНТРА машины без ограничений по горизонтали (по вертикали от «снизу» до
   «строго сверху»), колесо мыши - расстояние. Снаружи камера сама назад не возвращается.
 * Фары разнесены на 14 см. Стёкла сделаны проёмами в кузове (а не накладками поверх него) и рисуются своим шейдером
   RetroGlass без дрожания вершин - это должно убрать рябь при вращении камеры (причину мы только предполагаем).
 * Трава больше не пересоздаётся при пересечении границы ячейки: у каждой ячейки свой готовый набор кустиков, новые
   досчитываются понемногу каждый кадр. Вид травы не изменился. Под машиной трава не растёт.
 * Префаб машины обновится сам (в Console: «[Буханка] префаб собран»), но отдельно стоящая старая машина в сцене
   не всегда обновляется. В таком случае удалите старый экземпляр из сцены и нажмите Play; меню 8 его не заменяет.

УПРАВЛЕНИЕ

 F ............ сесть (подойдите к кузову ближе 3 м) / выйти (на скорости ниже 3,5 м/с, это около 12 км/ч)
 W / S ........ газ / тормоз; S с места - задний ход; катясь вперёд, S тормозит
 A / D ........ руль (стрелки тоже работают)
 Пробел ....... ручной тормоз (занос)
 L ............ фары          H (держать) ... сигнал
 X ............ понижающая передача 4L / прямая 4H (понижающую включают медленнее 7 м/с, около 25 км/ч)
 C ............ вид: из кабины / снаружи (после посадки всегда из кабины)
 Мышь ......... в кабине - осмотреться головой; снаружи - облёт вокруг машины       колесо мыши ... расстояние (снаружи)
 R (держать) .. поставить машину на колёса, если перевернулись
 Tab (держать)  памятка на экране;  ЛКМ / Esc - захватить / отпустить курсор

 Все клавиши читаются через ParkInput: работают и со старым Input Manager, и с новым Input System.

ЧТО ВНУТРИ

 Scripts/Vehicles/   14 скриптов: UazVehicle (подвеска, шины, тормоза, Rigidbody), UazDrivetrain (двигатель,
                     автомат, раздатка), UazWheel, UazSurfaces (трава / колея / бетон), UazVehicleEntry (F),
                     UazVehicleCamera (кабина / облёт), UazVehicleCockpit (руль, педали, стрелка, ручник),
                     UazVehicleHud, UazVehicleVisuals (колёса, фары, следы юза, трава под машиной),
                     UazVehicleDebris (частицы при пробуксовке), UazVehicleAudio (звук синтезируется на лету), UazVehicleSpawner,
                     UazSpawnOnce, UazTuning (ВСЕ числа).
 Vehicles/UAZ_Bukhanka/  модель .dae (с салоном), 29 текстур в PS1-стиле и manifest.json (размеры, колёса).
 Editor/UazBuilder.cs    сборка префаба, материалов и меню 8. Шейдер RetroPS1, как у ВЭУ; у стёкол - RetroGlass.
 Scripts/GrassCells.cs   кэш травы по ячейкам (вместе с GrassInstancer.cs и ParkGround.cs - трава без пересоздания).

НАСТРОЙКА

 Выделите машину в Hierarchy -> компонент UazVehicle -> поле Tuning: масса, ход и жёсткость подвески,
 сцепление шин, мощность двигателя, передаточные числа, тормоза, руль. Правка в Play действует сразу
 (кроме радиуса колеса: он читается при запуске). Смысл каждого числа - в подсказке (наведите курсор на поле).

ОГРАНИЧЕНИЯ

 * Фары: белые Spot-светильники и HDR-свечение линз; RetroPS1 поддерживает дополнительные пиксельные источники в URP.
   Нужны Additional Lights Per Pixel в настройках URP; трава освещается отдельным приближённым конусом без теней.
   В Built-in поверхности RetroPS1 не получают свет фар; новые эффекты в Unity не проверены.
 * Салон, руль, педали и камера проверены только компилятором и своим симулятором, в самом Unity v6 не запускалась.
   Если руль, педали или стрелка двигаются не в ту сторону - пришлите, что именно, и скриншот.
 * Дорожное полотно «Roads» не имело коллайдера: он добавляется машине в рантайме, сцена на диске не меняется.
"""


def collect(src: str) -> list[tuple[str, str]]:
    """(путь в архиве, путь на диске) в стабильном порядке."""
    out: list[tuple[str, str]] = []
    for dirpath, dirnames, filenames in os.walk(src):
        dirnames[:] = sorted(d for d in dirnames if d not in SKIP_DIRS)
        for fn in sorted(filenames):
            if fn in SKIP_NAMES or os.path.splitext(fn)[1].lower() in SKIP_EXT:
                continue
            full = os.path.join(dirpath, fn)
            rel = os.path.relpath(full, src).replace(os.sep, "/")
            out.append((ROOT + "/" + rel, full))
    out.sort(key=lambda t: t[0])
    return out


def must_have(names: set[str]) -> list[str]:
    """Что обязано быть в архиве, иначе меню 8 и посадка по F не заработают."""
    need = [
        ROOT + "/WindTurbinePark.asmdef",
        ROOT + "/Shaders/RetroPS1.shader",
        ROOT + "/Shaders/RetroGlass.shader",
        ROOT + "/Shaders/GrassTuft.shader",
        ROOT + "/Scripts/GrassCells.cs",
        ROOT + "/Scripts/GrassInstancer.cs",
        ROOT + "/Scripts/ParkMaterialGuard.cs",
        ROOT + "/Scripts/ParkGround.cs",
        ROOT + "/Editor/UazBuilder.cs",
        ROOT + "/Editor/WtgTools.cs",
        ROOT + "/Scripts/ParkInput.cs",
        ROOT + "/Scripts/ParkFind.cs",
        ROOT + "/Scripts/PlayerClimber.cs",
        ROOT + "/Vehicles/UAZ_Bukhanka/Models/UAZ_Bukhanka.dae",
        ROOT + "/Vehicles/UAZ_Bukhanka/manifest.json",
        ROOT + "/Scripts/Vehicles/UazVehicleDebris.cs",
        ROOT + "/Resources/GrassEffects/GrassDebris.shader",
        ROOT + "/Resources/VehiclesFX/HeadlightGlare.shader",
        ROOT + "/Resources/VehiclesFX/SkidMark.shader",
        ROOT + "/Resources/GrassEffects/tuft_fx_dirt.png",
        ROOT + "/Resources/GrassEffects/tuft_fx_blade.png",
        ROOT + "/Resources/GrassEffects/tuft_fx_flower.png",
        ROOT + "/" + README_NAME,
    ]
    for cls in ("UazTuning", "UazSurfaces", "UazDrivetrain", "UazWheel", "UazVehicle", "UazVehicleEntry",
                "UazVehicleCamera", "UazVehicleCockpit", "UazVehicleHud", "UazVehicleVisuals", "UazVehicleAudio",
                "UazVehicleSpawner", "UazSpawnOnce"):
        need.append(ROOT + "/Scripts/Vehicles/" + cls + ".cs")
    missing = [n for n in need if n not in names]
    tex = [n for n in names if n.startswith(ROOT + "/Vehicles/UAZ_Bukhanka/Textures/") and n.endswith(".png")]
    if len(tex) < 29:
        missing.append("Vehicles/UAZ_Bukhanka/Textures/*.png: найдено %d, нужно 29" % len(tex))
    return missing


def build(out: str) -> list[tuple[str, str]]:
    entries = collect(SRC)
    os.makedirs(os.path.dirname(out), exist_ok=True)
    tmp = out + ".tmp"
    with zipfile.ZipFile(tmp, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as z:
        for arc, full in entries:
            zi = zipfile.ZipInfo(arc, FIXED_TIME)
            zi.compress_type = zipfile.ZIP_DEFLATED
            zi.create_system = 3
            zi.external_attr = 0o644 << 16
            with open(full, "rb") as fh:
                z.writestr(zi, fh.read(), zipfile.ZIP_DEFLATED, 9)
        zi = zipfile.ZipInfo(ROOT + "/" + README_NAME, FIXED_TIME)
        zi.compress_type = zipfile.ZIP_DEFLATED
        zi.create_system = 3
        zi.external_attr = 0o644 << 16
        z.writestr(zi, README.encode("utf-8"), zipfile.ZIP_DEFLATED, 9)
    os.replace(tmp, out)
    return entries


def verify(path: str, entries: list[tuple[str, str]]) -> list[str]:
    """Читает готовый архив обратно и сверяет с диском. Возвращает список проблем."""
    problems: list[str] = []
    with zipfile.ZipFile(path) as z:
        bad = z.testzip()
        if bad:
            problems.append("битый файл в архиве: " + bad)
        names = z.namelist()
        if len(names) != len(set(names)):
            problems.append("в архиве повторяются имена")
        for n in names:
            if not n.startswith(ROOT + "/"):
                problems.append("запись вне корня %s/: %s" % (ROOT, n))
            if n.startswith("Assets/") or "/Assets/" in n:
                problems.append("лишняя вложенность Assets: " + n)
            if n.endswith(".meta"):
                problems.append("в архиве .meta: " + n)
            if "\\" in n or n.startswith("/") or ".." in n.split("/"):
                problems.append("небезопасное имя: " + n)
            if "__pycache__" in n or n.endswith(".pyc"):
                problems.append("мусор: " + n)
        problems += ["нет в архиве: " + m for m in must_have(set(names))]
        for arc, full in entries:
            try:
                data = z.read(arc)
            except KeyError:
                problems.append("не попало в архив: " + arc)
                continue
            with open(full, "rb") as fh:
                if fh.read() != data:
                    problems.append("содержимое отличается от диска: " + arc)
        # README внутри архива должен совпадать с зашитым в скрипт
        rd = ROOT + "/" + README_NAME
        if rd in names and z.read(rd).decode("utf-8") != README:
            problems.append("README-UAZ.txt отличается от зашитого в pack_assets.py")
    return problems


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[1])
    ap.add_argument("--out", default=OUT)
    ap.add_argument("--check", action="store_true", help="только сверить существующий архив с исходниками")
    args = ap.parse_args()

    if not os.path.isdir(SRC):
        print("нет папки " + SRC)
        return 2
    entries = collect(SRC)
    if args.check:
        if not os.path.isfile(args.out):
            print("архива нет: " + args.out)
            return 1
        problems = verify(args.out, entries)
    else:
        entries = build(args.out)
        problems = verify(args.out, entries)

    size = os.path.getsize(args.out)
    sha = hashlib.sha256(open(args.out, "rb").read()).hexdigest()
    with zipfile.ZipFile(args.out) as z:
        names = z.namelist()
    cars = [n for n in names if "/Vehicles/" in n or "/Scripts/Vehicles/" in n or "UazBuilder" in n]
    print("архив: %s" % os.path.relpath(args.out, REPO))
    print("  файлов %d, размер %.1f МБ, sha256 %s…" % (len(names), size / 1e6, sha[:16]))
    print("  из них буханка: %d (скриптов %d, текстур %d)" % (
        len(cars),
        len([n for n in names if "/Scripts/Vehicles/" in n and n.endswith(".cs")]),
        len([n for n in names if "/Vehicles/UAZ_Bukhanka/Textures/" in n])))
    print("  корень: %s/ (распаковывать в Assets/), .meta нет" % ROOT)
    if problems:
        print("ПРОБЛЕМЫ:")
        for p in problems[:40]:
            print("  - " + p)
        return 1
    print("  сверка с диском: ок")
    return 0


if __name__ == "__main__":
    sys.exit(main())
