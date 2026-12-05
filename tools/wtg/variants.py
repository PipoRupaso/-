"""
variants.py — восемь ВЭУ: разные силуэты, пропорции, износ и декор.

Названия и характер — «парк старых машин»: от почти новой до убитой
коррозией, от двухлопастной архаики до высокого «северного» исполнения.
Все модели используют общий набор деталей, поэтому вариации отличаются
геометрией (высота, диаметр, хорда, форма гондолы), краской, уровнем
износа и внешними приблудами.
"""
from __future__ import annotations

from turbine import Variant

VARIANTS: list[Variant] = [
    # 1 ─ небольшая ранняя машина, краска выцвела, красные полосы
    Variant(
        idx=1, name="Пионер-1",
        tower_h=21.0, tower_r0=1.55, tower_r1=0.95, sections=3,
        nacelle_len=4.6, nacelle_w=1.9, nacelle_h=2.0, nacelle_kind="boxy",
        rotor_r=14.0, blade_c=1.15, blades=3, pitch_deg=3.0, cone_deg=3.0,
        paint="red", paint2="offwhite", wear=2, number="WTG-01",
        platforms=2, cage=True, railing_style="yellow",
        has_crane=False, has_anemo=True, has_vane=True,
        has_floodlights=True, has_solar=False, has_antenna=False,
        has_toolbox=True, has_spare_blade=False,
        foundation="pad", ground_decor=("gravel", "fence", "barrel", "weeds"),
        rotor_phase=110.0, yaw_deg=-18.0,
        notes="Ранняя машина конца 80-х: короткая гондола, красная полоса на башне.",
    ),
    # 2 ─ сильно выветренная, длинная гондола, запасная лопасть на козлах
    Variant(
        idx=2, name="Старая-Марта",
        tower_h=29.0, tower_r0=1.95, tower_r1=1.05, sections=4,
        nacelle_len=6.2, nacelle_w=2.3, nacelle_h=2.5, nacelle_kind="long",
        rotor_r=21.0, blade_c=1.55, blades=3, pitch_deg=5.0, cone_deg=5.0,
        paint="offwhite", paint2="grey", wear=3, number="WTG-02",
        platforms=4, cage=True, railing_style="galv",
        has_crane=True, has_anemo=True, has_vane=True,
        has_floodlights=True, has_solar=False, has_antenna=True,
        has_toolbox=True, has_spare_blade=True,
        foundation="rock", ground_decor=("gravel", "fence", "weeds", "puddle", "barrel"),
        rotor_phase=95.0, yaw_deg=14.0,
        notes="Самый уставший экземпляр: потёки ржавчины, треснувшая краска, запасная лопасть.",
    ),
    # 3 ─ зелёная, ухоженная, солнечная панель и метеомачта
    Variant(
        idx=3, name="Хранитель-7",
        tower_h=25.0, tower_r0=1.75, tower_r1=1.00, sections=3,
        nacelle_len=5.0, nacelle_w=2.1, nacelle_h=2.2, nacelle_kind="can",
        rotor_r=17.0, blade_c=1.35, blades=3, pitch_deg=4.0, cone_deg=4.0,
        paint="green", paint2="offwhite", wear=1, number="WTG-03",
        platforms=3, cage=True, railing_style="yellow",
        has_crane=True, has_anemo=True, has_vane=True,
        has_floodlights=True, has_solar=True, has_antenna=False,
        has_toolbox=True, has_spare_blade=False, has_metmast=True,
        foundation="octagon", ground_decor=("gravel", "fence", "weeds"),
        rotor_phase=70.0, yaw_deg=8.0,
        notes="Обслуживается: свежая краска, солнечная панель на шкафу, метеомачта.",
    ),
    # 4 ─ двухлопастная архаика, тёмно-синяя
    Variant(
        idx=4, name="Штиль-9",
        tower_h=33.0, tower_r0=2.20, tower_r1=1.15, sections=5,
        nacelle_len=5.4, nacelle_w=2.4, nacelle_h=2.6, nacelle_kind="short",
        rotor_r=19.0, blade_c=1.85, blades=2, pitch_deg=6.0, cone_deg=6.0,
        paint="blue", paint2="blue", wear=2, number="WTG-04",
        platforms=4, cage=False, railing_style="galv",
        has_crane=True, has_anemo=True, has_vane=False,
        has_floodlights=True, has_solar=False, has_antenna=True,
        has_toolbox=True, has_spare_blade=False, tip_fins=True,
        foundation="pad", ground_decor=("gravel", "fence", "puddle", "barrel"),
        rotor_phase=30.0, yaw_deg=-30.0,
        notes="Двухлопастная машина с законцовками-«плавниками»: качающаяся, шумная.",
    ),
    # 5 ─ высокий северный, зубчатая кромка, прожекторы
    Variant(
        idx=5, name="Север-3",
        tower_h=38.0, tower_r0=2.35, tower_r1=1.20, sections=5,
        nacelle_len=6.6, nacelle_w=2.5, nacelle_h=2.7, nacelle_kind="long",
        rotor_r=24.0, blade_c=1.70, blades=3, pitch_deg=2.0, cone_deg=3.0,
        paint="grey", paint2="teal", wear=1, number="WTG-05",
        platforms=5, cage=True, railing_style="galv",
        has_crane=True, has_anemo=True, has_vane=True,
        has_floodlights=True, has_solar=True, has_antenna=True,
        has_toolbox=True, has_spare_blade=False, serrations=True,
        foundation="pile", ground_decor=("gravel", "fence", "weeds", "barrel"),
        rotor_phase=140.0, yaw_deg=22.0,
        notes="Высокий класс: длинные лопасти с гребёнкой на задней кромке, куча датчиков.",
    ),
    # 6 ─ убитая коррозией, короткая гондола, тент и бочки
    Variant(
        idx=6, name="Ржавый-Борис",
        tower_h=23.0, tower_r0=1.80, tower_r1=1.00, sections=3,
        nacelle_len=4.2, nacelle_w=1.9, nacelle_h=2.1, nacelle_kind="boxy",
        rotor_r=15.0, blade_c=1.30, blades=3, pitch_deg=8.0, cone_deg=2.0,
        paint="orange", paint2="orange", wear=3, number="WTG-06",
        platforms=2, cage=False, railing_style="yellow",
        has_crane=False, has_anemo=False, has_vane=False,
        has_floodlights=False, has_solar=False, has_antenna=False,
        has_toolbox=True, has_spare_blade=True, has_ground_hatch=True,
        foundation="rock", ground_decor=("gravel", "tarp", "barrel", "weeds", "puddle"),
        rotor_phase=200.0, yaw_deg=48.0,
        notes="Донор запчастей: ржавчина сквозная, тент на бетоне, бочки и мусор.",
    ),
    # 7 ─ почти новая, жёлтые акценты, люк в земле, метеомачта
    Variant(
        idx=7, name="Заря-12",
        tower_h=27.0, tower_r0=1.90, tower_r1=1.05, sections=4,
        nacelle_len=5.6, nacelle_w=2.2, nacelle_h=2.3, nacelle_kind="can",
        rotor_r=19.0, blade_c=1.50, blades=3, pitch_deg=4.0, cone_deg=4.0,
        paint="offwhite", paint2="yellow", wear=0, number="WTG-07",
        platforms=3, cage=True, railing_style="yellow",
        has_crane=True, has_anemo=True, has_vane=True,
        has_floodlights=True, has_solar=True, has_antenna=True,
        has_toolbox=True, has_spare_blade=False, has_metmast=True,
        has_ground_hatch=True,
        foundation="octagon", ground_decor=("gravel", "fence"),
        rotor_phase=60.0, yaw_deg=-6.0,
        notes="Почти новая: чистая краска, жёлтая гондола, наземный люк кабельного ввода.",
    ),
    # 8 ─ тёмная, ночная, с молниеприёмником и прожекторами
    Variant(
        idx=8, name="Ночной-13",
        tower_h=31.0, tower_r0=2.05, tower_r1=1.10, sections=4,
        nacelle_len=6.0, nacelle_w=2.3, nacelle_h=2.4, nacelle_kind="short",
        rotor_r=20.0, blade_c=1.65, blades=3, pitch_deg=3.0, cone_deg=5.0,
        paint="black", paint2="black", wear=2, number="WTG-08",
        platforms=4, cage=True, railing_style="yellow",
        has_crane=True, has_anemo=True, has_vane=False,
        has_floodlights=True, has_solar=False, has_antenna=True,
        has_toolbox=True, has_spare_blade=False, serrations=True,
        foundation="pad", ground_decor=("gravel", "fence", "weeds", "puddle"),
        rotor_phase=170.0, yaw_deg=35.0,
        notes="Ночная смена: тёмный корпус, авиационные огни, прожекторы на каждой площадке.",
    ),
]


def get(idx: int) -> Variant:
    for v in VARIANTS:
        if v.idx == idx:
            return v
    raise KeyError(idx)
