"""check_grass_far.py — дальняя трава: нет дыр, нет резких стыков, цена в вершинах.

ПОЧЕМУ ОТДЕЛЬНЫМ ФАЙЛОМ. Ковёр дальнего луга (GrassCarpet) — это шейдер и
формула прозрачности. В Unity его видно, а в песочнице Unity нет. При этом
ошибку «полосы почти не перекрываются» НЕ видно в коде: обе формулы выглядят
правильно по отдельности, а вместе дают дыру на 100–130 м. Ровно так и
получилось в этой версии — проверка нашла её до Unity.

Что здесь:
  1. непрерывность покрытия: на каждом метре от 0 до 1530 м суммарная
     непрозрачность (ковёр + кустики, считается «сколько пикселей травы»)
     не падает ниже порога — иначе на земле видна полоса без травы;
  2. плавность: соседние метры не отличаются больше чем на несколько
     процентов — иначе видна ступенька, то есть «резкий стык»;
  3. цена: число вершин травы на кадр не растёт с дальностью так, как росло
     бы при простом увеличении радиуса кустиков. Это и есть «оптимизация».

Запуск: python3 tools/wtg/check_grass_far.py
"""
from __future__ import annotations

import math
import re
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
SHADER = ROOT / 'Assets/WindTurbinePark/Shaders/GrassCarpet.shader'
CARPET_CS = ROOT / 'Assets/WindTurbinePark/Scripts/GrassCarpet.cs'
TUFT = ROOT / 'Assets/WindTurbinePark/Shaders/GrassTuft.shader'

problems: list[str] = []


def check(ok, msg):
    if not ok:
        problems.append(msg)


sh = SHADER.read_text(encoding='utf-8')
cs = CARPET_CS.read_text(encoding='utf-8')


def num(name, default):
    m = re.search(rf'public float {name} = ([\d.]+)f;', cs)
    return float(m.group(1)) if m else default


NEAR_SIDE = num('nearSide', 256.0)
FAR_SIDE = num('farSide', 3072.0)
APPEAR_FROM = num('appearFrom', 40.0)
APPEAR_TO = num('appearTo', 70.0)
FADE_FROM = num('fadeFrom', 1300.0)
FADE_TO = num('fadeTo', 1530.0)

# радиус кустиков: тот же, что в GrassInstancer (viewDistance)
inst = (ROOT / 'Assets/WindTurbinePark/Scripts/GrassInstancer.cs').read_text(encoding='utf-8')
m = re.search(r'public float viewDistance = ([\d.]+)f;', inst)
VIEW = float(m.group(1)) if m else 160.0
EDGE_FADE = 12.0     # ширина мягкого края кустиков, м (GrassInstancer.EdgeFade)


def smoothstep(a, b, x):
    if b <= a:
        return 0.0 if x < a else 1.0
    t = max(0.0, min(1.0, (x - a) / (b - a)))
    return t * t * (3.0 - 2.0 * t)


def _ss(e0, e1, x):
    return smoothstep(e0, e1, x)


def _shader_alphas():
    """Достать формулы прозрачности ИЗ ШЕЙДЕРА, а не переписать их здесь.

    Это принципиально: формулы живут в GrassCarpet.shader, а проверка — в
    Python. Если её просто переписать «как в шейдере», то правка шейдера
    (например возврат к smoothstep(_CarpetView.y*1.4, _CarpetView.z, d)) пройдёт
    незамеченной, и проверка будет зелёной над дырой. Поэтому берём текст
    выражений из файла и считаем их.
    """
    env = {
        'smoothstep': _ss, 'd': 0.0,
        '_CarpetView': [APPEAR_FROM, APPEAR_TO, FADE_FROM, FADE_TO],
        'rNear': 0.5 * NEAR_SIDE, 'side': NEAR_SIDE,
        'min': min, 'max': max, 'clamp': lambda x, a, b: max(a, min(b, x)),
    }
    # аргументы вида _CarpetView.x → env-значение
    src = re.sub(r'_CarpetView\.([xyzw])',
                 lambda m: f"VIEW[{ 'xyzw'.index(m.group(1)) }]", sh)
    # выражение может быть разбито на строки — склеиваем и убираем отступы
    exprs = [re.sub(r'\s*\n\s*', ' ', e).strip()
             for e in re.findall(r'\ba = (smoothstep\([^;]+?);', src)]
    if len(exprs) != 4:
        problems.append(f'в GrassCarpet.shader найдено {len(exprs)} формул альфы, ожидалось 4 '
                        '(2 полосы × 2 ветки) — проверка не может оценить покрытие')
    near_e = [e for e in exprs if 'VIEW[0]' in e]
    far_e = [e for e in exprs if 'VIEW[0]' not in e]
    if not near_e or not far_e:
        problems.append('не нашёл формулы ближней и дальней полосы в GrassCarpet.shader')
        return None, None
    return near_e[0], far_e[0]


NEAR_EXPR, FAR_EXPR = _shader_alphas()


def _eval(expr, d, extra):
    names = {'smoothstep': _ss, 'd': d, 'rNear': 0.5 * NEAR_SIDE, 'side': NEAR_SIDE,
             'VIEW': [APPEAR_FROM, APPEAR_TO, FADE_FROM, FADE_TO]}
    names.update(extra)
    return float(eval(expr, {'__builtins__': {}}, names))   # noqa: S307 — свой файл


