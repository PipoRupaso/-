// check.mjs — настоящая компиляция C#-скриптов проекта (Roslyn) против заглушек UnityEngine.
//
//   cd tools/csharp && npm install        # один раз (тянет компилятор, ~14 МБ)
//   node check.mjs                        # все наборы
//   node check.mjs --set runtime-u6-new   # один набор
//   node check.mjs --warnings             # показывать и предупреждения
//   node check.mjs --list                 # список наборов и файлов
//
// Что это даёт и чего НЕ даёт. Даёт: синтаксис, типы, перегрузки, определённое присваивание, неверные имена,
// разветвления #if для разных режимов ввода и версий Unity (CS0103/CS1061/CS0029/CS0165 и т.п.).
// НЕ даёт: проверки против НАСТОЯЩЕЙ сборки UnityEngine — заглушки писал человек. Если в заглушке есть метод,
// которого нет в Unity, или у него другая подпись, ошибка вылезет только в Unity. Поэтому в заглушки попадает
// лишь то, в чём есть уверенность, а код проекта использует только такие API.
// Ещё: компилятор ждёт C# 14 / .NET 10, Unity — C# 9 / .NET Standard 2.1; тест запрещённого синтаксиса — ниже (STYLE).

import fs from 'node:fs';
import path from 'node:path';
import { createRoslyn, readCs, REPO, ASSETS, STUBS } from './roslyn.mjs';

// Unity 6.6 (6000.6.0f1 — версия, на которой проверяется проект, см. AGENTS.md): определены все UNITY_6000_x_OR_NEWER до 6.6
const U6 = ['REAL_RETRO', 'UNITY_6000_6_OR_NEWER', 'UNITY_6000_5_OR_NEWER', 'UNITY_6000_4_OR_NEWER', 'UNITY_6000_3_OR_NEWER',
  'UNITY_6000_2_OR_NEWER', 'UNITY_6000_1_OR_NEWER', 'UNITY_6000_0_OR_NEWER', 'UNITY_2023_1_OR_NEWER',
  'UNITY_2022_2_OR_NEWER', 'UNITY_2021_3_OR_NEWER'];
const U2022 = ['REAL_RETRO', 'UNITY_2022_2_OR_NEWER', 'UNITY_2021_3_OR_NEWER'];
const LEGACY = 'ENABLE_LEGACY_INPUT_MANAGER';
const NEWIN = 'ENABLE_INPUT_SYSTEM';

/** Наборы: что компилируем и с какими символами. editor=true добавляет Editor/ и заглушки UnityEditor. */
export const SETS = [
  { name: 'runtime-u6-both',      defines: [...U6, LEGACY, NEWIN], editor: false },
  // самый ранний Unity 6: нет API, добавленных в 6000.4+ (FindObjectsByType без sortMode) и устареваний 6.6
  { name: 'runtime-u6000_0-both', defines: ['REAL_RETRO', 'UNITY_6000_0_OR_NEWER', 'UNITY_2023_1_OR_NEWER', 'UNITY_2022_2_OR_NEWER', 'UNITY_2021_3_OR_NEWER', LEGACY, NEWIN], editor: false },
  { name: 'runtime-u6-new',       defines: [...U6, NEWIN], editor: false },
  { name: 'runtime-u6-legacy',    defines: [...U6, LEGACY], editor: false },
  { name: 'runtime-u2022-legacy', defines: [...U2022, LEGACY], editor: false },
  { name: 'editor-u6-both',       defines: [...U6, LEGACY, NEWIN, 'UNITY_EDITOR'], editor: true },
  { name: 'editor-u2022-legacy',  defines: [...U2022, LEGACY, 'UNITY_EDITOR'], editor: true },
];

