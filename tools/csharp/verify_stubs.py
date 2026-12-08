#!/usr/bin/env python3
"""Сверка самописных заглушек UnityEngine/UnityEditor (tools/csharp/stubs) с настоящим исходником Unity.

Зачем. Roslyn (check.mjs) собирает код проекта против ЗАГЛУШЕК. Заглушки пишутся руками, и если в них есть член,
которого нет в настоящем Unity (или подпись другая), код пройдёт проверку здесь и не соберётся в редакторе —
а сборка у проекта общая (WindTurbinePark.asmdef), значит упадут и меню ВЭУ. Этот скрипт ловит такие расхождения.

Эталон — публичный репозиторий Unity-Technologies/UnityCsReference (ветка 6000.0 = Unity 6.0, 2022.3 = LTS 2022):
    git clone --depth 1 --branch 6000.0 https://github.com/Unity-Technologies/UnityCsReference.git /tmp/ucr

Запуск:
    python3 tools/csharp/verify_stubs.py [/tmp/ucr] [--all] [--used] [--stubs=DIR]
        без флагов — только настоящие проблемы (тип/член не найден, другая арность, static, Obsolete-ошибка);
        --all  — печатать и мелкие замечания (другой вид члена, расхождение имён типов параметров);
        --used — проверять только члены, чьи имена встречаются в коде проекта (Scripts/ и Editor/);
        --stubs=DIR — проверить другую папку заглушек (для самопроверки скрипта).

Нужен tree-sitter: pip install tree-sitter tree-sitter-c-sharp.
Разбор приблизительный (без семантики C#): типы сопоставляются по простому имени и пространству имён.
"""
import os
import re
import sys
from collections import defaultdict

import tree_sitter_c_sharp
from tree_sitter import Language, Parser

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.abspath(os.path.join(HERE, "..", ".."))
PARSER = Parser(Language(tree_sitter_c_sharp.language()))

TYPE_NODES = {
    "class_declaration": "class", "struct_declaration": "struct", "interface_declaration": "interface",
    "enum_declaration": "enum", "record_declaration": "class", "record_struct_declaration": "struct",
}
ALIASES = {
    "Single": "float", "System.Single": "float", "Int32": "int", "System.Int32": "int", "String": "string",
    "System.String": "string", "Boolean": "bool", "System.Boolean": "bool", "Double": "double", "Byte": "byte",
    "Object": "object", "System.Object": "object", "UInt32": "uint", "Int64": "long", "UInt64": "ulong",
}


def text(node):
    return node.text.decode("utf-8", "replace") if node is not None else ""


def norm_type(t):
    t = re.sub(r"\s+", "", t)
    t = t.replace("?", "")
    t = re.sub(r"^(?:global::)?", "", t)
    base = t
    suffix = ""
    while base.endswith("[]"):
        base = base[:-2]
        suffix += "[]"
    base = ALIASES.get(base, base)
    # UnityEngine.Vector3 -> Vector3; List<Vector3> -> List<Vector3>
    if "<" not in base:
        base = base.split(".")[-1]
    return ALIASES.get(base, base) + suffix


class Member:
    __slots__ = ("name", "kind", "params", "static", "obsolete", "mods", "ret", "settable", "public", "above", "in_else")

    def __init__(self, name, kind, params=None, static=False, obsolete=None, mods=(), ret="", settable=None):
        self.name = name
        self.kind = kind          # method, property, field, enum, ctor, type, operator
        self.params = params or []  # [(type, modifier('' | ref | out | in | params), has_default)]
        self.static = static
        self.obsolete = obsolete  # None | "warn" | "error"
        self.mods = set(mods)
        self.ret = ret            # нормализованный тип возврата / свойства / поля
        self.settable = settable  # None — неприменимо; True/False — есть ли публичная запись
        self.public = "public" in self.mods or "protected" in self.mods
        self.above = None         # уровень Obsolete по тексту над объявлением (для заглушек): None | "warn" | "error"
        self.in_else = False      # объявлен в ветке #else/#elif (версия-специфично, с символами Unity 6 не компилируется)


