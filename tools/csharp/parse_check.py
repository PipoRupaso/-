#!/usr/bin/env python3
"""Синтаксический разбор ВСЕХ .cs проекта грамматикой tree-sitter (без компилятора и без заглушек).

Зачем: Roslyn из check.mjs не берёт Editor/WtgTools.cs и тяжёлые классы парка, а линтер — регулярки. Разбор ловит
несбалансированные скобки, оборванные выражения, незакрытые строки и т.п. в любом файле. Типы и имена он не проверяет.

    python3 tools/csharp/parse_check.py            # ждём: «файлов N, с ошибками 0»
Нужен pip-пакет tree-sitter и tree-sitter-c-sharp (в venv). Код возврата 1, если хоть в одном файле есть ошибка.
"""
import os
import sys

import tree_sitter_c_sharp
from tree_sitter import Language, Parser

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.abspath(os.path.join(HERE, "..", ".."))
ROOT = os.path.join(REPO, "Assets", "WindTurbinePark")


def first_error(node):
    """Первый узел ERROR/MISSING в глубину (для сообщения со строкой)."""
    if node.type == "ERROR" or node.is_missing:
        return node
    for c in node.children:
        if c.has_error or c.is_missing:
            r = first_error(c)
            if r is not None:
                return r
    return None


def main():
    parser = Parser(Language(tree_sitter_c_sharp.language()))
    n = bad = 0
    for dp, dn, fn in os.walk(ROOT):
        dn.sort()
        for f in sorted(fn):
            if not f.endswith(".cs"):
                continue
            n += 1
            path = os.path.join(dp, f)
            tree = parser.parse(open(path, "rb").read())
            if tree.root_node.has_error:
                bad += 1
                e = first_error(tree.root_node)
                row = (e.start_point[0] + 1) if e is not None else 0
                print("ОШИБКА РАЗБОРА %s:%d" % (os.path.relpath(path, REPO), row))
    print("tree-sitter: файлов %d, с ошибками %d" % (n, bad))
    return 1 if bad else 0


if __name__ == "__main__":
    sys.exit(main())