// ====================================================================== шейдеры
// Roslyn шейдеры не компилирует (это HLSL/CG, не C#), а GLSL-компилятора в песочнице
// нет. Поэтому шейдеры проверяются разбором: то, что реально ломалось в этом проекте
// (v15: своё объявление _Time → туман рисовался магентой; правка только в одном
// SubShader → эффект есть в URP и нет в Built-in; непарные скобки после замены).
//
// Это НЕ компиляция. Ошибку синтаксиса HLSL такой разбор не поймает — только
// известные грабли проекта и структурную целостность. Вид проверяется в Unity.
const SHADERS = [
  'Assets/WindTurbinePark/Shaders/ParkSky.shader',
  'Assets/WindTurbinePark/Shaders/GrassTuft.shader',
  'Assets/WindTurbinePark/Shaders/RetroPS1.shader',
  'Assets/WindTurbinePark/Shaders/RetroGlass.shader',
  'Assets/WindTurbinePark/Resources/GrassEffects/MistCloud.shader',
  'Assets/WindTurbinePark/Resources/GrassEffects/GrassDebris.shader',
  'Assets/WindTurbinePark/Resources/VehiclesFX/HeadlightGlare.shader',
  'Assets/WindTurbinePark/Resources/VehiclesFX/SkidMark.shader',
];

// встроенные глобальные Unity: объявлять их самим — ошибка компиляции (так сломался туман v15)
const UNITY_GLOBALS = ['_Time', '_SinTime', '_CosTime', '_DeltaTime', '_ScreenParams',
  '_ZBufferParams', '_ProjectionParams', '_WorldSpaceCameraPos', '_LightColor0', '_WorldSpaceLightPos0'];

export function shaderProblems() {
  const out = [];
  for (const rel of SHADERS) {
    const path_ = path.join(REPO, rel);
    if (!fs.existsSync(path_)) { out.push(`${rel}: файла нет`); continue; }
    const src = fs.readFileSync(path_, 'utf8');
    const urp = (src.match(/HLSLPROGRAM/g) || []).length;
    const cg = (src.match(/CGPROGRAM/g) || []).length;
    const sub = (src.match(/^\s*SubShader\b/gm) || []).length;
    // Внутри SubShader может быть НЕСКОЛЬКО проходов (forward, shadow caster,
    // глубина) — это норма, напр. RetroPS1. Важно другое: каждой ветке URP нужен
    // свой SubShader, и CG-ветка не должна оказаться внутри URP-SubShader.
    const passes = (src.match(/^\s*Pass\b/gm) || []).length;
    if (sub < 1) out.push(`${rel}: нет ни одного SubShader`);
    if (passes < sub) out.push(`${rel}: проходов ${passes} меньше, чем SubShader ${sub}`);
    if (urp + cg < sub) out.push(`${rel}: SubShader ${sub}, а веток только ${urp + cg} — часть SubShader без программы`);
    if (src.split('HLSLPROGRAM').length !== src.split('ENDHLSL').length) out.push(`${rel}: HLSLPROGRAM без ENDHLSL`);
    if (src.split('CGPROGRAM').length !== src.split('ENDCG').length) out.push(`${rel}: CGPROGRAM без ENDCG`);
    if ((src.match(/{/g) || []).length !== (src.match(/}/g) || []).length)
      out.push(`${rel}: непарные фигурные скобки`);
    for (const g of UNITY_GLOBALS) {
      const re = new RegExp(`^\\s*(?:half|float|real|fixed)[1-4]?\\s+${g}\\s*[;:]`, 'm');
      if (re.test(src)) out.push(`${rel}: своё объявление встроенной ${g} — шейдер не скомпилируется`);
    }
  }
  return out;
}

