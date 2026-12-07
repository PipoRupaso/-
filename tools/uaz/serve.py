#!/usr/bin/env python3
"""
serve.py — витрина «буханки»: 3D-просмотр в браузере, рендеры со всех сторон и
скачивание файлов. Только стандартная библиотека Python 3.8+.

    python3 tools/uaz/serve.py              # http://0.0.0.0:8080/
    python3 tools/uaz/serve.py --port 9000

Что отдаётся (корень репозитория НЕ публикуется — в нём .git):
    /                 страница tools/uaz/viewer/index.html (+ js/viewer.js)
    /model/...        Assets/WindTurbinePark/Vehicles/UAZ_Bukhanka   (DAE, текстуры, manifest)
    /renders/...      docs/preview/uaz                               (PNG-рендеры)
    /download/...     те же файлы как вложения + два zip-архива, собираются на лету

Если нет viewer/js/viewer.js (3D-просмотр):
    cd tools/uaz/viewer && npm install && npm run build
Страница, рендеры и скачивание работают и без него.
"""
from __future__ import annotations

import argparse
import io
import os
import sys
import time
import traceback
import zipfile
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import unquote, urlsplit
import json

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.abspath(os.path.join(HERE, "..", ".."))
VIEWER = os.path.join(HERE, "viewer")
MODEL = os.path.join(REPO, "Assets", "WindTurbinePark", "Vehicles", "UAZ_Bukhanka")
RENDERS = os.path.join(REPO, "docs", "preview", "uaz")
ARC_MODEL = "Assets/WindTurbinePark/Vehicles/UAZ_Bukhanka"   # путь внутри Unity-архива

ZIP_UNITY = "UAZ_Bukhanka_unity.zip"
ZIP_RENDERS = "UAZ_Bukhanka_renders.zip"

TYPES = {
    ".html": "text/html; charset=utf-8",
    ".js": "text/javascript; charset=utf-8",
    ".json": "application/json; charset=utf-8",
    ".dae": "model/vnd.collada+xml",
    ".png": "image/png",
    ".zip": "application/zip",
    ".txt": "text/plain; charset=utf-8",
}

# что публикуем; всё остальное недоступно
ROOTS = (
    ("model/", MODEL),
    ("renders/", RENDERS),
    ("js/", os.path.join(VIEWER, "js")),
)

GALLERY = (
    ("Обзор", (("all_sides", "Все виды сразу", True),)),
    ("Со всех сторон", (
        ("front", "Спереди"), ("rear", "Сзади"),
        ("left", "Слева (левый борт, +X)"), ("right", "Справа"),
        ("front_left", "Спереди-слева"), ("front_right", "Спереди-справа"),
        ("rear_left", "Сзади-слева"), ("rear_right", "Сзади-справа"),
        ("top", "Сверху"), ("low", "Снизу-сбоку"),
    )),
    ("Детали крупно", (
        ("detail_wheel", "Колесо"), ("detail_front", "Нос"),
        ("detail_rear", "Корма"), ("detail_door", "Дверь кабины"),
        ("details", "Все детали одним листом", True),
    )),
    ("Салон (виды из глаз водителя и с заднего сиденья)", (
        ("cab_front", "Вперёд: торпедо и лобовое"), ("cab_wheel", "Руль и приборы"),
        ("cab_left", "Налево: дверь водителя"), ("cab_right", "Направо: пассажир"),
        ("cab_back", "Назад: сиденья и задние окна"), ("cab_floor", "Вниз: пол и педали"),
        ("rear_seat", "С заднего дивана вперёд"), ("rear_door", "Назад: задние створки"),
    )),
    ("Дверь открыта: виден салон", (
        ("door_open", "Снаружи"), ("door_open_in", "Ближе, в салон"),
    )),
    ("Текстуры", (("textures", "Лист текстур", True),)),
)

