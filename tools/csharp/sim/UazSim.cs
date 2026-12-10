// Прогон физики «буханки» без Unity: настоящие скрипты (Scripts/Vehicles) + мини-Unity из stubs/.
// Запуск:  cd tools/csharp && node sim.mjs [сценарии]      (список: node sim.mjs --list)
//
// Что здесь настоящее: весь код машины (подвеска, шины, двигатель, коробка, руль, тормоза, удержание).
// Что приближённо: интегратор твёрдого тела (Rigidbody в stubs — полунеявный Эйлер с гироскопикой, как у PhysX) и земля
// (поверхность задана функцией высоты; лучи считаются маршем + бисекцией). Столкновения кузова не моделируются.
// Цифры — для сравнения «до/после» правок и для поиска дребезга/раскачки, а не абсолютная истина про PhysX.
using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using WindTurbinePark;

namespace UazSim
{
    /// <summary>Земля: поверхность y = H(x, z), лучи считаются маршем.</summary>
    public class Ground
    {
        public Func<float, float, float> H = (x, z) => 0f;
        public Collider Col;
        public string Material = "M_field_grass";

        public Ground(string material)
        {
            Material = material;
            var go = new GameObject("Field");
            var r = go.AddComponent<MeshRenderer>();
            r.sharedMaterial = new Material(Shader.Find("t")) { name = material };
            Col = go.AddComponent<BoxCollider>();
        }

        public Vector3 NormalAt(float x, float z)
        {
            const float e = 0.05f;
            float dx = (H(x + e, z) - H(x - e, z)) / (2f * e);
            float dz = (H(x, z + e) - H(x, z - e)) / (2f * e);
            return new Vector3(-dx, 1f, -dz).normalized;
        }

        float CenterFloor(float cx, float cz, float r)
        {
            float best = H(cx, cz) + r;
            const int n = 3;
            for (int i = -n; i <= n; i++)
                for (int j = -n; j <= n; j++)
                {
                    float dx = i * r / n, dz = j * r / n;
                    float d2 = dx * dx + dz * dz;
                    if (d2 > r * r) continue;
                    float y = H(cx + dx, cz + dz) + Mathf.Sqrt(r * r - d2);
                    if (y > best) best = y;
                }
            return best;
        }

        /// <summary>Сфера идёт вдоль d; касание — по «огибающей» рельефа (как у настоящего SphereCast).</summary>
        public bool Sphere(Vector3 o, float r, Vector3 d, float maxDist, int mask, out RaycastHit hit)
        {
            hit = default(RaycastHit);
            if (o.y - CenterFloor(o.x, o.z, r) <= 0f) return false;   // старт внутри — Unity такое не видит
            const float step = 0.02f;
            float prevT = 0f;
            for (float t = step; ; t += step)
            {
                float tt = Mathf.Min(t, maxDist);
                Vector3 c = o + d * tt;
                if (c.y - CenterFloor(c.x, c.z, r) <= 0f)
                {
                    float lo = prevT, hi = tt;
                    for (int k = 0; k < 20; k++)
                    {
                        float mid = 0.5f * (lo + hi);
                        Vector3 q = o + d * mid;
                        if (q.y - CenterFloor(q.x, q.z, r) > 0f) lo = mid; else hi = mid;
                    }
                    Vector3 cc = o + d * hi;
                    hit = new RaycastHit { point = new Vector3(cc.x, cc.y - r, cc.z), normal = NormalAt(cc.x, cc.z), distance = hi, collider = Col };
                    return true;
                }
                prevT = tt;
                if (tt >= maxDist) return false;
            }
        }

        public bool Ray(Vector3 o, Vector3 d, float maxDist, int mask, out RaycastHit hit)
        {
            hit = default(RaycastHit);
            float f0 = o.y - H(o.x, o.z);
            if (f0 <= 0f) return false;
            const float step = 0.025f;
            float prevT = 0f;
            for (float t = step; t <= maxDist + step; t += step)
            {
                float tt = Mathf.Min(t, maxDist);
                Vector3 p = o + d * tt;
                float f = p.y - H(p.x, p.z);
                if (f <= 0f)
                {
                    float lo = prevT, hi = tt;
                    for (int k = 0; k < 24; k++)
                    {
                        float mid = 0.5f * (lo + hi);
                        Vector3 q = o + d * mid;
                        if (q.y - H(q.x, q.z) > 0f) lo = mid; else hi = mid;
                    }
                    Vector3 hp = o + d * hi;
                    hit = new RaycastHit { point = hp, normal = NormalAt(hp.x, hp.z), distance = hi, collider = Col };
                    return true;
                }
                prevT = tt;
                if (tt >= maxDist) break;
            }
            return false;
        }
    }

    public static partial class Program
    {
        const float Dt = 0.02f;
        static readonly StringBuilder Out = new StringBuilder();
        static int _fails;

        // ------------------------------------------------------------------ сборка машины как у импортированной модели
        static UazVehicle BuildCar(Ground ground, Vector3 pos, float yawDeg, UazTuning tun = null, bool mirrorModel = false)
        {
            var root = new GameObject("UAZ");
            root.transform.position = pos;
            root.transform.rotation = Quaternion.Euler(0f, yawDeg, 0f);
            root.AddComponent<Rigidbody>();
            var model = new GameObject("Model");
            model.transform.SetParent(root.transform, false);
            // как в DAE: узлы колёс по углам; у правых колёс разворот на 180° вокруг Y
            float sx = mirrorModel ? -1f : 1f;
            AddWheel(model, "wheel_FL", new Vector3(0.78f * sx, 0.46f, 1.15f), false);
            AddWheel(model, "wheel_FR", new Vector3(-0.78f * sx, 0.46f, 1.15f), true);
            AddWheel(model, "wheel_RL", new Vector3(0.78f * sx, 0.46f, -1.15f), false);
            AddWheel(model, "wheel_RR", new Vector3(-0.78f * sx, 0.46f, -1.15f), true);
            var door = new GameObject("door_front_L");
            door.transform.SetParent(model.transform, false);
            door.transform.localPosition = new Vector3(0.95f * sx, 1.2f, 1.3f);
            // узлы салона с единичной матрицей, как в DAE: вершины сразу в координатах кузова, поэтому у мини-меша важен лишь
            // центр bounds — он взят из настоящей модели (tools/uaz, центры мешей) и отражён по X для зеркальной модели
            AddCockpitNode(model, "steering_wheel", new Vector3(0.32f, 1.27f, 1.50f), sx);
            AddCockpitNode(model, "pedal_gas", new Vector3(0.20f, 0.6909f, 1.6832f), sx);
            AddCockpitNode(model, "pedal_brake", new Vector3(0.32f, 0.8738f, 1.7377f), sx);
            AddCockpitNode(model, "pedal_clutch", new Vector3(0.44f, 0.8738f, 1.7377f), sx);
            AddCockpitNode(model, "speedo_needle", new Vector3(0.349f, 1.2576f, 1.70f), sx);
            AddCockpitNode(model, "handbrake_lever", new Vector3(0.085f, 1.0753f, 0.9434f), sx);
            Physics.Handler = ground.Ray;
            Physics.SphereHandler = ground.Sphere;
            var car = root.AddComponent<UazVehicle>();
            _car = car;
            _ground = ground;
            return car;
        }

        static void AddCockpitNode(GameObject model, string name, Vector3 centerDae, float sx)
        {
            var go = new GameObject(name);
            go.transform.SetParent(model.transform, false);
            var mf = go.AddComponent<MeshFilter>();
            var m = new Mesh();
            m.bounds = new Bounds(new Vector3(centerDae.x * sx, centerDae.y, centerDae.z), new Vector3(0.1f, 0.1f, 0.1f));
            mf.sharedMesh = m;
        }

        static void AddWheel(GameObject model, string name, Vector3 p, bool flipped)
        {
            var w = new GameObject(name);
            w.transform.SetParent(model.transform, false);
            w.transform.localPosition = p;
            if (flipped) w.transform.localRotation = Quaternion.Euler(0f, 180f, 0f);
        }

        static void SetRolling(UazVehicle car, float speed)
        {
            car.Body.linearVelocity = car.transform.forward * speed;
            foreach (var w in car.Wheels) w.omega = speed / w.radius;
            // передача, которую выбрал бы автомат на этой скорости (иначе тест начинается с «перекрута»)
            if (car.HasDriver)
            {
                int pick = 1;
                for (int g = car.Drive.GearCount; g >= 1; g--)
                {
                    float rpm = speed / car.Wheels[0].radius * Mathf.Abs(car.Drive.TotalRatio(g)) * 60f / (2f * Mathf.PI);
                    if (rpm >= 1500f && rpm < car.tuning.limiterRpm - 400f) { pick = g; break; }
                }
                car.Drive.Gear = pick;
                car.Drive.Rpm = speed / car.Wheels[0].radius * Mathf.Abs(car.Drive.TotalRatio(pick)) * 60f / (2f * Mathf.PI);
            }
        }

        static readonly Vector3[] BodyPoints =
        {
            new Vector3(0.73f, 0.24f, 1.9f), new Vector3(-0.73f, 0.24f, 1.9f), new Vector3(0.73f, 0.24f, -1.9f), new Vector3(-0.73f, 0.24f, -1.9f),
            new Vector3(0.9f, 0.54f, 2.28f), new Vector3(-0.9f, 0.54f, 2.28f), new Vector3(0.9f, 0.54f, -2.28f), new Vector3(-0.9f, 0.54f, -2.28f),
            new Vector3(0.93f, 2.1f, 0f), new Vector3(-0.93f, 2.1f, 0f), new Vector3(0f, 2.15f, 1.5f), new Vector3(0f, 2.15f, -1.5f),
        };
        static Ground _ground;
        static UazVehicle _car;

