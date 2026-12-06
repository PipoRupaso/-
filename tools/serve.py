"""
serve.py — мини-сервер для просмотра парка ВЭУ на карте поля.

Отдаёт корень репозитория (Assets, web, docs) и открывает превью.
Единственная зависимость — стандартная библиотека Python 3.8+.

    python3 tools/serve.py              # http://0.0.0.0:8080/web/
    python3 tools/serve.py --port 9000
    python3 tools/serve.py --rebuild    # перегенерировать поле и модели перед стартом

Зачем свой, а не `python3 -m http.server`: нужны правильные MIME для .dae/.json,
запрет кеша на время работы (правки видны сразу, без Ctrl+Shift+R) и
CORS-заголовки, если страницу открывают с другого хоста.
"""
from __future__ import annotations

import argparse
import functools
import http.server
import os
import socketserver
import subprocess
import sys
import threading
import webbrowser

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.abspath(os.path.join(HERE, ".."))

EXTRA_TYPES = {
    ".dae": "model/vnd.collada+xml",
    ".json": "application/json; charset=utf-8",
    ".js": "text/javascript; charset=utf-8",
    ".mjs": "text/javascript; charset=utf-8",
    ".png": "image/png",
    ".docx": "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
    ".svg": "image/svg+xml",
}


class Handler(http.server.SimpleHTTPRequestHandler):
    """Отдача файлов с отключённым кешем (иначе после пересборки видно старое)."""

    def __init__(self, *a, directory=None, **kw):
        super().__init__(*a, directory=directory, **kw)

    def guess_type(self, path):
        ext = os.path.splitext(path)[1].lower()
        if ext in EXTRA_TYPES:
            return EXTRA_TYPES[ext]
        return super().guess_type(path)

    def end_headers(self):
        self.send_header("Cache-Control", "no-store, must-revalidate")
        self.send_header("Access-Control-Allow-Origin", "*")
        super().end_headers()

    def log_message(self, fmt, *args):
        # тише: только ошибки 4xx/5xx, иначе консоль забивается запросами
        try:
            code = int(args[1]) if len(args) > 1 else 200
        except (ValueError, IndexError):
            code = 200
        if code >= 400:
            sys.stderr.write("  %s %s\n" % (self.address_string(), fmt % args))


def main():
    ap = argparse.ArgumentParser(description="Превью парка ВЭУ на карте поля")
    ap.add_argument("--port", type=int, default=int(os.environ.get("PORT", 8080)))
    ap.add_argument("--host", default="0.0.0.0")
    ap.add_argument("--rebuild", action="store_true",
                    help="перегенерировать карту поля, модели и превью")
    ap.add_argument("--no-open", action="store_true", help="не открывать браузер")
    args = ap.parse_args()

    if args.rebuild:
        for script in ("field.py", "build.py", "gallery.py"):
            path = os.path.join(HERE, "wtg", script)
            print(f"  пересборка: {script}")
            subprocess.run([sys.executable, path], cwd=REPO, check=True)

    handler = functools.partial(Handler, directory=REPO)

    class Server(socketserver.ThreadingTCPServer):
        allow_reuse_address = True
        daemon_threads = True

    with Server((args.host, args.port), handler) as httpd:
        url = f"http://localhost:{args.port}/web/"
        print("  парк ВЭУ · карта поля 640 м")
        print(f"  сервер:  {args.host}:{args.port}")
        print(f"  открой:  {url}")
        print(f"  карта:   {url}../docs/preview/field_map.png")
        print("  остановить: Ctrl+C\n")
        if not args.no_open:
            threading.Timer(0.6, lambda: webbrowser.open(url)).start()
        try:
            httpd.serve_forever()
        except KeyboardInterrupt:
            print("\n  остановлено")


if __name__ == "__main__":
    main()