README_UNITY = """«Буханка» УАЗ-452 — модель для Unity (стиль PS1)
===============================================

Распаковать в КОРЕНЬ проекта Unity (рядом с Assets и ProjectSettings): появится
Assets/WindTurbinePark/Vehicles/UAZ_Bukhanka/. Файлы .meta Unity создаст сам.

В архиве
  Models/UAZ_Bukhanka.dae   модель: {nodes}, {tris}
  Textures/uaz_*.png        {tex} (32 уровня цвета, дизеринг Байера 4x4)
  manifest.json             узлы, колёса, соответствие «материал -> текстура»

Система координат: 1 unit = 1 м, Y вверх, нос машины — +Z, левый (водительский)
борт — +X. Колёса намеренно крупнее настоящих: R 0,46 м (у оригинала ~0,38 м),
оси на z = +/-1,15 м, колея 1,60 м; pivot колёс (wheel_FL/FR/RL/RR) — в центре колеса.

Сделать руками после импорта
  * у всех uaz_*.png: Filter Mode = Point, Compression = None — иначе «пиксельный»
    вид пропадёт. Правила импорта из Editor/WtgTools.cs действуют только на
    Assets/WindTurbinePark/Textures, на эту папку — нет.

Что проверено
  Модель собрана и показана программным растеризатором и Three.js (ColladaLoader);
  в самом Unity её не открывали.

Пересборка: python3 tools/uaz/build.py (в репозитории).
"""


# --------------------------------------------------------------------------
#  Файлы
# --------------------------------------------------------------------------
def safe_join(base: str, rel: str):
    """Путь к файлу внутри base или None (защита от ../ и ссылок наружу)."""
    full = os.path.realpath(os.path.join(base, rel))
    root = os.path.realpath(base)
    if full != root and not full.startswith(root + os.sep):
        return None
    return full if os.path.isfile(full) else None


def resolve(rel: str):
    for prefix, base in ROOTS:
        if rel.startswith(prefix):
            return safe_join(base, rel[len(prefix):])
    return None


def walk_files(base: str):
    """[(относительный posix-путь, полный путь)] всех файлов под base, по алфавиту."""
    out = []
    for root, dirs, files in os.walk(base):
        dirs.sort()
        for f in sorted(files):
            full = os.path.join(root, f)
            out.append((os.path.relpath(full, base).replace(os.sep, "/"), full))
    return out


def load_manifest() -> dict:
    try:
        with open(os.path.join(MODEL, "manifest.json"), encoding="utf-8") as f:
            return json.load(f)
    except (OSError, ValueError):
        return {}


def human(n: int) -> str:
    if n >= 1 << 20:
        return f"{n / (1 << 20):.1f}".replace(".", ",") + " МБ"
    return f"{max(1, round(n / 1024))} КБ"


def esc(s) -> str:
    return (str(s).replace("&", "&amp;").replace("<", "&lt;")
            .replace(">", "&gt;").replace('"', "&quot;"))


# --------------------------------------------------------------------------
#  Архивы (собираются на лету, кэш — пока файлы не менялись)
# --------------------------------------------------------------------------
_zip_cache: dict = {}


def _zip(key: str, entries, extra=()):
    sig = (tuple((a, os.path.getmtime(p), os.path.getsize(p)) for a, p in entries),
           tuple((a, len(b)) for a, b in extra))
    hit = _zip_cache.get(key)
    if hit and hit[0] == sig:
        return hit[1]
    buf = io.BytesIO()
    with zipfile.ZipFile(buf, "w", zipfile.ZIP_DEFLATED, compresslevel=6) as z:
        for arc, path in entries:
            z.write(path, arc)
        for arc, data in extra:
            z.writestr(arc, data)
    data = buf.getvalue()
    _zip_cache[key] = (sig, data)
    return data


def unity_entries():
    return [(f"{ARC_MODEL}/{rel}", full) for rel, full in walk_files(MODEL)]


def render_entries():
    return [(f"renders/{rel}", full) for rel, full in walk_files(RENDERS)]


def zip_unity() -> bytes:
    man = load_manifest()
    text = README_UNITY.format(
        nodes=plural(len(man.get("nodes", [])), ("узел", "узла", "узлов")),
        tris=plural(man.get("triangles", 0), ("треугольник", "треугольника", "треугольников")),
        tex=plural(len(man.get("textures", [])), ("текстура", "текстуры", "текстур")))
    return _zip("unity", unity_entries(), [(f"{ARC_MODEL}/ПРОЧТИ-МЕНЯ.txt", text.encode("utf-8"))])


def zip_renders() -> bytes:
    return _zip("renders", render_entries())


# --------------------------------------------------------------------------
#  Страница
# --------------------------------------------------------------------------
def plural(n: int, forms) -> str:
    """Русское склонение: plural(22, ("текстура", "текстуры", "текстур")) -> «22 текстуры»."""
    a, b = abs(n) % 100, abs(n) % 10
    f = forms[2] if 11 <= a <= 14 else forms[0] if b == 1 else forms[1] if 2 <= b <= 4 else forms[2]
    return f"{n:,}".replace(",", " ") + " " + f