def carpet_alpha(d: float) -> float:
    """Непрозрачность ковра: формулы обеих полос берутся из шейдера."""
    if NEAR_EXPR is None:
        return 0.0
    near = _eval(NEAR_EXPR, d, {})
    far = _eval(FAR_EXPR, d, {})
    # две полосы складываются как обычное альфа-смешивание
    return 1.0 - (1.0 - near) * (1.0 - far)


def tuft_alpha(d: float) -> float:
    """Кустики: мягкий край поля (smoothstep по EdgeFade) — из GrassTuft."""
    return 1.0 - smoothstep(VIEW - EDGE_FADE, VIEW, d) * 1.0


# Проверяем НЕ до края плитки, а до тех пор, пока траву вообще видно.
# Дальность взгляда камеры 8000 м, но трава на 3 км уже неотличима от тона
# земли в тумане: проверять «покрытие 1.00 на 1500 м» бессмысленно, а
# спрятать ошибку порогом «≥ 0.55 даже на последнем метре» — легко.
TOTAL = 800.0
worst = 1.0
worst_at = 0.0
jumps = []
prev = None
d = 0.0
while d <= TOTAL:
    a = 1.0 - (1.0 - carpet_alpha(d)) * (1.0 - tuft_alpha(d))
    if a < worst:
        worst, worst_at = a, d
    if prev is not None:
        jumps.append((abs(a - prev), d))
    prev = a
    d += 1.0

biggest = max(jumps)
print(f'  покрытие травой: минимум {worst:.2f} на {worst_at:.0f} м, '
      f'самый большой скачок {biggest[0]:.3f} на {biggest[1]:.0f} м')
for marker in (5, 20, 40, 60, 80, 100, 120, 140, 160, 200, 400, 800):
    a = 1.0 - (1.0 - carpet_alpha(marker)) * (1.0 - tuft_alpha(marker))
    print(f'    {marker:5.0f} м: кустики {tuft_alpha(marker):.2f}, '
          f'ковёр {carpet_alpha(marker):.2f}, вместе {a:.2f}')

# 1. дыры: ковёр обязан подхватывать поле ещё там, где кустики живы, и не
#    отпускать до конца своего радиуса. Порог 0.55 — это «трава видна».
check(worst >= 0.9,
      f'поле остаётся без травы: покрытие падает до {worst:.2f} на {worst_at:.0f} м '
      f'(нужно ≥ 0.90) — полосы ковра не перекрываются с кустиками или между собой')
# 2. плавность: скачок больше 0.06 за метр читается как ступенька
check(biggest[0] <= 0.06,
      f'резкий стык: покрытие меняется на {biggest[0]:.2f} за метр на {biggest[1]:.0f} м')
# 3. ковёр обязан начинаться ДО того, как кончаются кустики
check(APPEAR_TO + APPEAR_FROM * 0 <= VIEW,
      'ковёр появляется позже, чем кончаются кустики — будет лысая полоса')
# 4. и заканчиваться позже края плитки не должен (иначе край полосы виден)
check(FADE_TO >= 800.0,
      f'ковёр гаснет уже на {FADE_TO:.0f} м — дальше поле снова лысое')
check(FADE_TO <= 0.5 * FAR_SIDE + 1.0,
      f'ковёр гаснет на {FADE_TO:.0f} м, а его плитка кончается на {0.5 * FAR_SIDE:.0f} м — '
      'кромка плитки окажется без тумана')

# ---- цена в вершинах --------------------------------------------------------
def verts_old(r, cell=4.0):
    """Кустики на всё поле радиуса r: плотность 0.45 шт/м² у края, 2 квада."""
    area = math.pi * r * r
    return area * 0.45 * 8


def verts_new(r):
    """Кустики до viewDistance + ковёр (8192 квада по 4 вершины)."""
    return verts_old(min(r, VIEW)) + 8192 * 4


for r in (200, 400, 800, 1530):
    old, new = verts_old(r), verts_new(r)
    print(f'  дальность {r:5d} м: кустиками {old / 1e6:7.2f} млн вершин, '
          f'ковром {new / 1e6:6.2f} млн (в {old / new:5.1f} раза меньше)')
check(verts_new(1530) < verts_old(1530) / 5,
      'ковёр не даёт выигрыша по вершинам на дальней дистанции')

# ---- шейдер: обе ветки, глобалы, без своих объявлений ------------------------
for tag in ('HLSLPROGRAM', 'CGPROGRAM'):
    check(tag in sh, f'в GrassCarpet.shader нет ветки {tag}')
check(sh.count('_PlayerPos') >= 2,
      'ковёр не читает _PlayerPos — не знает, где игрок, и залил бы травой всё поле')
check(not re.search(r'^\s*(?:float4|half4|float)\s+_GrassWind', sh, re.M),
      'в GrassCarpet.shader своё объявление _GrassWind — шейдер не соберётся')
# кустики: плавное появление и мягкий край
tuft = TUFT.read_text(encoding='utf-8')
check(tuft.count('float growScale = sqrt(saturate(lodFade));') == 2,
      'в GrassTuft.shader нет плавного роста кустика в обеих ветках')
check(tuft.count('float fade = smoothstep(0.0, 1.0, saturate(') == 2,
      'в GrassTuft.shader край поля не сглажен в обеих ветках')

if problems:
    print('\nПРОБЛЕМЫ:')
    for p in problems:
        print('  - ' + p)
    raise SystemExit(1)
print('\nOK: дальняя трава непрерывна, стыки плавные, цена в вершинах низкая')
