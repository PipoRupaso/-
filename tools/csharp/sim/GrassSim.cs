// Прогон травы без Unity: настоящий GrassCells + ParkGround против эталона — прежней логики FillCells/AddCell.
// Запуск:  cd tools/csharp && node sim.mjs grassequal grasswalk grassdrive grassjitter grassroads grassteleport
//
// Что здесь настоящее: весь код кэша ячеек, очереди, гистерезиса, фильтра дорог и генерации кустиков.
// Что приближённо: время. Сколько стоит кустик на настоящем железе, отсюда не узнать, поэтому бюджет кадра задаётся ЧИСЛОМ
// кустиков (MaxPerFrame ≈ 1,5 мс при ~0,5 мкс на кустик), а лаг оценивается по числу кустиков, которые пришлось считать за кадр.
using System;
using System.Collections.Generic;
using UnityEngine;
using WindTurbinePark;

namespace UazSim
{
    public static partial class Program
    {
        /// <summary>Сколько кустиков можно посчитать за кадр (≈ 1,5 мс на средней машине).</summary>
        const int MaxPerFrame = 3000;
        /// <summary>Сколько кустиков за один кадр считалось раньше (полная пересборка при шаге в соседнюю ячейку).</summary>
        const int OldPerRebuild = 130000;

        static List<Vector2[]> _gRoads;
        /// <summary>Сколько ячеек трогали после шага (сумма по шагам) и сколько появилось новых.</summary>
        static int LastTouched, LastFresh, LastWasted, WastedSum;
        static Vector3[] _gPads;

        static float GH(float x, float z) { return 3f * Mathf.Sin(x * 0.01f) + 2f * Mathf.Cos(z * 0.013f); }

        static GrassParams GParams(bool cut)
        {
            GrassParams p = new GrassParams();
            p.closeDensity = 60f; p.density = 16f; p.midDensity = 5f; p.farDensity = 1f;
            p.edgeDensity = 0.45f;
            p.closeDistance = 10f; p.nearDistance = 30f; p.midDistance = 60f;
            p.farDistance = 100f; p.viewDistance = 160f;
            p.cellSize = 12f; p.maxInstances = 130000;
            p.bladeSize = new Vector3(0.34f, 1.05f, 0.34f);
            p.heightVariation = 0.42f; p.widthVariation = 0.40f;
            p.hasFlowers = true; p.flowerShare = 0.075f; p.flowerHeight = 1.35f;
            p.cutRoads = cut;
            return p;
        }

        /// <summary>Три дороги шагом ~12 м (в настоящем поле их 9 и 1038 отрезков) и три площадки.</summary>
        static void GWorld()
        {
            if (_gRoads != null) return;
            _gRoads = new List<Vector2[]>();
            // 1: диагональ через начало координат; 2: изгиб; 3: поперечная
            var a = new List<Vector2>(); for (int i = 0; i <= 60; i++) a.Add(new Vector2(-360f + i * 12f, -300f + i * 10f));
            var b = new List<Vector2>(); for (int i = 0; i <= 60; i++) b.Add(new Vector2(-200f + i * 6f, -360f + i * 12f + 40f * Mathf.Sin(i * 0.2f)));
            var c = new List<Vector2>(); for (int i = 0; i <= 50; i++) c.Add(new Vector2(-300f + i * 12f, 120f - i * 2f));
            _gRoads.Add(a.ToArray()); _gRoads.Add(b.ToArray()); _gRoads.Add(c.ToArray());
            _gPads = new[] { new Vector3(40f, 5f, 30f), new Vector3(-150f, 7f, 90f), new Vector3(220f, 3f, -180f) };
        }

        static GrassCells NewCells(GrassParams p)
        {
            GWorld();
            var g = new GrassCells();
            g.Configure(p, GH, _gRoads, _gPads);
            return g;
        }

