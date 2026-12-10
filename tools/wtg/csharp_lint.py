"""
csharp_lint.py — грубый, но полезный статический контроль C# без компилятора.

В песочнице нет mcs/csc/dotnet, а Unity-ошибки ловятся только у пользователя —
по одной за круг. Этот скрипт ловит самые частые из них заранее:

  1. использование локальной переменной РАНЬШЕ её объявления (CS0841/CS0103) —
     именно так сломался baseOffset в WtgTools.cs;
  2. вызов метода/поля чужого класса без префикса (CS0103) — как было с
     MaterialForTexture в WtgTerrainBuilder;
  3. обращение к имени, которого нет ни в одном классе проекта (CS0103);
  4. имена полей, совпадающие с ключевыми словами C# (CS1519, как base);
  5. баланс скобок и директив #if/#endif.

Запуск: python3 tools/wtg/csharp_lint.py
Код возврата 1, если что-то найдено.
"""
from __future__ import annotations

import os
import glob
import re
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.abspath(os.path.join(HERE, "..", ".."))
SCAN_DIRS = [os.path.join(REPO, "Assets")]

KEYWORDS = set("""abstract as base bool break byte case catch char checked class const
continue decimal default delegate do double else enum event explicit extern false
finally fixed float for foreach goto if implicit in int interface internal is lock
long namespace new null object operator out override params private protected public
readonly ref return sbyte sealed short sizeof stackalloc static string struct switch
this throw true try typeof uint ulong unchecked unsafe ushort using virtual void
volatile while""".split())

# имена, которые точно не наши (Unity/BCL), чтобы не сыпать ложными тревогами
IGNORE = set("""Debug AssetDatabase Directory File Mathf Vector2 Vector3 Quaternion Object
EditorUtility Selection Shader Material Mesh GameObject Transform Light LightType
LightShadows RenderSettings Application EditorSceneManager Scene SceneManager
PrefabUtility AssetImporter TextureImporter Texture2D EditorApplication Path
JsonUtility Color Space PlayerSettings SerializedObject Camera CharacterController
Bounds Random Time EditorGUILayout Undo GUI MenuItem Debug.Log DirectoryInfo MeshFilter
MeshRenderer MeshCollider MeshCollider Component System Convert Environment Guid
DateTime Dictionary HashSet StringBuilder List Array Enumerable Regex String
ImportAssetOptions FindObjectsInactive FindObjectsSortMode StaticEditorFlags
TextureImporterType TextureImporterCompression TextureWrapMode FilterMode ModelImporter
Serialization UnityEngine UnityEditor Collada LadderController Climb Zone Site
Turbine Runtime Ladder MaterialInfo Bbox Pipeline RenderPipelineAsset Folder
Exception StringComparison Encoding Object DirectoryInfo IEnumerable IEnumerator
Collider Physics RaycastHit Rigidbody Animator AnimatorController Input KeyCode
Cursor CursorLockMode CameraClearFlags RenderTexture ShaderVariantCollection
WaitForSeconds Coroutine MonoBehaviour ScriptableObject EditorWindow Progress
Math Max Min Abs Round Sqrt Floor Ceil Sin Cos Clamp Lerp SmoothStep MoveTowards
Repeat PingPong AngleAxis Euler LookRotation Dot Cross Distance Normalize
Approximately Sign Clamp01 InverseLerp PerlinNoise Nameable""".split())


def read_files():
    out = []
    for d in SCAN_DIRS:
        for root, dirs, files in os.walk(d):
            dirs[:] = [x for x in dirs if x not in ("__pycache__", ".git")]
            for f in files:
                if f.endswith(".cs"):
                    out.append(os.path.join(root, f))
    return sorted(out)


def strip_code(src):
    """Убрать строки и комментарии, заменив их пробелами (сохранив переводы строк)."""
    res = []
    i, n = 0, len(src)
    while i < n:
        c = src[i]
        if c == "\n":
            res.append("\n"); i += 1; continue
        if c == "/" and i + 1 < n and src[i + 1] == "/":
            while i < n and src[i] != "\n":
                res.append(" "); i += 1
            continue
        if c == "/" and i + 1 < n and src[i + 1] == "*":
            while i < n and not (src[i] == "*" and i + 1 < n and src[i + 1] == "/"):
                res.append("\n" if src[i] == "\n" else " "); i += 1
            res.append("  "); i += 2
            continue
        if c == '"':
            # verbatim @"..." и обычная строка
            res.append(" "); i += 1
            while i < n:
                if src[i] == "\\" and i + 1 < n:
                    res.append("  "); i += 2; continue
                if src[i] == '"':
                    res.append(" "); i += 1; break
                res.append("\n" if src[i] == "\n" else " "); i += 1
            continue
        if c == "'":
            res.append(" "); i += 1
            while i < n and src[i] != "'":
                res.append(" "); i += 1
            res.append(" "); i += 1
            continue
        res.append(c); i += 1
    return "".join(res)


def check_balance(path, code, problems):
    braces = parens = 0
    for ch in code:
        if ch == "{": braces += 1
        elif ch == "}": braces -= 1
        elif ch == "(": parens += 1
        elif ch == ")": parens -= 1
        if braces < 0 or parens < 0:
            problems.append((path, "несбалансированные скобки"))
            return
    if braces or parens:
        problems.append((path, f"баланс скобок: {{}}={braces} ()={parens}"))
    depth = 0
    for line in code.split("\n"):
        t = line.strip()
        if t.startswith("#if"): depth += 1
        elif t.startswith("#endif"): depth -= 1
    if depth:
        problems.append((path, f"незакрытые #if: {depth}"))


DECL_RE = re.compile(
    r"^\s*(?:const\s+|static\s+|readonly\s+)*"
    r"(?:var|int|float|double|bool|string|char|byte|short|long|uint|ulong|"
    r"Vector2|Vector3|Quaternion|Color|Material|Mesh|GameObject|Transform|Camera|"
    r"Light|List<[^>]+>|Dictionary<[^>]+>|IEnumerable<[^>]+>|[\w\.]+\[\]|[\w\.]+)\s+"
    r"([a-zA-Z_]\w*)\s*[=;,)]")


def method_bodies(code):
    """Тела методов файла: список (имя, первая_строка, [строки тела]).

    Раньше требовался явный модификатор (public/static/…), поэтому метод
    вида `void Tune(...)` вообще не попадал в проверку — и настоящая ошибка
    `ctl.windFactor` (поля нет) проходила незамеченной. Теперь ловим любую
    сигнатуру «что-то Имя(...)», у которой дальше есть тело в «{».
    """
    lines = code.split("\n")
    out = []
    i = 0
    while i < len(lines):
        line = lines[i]
        stripped = line.strip()
        # сигнатура метода: имя перед «(», место под телом ещё не закрыто «;»
        m = re.match(r"^(?:[\w<>\[\],\.\?\s]+\s)?(\w+)\s*\(", stripped) \
            if stripped and not stripped.startswith(("//", "if", "for", "while",
                                                    "switch", "foreach", "using",
                                                    "return", "new", "catch",
                                                    "lock", "fixed", "else", "do")) \
            else None
        if m and "=>" not in stripped and not stripped.endswith(";"):
            j = i
            while j < len(lines) and "{" not in lines[j]:
                if ";" in lines[j]:
                    break
                j += 1
            if j < len(lines) and "{" in lines[j]:
                depth = 0
                k = j
                while k < len(lines):
                    depth += lines[k].count("{") - lines[k].count("}")
                    if depth <= 0 and k >= j:
                        break
                    k += 1
                out.append((m.group(1), j + 1, lines[j + 1:k]))
                i = k + 1
                continue
        i += 1
    return out