def meta_html(man: dict) -> str:
    chips = []
    if man.get("triangles"):
        chips.append(plural(man["triangles"], ("треугольник", "треугольника", "треугольников")))
    if man.get("textures"):
        chips.append(plural(len(man["textures"]), ("текстура", "текстуры", "текстур")))
    if man.get("nodes"):
        chips.append(plural(len(man["nodes"]) - 1, ("деталь", "детали", "деталей")))
    if man.get("wheelRadius"):
        chips.append(f"колёса Ø {2 * man['wheelRadius']:.2f} м".replace(".", ","))
    if man.get("generated"):
        try:
            t = time.strptime(man["generated"], "%Y-%m-%dT%H:%M:%SZ")
            chips.append("собрано " + time.strftime("%d.%m.%Y %H:%M", t) + " UTC")
        except ValueError:
            pass
    return "".join(f'<span class="chip">{esc(c)}</span>' for c in chips)


def downloads_html(man: dict) -> str:
    ue = unity_entries()
    rn = render_entries()
    if not ue:
        return '<p class="note">Модель ещё не собрана: python3 tools/uaz/build.py</p>'
    # на карточках — размер самого архива (то, что реально скачается); кэш по mtime, так что дёшево
    ue_zip, ue_raw = len(zip_unity()), sum(os.path.getsize(p) for _, p in ue)
    rn_zip = len(zip_renders()) if rn else 0
    n_tex = sum(1 for a, _ in ue if a.endswith(".png"))
    out = [
        f'<a class="dl" href="download/{ZIP_UNITY}"><b>Модель для Unity (.zip)</b>'
        f'<span>DAE + {plural(n_tex, ("текстура", "текстуры", "текстур"))} + manifest · {human(ue_zip)} (распакуется в {human(ue_raw)}) · с инструкцией внутри</span></a>',
    ]
    if rn:
        out.append(
            f'<a class="dl" href="download/{ZIP_RENDERS}"><b>Все рендеры (.zip)</b>'
            f'<span>{len(rn)} PNG · {human(rn_zip)}</span></a>')
    out.append('<details class="files"><summary>Файлы по отдельности</summary>')
    groups = (
        ("Модель", "model", [(r, p) for r, p in walk_files(MODEL) if not r.startswith("Textures/")]),
        ("Текстуры", "model", [(r, p) for r, p in walk_files(MODEL) if r.startswith("Textures/")]),
        ("Рендеры", "renders", walk_files(RENDERS)),
    )
    for title, prefix, items in groups:
        if not items:
            continue
        out.append(f"<h3>{title}</h3><ul>")
        for rel, full in items:
            out.append(f'<li><a href="download/{prefix}/{esc(rel)}">{esc(rel)}</a>'
                       f"<i>{human(os.path.getsize(full))}</i></li>")
        out.append("</ul>")
    out.append("</details>")
    out.append('<p class="note">Архив для Unity распаковывается в корень проекта (рядом с Assets): '
               "появится Assets/WindTurbinePark/Vehicles/UAZ_Bukhanka/. "
               "В Unity модель не открывали — проверено программным рендером и в браузере.</p>")
    return "\n".join(out)


def gallery_html() -> str:
    have = {rel for rel, _ in walk_files(RENDERS)}
    out = []
    for title, items in GALLERY:
        cards = []
        for it in items:
            key, cap = it[0], it[1]
            wide = len(it) > 2 and it[2]
            fn = key + ".png"
            if fn not in have:
                continue
            cards.append(
                f'<a class="shot{" wide" if wide else ""}" href="renders/{fn}" data-cap="{esc(cap)}" '
                f'data-dl="download/renders/{fn}"><img loading="lazy" src="renders/{fn}" alt="{esc(cap)}">'
                f"<span>{esc(cap)}</span></a>")
        if cards:
            out.append(f'<h2>{esc(title)}</h2><div class="grid">{"".join(cards)}</div>')
    if not out:
        return "<h2>Рендеры</h2><p class=\"note\">Рендеров пока нет: python3 tools/uaz/build.py</p>"
    return "\n".join(out)


