"""Проверка LOD травы: даль обязана быть заполнена, а кустики не утоплены в землю.

Почему отдельным файлом. В v14h переписаны ступени плотности, и заодно
пропал блок отправки данных в GPU (_instanceBuffer.SetData и _argsBuffer.SetData)
- трава перестала бы рисоваться ВООБЩЕ. Прежние тесты этого не замечают:
они проверяют слой данных (GrassCells), а до кода, отдающего данные
видеокарте, не доходят.

Вторая поломка тише: в шейдере стояло
    sink = (1.0 - fade * lodFade) * height * 1.05
то есть кустик топился в землю ещё и "за невидимость" по прореживанию.
При малой плотности дальней ступени (0.1 шт/м2) ранг кустика почти всегда
больше плотности, lodFade ~ 0, sink ~ 1.05 высоты - трава уходила под землю
примерно с 100 м, хотя формально "рисовалась".
"""
import math
import re
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
INSTANCER = ROOT / 'Assets/WindTurbinePark/Scripts/GrassInstancer.cs'
SHADER = ROOT / 'Assets/WindTurbinePark/Shaders/GrassTuft.shader'

problems = []


def check(ok, msg):
    if not ok:
        problems.append(msg)


# ---------------------------------------------- 1. Upload отдаёт данные в GPU
src = INSTANCER.read_text(encoding='utf-8')
# ВАЖНО: границы тела Upload. UploadTracks объявлен РАНЬШЕ Upload, поэтому
# искать «конец» по нему нельзя — срез получится пустым и проверка соврёт.
start = src.index('void Upload(Vector3 focus)')
rest = src[start:]
end = rest.find('\n        void ', 10)          # следующий метод того же уровня
upload = rest[:end if end > 0 else len(rest)]
for need in ('_instanceBuffer.SetData', '_argsBuffer.SetData', '_lastVisible = n'):
    check(need in upload, 'Upload(): пропала отправка данных в GPU, нет ' + need)

check(upload.count('SetData') >= 2,
      'Upload(): SetData вызывается %d раз(а), нужно хотя бы 2' % upload.count('SetData'))

# ---------------------------------------------- 2. sink не зависит от lodFade
sh = SHADER.read_text(encoding='utf-8')
sinks = re.findall(r'float sink = ([^;]+);', sh)
check(len(sinks) == 2, 'формул sink найдено %d, ожидалось 2 (URP и Built-in)' % len(sinks))
for formula in sinks:
    check('lodFade' not in formula,
          'sink зависит от lodFade - дальняя трава уйдёт под землю: ' + formula.strip())

# ---------------------------------------------- 3. численная модель заполнения
CELL = 12.0
CLOSE, NEAR, MID, FAR, VIEW = 10.0, 30.0, 60.0, 100.0, 160.0
CONFIGURED = [60.0, 16.0, 5.0, 1.0, 0.45]
SHARE = [0.26, 0.30, 0.26, 0.12, 0.06]
FAR_RING_SCALE = 0.65   # дальние кольца берут вдвое меньше
MIN_DENSITY = [12.0, 4.0, 1.2, 0.25, 0.06]
EDGE_FADE = 12.0
RADII = [CLOSE, NEAR, MID, FAR, VIEW]


def smoothstep(a, b, x):
    if b == a:
        return 0.0 if x < a else 1.0
    t = max(0.0, min(1.0, (x - a) / (b - a)))
    return t * t * (3.0 - 2.0 * t)


def fit_densities(budget):
    """Копия GrassInstancer.FitDensities."""
    area, area_in = [], 0.0
    for r in RADII:
        out = math.pi * r * r
        area.append(max(1.0, out - area_in))
        area_in = out
    want = [max(0.0, c) * a for c, a in zip(CONFIGURED, area)]
    give = [min(w, budget * s) for w, s in zip(want, SHARE)]
    left = budget - sum(give)
    for i in range(len(give)):
        if left <= 1.0:
            break
        extra = min(left, want[i] - give[i])
        if extra <= 0:
            continue
        give[i] += extra
        left -= extra
    # 2а. Дальние кольца дотягиваем из излишка среднего: пустых колец быть не должно
    for i in range(len(give) - 1, 2, -1):
        need = min(want[i], budget * SHARE[i] * 1.6) - give[i]
        if need <= 1:
            continue
        for k in range(2, -1, -1):
            if need <= 1:
                break
            spare = give[k] - want[k] * 0.85
            if spare <= 1:
                continue
            move = min(spare, need)
            give[k] -= move
            give[i] += move
            need -= move
    dens = []
    for i in range(len(give)):
        d = give[i] / area[i]
        if CONFIGURED[i] > 0 and d < MIN_DENSITY[i]:
            d = MIN_DENSITY[i]
        dens.append(d)
    # дальние кольца дополнительно режем — бюджет уходит в середину
    dens[3] *= FAR_RING_SCALE
    dens[4] *= FAR_RING_SCALE
    return dens, area, give