def check_use_before_decl(path, code, problems):
    """Локальная переменная метода, использованная раньше объявления (CS0841).

    Поля класса (объявлены вне тела метода) не считаются: к ним обращаются
    из любого места класса, это законно.
    """
    lines = code.split("\n")
    class_fields = {}
    for no, line in enumerate(lines, 1):
        m = DECL_RE.match(line)
        if m and m.group(1) not in KEYWORDS:
            class_fields.setdefault(m.group(1), no)
        # авто-свойство и поле с атрибутом тоже объявляют имя в классе
        m2 = re.match(r"\s*(?:(?:public|private|protected|internal|static|readonly)\s+)+"
                      r"[\w<>\[\],\.\?]+\s+(\w+)\s*(?:\{|;|=)", line)
        if m2 and m2.group(1) not in KEYWORDS:
            class_fields.setdefault(m2.group(1), no)

    for name, first_line, body in method_bodies(code):
        decls = {}
        for idx, line in enumerate(body):
            m = DECL_RE.match(line)
            if m and m.group(1) not in KEYWORDS:
                decls.setdefault(m.group(1), idx)
        for var, didx in decls.items():
            # поле класса (и выше, и ниже метода) — законное обращение
            if var in class_fields:
                continue
            pat = re.compile(r"(?<![\w.])" + re.escape(var) + r"\b")
            for idx in range(didx):
                if pat.search(body[idx]) and not DECL_RE.match(body[idx]):
                    problems.append((path,
                        f"«{var}» использован раньше объявления "
                        f"(строки {first_line + idx} и {first_line + didx}) в {name}"))
                    break


def collect_members(files):
    """Публичные/приватные члены по классам: имя -> {классы}."""
    members = {}
    for path in files:
        code = strip_code(open(path, encoding="utf-8-sig").read())
        cls = None
        for line in code.split("\n"):
            m = re.match(r"\s*(?:public|internal)?\s*(?:static\s+)?(?:partial\s+)?"
                         r"(?:class|struct)\s+(\w+)", line)
            if m:
                cls = m.group(1)
            m2 = re.match(r"\s*(?:public|private|protected|internal|static|const|readonly|\s)+"
                          r"[\w<>\[\],\.\s]+?\s(\w+)\s*[\(;=]", line)
            if m2 and cls:
                nm = m2.group(1)
                if nm in KEYWORDS or nm in ("true", "false", "name", "return",
                                            "value", "where", "select",
                                            "transform", "count", "position",
                                            "rotation", "localPosition",
                                            "Direction", "Speed", "Strength",
                                            "Vector4", "Vector2", "Vector3"):
                    continue
                if len(nm) < 5:
                    continue
                members.setdefault(nm, set()).add(cls)
    return members


def class_scopes(files):
    """Для каждого (файл, класс) — множество имён, доступных без префикса.

    Учитываем вложенность: члены внешнего класса видны вложенному, а вложенный
    класс внутри файла не требует префикса при обращении к своим членам.
    """
    scopes = {}
    for path in files:
        code = strip_code(open(path, encoding="utf-8-sig").read())
        stack = []           # [(имя, отступ)]
        own = {}
        for line in code.split("\n"):
            stripped = line.strip()
            indent = len(line) - len(line.lstrip())
            m = re.match(r"(?:public|internal|private|protected)?\s*(?:static\s+)?"
                         r"(?:partial\s+)?(?:class|struct)\s+(\w+)", stripped)
            if m:
                while stack and stack[-1][1] >= indent:
                    stack.pop()
                stack.append((m.group(1), indent))
                own.setdefault(m.group(1), set())
                continue
            m2 = re.match(r"(?:public|private|protected|internal|static|const|readonly|\s)+"
                          r"[\w<>\[\],\.\s]+?\s(\w+)\s*[\(;=]", line)
            if m2 and stack:
                own.setdefault(stack[-1][0], set()).add(m2.group(1))
        for cls, names in own.items():
            visible = set(names)
            for other, other_names in own.items():
                visible |= other_names        # внутри файла — всё в области видимости
            scopes[(path, cls)] = visible
    return scopes


def check_cross_class(files, problems):
    members = collect_members(files)
    scopes = class_scopes(files)
    for path in files:
        raw = open(path, encoding="utf-8-sig").read()
        code = strip_code(raw)
        cls = None
        for no, line in enumerate(code.split("\n"), 1):
            m = re.match(r"\s*(?:public|internal)?\s*(?:static\s+)?(?:partial\s+)?"
                         r"(?:class|struct)\s+(\w+)", line)
            if m:
                cls = m.group(1)
            visible = scopes.get((path, cls), set())
            for name, owners in members.items():
                if name in IGNORE or cls in owners or len(name) < 4:
                    continue
                if name in visible:
                    continue
                if re.match(r"\s*(public|private|protected|internal|//|#|\}|\[)", line):
                    continue
                if re.search(r"(?<![\w.])" + re.escape(name) + r"\b", line):
                    problems.append((path,
                        f"строка {no}: {name} из {sorted(owners)} без префикса класса"))


def check_runtime_uses_editor_types(files, problems):
    """Игровые скрипты (Scripts/) не должны ссылаться на типы из Editor/.

    Editor-папка компилируется в ОТДЕЛЬНУЮ сборку, которая на рантайм не
    попадает. Если Assembly-CSharp (Scripts/) сослалась на класс из
    Assembly-CSharp-Editor, сборка падает, и в редакторе пропадает меню —
    при этом Unity часто молчит про причину. Это ловилось именно так.
    """
    editor_types = set()
    runtime_types = set()
    for path in files:
        is_editor = os.sep + "Editor" + os.sep in path
        code = strip_code(open(path, encoding="utf-8-sig").read())
        for m in re.finditer(r"\b(?:class|struct|enum)\s+(\w+)", code):
            (editor_types if is_editor else runtime_types).add(m.group(1))
    editor_only = editor_types - runtime_types
    for path in files:
        if os.sep + "Editor" + os.sep in path:
            continue
        code = strip_code(open(path, encoding="utf-8-sig").read())
        for name in sorted(editor_only):
            if re.search(r"\b" + re.escape(name) + r"\b", code):
                problems.append((path,
                    f"игровой скрипт ссылается на редакторный тип «{name}» "
                    f"(Assembly-CSharp не соберётся)"))



def _scan_brackets(text):
    """Индекс закрывающей ] для ведущей [ с учётом строк "..." и '...'."""
    depth = 0
    quote = None
    i = 0
    while i < len(text):
        ch = text[i]
        if quote:
            if ch == "\\":
                i += 2
                continue
            if ch == quote:
                quote = None
        elif ch in "\"'":
            quote = ch
        elif ch == "[":
            depth += 1
        elif ch == "]":
            depth -= 1
            if depth == 0:
                return i
        i += 1
    return -1


def stripped_brackets_balanced(text):
    """Все ли [ ] в тексте закрыты (строковые литералы не считаются)."""
    return _scan_brackets_full(text)


def _scan_brackets_full(text):
    depth = 0
    quote = None
    i = 0
    while i < len(text):
        ch = text[i]
        if quote:
            if ch == "\\":
                i += 2
                continue
            if ch == quote:
                quote = None
        elif ch in "\"'":
            quote = ch
        elif ch == "[":
            depth += 1
        elif ch == "]":
            depth -= 1
        i += 1
    return depth <= 0


def strip_leading_attrs(text):
    """Убирает ведущие [Attr(...)]-группы.

    Возвращает остаток строки, "" если строка состояла только из атрибутов,
    или None, если очередной атрибут не закрыт (переносится на след. строку).
    """
    rest = text
    while rest.startswith("["):
        end = _scan_brackets(rest)
        if end < 0:
            return None
        rest = rest[end + 1:].lstrip()
    return rest


