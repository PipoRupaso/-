// sim.mjs — прогон физики машины без Unity (см. sim/UazSim.cs).
//   node sim.mjs                  все сценарии
//   node sim.mjs accel brake      выбранные
//   node sim.mjs --list           список
import fs from 'node:fs';
import path from 'node:path';
import { createRoslyn, readCs, ASSETS, STUBS } from './roslyn.mjs';

// те же символы, что у основного набора check.mjs (Unity 6.6): физика не зависит от версии, но код должен собираться одинаково
const U6 = ['REAL_RETRO', 'UNITY_6000_6_OR_NEWER', 'UNITY_6000_5_OR_NEWER', 'UNITY_6000_4_OR_NEWER', 'UNITY_6000_3_OR_NEWER',
  'UNITY_6000_2_OR_NEWER', 'UNITY_6000_1_OR_NEWER', 'UNITY_6000_0_OR_NEWER', 'UNITY_2023_1_OR_NEWER',
  'UNITY_2022_2_OR_NEWER', 'UNITY_2021_3_OR_NEWER', 'ENABLE_LEGACY_INPUT_MANAGER'];
const REAL_PARK = ['ParkInput.cs', 'ParkFind.cs', 'DaylightCycle.cs', 'GroundMist.cs', 'WindSystem.cs', 'RetroPost.cs', 'PlayerClimber.cs', 'LadderClimbZone.cs', 'ParkHud.cs', 'FirstPersonRig.cs', 'RetroPixelBoost.cs', 'TerrainField.cs', 'DoorController.cs', 'ParkGround.cs', 'GrassCells.cs', 'GrassInstancer.cs', 'GrassCarpet.cs', 'ParkMaterialGuard.cs'];

const args = process.argv.slice(2);
const files = [];
for (const f of fs.readdirSync(STUBS).sort()) {
  if (f.endsWith('.cs') && f !== 'UnityEditor.cs') files.push({ name: 'stubs/' + f, source: fs.readFileSync(path.join(STUBS, f), 'utf8') });
}
for (const f of REAL_PARK) files.push({ name: 'Scripts/' + f, source: fs.readFileSync(path.join(ASSETS, 'Scripts', f), 'utf8') });
for (const f of readCs(path.join(ASSETS, 'Scripts', 'Vehicles'), ASSETS)) files.push(f);
const simDir = path.join(path.dirname(new URL(import.meta.url).pathname), 'sim');
for (const f of readCs(simDir, simDir)) files.push({ name: 'sim/' + f.name, source: f.source });

const rt = await createRoslyn();
const res = rt.compile(files, U6);
const errs = res.diagnostics.filter((d) => d.severity === 'error');
if (errs.length) {
  for (const d of errs) console.log(`error ${d.id} ${d.file}(${d.line},${d.column}): ${d.message}`);
  process.exit(2);
}
const code = await rt.run(args.join(' '));
process.exit(code);
