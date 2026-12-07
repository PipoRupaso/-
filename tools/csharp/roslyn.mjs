// roslyn.mjs — настоящий компилятор C# (Roslyn 5.0 на .NET 10 WebAssembly) в песочнице без Unity.
//
// Тулчейн — npm-пакет @code-playpad/csharp-toolchain (его собрал не я, это независимый проект;
// лицензии: node_modules/@code-playpad/csharp-toolchain/dist/THIRD-PARTY-NOTICES.txt).
// Ставится одной командой:   cd tools/csharp && npm install
//
// Что умеет (проверено):
//   * compile(files, defines)  — настоящая компиляция: ошибки CSxxxx с файлом/строкой/колонкой;
//   * run()                    — запуск собранной программы (Main) в интерпретаторе .NET на WASM:
//                                так гоняется физика машины без редактора Unity.
//
// Ограничения: целевая платформа — .NET 10, а Unity ждёт .NET Standard 2.1 и C# 9. Поэтому
// новый синтаксис (file-scoped namespace, record, required, init, списки-выражения) и API,
// которых нет в .NET Standard 2.1, компилятор пропустит, а Unity — нет. Сверять по tools/csharp/README.md.

import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';

const HERE = path.dirname(fileURLToPath(import.meta.url));

/** Каталог dist/ тулчейна (можно переопределить переменной CSHARP_TOOLCHAIN_DIST). */
export function toolchainDir() {
  const candidates = [
    process.env.CSHARP_TOOLCHAIN_DIST,
    path.join(HERE, 'node_modules', '@code-playpad', 'csharp-toolchain', 'dist'),
  ].filter(Boolean);
  for (const c of candidates) {
    if (fs.existsSync(path.join(c, '_framework', 'dotnet.js'))) return c;
  }
  throw new Error('Нет компилятора C#: выполните  cd tools/csharp && npm install');
}

/**
 * Поднять рантайм .NET и загрузить эталонные сборки.
 * @param {{onWrite?: (isErr: boolean, text: string) => void}} [opts] приёмник stdout/stderr запускаемой программы
 */
export async function createRoslyn(opts = {}) {
  const dist = toolchainDir();

  // dotnet.js лежит в пакете без "type": "module" — Node ругается предупреждением, глушим только его
  const origEmit = process.emitWarning;
  process.emitWarning = function (warning, ...rest) {
    const text = typeof warning === 'string' ? warning : String(warning && warning.message);
    if (text.includes('Module type of file') || text.includes('MODULE_TYPELESS')) return;
    return origEmit.call(process, warning, ...rest);
  };

  const { dotnet } = await import(pathToFileURL(path.join(dist, '_framework', 'dotnet.js')).href);
  const runtimeErr = [];
  const rt = await dotnet.withModuleConfig({ printErr: (s) => runtimeErr.push(s) }).create();

  const write = opts.onWrite || ((isErr, text) => process.stdout.write(text));
  rt.setModuleImports('playpad', { write, managedExit: () => {} });
  const { Compiler } = await rt.getAssemblyExports(rt.getConfig().mainAssemblyName);
  Compiler.LoadReferences(new Uint8Array(fs.readFileSync(path.join(dist, 'refs.pack'))));

  return {
    runtimeErr,

    /**
     * @param {{name: string, source: string}[]} files
     * @param {string[]} defines  символы препроцессора (UNITY_EDITOR, ENABLE_INPUT_SYSTEM …)
     * @returns {{ok: boolean, diagnostics: {severity: string, id: string, file: string, line: number, column: number, message: string, origin?: string}[]}}
     */
    compile(files, defines = []) {
      // #define должен идти раньше любого кода; кладём по одному в строке и вычитаем сдвиг из номеров строк
      const head = defines.map((d) => `#define ${d}\n`).join('');
      const shift = defines.length;
      const names = files.map((f) => f.name);
      const sources = files.map((f) => head + f.source);
      const res = JSON.parse(Compiler.Compile(names, sources));
      for (const d of res.diagnostics) if (d.line) d.line = Math.max(1, d.line - shift);
      return res;
    },

    /** Запустить Main() только что собранной программы; возвращает код выхода. */
    async run(stdin = '') {
      try {
        return await Compiler.Run(stdin);
      } catch (e) {
        if (typeof e.status === 'number') return e.status;
        throw e;
      }
    },
  };
}

/** Прочитать все .cs из каталога рекурсивно → [{name, source}] (имя — относительно base). */
export function readCs(dir, base) {
  const out = [];
  const walk = (d) => {
    if (!fs.existsSync(d)) return;
    for (const ent of fs.readdirSync(d, { withFileTypes: true })) {
      const p = path.join(d, ent.name);
      if (ent.isDirectory()) {
        if (ent.name === 'node_modules' || ent.name === '.git') continue;
        walk(p);
      } else if (ent.name.endsWith('.cs')) {
        out.push({ name: path.relative(base, p).split(path.sep).join('/'), source: fs.readFileSync(p, 'utf8') });
      }
    }
  };
  walk(dir);
  return out.sort((a, b) => (a.name < b.name ? -1 : 1));
}

export const REPO = path.resolve(HERE, '..', '..');
export const ASSETS = path.join(REPO, 'Assets', 'WindTurbinePark');
export const STUBS = path.join(HERE, 'stubs');