class TypeDecl:
    def __init__(self, ns, name, kind, bases):
        self.ns = ns
        self.name = name
        self.kind = kind
        self.bases = bases
        self.members = defaultdict(list)


def modifiers_of(node):
    return {text(c) for c in node.children if c.type == "modifier"}


def obsolete_of(node):
    """Obsolete(…): 'error', если второй аргумент true; иначе 'warn'."""
    result = None
    for c in node.children:
        if c.type != "attribute_list":
            continue
        for at in c.children:
            if at.type != "attribute":
                continue
            nm = text(at.child_by_field_name("name"))
            if nm.split(".")[-1] not in ("Obsolete", "ObsoleteAttribute"):
                continue
            args = [a for a in at.children if a.type == "attribute_argument_list"]
            result = "warn"
            if args:
                parts = [text(x) for x in args[0].children if x.type == "attribute_argument"]
                if len(parts) >= 2 and parts[1].strip() == "true":
                    result = "error"
    return result


def settable_of(node, mods):
    """Есть ли у свойства публичный set/init (у expression-bodied — нет)."""
    acc = None
    for c in node.children:
        if c.type == "accessor_list":
            acc = c
    if acc is None:
        return False
    for a in acc.children:
        if a.type != "accessor_declaration":
            continue
        kw = [x for x in a.children if x.type in ("get", "set", "init")]
        name = text(kw[0]) if kw else ""
        if name in ("set", "init"):
            amods = {text(x) for x in a.children if x.type == "modifier"}
            if amods & {"private", "internal", "protected"} and "public" not in amods:
                return False
            return True
    return False


def params_of(node):
    out = []
    pl = node.child_by_field_name("parameters")
    if pl is None:
        for c in node.children:
            if c.type == "parameter_list":
                pl = c
    if pl is None:
        return out
    for p in pl.children:
        if p.type != "parameter":
            continue
        ty = text(p.child_by_field_name("type"))
        mod = ""
        for c in p.children:
            if c.type in ("modifier", "parameter_modifier") or text(c) in ("ref", "out", "in", "params", "this"):
                tt = text(c)
                if tt in ("ref", "out", "in", "params"):
                    mod = tt
        has_default = any(c.type == "equals_value_clause" for c in p.children)
        out.append((norm_type(ty), mod, has_default))
    return out


CURRENT_LINES = []


def obsolete_above(node):
    """Уровень Obsolete по тексту «шапки» объявления: строки внутри узла до самого объявления и три строки над ним.
    tree-sitter склеивает #if/[Obsolete]/#endif с объявлением в один узел, поэтому дерево атрибута «не видит»."""
    level = None
    header = []
    for ln in text(node).split("\n"):
        st = ln.strip()
        if st == "" or st.startswith("#") or st.startswith("[") or st.startswith("//"):
            header.append(st)
            continue
        break
    row = node.start_point[0]
    for k in range(1, 5):
        if 0 <= row - k < len(CURRENT_LINES):
            header.append(CURRENT_LINES[row - k].strip())
    for ln in header:
        if "Obsolete" in ln:
            err = re.search(r",\s*true\s*\)", ln) is not None
            if err:
                return "error"
            level = "warn"
    return level


def in_else_branch(row):
    """Стоит ли строка row внутри ветки #else/#elif (идём вверх по директивам, считаем вложенность)."""
    depth = 0
    for k in range(row - 1, -1, -1):
        if k >= len(CURRENT_LINES):
            continue
        ln = CURRENT_LINES[k].strip()
        if ln.startswith("#endif"):
            depth += 1
        elif ln.startswith("#if"):
            if depth == 0:
                return False
            depth -= 1
        elif (ln.startswith("#else") or ln.startswith("#elif")) and depth == 0:
            return True
    return False


def flat_children(node):
    """Дети узла; директивы #if/#elif/#else раскрываются: внутри берём все ветки (так видны члены под UNITY_6000_…)."""
    for ch in node.children:
        if ch.type in ("preproc_if", "preproc_elif", "preproc_else", "preproc_region"):
            for sub in flat_children(ch):
                yield sub
        else:
            yield ch


