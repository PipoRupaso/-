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

    # --- ЗАЗОРЫ: «ничего не должно висеть в воздухе» ---------------------
    # 1) площадки обслуживания должны примыкать к обечайке башни
    for n in r.walk():
        for p in n.parts:
            if not p.name.startswith("platform_") or "rail" in p.name or not p.verts:
                continue
            # внешнее кольцо верхней площадки — НАСТИЛ, он продолжает
            # внутреннее кольцо, а не примыкает к башне отдельно
            if p.name.endswith("_outer"):
                continue
            M = n.world_matrix()
            pts = [m_apply(M, q) for q in p.verts]
            y = min(q[1] for q in pts)
            ds = [math.hypot(q[0], q[2]) for q in pts]
            rr = r0 + (r1 - r0) * (max(1e-3, y) / H) ** 0.92
            gap = min(ds) - rr
            if gap > 0.25:
                problems.append(f"{p.name} на y={y:.1f}: щель до башни {gap:.2f} м "
                                f"(площадка висит в воздухе)")
            if verbose:
                print(f"  площадка y={y:5.1f}: r_in {min(ds):.2f} vs башня {rr:.2f} "
                      f"(зазор {gap:+.2f} м)")

    # 2) лестница идёт по конусу: зазор до обечайки на трёх высотах
    ladder_meta = next((l for n in r.walk() for l in n.meta.get("ladders", [])
                        if l["name"] == "tower_ladder"), None)
    if ladder_meta:
        b = ladder_meta["base"]
        top = ladder_meta.get("top", [b[0], b[1] + ladder_meta["height"], b[2]])
        worst = 0.0
        for t in (0.0, 0.5, 1.0):
            y = b[1] + (top[1] - b[1]) * t
            z = b[2] + (top[2] - b[2]) * t
            rr = r0 + (r1 - r0) * (max(1e-3, y) / H) ** 0.92
            worst = max(worst, abs(z) - rr)
        if worst > 1.2:
            problems.append(f"лестница отходит от башни на {worst:.2f} м")
        if verbose:
            print(f"  лестница: макс. отход от обечайки {worst:.2f} м "
                  f"({'OK' if worst <= 1.2 else 'ВИСИТ'})")

    # 3) дверь должна стоять вплотную к обечайке (не утоплена и не в воздухе)
    dpart = None
    dn = r.find("tower_door")
    if dn:
        for p in dn.parts:
            if p.verts and ("door" in p.name or "panel" in p.name):
                dpart = p
                break
    if dpart is not None:
        M = dn.world_matrix()
        pts = [m_apply(M, q) for q in dpart.verts]
        y = sum(q[1] for q in pts) / len(pts)
        rr = r0 + (r1 - r0) * (max(1e-3, y) / H) ** 0.92
        g = min(math.hypot(q[0], q[2]) for q in pts) - rr
        if abs(g) > 0.20:
            problems.append(f"дверь: зазор до обечайки {g:+.2f} м")
        if verbose:
            print(f"  дверь: зазор до башни {g:+.2f} м")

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
