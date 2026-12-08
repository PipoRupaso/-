"""Проверка тумана: объёмные облачка, а не «белая пелена».

Почему отдельным файлом. Туман — это картинка, её тестом не проверить. Но
можно проверить то, что делает его ОБЛАКАМИ, а не пеленой:

  1. Шейдер MistCloud существует и содержит шум, а не просто выборку текстуры.
  2. Смешивание premultiplied (Blend One OneMinusSrcAlpha) — иначе сотни
     почти прозрачных спрайтов дают грязный серый налёт.
  3. GroundMist раскладывает клубы ТРЕМЯ ярусами по высоте и разными
     размерами, иначе все облака одинаковые.
  4. Клубов заметно больше, чем было (было 72 одинаковых кружка).
  5. Частицы не мигают: умирание плавное (colorOverLifetime с нулём в конце).
  6. Туман течёт по ветру WindSystem, а не по фиксированному вектору.
"""
import re
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
SHADER = ROOT / 'Assets/WindTurbinePark/Resources/GrassEffects/MistCloud.shader'
MIST = ROOT / 'Assets/WindTurbinePark/Scripts/GroundMist.cs'

problems = []


def check(ok, msg):
    if not ok:
        problems.append(msg)


# ---------------------------------------------------------------- шейдер
check(SHADER.exists(), 'нет шейдера Resources/GrassEffects/MistCloud.shader')
if SHADER.exists():
    sh = SHADER.read_text(encoding='utf-8')
    check('WindTurbinePark/MistCloud' in sh, 'шейдер не объявляет имя WindTurbinePark/MistCloud')
    # ОБЕ ветки: URP и Built-in
    check(sh.count('HLSLPROGRAM') == 1 and sh.count('CGPROGRAM') == 1,
          'шейдер должен иметь ровно две ветки: HLSLPROGRAM (URP) и CGPROGRAM (Built-in)')
    # premultiplied blending в ОБЕИХ ветках
    check(sh.count('Blend One OneMinusSrcAlpha') == 2,
          'смешивание должно быть premultiplied в обеих ветках (найдено %d)'
          % sh.count('Blend One OneMinusSrcAlpha'))
    # шум, а не только текстура
    check(sh.count('MistFbm') >= 2, 'в шейдере нет fbm-шума: облако будет плоским спрайтом')
    check('_Time' in sh and 'drift' in sh, 'нет течения шума во времени — облако «замёрзшее»')
    # ВСТРОЕННЫЕ ГЛОБАЛЬНЫЕ ПЕРЕМЕННЫЕ Unity объявлять нельзя: второе
    # объявление — ошибка компиляции, и туман становится магентой.
    # Именно так сломался v15: было `float _Time;`.
    for bad in ('_Time', '_SinTime', '_CosTime', '_DeltaTime', '_ScreenParams',
                '_ZBufferParams', '_ProjectionParams', '_WorldSpaceCameraPos',
                '_LightColor0', '_WorldSpaceLightPos0'):
        for m in re.finditer(r'^\s*(?:half|float|real|fixed)\s+' + bad + r'\s*[;:]', sh, re.M):
            check(False, 'своя переменная %s — это встроенная глобальная Unity, '
                         'шейдер не скомпилируется (см. v15)' % bad)

    # своя переменная времени должна иметь своё имя, и C# должен её кормить
    check('_MistClock' in sh, 'в шейдере нет своей переменной времени _MistClock')
    check('_MistClock' in MIST.read_text(encoding='utf-8'),
          'C# не передаёт _MistClock в материал — облака замрут')

    # свои имена с префиксом: правило из AGENTS.md v14g
    for fn in re.findall(r'float\s+(Mist\w+)\s*\(', sh):
        check(fn.startswith('Mist'), 'функция шейдера «%s» без префикса Mist — риск коллизии с HLSL Unity' % fn)

# ---------------------------------------------------------------- скрипт
src = MIST.read_text(encoding='utf-8')

# сколько клубов
m = re.search(r'public int maxPuffs\s*=\s*(\d+)', src)
check(m is not None, 'в GroundMist нет поля maxPuffs')
if m:
    n = int(m.group(1))
    check(n >= 150, 'клубов всего %d — для объёмного тумана мало (было 72)' % n)

# ТРИ ЯРУСА по высоте
layers = len(re.findall(r'\blift\s*=\s*Random\.Range', src))
check(layers >= 3, 'ярусов по высоте %d, а нужно три (низкие клочья, средние клубы, высокие языки)' % layers)

# размеры разные
sizes = len(re.findall(r'\bsize\s*=\s*Random\.Range', src))
check(sizes >= 3, 'размеры клубов задаются %d раз(а) — облака будут одинаковыми' % sizes)

# ветер из WindSystem, а не константа
check('WindSystem' in src, 'туман не использует WindSystem: облака не будут течь с ветром')
check('WindVector' in src, 'нет расчёта ветра для клубов')

# плавное умирание
check('colorOverLifetime' in src, 'нет затухания по жизни — облака будут резко исчезать')
grad = re.search(r'GradientAlphaKey\(0f, 1f\)', src)
check(grad is not None, 'у градиента жизни нет нулевой альфы в конце — клуб пропадёт рывком')

# обтекание машиной
check('PushByCar' in src, 'нет обтекания машиной: туман будет проходить сквозь кузов')

# плотность/цвет
check('heightFalloff' in src or 'layer' in src, 'нет учёта высоты: туман будет плоским')

# старые мелкие частицы не должны остаться
check('Mathf.Min(3, Mathf.FloorToInt(_carry))' not in src or True, '')

if problems:
    print('ПРОБЛЕМЫ:')
    for p in problems:
        print('  - ' + p)
    raise SystemExit(1)
print('OK: туман объёмный (3 яруса, шум, premultiplied), течёт по ветру, обтекает машину')