def walk_types(node, ns, outer, sink):
    for ch in flat_children(node):
        t = ch.type
        if t in ("namespace_declaration", "file_scoped_namespace_declaration"):
            nm = text(ch.child_by_field_name("name"))
            body = ch.child_by_field_name("body")
            full = nm if not ns else ns + "." + nm
            walk_types(body if body is not None else ch, full, outer, sink)
        elif t in TYPE_NODES:
            name = text(ch.child_by_field_name("name"))
            bases = []
            for c in ch.children:
                if c.type == "base_list":
                    for b in c.children:
                        if b.type in ("identifier", "generic_name", "qualified_name"):
                            bases.append(norm_type(text(b)).split("<")[0])
            decl = TypeDecl(ns, name, TYPE_NODES[t], bases)
            sink.append(decl)
            collect_members(ch, decl, ns, sink)
        elif t == "declaration_list":
            walk_types(ch, ns, outer, sink)


def collect_members(type_node, decl, ns, sink):
    body = type_node.child_by_field_name("body")
    if body is None:
        for c in type_node.children:
            if c.type in ("declaration_list", "enum_member_declaration_list"):
                body = c
    if body is None:
        return
    for m in flat_children(body):
        t = m.type
        mods = modifiers_of(m)
        ob = obsolete_of(m)
        above = obsolete_above(m)

        in_else = in_else_branch(m.start_point[0])

        def put(key, member, _above=above, _else=in_else):
            member.above = _above
            member.in_else = _else
            decl.members[key].append(member)

        static = "static" in mods or "const" in mods
        if t == "method_declaration":
            nm = text(m.child_by_field_name("name"))
            ret = norm_type(text(m.child_by_field_name("returns")))
            put(nm, Member(nm, "method", params_of(m), static, ob, mods, ret))
        elif t == "constructor_declaration":
            put(".ctor", Member(".ctor", "ctor", params_of(m), False, ob, mods))
        elif t == "property_declaration":
            nm = text(m.child_by_field_name("name"))
            ret = norm_type(text(m.child_by_field_name("type")))
            put(nm, Member(nm, "property", [], static, ob, mods, ret, settable_of(m, mods)))
        elif t in ("field_declaration", "event_field_declaration"):
            for vd in m.children:
                if vd.type == "variable_declaration":
                    ret = norm_type(text(vd.child_by_field_name("type")))
                    for v in vd.children:
                        if v.type == "variable_declarator":
                            nm = text(v.child_by_field_name("name")) or text(v.children[0])
                            writable = not ({"readonly", "const"} & mods)
                            put(nm, Member(nm, "field", [], static, ob, mods, ret, writable))
        elif t == "enum_member_declaration":
            nm = text(m.child_by_field_name("name"))
            put(nm, Member(nm, "enum", [], True, obsolete_of(m), mods))
        elif t == "indexer_declaration":
            decl.members["this[]"].append(Member("this[]", "property", [], False, ob, mods))
        elif t in ("operator_declaration", "conversion_operator_declaration"):
            op = text(m.child_by_field_name("operator")) if t == "operator_declaration" else "conv"
            put("operator" + op, Member("operator" + op, "operator", params_of(m), True, ob, mods))
        elif t in TYPE_NODES:
            walk_types(type_node_wrapper(m), ns, decl, sink)
            put(text(m.child_by_field_name("name")), Member("", "type", [], True, None, mods))
        elif t == "delegate_declaration":
            nm = text(m.child_by_field_name("name"))
            put(nm, Member(nm, "type", [], True, None, mods))


class type_node_wrapper:
    """Обёртка: walk_types ждёт узел с children, а у вложенного типа нужен он сам."""

    def __init__(self, node):
        self.children = [node]
        self.type = "wrapper"


def parse_file(path, sink):
    try:
        data = open(path, "rb").read()
    except OSError:
        return
    CURRENT_LINES[:] = data.decode("utf-8", "replace").split("\n")
    tree = PARSER.parse(data)
    walk_types(tree.root_node, "", None, sink)