def page() -> str:
    with open(os.path.join(VIEWER, "index.html"), encoding="utf-8") as f:
        src = f.read()
    man = load_manifest()
    return (src.replace("<!--META-->", meta_html(man))
               .replace("<!--DOWNLOADS-->", downloads_html(man))
               .replace("<!--GALLERY-->", gallery_html()))


# --------------------------------------------------------------------------
#  HTTP
# --------------------------------------------------------------------------
class Handler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"          # у всех ответов есть Content-Length
    server_version = "UazShowcase/1.0"

    def log_message(self, fmt, *args):
        sys.stderr.write("  %s %s\n" % (self.address_string(), fmt % args))
        sys.stderr.flush()

    def do_GET(self):
        self.route(False)

    def do_HEAD(self):
        self.route(True)

    def send_bytes(self, body: bytes, ctype: str, head: bool, status: int = 200, attach: str = ""):
        self.send_response(status)
        self.send_header("Content-Type", ctype)
        self.send_header("Content-Length", str(len(body)))
        self.send_header("Cache-Control", "no-store, must-revalidate")
        self.send_header("X-Content-Type-Options", "nosniff")
        if attach:
            self.send_header("Content-Disposition", f'attachment; filename="{attach}"')
        self.end_headers()
        if not head:
            self.wfile.write(body)

    def send_file(self, path: str, head: bool, attach: str = ""):
        with open(path, "rb") as f:
            data = f.read()
        ctype = TYPES.get(os.path.splitext(path)[1].lower(), "application/octet-stream")
        self.send_bytes(data, ctype, head, attach=attach)

    def not_found(self, head: bool):
        self.send_bytes("404: такого файла здесь нет\n".encode("utf-8"), TYPES[".txt"], head, 404)

    def route(self, head: bool):
        rel = unquote(urlsplit(self.path).path).lstrip("/")
        try:
            if rel in ("", "index.html"):
                return self.send_bytes(page().encode("utf-8"), TYPES[".html"], head)
            if rel.startswith("download/"):
                name = rel[len("download/"):]
                if name == ZIP_UNITY:
                    return self.send_bytes(zip_unity(), TYPES[".zip"], head, attach=name)
                if name == ZIP_RENDERS:
                    return self.send_bytes(zip_renders(), TYPES[".zip"], head, attach=name)
                f = resolve(name)
                if f:
                    return self.send_file(f, head, attach=os.path.basename(f))
                return self.not_found(head)
            f = resolve(rel)
            if f:
                return self.send_file(f, head)
            return self.not_found(head)
        except (BrokenPipeError, ConnectionResetError):
            pass
        except Exception:                                   # noqa: BLE001
            traceback.print_exc()
            try:
                self.send_bytes(b"500", TYPES[".txt"], head, 500)
            except OSError:
                pass


class Server(ThreadingHTTPServer):
    allow_reuse_address = True
    daemon_threads = True


def main():
    ap = argparse.ArgumentParser(description="Витрина «буханки»: просмотр и скачивание")
    ap.add_argument("--port", type=int, default=int(os.environ.get("PORT", 8080)))
    ap.add_argument("--host", default="0.0.0.0")
    args = ap.parse_args()

    if not os.path.isfile(os.path.join(VIEWER, "js", "viewer.js")):
        print("  ! нет tools/uaz/viewer/js/viewer.js — 3D-просмотр не заработает.\n"
              "    cd tools/uaz/viewer && npm install && npm run build", file=sys.stderr)
    if not os.path.isfile(os.path.join(MODEL, "Models", "UAZ_Bukhanka.dae")):
        print("  ! модель не собрана: python3 tools/uaz/build.py", file=sys.stderr)

    try:
        httpd = Server((args.host, args.port), Handler)
    except OSError as e:
        sys.exit(f"  не удалось занять {args.host}:{args.port}: {e}")
    with httpd:
        print("  «буханка» УАЗ-452 — просмотр и скачивание")
        print(f"  сервер:  {args.host}:{args.port}")
        print(f"  открой:  http://localhost:{args.port}/")
        print(f"  модель:  {os.path.relpath(MODEL, REPO)}")
        print(f"  рендеры: {os.path.relpath(RENDERS, REPO)}")
        print("  остановить: Ctrl+C\n", flush=True)
        try:
            httpd.serve_forever()
        except KeyboardInterrupt:
            print("\n  остановлено")


if __name__ == "__main__":
    main()
