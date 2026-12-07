"""
collada.py — экспорт дерева Node в COLLADA (.dae).

Почему Collada, а не бинарный FBX: Unity импортирует .dae нативно, сохраняет
иерархию узлов, имена объектов и материалы, при этом файл читаемый и
диффится в git. Формат описывает ровно то, что нужно игре: отдельные узлы
yaw / rotor / blade_N / дверцы / кран-балка для анимации.

Единицы — метры, ось вверх — Y (как в Unity).
"""
from __future__ import annotations

import math
import os
import xml.etree.ElementTree as ET

import numpy as np

from geom import Node, Part, m_apply

COLLADA_NS = "http://www.collada.org/2005/11/COLLADASchema"


def _mat_floats(m) -> str:
    """Матрица 4x4 (строки) -> 16 чисел в column-major для Collada."""
    vals = []
    for col in range(4):
        for row in range(4):
            vals.append(m[row][col])
    return " ".join(f"{v:.6g}" for v in vals)


def _f(v) -> str:
    return f"{v:.6g}"


class GeometryBuilder:
    """Собирает вершины/нормали/uv и группы полigонов по материалам для узла."""

    def __init__(self):
        self.verts: list[tuple[float, float, float]] = []
        self.norms: list[tuple[float, float, float]] = []
        self.uvs: list[tuple[float, float]] = []
        self.groups: dict[str, list[tuple[int, int, int]]] = {}
        self._map: dict[tuple, int] = {}
        self.tri_count = 0

    def _face_normal(self, a, b, c):
        u = (b[0] - a[0], b[1] - a[1], b[2] - a[2])
        v = (c[0] - a[0], c[1] - a[1], c[2] - a[2])
        n = (u[1] * v[2] - u[2] * v[1], u[2] * v[0] - u[0] * v[2],
             u[0] * v[1] - u[1] * v[0])
        L = math.sqrt(n[0] ** 2 + n[1] ** 2 + n[2] ** 2) or 1.0
        return (n[0] / L, n[1] / L, n[2] / L)

    def add_part(self, part: Part, mpt: float, material: str | None = None):
        V = part.verts
        # усреднённые нормали вершин (для сглаженных частей)
        if part.smooth:
            acc = [[0.0, 0.0, 0.0] for _ in V]
            for f in part.faces:
                for k in range(1, len(f) - 1):
                    a, b, c = V[f[0]], V[f[k]], V[f[k + 1]]
                    n = self._face_normal(a, b, c)
                    for idx in (f[0], f[k], f[k + 1]):
                        acc[idx][0] += n[0]
                        acc[idx][1] += n[1]
                        acc[idx][2] += n[2]
            vn = []
            for v in acc:
                L = math.sqrt(sum(x * x for x in v)) or 1.0
                vn.append((v[0] / L, v[1] / L, v[2] / L))
        else:
            vn = None
        g = self.groups.setdefault(material or part.material, [])
        for f, uvf in zip(part.faces, part.uv_faces):
            fn = self._face_normal(V[f[0]], V[f[1]], V[f[2]])
            for k in range(1, len(f) - 1):
                tri = []
                for idx, uv in ((f[0], uvf[0]), (f[k], uvf[k]), (f[k + 1], uvf[k + 1])):
                    n = vn[idx] if vn is not None else fn
                    key = (round(V[idx][0], 5), round(V[idx][1], 5), round(V[idx][2], 5),
                           round(n[0], 4), round(n[1], 4), round(n[2], 4),
                           round(uv[0] / mpt, 5), round(uv[1] / mpt, 5))
                    vi = self._map.get(key)
                    if vi is None:
                        vi = len(self.verts)
                        self._map[key] = vi
                        self.verts.append(key[0:3])
                        self.norms.append(n)
                        self.uvs.append((key[6], key[7]))
                    tri.append(vi)
                g.append(tuple(tri))
                self.tri_count += 1