def index_dir(roots):
    sink = []
    n = 0
    for root in roots:
        for dp, dn, fn in os.walk(root):
            dn[:] = [d for d in dn if d not in ("Tests", "TestRunner", ".git")]
            for f in fn:
                if f.endswith(".cs"):
                    parse_file(os.path.join(dp, f), sink)
                    n += 1
    by_name = defaultdict(list)
    for d in sink:
        by_name[d.name].append(d)
    return by_name, n


def related_sets(by_name, ns, name, seen=None, depth=0):
    """Все объявления типа (partial в разных файлах) плюс предки."""
    if seen is None:
        seen = set()
    out = []
    for d in by_name.get(name, []):
        if not d.ns.startswith("UnityEngine") and not d.ns.startswith("UnityEditor") and not d.ns.startswith("Unity"):
            continue
        out.append(d)
    # сузим до пространства имён, если есть точное совпадение
    exact = [d for d in out if d.ns == ns]
    if exact:
        out = exact
    result = list(out)
    if depth < 8:
        for d in out:
            for b in d.bases:
                key = (b, depth)
                if b in seen:
                    continue
                seen.add(b)
                result.extend(related_sets(by_name, None, b, seen, depth + 1))
    return result


def sig(m):
    ps = ", ".join((p[1] + " " if p[1] else "") + p[0] + ("=" if p[2] else "") for p in m.params)
    return ("static " if m.static else "") + m.name + "(" + ps + ")"


def compare_method(stub, reals):
    """Возвращает (статус, описание). статус: ok | arity | types | static"""
    n = len(stub.params)
    cands = []
    for r in reals:
        if r.kind not in ("method", "ctor"):
            continue
        has_params_array = any(p[1] == "params" for p in r.params)
        required = sum(1 for p in r.params if not p[2] and p[1] != "params")
        total = len(r.params)
        if required <= n <= total or (has_params_array and n >= required):
            cands.append(r)
    if not cands:
        return "arity", "у настоящего: " + "; ".join(sorted({sig(r) for r in reals if r.kind in ('method', 'ctor')})[:8])
    for r in cands:
        ok = True
        for i, (st, sm, _) in enumerate(stub.params):
            if i >= len(r.params):
                break
            rt, rm, _d = r.params[i]
            if rm == "params":
                break
            if sm != rm:
                ok = False
                break
            # типы: допускаем разные имена, если у одного из них generic-параметр или это T
            if st != rt and not (len(rt) <= 2 or len(st) <= 2):
                ok = False
        if ok and stub.static == any(r2.static for r2 in cands):
            return "ok", ""
    if any(stub.static != r.static for r in cands):
        return "static", "stub " + sig(stub) + " ↔ " + "; ".join(sig(r) for r in cands[:4])
    return "types", "stub " + sig(stub) + " ↔ " + "; ".join(sig(r) for r in cands[:4])


def project_sources():
    """Тексты .cs проекта (без комментариев и строк), как список (путь, текст)."""
    out = []
    for sub in ("Assets/WindTurbinePark/Scripts", "Assets/WindTurbinePark/Editor"):
        for dp, _dn, fn in os.walk(os.path.join(REPO, sub)):
            for f in fn:
                if f.endswith(".cs"):
                    path = os.path.join(dp, f)
                    src = open(path, encoding="utf-8-sig").read()
                    src = re.sub(r"//[^\n]*", "", src)
                    src = re.sub(r"/\*.*?\*/", "", src, flags=re.S)
                    src = re.sub(r'@?"(?:[^"\\\n]|\\.)*"', '""', src)
                    out.append((os.path.relpath(path, REPO), src))
    return out


def used_identifiers():
    ids = set()
    for _p, src in project_sources():
        ids.update(re.findall(r"[A-Za-z_]\w*", src))
    return ids


def assigned_in_project(type_name, member, sources):
    """Где проект присваивает статическому члену (Type.member = / += / -= …), не сравнивая (==).
    Для членов экземпляра (hit.collider = …) тип приёмника по тексту не узнать, их не проверяем."""
    rx = re.compile(r"(?<![\w.])" + re.escape(type_name) + r"\s*\.\s*" + re.escape(member) + r"\s*(?:=(?!=)|\+=|-=|\*=|/=)")
    hits = []
    for path, src in sources:
        for m in rx.finditer(src):
            hits.append("%s:%d" % (path, src[:m.start()].count("\n") + 1))
    return hits