def type_members(files):
    """Для каждого типа проекта — множество его полей/методов/свойств.

    Разбор идёт по «уровням»: объявлениями считаются только строки
    непосредственно в теле класса/структуры. Тела методов пропускаются
    целиком (иначе `if (`, `go = ...`, локальные `var pi` попадают в члены).
    """
    KEYWORDS = {"if", "for", "while", "switch", "foreach", "using", "return",
                "new", "catch", "lock", "fixed", "do", "else", "try", "throw",
                "checked", "unchecked", "base", "this"}
    decl_re = re.compile(r"(?:public|internal|private|protected)?\s*(?:static\s+)?"
                         r"(?:partial\s+)?(?:sealed\s+)?(?:abstract\s+)?"
                         r"(?:class|struct|interface|enum)\s+(\w+)")
    # тип возврата (или модификатор поля) в начале строки
    type_start_re = re.compile(
        r"^(?:\[[^\]]*\]\s*)*(?:public|private|protected|internal|static|const|"
        r"readonly|override|virtual|abstract|sealed|extern|unsafe|new|partial|event|"
        r"async)?[\w\s<>\[\],\.\?]*$")

    out = {}
    for path in files:
        code = strip_code(open(path, encoding="utf-8-sig").read())
        stack = []        # [(class_name, indent)]
        attr_buf = None   # накопление многострочного атрибута
        body = None       # (indent, kind) — мы внутри тела метода/свойства
        seq = 0
        for line in code.split("\n"):
            seq += 1
            stripped = line.strip()
            indent = len(line) - len(line.lstrip())
            if not stripped:
                continue
            # выход из тела метода
            if body is not None:
                if stripped.startswith("}") and indent <= body[0]:
                    body = None
                continue
            if stripped.startswith("//"):
                continue
            # Атрибуты: [Header("...")], [Tooltip("a" + "b")], [Range(0,1)].
            # Строка может быть (а) только атрибутом, (б) атрибутом и полем
            # в одной строке, (в) началом многострочного атрибута.
            # Раньше требовалось «одна строка и заканчивается на ]»,
            # поэтому многострочный [Tooltip("a" + "b")] съедал поля ниже.
            if attr_buf is not None:
                attr_buf += " " + stripped
                if stripped_brackets_balanced(attr_buf):
                    attr_buf = None
                continue
            if stripped.startswith("["):
                rest = strip_leading_attrs(stripped)
                if rest is None:            # атрибут не закрыт на этой строке
                    attr_buf = stripped
                    continue
                if not rest:                # строка — только атрибут(ы)
                    continue
                line = line[:indent] + rest  # атрибут(ы) + поле в одной строке
                stripped = rest
            while stack and indent < stack[-1][1] and stripped.startswith("}"):
                stack.pop()
                stripped = stripped[1:].strip()
                indent += 0
            if not stripped:
                continue
            m = decl_re.match(stripped)
            if m:
                if stripped.count("{") > 0 and stripped.count("{") == stripped.count("}"):
                    # однострочный тип (`public enum Mode { A, B }`): тело закрыто на этой же строке,
                    # на стек его класть нельзя — иначе все члены ниже припишутся ему
                    out.setdefault(m.group(1), set())
                    if stack:
                        out[stack[-1][0]].add(m.group(1))
                    continue
                while stack and stack[-1][1] >= indent:
                    stack.pop()
                stack.append((m.group(1), indent))
                out.setdefault(m.group(1), set())
                continue
            if stripped.startswith("}") and stack and indent <= stack[-1][1]:
                stack.pop()
                continue
            if not stack:
                continue
            cur = stack[-1][0]
            body_line = re.sub(r"^\s*(?:\[[^\]]*\]\s*)+", "", line)
            # объявление метода/свойства: строка не заканчивается на ; или =
            ends_decl = line.rstrip().endswith(";") or line.rstrip().endswith("=") \
                or line.rstrip().endswith("=>")
            # поля и авто-свойства
            if ends_decl:
                m2 = re.match(r"\s*(?:(?:public|private|protected|internal|static|const|"
                              r"readonly|override|virtual|abstract|sealed|new|event)\s+)*"
                              r"[\w<>\[\],\.\?]+\s+(\w+)\s*[;={]", body_line)
                if m2:
                    out[cur].add(m2.group(1))
                # поля через запятую и с инициализатором объекта:
                #   float _ox, _oz;
                #   bool _ready;
                #   var g = new RoadGrid { _ready = false };
                decl_commas = re.match(
                    r"\s*(?:public |private |protected |internal |static |readonly )*"
                    r"[\w<>\[\],\.\?]+\s+([^;=()]*?)\s*[;=]", body_line)
                if decl_commas:
                    for part in decl_commas.group(1).split(","):
                        nm = part.strip().split("=")[0].strip()
                        if re.fullmatch(r"[A-Za-z_]\w*", nm):
                            out[cur].add(nm)
                # один и тот же «}» мог закрыть несколько уровней
                continue
            # авто-свойство: `public float Strength { get; private set; }`
            mprop = re.match(r"\s*(?:(?:public|private|protected|internal|static|"
                             r"override|virtual|abstract|sealed|new|readonly)\s+)*"
                             r"[\w<>\[\],\.\?]+\s+(\w+)\s*\{", body_line)
            if mprop:
                out[cur].add(mprop.group(1))
                continue
            # свойство-выражение: `public Vector3 Top => ...;`
            m_arrow = re.fullmatch(
                r"\s*(?:(?:public|private|protected|internal|static|override|"
                r"virtual|abstract|sealed|new|readonly|unsafe|extern)\s+)*"
                r"[\w<>\[\],\.\?]+\s+(\w+)\s*=>.*", body_line.rstrip())
            if m_arrow:
                out[cur].add(m_arrow.group(1))
                continue
            # свойство с фигурной скобкой на следующей строке:
            #   public Vector3 Direction
            #   { get { ... } }
            mhead = re.fullmatch(
                r"\s*(?:(?:public|private|protected|internal|static|override|"
                r"virtual|abstract|sealed|new|readonly|unsafe|extern)\s+)*"
                r"[\w<>\[\],\.\?]+\s+(\w+)", body_line.rstrip())
            if mhead and "(" not in stripped and "=" not in stripped:
                out[cur].add(mhead.group(1))
                body = (indent, "prop")
                continue
            # объявление метода: перед «(» идёт тип, а не управляющая конструкция
            m3 = re.search(r"([A-Za-z_]\w*)\s*\(", stripped)
            if not m3:
                continue
            name = m3.group(1)
            head = stripped[:m3.start()].strip()
            if name in KEYWORDS or "=" in head or head.endswith("."):
                continue
            # голова должна выглядеть как «[модификаторы] тип возврата»
            if not re.fullmatch(r"[\w\s<>\[\],\.\?\(\)]*", head):
                continue
            words = [w for w in re.split(r"\s+", head) if w]
            if not words:
                continue
            out[cur].add(name)
            # тело метода начинается на следующей «{»; если фигурная скобка
            # на этой же строке — тело до парной «}»
            if stripped.rstrip().endswith("{"):
                depth = stripped.count("{") - stripped.count("}")
                if depth > 0:
                    body = (indent, depth)
            elif stripped.count("{") > 0 and stripped.count("{") == stripped.count("}"):
                pass        # однострочный метод `void F() { … }`: тело уже закрыто
            else:
                body = (indent, 0)

    return out