def write_dae(root: Node, path: str, catalogue: dict, tex_dir_rel="./Textures",
              assets_width=1.0, alias: dict | None = None):
    """Записать дерево в COLLADA.

    alias — «паспортное» имя материала: номер на башне у каждой машины свой
    (number_1, number_2 …), иначе Unity склеивает материалы по имени и всем
    машинам достаётся номер первой.
    """
    alias = alias or {}

    def mat_name(m: str) -> str:
        return alias.get(m, m)

    # обратное преобразование «паспортного» имени в ключ каталога
    rev = {v: k for k, v in alias.items()}

    def src_of(mname: str) -> str:
        return rev.get(mname, mname)

    used_mats: list[str] = []
    for n in root.walk():
        for p in n.parts:
            mn = mat_name(p.material)
            if mn not in used_mats:
                used_mats.append(mn)

    # текстуры, реально используемые
    used_tex: list[str] = []
    for mname in used_mats:
        t = catalogue[src_of(mname)]["tex"]
        if t not in used_tex:
            used_tex.append(t)

    doc = ET.Element("COLLADA", {"xmlns": COLLADA_NS, "version": "1.4.1"})
    asset = ET.SubElement(doc, "asset")
    contrib = ET.SubElement(asset, "contributor")
    ET.SubElement(contrib, "authoring_tool").text = "wtg-gen (Arena)"
    ET.SubElement(asset, "created").text = "2026-01-01T00:00:00Z"
    ET.SubElement(asset, "modified").text = "2026-01-01T00:00:00Z"
    ET.SubElement(asset, "unit", {"name": "meter", "meter": "1"})
    ET.SubElement(asset, "up_axis").text = "Y_UP"

    # --- изображения ---
    imgs = ET.SubElement(doc, "library_images")
    for t in used_tex:
        el = ET.SubElement(imgs, "image", {"id": f"img_{t}", "name": t})
        ET.SubElement(el, "init_from").text = f"{tex_dir_rel}/{t}.png"

    # --- эффекты/материалы ---
    effects = ET.SubElement(doc, "library_effects")
    mats = ET.SubElement(doc, "library_materials")
    for mname in used_mats:
        info = catalogue[src_of(mname)]
        fx = ET.SubElement(effects, "effect", {"id": f"fx_{mname}"})
        prof = ET.SubElement(fx, "profile_COMMON")
        surf_sid = f"{mname}_surface"
        samp_sid = f"{mname}_sampler"
        np1 = ET.SubElement(prof, "newparam", {"sid": surf_sid})
        surf = ET.SubElement(np1, "surface", {"type": "2D"})
        ET.SubElement(surf, "init_from").text = f"img_{info['tex']}"
        np2 = ET.SubElement(prof, "newparam", {"sid": samp_sid})
        samp = ET.SubElement(np2, "sampler2D")
        ET.SubElement(samp, "source").text = surf_sid
        ET.SubElement(samp, "wrap_s").text = "WRAP"
        ET.SubElement(samp, "wrap_t").text = "WRAP"
        ET.SubElement(samp, "minfilter").text = "NEAREST_MIPMAP_LINEAR"
        ET.SubElement(samp, "magfilter").text = "NEAREST"
        tech = ET.SubElement(prof, "technique", {"sid": "common"})
        phong = ET.SubElement(tech, "phong")
        _color(ET.SubElement(phong, "emission"), "0 0 0 1")
        _color(ET.SubElement(phong, "ambient"), "0 0 0 1")
        diff = ET.SubElement(phong, "diffuse")
        ET.SubElement(diff, "texture", {"texture": samp_sid, "texcoord": "UVMap"})
        _color(ET.SubElement(phong, "specular"), "0.3 0.3 0.3 1")
        _float(ET.SubElement(phong, "shininess"), "8")
        mt = ET.SubElement(mats, "material", {"id": f"mat_{mname}", "name": mname})
        ET.SubElement(mt, "instance_effect", {"url": f"#fx_{mname}"})

    # --- геометрия по узлам ---
    geo_lib = ET.SubElement(doc, "library_geometries")
    geo_of_node: dict[str, str] = {}
    material_order: dict[str, list[str]] = {}
    for node in root.walk():
        if not node.parts:
            continue
        gb = GeometryBuilder()
        for p in node.parts:
            mn = mat_name(p.material)
            info = catalogue[src_of(mn)]
            gb.add_part(p, info["mpt"], material=mn)
        if not gb.verts:
            continue
        gid = f"geo_{node.name}"
        geo_of_node[node.name] = gid
        material_order[node.name] = list(gb.groups)
        geo = ET.SubElement(geo_lib, "geometry", {"id": gid, "name": node.name})
        mesh = ET.SubElement(geo, "mesh")

        # POSITION
        src_pos = ET.SubElement(mesh, "source", {"id": f"{gid}-pos"})
        fa = ET.SubElement(src_pos, "float_array",
                           {"id": f"{gid}-pos-array", "count": str(len(gb.verts) * 3)})
        fa.text = " ".join(f"{c:.5f}" for v in gb.verts for c in v)
        tc = ET.SubElement(src_pos, "technique_common")
        acc = ET.SubElement(tc, "accessor", {"source": f"#{gid}-pos-array",
                                             "count": str(len(gb.verts)),
                                             "stride": "3"})
        for i, ax in enumerate("XYZ"):
            ET.SubElement(acc, "param", {"name": ax, "type": "float"})
        # NORMAL
        src_n = ET.SubElement(mesh, "source", {"id": f"{gid}-nrm"})
        fa2 = ET.SubElement(src_n, "float_array",
                            {"id": f"{gid}-nrm-array", "count": str(len(gb.norms) * 3)})
        fa2.text = " ".join(f"{c:.4f}" for v in gb.norms for c in v)
        tc2 = ET.SubElement(src_n, "technique_common")
        acc2 = ET.SubElement(tc2, "accessor", {"source": f"#{gid}-nrm-array",
                                               "count": str(len(gb.norms)),
                                               "stride": "3"})
        for i, ax in enumerate("XYZ"):
            ET.SubElement(acc2, "param", {"name": ax, "type": "float"})
        # TEXCOORD
        src_uv = ET.SubElement(mesh, "source", {"id": f"{gid}-uv"})
        fa3 = ET.SubElement(src_uv, "float_array",
                            {"id": f"{gid}-uv-array", "count": str(len(gb.uvs) * 2)})
        fa3.text = " ".join(f"{c:.4f}" for v in gb.uvs for c in v)
        tc3 = ET.SubElement(src_uv, "technique_common")
        acc3 = ET.SubElement(tc3, "accessor", {"source": f"#{gid}-uv-array",
                                               "count": str(len(gb.uvs)),
                                               "stride": "2"})
        ET.SubElement(acc3, "param", {"name": "S", "type": "float"})
        ET.SubElement(acc3, "param", {"name": "T", "type": "float"})
        # vertices
        vtx = ET.SubElement(mesh, "vertices", {"id": f"{gid}-vtx"})
        ET.SubElement(vtx, "input", {"semantic": "POSITION", "source": f"#{gid}-pos"})
        # группы по материалам
        for mname, tris in gb.groups.items():
            if not tris:
                continue
            pl = ET.SubElement(mesh, "polylist",
                               {"material": mname, "count": str(len(tris))})
            ET.SubElement(pl, "input", {"semantic": "VERTEX", "source": f"#{gid}-vtx",
                                        "offset": "0"})
            ET.SubElement(pl, "input", {"semantic": "NORMAL", "source": f"#{gid}-nrm",
                                        "offset": "0"})
            ET.SubElement(pl, "input", {"semantic": "TEXCOORD", "source": f"#{gid}-uv",
                                        "offset": "0", "set": "0"})
            ET.SubElement(pl, "vcount").text = " ".join("3" for _ in tris)
            ET.SubElement(pl, "p").text = " ".join(str(i) for t in tris for i in t)

    # --- сцена ---
    scene_lib = ET.SubElement(doc, "library_visual_scenes")
    scene = ET.SubElement(scene_lib, "visual_scene", {"id": "Scene", "name": "Scene"})

    def emit(node: Node, parent_el):
        el = ET.SubElement(parent_el, "node",
                           {"id": f"n_{node.name}", "name": node.name, "type": "NODE"})
        ET.SubElement(el, "matrix", {"sid": "transform"}).text = _mat_floats(node.transform)
        if node.name in geo_of_node:
            ig = ET.SubElement(el, "instance_geometry",
                               {"url": f"#{geo_of_node[node.name]}"})
            bm = ET.SubElement(ig, "bind_material")
            tm = ET.SubElement(bm, "technique_common")
            # Порядок символов обязан совпадать с порядком polylist в mesh.
            # Алфавитная сортировка ломала привязку сабмешей у Unity: номер
            # получал текстуру таблички, а часть панели оставалась голой.
            for mname in material_order[node.name]:
                im = ET.SubElement(tm, "instance_material", {"symbol": mname,
                                                            "target": f"#mat_{mname}"})
                ET.SubElement(im, "bind_vertex_input", {"semantic": "UVMap",
                                                        "input_semantic": "TEXCOORD",
                                                        "input_set": "0"})
        for c in node.children:
            emit(c, el)

    emit(root, scene)
    ET.SubElement(doc, "scene").append(
        ET.Element("instance_visual_scene", {"url": "#Scene"}))

    os.makedirs(os.path.dirname(path) or ".", exist_ok=True)
    tree = ET.ElementTree(doc)
    ET.indent(tree, space=" ")
    tree.write(path, encoding="utf-8", xml_declaration=True)
    return path


def _color(parent, text):
    el = ET.SubElement(parent, "color")
    el.text = text
    return el


def _float(parent, text):
    el = ET.SubElement(parent, "float")
    el.text = text
    return el