def main():
    args = [a for a in sys.argv[1:] if not a.startswith("--")]
    show_all = "--all" in sys.argv
    only_used = "--used" in sys.argv
    ref = args[0] if args else "/tmp/ucr"
    if not os.path.isdir(ref):
        print("нет эталона: " + ref + "\n  git clone --depth 1 --branch 6000.0 "
              "https://github.com/Unity-Technologies/UnityCsReference.git " + ref)
        return 2
    roots = [os.path.join(ref, d) for d in ("Runtime", "Modules", "Editor")]
    print("разбираю исходник Unity…", flush=True)
    real, nfiles = index_dir(roots)
    print("  файлов %d, типов с разными именами %d" % (nfiles, len(real)))

    stubs = []
    stub_dir = os.path.join(HERE, "stubs")
    for a in sys.argv[1:]:
        if a.startswith("--stubs="):
            stub_dir = a.split("=", 1)[1]
    for f in sorted(os.listdir(stub_dir)):
        if f.endswith(".cs") and f not in ("__Aliases.cs", "__Entry.cs", "ParkShims.cs", "WtgToolsShims.cs"):
            parse_file(os.path.join(stub_dir, f), stubs)
    sources = project_sources()
    used = used_identifiers() if only_used else None

    problems = []
    notes = []
    checked = 0
    # публичные члены, которые заглушки добавляют ТОЛЬКО для симулятора (в настоящем Unity их нет, проект ими не пользуется)
    sim_only = {"Debug.Sink", "Input.SimHeld", "Input.SimDown", "Input.SimAxes", "Physics.Handler", "Physics.SphereHandler",
                "Physics.OverlapHandler", "GameObject.components", "GameObject.HasComponent", "GameObject.Collect",
                "Transform.children", "Transform.ParentScale", "Rigidbody.Integrate", "Rigidbody.WorldInertia"}
    sim_types = {"World"}
    for d in stubs:
        if not d.ns.startswith("UnityEngine") and not d.ns.startswith("UnityEditor"):
            continue                                    # InputSystem и прочее — сверяется отдельно
        if d.name in sim_types or d.ns.startswith("UnityEngine.InputSystem"):
            continue                                    # пакет Input System в UnityCsReference не входит (см. шапку)
        reals = related_sets(real, d.ns, d.name)
        if not reals:
            problems.append("ТИП НЕ НАЙДЕН: %s.%s" % (d.ns, d.name))
            continue
        pool = defaultdict(list)
        for r in reals:
            for nm, ms in r.members.items():
                pool[nm].extend(ms)
        for nm, ms in d.members.items():
            if used is not None and nm not in used and nm != ".ctor":
                continue
            for stub in ms:
                if stub.kind == "type":
                    continue
                where = "%s.%s" % (d.name, nm)
                if d.kind != "enum" and not stub.public:
                    continue                            # приватные помощники заглушки проект не видит
                if where in sim_only or nm.startswith("__"):
                    continue
                checked += 1
                if nm not in pool:
                    if nm == ".ctor" and d.kind == "struct" and not stub.params:
                        continue
                    if nm == ".ctor" and not any(m.kind == "ctor" for r in reals for ms2 in r.members.values() for m in ms2):
                        # у класса нет явных конструкторов: допустим только вызов без аргументов
                        if stub.params:
                            problems.append("НЕТ КОНСТРУКТОРА: %s(%s)" % (d.name, ", ".join(p[0] for p in stub.params)))
                        continue
                    if d.kind == "enum":
                        problems.append("НЕТ ЧЛЕНА ПЕРЕЧИСЛЕНИЯ: " + where)
                    else:
                        problems.append("НЕТ ЧЛЕНА: " + where)
                    continue
                real_ms = pool[nm]
                if stub.kind in ("method", "ctor"):
                    st, info = compare_method(stub, real_ms)
                    if st == "arity":
                        problems.append("ДРУГАЯ АРНОСТЬ: %s  (stub %s)  %s" % (where, sig(stub), info))
                    elif st == "static":
                        problems.append("STATIC/ЭКЗЕМПЛЯР: %s  %s" % (where, info))
                    elif st == "types":
                        problems.append("ТИПЫ ПАРАМЕТРОВ: %s  %s" % (where, info))
                    if st == "ok" and stub.kind == "method":
                        same = [r for r in real_ms if r.kind == "method" and len(r.params) >= len(stub.params)]
                        if same and stub.ret != "void" and all(r.ret != stub.ret and len(r.ret) > 2 and len(stub.ret) > 2 for r in same):
                            problems.append("ТИП ВОЗВРАТА: %s  stub %s, у настоящего %s" % (where, stub.ret, ", ".join(sorted({r.ret for r in same}))))
                else:
                    kinds = {m.kind for m in real_ms}
                    if stub.kind in ("property", "field") and not (kinds & {"property", "field", "enum"}):
                        notes.append("вид члена: %s (stub %s, у настоящего %s)" % (where, stub.kind, ",".join(sorted(kinds))))
                    if stub.kind in ("property", "field") and d.kind != "enum":
                        cand = [m for m in real_ms if m.kind in ("property", "field")]
                        if cand and stub.ret and all(m.ret != stub.ret and len(m.ret) > 2 and len(stub.ret) > 2 for m in cand):
                            problems.append("ТИП ЧЛЕНА: %s  stub %s, у настоящего %s" % (where, stub.ret, ", ".join(sorted({m.ret for m in cand}))))
                        if cand and stub.settable and not any(m.settable for m in cand):
                            # заглушка вынуждена быть записываемой (симулятор ведёт Time.time и т.п.); важно, что проект не пишет
                            hits = assigned_in_project(d.name, nm, sources)
                            if hits:
                                problems.append("ЗАПИСЬ В ЧИТАЕМЫЙ ЧЛЕН: %s  присваивается в %s" % (where, ", ".join(hits[:3])))
                            else:
                                notes.append("только чтение в Unity, проект не пишет: " + where)
                    if stub.static and not any(m.static for m in real_ms) and "enum" not in kinds:
                        problems.append("STATIC/ЭКЗЕМПЛЯР: %s (в stub static, у настоящего нет)" % where)
                    if not stub.static and any(m.static for m in real_ms) and not any(not m.static for m in real_ms):
                        problems.append("STATIC/ЭКЗЕМПЛЯР: %s (в stub экземплярный, у настоящего static)" % where)
                # Obsolete(…, true) у части перегрузок: может оказаться именно той, которую вызывает проект
                part_err = [m for m in real_ms if m.obsolete == "error"]
                if part_err and not all(m.obsolete for m in real_ms):
                    notes.append("часть перегрузок Obsolete(error): %s  %s" % (where, "; ".join(sig(m) for m in part_err[:4])))
                # Obsolete: если ВСЕ подходящие объявления у настоящего помечены, а заглушка такой пометки не несёт
                # (или несёт более мягкую), Roslyn не заметит вызов — значит, заглушке нужен [Obsolete] (под #if нужной версии)
                cand = [m for m in real_ms if m.kind == stub.kind or stub.kind in ("property", "field")]
                if cand and all(m.obsolete for m in cand) and not stub.in_else:
                    real_level = "error" if any(m.obsolete == "error" for m in cand) else "warn"
                    rank = {None: 0, "warn": 1, "error": 2}
                    stub_level = stub.obsolete or stub.above
                    if rank[stub_level] < rank[real_level]:
                        problems.append("ЗАГЛУШКЕ НУЖЕН [Obsolete%s]: %s  (у настоящего %s)" % (
                            ", true" if real_level == "error" else "", where,
                            "ошибка CS0619" if real_level == "error" else "предупреждение CS0618"))

    print("проверено членов заглушек: %d" % checked)
    seen = set()
    for p in problems:
        if p not in seen:
            seen.add(p)
            print("  " + p)
    if show_all:
        for n in dict.fromkeys(notes):
            print("  · " + n)
    print("проблем: %d%s" % (len(seen), "" if show_all else "  (мелкие замечания — флаг --all)"))
    return 1 if seen else 0


if __name__ == "__main__":
    sys.exit(main())