def check_typed_member_access(files, problems):
    """Обращение к полю/методу, которого нет у типа проекта.

    Проверяем только переменные с известным типом из объявления в том же
    методе. Именно так пропускалась ошибка `ctl.yawAxis` после удаления поля.
    """
    types = type_members(files)
    known = set(types)
    inherited = {
        "transform", "gameObject", "name", "tag", "enabled", "position", "rotation",
        "localPosition", "localRotation", "localScale", "childCount", "parent", "root",
        "activeSelf", "activeInHierarchy", "hideFlags", "GetComponent",
        "GetComponents", "GetComponentInChildren", "GetComponentInParent",
        "GetComponentsInChildren", "AddComponent", "GetChild", "SetParent", "Find",
        "CompareTag", "SendMessage", "StartCoroutine", "StopCoroutine", "Invoke",
        "ToString", "GetType", "GetHashCode", "Equals", "Destroy", "Instantiate",
        "SetActive", "OnDrawGizmos", "localToWorldMatrix", "worldToLocalMatrix",
    }

    for path in files:
        code = strip_code(open(path, encoding="utf-8-sig").read())
        for _name, first_line, body in method_bodies(code):
            vartypes = {}
            for line in body:
                # var ctl = go.GetComponent<T>() / AddComponent<T>() / Find…<T>()
                found = list(re.finditer(
                    r"\bvar\s+(\w+)\s*=\s*.*?(?:Add|Get)Component(?:InChildren|InParent|s)?"
                    r"<([A-Z]\w*)>", line))
                if found:
                    var, tname = found[-1].group(1), found[-1].group(2)
                    if tname in known:
                        vartypes[var] = tname
                    continue
                # foreach (var ctl in x.GetComponentsInChildren<T>(true))
                # var x = ParkFind.First<T>() / ParkFind.All<T>()[0]
                m = re.search(r"\bvar\s+(\w+)\s*=\s*ParkFind\.(?:First|All)"
                              r"<([A-Z]\w*)>", line)
                if m and m.group(2) in known:
                    vartypes[m.group(1)] = m.group(2)
                    continue
                m = re.search(r"\bforeach\s*\(\s*(?:var\s+)?([A-Z]\w*)?\s*"
                              r"(\w+)\s+in\s+.*?<([A-Z]\w*)>", line)
                if m and m.group(3) in known:
                    vartypes[m.group(2)] = m.group(3)
                    continue
                m = re.search(r"\bforeach\s*\(\s*([A-Z]\w*)\s+(\w+)\s+in\b", line)
                if m and m.group(1) in known:
                    vartypes[m.group(2)] = m.group(1)
                    continue
                m = re.search(r"\bvar\s+(\w+)\s*=\s*(?:new\s+)?([A-Z]\w*)(?![.<])\b", line)
                if m and m.group(2) in known:
                    vartypes[m.group(1)] = m.group(2)
                    continue
                m = re.match(r"\s*(?:public |private |protected |internal )?"
                             r"([A-Z]\w*)\s+(\w+)\s*[;=]", line)
                if m and m.group(1) in known:
                    vartypes[m.group(2)] = m.group(1)
            if not vartypes:
                continue
            for idx, line in enumerate(body):
                for var, tname in vartypes.items():
                    for m in re.finditer(
                            r"(?<![\w.])" + re.escape(var) + r"\.([A-Za-z_]\w*)", line):
                        prop = m.group(1)
                        if prop in types[tname] or prop in inherited:
                            continue
                        problems.append((path,
                            f"строка {first_line + idx}: {var}.{prop} — "
                            f"у типа {tname} нет такого члена"))


def check_all_member_access(files, problems):
    """Любое `X.член` для X известного типа проекта — член должен существовать.

    Предыдущая проверка смотрела только локальные переменные внутри метода,
    из-за чего `ctl.windFactor` (поле удалено) и `park.turbinePrefabs`
    проходили незамеченными. Здесь тип выводится для всех: полей класса,
    локальных переменных, параметров, цепочек GetComponent<T>().
    """
    types = type_members(files)
    known = set(types)
    # что приходит из Unity по наследству: MonoBehaviour/Component/Object
    inherited = {
        "transform", "gameObject", "name", "tag", "enabled", "hideFlags",
        "position", "rotation", "localPosition", "localRotation", "localScale",
        "childCount", "parent", "root", "activeSelf", "activeInHierarchy",
        "isActiveAndEnabled", "GetComponent", "GetComponents",
        "GetComponentInChildren", "GetComponentInParent", "GetComponentsInChildren",
        "GetComponentsInParent", "TryGetComponent", "AddComponent", "GetChild",
        "SetParent", "Find", "CompareTag", "SendMessage", "SendMessageUpwards",
        "BroadcastMessage", "StartCoroutine", "StopCoroutine", "StopAllCoroutines",
        "Invoke", "InvokeRepeating", "CancelInvoke", "IsInvoking", "ToString",
        "GetType", "GetHashCode", "Equals", "GetInstanceID", "DontDestroyOnLoad",
        "Destroy", "DestroyImmediate", "Instantiate", "SetActive", "OnDrawGizmos",
        "localToWorldMatrix", "worldToLocalMatrix", "up", "right", "forward",
        "magnitude", "sqrMagnitude", "normalized", "zero", "one", "x", "y", "z",
        "w", "Count", "Length", "Clear", "Add", "Remove", "Contains", "IndexOf",
        "GetEnumerator", "ToArray", "ToList", "ForEach", "Keys", "Values",
        "Item", "capacity", "mesh", "sharedMesh", "sharedMaterial", "sharedMaterials",
        "materials", "material", "bounds", "center", "size", "extents",
        "shadowCastingMode", "receiveShadows", "lightProbeUsage", "texture",
        "SetTexture", "SetColor", "SetFloat", "SetVector", "HasProperty", "color",
        "mainTexture", "isPlaying", "time", "deltaTime", "frameCount", "eulerAngles",
        "AngleAxis", "Euler", "LookRotation", "FromToRotation", "RotateTowards",
        "delta", "intensity", "current", "keyCode", "Value", "Key", "strings",
    }

    # 1) типы полей/свойств проекта по имени члена
    for path in files:
        code = strip_code(open(path, encoding="utf-8-sig").read())
        # объявления полей класса: тип + имя
        field_types = {}
        for m in re.finditer(r"^\s*(?:public|private|protected|internal|static|"
                             r"readonly|const|\s)+([A-Z]\w*)\s+(\w+)\s*[;=]",
                             code, re.M):
            if m.group(1) in known:
                field_types[m.group(2)] = m.group(1)

        for name, first_line, body in method_bodies(code):
            vartypes = dict(field_types)
            # параметры метода: (T name)
            head = code.split("\n")[first_line - 2] if first_line >= 2 else ""
            for m in re.finditer(r"([A-Z]\w*)\s+(\w+)\s*[,)]", head):
                if m.group(1) in known:
                    vartypes[m.group(2)] = m.group(1)
            for line in body:
                # переменная из нашего хелпера: var x = ParkFind.First<T>()
                # ParkFind возвращает чужой тип (Light, TrailGrass — из Unity
                # или проекта), поэтому «известность в проекте» не требуется:
                # для неизвестного типа проверка просто ничего не найдёт.
                for m in re.finditer(r"\b(?:var|([A-Z]\w*))\s+(\w+)\s*=\s*"
                                     r"ParkFind\.(?:First|All)<([A-Z]\w*)>", line):
                    vartypes[m.group(2)] = m.group(3)
                for m in re.finditer(r"\b(?:var|([A-Z]\w*))\s+(\w+)\s*=\s*.*?"
                                     r"(?:Add|Get)Component(?:InChildren|InParent|s)?"
                                     r"<([A-Z]\w*)>", line):
                    if m.group(3) in known:
                        vartypes[m.group(2)] = m.group(3)
                for m in re.finditer(r"\bvar\s+(\w+)\s*=\s*(?:new\s+)?([A-Z]\w*)(?![.<])\b", line):
                    if m.group(2) in known:
                        vartypes[m.group(1)] = m.group(2)
                for m in re.finditer(r"\bforeach\s*\(\s*(?:var\s+)?(?:([A-Z]\w*))?\s*"
                                     r"(\w+)\s+in\s+.*?<([A-Z]\w*)>", line):
                    if m.group(3) in known:
                        vartypes[m.group(2)] = m.group(3)
                for m in re.finditer(r"\bforeach\s*\(\s*([A-Z]\w*)\s+(\w+)\s+in\b", line):
                    if m.group(1) in known:
                        vartypes[m.group(2)] = m.group(1)

            for idx, line in enumerate(body):
                for var, tname in vartypes.items():
                    # тип из Unity (Light, Camera…): его членов мы не знаем,
                    # поэтому проверять нечем — не выдаём ложных тревог
                    if tname not in known:
                        continue
                    for m in re.finditer(r"(?<![\w.])" + re.escape(var) +
                                         r"\s*\.\s*([A-Za-z_]\w*)", line):
                        prop = m.group(1)
                        if prop in types.get(tname, ()) or prop in inherited:
                            continue
                        # статический вызов: ParkGround.RoadMask(...) — самый
                        # частый способ ошибиться (метод удалили из утилиты)
                        hint = ""
                        if re.search(re.escape(var) + r"\s*\.\s*" +
                                     re.escape(prop) + r"\s*\(", line):
                            hint = f" — при вызове {var}.{prop}(…)"
                        problems.append((path,
                            f"строка {first_line + idx}: {var}.{prop} — "
                            f"у типа {tname} нет такого члена{hint}"))


