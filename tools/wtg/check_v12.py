"""Численные проверки отверстия, трапа и двери генератора (не визуальный Unity-тест)."""
import math
from pathlib import Path
import sys
import numpy as np
sys.path.insert(0, str(Path(__file__).resolve().parent))
import turbine as tb
import variants as v
import kit
from geom import Node

for var in v.VARIANTS:
    root = tb.build_turbine(var)
    tower = next(n for n in root.children if n.name == 'tower')
    ladder = tower.meta['ladders'][0]
    assert abs(ladder['top'][1] - (var.tower_h - 1.1)) < 1e-6
    segments = [p for p in tower.parts if p.name == 'platform_top']
    assert len(segments) == 1
    # С 24 секторами два-три исключены, но внешний настил непрерывен.
    assert len(segments[0].faces) < 24 * 4
    outer = next(p for p in tower.parts if p.name == 'platform_top_outer')
    assert len(outer.faces) == 24 * 4
    assert max(math.hypot(p[0], p[2]) for p in outer.verts) >= var.nacelle_len / 2 + 1.4
    for i in range(var.platforms):
        assert len(next(p for p in tower.parts if p.name == f'platform_{i}_inner').faces) < 24*4
    base = next(n for n in root.children if n.name == 'base')
    door = next(n for n in base.children if n.name == 'tower_door')
    assert any(p.name == 'tower_door_leaf' and p.material == 'steel_dark' for p in door.parts)
print('OK: длина лестниц, проёмы настилов, проход за гондолой и материал дверей у 9 ВЭУ')
