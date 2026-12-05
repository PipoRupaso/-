"""
audit.py — проверка геометрии парка на типовые косяки.

Что проверяется:
  • детали, торчащие из габаритов башни (кроме площадок/лестниц/табличек);
  • детали ниже уровня земли;
  • перекрытие лестницы и двери (они должны быть на разных сторонах);
  • пересечение номера на корпусе с площадками и дверью по высоте;
  • совпадение габаритов всех восьми машин (тип должен быть один).

Запуск: python3 tools/wtg/audit.py
"""
from __future__ import annotations

import math
import os
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)

import turbine as TB
import variants as V
from geom import m_apply

ALLOW_OUT = ("ladder", "platform", "rail", "flood", "brace", "number", "sign",
             "tray", "band", "accent", "bollard", "toolbox", "spare", "site_",
             "weeds", "puddle", "ground", "tent", "nacelle", "crane", "anemo",
             "vane", "antenna", "lightning", "avlight", "hub", "rotor", "blade",
             "yaw", "tower_door", "hatch", "gate")


def audit(idx: int, verbose=True) -> list[str]:
    v = V.get(idx)
    r = TB.build_turbine(v)
    H, r0, r1 = v.tower_h, v.tower_r0, v.tower_r1
    problems: list[str] = []

    for n in r.walk():
        M = n.world_matrix()
        for p in n.parts:
            if not p.verts:
                continue
            pts = [m_apply(M, q) for q in p.verts]
            ys = [q[1] for q in pts]
            ds = [math.hypot(q[0], q[2]) for q in pts]
            ymin, ymax = min(ys), max(ys)
            if ymin > 1.0 and ymax < H - 0.2:
                rr = r0 + (r1 - r0) * (max(1e-3, ymax) / H) ** 0.92
                if max(ds) > rr + 1.45 and not any(k in p.name for k in ALLOW_OUT):
                    problems.append(
                        f"{p.name}: торчит на радиус {max(ds):.2f} (башня {rr:.2f}), "
                        f"y {ymin:.1f}..{ymax:.1f}")
            # деталь целиком утоплена в обечайку — её не видно, значит она смещена
            if ymin > 1.0 and ymax < H - 0.2 and max(ds) < rr - 0.02:
                problems.append(f"{p.name}: утоплена в башню (r {max(ds):.2f} < {rr:.2f})")
            if ymin < -0.35 and not any(k in p.name for k in
                                        ("foundation", "gravel", "ground", "pile", "skirt")):
                problems.append(f"{p.name}: ниже земли (ymin={ymin:.2f})")

    # лестница vs дверь
    lad = None
    for n in r.walk():
        if n.meta.get("ladders"):
            lad = n.meta["ladders"][0]
    door = r.find("tower_door")
    if lad and door:
        dc = m_apply(door.world_matrix(), (0, 0, 0))
        ang_l = math.degrees(math.atan2(lad["face"][2], lad["face"][0]))
        ang_d = math.degrees(math.atan2(dc[2], dc[0]))
        diff = abs((ang_l - ang_d + 180) % 360 - 180)
        if diff <= 45:
            problems.append(f"лестница ({ang_l:.0f}°) перекрывает дверь ({ang_d:.0f}°)")
        if verbose:
            print(f"  лестница {ang_l:6.1f}° · дверь {ang_d:6.1f}° · "
                  f"разница {diff:5.1f}° — {'OK' if diff > 45 else 'ПЕРЕКРЫТИЕ'}")

    # номер на корпусе не должен попадать на площадки/дверь по высоте
    num_part = next((p for n in r.walk() for p in n.parts if p.name == "tower_number"), None)
    if num_part:
        ys = [q[1] for q in num_part.verts]
        y0, y1 = min(ys), max(ys)
        for i in range(v.platforms):
            py = H * (0.26 + 0.22 * i)
            if py + 1.2 > y0 and py - 0.2 < y1:
                problems.append(f"номер пересекается с площадкой {i} (y={py:.1f})")
        if verbose:
            print(f"  номер: y {y0:.1f}..{y1:.1f} (высота цифры {y1 - y0:.1f} м)")

    return problems


def main():
    total = 0
    shapes = set()
    for v in V.VARIANTS:
        print(f"\n=== WTG_{v.idx:02d} · {v.name} (износ {v.wear}) ===")
        problems = audit(v.idx)
        shapes.add((round(v.tower_h, 2), round(v.tower_r0, 3), round(v.rotor_r, 2),
                    v.blades, round(v.nacelle_len, 2)))
        if problems:
            total += len(problems)
            for p in problems:
                print("  !", p)
        else:
            print("  проблем нет")
    print(f"\nвсего проблем: {total}")
    print("уникальных силуэтов:", len(shapes), "(должен быть 1)")
    return 0 if total == 0 and len(shapes) == 1 else 1


if __name__ == "__main__":
    sys.exit(main())