def check_unknown_variables(files, problems):
    """`X.метод` где X — имя класса проекта, но у класса нет такого члена.

    Так ловится путаница «ParkFind.First<T>() превратился в ParkFind.что-то»:
    если имя совпадает с классом, оно регистрочувствительно, и все его члены
    известны — значит промах виден сразу.
    """
    types = type_members(files)
    for path in files:
        code = strip_code(open(path, encoding="utf-8-sig").read())
        for no, line in enumerate(code.split("\n"), 1):
            for m in re.finditer(r"(?<![\w.])([A-Z]\w*)\.([A-Za-z_]\w*)", line):
                cls, member = m.group(1), m.group(2)
                if cls not in types:
                    continue
                if member in types[cls]:
                    continue
                # статические члены Unity/BCL не перечислены — пропускаем,
                # если класс объявлен не в проекте (его тут нет в types)
                problems.append((path, f"строка {no}: {cls}.{member} — "
                                       f"у класса {cls} нет такого члена"))


def check_string_literals(path, src, problems):
    """CS1039/CS1003: обычная строка не закрыта на своей строке.

    Реальный случай: в Debug.Log попал настоящий перевод строки —

        Debug.Log($"... дороги {x}
    " +                               // <- лишняя кавычка на новой строке
                  $"      разница ...");

    Компилятор: «Syntax error, value expected» и ВЕСЬ проект не собирается
    (в Unity пропадают меню и трава). Проверка на баланс скобок такое не
    видит: кавычка со следующей строки формально «закрывает» строку, и
    скобки сходятся. Поэтому смотрим на строки отдельно.

    Многострочными законно бывают только verbatim (@"...") и raw-строки
    (тройные кавычки).
    """
    # Шаг 1. Гасим литералы, которые ЗАКОННО бывают многострочными:
    #   @"..." (verbatim, с "" как экранированной кавычкой), $@"...", @$"..."
    #   и raw-строки из трёх и более кавычек. Иначе продолжение verbatim-строки
    #   на следующей строке выглядит как незакрытая обычная строка.
    # Переводы строк сохраняем — нумерация должна остаться прежней.
    def blank(text):
        res = []
        i, n = 0, len(text)
        while i < n:
            # verbatim: @"..." или $@"..." / @$"..."
            if text[i] == "@" and i + 1 < n and text[i + 1] == '"':
                res.append("  ")
                i += 2
                while i < n:
                    if text[i] == '"':
                        if i + 1 < n and text[i + 1] == '"':
                            res.append("  ")
                            i += 2
                            continue
                        res.append(" ")
                        i += 1
                        break
                    res.append("\n" if text[i] == "\n" else " ")
                    i += 1
                continue
            # raw-строка: три и более кавычек подряд
            if text.startswith('"""', i):
                run = 0
                while i + run < n and text[i + run] == '"':
                    run += 1
                fence = '"' * run
                res.append(" " * run)
                i += run
                while i < n:
                    if text.startswith(fence, i):
                        res.append(" " * run)
                        i += run
                        break
                    res.append("\n" if text[i] == "\n" else " ")
                    i += 1
                continue
            res.append(text[i])
            i += 1
        return "".join(res)

    masked = blank(src)

    # Шаг 2. Построчный проход по остатку: обычная строка должна закрыться
    # на своей строке. Продолжение через «\» в конце строки законно.
    # Явный автомат: внутри строки символ ' — это просто символ (в наших
    # строках бывают апострофы: registry-ключи, словари транслитерации).
    lines = masked.split("\n")
    raw_lines = src.split("\n")
    for no, line in enumerate(lines, 1):
        i, n = 0, len(line)
        in_str = False
        opened_at = -1
        while i < n:
            c = line[i]
            if in_str:
                if c == "\\":              # экранирование: \" не закрывает
                    i += 2
                    continue
                if c == '"':
                    in_str = False
                i += 1
                continue
            # --- вне строки ---
            if c == "/" and i + 1 < n and line[i + 1] in "/*":
                break                       # комментарий до конца строки
            if c == "'":                    # символьный литерал: 'a' '\n'
                i += 1
                while i < n:
                    if line[i] == "\\":
                        i += 2
                        continue
                    if line[i] == "'":
                        i += 1
                        break
                    i += 1
                continue
            if c == '"':
                in_str = True
                opened_at = i
            i += 1
        if not in_str:
            continue
        if line.rstrip().endswith("\\"):
            continue                        # законное продолжение строки
        problems.append((path,
            f"строка {no}: строковый литерал не закрыт на этой строке "
            f"(CS1039/CS1003) — проверьте кавычки: "
            f"«{raw_lines[no - 1].strip()[:60]}»"))


def _class_bodies(files):
    """Текст тела каждого класса проекта: имя -> склеенный исходник тела.

    Нужен проверке статических вызовов. type_members() для этого не годится:
    он не видит generic-методы (ParkFind.First<T>) и вложенные типы
    (WtgManifest.MaterialInfo), поэтому давал 35 ложных тревог на ровном месте.
    Поиск имени в ТЕКСТЕ тела лишён этой слепоты: если имя где-то объявлено
    внутри класса, ложной тревоги не будет, а реально удалённый метод
    (ParkGround.RoadMask) в тексте не найдётся.
    """
    bodies = {}
    for path in files:
        code = strip_code(open(path, encoding="utf-8-sig").read())
        for m in re.finditer(r"\b(?:class|struct)\s+(\w+)", code):
            # находим открывающую скобку тела
            brace = code.find("{", m.end())
            if brace < 0:
                continue
            depth, i = 0, brace
            while i < len(code):
                if code[i] == "{":
                    depth += 1
                elif code[i] == "}":
                    depth -= 1
                    if depth == 0:
                        break
                i += 1
            body = code[brace:i]
            bodies[m.group(1)] = bodies.get(m.group(1), "") + "\n" + body
    return bodies


def check_static_class_members(files, problems):
    """Вызов ParkGround.RoadMask(...): класс проекта есть, а члена нет.

    Реальный провал: при переписывании ParkGround.cs из файла исчез метод
    RoadMask, а GrassInstancer его вызывал. Линтер молчал, и Unity выдала
    CS0117 — по одной ошибке на круг.
    """
    bodies = _class_bodies(files)
    for path in files:
        code = strip_code(open(path, encoding="utf-8-sig").read())
        for no, line in enumerate(code.split("\n"), 1):
            for m in re.finditer(r"(?<![\w.])([A-Z]\w*)\s*\.\s*([A-Za-z_]\w*)",
                                 line):
                cls, member = m.group(1), m.group(2)
                body = bodies.get(cls)
                if body is None:
                    continue            # не наш класс (Unity/BCL)
                if member in KEYWORDS or member in IGNORE:
                    continue
                if re.search(r"\b" + re.escape(member) + r"\b", body):
                    continue            # такой член в классе есть
                problems.append((path,
                    f"строка {no}: {cls}.{member} — у класса {cls} нет такого "
                    f"члена (CS0117)"))