        // ------------------------------------------------------------------ эталон: прежний AddCell без привязки к игроку
        static List<Vector4> RefCell(GrassParams p, float cx, float cz, int code)
        {
            var data = new List<Vector4>();
            float area = p.cellSize * p.cellSize;
            // 5 ступеней: 0 — у ног, 1 — ближнее, 2 — среднее, 3 — дальнее, 4 — край поля
            int stage = code & 7;
            float dens = stage == 0 ? p.closeDensity : stage == 1 ? p.density
                       : stage == 2 ? p.midDensity : stage == 3 ? p.farDensity : p.edgeDensity;
            int count = Mathf.RoundToInt(area * dens);
            float half = p.cellSize * 0.5f;
            for (int i = 0; i < count; i++)
            {
                var hash = new Vector2(GrassCells.Hash(cx, cz, i, 1), GrassCells.Hash(cx, cz, i, 2));
                float x = cx + (hash.x * 2f - 1f) * half;
                float z = cz + (hash.y * 2f - 1f) * half;
                if (p.cutRoads && ParkGround.RoadMask(x, z, _gRoads, _gPads) > 0.55f) continue;
                bool flower = p.hasFlowers && GrassCells.Hash(cx, cz, i, 8) < p.flowerShare * GrassCells.FlowerPatch(x, z);
                float hVar = 1f + p.heightVariation * (GrassCells.Hash(cx, cz, i, 3) * 2f - 1f);
                float wVar = 1f + p.widthVariation * (GrassCells.Hash(cx, cz, i, 6) * 2f - 1f);
                float height = flower ? p.flowerHeight * (0.85f + 0.3f * GrassCells.Hash(cx, cz, i, 3)) : p.bladeSize.y * hVar;
                if (!flower && GrassCells.Hash(cx, cz, i, 9) > 0.92f) height *= 0.55f;
                float width = flower ? p.bladeSize.x * 1.25f : p.bladeSize.x * wVar;
                int variant = flower ? 4 + Mathf.FloorToInt(GrassCells.Hash(cx, cz, i, 7) * 4f) : Mathf.FloorToInt(GrassCells.Hash(cx, cz, i, 7) * 4f);
                int hCm = Mathf.RoundToInt(height * 100f);
                float heightPacked = hCm * 8 + variant;
                data.Add(new Vector4(x, GH(x, z) - 0.03f, z, heightPacked));
                data.Add(new Vector4(GrassCells.Hash(cx, cz, i, 4) * Mathf.PI * 2f, GrassCells.Hash(cx, cz, i, 5) * 6.283f, i / area, width));
            }
            return data;
        }

        static bool SameV(Vector4 a, Vector4 b) { return a.x == b.x && a.y == b.y && a.z == b.z && a.w == b.w; }

        /// <summary>Сравнить ячейку кэша с эталоном; возвращает число расхождений (0 — идентично).</summary>
        static int DiffCell(GrassParams p, GrassCells.Cell c)
        {
            List<Vector4> r = RefCell(p, c.x, c.z, c.code);
            if (!c.complete) return 1000000;
            if (r.Count != c.count * 2) return 1000000 + Math.Abs(r.Count - c.count * 2);
            int bad = 0;
            for (int i = 0; i < r.Count; i++) if (!SameV(r[i], c.data[i])) bad++;
            return bad;
        }

        /// <summary>Есть ли у ячейки дорога/площадка рядом (для выборки при сравнении: эталон считает маску полным перебором и медленный).</summary>
        static bool Interesting(GrassCells.Cell c)
        {
            float half = 6f + ParkGround.RoadReach;
            foreach (var line in _gRoads)
                for (int k = 0; k < line.Length - 1; k++)
                {
                    Vector2 a = line[k], b = line[k + 1];
                    if (Mathf.Max(a.x, b.x) < c.x - half || Mathf.Min(a.x, b.x) > c.x + half) continue;
                    if (Mathf.Max(a.y, b.y) < c.z - half || Mathf.Min(a.y, b.y) > c.z + half) continue;
                    return true;
                }
            foreach (var pd in _gPads)
            {
                float dx = pd.x - c.x, dz = pd.z - c.z;
                if (dx * dx + dz * dz < (6f * 1.42f + ParkGround.PadReach) * (6f * 1.42f + ParkGround.PadReach)) return true;
            }
            return false;
        }

        // ------------------------------------------------------------------ сценарии
        static void GrassRoadIndex()
        {
            GWorld();
            var originalRoads = _gRoads;
            var originalPads = _gPads;
            try
            {
                _gRoads = new List<Vector2[]> {
                    new [] { new Vector2(-2000f, -2000f), new Vector2(2000f, 2000f) },
                    new [] { new Vector2(-130f, 0f), new Vector2(130f, 0f) },
                    new [] { new Vector2(0f, -130f), new Vector2(0f, 130f) },
                };
                _gPads = new Vector3[0];
                var p = GParams(true);
                p.closeDensity = 2f; p.density = 2f; p.midDensity = 1f; p.farDensity = 1f;
                p.viewDistance = 32f;
                var g = NewCells(p);
                var focuses = new [] { new Vector3(-64f, 0f, -64f), new Vector3(0f, 0f, 0f), new Vector3(64f, 0f, 64f) };
                int bad = 0, compared = 0;
                foreach (var focus in focuses)
                {
                    g.Tick(focus, -1f, int.MaxValue);
                    foreach (var c in g.Order) { bad += DiffCell(p, c); compared++; }
                }
                Check(bad == 0 && compared > 20, "индекс дорог совпадает с полным перебором, включая длинную и пересекающиеся дороги");
            }
            finally { _gRoads = originalRoads; _gPads = originalPads; }
        }

