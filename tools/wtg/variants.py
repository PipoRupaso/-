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
SHAPE = dict(
    tower_h=30.0, tower_r0=2.05, tower_r1=1.06, sections=4,
    nacelle_len=6.0, nacelle_w=2.30, nacelle_h=2.45, nacelle_kind="can",
    rotor_r=21.0, blade_c=1.55, blades=3, pitch_deg=3.0, cone_deg=4.0,
    platforms=3, cage=True, ladder_side=1, door_side=1,
    railing_style="galv", has_crane=True, has_anemo=True, has_vane=True,
    has_floodlights=True, has_metmast=False, has_antenna=True,
    foundation="octagon", rotor_phase=95.0,
)

# общий окрас: светло-серый корпус, тот же цвет гондолы
PAINT = "offwhite"
PAINT2 = "offwhite"
NUMBER = "NW-3"


def _v(idx: int, state: str, notes: str, **over) -> Variant:
    p = dict(SHAPE)
    p.update(over)
    return Variant(idx=idx, name=f"NW-3 · {state}", paint=PAINT, paint2=PAINT2,
                   number=NUMBER, notes=notes, **p)


VARIANTS: list[Variant] = [
    # 1 — только с завода: чистая краска, минимум быта
    _v(1, "новая", "Только с завода: свежая краска, ни потёков, ни царапин. "
                    "Площадка пустая, знаки чистые, вокруг — кошеный газон.",
       wear=0, has_solar=True, has_toolbox=False, has_ground_hatch=True,
       has_spare_blade=False, ground_decor=("gravel", "fence"),
       rotor_phase=100.0, yaw_deg=-6.0),

    # 2 — обкатанная, но ухоженная
    _v(2, "обкатанная", "Полгода в работе: лёгкая пыль на кромках, всё обслужено, "
                        "на площадке появились ящик и бочка.",
       wear=1, has_solar=True, has_toolbox=True, has_ground_hatch=True,
       has_spare_blade=False, ground_decor=("gravel", "fence", "barrel"),
       rotor_phase=80.0, yaw_deg=4.0),

    # 3 — с обслуживанием на месте: временный навес, метеомачта
    _v(3, "на профилактике", "Идёт регламент: метеомачта, тент у входа, "
                             "ящик инструмента открыт, лопасти чуть в стороне по шагу.",
       wear=1, has_solar=False, has_toolbox=True, has_metmast=True,
       has_ground_hatch=True, has_spare_blade=True, tarp_scene=True,
       ground_decor=("gravel", "fence", "tarp", "barrel"),
       rotor_phase=60.0, yaw_deg=-14.0),

    # 4 — рабочая лошадка парка
    _v(4, "рабочая", "Рядовой экземпляр: краска целая, но кромки уже потемнели, "
                     "на бетоне следы масла и гравийная пыль.",
       wear=1, has_solar=True, has_toolbox=True, has_ground_hatch=True,
       ground_decor=("gravel", "fence", "barrel", "weeds"),
       rotor_phase=120.0, yaw_deg=12.0),

    # 5 — середина: полосы грязи, потёртости
    _v(5, "потёртая", "Пора подкрашивать: полосы грязи от кромок, потёртые "
                      "ступени, на площадке сорняки.",
       wear=2, has_solar=False, has_toolbox=True, has_ground_hatch=True,
       ground_decor=("gravel", "fence", "barrel", "weeds"),
       rotor_phase=145.0, yaw_deg=22.0),

    # 6 — подтёки, но ещё не ржавая
    _v(6, "с подтёками", "Дожди оставили подтёки по башне, клёпки потемнели, "
                         "но металл цел.",
       wear=2, has_solar=False, has_toolbox=True, has_spare_blade=False,
       ground_decor=("gravel", "fence", "weeds", "puddle", "barrel"),
       rotor_phase=200.0, yaw_deg=34.0),

    # 7 — запущенная, но рабочая: запасная лопасть у базы
    _v(7, "запущенная", "Обслуживают редко: тент, бочки, запасная лопасть на "
                        "козлах, грязь по низу башни.",
       wear=3, has_solar=False, has_toolbox=True, has_metmast=True,
       has_spare_blade=True, ground_decor=("gravel", "fence", "tarp", "barrel",
                                           "weeds", "puddle"),
       rotor_phase=170.0, yaw_deg=-28.0),

    # 8 — требует ремонта: максимум износа, но та же машина
    _v(8, "требует ремонта", "Самый уставший: потемневшая краска, задиры на "
                             "комлях, мусор у фундамента. Форма и окрас — те же.",
       wear=3, has_solar=False, has_toolbox=True, has_spare_blade=True,
       has_metmast=True, ground_decor=("gravel", "fence", "tarp", "barrel",
                                       "weeds", "puddle"),
       rotor_phase=50.0, yaw_deg=52.0),
]


def get(idx: int) -> Variant:
    for v in VARIANTS:
        if v.idx == idx:
            return v
    raise KeyError(idx)