def check_keyword_fields(files, problems):
    for path in files:
        for no, line in enumerate(open(path, encoding="utf-8-sig"), 1):
            m = re.match(r"\s*(?:public|private|protected|internal)\s+"
                         r"[\w<>\[\]\.]+\s+(\w+)\s*[;=]", line)
            if m and m.group(1) in KEYWORDS:
                problems.append((path,
                    f"строка {no}: поле «{m.group(1)}» — ключевое слово C#"))


# Сигнатуры Unity, на которых легко промахнуться: имя метода -> что он ждёт
SIGNATURES = {
    # Unity 6: CalculateFrustumPlanes принимает Span<Plane>, а не List<Plane>
    "CalculateFrustumPlanes": ("Plane[]", "Span<Plane>",
        "передать массив Plane[] (Unity 6 принимает Span<Plane>, List не годится)"),
}


def check_unity_signatures(files, problems):
    """CS1503: передали List туда, где Unity ждёт Span/массив.

    Реальный случай: GeometryUtility.CalculateFrustumPlanes(m, _planes),
    где _planes был List<Plane> — Unity 6 ответила
    «cannot convert from List<Plane> to Span<Plane>». Линтер этого не видел.
    """
    for path in files:
        code = strip_code(open(path, encoding="utf-8-sig").read())
        # карта: переменная -> объявленный тип (List<Plane> _planes)
        types = {}
        for m in re.finditer(r"\b(?:List|HashSet)<\s*([A-Z]\w*)\s*>\s+(\w+)\s*[;=]", code):
            types[m.group(2)] = "List"
        for name, (want, what, hint) in SIGNATURES.items():
            for m in re.finditer(re.escape(name) + r"\s*\(", code):
                end = code.find(")", m.end())
                if end < 0:
                    continue
                args = code[m.end():end]
                for var, kind in types.items():
                    if kind == "List" and re.search(r"\b" + re.escape(var) + r"\b", args):
                        line = code[:m.start()].count("\n") + 1
                        problems.append((path,
                            f"строка {line}: {name}(… {var}) — {hint}"))


def check_missing_types(files, problems):
    """CS0246: используется тип, которого нет ни в проекте, ни в Unity.

    Так всплыл реальный случай: вместе с удалённым TrailGrass.cs пропал
    объявленный в нём `TerrainField`, и Unity отказалась компилировать
    весь проект. Ловим объявления `new Имя`, `Имя поле;` и `<Имя>` в коде
    и сверяем с известными типами проекта + списком типов Unity.
    """
    known = set(type_members(files))
    # то, что приходит из Unity/BCL и наших шейдеров — не проверяем
    external = set("""Object Component MonoBehaviour ScriptableObject Behaviour Transform
    GameObject Camera Light Mesh Material Shader Texture2D Texture RenderTexture
    Collider MeshCollider BoxCollider CharacterController Rigidbody Bounds Plane
    Vector2 Vector3 Vector4 Quaternion Color Rect Mathf Time Debug Input KeyCode
    Application Screen Cursor Random Physics RaycastHit Ray LayerMask
    RenderParams GraphicsBuffer Graphics GraphicsSettings RenderPipelineAsset
    MaterialPropertyBlock ShadowCastingMode LightProbeUsage RenderTextureFormat
    RenderMode Canvas RawImage RectTransform GUIStyle GUIContent GUI GUISkin
    RectOffset TextAnchor HideFlags Space FogMode LightType LightShadows
    SerializedObject SerializedProperty AssetDatabase AssetImporter TextureImporter
    ModelImporter PlayerSettings EditorUtility EditorApplication SessionState
    EditorSceneManager SceneManager Scene PrefabUtility Selection JsonUtility
    Directory File Path DirectoryInfo Exception String StringBuilder List
    Dictionary HashSet Array Enumerable Enumerable Guid DateTime Convert
    Terrain TerrainData Generate Vector2Int Vector3Int Color32 Gradient
    AnimationCurve Keyframe WaitForEndOfFrame Coroutine YieldInstruction
    MonoBehaviour Gizmos GeometryUtility Renderer MeshRenderer MeshFilter
    MeshFilter TrailRenderer LineRenderer ParticleSystem ComputeBuffer
    ShaderProperty Attribute TooltipAttribute HeaderAttribute RangeAttribute
    SerializeField SpaceAttribute Serializable ContextMenu DisallowMultipleComponent
    RequireComponent DefaultExecutionOrder ExecuteAlways RuntimeInitializeOnLoadMethod
    InitializeOnLoad InitializeOnLoadMethod MenuItem Editor SceneAsset
    TextAsset Font CharacterInfo Debug ParticleSystemRenderer MinMaxCurve
    MinMaxGradient MainModule EmissionModule ShapeModule SizeOverLifetimeModule
    ColorOverLifetimeModule EmitParams Particle ParticleSystemRenderMode
    ParticleSystemSortMode ParticleSystemCurveMode GradientColorKey GradientAlphaKey;""".replace(";", "").split())
    # имена, которые вообще не типы (методы, свойства Unity)
    skip = {"Assert", "Math", "System", "Unity", "UnityEngine", "UnityEditor",
            "WindTurbinePark", "EditorTools", "Struct", "Grid", "Frustum"}

    for path in files:
        code = strip_code(open(path, encoding="utf-8-sig").read())
        def report(m, t):
            if t in known or t in external or t in skip:
                return
            line = code[:m.start()].count("\n") + 1
            problems.append((path, f"строка {line}: тип «{t}» не найден "
                                   f"(CS0246) — объявлен в удалённом файле?"))

        # 1) создание объекта: new T(...)
        for m in re.finditer(r"\bnew\s+([A-Z]\w*)\s*[({\[]", code):
            report(m, m.group(1))

        # 2) поле класса: public T имя;
        for m in re.finditer(
                r"^\s*(?:public|private|protected|internal)\s+(?:static\s+)?"
                r"([A-Z]\w*)\s+(\w+)\s*[;=]", code, re.M):
            report(m, m.group(1))


def check_duplicate_attributes(files, problems):
    """CS0579: два одинаковых атрибута подряд на одном объявлении.

    Так реально случилось: при переписывании TrailGrass.cs осталось два
    `[ExecuteAlways]` подряд, и Unity отказалась компилировать ВЕСЬ проект —
    исчезло меню Tools, а выглядело это как «ничего не установилось».
    Ошибка стоит одного взгляда, но ищется глазами плохо.
    """
    for path in files:
        lines = open(path, encoding="utf-8-sig").read().split("\n")
        prev = None
        for no, line in enumerate(lines, 1):
            t = line.strip()
            if not t.startswith("["):
                if t and not t.startswith("//"):
                    prev = None
                continue
            if t == prev:
                problems.append((path, f"строка {no}: атрибут {t} повторён "
                                       f"подряд — это CS0579 (дубликат)"))
            prev = t

        # ещё один способ наступить: [MenuItem("A/B")] с одинаковым путём
        menus = re.findall(r'\[MenuItem\("([^"]+)"', open(
            path, encoding="utf-8-sig").read())
        for name in set(menus):
            if menus.count(name) > 1:
                problems.append((path, f"пункт меню «{name}» объявлен "
                                       f"{menus.count(name)} раза"))