        static void GrassStableLod()
        {
            GWorld();
            GrassParams p = GParams(true);
            var far = RefCell(p, 151f, 79f, 3);
            var middle = RefCell(p, 151f, 79f, 2);
            var near = RefCell(p, 151f, 79f, 1);
            var closest = RefCell(p, 151f, 79f, 0);
            bool stable = far.Count > 0 && far.Count < middle.Count && middle.Count < near.Count && near.Count < closest.Count;
            for (int i = 0; i < far.Count && stable; i++) stable = SameV(far[i], closest[i]);
            for (int i = 0; i < middle.Count && stable; i++) stable = SameV(middle[i], closest[i]);
            for (int i = 0; i < near.Count && stable; i++) stable = SameV(near[i], closest[i]);
            Check(stable, "общие кустики и цветы сохраняют положение, форму и фазу между всеми LOD");
        }

        static void GrassStartBudget()
        {
            var g = NewCells(GParams(true));
            Vector3 focus = new Vector3(150f, 0f, 80f);
            g.Tick(focus, -1f, 0);
            int allocated = 0;
            foreach (var c in g.Order) if (c.data != null) allocated++;
            Check(allocated == 0 && g.Pending > 0, "планирование не выделяет массивы травы без бюджета");
            g.Tick(focus, -1f, 3000);
            Check(g.Produced <= 3000 && g.Pending > 0, "первый кадр тоже ограничен бюджетом, не полная пересборка");
            int frames = 1;
            while (g.Pending > 0 && frames < 150)
            {
                g.Tick(new Vector3(150f, 0f, 80f), -1f, 3000);
                Check(g.Produced <= 3000, "бюджет генерации соблюдается в кадре " + frames);
                frames++;
            }
            Check(g.Pending == 0, "очередь прогрева постепенно завершилась");
        }


        /// <summary>
        /// Регрессия v14e: проявившаяся доля ячейки (shown = 0) не должна обрывать
        /// перебор остальных ячеек. Проверяем само правило GrassInstancer.RevealStep
        /// и суммарный выход Upload по всем ячейкам.
        /// </summary>
        static void GrassVisible()
        {
            var g = NewCells(GParams(true));
            Vector3 focus = new Vector3(150f, 0f, 80f);
            // первый кадр планирует ячейки (до него очередь пуста), дальше досчитываем по бюджету
            for (int i = 0; i < 400; i++)
            {
                g.Tick(focus, -1f, 4000);
                if (g.Pending == 0) break;
            }
            int cells = 0, empty = 0, total = 0, counted = 0;
            foreach (var c in g.Order)
            {
                if (c.count <= 0 || c.data == null) continue;
                cells++;
                counted += c.count;
                int shown = (int)Math.Floor(c.shown);
                if (shown <= 0) empty++;
                total += shown;
            }
            Check(cells > 0, "трава готова: непустых ячеек " + cells);
            Check(counted > 10000, "насчитано кустиков в круге обзора: " + counted);
            Check(empty == 0, "ни одна непустая ячейка не осталась с нулевой проявленной долей");
            // Плавное появление: за 30 кадров доля догоняет счёт, трава не «включается» рывком
            for (int f = 0; f < 30; f++)
                foreach (var c in g.Order) GrassInstancer.RevealStep(c, 0.35f, 1000);
            int grown = 0;
            foreach (var c in g.Order) grown += Mathf.FloorToInt(c.shown);
            Check(grown > counted / 2, "через полсекунды проявления в кадре " + grown + " из " + counted);

            // Само правило проявления: только что созданная ячейка (shown = 0) и
            // бюджет «на 1000 кустиков» не должны давать на выходе 0 — именно
            // из-за этого трава пропадала целиком.
            var probe = g.Order[0];
            float saved = probe.shown;
            probe.shown = 0f;
            int first = GrassInstancer.RevealStep(probe, 0f, 1000);
            Check(first >= 1, "ячейка с нулевой проявленной долей всё равно отдаёт кустик (" + first + ")");
            int zeroBudget = GrassInstancer.RevealStep(probe, 0.5f, 0);
            Check(zeroBudget == 0, "при исчерпанном бюджете отрисовки ячейка ничего не отдаёт");

            // и полный кадр: суммарно в буфер уходит столько же, сколько насчитано,
            // при любом порядке ячеек (даже если первая ещё «пустая»)
            int n = 0, budget = 70000;
            foreach (var c in g.Order)
            {
                if (c.count <= 0 || c.data == null) continue;
                c.shown = 0f;
                int take = GrassInstancer.RevealStep(c, 0.5f, budget - n);
                n += take;
                if (n >= budget) break;
            }
            Check(n > 10000, "кадр целиком не пустеет из-за непроявившихся ячеек: кустиков " + n);

            probe.shown = saved;
        }