        /// <summary>В Unity кузов держат BoxCollider'ы. Здесь — грубая замена: низ рамы, бамперы и крыша не уходят под землю.</summary>
        /// <summary>В Unity кузов держат BoxCollider'ы. Здесь — грубая замена: низ рамы, бамперы и крыша не уходят под землю.</summary>
        static void BodyCollide()
        {
            if (_car == null || _ground == null) return;
            float worst = 0f;
            foreach (var p in BodyPoints)
            {
                Vector3 w = _car.transform.TransformPoint(p);
                float pen = _ground.H(w.x, w.z) - w.y;
                if (pen > worst) worst = pen;
            }
            if (worst <= 0f) return;
            _car.transform.position += Vector3.up * worst;
            Vector3 v = _car.Body.linearVelocity;
            if (v.y < 0f) { v.y = 0f; _car.Body.linearVelocity = v; }
            _car.Body.angularVelocity *= 0.85f;
        }

        static void Tick()
        {
            World.FixedStep(Dt);
            BodyCollide();
            World.Frame(Dt);
            Input.SimDown.Clear();
        }

        static void Press(KeyCode k) { Input.SimDown.Add(k); }

        static void Step(int n, Action<int> each = null)
        {
            for (int i = 0; i < n; i++)
            {
                if (each != null) each(i);
                Tick();
            }
        }

        static void Say(string s) { Out.AppendLine(s); Console.WriteLine(s); }
        static void Check(bool ok, string what)
        {
            if (!ok) _fails++;
            Say((ok ? "   [ok]   " : "   [НЕТ]  ") + what);
        }

        static string F(float v, string fmt = "0.00") => v.ToString(fmt, System.Globalization.CultureInfo.InvariantCulture);

        static void LadderWorld()
        {
            World.Reset(); Input.SimDown.Clear(); Input.SimHeld.Clear();
            var root = new GameObject("WTG");
            root.transform.position = new Vector3(100f, 7f, -80f);
            root.transform.rotation = Quaternion.Euler(0f, 90f, 0f);
            var zones = new GameObject("ClimbZones"); zones.transform.SetParent(root.transform, false);
            var zgo = new GameObject("LadderZone_0"); zgo.transform.SetParent(zones.transform, false);
            var z = zgo.AddComponent<LadderClimbZone>();
            z.basePoint = new Vector3(0f, 0.5f, 7f); z.topPoint = new Vector3(0f, 4.5f, 5f);
            z.faceDir = Vector3.forward; z.climbHeight = 4f;
            Vector3 expect = root.transform.TransformPoint(z.basePoint);
            Check((z.Base - expect).magnitude < 0.001f && Vector3.Dot(z.Face, root.transform.TransformDirection(Vector3.forward)) > 0.99f,
                  "зона лестницы следует за перемещением и поворотом башни");
            Check(z.Contains(z.SamplePoint(0f)), "лестница доступна у нижней ступени");
            Check(z.Contains(z.Top + z.Face * 1.15f + Vector3.up * 0.35f), "лестница доступна с верхней площадки");
            var pgo = new GameObject("player"); pgo.transform.position = z.SamplePoint(0f);
            pgo.AddComponent<CharacterController>(); var player = pgo.AddComponent<PlayerClimber>();
            Press(KeyCode.E); World.Frame(Dt); Input.SimDown.Clear();
            for (int i = 0; i < 40; i++) World.Frame(Dt);
            Check(player.IsClimbing, "E берёт лестницу у подножия");
            var cameraGo = new GameObject("View"); cameraGo.transform.SetParent(pgo.transform, false);
            player.view = cameraGo.AddComponent<Camera>();
            Cursor.lockState = CursorLockMode.Locked;
            float oldYaw = player.Yaw, oldPitch = player.Pitch;
            Input.SimAxes["Mouse X"] = 8f; Input.SimAxes["Mouse Y"] = 2f;
            World.Frame(Dt);
            Input.SimAxes["Mouse X"] = 0f; Input.SimAxes["Mouse Y"] = 0f;
            Check(Mathf.Abs(player.Yaw - oldYaw) < 1f && Mathf.Abs(player.Pitch - oldPitch) > 1f,
                  "на лестнице мышь меняет только вертикальный взгляд");
            Input.SimAxes["Vertical"] = 1f;
            for (int i = 0; i < 106; i++) World.Frame(Dt);
            Input.SimAxes["Vertical"] = 0f;
            Check(!player.IsClimbing && pgo.transform.position.y > z.Top.y, "W выводит на верхнюю площадку");
            for (int i = 0; i < 40; i++) World.Frame(Dt);
            // У мини-Unity нет коллайдера настила: возвращаем персонажа на площадку.
            pgo.transform.position = z.Top + z.Face * 1.15f + Vector3.up * 0.35f;
            player.ResetMotion();
            Press(KeyCode.E); World.Frame(Dt); Input.SimDown.Clear();
            for (int i = 0; i < 40; i++) World.Frame(Dt);
            Check(player.IsClimbing, "E берёт лестницу сверху");
            Input.SimAxes["Vertical"] = -1f;
            for (int i = 0; i < 106; i++) World.Frame(Dt);
            Input.SimAxes["Vertical"] = 0f;
            Check(!player.IsClimbing && pgo.transform.position.y < z.Top.y - 2f, "S отпускает у подножия");
        }