def check_shaders(problems):
    """Каждая переменная ветки .shader должна быть объявлена в ЭТОЙ же ветке.

    Именно такая ошибка была в GrassTuft.shader: `_GrassSwayAmount`
    использовался в ветке Built-in, а объявлен только в URP — Unity писала
    «undeclared identifier» и шейдер не компилировался.
    """
    builtin_names = {
        "_MainTex_ST", "_WorldSpaceLightPos0", "_LightColor0", "_Time",
        "_WorldSpaceCameraPos", "_ProjectionParams", "_ScreenParams",
        "_ScaledScreenParams", "_ZBufferParams", "_ScreenSize", "_SinTime",
        "_CosTime", "_LightPosition0", "_LightColor", "_GrassWind",
        # _GrassWind/_GrassWindTime публикует WindSystem (Shader.SetGlobal*),
        # _PlayerPos — GrassInstancer и GrassCarpet (ковёр дальней травы читает
        # его как глобальный). Объявлять их в шейдере нельзя: те же имена уже
        # приходят из C#, второе объявление — двойное определение.
        "_PlayerPos",
        "_GrassWindTime", "_MainTex", "_Color", "_Cutoff", "_Glossiness",
        "_Metallic", "_BaseMap", "_BaseColor", "_ScreenSpaceCameraPos",
    }
    for path in sorted(glob.glob(os.path.join(REPO, "Assets", "**", "*.shader"),
                                  recursive=True)):
        src = open(path, encoding="utf-8-sig").read()
        src_nc = re.sub(r"//[^\n]*", "", src)
        # объявленные имена: float4 x; half3 y; sampler2D z; TEXTURE2D(w);
        for open_tag, close_tag in (("HLSLPROGRAM", "ENDHLSL"),
                                    ("CGPROGRAM", "ENDCG")):
            pos = 0
            while True:
                a = src_nc.find(open_tag, pos)
                if a < 0:
                    break
                b = src_nc.find(close_tag, a)
                if b < 0:
                    break
                pos = b + len(close_tag)
                block = src_nc[a:b]
                declared = set(re.findall(
                    r"\b(?:float[234]?|half[234]?|fixed[234]?|int|uint|bool|"
                    r"min16float[234]?)\s+([_A-Za-z]\w*)\s*[;,=]", block))
                declared |= set(re.findall(r"TEXTURE2D\s*\(\s*(\w+)\s*\)", block))
                declared |= set(re.findall(r"SAMPLER\s*\(\s*(\w+)\s*\)", block))
                declared |= set(re.findall(r"sampler2D\s+(\w+)\s*[;,]", block))
                # GPU-инстансинг: StructuredBuffer<float4> _GrassMatrix;
                declared |= set(re.findall(
                    r"StructuredBuffer\s*<[^>]*>\s*([_A-Za-z]\w*)\s*;", block))
                declared |= set(re.findall(r"#define\s+(\w+)", block))
                # имена из #pragma multi_compile — это ключевые слова вариантов
                for mc in re.findall(r"#pragma\s+(?:multi_compile|shader_feature)\w*\s+([^\n]+)", block):
                    declared |= set(w for w in mc.split() if w != "_")
                # функции и параметры функций этой ветки — не переменные
                local = set(re.findall(r"\b(?:float[234]?|half[234]?|fixed[234]?|"
                                       r"float[234]x[234])\s+(\w+)\s*[,)]", block))
                local |= set(re.findall(r"\b(\w+)\s*=[^;]*;", block))
                params = set(re.findall(r"\w+\s+(\w+)\s*(?=[,)])", block))
                for name in sorted(set(re.findall(r"\b_[A-Za-z_]\w*\b", block))):
                    if name in declared or name in builtin_names:
                        continue
                    if name in local or name in params:
                        continue
                    if re.search(r"^\s*" + re.escape(name) + r"\s*\(", block, re.M):
                        continue
                    if name in ("_MainTex_ST",):
                        continue
                    problems.append((path,
                        f"ветка {open_tag}: «{name}» используется, но не объявлена "
                        f"в этой ветке — шейдер не скомпилируется"))


HLSL_TYPES = re.compile(r"^(?:float|half|fixed|int|uint|bool|min16float|"
                        r"float[234](?:x[234])?|half[234](?:x[234])?|"
                        r"fixed[234]|uint[234]|int[234])$")

HLSL_WORDS = set("""
    return else if for while do switch case break continue
    saturate distance length normalize smoothstep lerp clip sin cos frac dot mul
    tex2D tex2Dlod SAMPLE_TEXTURE2D TRANSFORM_TEX ComputeFogFactor MixFog
    TransformWorldToHClip UnityWorldToClipPos UnityObjectToClipPos GetMainLight
    SampleSH ShadeSH9 UNITY_TRANSFER_FOG UNITY_APPLY_FOG UNITY_FOG_COORDS
    sincos sqrt abs floor ceil pow min max step rsqrt
    UNITY_MATRIX_VP UNITY_MATRIX_M UNITY_MATRIX_V UNITY_MATRIX_P
    InitIndirectDrawArgs GetIndirectInstanceID GetCommandID
    o i v p d h t s c
    unity_ObjectToWorld unity_WorldToObject unity_MatrixVP
""".split())


def check_shader_locals(problems):
    """HLSL: "undeclared identifier world" - переменная используется, но её нет.

    Реальный случай: при правке затухания травы строку `float3 world = ...`
    случайно удалили, а `o.pos = ...(world)` осталось. Unity: "Shader error
    in 'WindTurbinePark/Grass': undeclared identifier 'world'" и трава не
    рисовалась вообще.
    """
    for path in sorted(glob.glob(os.path.join(REPO, "Assets", "**", "*.shader"),
                                 recursive=True)):
        src = re.sub(r"//[^\n]*", "", open(path, encoding="utf-8-sig").read())
        for open_tag, close_tag in (("HLSLPROGRAM", "ENDHLSL"),
                                    ("CGPROGRAM", "ENDCG")):
            pos = 0
            while True:
                a = src.find(open_tag, pos)
                if a < 0:
                    break
                b = src.find(close_tag, a)
                if b < 0:
                    break
                pos = b + len(close_tag)
                block = src[a:b]
                declared = set(re.findall(
                    r"\b(?:float[234]?|half[234]?|fixed[234]?|int|uint|bool|"
                    r"float[234]x[234]|sampler2D)\s+([a-zA-Z_]\w*)\s*[;=,)]",
                    block))
                declared |= set(re.findall(
                    r"[(,]\s*(?:float[234]?|half[234]?|fixed[234]?|int|uint)\s+"
                    r"([a-zA-Z_]\w*)", block))
                # SAMPLER(name) и объявления через запятую: float s, c;
                declared |= set(re.findall(r"SAMPLER\s*\(\s*(\w+)\s*\)", block))
                # имена структур: приведение к структуре «v2f o = (v2f)0;» — обычный HLSL, это не переменная
                declared |= set(re.findall(r"\bstruct\s+([A-Za-z_]\w*)", block))
                for decl in re.findall(
                        r"\b(?:float[234]?|half[234]?|int|uint)\s+([^;()]+);", block):
                    for part in decl.split(","):
                        nm = part.strip().split("=")[0].strip()
                        if re.fullmatch(r"[a-zA-Z_]\w*", nm):
                            declared.add(nm)
                suspects = []
                # 1) аргумент вызова: f(x), f(a, b)
                for m in re.finditer(r"[(,]\s*([a-z][A-Za-z0-9_]*)\s*[,)]", block):
                    suspects.append((m.group(1), m.start()))
                # 2) правая часть присваивания: x = y; (та же ошибка, но
                #    «undeclared identifier» приходит из присваивания, а не
                #    только из аргумента — проверено подсадкой ошибки)
                for m in re.finditer(r"=\s*([a-z][A-Za-z0-9_]*)\s*[;]", block):
                    suspects.append((m.group(1), m.start()))
                # ВАЖНО: имя переменной цикла не должно называться pos —
                # раньше оно затирало pos внешнего while True, и линтер
                # уходил в бесконечный цикл на шейдерах.
                for name, at in suspects:
                    if len(name) == 1:
                        continue
                    if name in declared or name in HLSL_WORDS:
                        continue
                    # приведение типа: (float)3, (half2)x — это не переменная
                    if HLSL_TYPES.match(name):
                        continue
                    line = block[:at].count("\n") + 1
                    problems.append((path,
                        f"ветка {open_tag}, строка ~{line}: «{name}» используется, "
                        f"но не объявлена — шейдер не скомпилируется"))


