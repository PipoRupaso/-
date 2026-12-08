"""
variants.py — восемь одинаковых по форме и цвету ВЭУ «Nordwind NW-3».

Все восемь машин — один тип: та же высота башни, тот же ротор, та же
гондола, тот же светло-серый окрас с тонкой красной полосой. Отличаются
только состоянием: от «только с завода» до «пора красить». Состояние
проявляется в текстурах (свежесть/потёртости), в декоре площадки и в
мелочах эксплуатации — чистая машина обжита, уставшая обросла бытом.
"""
from __future__ import annotations

from turbine import Variant

# --- общие параметры типа ---------------------------------------------------
# Размер: настоящая NW-3 — башня ~95 м, ротор 82 м.
# Раньше масштаб был 0.9 (башня 85.5 м). По просьбе «ещё больше» ставим 1.0 —
# башня 95 м и ротор Ø 82 м, как у настоящей машины. Парк из 8 штук при этом
# остаётся в поле 640 м (минимальное расстояние между машинами 109 м).
SCALE = 1.0

SHAPE = dict(
    # Башня в 2 раза толще (по просьбе): r0 6.8 м, r1 3.8 м. При высоте 95 м
    # это «толстая» башня с отношением ~14:1 — читается монументально.
    tower_h=95.0 * SCALE, tower_r0=3.4 * 2.0 * SCALE, tower_r1=1.9 * 2.0 * SCALE,
    sections=6,
    # Гондола: при толстой башне (Ø13.6 м внизу) прежняя «сигара» 11×3.6×3.6
    # выглядела игрушечной. Увеличиваем до 16×6.4×6.4 — машина читается
    # тяжелее, ступица и комли лопастей сидят по месту.
    nacelle_len=16.0 * SCALE, nacelle_w=6.4 * SCALE, nacelle_h=6.4 * SCALE,
    nacelle_kind="can",
    rotor_r=41.0 * SCALE, blade_c=2.6 * SCALE, blades=3, pitch_deg=3.0, cone_deg=4.0,
    platforms=3, cage=True, ladder_side=1, door_side=1,
    railing_style="galv", has_crane=True, has_anemo=True, has_vane=True,
    has_floodlights=True, has_metmast=False, has_antenna=True,
    foundation="octagon", rotor_phase=95.0,
)

# Общий окрас парка: ЯРКО-БЕЛЫЙ корпус (и башня, и гондола).
# Исключение — четвёртая вышка: у неё тёплая слоновая кость, чтобы она
# читалась отдельно (см. EXCEPTION_PAINT).
PAINT = "brightwhite"
PAINT2 = "brightwhite"

# Цвет «не как у всех» — четвёртая машина.
EXCEPTION_IDX = 4
EXCEPTION_PAINT = "ivory"


def _v(idx: int, state: str, notes: str, **over) -> Variant:
    p = dict(SHAPE)
    p.update(over)
    paint = EXCEPTION_PAINT if idx == EXCEPTION_IDX else PAINT
    return Variant(idx=idx, name=f"NW-3 · {state}", paint=paint, paint2=paint,
                   number=str(idx), notes=notes, **p)


VARIANTS: list[Variant] = [
    # 1 — только с завода: чистая краска, минимум быта
    _v(1, "новая", "Только с завода: свежая краска, ни потёков, ни царапин. "
                    "Площадка пустая, знаки чистые, вокруг — кошеный газон.",
       wear=0, has_solar=False, has_toolbox=False, has_ground_hatch=True,
       has_spare_blade=False, ground_decor=("apron",),
       rotor_phase=100.0, yaw_deg=-6.0),

    # 2 — обкатанная, но ухоженная
    _v(2, "обкатанная", "Полгода в работе: лёгкая пыль на кромках, всё обслужено, "
                        "у входа появился шкаф инструмента.",
       wear=1, has_solar=False, has_toolbox=True, has_ground_hatch=True,
       has_spare_blade=False, ground_decor=("apron",),
       rotor_phase=80.0, yaw_deg=4.0),

    # 3 — с обслуживанием на месте: временный навес, метеомачта
    _v(3, "на профилактике", "Идёт регламент: машина развёрнута, шаг лопастей другой, "
                             "на нижней площадке свежие следы работы.",
       wear=1, has_solar=False, has_toolbox=False, has_metmast=False,
       has_ground_hatch=True, has_spare_blade=False, tarp_scene=False,
       ground_decor=("apron", "tarp"),
       rotor_phase=60.0, yaw_deg=-14.0),

    # 4 — рабочая лошадка парка
    _v(4, "рабочая", "Рядовой экземпляр: краска целая, но кромки уже потемнели, "
                     "на бетоне следы масла.",
       wear=1, has_solar=False, has_toolbox=True, has_ground_hatch=True,
       ground_decor=("apron",),
       rotor_phase=120.0, yaw_deg=12.0),

    # 5 — середина: полосы грязи, потёртости
    _v(5, "потёртая", "Пора подкрашивать: полосы грязи от кромок, потёртые "
                      "ступени, на площадке сорняки.",
       wear=2, has_solar=False, has_toolbox=True, has_ground_hatch=True,
       ground_decor=("apron", "weeds"),
       rotor_phase=145.0, yaw_deg=22.0),

    # 6 — подтёки, но ещё не ржавая
    _v(6, "с подтёками", "Дожди оставили подтёки по башне, клёпки потемнели, "
                         "но металл цел; у фундамента стоит лужа.",
       wear=2, has_solar=False, has_toolbox=True, has_spare_blade=False,
       ground_decor=("apron", "puddle"),
       rotor_phase=200.0, yaw_deg=34.0),

    # 7 — запущенная, но рабочая: запасная лопасть у базы
    _v(7, "запущенная", "Обслуживают редко: грязь по низу башни, трава у бетона, "
                        "вода в лотке.",
       wear=3, has_solar=False, has_toolbox=True, has_metmast=False,
       has_spare_blade=False, tarp_scene=False,
       ground_decor=("apron", "weeds", "puddle"),
       rotor_phase=170.0, yaw_deg=-28.0),

    # 8 — требует ремонта: максимум износа, но та же машина
    _v(8, "требует ремонта", "Самый уставший: потемневшая краска, задиры на "
                             "комлях, грязь и вода у фундамента. Форма и окрас — те же.",
       wear=3, has_solar=False, has_toolbox=True, has_spare_blade=True,
       has_metmast=False, ground_decor=("apron", "weeds", "puddle"),
       rotor_phase=50.0, yaw_deg=52.0),

    # 9 — недавно поставленная на окраине парка: свежая, но площадка
    # ещё «стройплощадка» — поддон, стяжки, следы техники
    _v(9, "новая на окраине", "Девятая машина парка: свежая краска, "
                                "но площадка ещё не убрана после монтажа.",
       wear=0, has_solar=False, has_toolbox=True, has_ground_hatch=True,
       has_spare_blade=False, ground_decor=("apron", "weeds"),
       rotor_phase=15.0, yaw_deg=-48.0),
]


def get(idx: int) -> Variant:
    for v in VARIANTS:
        if v.idx == idx:
            return v
    raise KeyError(idx)