def stage_of(dist):
    if dist < CLOSE:
        return 0
    if dist < NEAR:
        return 1
    if dist < MID:
        return 2
    if dist < FAR:
        return 3
    return 4


BUDGET = 85000
DENS, AREA, GIVE = fit_densities(BUDGET)

m = re.search(r'public int maxDraw = (\d+);', src)
check(m is not None, 'не нашёл поле maxDraw в GrassInstancer')
if m:
    check(int(m.group(1)) == BUDGET,
          'maxDraw = %s, а проверка считает по %d - обнови проверку' % (m.group(1), BUDGET))

check(sum(GIVE) <= BUDGET * 1.001,
      'ступени просят %.0f кустиков при бюджете %d' % (sum(GIVE), BUDGET))

for i in range(1, len(DENS)):
    check(DENS[i] < DENS[i - 1] + 1e-9,
          'плотность ступени %d (%.3f) не меньше предыдущей (%.3f)' % (i, DENS[i], DENS[i - 1]))

# ДАЛЬ НЕ ДОЛЖНА БЫТЬ ЛЫСОЙ: на краю поля кустик хотя бы на 12 м2
check(DENS[4] >= 0.08,
      'плотность края поля %.3f шт/м2 — это кустик на %.1f м2, даль снова лысая'
      % (DENS[4], 1.0 / max(1e-6, DENS[4])))
check(DENS[3] >= 0.25,
      'плотность дальнего кольца %.3f шт/м2 — реже одного кустика на 4 м2' % DENS[3])


def visible_at(dist):
    """Сколько кустиков ячейки реально видно - модель шейдера."""
    count = max(1, round(CELL * CELL * DENS[stage_of(dist)]))
    target = DENS[0] + (DENS[1] - DENS[0]) * smoothstep(CLOSE - 2, CLOSE + 2, dist)
    target += (DENS[2] - target) * smoothstep(NEAR - 2, NEAR + 2, dist)
    target += (DENS[3] - target) * smoothstep(MID - 2, MID + 2, dist)
    target += (DENS[4] - target) * smoothstep(FAR - 2, FAR + 2, dist)
    target += (DENS[4] - target) * smoothstep(FAR - 2, VIEW, dist)
    # sink считается от расстояния ДО ИГРОКА (в шейдере это lodDistance),
    # а не до камеры: камера висит на 10 м выше и раньше топила всю траву
    fade = max(0.0, min(1.0, (VIEW - dist) / EDGE_FADE))
    shown = 0
    for i in range(count):
        ring = i / (CELL * CELL)
        lod_fade = max(0.0, min(1.0, (target - ring) * 0.75))
        if lod_fade > 0.02 and fade > 0.02:
            shown += 1
    return shown, count


print('  дистанция   видно / всего   плотность ступени')
for dist in (5, 15, 40, 75, 100, 120, 140, 155):
    shown, count = visible_at(dist)
    check(shown > 0,
          'на %d м видно %d кустиков из %d - даль пустая' % (dist, shown, count))
    print('  %6.0f м   %5d / %-5d   %.2f шт/м2'
          % (dist, shown, count, DENS[stage_of(dist)]))

print('')
print('  кольцо         площадь,м2   видно в ячейке   видно на м2')
area_in = 0.0
for i, r in enumerate(RADII):
    out = math.pi * r * r
    a = out - area_in
    area_in = out
    lo = RADII[i - 1] if i else 0.0
    mid = (r + lo) * 0.5
    shown, _ = visible_at(mid)
    per_m2 = shown / (CELL * CELL)
    print('  %d  %3.0f-%3.0f м   %11.0f   %14d   %11.3f' % (i, lo, r, a, shown, per_m2))
    check(per_m2 > 0.0, 'кольцо %d (до %d м) не даёт видимых кустиков на м2' % (i, r))

if problems:
    print('')
    print('ПРОБЛЕМЫ:')
    for p in problems:
        print('  - ' + p)
    raise SystemExit(1)
print('')
print('OK: трава видна до горизонта, ступени редеют, данные уходят в GPU')