# Функции из HLSL-библиотеки Unity (URP/Core), которые приходят в шейдер проекта
# по цепочке #include. Своя функция с таким же именем — ПОВТОРНОЕ ОПРЕДЕЛЕНИЕ
# и ошибка компиляции: шейдер не собирается, материал рисуется внутренним
# ErrorShader'ом Unity, то есть ярко-розовым, а геометрия пропадает.
#
# Реальный случай (v14e): в GrassTuft.shader появилась своя функция Desaturate,
# а URP объявляет real3 Desaturate(real3, real) в core/Color.hlsl, который
# приходит туда через Core.hlsl -> ShaderVariablesFunctions.hlsl ->
# Debug/DebuggingCommon.hlsl. Итог: трава не рисовалась вообще, под машиной
# висело розовое пятно, и по скриншоту причину не видно.
# Список собран по ShaderLibrary пакетов com.unity.render-pipelines.core и
# universal (164 файла). Свои функции в шейдерах проекта называем с префиксом.
UNITY_HLSL_FUNCS = set("""
Desaturate Saturate LinearToSRGB SRGBToLinear SRGBToLinearFloat
RotateAroundY RotateAroundAxis TransformObjectToWorld TransformWorldToObject
GetMainLight GetAdditionalLight GetShadowCoord SampleSH ShadeSH9
BlendNormalize BlendScreen BlendOverlay BlendSoftLight BlendHardLight
ComputeFogFactor MixFog TransformWorldToHClip TransformObjectToHClip
SafeNormalize ApplyDecalToSurfaceData EncodeBSDF Luminance Max3 Min3 Avg3
WhiteComplement PositivePow Pow4 Pow5 Pow22 Log2 Log10 FastSRGBLinearConversion
""".split())

SHADER_FUNC_DEF = re.compile(
    r"^\s*(?:half|float|real|fixed|void|uint|int|bool)[1-4]?"
    r"(?:x[1-4])?\s+([A-Za-z_]\w*)\s*\(", re.M)

# ВСТРОЕННЫЕ ГЛОБАЛЬНЫЕ ПЕРЕМЕННЫЕ Unity. Их НЕЛЬЗЯ объявлять у себя: они уже
# есть в Core.hlsl / UnityShaderVariables.cginc, и второе объявление — ошибка
# компиляции. Так в v15 упал туман: в MistCloud.shader было `float _Time;`,
# а шейдер молча стал магентой («слетевшие текстуры» на скриншоте).
# Проверялись только имена ФУНКЦИЙ, а переменные — нет. Теперь есть.
UNITY_HLSL_VARS = set("""
_Time _SinTime _CosTime _DeltaTime unity_DeltaTime _ProjectionParams
_ScreenParams _ZBufferParams unity_OrthoParams unity_CameraProjection
unity_CameraInvProjection unity_CameraWorldClipPlanes _WorldSpaceCameraPos
_WorldSpaceLightPos0 _LightColor0 _WorldSpaceLightPos1 _LightColor1
_TimeParameters _ScaledScreenParams _WorldSpaceCameraPos1
""".split())

SHADER_VAR_DEF = re.compile(
    r"^\s*(?:static\s+)?(?:const\s+)?"
    r"(?:half|float|real|fixed|double|int|uint|bool)[1-4]?(?:x[1-4])?"
    r"\s+([A-Za-z_]\w*)\s*(?:;|\[|,|:)",
    re.M)


def check_shader_name_clash(problems):
    """Своя функция шейдера с именем из HLSL-библиотеки Unity = не компилируется.

    Ловится ДО Unity: иначе пользователь видит только «трава пропала» и розовое
    пятно, а настоящая причина — строка «Shader error ... redefinition» в Console.
    """
    for path in sorted(glob.glob(os.path.join(REPO, "Assets", "**", "*.shader"),
                                 recursive=True)):
        src = re.sub(r"//[^\n]*", "", open(path, encoding="utf-8-sig").read())
        seen = set()
        for m in SHADER_FUNC_DEF.finditer(src):
            name = m.group(1)
            if name in ("vert", "frag", "main", "vertShadow", "fragShadow"):
                continue                     # так называются точки входа — это норма
            if name in seen:
                continue
            seen.add(name)
            if name in UNITY_HLSL_FUNCS:
                line = src[:m.start()].count("\n") + 1
                problems.append((path,
                    f"строка ~{line}: своя функция «{name}» совпадает с именем из "
                    f"HLSL-библиотеки Unity — будет повторное определение, шейдер "
                    f"не скомпилируется (переименуйте, например в Grass{name})"))


def check_shader_var_clash(problems):
    """Своя переменная с именем встроенной глобальной переменной Unity.

    В v15 из-за `float _Time;` в MistCloud.shader туман рисовался магентой:
    шейдер не компилировался, материал уходил в Hidden/InternalErrorShader.
    Имена функций проверялись, а переменные — нет.
    """
    for path in sorted(glob.glob(os.path.join(REPO, "Assets", "**", "*.shader"),
                                 recursive=True)):
        raw = open(path, encoding="utf-8-sig").read()
        src = re.sub(r"//[^\n]*", "", raw)
        seen = set()
        for m in SHADER_VAR_DEF.finditer(src):
            name = m.group(1)
            if name in seen or name not in UNITY_HLSL_VARS:
                continue
            seen.add(name)
            line = src[:m.start()].count("\n") + 1
            problems.append((path,
                f"строка ~{line}: своя переменная «{name}» совпадает со встроенной "
                f"глобальной переменной Unity — повторное объявление, шейдер не "
                f"скомпилируется и станет магентой (переименуйте, например в _{name}_ "
                f"или Mist{name})"))


def main():
    files = read_files()
    problems = []
    for path in files:
        raw = open(path, encoding="utf-8-sig").read()
        code = strip_code(raw)
        check_balance(path, code, problems)
        check_use_before_decl(path, code, problems)
        check_string_literals(path, raw, problems)
    # check_cross_class больше не вызывается: он ловил любое слово, похожее на
    # имя члена другого класса, и ругался на одноимённые ПАРАМЕТРЫ
    # (RoadMask(… List<Vector2[]> roads …) — «roads без префикса класса»).
    # Его задачу точнее решают check_all_member_access и
    # check_static_class_members: настоящий промах RoadMask был именно там.
    check_keyword_fields(files, problems)
    check_duplicate_attributes(files, problems)
    check_missing_types(files, problems)
    check_unity_signatures(files, problems)
    check_runtime_uses_editor_types(files, problems)
    check_all_member_access(files, problems)
    check_static_class_members(files, problems)
    check_shaders(problems)
    check_shader_locals(problems)
    check_shader_name_clash(problems)
    check_shader_var_clash(problems)

    seen, uniq = set(), []
    for p in problems:
        if p not in seen:
            seen.add(p)
            uniq.append(p)
    problems = uniq
    rel = [p.replace(REPO + os.sep, "") for p in files]
    print(f"csharp_lint: файлов {len(files)}")
    if not problems:
        print("  проблем не найдено")
        return 0
    for path, msg in problems:
        print(f"  {path.replace(REPO + os.sep, '')}: {msg}")
    print(f"  всего: {len(problems)}")
    return 1


if __name__ == "__main__":
    sys.exit(main())
