"""Проверка генератора ВЭУ; не заменяет импорт и визуальную проверку Unity."""
import json
import os
import sys
import xml.etree.ElementTree as ET
from pathlib import Path
import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent))
from geom import Node
import kit

root = Path(__file__).resolve().parents[2] / 'Assets' / 'WindTurbinePark'
manifest = json.loads((root / 'wtg_manifest.json').read_text())
assert len(manifest['turbines']) == 9
numbers = set()
for t in manifest['turbines']:
    n = t['id']
    assert t['number'] == str(n)
    material = next(m for m in t['materials'] if m['name'] == 'number_' + str(n))
    assert (root / material['texture']).is_file()
    data = (root / material['texture']).read_bytes()
    assert data not in numbers
    numbers.add(data)
    tree = ET.parse(root / t['model'])
    ns = {'c': 'http://www.collada.org/2005/11/COLLADASchema'}
    mats = [m.attrib.get('name') for m in tree.findall('.//c:library_materials/c:material', ns)]
    assert 'number_' + str(n) in mats, (n, mats)
    # Одного наличия material недостаточно: символы polylist должны быть
    # привязаны к существующим материалам в каждой инстанцированной геометрии.
    for instance in tree.findall('.//c:instance_geometry', ns):
        gid = instance.attrib['url'][1:]
        geometry = tree.find(".//c:library_geometries/c:geometry[@id='" + gid + "']", ns)
        symbols = {x.attrib['material'] for x in geometry.findall('.//c:polylist', ns)}
        bindings = {x.attrib['symbol']: x.attrib['target'][1:] for x in instance.findall('.//c:instance_material', ns)}
        assert symbols == set(bindings), (n, gid, symbols - set(bindings))
        # Unity распределяет материалы по порядку сабмешей. Проверяем не
        # только множества, но и порядок polylist -> instance_material.
        poly_order = [x.attrib['material'] for x in geometry.findall('.//c:polylist', ns)]
        bind_order = [x.attrib['symbol'] for x in instance.findall('.//c:instance_material', ns)]
        assert poly_order == bind_order, (n, gid, poly_order, bind_order)
        assert all(target.startswith('mat_') and target[4:] in mats for target in bindings.values())
    assert any(x.attrib.get('symbol') == 'number_' + str(n) and x.attrib.get('target') == '#mat_number_' + str(n)
               for x in tree.findall('.//c:instance_material', ns))
    imgs = [m.text for m in tree.findall('.//c:library_images/c:image/c:init_from', ns)]
    assert any(Path(x).name == Path(material['texture']).name for x in imgs)
    assert len(t['runtime']['ladders']) >= 1
node = Node('test')
part = kit.annular_deck(node, 'grate', 2.0, 1.0, 2.0, segments=14)
a, b, c = [np.array(part.verts[i]) for i in part.faces[0][:3]]
assert np.cross(b-a, c-a)[1] > 0, 'нормаль верхней стороны площадки должна смотреть вверх'
print('OK: 9 уникальных материалов/текстур номеров, привязки DAE, лестницы и верхняя нормаль настила')