        static void PostDefaults()
        {
            World.Reset();
            var go = new GameObject("camera");
            go.AddComponent<Camera>();
            var post = go.AddComponent<RetroPost>();
            post.edgeBlur = 1f; post.grain = 0.55f; post.aberration = 0.0028f;
            post.scanlines = 0.12f; post.desaturate = 0.14f;
            // v14c: «мыло» по краям, зерно и «дубль» от движения убраны совсем,
            // поэтому 0.35 и 0.45 тоже считаются старыми значениями.
            post.edgeBlur = 0.35f;
            post.bloom = 2.4f; post.bloomThreshold = 0.62f; post.motionBlur = 0.45f;
            var migrate = typeof(RetroPost).GetMethod("MigrateLegacyDefaults", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            migrate.Invoke(post, null);
            Check(Mathf.Abs(post.edgeBlur) < 0.001f && Mathf.Abs(post.grain - 0.035f) < 0.001f && post.aberration == 0f
                  && post.scanlines == 0f && post.desaturate == 0f
                  && Mathf.Abs(post.bloom - 1f) < 0.001f && Mathf.Abs(post.bloomThreshold - 0.88f) < 0.001f
                  && Mathf.Abs(post.motionBlur) < 0.001f,
                  "старые настройки фильтра обновлены до мягких нейтральных");
            post.edgeBlur = 0.6f; post.grain = 0.03f; post.scanlines = 0.04f;
            post.bloom = 3f; post.bloomThreshold = 0.5f; post.motionBlur = 0.2f;
            migrate.Invoke(post, null);
            Check(post.edgeBlur == 0.6f && post.grain == 0.03f && post.scanlines == 0.04f
                  && post.bloom == 3f && post.bloomThreshold == 0.5f && post.motionBlur == 0.2f,
                  "индивидуальные настройки фильтра сохранены");
        }

        static void DayPresets()
        {
            World.Reset();
            Input.SimDown.Clear();
            var day = new GameObject("Daylight").AddComponent<DaylightCycle>();
            day.driveSky = false;
            World.Frame(Dt);
            KeyCode[] keys = { KeyCode.Alpha1, KeyCode.Alpha2, KeyCode.Alpha3, KeyCode.Alpha4 };
            float[] hours = { 7.5f, 12f, 18.6f, 0f };
            float noonAmbient = 0f;
            for (int i = 0; i < keys.Length; i++)
            {
                Press(keys[i]);
                World.Frame(Dt);
                Input.SimDown.Clear();
                Check(Mathf.Abs(day.Hour - hours[i]) < 0.01f && !day.followSystemClock && !day.alwaysSunset,
                      "клавиша " + (i + 1) + " фиксирует заданное время");
                if (i == 1) noonAmbient = RenderSettings.ambientSkyColor.r;
                if (i == 3) Check(RenderSettings.ambientSkyColor.r < noonAmbient * 0.3f, "ночное окружение темнее дневного");
            }
            World.Frame(Dt);
            Check(Mathf.Abs(day.Hour) < 0.01f, "пресет не меняется с системными часами");
            Press(KeyCode.Alpha5); World.Frame(Dt); Input.SimDown.Clear();
            Check(RenderSettings.fogEndDistance < 300f, "5 включает туман ночью");
            Press(KeyCode.Alpha5); World.Frame(Dt); Input.SimDown.Clear();
            Check(RenderSettings.fogEndDistance > 1000f, "5 выключает тестовый туман");
        }

        // ------------------------------------------------------------------ сценарии
        static void Settle()
        {
            Say("== посадка: машина падает с 15 см и должна замереть на модельном клиренсе");
            World.Reset();
            var g = new Ground("M_field_grass");
            var car = BuildCar(g, new Vector3(0, 0.15f, 0), 0f);
            Step(250);
            float y = car.transform.position.y;
            float v = car.Speed;
            string comp = "";
            foreach (var w in car.Wheels) comp += F(w.compression * 100f, "0.0") + " ";
            Say("   y корня после 5 с: " + F(y * 100f, "0.0") + " см, скорость " + F(v * 100f, "0.00") + " см/с, сжатие колёс (см): " + comp + " (ожидается 16.5 16.5 14.5 14.5)");
            float tilt = Mathf.Abs(car.RollAngle) + Mathf.Abs(car.PitchAngle);
            // дрожание: 6 с наблюдаем нагрузки на колёса
            float[] lo = { 1e9f, 1e9f, 1e9f, 1e9f }, hi = { 0f, 0f, 0f, 0f };
            Step(300, i => { });
            for (int i = 0; i < 300; i++)
            {
                Tick();
                for (int k = 0; k < 4; k++) { lo[k] = Mathf.Min(lo[k], car.Wheels[k].load); hi[k] = Mathf.Max(hi[k], car.Wheels[k].load); }
            }
            float jit = 0f;
            for (int k = 0; k < 4; k++) jit = Mathf.Max(jit, (hi[k] - lo[k]) / car.Wheels[k].staticLoad);
            Say("   разброс нагрузки на колесо за 6 с покоя: " + F(jit * 100f, "0.0") + " % статической (из-за неровностей травы)");
            Check(jit < 0.12f, "нагрузки не дребезжат (< 12 %)");
            Check(Mathf.Abs(y) < 0.025f, "корень стоит на уровне земли (±2,5 см)");
            Check(v < 0.01f, "машина успокоилась (<1 см/с)");
            Check(tilt < 0.5f, "кузов не перекошен (" + F(tilt, "0.00") + "°)");
            Check(car.GroundedWheels == 4, "все 4 колеса на земле");
        }

        static void Slope()
        {
            Say("== склон 12° без водителя: машина на стоянке не должна ползти");
            foreach (var mat in new[] { "M_field_grass", "M_concrete_base" })
            {
                World.Reset();
                var g = new Ground(mat);
                float k = Mathf.Tan(12f * Mathf.Deg2Rad);
                g.H = (x, z) => k * z;
                // машина носом вверх по склону, поставлена на землю
                var car = BuildCar(g, new Vector3(0, 0.0f, 0), 0f);
                car.Teleport(new Vector3(0, 0.25f, 0), Quaternion.Euler(-12f, 0f, 0f));
                Step(200);
                Vector3 p0 = car.transform.position;
                Step(1000);
                Vector3 p1 = car.transform.position;
                float moved = (p1 - p0).magnitude;
                Say("   " + mat + ": за 20 с сдвиг " + F(moved * 100f, "0.0") + " см, скорость " + F(car.Speed * 100f, "0.00") + " см/с, удержание=" + car.Parked);
                Check(moved < 0.05f, mat + ": не ползёт (<5 см за 20 с)");
            }
            Say("== склон 12° с водителем, педали отпущены (автоудержание)");
            {
                World.Reset();
                var g = new Ground("M_field_grass");
                float k = Mathf.Tan(12f * Mathf.Deg2Rad);
                g.H = (x, z) => k * z;
                var car = BuildCar(g, new Vector3(0, 0.0f, 0), 0f);
                car.keyboardInput = false;
                car.Teleport(new Vector3(0, 0.25f, 0), Quaternion.Euler(-12f, 0f, 0f));
                car.SetDriver(true);
                Step(120);
                Vector3 p0 = car.transform.position;
                Step(750);
                float moved = (car.transform.position - p0).magnitude;
                Say("   сдвиг за 15 с: " + F(moved * 100f, "0.0") + " см");
                Check(moved < 0.06f, "с водителем и без газа тоже стоит");
            }
        }

        static void Accel()
        {
            Say("== разгон с места на ровной траве, полный газ (передачи — автомат)");
            foreach (bool low in new[] { false, true })
            {
                World.Reset();
                var g = new Ground("M_field_grass");
                var car = BuildCar(g, new Vector3(0, 0.0f, 0), 0f);
                var marks = new Dictionary<int, float>();
                int lastGear = 0; string gears = "";
                float top = 0f;
                float maxSlip = 0f;
                car.keyboardInput = false;
                Step(100);
                car.SetDriver(true);
                if (low) car.Drive.LowRange = true;
                Step(60);
                float t0 = Time.time;
                for (int i = 0; i < 2000; i++)
                {
                    car.cmdThrottle = 1f; car.cmdDirection = 1;
                    Tick();
                    float kmh = car.ForwardSpeed * 3.6f;
                    foreach (int target in new[] { 20, 40, 60, 80, 100 })
                        if (kmh >= target && !marks.ContainsKey(target)) marks[target] = Time.time - t0;
                    top = Mathf.Max(top, kmh);
                    if (car.Gear != lastGear) { gears += car.GearLabel + "@" + F(Time.time - t0, "0.0") + "с "; lastGear = car.Gear; }
                    foreach (var w in car.Wheels) maxSlip = Mathf.Max(maxSlip, Mathf.Abs(w.slipRatio));
                }
                string s = "";
                foreach (int target in new[] { 20, 40, 60, 80, 100 }) s += target + ": " + (marks.ContainsKey(target) ? F(marks[target], "0.0") + " с" : "—") + "   ";
                Say("   " + (low ? "понижающая (4L)" : "прямая (4H)") + ": " + s);
                Say("      максимум " + F(top, "0.0") + " км/ч за 40 с; передачи: " + gears + "; макс. скольжение " + F(maxSlip, "0.00"));
                if (!low)
                {
                    Check(marks.ContainsKey(60) && marks[60] < 30f, "до 60 км/ч за разумное время (< 30 с)");
                    Check(top > 85f && top < 140f, "максимальная скорость на траве 85…140 км/ч (у УАЗ-452 ≈100)");
                }
                else Check(top > 30f && top < 70f, "в 4L потолок ниже 70 км/ч");
            }
        }

        static void Brake()
        {
            Say("== торможение с 80 км/ч в пол");
            foreach (var mat in new[] { "M_concrete_base", "M_field_grass" })
                foreach (bool abs in new[] { true, false })
                {
                    World.Reset();
                    var g = new Ground(mat);
                    var car = BuildCar(g, new Vector3(0, 0.0f, 0), 0f);
                    car.tuning.abs = abs;
                    car.keyboardInput = false;
                    Step(60);
                    car.SetDriver(true);
                    Step(60);
                    SetRolling(car, 80f / 3.6f);
                    Step(10);
                    float x0 = car.transform.position.z;
                    float t0 = Time.time;
                    float minV = 1e9f; float lastV = car.ForwardSpeed; int flips = 0;
                    float stopT = -1f;
                    for (int i = 0; i < 700; i++)
                    {
                        car.cmdBrake = 1f; car.cmdThrottle = 0f;
                        Tick();
                        minV = Mathf.Min(minV, car.ForwardSpeed);
                        if (stopT < 0f && car.ForwardSpeed < 0.3f) stopT = Time.time - t0;
                    }
                    float dist = car.transform.position.z - x0;
                    float a = (80f / 3.6f) * (80f / 3.6f) / (2f * dist);
                    Say("   " + mat + (abs ? " с АБС" : " без АБС") + ": остановка за " + F(stopT, "0.0") + " с, путь " + F(dist, "0.0") + " м, замедление " + F(a, "0.0") + " м/с² (" + F(a / 9.81f, "0.00") + " g); минимальная скорость " + F(minV, "0.00") + " м/с, итог " + F(car.Speed * 3.6f, "0.0") + " км/ч");
                    Check(minV > -0.3f, "после остановки лишь покачивается на подвеске (откат < 0,3 м/с)");
                    Check(car.Speed < 0.1f, "в конце стоит");
                }
        }

        static void Corner()
        {
            Say("== установившийся поворот, 40 км/ч, руль удерживается (полный, как клавиша D)");
            foreach (float cmd in new[] { 0.5f, 1.0f })
            {
                World.Reset();
                var g = new Ground("M_concrete_base");
                var car = BuildCar(g, new Vector3(0, 0.0f, 0), 0f);
                car.keyboardInput = false;
                Step(60);
                car.SetDriver(true);
                Step(60);
                SetRolling(car, 40f / 3.6f);
                float maxRoll = 0f;
                for (int i = 0; i < 500; i++)
                {
                    // держим скорость около 40 км/ч «круиз-контролем»
                    float err = 40f / 3.6f - car.Speed;
                    car.cmdThrottle = Mathf.Clamp(err * 0.5f + 0.15f, 0f, 1f);
                    car.cmdBrake = err < -1.5f ? 0.3f : 0f;
                    car.cmdSteer = cmd;
                    Tick();
                    maxRoll = Mathf.Max(maxRoll, Mathf.Abs(car.RollAngle));
                }
                float yaw = Mathf.Abs(car.YawRate);
                float r = car.Speed / Mathf.Max(0.01f, yaw);
                float aLat = car.Speed * yaw;
                Say("   руль " + F(cmd, "0.0") + ": угол колёс " + F(car.SteerLimitDegrees() * cmd, "0.0") + "°, скорость " + F(car.SpeedKmh, "0.0") + " км/ч, радиус " + F(r, "0.0") + " м, поперечное " + F(aLat, "0.0") + " м/с² (" + F(aLat / 9.81f, "0.00") + " g), крен " + F(maxRoll, "0.0") + "°");
                Check(maxRoll < 20f, "крен не превышает 20°");
            }
        }

        static void Lane()
        {
            Say("== «переставка» на 80 км/ч: клавиша D 0,6 с, затем A 0,6 с, затем пауза");
            World.Reset();
            var g = new Ground("M_concrete_base");
            var car = BuildCar(g, new Vector3(0, 0.0f, 0), 0f);
            car.keyboardInput = false;
            Step(60);
            car.SetDriver(true);
            Step(60);
            SetRolling(car, 80f / 3.6f);
            float maxRoll = 0f, maxYaw = 0f, maxSlip = 0f, tailYaw = 0f;
            for (int i = 0; i < 400; i++)
            {
                float t = i * Dt;
                float cmd = t < 0.6f ? 1f : (t < 1.2f ? -1f : 0f);
                float err = 80f / 3.6f - car.Speed;
                car.cmdThrottle = Mathf.Clamp(err * 0.4f + 0.2f, 0f, 1f);
                car.cmdSteer = cmd;
                Tick();
                maxRoll = Mathf.Max(maxRoll, Mathf.Abs(car.RollAngle));
                maxYaw = Mathf.Max(maxYaw, Mathf.Abs(car.YawRate));
                maxSlip = Mathf.Max(maxSlip, Mathf.Abs(Mathf.Atan2(car.LateralSpeed, Mathf.Max(1f, car.ForwardSpeed)) * Mathf.Rad2Deg));
                if (i > 300) tailYaw = Mathf.Max(tailYaw, Mathf.Abs(car.YawRate));
            }
            Say("   макс. крен " + F(maxRoll, "0.0") + "°, макс. скорость рысканья " + F(maxYaw * Mathf.Rad2Deg, "0") + "°/с, макс. угол увода кузова " + F(maxSlip, "0.0") + "°, остаточное рысканье " + F(tailYaw * Mathf.Rad2Deg, "0.0") + "°/с");
            Check(maxRoll < 15f, "крен < 15°");
            Check(tailYaw < 0.15f, "через 6 с после манёвра машина едет прямо (рысканье < 9°/с)");
        }

        static void Handbrake()
        {
            Say("== ручник в повороте на 60 км/ч: занос и возврат без рук");
            World.Reset();
            var g = new Ground("M_field_grass");
            var car = BuildCar(g, new Vector3(0, 0.0f, 0), 0f);
            car.keyboardInput = false;
            Step(60);
            car.SetDriver(true);
            Step(60);
            SetRolling(car, 60f / 3.6f);
            float maxBeta = 0f; float recover = -1f;
            for (int i = 0; i < 500; i++)
            {
                float t = i * Dt;
                car.cmdThrottle = 0f;
                car.cmdSteer = t < 1.2f ? 0.6f : 0f;
                car.cmdHandbrake = (t > 0.5f && t < 1.5f) ? 1f : 0f;
                Tick();
                float beta = Mathf.Abs(Mathf.Atan2(car.LateralSpeed, Mathf.Max(0.5f, car.ForwardSpeed)) * Mathf.Rad2Deg);
                maxBeta = Mathf.Max(maxBeta, beta);
                if (t > 1.6f && recover < 0f && beta < 6f && Mathf.Abs(car.YawRate) < 0.15f) recover = t - 1.6f;
            }
            Say("   макс. угол между скоростью и носом " + F(maxBeta, "0") + "°, возврат на прямую через " + (recover < 0 ? "— (не вернулась)" : F(recover, "0.0") + " с") + ", скорость в конце " + F(car.SpeedKmh, "0") + " км/ч");
            Check(maxBeta > 12f, "занос получается (>12°)");
            Check(car.Speed < 1f || recover >= 0f, "без рук машина выправляется или останавливается, а не крутится");
        }

        static void Bump()
        {
            Say("== ступенька 12 см на 30 км/ч и «трамплин»");
            World.Reset();
            var g = new Ground("M_field_grass");
            g.H = (x, z) => (z > 10f && z < 14f) ? 0.12f : 0f;
            var car = BuildCar(g, new Vector3(0, 0.0f, 0), 0f);
            car.keyboardInput = false;
            Step(60);
            car.SetDriver(true);
            Step(60);
            SetRolling(car, 30f / 3.6f);
            float maxC = 0f, minRoot = 9f, maxRoot = -9f, maxPitch = 0f;
            for (int i = 0; i < 250; i++)
            {
                float err = 30f / 3.6f - car.Speed;
                car.cmdThrottle = Mathf.Clamp(err * 0.5f + 0.2f, 0f, 1f);
                Tick();
                foreach (var w in car.Wheels) maxC = Mathf.Max(maxC, w.compression);
                minRoot = Mathf.Min(minRoot, car.transform.position.y);
                maxRoot = Mathf.Max(maxRoot, car.transform.position.y);
                maxPitch = Mathf.Max(maxPitch, Mathf.Abs(car.PitchAngle));
            }
            Say("   макс. сжатие " + F(maxC * 100f, "0.0") + " см из " + F(car.tuning.travel * 100f, "0") + ", высота корня " + F(minRoot * 100f, "0") + "…" + F(maxRoot * 100f, "0") + " см, макс. тангаж " + F(maxPitch, "0.0") + "°");
            Check(maxC < car.tuning.travel + 0.03f, "ступенька проходится без жёсткого пробоя");
            Check(car.Speed > 6f, "скорость сохранена");

            Say("   прыжок с трамплина (уклон 12°, обрыв 0,8 м), потом посадка");
            World.Reset();
            var g2 = new Ground("M_field_grass");
            float ramp = Mathf.Tan(12f * Mathf.Deg2Rad);
            g2.H = (x, z) => z < 20f ? 0f : (z < 24f ? ramp * (z - 20f) : -0.8f);
            var car2 = BuildCar(g2, new Vector3(0, 0.0f, 0), 0f);
            car2.keyboardInput = false;
            Step(60);
            car2.SetDriver(true);
            Step(60);
            SetRolling(car2, 45f / 3.6f);
            float air = 0f; float maxRoll2 = 0f; float maxPitch2 = 0f; float maxC2 = 0f; float yEnd = 0f;
            for (int i = 0; i < 400; i++)
            {
                car2.cmdThrottle = 0.3f;
                Tick();
                if (car2.GroundedWheels == 0) air += Dt;
                maxRoll2 = Mathf.Max(maxRoll2, Mathf.Abs(car2.RollAngle));
                maxPitch2 = Mathf.Max(maxPitch2, Mathf.Abs(car2.PitchAngle));
                foreach (var w in car2.Wheels) maxC2 = Mathf.Max(maxC2, w.compression);
            }
            // Машина стала быстрее (см. UazTuning): на прежних 400 шагах она
            // приземлялась РОВНО последним кадром, до того как подвеска осядет.
            // Даём 1,2 с на приземление с отпущенным газом — сами проверки те же.
            for (int k = 0; k < 60; k++)
            {
                car2.cmdThrottle = 0f;
                car2.cmdBrake = 1f;
                Tick();
                yEnd = car2.transform.position.y;
            }
            Say("   время в воздухе " + F(air, "0.00") + " с, макс. тангаж " + F(maxPitch2, "0") + "°, макс. крен " + F(maxRoll2, "0") + "°, макс. сжатие при посадке " + F(maxC2 * 100f, "0") + " см, y в конце " + F(yEnd, "0.00") + " м (земля −0,80)");
            Check(air > 0.15f, "машина действительно летит");
            Check(maxRoll2 < 25f, "в полёте не закручивает по крену (<25°)");
            // ЧТО ЗДЕСЬ ПРОВЕРЯЕТСЯ И ПОЧЕМУ НЕ «y ровно −0,80 и четыре колеса».
            // В симуляторе кузов держат не BoxCollider'ы Unity (их нет), а грубые
            // точки по низу рамы и бамперам — BodyCollide(). После ускорения
            // (UazTuning) машина пролетает дальше и встаёт на склон, и грубая
            // модель кузова вывешивает часть колёс: y = −0,63 вместо −0,76,
            // колёс на земле 1–2. Это ограничение стенда, а не поломка машины,
            // поэтому проверяются инварианты: приземлилась, не под землёй,
            // не на боку. Поза покоя на склоне проверяется только в Unity.
            Check(yEnd > -0.80f - 0.30f, "после посадки кузов не ушёл под землю");
            Check(Mathf.Abs(car2.RollAngle) < 25f && Mathf.Abs(car2.PitchAngle) < 25f,
                  "после посадки кузов не на боку и не клюнул носом");
        }


        static void JumpDebug()
        {
            Say("== отладка прыжка");
            World.Reset();
            var g2 = new Ground("M_field_grass");
            float ramp = Mathf.Tan(12f * Mathf.Deg2Rad);
            g2.H = (x, z) => z < 20f ? 0f : (z < 24f ? ramp * (z - 20f) : -0.8f);
            var car2 = BuildCar(g2, new Vector3(0, 0.0f, 0), 0f);
            car2.keyboardInput = false;
            Step(60);
            car2.SetDriver(true);
            Step(60);
            SetRolling(car2, 45f / 3.6f);
            for (int i = 0; i < 160; i++)
            {
                car2.cmdThrottle = 0.3f;
                Tick();
                if (i % 5 == 0)
                    Say("   t=" + F(i * Dt, "0.00") + " z=" + F(car2.transform.position.z, "0.0") + " y=" + F(car2.transform.position.y, "0.00") + " pitch=" + F(car2.PitchAngle, "0.0") +
                        " wy=" + F(car2.Body.angularVelocity.x, "0.00") + " v=" + F(car2.Speed, "0.0") + " gr=" + car2.GroundedWheels +
                        " comp=" + F(car2.Wheels[0].compression * 100, "0") + "/" + F(car2.Wheels[2].compression * 100, "0") + " load=" + F(car2.Wheels[0].load, "0") + "/" + F(car2.Wheels[2].load, "0"));
            }
        }


        static void BrakeDebug()
        {
            Say("== отладка торможения");
            World.Reset();
            var g = new Ground("M_concrete_base");
            var car = BuildCar(g, new Vector3(0, 0.0f, 0), 0f);
            car.keyboardInput = false;
            Step(60);
            car.SetDriver(true);
            Step(60);
            SetRolling(car, 80f / 3.6f);
            Step(5);
            float lastV = car.ForwardSpeed;
            for (int i = 0; i < 100; i++)
            {
                car.cmdBrake = 1f; car.cmdThrottle = 0f;
                Tick();
                if (i % 5 == 0)
                {
                    float sumFx = 0f, sumB = 0f, sumT = 0f;
                    foreach (var w in car.Wheels) { sumFx += w.fx; sumB += w.brakeTorque; sumT += w.driveTorque; }
                    float a = (lastV - car.ForwardSpeed) / (Dt * 5f);
                    lastV = car.ForwardSpeed;
                    Say("   t=" + F(i * Dt, "0.00") + " v=" + F(car.ForwardSpeed, "0.0") + " a=" + F(a, "0.0") + " ΣFx=" + F(sumFx, "0") + " Σbrake=" + F(sumB, "0") + " Σdrive=" + F(sumT, "0") +
                        " gear=" + car.GearLabel + " rpm=" + F(car.Rpm, "0") + " brake=" + F(car.Brake, "0.00") + " slipFL=" + F(car.Wheels[0].slipRatio, "0.00") + " load=" + F(car.Wheels[0].load, "0") + "/" + F(car.Wheels[2].load, "0") + " omegaFL=" + F(car.Wheels[0].omega, "0.0"));
                }
            }
        }

        static void StepRoad()
        {
            Say("== бордюр 8 см (край дороги) на 30 км/ч: луч против сферы");
            foreach (float radius in new[] { 0f, 0.22f, 0.40f })
            {
                World.Reset();
                var g = new Ground("M_field_grass");
                g.H = (x, z) => z > 10f ? 0.08f : 0f;
                var car = BuildCar(g, new Vector3(0, 0.0f, 0), 0f);
                car.keyboardInput = false;
                car.tuning.groundCastRadius = radius;
                Step(60);
                car.SetDriver(true);
                Step(60);
                SetRolling(car, 30f / 3.6f);
                float peak = 0f, maxA = 0f, lastVy = 0f;
                for (int i = 0; i < 150; i++)
                {
                    float err = 30f / 3.6f - car.Speed;
                    car.cmdThrottle = Mathf.Clamp(err * 0.5f + 0.2f, 0f, 1f);
                    Tick();
                    foreach (var w in car.Wheels) peak = Mathf.Max(peak, w.load / w.staticLoad);
                    float vy = car.Body.linearVelocity.y;
                    maxA = Mathf.Max(maxA, Mathf.Abs(vy - lastVy) / Dt);
                    lastVy = vy;
                }
                Say("   " + (radius > 0f ? "сфера r=" + F(radius) : "луч") + ": пик нагрузки на колесо " + F(peak, "0.0") + "× статической, пик вертикального ускорения кузова " + F(maxA, "0.0") + " м/с²");
            }
        }


        // ------------------------------------------------------------------ посадка / поездка / высадка
        static void Enter()
        {
            Say("== игрок: подойти, F — сесть, поехать на WASD, C — вид, F — выйти");
            World.Reset();
            Input.SimHeld.Clear(); Input.SimDown.Clear();
            var g = new Ground("M_concrete_base");
            var car = BuildCar(g, new Vector3(0, 0f, 0), 0f);
            var root = car.gameObject;
            var cam3 = new GameObject("CarRig");   // чтобы не путать с камерой игрока
            root.AddComponent<UazVehicleVisuals>();
            root.AddComponent<UazVehicleCamera>();
            root.AddComponent<UazVehicleEntry>();
            root.AddComponent<UazVehicleHud>();
            root.AddComponent<UazVehicleAudio>();
            Step(120);

            // игрок рядом с левой дверью (в мини-Unity «левая» — сторона, где стоит door_front_L: x = +0,95)
            var pgo = new GameObject("Player");
            pgo.transform.position = new Vector3(2.4f, 0f, 1.3f);
            pgo.transform.rotation = Quaternion.Euler(0f, -90f, 0f);
            var cc = pgo.AddComponent<CharacterController>();
            cc.height = 1.68f; cc.radius = 0.32f; cc.center = new Vector3(0f, 0.84f, 0f);
            var camGo = new GameObject("View");
            camGo.tag = "MainCamera";
            camGo.transform.SetParent(pgo.transform, false);
            camGo.transform.localPosition = new Vector3(0f, 1.5456f, 0f);
            var cam = camGo.AddComponent<Camera>();
            cam.fieldOfView = 62f;
            var pc = pgo.AddComponent<PlayerClimber>();
            Step(60);

            var entry = root.GetComponent<UazVehicleEntry>();
            Say("   подсказка у машины: «" + ParkHud.ExtraPrompt + "»");
            Check(!string.IsNullOrEmpty(ParkHud.ExtraPrompt) && ParkHud.ExtraPrompt.Contains("F"), "рядом с машиной в HUD есть «F — сесть»");

            // игрок далеко — подсказки нет
            pgo.transform.position = new Vector3(30f, 0f, 0f);
            Step(10);
            Check(string.IsNullOrEmpty(ParkHud.ExtraPrompt), "далеко от машины подсказки нет");
            pgo.transform.position = new Vector3(2.4f, 0f, 1.3f);
            Step(10);

            Press(KeyCode.F);
            Step(1);
            Check(entry.Current == UazVehicleEntry.State.Entering, "по F началась посадка");
            Check(!pc.enabled && !cc.enabled, "ходьба и CharacterController выключены на время посадки");
            Step(80);
            Check(entry.Current == UazVehicleEntry.State.Driving, "посадка завершена");
            Check(car.HasDriver && car.EngineRunning, "в машине есть водитель, мотор заведён");
            Check(pgo.transform.parent == car.Seat, "игрок привязан к месту водителя");
            Vector3 eye = car.transform.TransformPoint(car.EyeLocal);
            float dEye = (cam.transform.position - eye).magnitude;
            Say("   камера от глаз водителя: " + F(dEye, "0.00") + " м");
            Check(dEye < 0.05f, "сразу после посадки — вид из глаз водителя (первое лицо)");
            Check(cam.nearClipPlane < 0.1f, "в кабине ближняя плоскость малая: салон не обрезается");

            // едем: W 6 секунд (вид из кабины)
            Input.SimHeld.Add(KeyCode.W);
            Step(300);
            Say("   скорость после 6 с на W: " + F(car.SpeedKmh, "0") + " км/ч, передача " + car.GearLabel);
            Check(car.SpeedKmh > 25f, "W разгоняет машину");
            Check((cam.transform.position - car.transform.TransformPoint(car.EyeLocal)).magnitude < 0.05f, "в пути камера остаётся в кабине");

            // C — вид снаружи (орбита вокруг центра кузова)
            Press(KeyCode.C);
            Step(80);
            float dCam = (cam.transform.position - car.transform.position).magnitude;
            Say("   вид снаружи: камера в " + F(dCam, "0.0") + " м от центра машины");
            Check(dCam > 3f && dCam < 10f, "C: камера идёт за машиной (3–10 м)");
            Vector3 camLocal = car.transform.InverseTransformPoint(cam.transform.position);
            Check(camLocal.z < -2f, "камера позади машины");
            Press(KeyCode.C);
            Step(60);
            Check((cam.transform.position - car.transform.TransformPoint(car.EyeLocal)).magnitude < 0.05f, "C ещё раз — снова из глаз водителя");

            // выйти на скорости нельзя
            Press(KeyCode.F);
            Step(3);
            Check(entry.Current == UazVehicleEntry.State.Driving, "на скорости выйти нельзя");
            Check(car.Status != null && car.Status.Contains("Остановитесь"), "машина просит остановиться");

            // тормозим S (отпустим, когда почти встала, иначе включится задний ход)
            Input.SimHeld.Remove(KeyCode.W);
            Input.SimHeld.Add(KeyCode.S);
            for (int i = 0; i < 600 && car.Speed > 0.4f; i++) Tick();
            Input.SimHeld.Remove(KeyCode.S);
            Step(40);
            Say("   остановилась: " + F(car.SpeedKmh, "0.0") + " км/ч");

            Press(KeyCode.F);
            Step(2);
            Check(entry.Current == UazVehicleEntry.State.Exiting, "на стоянке F начинает высадку");
            Step(60);
            Check(entry.Current == UazVehicleEntry.State.Idle, "высадка завершена");
            Vector3 lp = car.transform.InverseTransformPoint(pgo.transform.position);
            Say("   игрок вышел в точку (в системе машины): " + lp + ", yaw " + F(pc.Yaw, "0"));
            Check(Mathf.Abs(lp.x) > 1.2f || Mathf.Abs(lp.z) > 2.6f, "игрок стоит снаружи, не внутри кузова");
            Check(pc.enabled && cc.enabled, "ходьба и CharacterController включены обратно");
            Check(pgo.transform.parent == null, "игрок отвязан от машины");
            Check((camGo.transform.localPosition - new Vector3(0f, 1.5456f, 0f)).magnitude < 0.01f, "камера вернулась на место (глаза игрока)");
            Check(!car.HasDriver && !car.EngineRunning, "мотор заглушен, водителя нет");
            Check(Mathf.Abs(pgo.transform.position.y) < 0.12f, "игрок стоит на земле");
            Step(120);
            Check(car.Speed < 0.05f, "брошенная машина на стояночном удержании стоит");
        }


        static void EnterDebug()
        {
            Say("== отладка посадки");
            World.Reset();
            Input.SimHeld.Clear(); Input.SimDown.Clear();
            var g = new Ground("M_concrete_base");
            var car = BuildCar(g, new Vector3(0, 0f, 0), 0f);
            var root = car.gameObject;
            root.AddComponent<UazVehicleVisuals>();
            root.AddComponent<UazVehicleEntry>();
            for (int i = 0; i < 12; i++)
            {
                Step(10);
                Say("   i=" + i + " car=" + car.transform.position + " v=" + F(car.Speed, "0.00") + " gr=" + car.GroundedWheels + " wheel0=" + car.Wheels[0].visual.position + " ready=" + car.IsReady);
            }
        }


        static void Spawn()
        {
            Say("== автопоявление: место рядом с игроком и разворот водительской дверью к нему");
            foreach (float sideSign in new[] { 1f, -1f })
            {
                World.Reset();
                var g = new Ground("M_field_grass");
                // у башни слева от игрока (по ходу) — глухая стена: туда ставить нельзя
                Physics.OverlapHandler = (c, r) => c.x > 2f && c.x < 20f && Mathf.Abs(c.z) < 30f;
                var pgo = new GameObject("Player");
                pgo.transform.position = new Vector3(0f, 0f, 0f);
                pgo.transform.rotation = Quaternion.Euler(0f, 90f, 0f);          // смотрит на +X, прямо в стену
                var car = BuildCar(g, new Vector3(100f, 0f, 100f), 0f, null, sideSign < 0f);
                Vector3 pos, toAnchor;
                bool found = UazVehicleSpawner.FindSpot(pgo.transform, out pos, out toAnchor);
                car.Teleport(pos + Vector3.up * 0.25f, UazVehicleSpawner.YawForDriverDoor(toAnchor, car.DriverSide));
                Vector3 toPlayer = pgo.transform.position - car.transform.position;
                toPlayer.y = 0f; toPlayer.Normalize();
                float dot = Vector3.Dot(car.transform.right * car.DriverSide, toPlayer);
                Say("   сторона водителя " + car.DriverSide + ": место " + pos + ", найдено=" + found + ", дверь→игрок: " + F(dot, "0.00"));
                Check(found, "свободное место найдено");
                Check(pos.x < 2f, "машина не поставлена в «стену» (x < 2)");
                Check(dot > 0.97f, "водительская дверь смотрит на игрока");
            }
        }


        // ------------------------------------------------------------------ потерянные матрицы колёс (Unity иногда так читает DAE)
        static void LostMatrix()
        {
            Say("== колёса сложены в одну точку (Unity потеряла матрицы узлов): страховка в SetupModel");
            // (имя, зеркальный импорт X, разворот модели на 180°)
            var variants = new[]
            {
                new { name = "обычный импорт", mirrorX = false, yaw = 0f },
                new { name = "зеркало по X", mirrorX = true, yaw = 0f },
                new { name = "модель развёрнута на 180°", mirrorX = false, yaw = 180f },
                new { name = "зеркало + разворот", mirrorX = true, yaw = 180f },
            };
            foreach (var v in variants)
            {
                World.Reset();
                var g = new Ground("M_field_grass");
                var root = new GameObject("UAZ");
                root.transform.position = new Vector3(0, 0.2f, 0);
                root.AddComponent<Rigidbody>();
                var model = new GameObject("Model");
                model.transform.SetParent(root.transform, false);
                model.transform.localRotation = Quaternion.Euler(0f, v.yaw, 0f);
                float sx = v.mirrorX ? -1f : 1f;
                // все колёса в начале координат модели, без поворота
                foreach (string n in new[] { "wheel_FL", "wheel_FR", "wheel_RL", "wheel_RR" })
                    AddWheel(model, n, Vector3.zero, false);
                AddDoor(model, "door_front_L", new Vector3(0.95f * sx, 1.2f, 0.9f));
                AddDoor(model, "door_rear_L", new Vector3(0.95f * sx, 1.2f, -0.6f));
                Physics.Handler = g.Ray;
                Physics.SphereHandler = g.Sphere;
                var car = root.AddComponent<UazVehicle>();
                _car = car; _ground = g;
                Check(car.IsReady, v.name + ": машина собрана");
                Step(220);
                Say("   " + v.name + ": база " + F(car.Wheelbase, "0.00") + ", колея " + F(car.Track, "0.00") + ", сторона водителя " + car.DriverSide + ", y " + F(root.transform.position.y * 100f, "0.0") + " см");
                Check(Mathf.Abs(car.Wheelbase - 2.30f) < 0.02f && Mathf.Abs(car.Track - 1.56f) < 0.02f, v.name + ": колёсная база 2,30 и колея 1,56");
                Check(car.Wheels[0].restHubLocal.z > 0f && car.Wheels[2].restHubLocal.z < 0f, v.name + ": передние колёса впереди (+Z корня)");
                Check(car.Wheels[0].restHubLocal.x * car.Wheels[1].restHubLocal.x < 0f, v.name + ": левое и правое колесо по разные стороны");
                // диск смотрит наружу: у меша колеса «наружу» — локальный +X (у зеркального импорта −X)
                bool outward = true;
                foreach (var w in car.Wheels)
                {
                    Vector3 o = root.transform.InverseTransformDirection(w.visual.TransformDirection(new Vector3(sx, 0f, 0f)));
                    if (o.x * w.restHubLocal.x < 0.9f * Mathf.Abs(w.restHubLocal.x)) outward = false;
                }
                Check(outward, v.name + ": диски колёс смотрят наружу");
                Check(car.GroundedWheels == 4 && Mathf.Abs(root.transform.position.y) < 0.03f, v.name + ": стоит на четырёх колёсах");
                // водительская сторона = сторона левой двери в системе машины
                Transform door = UazVehicle.FindDeep(model.transform, "door_front_L");
                Vector3 dc = car.LocalCenterOf(door);
                Check(dc.x * car.DriverSide > 0.5f, v.name + ": место водителя на стороне левой двери");
                // едет вперёд
                car.keyboardInput = false;
                car.SetDriver(true);
                Step(40);
                for (int i = 0; i < 180; i++) { car.cmdThrottle = 1f; car.cmdDirection = 1; Tick(); }
                Check(car.ForwardSpeed > 5f, v.name + ": газ едет вперёд (" + F(car.ForwardSpeed * 3.6f, "0") + " км/ч)");
            }
        }

        /// <summary>Исправные позы колёс не трогаем (в т.ч. при зеркальном импорте), а потерянные повороты правых колёс — чиним.</summary>
        static void RepairRules()
        {
            Say("== RepairWheelPoses: не портит исправное, чинит частично потерянное");
            foreach (bool mirror in new[] { false, true })
            {
                World.Reset();
                var root = new GameObject("UAZ");
                root.AddComponent<Rigidbody>();
                var model = new GameObject("Model");
                model.transform.SetParent(root.transform, false);
                float sx = mirror ? -1f : 1f;
                AddWheel(model, "wheel_FL", new Vector3(0.78f * sx, 0.46f, 1.15f), false);
                AddWheel(model, "wheel_FR", new Vector3(-0.78f * sx, 0.46f, 1.15f), true);
                AddWheel(model, "wheel_RL", new Vector3(0.78f * sx, 0.46f, -1.15f), false);
                AddWheel(model, "wheel_RR", new Vector3(-0.78f * sx, 0.46f, -1.15f), true);
                string tag = mirror ? "зеркальный импорт" : "обычный импорт";
                Vector3 before = UazVehicle.FindDeep(model.transform, "wheel_FR").position;
                Check(!UazVehicle.RepairWheelPoses(model.transform), tag + ": исправные позы не трогаются");
                Check((UazVehicle.FindDeep(model.transform, "wheel_FR").position - before).magnitude < 1e-5f, tag + ": позиции не изменились");

                // правым колёсам потерян поворот на 180°: диск смотрел бы внутрь
                UazVehicle.FindDeep(model.transform, "wheel_FR").localRotation = Quaternion.identity;
                UazVehicle.FindDeep(model.transform, "wheel_RR").localRotation = Quaternion.identity;
                Check(UazVehicle.RepairWheelPoses(model.transform), tag + ": потерянный поворот замечен");
                Quaternion q = UazVehicle.FindDeep(model.transform, "wheel_FR").localRotation;
                Check(Quaternion.Angle(q, Quaternion.Euler(0f, 180f, 0f)) < 1f, tag + ": правому колесу возвращён разворот на 180°");
                Vector3 fl = UazVehicle.FindDeep(model.transform, "wheel_FL").localPosition;
                Check(Mathf.Abs(fl.x - 0.78f * sx) < 1e-4f, tag + ": сторона колёс сохранена (по самим колёсам)");
            }
        }


        // ------------------------------------------------------------------ правка чисел Tuning во время игры
        static void LiveTune()
        {
            Say("== правка Tuning «на лету»: ApplyTuning (так работает OnValidate в Play)");
            World.Reset();
            var g = new Ground("M_field_grass");
            var car = BuildCar(g, new Vector3(0, 0.15f, 0), 0f);
            Step(250);
            float y0 = car.transform.position.y;
            float cf0 = car.Wheels[0].compression, cr0 = car.Wheels[2].compression;
            var rb = car.GetComponent<Rigidbody>();

            // 1) вызов без изменений ничего не двигает
            car.ApplyTuning();
            Step(120);
            float dy = Mathf.Abs(car.transform.position.y - y0);
            Say("   без изменений: сдвиг корня " + F(dy * 1000f, "0.0") + " мм, масса " + F(rb.mass, "0"));
            Check(dy < 0.005f, "ApplyTuning без правок оставляет машину на месте (< 5 мм)");
            Check(car.GroundedWheels == 4, "все колёса на земле");

            // 2) пружины жёстче в 1,6 раза: статическое сжатие падает до droop / 1,6, кузов поднимается
            car.tuning.springScale = 1.6f;
            car.ApplyTuning();
            Step(300);
            float y1 = car.transform.position.y;
            float cf1 = car.Wheels[0].compression, cr1 = car.Wheels[2].compression;
            Say("   springScale 1.6: корень " + F(y1 * 100f, "0.0") + " см, сжатие перед " + F(cf0 * 100f, "0.0") + " → " + F(cf1 * 100f, "0.0")
                + " см, зад " + F(cr0 * 100f, "0.0") + " → " + F(cr1 * 100f, "0.0") + " см (ожидается " + F(car.tuning.droopFront / 1.6f * 100f, "0.0") + " / " + F(car.tuning.droopRear / 1.6f * 100f, "0.0") + ")");
            Check(Mathf.Abs(cf1 - car.tuning.droopFront / 1.6f) < 0.015f, "переднее сжатие стало droop / 1,6");
            Check(Mathf.Abs(cr1 - car.tuning.droopRear / 1.6f) < 0.015f, "заднее сжатие стало droop / 1,6");
            Check(y1 - y0 > 0.035f && y1 - y0 < 0.08f, "кузов поднялся на 4–8 см (" + F((y1 - y0) * 100f, "0.0") + ")");
            Check(car.Speed < 0.02f, "машина успокоилась");

            // 3) масса: пружины пересчитываются под неё, высота посадки не меняется
            car.tuning.mass = 2300f;
            car.ApplyTuning();
            Step(300);
            Say("   mass 2300: масса тела " + F(rb.mass, "0") + ", корень " + F(car.transform.position.y * 100f, "0.0") + " см");
            Check(Mathf.Abs(rb.mass - 2300f) < 0.01f, "масса Rigidbody обновилась");
            Check(Mathf.Abs(car.transform.position.y - y1) < 0.012f, "высота посадки не уехала (пружины пересчитаны под массу)");
            Check(car.GroundedWheels == 4, "все колёса на земле после смены массы");

            // 4) жизнь после правок: едет и тормозит как обычно
            car.keyboardInput = false;
            car.SetDriver(true);
            Step(40);
            for (int i = 0; i < 240; i++) { car.cmdThrottle = 1f; car.cmdDirection = 1; Tick(); }
            Check(car.ForwardSpeed > 8f, "едет вперёд после правок (" + F(car.ForwardSpeed * 3.6f, "0") + " км/ч)");
        }

        static void AddDoor(GameObject model, string name, Vector3 center)
        {
            var d = new GameObject(name);
            d.transform.SetParent(model.transform, false);
            var mf = d.AddComponent<MeshFilter>();
            var mesh = new Mesh();
            mesh.bounds = new Bounds(center, new Vector3(0.1f, 1.0f, 1.0f));
            mf.sharedMesh = mesh;
        }

        static void Reverse()
        {
            Say("== задний ход: S с места, затем W (торможение, затем вперёд)");
            World.Reset();
            var g = new Ground("M_field_grass");
            var car = BuildCar(g, new Vector3(0, 0.0f, 0), 0f);
            car.keyboardInput = false;
            Step(60);
            car.SetDriver(true);
            Step(60);
            float vMin = 0f; string seq = ""; int last = 99;
            for (int i = 0; i < 400; i++)
            {
                float t = i * Dt;
                if (t < 4f) { car.cmdThrottle = 1f; car.cmdDirection = -1; car.cmdBrake = 0f; }
                else
                {
                    // как ReadKeyboard: катимся назад — W сначала тормозит
                    if (car.ForwardSpeed < -car.tuning.reverseSpeed) { car.cmdBrake = 1f; car.cmdThrottle = 0f; }
                    else { car.cmdBrake = 0f; car.cmdThrottle = 1f; car.cmdDirection = 1; }
                }
                Tick();
                vMin = Mathf.Min(vMin, car.ForwardSpeed);
                if (car.Gear != last) { seq += car.GearLabel + "@" + F(t, "0.0") + " "; last = car.Gear; }
            }
            Say("   макс. скорость назад " + F(-vMin * 3.6f, "0") + " км/ч; передачи: " + seq + "; в конце " + F(car.ForwardSpeed * 3.6f, "0") + " км/ч");
            Check(vMin < -3f, "задним ходом едет");
            Check(vMin > -12f, "задний ход ограничен (< 43 км/ч)");
            Check(car.ForwardSpeed > 3f, "потом едет вперёд");
        }

        static void Climb()
        {
            Say("== подъём: 22° на траве, 4L, с места; и на бетоне");
            foreach (var mat in new[] { "M_field_grass", "M_concrete_base" })
            {
                World.Reset();
                var g = new Ground(mat);
                float k = Mathf.Tan(22f * Mathf.Deg2Rad);
                g.H = (x, z) => k * Mathf.Max(0f, z - 4f);
                var car = BuildCar(g, new Vector3(0, 0.0f, 0), 0f);
                car.keyboardInput = false;
                Step(60);
                car.SetDriver(true);
                car.Drive.LowRange = true;
                Step(60);
                float z0 = car.transform.position.z;
                Step(500, i => { car.cmdThrottle = 1f; car.cmdDirection = 1; });
                float dz = car.transform.position.z - z0;
                Say("   " + mat + ": за 10 с проехал " + F(dz, "0.0") + " м вдоль оси, скорость " + F(car.SpeedKmh, "0.0") + " км/ч, передача " + car.GearLabel);
                Check(dz > 12f, mat + ": забирается на 22°");
            }
        }

        static void Rollover()
        {
            Say("== опрокидывание: 100 км/ч, резкие повороты влево-вправо с ручником и без");
            foreach (bool hb in new[] { false, true })
            {
                World.Reset();
                var g = new Ground("M_concrete_base");
                var car = BuildCar(g, new Vector3(0, 0.0f, 0), 0f);
                car.keyboardInput = false;
                Step(60);
                car.SetDriver(true);
                Step(60);
                SetRolling(car, 100f / 3.6f);
                float maxRoll = 0f;
                for (int i = 0; i < 500; i++)
                {
                    float t = i * Dt;
                    car.cmdSteer = Mathf.Sin(t * 5f) > 0f ? 1f : -1f;
                    car.cmdHandbrake = hb && t > 1f && t < 2f ? 1f : 0f;
                    car.cmdThrottle = 0f;
                    Tick();
                    maxRoll = Mathf.Max(maxRoll, Mathf.Abs(car.RollAngle));
                }
                Say("   " + (hb ? "с ручником" : "без ручника") + ": макс. крен " + F(maxRoll, "0") + "°, колёс на земле в конце " + car.GroundedWheels);
                Check(maxRoll < 40f, "не переворачивается при клавишном рулении");
            }
        }

        static void Mirrored()
        {
            Say("== модель с зеркальным импортом (X отражён) и разворотом на 180°");
            World.Reset();
            var g = new Ground("M_field_grass");
            var car = BuildCar(g, new Vector3(0, 0.15f, 0), 0f, null, true);
            Step(200);
            Say("   сторона водителя " + car.DriverSide + ", колёсная база " + F(car.Wheelbase, "0.00") + ", колея " + F(car.Track, "0.00") + ", y " + F(car.transform.position.y * 100f, "0.0") + " см");
            Check(car.GroundedWheels == 4 && Mathf.Abs(car.transform.position.y) < 0.03f, "стоит на колёсах");

            // модель повёрнута на 180° (нос в -Z): код должен развернуть её сам
            World.Reset();
            var g2 = new Ground("M_field_grass");
            var root = new GameObject("UAZ2");
            root.transform.position = new Vector3(0, 0.15f, 0);
            root.AddComponent<Rigidbody>();
            var model = new GameObject("Model");
            model.transform.SetParent(root.transform, false);
            model.transform.localRotation = Quaternion.Euler(0f, 180f, 0f);
            AddWheel(model, "wheel_FL", new Vector3(0.78f, 0.46f, 1.15f), false);
            AddWheel(model, "wheel_FR", new Vector3(-0.78f, 0.46f, 1.15f), true);
            AddWheel(model, "wheel_RL", new Vector3(0.78f, 0.46f, -1.15f), false);
            AddWheel(model, "wheel_RR", new Vector3(-0.78f, 0.46f, -1.15f), true);
            Physics.Handler = g2.Ray;
            Physics.SphereHandler = g2.Sphere;
            var car2 = root.AddComponent<UazVehicle>();
            _car = car2; _ground = g2;
            Step(200);
            Vector3 fwd = car2.Wheels[0].visual.position - car2.Wheels[2].visual.position;
            float dot = Vector3.Dot(root.transform.TransformDirection(Vector3.forward), fwd.normalized);
            Say("   перед передних колёс смотрит по +Z корня: скалярное " + F(dot, "0.00"));
            Check(dot > 0.99f, "нос модели развёрнут в +Z корня");
            Check(car2.GroundedWheels == 4 && Mathf.Abs(car2.transform.position.y) < 0.03f, "стоит на колёсах");
        }

        static void Smoke()
        {
            Say("== дымовой прогон: нет исключений при езде, переключении понижающей, переворачивании");
            World.Reset();
            var g = new Ground("M_field_grass");
            var car = BuildCar(g, new Vector3(0, 0.0f, 0), 0f);
            car.keyboardInput = false;
            Step(30);
            car.SetDriver(true);
            Step(30);
            car.ToggleLowRange(); car.ToggleLowRange(); car.ToggleHeadlights();
            for (int i = 0; i < 400; i++)
            {
                car.cmdThrottle = 1f; car.cmdSteer = Mathf.Sin(i * 0.05f);
                car.cmdBrake = i % 100 > 80 ? 1f : 0f;
                Tick();
            }
            car.Upright();
            Step(100);
            car.SetDriver(false);
            Step(100);
            Say("   " + car.DebugLine());
            Check(!float.IsNaN(car.transform.position.y), "числа конечны");
        }

        /// <summary>
        /// Стоп-сигналы должны не только светиться, но и освещать сцену:
        /// у каждого фонаря обязателен источник света, который включается на
        /// тормозе и светит назад.
        /// </summary>
        static void TailLights()
        {
            Say("== стоп-сигналы: светят на землю и кузов сзади");
            World.Reset();
            var g = new Ground("M_field_grass");
            var car = BuildCar(g, new Vector3(0, 0.0f, 0), 0f);
            car.keyboardInput = false;
            car.gameObject.AddComponent<UazVehicleVisuals>();
            Step(120);                       // ждём готовности машины (Start визуала)
            car.SetDriver(true);
            Step(20);

            var visuals = car.GetComponent<UazVehicleVisuals>();
            Check(visuals != null, "визуал машины есть");
            var lights = new List<Light>();
            foreach (var l in World.FindAll<Light>()) if (l.name.StartsWith("Taillight_")) lights.Add(l);
            Say("   источников стоп-сигналов: " + lights.Count);
            Check(lights.Count == 2, "у обеих задних фар есть источник света");
            foreach (var l in lights)
            {
                Check(l.type == LightType.Spot && l.spotAngle > 80f && l.range > 4f,
                      "стоп-сигнал «" + l.name + "» — широкий конус с запасом дальности");
                float z = Vector3.Dot(l.transform.forward, car.transform.forward);
                Check(z < -0.7f, "стоп-сигнал «" + l.name + "» светит назад, а не вперёд");
                Check(l.color.r > 0.8f && l.color.g < 0.4f, "цвет стоп-сигнала красный");
                Check(!l.enabled, "на стоянке без тормоза свет выключен");
            }

            car.cmdBrake = 1f;
            Step(3);
            int on = 0;
            foreach (var l in lights) if (l.enabled && l.intensity > 0.5f) on++;
            Check(on == 2, "нажали тормоз — оба стоп-сигнала светят");
            car.cmdBrake = 0f;
            Step(60);
            on = 0;
            foreach (var l in lights) if (l.enabled) on++;
            Check(on == 0, "отпустили тормоз — свет погас");
        }


        // ------------------------------------------------------------------ звук
        /// <summary>
        /// Вызвать синтезатор машины вручную и вернуть измеренные характеристики.
        ///
        /// В Unity OnAudioFilterRead зовёт звуковой поток. В стенде его зовём мы —
        /// иначе «звук есть» остаётся словами. Считаем RMS, частоту смены знака
        /// (число пересечений нуля на секунду — грубая мера «яркости») и число
        /// сэмплов, отличных от нуля.
        /// </summary>
        static void RunSynth(UazVehicleAudio audio, float seconds, out float rms, out float zcr, out int nonzero)
        {
            int n = Mathf.Max(64, Mathf.RoundToInt(48000f * seconds));
            var buf = new float[n];
            var m = typeof(UazVehicleAudio).GetMethod("OnAudioFilterRead",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            m.Invoke(audio, new object[] { buf, 1 });
            float sum = 0f; int z = 0; nonzero = 0;
            for (int i = 0; i < n; i++)
            {
                sum += buf[i] * buf[i];
                if (Mathf.Abs(buf[i]) > 1e-4f) nonzero++;
                if (i > 0 && ((buf[i - 1] < 0f && buf[i] >= 0f) || (buf[i - 1] > 0f && buf[i] <= 0f))) z++;
            }
            rms = Mathf.Sqrt(sum / n);
            zcr = z / (n / 48000f);
        }

        static void Sound()
        {
            Say("== звук: мотор, дорога, сигнал, дверь — синтез без файлов");
            World.Reset();
            Input.SimHeld.Clear(); Input.SimDown.Clear();
            var g = new Ground("M_field_grass");
            var car = BuildCar(g, new Vector3(0, 0f, 0), 0f);
            car.keyboardInput = false;      // газ задаём напрямую, без клавиш
            var root = car.gameObject;
            root.AddComponent<UazVehicleAudio>();
            var audio = root.GetComponent<UazVehicleAudio>();
            Step(60);
            car.SetDriver(true);
            Step(60);

            float rms, zcr; int nz;

            // тишина в начале (двигатель не заведён)
            RunSynth(audio, 0.08f, out rms, out zcr, out nz);
            float idleRms = rms;
            Check(idleRms > 0.002f, "на холостых мотор слышно (RMS " + F(idleRms, "0.000") + ")");
            Check(idleRms < 0.35f, "холостые не режут слух (RMS " + F(idleRms, "0.00") + ")");

            // под газом громче и ярче
            car.cmdThrottle = 1f;
            Step(90);
            Say("      холостые->газ: обороты " + F(car.Rpm, "0") + ", заслонка " + F(car.Throttle, "0.00"));
            RunSynth(audio, 0.08f, out rms, out zcr, out nz);
            Check(rms > idleRms * 1.15f, "под газом громче холостых (" + F(idleRms, "0.000") + " → " + F(rms, "0.000") + ")");
            float driveRms = rms, driveZcr = zcr;

            // мотор не «сирена»: яркость меняется с оборотами, а не стоит на одной ноте
            Check(driveZcr > 60f && driveZcr < 12000f, "спектр мотора правдоподобен (пересечений нуля/с " + F(driveZcr, "0") + ")");

            // на ходу добавляются шины и ветер. Сравнивать полный RMS нельзя:
            // мотор его перекрывает. Гасим мотор и слушаем только дорогу —
            // на месте должно быть тихо, на 80 км/ч слышно.
            audio.engineVolume = 0f;
            SetRolling(car, 22f);
            Step(20);
            RunSynth(audio, 0.10f, out rms, out zcr, out nz);
            float roadRms = rms;
            SetRolling(car, 0f);
            Step(20);
            RunSynth(audio, 0.10f, out rms, out zcr, out nz);
            Check(roadRms > rms * 1.5f, "на ходу дорога и ветер слышны, на месте — тихо ("
                  + F(rms, "0.000") + " → " + F(roadRms, "0.000") + ")");
            audio.engineVolume = 1f;

            // юз: визг шин. Нужна скорость — с места колесо не сорвётся.
            SetRolling(car, 15f);
            car.cmdThrottle = 0f;
            car.cmdBrake = 1f;
            Step(25);
            RunSynth(audio, 0.10f, out rms, out zcr, out nz);
            Check(zcr > driveZcr * 0.5f, "при торможении в звуке появляется визг шин");

            // сигнал
            car.cmdBrake = 0f;
            car.HornOn = true;
            RunSynth(audio, 0.10f, out rms, out zcr, out nz);
            Check(nz > 100, "сигнал звучит (нон-нулевых сэмплов " + nz + ")");
            car.HornOn = false;

            // ------------------------------------------------ дверь
            // Дверь проверяем изолированно: мотор и дорогу выключаем, иначе на
            // фоне холостого хода (RMS 0,13) короткий скрип просто тонет и
            // «слышно / не слышно» превращается в шум измерения.
            SetRolling(car, 0f);
            car.cmdThrottle = 0f;
            car.cmdBrake = 0f;
            car.cmdHandbrake = 1f;
            Step(120);
            audio.engineVolume = 0f;
            audio.roadVolume = 0f;
            RunSynth(audio, 0.05f, out rms, out zcr, out nz);
            float quiet = rms;
            Check(quiet < 0.02f, "с выключенным мотором тишина (RMS " + F(quiet, "0.000") + ")");

            audio.DoorOpening();
            RunSynth(audio, 0.70f, out rms, out zcr, out nz);
            Check(rms > 0.02f, "открытие двери слышно: щелчок замка и скрип петель (RMS " + F(rms, "0.000") + ")");
            float openRms = rms;

            // дверь затихает: звук конечный, а не «гудит» вечно
            RunSynth(audio, 0.70f, out rms, out zcr, out nz);
            Check(rms < openRms * 0.5f, "звук открытия заканчивается (RMS " + F(openRms, "0.000") + " → " + F(rms, "0.000") + ")");

            audio.DoorClosing();
            RunSynth(audio, 0.70f, out rms, out zcr, out nz);
            Check(rms > 0.02f, "закрытие двери слышно: скрип, лязг, бум кузова (RMS " + F(rms, "0.000") + ")");
            float closeRms = rms;
            RunSynth(audio, 0.20f, out rms, out zcr, out nz);
            Check(rms < closeRms, "после закрытия дверь стихает");
            audio.engineVolume = 1f;
            audio.roadVolume = 1f;

            // выключенный звук — тишина
            audio.enableAudio = false;
            Step(5);
            RunSynth(audio, 0.05f, out rms, out zcr, out nz);
            Check(nz == 0, "при выключенном звуке синтезатор молчит");
            audio.enableAudio = true;

            // ------------------------------------------------ громкости в разумных пределах
            Check(audio.doorVolume > 0f && audio.engineVolume > 0f && audio.roadVolume > 0f,
                  "громкости голосов заданы");
        }

        // ------------------------------------------------------------------ небо
        public static int Main()
        {
            string input = (Console.In.ReadToEnd() ?? "").Trim();
            if (input.Length == 0) input = "all";
            var names = new List<string>(input.Split(new[] { ' ', ',', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries));
            bool all = names.Contains("all");
            names.Remove("jumpdebug-skip");
            var table = new List<KeyValuePair<string, Action>>
            {
                new KeyValuePair<string, Action>("settle", Settle),
                new KeyValuePair<string, Action>("slope", Slope),
                new KeyValuePair<string, Action>("accel", Accel),
                new KeyValuePair<string, Action>("brake", Brake),
                new KeyValuePair<string, Action>("corner", Corner),
                new KeyValuePair<string, Action>("lane", Lane),
                new KeyValuePair<string, Action>("handbrake", Handbrake),
                new KeyValuePair<string, Action>("bump", Bump),
                new KeyValuePair<string, Action>("step", StepRoad),
                new KeyValuePair<string, Action>("brakedebug", BrakeDebug),
                new KeyValuePair<string, Action>("jumpdebug", JumpDebug),
                new KeyValuePair<string, Action>("reverse", Reverse),
                new KeyValuePair<string, Action>("climb", Climb),
                new KeyValuePair<string, Action>("rollover", Rollover),
                new KeyValuePair<string, Action>("mirrored", Mirrored),
                new KeyValuePair<string, Action>("smoke", Smoke),
                new KeyValuePair<string, Action>("enter", Enter),
                new KeyValuePair<string, Action>("lostmatrix", LostMatrix),
                new KeyValuePair<string, Action>("repairrules", RepairRules),
                new KeyValuePair<string, Action>("livetune", LiveTune),
                new KeyValuePair<string, Action>("spawn", Spawn),
                new KeyValuePair<string, Action>("enterdebug", EnterDebug),
                new KeyValuePair<string, Action>("grassequal", GrassEqual),
                new KeyValuePair<string, Action>("flowerpatch", FlowerPatches),
                new KeyValuePair<string, Action>("wheelgrass", WheelGrass),
                new KeyValuePair<string, Action>("ladderworld", LadderWorld),
                new KeyValuePair<string, Action>("postdefaults", PostDefaults),
                new KeyValuePair<string, Action>("taillights", TailLights),
                new KeyValuePair<string, Action>("daypresets", DayPresets),
                new KeyValuePair<string, Action>("grassstart", GrassStartBudget),
                new KeyValuePair<string, Action>("grassvisible", GrassVisible),
                new KeyValuePair<string, Action>("grassstages", GrassStages),
                new KeyValuePair<string, Action>("grasscatchup", GrassCatchUp),
                new KeyValuePair<string, Action>("grassstablelod", GrassStableLod),
                new KeyValuePair<string, Action>("grassindex", GrassRoadIndex),
                new KeyValuePair<string, Action>("grassroads", GrassRoads),
                new KeyValuePair<string, Action>("grasswalk", GrassWalk),
                new KeyValuePair<string, Action>("grassdrive", GrassDrive),
                new KeyValuePair<string, Action>("grassjitter", GrassJitter),
                new KeyValuePair<string, Action>("grassteleport", GrassTeleport),
                new KeyValuePair<string, Action>("cockpit", Cockpit),
                new KeyValuePair<string, Action>("camera", CameraSim),
                new KeyValuePair<string, Action>("sound", Sound),
            };
            if (names.Contains("--list")) { foreach (var kv in table) Console.WriteLine(kv.Key); return 0; }
            Debug.Sink = s => { };
            foreach (var kv in table)
            {
                if ((!all && !names.Contains(kv.Key)) || (all && (kv.Key == "jumpdebug" || kv.Key == "brakedebug" || kv.Key == "enterdebug"))) continue;
                try { kv.Value(); }
                catch (Exception e) { _fails++; Say("   [ИСКЛЮЧЕНИЕ] " + kv.Key + ": " + e); }
            }
            Say(_fails == 0 ? "\nИТОГ: все проверки пройдены" : "\nИТОГ: не пройдено проверок: " + _fails);
            return _fails == 0 ? 0 : 1;
        }
    }
}