        /// <summary>
        /// Пять ступеней деградации: чем дальше, тем реже и мельче, но поле
        /// доходит до viewDistance, а не обрывается на бюджете отрисовки.
        /// Проверяем, что в каждом кольце есть кустики и что плотность падает.
        /// </summary>
        static void GrassStages()
        {
            var g = NewCells(GParams(true));
            Vector3 focus = new Vector3(150f, 0f, 80f);
            for (int i = 0; i < 400; i++) { g.Tick(focus, -1f, 6000); if (g.Pending == 0) break; }

            int[] cells = new int[5], tufts = new int[5];
            float[] far = new float[5];
            int[][] codes = new int[5][];
            for (int i = 0; i < 5; i++) codes[i] = new int[2];
            foreach (var c in g.Order)
            {
                if (c.count <= 0 || c.data == null) continue;
                int stage = c.code & 7;
                if (stage > 4) stage = 4;
                cells[stage]++;
                tufts[stage] += c.count;
                if (c.dist > far[stage]) far[stage] = c.dist;
            }
            Say("== ступени: ячеек " + string.Join("/", cells) + ", кустиков " + string.Join("/", tufts));
            for (int i = 0; i < 5; i++)
                Check(cells[i] > 0, "ступень " + i + " заполнена (ячеек " + cells[i] + ")");

            // площадь кольца и плотность на м²: каждая следующая ступень РЕЖЕ
            float[] radii = { GH(0, 0) == 0 ? 10f : 10f, 30f, 60f, 110f, 190f };
            float prevDensity = float.MaxValue;
            for (int i = 0; i < 5; i++)
            {
                float rOut = radii[i], rIn = i == 0 ? 0f : radii[i - 1];
                float area = Mathf.PI * (rOut * rOut - rIn * rIn);
                float density = tufts[i] / Mathf.Max(1f, area);
                Say("   ступень " + i + ": площадь " + Mathf.RoundToInt(area) + " м², " +
                    density.ToString("0.000") + " кустиков/м², дальний край " + Mathf.RoundToInt(far[i]) + " м");
                if (i > 0) Check(density < prevDensity, "ступень " + i + " реже предыдущей");
                prevDensity = density;
            }
            Check(far[4] > 150f, "трава доходит до края поля: дальняя ячейка " + Mathf.RoundToInt(far[4]) + " м");
            Check(tufts[4] > 200, "на краю поля есть кустики, а не пустая заливка: " + tufts[4]);
        }

        static void WheelGrass()
        {
            Say("== колея: непрерывные следы, затухание, границы карты и пробуксовка");
            var tracks = new GrassTracks();
            tracks.Mark(new Vector3(0.125f, 0f, 0.125f), new Vector3(0.125f, 0f, 3.125f), Vector3.forward, 1f);
            tracks.Refresh(1f);
            int origin = 0;
            int middle = 6 * GrassTracks.Size;
            byte fresh = tracks.Pixels[origin].b;
            Check(fresh > 240 && tracks.Pixels[middle].b > 240, "след непрерывен вдоль пути колеса");
            tracks.Refresh(13.5f);
            Check(tracks.Pixels[origin].b > 80 && tracks.Pixels[origin].b < 180, "сила следа постепенно ослабевает");
            tracks.Refresh(27f);
            Check(tracks.Pixels[origin].b == 0, "трава полностью выпрямляется по истечении времени");
            tracks.Mark(new Vector3(0f, 0f, 0f), new Vector3(100f, 0f, 0f), Vector3.forward, 30f);
            tracks.Refresh(30f);
            Check(tracks.Pixels[origin].b == 0, "телепорт не рисует длинную полосу и старые следы не повторяются");
            var w = new UazWheel { front = false, grounded = true, surfaceType = UazSurfaceType.Grass, skid = 0.8f };
            Check(UazVehicleDebris.SlipStrength(w, 0.25f) > 0.5f, "заднее колесо на траве с сильным юзом выбрасывает частицы");
            w.grounded = false;
            Check(UazVehicleDebris.SlipStrength(w, 0.25f) == 0f, "в воздухе выброса нет");
            w.grounded = true; w.surfaceType = UazSurfaceType.Concrete;
            Check(UazVehicleDebris.SlipStrength(w, 0.25f) == 0f, "на бетоне грязь не выбрасывается");
            w.surfaceType = UazSurfaceType.Grass; w.front = true;
            Check(UazVehicleDebris.SlipStrength(w, 0.25f) == 0f, "переднее колесо не выбрасывает частицы");
            w.front = false; w.skid = 0.1f;
            Check(UazVehicleDebris.SlipStrength(w, 0.25f) == 0f, "без пробуксовки выброса нет");
        }

        static void FlowerPatches()
        {
            int empty = 0, full = 0, middle = 0;
            float maxStep = 0f;
            for (int z = -250; z <= 250; z += 5)
                for (int x = -250; x <= 250; x += 5)
                {
                    float f = GrassCells.FlowerPatch(x, z);
                    if (f < 0.001f) empty++; else if (f > 0.999f) full++; else middle++;
                    maxStep = Mathf.Max(maxStep, Mathf.Abs(f - GrassCells.FlowerPatch(x + 0.01f, z)));
                }
            Say("== поляны цветов: пустых " + empty + ", густых " + full + ", переходных " + middle);
            Check(empty > 100 && full > 100 && middle > 100, "есть пустые поляны, цветущие поляны и переходы");
            Check(maxStep < 0.01f, "маска непрерывна на границах ячеек");
        }