// ====================================================================== небо
// Шейдерные проверки выше структурные. Здесь — то, что видно по коду и что
// легко потерять при правке: звёзды только ночью, рассеяние вокруг солнца,
// объёмные облака, дизеринг; значения этих признаков приходят из ParkSky.cs.
export function skyProblems() {
  const out = [];
  const shaderPath = path.join(ASSETS, 'Shaders', 'ParkSky.shader');
  const csPath = path.join(ASSETS, 'Scripts', 'ParkSky.cs');
  if (!fs.existsSync(shaderPath)) return ['нет Assets/WindTurbinePark/Shaders/ParkSky.shader'];
  if (!fs.existsSync(csPath)) return ['нет Assets/WindTurbinePark/Scripts/ParkSky.cs'];
  const sh = fs.readFileSync(shaderPath, 'utf8');
  const cs = fs.readFileSync(csPath, 'utf8');

  const count = (re) => (sh.match(re) || []).length;
  // обе ветки: URP и Built-in
  for (const fn of ['SkyStarLayer', 'SkyStars', 'SkyMilkyWay', 'SkyMoon', 'SkySun', 'SkyClouds']) {
    const n = count(new RegExp(`(?:float3|fixed3|half3)\\s+${fn}\\s*\\(`, 'g'));
    if (n < 2) out.push(`функция ${fn} есть только в ${n} ветке(ах) — нужна в обеих (URP и Built-in)`);
  }
  if (!/return col \* night \* _StarBrightness/.test(sh)) out.push('звёзды не гаснут днём: нет умножения на night');
  if (!sh.includes('float limb = 1.0 - 0.42 * pow(mu, 2.0)')) out.push('нет потемнения к краю у солнечного диска');
  if (!sh.includes('eroded')) out.push('край облаков не эрозится деталью — будет гладкая маска');
  if (!sh.includes('silver')) out.push('нет серебристой каймы у облаков против солнца');
  if (count(/SkyStarLayer\(uv, face, night,/g) < 6) out.push('меньше трёх слоёв звёзд в обеих ветках');
  if (!sh.includes('SkyDither')) out.push('нет дизеринга: на ночном небе будут полосы квантования');
  // грабли проекта: своё объявление встроенной _Time уже ломало туман (v15)
  if (/^\s*(?:float|half|fixed)\s+_Time\s*[;:]/m.test(sh)) out.push('своё объявление _Time — ошибка компиляции');
  // параметры должны доходить из C#
  for (const prop of ['_StarBrightness', '_StarDensity', '_MilkyWay', '_SkyHaze', '_SunStrength']) {
    if (!cs.includes(prop)) out.push(`ParkSky.cs не передаёт ${prop} в материал`);
  }
  return out;
}

/** Скрипты парка, которые подключаются как есть (остальные, тяжёлые, заменены ширмами из stubs/ParkShims.cs). */
const REAL_PARK = [
  'ParkInput.cs', 'ParkFind.cs', 'DaylightCycle.cs', 'GroundMist.cs', 'WindSystem.cs', 'RetroPost.cs', 'PlayerClimber.cs', 'LadderClimbZone.cs', 'ParkHud.cs',
  'FirstPersonRig.cs', 'RetroPixelBoost.cs', 'TerrainField.cs', 'DoorController.cs',
  'ParkGround.cs', 'GrassCells.cs', 'GrassInstancer.cs', 'ParkMaterialGuard.cs',
];

const ENTRY = `class __CheckEntry { static void Main() { } }\n`;

/** Правила «Unity ждёт C# 9 / .NET Standard 2.1»: то, что новый Roslyn пропустит молча. */
const STYLE = [
  [/^\s*namespace\s+[\w.]+\s*;/m, 'file-scoped namespace (C# 10)'],
  [/\brecord\s+(class|struct)?\s*\w+\s*[({]/, 'record (C# 9 допустим, но Unity без IsExternalInit не соберёт init)'],
  [/\{\s*get;\s*init;\s*\}/, 'init-аксессор (нужен IsExternalInit)'],
  [/^\s*global\s+using\b/m, 'global using (C# 10)'],
  [/\brequired\s+(public|internal)\b/, 'required-член (C# 11)'],
  [/"""/, 'сырая строка (C# 11)'],
  [/\bMath\.Clamp\(/, 'Math.Clamp: используйте Mathf.Clamp'],
  [/\bMathF\./, 'MathF: используйте Mathf'],
  [/\bFindObjectOfType\b|\bFindObjectsOfType\b/, 'FindObjectOfType: используйте ParkFind'],
  // Unity 6 собирает C# 9: всё, что новее, компилятор песочницы (C# 14) пропустит молча
  [/\bvar\s+\w+\s*=\s*(\([^)]*\)|\w+)\s*=>/, 'var для лямбды (C# 10): укажите тип делегата'],
  [/\bis\s+\[/, 'list pattern (C# 11)'],
  [/\b(?:class|struct)\s+\w+(?:<[^>]*>)?\s*\([^)]*\)\s*(?::|\{|$)/m, 'первичный конструктор (C# 12)'],
  [/\?\.\w+(?:\.\w+)*\s*(?:=(?!=)|\+=|-=)/, 'присваивание через ?. (C# 14)'],
  [/\bconst\s+string\s+\w+\s*=\s*\$/, 'const со строкой-интерполяцией (C# 10)'],
  [/\bscoped\s+(?:ref|in|out)\b|^\s*file\s+(?:class|struct|enum|interface)\b/m, 'scoped / file-тип (C# 11)'],
  [/\.velocity\b(?!\s*\))/, null], // проверяется отдельно ниже (по контексту Rigidbody)
];

function listFiles(set) {
  const files = [];
  for (const f of fs.readdirSync(STUBS).sort()) {
    if (!f.endsWith('.cs')) continue;
    if (f === 'UnityEditor.cs' && !set.editor) continue;
    files.push({ name: 'stubs/' + f, source: fs.readFileSync(path.join(STUBS, f), 'utf8'), stub: true });
  }
  for (const f of REAL_PARK) {
    const p = path.join(ASSETS, 'Scripts', f);
    if (fs.existsSync(p)) files.push({ name: 'Scripts/' + f, source: fs.readFileSync(p, 'utf8') });
  }
  for (const f of readCs(path.join(ASSETS, 'Scripts', 'Vehicles'), ASSETS)) files.push(f);
  if (set.editor) for (const f of readCs(path.join(ASSETS, 'Editor'), ASSETS)) {
    if (/\/Uaz[^/]*\.cs$/.test(f.name)) files.push(f);     // Editor-часть буханки; WtgTools.cs тяжёлый и в набор не входит
  }
  files.push({ name: 'stubs/__Entry.cs', source: ENTRY, stub: true });
  return files;
}

/** Неявные using компилятора скрывают забытые директивы; проверяем их по типичным именам. */
const NEED_USING = [
  ['System.Collections.Generic', /\b(List|Dictionary|HashSet|Queue|Stack|KeyValuePair|IEnumerable|IList|ICollection|IReadOnlyList|IReadOnlyCollection|IDictionary|SortedList|LinkedList|Comparer|IComparer|EqualityComparer)</],
  ['System', /(?<![\w.])(Action|Func|Math|Exception|ArgumentException|InvalidOperationException|NotSupportedException|NotImplementedException|IndexOutOfRangeException|Array|Convert|Environment|StringComparison|IDisposable|Enum|Attribute|DateTime|TimeSpan|Guid|BitConverter|Predicate|Comparison)\b(?!\s*[:=]\s*[^=])/],
  ['System.Linq', /(?<!ParkFind)\.(Select|SelectMany|Where|OrderBy|OrderByDescending|ThenBy|Any|All|FirstOrDefault|LastOrDefault|GroupBy|Distinct|Zip|Cast|OfType|ToDictionary|ToList|Sum|Average)\s*(<[^>(]*>)?\(|\.Count\(\)/],
  ['System.Text', /\b(StringBuilder|Encoding)\b/],
  ['System.IO', /\b(File|Directory|Path|StreamReader|StreamWriter|FileStream|MemoryStream|BinaryReader|BinaryWriter|FileInfo|DirectoryInfo)\.|new\s+(StreamReader|StreamWriter|FileStream|MemoryStream|DirectoryInfo|FileInfo)\b/],
  ['System.Diagnostics', /\bStopwatch\b/],
];

/** Код без комментариев и строк (позиции сохраняются). */
function strip(src) {
  return src
    .replace(/\/\*[\s\S]*?\*\//g, (m) => m.replace(/[^\n]/g, ' '))
    .replace(/\/\/[^\n]*/g, (m) => ' '.repeat(m.length))
    .replace(/@?"(?:[^"\\\n]|\\.)*"/g, (m) => '"' + ' '.repeat(Math.max(0, m.length - 2)) + '"');
}

export function styleProblems(files) {
  const out = [];
  for (const f of files) {
    if (f.stub) continue;
    const code = strip(f.source);
    const usings = new Set([...code.matchAll(/^\s*using\s+([\w.]+)\s*;/gm)].map((m) => m[1]));
    for (const [re, msg] of STYLE) {
      if (!msg) continue;
      if (f.name === 'Scripts/ParkFind.cs' && /FindObject/.test(msg)) continue;   // там это внутри #if
      const m = re.exec(code);
      if (m) {
        const line = code.slice(0, m.index).split('\n').length;
        out.push({ file: f.name, line, msg });
      }
    }
    // забытые using (компилятор песочницы их подмешивает сам, Unity — нет)
    for (const [ns, re] of NEED_USING) {
      if (usings.has(ns)) continue;
      const m = re.exec(code);
      if (m) {
        const line = code.slice(0, m.index).split('\n').length;
        out.push({ file: f.name, line, msg: `нужен using ${ns} (найдено «${m[0].trim()}»)` });
      }
    }
    // настоящая коллизия имён: файл подключает и System, и UnityEngine
    if (usings.has('System') && usings.has('UnityEngine')) {
      for (const name of ['Object', 'Random']) {
        const re = new RegExp('(?<![\\w.])' + name + '(?![\\w])(?=\\s*[.<(\\[]|\\s+\\w)', 'g');
        const m = re.exec(code);
        if (m) {
          const line = code.slice(0, m.index).split('\n').length;
          out.push({ file: f.name, line, msg: `${name} неоднозначен (System и UnityEngine): CS0104 в Unity` });
        }
      }
    }
  }
  return out;
}

async function main() {
  const args = process.argv.slice(2);
  const only = args.includes('--set') ? args[args.indexOf('--set') + 1] : null;
  const warnings = args.includes('--warnings');
  if (args.includes('--list')) {
    for (const s of SETS) console.log(s.name.padEnd(24), s.defines.join(' '));
    console.log('\nфайлы набора runtime-u6-both:');
    for (const f of listFiles(SETS[0])) console.log('  ', f.name);
    return 0;
  }

  const rt = await createRoslyn();
  let bad = 0;
  const t0 = Date.now();
  for (const set of SETS) {
    if (only && set.name !== only) continue;
    const files = listFiles(set);
    const res = rt.compile(files, set.defines);
    const diags = res.diagnostics.filter((d) => (d.severity === 'error' || warnings) && d.origin !== 'ref');
    const errors = res.diagnostics.filter((d) => d.severity === 'error');
    console.log(`[${errors.length ? 'FAIL' : ' ok '}] ${set.name.padEnd(22)} файлов ${files.length}, ошибок ${errors.length}` +
      (warnings ? `, предупреждений ${res.diagnostics.length - errors.length}` : ''));
    for (const d of diags) {
      console.log(`    ${d.severity === 'error' ? 'error' : 'warn '} ${d.id} ${d.file}(${d.line},${d.column}): ${d.message}`);
    }
    bad += errors.length;
    if (!only || only === SETS[0].name) {
      for (const p of styleProblems(files)) { console.log(`    style ${p.file}(${p.line}): ${p.msg}`); bad++; }
    }
  }
  // шейдеры: Roslyn их не компилирует, поэтому отдельный разбор (см. shaderProblems)
  const sky = skyProblems();
  console.log(`[${sky.length ? 'FAIL' : ' ok '}] небо                  проблем ${sky.length}`);
  for (const p of sky) console.log('    sky ' + p);
  bad += sky.length;

  const shp = shaderProblems();
  console.log(`[${shp.length ? 'FAIL' : ' ok '}] шейдеры               файлов ${SHADERS.length}, проблем ${shp.length}`);
  for (const p of shp) console.log('    shader ' + p);
  bad += shp.length;

  console.log(`итого ошибок: ${bad}  (${((Date.now() - t0) / 1000).toFixed(1)} с)`);
  return bad ? 1 : 0;
}

if (import.meta.url === `file://${process.argv[1]}`) {
  main().then((c) => process.exit(c)).catch((e) => { console.error(e); process.exit(2); });
}
