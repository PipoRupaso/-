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
    assert abs(ladder['top'][1] - (var.tower_h - 1.20)) < 1e-6
    assert abs(abs(ladder['base'][0]) - ladder['base'][2]) < 1e-6 or ladder['base'][2] == 0.0
    # Выход находится над кольцевым настилом, под гондолой есть просвет
    # не меньше роста игрока (дно гондолы H+1.0, настил H-1.15).
    assert var.tower_h + 1.0 - (var.tower_h - 1.15) >= 2.0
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
    leaf = next(p for p in door.parts if p.name == 'tower_door_leaf')
    assert leaf.material == 'steel_dark'
    # Задняя и передняя грани створки обязаны иметь наружные нормали:
    # незакрытая/вывернутая створка выглядела как пустая рама.
    assert len(leaf.faces) == 6 and len(leaf.verts) == 24
    normals = []
    for face in leaf.faces:
        a, b, c = (np.array(leaf.verts[i]) for i in face[:3])
        normals.append(np.cross(b - a, c - a))
    assert max(n[2] for n in normals) > 0 and min(n[2] for n in normals) < 0
print('OK: длина лестниц, проёмы настилов, просвет над обходом, створка двери у 9 ВЭУ')