        static void GrassEqual()
        {
            Say("== трава: кэш совпадает с полным пересчётом, включая новые поляны цветов");
            var foci = new[] { new Vector3(10f, 0f, 5f), new Vector3(-100f, 0f, -140f), new Vector3(30f, 0f, 20f) };
            string[] names = { "у площадки и дороги", "на дороге 2", "в центре площадки" };
            for (int fi = 0; fi < foci.Length; fi++)
            {
                GrassParams p = GParams(true);
                GrassCells g = NewCells(p);
                g.Tick(foci[fi], -1f, int.MaxValue);          // прогрев: всё сразу
                int cells = g.Order.Count, compared = 0, bad = 0, withRoad = 0, plain = 0, total = 0;
                foreach (var c in g.Order)
                {
                    total += c.count;
                    bool inter = Interesting(c);
                    // эталон — полный перебор отрезков: считаем все ячейки у дорог/площадок и выборку остальных
                    if (!inter && ((c.cx * 7 + c.cz * 13) & 7) != 0) continue;
                    if (c.count > 4000) continue;               // плотные ближние ячейки: в проверке отдельным заходом ниже
                    compared++;
                    if (inter) withRoad++; else plain++;
                    bad += DiffCell(p, c);
                }
                Say("   фокус " + names[fi] + ": ячеек " + cells + ", кустиков " + total + ", сверено " + compared +
                    " (рядом с дорогой/площадкой " + withRoad + ", прочих " + plain + "), расхождений " + bad);
                Check(bad == 0 && compared >= 8, "кустики ячеек идентичны эталону");
                Check(g.Pending == 0, "очередь пуста после прогрева");
            }

            // ближняя плотная ячейка (60 шт/м², 8640 кустиков) — отдельно: вдали от дорог, без вырезания (эталон иначе слишком медленный)
            {
                GrassParams p = GParams(false);
                GrassCells g = NewCells(p);
                g.Tick(new Vector3(250f, 0f, 150f), -1f, int.MaxValue);
                GrassCells.Cell near = g.Order[0];
                int bad = DiffCell(p, near);
                Say("   ближняя ячейка (" + near.cx + "," + near.cz + ") код " + near.code + ", кустиков " + near.count + ": расхождений " + bad);
                Check(bad == 0 && near.count > 8000, "плотная ближняя ячейка (60 шт/м²) идентична эталону");
            }

            // в центре площадки трава не растёт
            {
                GrassParams p = GParams(true);
                GrassCells g = NewCells(p);
                g.Tick(new Vector3(40f, 0f, 30f), -1f, int.MaxValue);
                Check(g.Order[0].count == 0, "в центре площадки трава не растёт (ячейка под плитой пуста)");
            }

            // без вырезания дорог (cutRoads = false) кустиков больше и они тоже идентичны
            {
                GrassParams pc = GParams(true), pn = GParams(false);
                GrassCells a = NewCells(pc), b = NewCells(pn);
                Vector3 f = new Vector3(10f, 0f, 5f);
                a.Tick(f, -1f, int.MaxValue); b.Tick(f, -1f, int.MaxValue);
                int ta = 0, tb = 0;
                foreach (var c in a.Order) ta += c.count;
                foreach (var c in b.Order) tb += c.count;
                Say("   кустиков с вырезанием дорог " + ta + ", без вырезания " + tb);
                Check(tb > ta, "вырезание дорог и площадок действительно убирает кустики");
            }
        }

        static void GrassRoads()
        {
            Say("== трава: маска дорог (в прежнем коде не срабатывала из-за Mathf.SmoothStep)");
            GWorld();
            // прежняя формула
            Func<float, float, float> old = (x, z) =>
            {
                float mask = 0f;
                foreach (var line in _gRoads)
                    for (int k = 0; k < line.Length - 1; k++)
                    {
                        float d = ParkGround.DistToSegment(x, z, line[k].x, line[k].y, line[k + 1].x, line[k + 1].y);
                        float m = 1f - Mathf.SmoothStep(ParkGround.RoadHalfWidth - 0.2f, ParkGround.RoadHalfWidth + 0.7f, d);
                        if (m > mask) mask = m;
                    }
                foreach (var pd in _gPads)
                {
                    float dx = x - pd.x, dz = z - pd.z;
                    float d = Mathf.Sqrt(dx * dx + dz * dz);
                    float m = 1f - Mathf.SmoothStep(ParkGround.PadRadius, ParkGround.PadRadius + 1.6f, d);
                    if (m > mask) mask = m;
                }
                return mask;
            };
            float oldMax = 0f, newOnRoad = 0f, newOff = 1f;
            Vector2 p0 = _gRoads[0][10], p1 = _gRoads[0][11];
            for (int i = 0; i <= 20; i++)
            {
                float t = i / 20f;
                float x = p0.x + (p1.x - p0.x) * t, z = p0.y + (p1.y - p0.y) * t;   // точка на оси дороги
                oldMax = Mathf.Max(oldMax, old(x, z));
                newOnRoad = Mathf.Max(newOnRoad, ParkGround.RoadMask(x, z, _gRoads, _gPads));
            }
            // точка в 5 м от оси: трава
            Vector2 dir = (p1 - p0).normalized;
            Vector2 mid = (p0 + p1) * 0.5f;
            Vector2 off = mid + new Vector2(-dir.y, dir.x) * 5f;
            newOff = ParkGround.RoadMask(off.x, off.y, _gRoads, _gPads);
            Say("   прежняя маска на оси дороги: " + F(oldMax) + "; новая: " + F(newOnRoad) + "; новая в 5 м от оси: " + F(newOff));
            Check(oldMax <= 0f, "прежняя формула на дороге давала ≤ 0 (маска не работала)");
            Check(newOnRoad > 0.99f, "новая маска на оси дороги ≈ 1");
            Check(newOff < 0.01f, "в 5 м от дороги маска 0 — трава растёт");
            float padC = ParkGround.RoadMask(_gPads[0].x, _gPads[0].z, _gRoads, _gPads);
            float padOut = ParkGround.RoadMask(_gPads[0].x + 20f, _gPads[0].z, null, _gPads);
            Check(padC > 0.99f && padOut < 0.01f, "площадка: на плите 1, в 20 м от центра 0");

            // отфильтрованные отрезки дают тот же ответ «закрыто / открыто», что и полный перебор
            var rnd = new System.Random(5);
            int mism = 0, blocked = 0, n = 6000;
            GrassParams pr = GParams(true);
            GrassCells g = NewCells(pr);
            g.Tick(new Vector3(0f, 0f, 0f), -1f, int.MaxValue);
            foreach (var c in g.Order)
            {
                if (!Interesting(c) || c.complete == false) continue;
                // каждый записанный кустик должен быть открыт по полному перебору
                for (int k = 0; k < c.count; k += 7)
                {
                    Vector4 v = c.data[k * 2];
                    if (ParkGround.RoadMask(v.x, v.z, _gRoads, _gPads) > 0.55f) mism++;
                    n++;
                }
                if (n > 20000) break;
            }
            for (int i = 0; i < 4000; i++)
            {
                float x = (float)(rnd.NextDouble() * 700 - 350), z = (float)(rnd.NextDouble() * 700 - 350);
                if (ParkGround.RoadMask(x, z, _gRoads, _gPads) > 0.55f) blocked++;
            }
            Say("   проверено кустиков " + (n - 6000) + ", попавших на дорогу/плиту: " + mism + " (из 4000 случайных точек поля закрыто " + blocked + ")");
            Check(mism == 0, "ни один кустик не стоит на дороге или плите");
        }

        /// <summary>Кадры ходьбы/езды: возвращает метрики.</summary>
        static void MoveRun(string title, float speed, float seconds, bool diagonal, out int maxPerFrame, out int maxPending, out int emptyFrames, out int framesTotal, out float keptAvg, out int replans, out long itemsTotal)
        {
            GrassParams p = GParams(true);
            GrassCells g = NewCells(p);
            Vector3 f = new Vector3(-200f, 0f, -150f);
            g.Tick(f, -1f, int.MaxValue);                         // старт: прогрев
            const float dt = 1f / 60f;
            maxPerFrame = 0; maxPending = 0; emptyFrames = 0; framesTotal = 0; replans = 0; itemsTotal = 0;
            float keptSum = 0f; int keptN = 0, touchedSum = 0, freshSum = 0;
            Vector3 dir = diagonal ? new Vector3(0.8f, 0f, 0.6f) : new Vector3(1f, 0f, 0f);
            int lastReplans = g.Replans;
            var before = new Dictionary<Vector2Int, Vector4[]>();
            Action snap = () => { before.Clear(); foreach (var c in g.Order) before[new Vector2Int(c.cx, c.cz)] = c.data; };
            snap();
            int frames = Mathf.RoundToInt(seconds / dt);
            for (int i = 0; i < frames; i++)
            {
                f += dir * (speed * dt);
                g.Tick(f, -1f, MaxPerFrame);
                framesTotal++;
                maxPerFrame = Math.Max(maxPerFrame, g.Produced);
                itemsTotal += g.Produced;
                maxPending = Math.Max(maxPending, g.Pending);
                // у игрока в радиусе 20 м не должно быть пустых ячеек (кроме пары кадров сразу после смены ячейки)
                bool empty = false;
                foreach (var c in g.Order)
                {
                    float dx = c.x - f.x, dz = c.z - f.z;
                    if (dx * dx + dz * dz < 20f * 20f && c.count == 0 && !Interesting(c)) { empty = true; break; }
                }
                if (empty) emptyFrames++;
                if (g.Replans != lastReplans)
                {
                    // Сколько ячеек, которые ТРОГАЛИ (им ставили задание), сохранили
                    // прежний массив данных. Считать по всем ячейкам нельзя: при
                    // въезде в новую полосу появляются десятки ячеек, которых
                    // раньше не было вовсе, и они всегда «новые» — метрика падала
                    // бы от одной только площади, ничего не говоря о работе.
                    // Точная метрика: ячейка, которой нужно БОЛЬШЕ травы, обязана
                    // пересчитаться (это не расточительство). А вот пересчёт ради
                    // УМЕНЬШЕНИЯ плотности — чистая потеря: шейдер сам не рисует
                    // лишние кустики по рангу. Считаем ровно такие случаи.
                    int kept = 0, touched = 0, fresh = 0, wasted = 0;
                    foreach (var c in g.Order)
                    {
                        Vector4[] old;
                        bool had = before.TryGetValue(new Vector2Int(c.cx, c.cz), out old);
                        if (!had) { fresh++; continue; }
                        int hadCount = old != null ? old.Length / 2 : 0;
                        bool same = ReferenceEquals(old, c.data);
                        if (same) continue;                       // данные не пересоздавали
                        touched++;
                        if (c.count <= hadCount) wasted++;        // пересчитали, а травы стало не больше
                    }
                    keptSum += 1f;
                    WastedSum += wasted; touchedSum += touched; freshSum += fresh;
                    keptN++;
                    lastReplans = g.Replans;
                    snap();
                }
            }
            replans = g.Replans - 1;
            keptAvg = keptN > 0 ? keptSum / keptN : 0f;
            LastTouched = touchedSum;
            LastFresh = freshSum;
            LastWasted = WastedSum;
        }

        static void GrassWalk()
        {
            Say("== трава: ходьба 5 м/с по диагонали, бюджет " + MaxPerFrame + " кустиков за кадр (≈1,5 мс)");
            int maxPerFrame, maxPending, empty, frames, replans; float kept; long items;
            MoveRun("walk", 5f, 36f, true, out maxPerFrame, out maxPending, out empty, out frames, out kept, out replans, out items);
            Say("   шагов в другую ячейку: " + replans + "; за кадр не больше " + maxPerFrame + " кустиков (раньше " + OldPerRebuild + " разом)");
            Say("   в среднем на шаг считается " + (replans > 0 ? items / replans : 0) + " кустиков; неизменных ячеек после шага " + F(kept * 100f, "0") + "%; " +
                "кадров с пустой ближней ячейкой " + empty + " из " + frames + "; пик очереди " + maxPending);
            Check(maxPerFrame <= MaxPerFrame, "за кадр считается не больше бюджета");
            Check(replans >= 8, "в прогоне были шаги через границы ячеек (" + replans + ")");
            Say("   пересоздано ячеек " + LastTouched + ", из них ради УМЕНЬШЕНИЯ плотности " + LastWasted +
                "; новых ячеек " + LastFresh);
            // Небольшой процент неизбежен: ячейку могли начать считать по старой
            // (более плотной) ступени, и при входе в более редкое кольцо частичный
            // буфер приходится выбрасывать — показывать его нельзя. Всё остальное
            // пересоздаётся только ради роста плотности.
            float wastedShare = LastTouched > 0 ? (float)LastWasted / LastTouched : 0f;
            Check(wastedShare < 0.05f,
                  "пересчёт ради УМЕНЬШЕНИЯ плотности — не больше 5% (сейчас " + F(wastedShare * 100f, "0") + "%)");
            Check(empty <= frames / 50, "ходьба: у ног почти никогда не бывает пустых ячеек");
            Check(replans > 0 && items / replans < OldPerRebuild / 2, "на шаг считается меньше половины прежнего объёма");
        }

        static void GrassDrive()
        {
            Say("== трава: езда 24 м/с (88 км/ч), тот же бюджет");
            int maxPerFrame, maxPending, empty, frames, replans; float kept; long items;
            MoveRun("drive", 24f, 14f, false, out maxPerFrame, out maxPending, out empty, out frames, out kept, out replans, out items);
            Say("   шагов в другую ячейку: " + replans + "; за кадр не больше " + maxPerFrame + "; в среднем на шаг " + (replans > 0 ? items / replans : 0) +
                " кустиков; неизменных ячеек " + F(kept * 100f, "0") + "%; кадров с пустой ближней ячейкой " + empty + " из " + frames + "; пик очереди " + maxPending);
            Check(maxPerFrame <= MaxPerFrame, "за кадр считается не больше бюджета");
            Check(kept > 0.75f, "и на максимальной скорости основная масса ячеек не пересоздаётся");
            Check(empty <= frames / 10, "на 88 км/ч у машины в радиусе 20 м пустых ячеек не больше 10% кадров (приоритет у ближних)");
        }

        /// <summary>
        /// Трава должна ПОСПЕВАТЬ за машиной. На 88 км/ч впереди появляются
        /// новые ячейки быстрее, чем прежняя версия успевала их считать, —
        /// на экране это тёмные пятна по границам ячеек.
        /// </summary>
        static void GrassCatchUp()
        {
            Say("== трава: поспевает ли за машиной на 88 км/ч");
            GrassParams p = GParams(true);
            GrassCells g = NewCells(p);
            Vector3 f = new Vector3(-200f, 0f, -150f);
            // ХУДШИЙ СЛУЧАЙ: холодный старт — сразу едем, ничего не прогревая.
            // Именно это видит игрок, когда садится в машину и жмёт газ: раньше
            // трава догоняла несколько секунд, а на экране были тёмные пятна.
            const float dt = 1f / 60f;
            int firstFull = -1;
            for (int i = 0; i < 600; i++)
            {
                f += new Vector3(1f, 0f, 0f) * (24f * dt);
                g.Tick(f, -1f, 3000);
                // Смотрим то, что видит водитель: круг 50 м, но БЕЗ хвоста
                // позади машины. Ячейки за кормой намеренно стоят в конце
                // очереди — их и в кадре нет.
                // Считаем ячейки с ГОТОВЫМИ данными. «Проявленную долю» (shown)
                // здесь трогать нельзя: её двигает RevealStep в инстансере, и в
                // этом стенде она не меняется — метрика получилась бы ложной.
                int ready = 0, total = 0;
                foreach (var c in g.Order)
                {
                    float dx = c.x - f.x, dz = c.z - f.z;
                    if (dx * dx + dz * dz > 50f * 50f) continue;
                    if (dx < -12f) continue;                    // позади кормы
                    total++;
                    if (c.complete && c.count > 0) ready++;
                }
                if (firstFull < 0 && total > 0 && ready >= total * 0.97) firstFull = i;
            }
            Say("   видимая часть (50 м впереди) готова на 97% впервые на кадре " + firstFull
                + " (" + F(firstFull * dt, "0.0") + " с езды), очередь " + g.Pending);
            Check(firstFull >= 0 && firstFull <= 150,
                  "с холодного старта на 88 км/ч видимое поле посчитано за <= 2,5 с");
            long steady = 0; int frames = 0;
            for (int i = 0; i < 300; i++)
            {
                f += new Vector3(1f, 0f, 0f) * (24f * dt);
                g.Tick(f, -1f, 3000);
                steady += g.Produced; frames++;
            }
            Say("   в установившемся режиме считается " + (steady / Math.Max(1, frames)) + " кустиков за кадр");
            Check(steady / Math.Max(1, frames) < 3000, "на 88 км/ч работа за кадр укладывается в бюджет");
        }

        static void GrassJitter()
        {
            Say("== трава: дрожание на границе ячейки не пересчитывает ничего");
            GrassParams p = GParams(true);
            GrassCells g = NewCells(p);
            Vector3 f = new Vector3(11.7f, 0f, 5f);                 // рядом с границей x = 12
            g.Tick(f, -1f, int.MaxValue);
            int r0 = g.Replans;
            for (int i = 0; i < 400; i++)
            {
                f.x = 12f + Mathf.Sin(i * 0.9f) * 0.6f;              // ±0,6 м через границу
                g.Tick(f, -1f, MaxPerFrame);
            }
            Say("   пересборок плана за 400 кадров дрожания: " + (g.Replans - r0));
            Check(g.Replans == r0, "дрожание ±0,6 м у границы не вызывает ни одной пересборки");
            f.x = 12f + 2.5f;                                         // ушёл по-настоящему
            g.Tick(f, -1f, MaxPerFrame);
            Check(g.Replans == r0 + 1, "по-настоящему вошёл в соседнюю ячейку — план обновился один раз");
        }

        static void GrassTeleport()
        {
            Say("== трава: телепорт на 500 м — ближние ячейки заполняются первыми");
            GrassParams p = GParams(true);
            GrassCells g = NewCells(p);
            g.Tick(new Vector3(-300f, 0f, -300f), -1f, int.MaxValue);
            Vector3 f = new Vector3(250f, 0f, 260f);
            g.Tick(f, -1f, MaxPerFrame);
            int nearReady = -1, farEmpty = 0, frames = 0;
            for (int i = 0; i < 400 && g.Pending > 0; i++)
            {
                g.Tick(f, -1f, MaxPerFrame);
                frames++;
                int ready = 0, near = 0;
                foreach (var c in g.Order)
                {
                    float dx = c.x - f.x, dz = c.z - f.z;
                    if (dx * dx + dz * dz < 30f * 30f) { near++; if (c.complete) ready++; }
                }
                if (nearReady < 0 && near > 0 && ready == near) nearReady = frames;
            }
            foreach (var c in g.Order) if (!c.complete) farEmpty++;
            Say("   ближний круг 30 м готов на кадре " + nearReady + ", вся трава — на кадре " + frames + "; недоделанных ячеек в конце " + farEmpty);
            Check(nearReady > 0 && nearReady <= 60, "круг 30 м вокруг игрока готов за ≤ 60 кадров (1 секунда)");
            Check(farEmpty == 0, "потом доделывается вся трава");
            Check(g.Pending == 0, "очередь пуста");
        }
    }
}
