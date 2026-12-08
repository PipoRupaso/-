// Прогон салона и камеры без Unity: настоящие UazVehicleCockpit и UazVehicleCamera против машины из UazSim.
// Запуск:  cd tools/csharp && node sim.mjs cockpit camera
//
// Что здесь настоящее: весь код поворота руля, педалей, стрелки и ручника; весь код камеры (кабина, орбита, пределы, земля).
// Что приближённо: меши узлов салона. Вместо настоящих вершин у узла один пустой Mesh с границами в центре настоящего меша
// (числа взяты из модели tools/uaz, см. BuildCar) — этого хватает, потому что код вращает узел вокруг точки, а центр меша
// показывает, куда уехал бы весь меш. Ожидаемые смещения посчитаны отдельно, по точкам шарниров и ходам из tools/uaz/dims.py.
using System;
using System.Collections.Generic;
using UnityEngine;
using WindTurbinePark;

namespace UazSim
{
    public static partial class Program
    {
        static Vector3 Delta(Vector3 a, Vector3 b) { return a - b; }

        static void NearCheck(float value, float expected, float tol, string what)
        {
            Check(Mathf.Abs(value - expected) <= tol, what + ": " + F(value, "0.000") + " (ожидалось " + F(expected, "0.000") + " ± " + F(tol, "0.000") + ")");
        }

        static void Cockpit()
        {
            CockpitRun(false);
            CockpitRun(true);
        }

        static void CockpitRun(bool mirror)
        {
            Say("== салон: руль, педали, сцепление, стрелка, ручник" + (mirror ? " — модель с зеркальным X" : ""));
            World.Reset();
            Input.SimHeld.Clear(); Input.SimDown.Clear(); Input.SimAxes.Clear();
            var g = new Ground("M_concrete_base");
            var car = BuildCar(g, new Vector3(0f, 0f, 0f), 0f, null, mirror);
            var root = car.gameObject;
            var ck = root.AddComponent<UazVehicleCockpit>();
            car.keyboardInput = false;
            Step(100);
            Check(ck.IsReady, "узлы салона найдены");
            car.SetDriver(true);
            Step(20);

            Transform wheel = UazVehicle.FindDeep(car.model, "steering_wheel");
            Transform gas = UazVehicle.FindDeep(car.model, "pedal_gas");
            Transform brake = UazVehicle.FindDeep(car.model, "pedal_brake");
            Transform clutch = UazVehicle.FindDeep(car.model, "pedal_clutch");
            Transform needle = UazVehicle.FindDeep(car.model, "speedo_needle");
            Transform lever = UazVehicle.FindDeep(car.model, "handbrake_lever");

            Vector3 hub0 = car.LocalCenterOf(wheel);
            Vector3 gas0 = car.LocalCenterOf(gas);
            Vector3 brake0 = car.LocalCenterOf(brake);
            Vector3 clutch0 = car.LocalCenterOf(clutch);
            Vector3 lever0 = car.LocalCenterOf(lever);
            Vector3 needle0 = car.LocalCenterOf(needle);

            // ---- руль
            float phi = UazVehicleCockpit.WheelPhiDeg * Mathf.Deg2Rad;
            Vector3 up0 = car.FromModelDir(new Vector3(0f, Mathf.Cos(phi), Mathf.Sin(phi)));      // верх обода в покое (система машины)
            car.cmdSteer = 0.2f;
            Step(40);
            float steer = car.Steer;
            Quaternion rel = Quaternion.Inverse(root.transform.rotation) * wheel.rotation;
            float ang = Quaternion.Angle(rel, Quaternion.identity);
            Say("   D: положение руля " + F(steer, "0.00") + ", поворот обода " + F(ang, "0") + "°");
            Check(steer > 0.1f, "физика приняла поворот направо");
            Check(Vector3.Dot(rel * up0, Vector3.right) > 0.3f, "вправо: верх обода уходит к правому борту");
            NearCheck(ang, steer * 540f, 6f, "угол обода = положение × 1,5 оборота");
            Check((car.LocalCenterOf(wheel) - hub0).magnitude < 0.002f, "ступица на месте: руль вращается вокруг своей оси");

            car.cmdSteer = -0.2f;
            Step(60);
            rel = Quaternion.Inverse(root.transform.rotation) * wheel.rotation;
            Check(Vector3.Dot(rel * up0, Vector3.right) < -0.3f, "влево: верх обода уходит к левому борту");

            car.cmdSteer = 1f;
            Step(120);
            rel = Quaternion.Inverse(root.transform.rotation) * wheel.rotation;
            ang = Quaternion.Angle(rel, Quaternion.identity);
            Say("   упор вправо: положение " + F(car.Steer, "0.00") + ", обод " + F(ang, "0") + "° (540° = полтора оборота)");
            Check(car.Steer > 0.95f && ang > 170f, "до упора руль делает полтора оборота (в кватернионе 540° = 180°)");
            car.cmdSteer = 0f;
            Step(120);
            rel = Quaternion.Inverse(root.transform.rotation) * wheel.rotation;
            Check(Quaternion.Angle(rel, Quaternion.identity) < 3f, "отпустили — руль вернулся в центр");

            // ---- газ
            car.cmdThrottle = 1f;
            Step(50);
            Vector3 d = Delta(car.LocalCenterOf(gas), gas0);
            Say("   газ: смещение центра педали " + d);
            NearCheck(d.y, -0.022f, 0.004f, "педаль газа уходит вниз");
            NearCheck(d.z, 0.0126f, 0.004f, "…и чуть вперёд (носком)");
            car.cmdThrottle = 0f;
            Step(60);
            Check(Delta(car.LocalCenterOf(gas), gas0).magnitude < 0.002f, "газ отпущен — педаль вернулась");

            // ---- тормоз
            car.cmdBrake = 1f;
            Step(40);
            d = Delta(car.LocalCenterOf(brake), brake0);
            Say("   тормоз: смещение центра педали " + d + ", сцепление " + Delta(car.LocalCenterOf(clutch), clutch0));
            NearCheck(d.z, 0.042f, 0.005f, "педаль тормоза уходит вперёд");
            Check(Mathf.Abs(d.y) < 0.012f, "…почти по дуге вокруг верхнего шарнира");
            Check(Delta(car.LocalCenterOf(gas), gas0).magnitude < 0.002f, "газ при этом не шевелится");
            car.cmdBrake = 0f;
            Step(60);
            Check(Delta(car.LocalCenterOf(brake), brake0).magnitude < 0.002f, "тормоз отпущен — педаль вернулась");

            // ---- ручник
            car.cmdHandbrake = 1f;
            Step(60);
            d = Delta(car.LocalCenterOf(lever), lever0);
            Say("   ручник: смещение центра рычага " + d + ", Handbrake " + F(car.Handbrake, "0.00"));
            NearCheck(d.y, 0.049f, 0.006f, "рычаг ручника поднимается");
            NearCheck(d.z, 0.043f, 0.006f, "…и подходит к шарниру");
            car.cmdHandbrake = 0f;
            Step(80);
            Check(Delta(car.LocalCenterOf(lever), lever0).magnitude < 0.003f, "ручник отпущен — рычаг опустился");

            // ---- сцепление: на разгоне автомат переключается, педаль сцепления выжимается на время переключения
            Step(40);
            float maxClutch = 0f;
            int shiftFrames = 0;
            car.cmdThrottle = 1f;
            for (int i = 0; i < 700; i++)
            {
                Tick();
                if (car.Shifting) shiftFrames++;
                float dz = car.LocalCenterOf(clutch).z - clutch0.z;
                if (dz > maxClutch) maxClutch = dz;
            }
            Say("   разгон: " + F(car.SpeedKmh, "0") + " км/ч, передача " + car.GearLabel + ", кадров переключения " + shiftFrames + ", ход сцепления " + F(maxClutch, "0.000") + " м");
            Check(shiftFrames > 0, "на разгоне были переключения передач");
            Check(maxClutch > 0.040f, "на время переключения педаль сцепления выжимается (ход центра > 4 см)");
            car.cmdThrottle = 0f;
            car.cmdBrake = 1f;
            for (int i = 0; i < 1200 && car.Speed > 0.3f; i++) Tick();
            car.cmdBrake = 0f;
            Step(100);
            Check(Delta(car.LocalCenterOf(clutch), clutch0).magnitude < 0.003f, "после переключения сцепление отпущено");

            // ---- стрелка спидометра: смотрит по шкале (0 — слева-снизу, 60 — вверх, 120 — справа-снизу)
            Vector3 dialModel = new Vector3(
                UazVehicleCockpit.ClusterX1 + (UazVehicleCockpit.ClusterX0 - UazVehicleCockpit.ClusterX1) * UazVehicleCockpit.SpeedoU,
                UazVehicleCockpit.ClusterY0 + (UazVehicleCockpit.ClusterY1 - UazVehicleCockpit.ClusterY0) * UazVehicleCockpit.SpeedoV,
                UazVehicleCockpit.ClusterZ0 + (UazVehicleCockpit.ClusterZ1 - UazVehicleCockpit.ClusterZ0) * UazVehicleCockpit.SpeedoV);
            Vector3 dial = car.FromModel(dialModel);
            Vector3 upC = car.FromModelDir(new Vector3(0f, UazVehicleCockpit.ClusterY1 - UazVehicleCockpit.ClusterY0, UazVehicleCockpit.ClusterZ1 - UazVehicleCockpit.ClusterZ0).normalized);
            Vector3 rightC = car.FromModelDir(new Vector3(-1f, 0f, 0f));
            // центр меша стрелки (вместе с колпачком) лежит не строго на оси стрелки, поэтому сравниваем не направление, а ПОВОРОТ
            // от исходной позы модели: по часовой для водителя (вправо по шкале), на долю шкалы × 270°
            Func<Vector3, float> dialAngle = v => Mathf.Atan2(Vector3.Dot(v, rightC), Vector3.Dot(v, upC)) * Mathf.Rad2Deg;
            float a0 = dialAngle(needle0 - dial);
            float[] kmh = { 0f, 30f, 60f, 100f, 120f };
            foreach (float k in kmh)
            {
                for (int i = 0; i < 100; i++) { SetRolling(car, k / 3.6f); Tick(); }
                float t = Mathf.Clamp01(car.SpeedKmh / UazVehicleCockpit.SpeedoMaxKmh);
                float turned = Mathf.DeltaAngle(a0, dialAngle(car.LocalCenterOf(needle) - dial));      // −180…180, по часовой +
                float want = Mathf.DeltaAngle(0f, t * UazVehicleCockpit.SpeedoSweepDeg);
                Say("   " + F(k, "0") + " км/ч (по физике " + F(car.SpeedKmh, "0.0") + "): стрелка повёрнута на " + F(turned, "0.0") + "° по часовой, по шкале нужно " + F(want, "0.0") + "°");
                Check(Mathf.Abs(Mathf.DeltaAngle(turned, want)) < 3f, "стрелка на " + F(k, "0") + " км/ч повёрнута по шкале и в ту сторону");
            }
            Check((car.LocalCenterOf(needle) - needle0).magnitude > 0.02f, "стрелка сдвинулась с нуля");
            // ноль — слева-снизу, как нарисовано в модели
            for (int i = 0; i < 160; i++) { SetRolling(car, 0f); Tick(); }
            Check((car.LocalCenterOf(needle) - needle0).magnitude < 0.003f, "на нуле стрелка в исходной позе модели");

            // ---- водитель вышел: руль по центру, педали отпущены
            car.cmdThrottle = 1f; car.cmdSteer = 1f;
            Step(30);
            car.SetDriver(false);
            Step(100);
            rel = Quaternion.Inverse(root.transform.rotation) * wheel.rotation;
            Check(Quaternion.Angle(rel, Quaternion.identity) < 3f, "в пустой машине руль по центру");
            Check(Delta(car.LocalCenterOf(gas), gas0).magnitude < 0.002f, "в пустой машине газ отпущен");
        }

        // ======================================================================================== камера
        static void CameraSim()
        {
            Say("== камера: вид из кабины и орбита вокруг центра машины");
            World.Reset();
            Input.SimHeld.Clear(); Input.SimDown.Clear(); Input.SimAxes.Clear();
            var g = new Ground("M_concrete_base");
            var car = BuildCar(g, new Vector3(0f, 0f, 0f), 0f);
            var root = car.gameObject;
            var camGo = new GameObject("View");
            camGo.tag = "MainCamera";
            var cam = camGo.AddComponent<Camera>();
            cam.fieldOfView = 62f;
            cam.nearClipPlane = 0.3f;
            var cc = root.AddComponent<UazVehicleCamera>();
            car.keyboardInput = false;
            Step(100);
            car.SetDriver(true);
            Step(10);
            cc.Attach(cam, 62f);
            Step(60);

            Func<Vector3> pivot = () => root.transform.TransformPoint(car.FromModel(new Vector3(0f, cc.orbitHeight, 0f)));
            Func<Vector3> eye = () => root.transform.TransformPoint(car.EyeLocal);

            // ---- из кабины
            Check(cc.mode == UazVehicleCamera.Mode.Cockpit, "после Attach — вид из кабины");
            Check((cam.transform.position - eye()).magnitude < 0.02f, "камера в глазах водителя");
            Check(cam.nearClipPlane < 0.1f, "ближняя плоскость малая: руль и торпедо не обрезаются (" + F(cam.nearClipPlane, "0.00") + " м)");
            Check(Vector3.Angle(cam.transform.forward, root.transform.forward) < 1f, "смотрит вперёд по ходу машины");
            Check(Cursor.lockState == CursorLockMode.Locked, "мышь захвачена сразу при посадке");

            Input.SimAxes["Mouse X"] = 3f;
            Step(40);
            Say("   мышь вправо без конца: голова повёрнута на " + F(cc.LookYaw, "0.0") + "°");
            NearCheck(cc.LookYaw, 150f, 0.5f, "голова упирается в предел 150° вправо");
            Check(Mathf.Abs(Vector3.Angle(cam.transform.forward, root.transform.forward) - 150f) < 2f, "камера и правда смотрит почти назад");
            Input.SimAxes["Mouse X"] = -3f;
            Step(80);
            NearCheck(cc.LookYaw, -150f, 0.5f, "влево — предел −150°");
            Input.SimAxes["Mouse X"] = 0f;
            Input.SimAxes["Mouse Y"] = 3f;
            Step(40);
            Check(cc.LookPitch < -60f && cc.LookPitch > -66f, "вверх голова поднимается до предела (" + F(cc.LookPitch, "0") + "°)");
            Input.SimAxes["Mouse Y"] = -3f;
            Step(60);
            Check(cc.LookPitch > 65f && cc.LookPitch < 71f, "вниз — до предела (" + F(cc.LookPitch, "0") + "°)");
            Input.SimAxes["Mouse Y"] = 0f;

            // на стоянке взгляд остаётся
            Input.SimAxes["Mouse X"] = 3f; Step(2); Input.SimAxes["Mouse X"] = 0f;
            float yaw0 = cc.LookYaw;
            Step(250);
            NearCheck(cc.LookYaw, yaw0, 0.5f, "на стоянке голова остаётся там, куда её повернули");
            // в движении возвращается вперёд
            for (int i = 0; i < 300; i++) { SetRolling(car, 10f); Tick(); }
            Check(Mathf.Abs(cc.LookYaw) < 3f && Mathf.Abs(cc.LookPitch) < 3f, "в движении без мыши взгляд сам возвращается вперёд (" + F(cc.LookYaw, "0.0") + "°, " + F(cc.LookPitch, "0.0") + "°)");
            for (int i = 0; i < 120; i++) { SetRolling(car, 0f); Tick(); }

            // ---- C — внешний вид, орбита вокруг центра кузова
            Press(KeyCode.C);
            Step(80);
            Check(cc.mode == UazVehicleCamera.Mode.Orbit, "C включает внешнюю камеру");
            Vector3 pv = pivot();
            Vector3 rel0 = cam.transform.position - pv;
            Say("   центр кузова (ось орбиты): " + pv + ", камера на " + F(rel0.magnitude, "0.00") + " м");
            Check(Mathf.Abs(pv.z - root.transform.position.z) < 0.1f && Mathf.Abs(pv.x - root.transform.position.x) < 0.05f, "ось орбиты проходит через середину машины, а не через место водителя");
            Check(Mathf.Abs(pv.z - eye().z) > 1f, "…место водителя в стороне от оси (" + F(Mathf.Abs(pv.z - eye().z), "0.0") + " м)");
            NearCheck(rel0.magnitude, cc.orbitDistance, 0.1f, "расстояние до центра машины");
            Check(Vector3.Angle(cam.transform.forward, -rel0) < 0.5f, "камера смотрит ровно в центр машины");
            Check(root.transform.InverseTransformPoint(cam.transform.position).z < -6f, "по умолчанию — за кормой");
            Check(cam.nearClipPlane > 0.2f, "ближняя плоскость вернулась к обычной");

            // ---- без пределов: три полных оборота
            Input.SimAxes["Mouse X"] = 3f;
            float prevAz = float.NaN, total = 0f, maxDev = 0f, maxLook = 0f;
            bool[] quad = new bool[4];
            for (int i = 0; i < 165; i++)
            {
                Tick();
                Vector3 r = root.transform.InverseTransformDirection(cam.transform.position - pivot());
                float az = Mathf.Atan2(r.x, r.z) * Mathf.Rad2Deg;
                if (!float.IsNaN(prevAz)) total += Mathf.DeltaAngle(prevAz, az);
                prevAz = az;
                quad[Mathf.Clamp((int)((az + 180f) / 90f), 0, 3)] = true;
                maxDev = Mathf.Max(maxDev, Mathf.Abs((cam.transform.position - pivot()).magnitude - cc.orbitDistance));
                maxLook = Mathf.Max(maxLook, Vector3.Angle(cam.transform.forward, pivot() - cam.transform.position));
            }
            Input.SimAxes["Mouse X"] = 0f;
            Say("   облёт: " + F(Mathf.Abs(total), "0") + "° по горизонтали, отклонение от радиуса ≤ " + F(maxDev, "0.00") + " м, взгляд мимо центра ≤ " + F(maxLook, "0.0") + "°");
            Check(Mathf.Abs(total) > 1000f, "три оборота подряд без упора (> 1000°)");
            Check(quad[0] && quad[1] && quad[2] && quad[3], "камера побывала со всех четырёх сторон машины");
            Check(maxDev < 0.15f, "всё время на одном расстоянии от центра");
            Check(maxLook < 1f, "всё время смотрит в центр");
            Check(Mathf.Abs(cc.LookYaw) <= 180.01f, "накопленный угол приведён к ±180° — числа не растут");

            // ---- по вертикали
            Input.SimAxes["Mouse Y"] = -3f;
            Step(30);
            Input.SimAxes["Mouse Y"] = 0f;
            Step(40);
            Vector3 top = cam.transform.position - pivot();
            Say("   сверху: камера на " + F(top.y, "0.0") + " м выше центра, взгляд вниз " + F(-cam.transform.forward.y, "0.000"));
            Check(cam.transform.forward.y < -0.99f, "вертикаль без упора: взгляд строго сверху вниз");
            Check(top.y > cc.orbitDistance - 0.3f, "камера стоит над машиной");
            Check(Vector3.Angle(cam.transform.forward, -top) < 0.5f, "и всё так же смотрит в центр");

            Input.SimAxes["Mouse Y"] = 3f;
            Step(15);                                    // примерно к горизонту, но выше «пола»
            Input.SimAxes["Mouse Y"] = 0f;
            Step(30);
            Input.SimAxes["Mouse Y"] = 3f;
            Step(40);                                    // и до предела снизу
            Input.SimAxes["Mouse Y"] = 0f;
            Step(120);
            Vector3 low = cam.transform.position;
            Say("   снизу: камера на высоте " + F(low.y, "0.00") + " м, " + F((low - pivot()).magnitude, "0.00") + " м от центра, взгляд вверх " + F(cam.transform.forward.y, "0.000"));
            Check(cam.transform.forward.y > 0.99f, "снизу вверх: предел почти строго вверх");
            Check(low.y > 0.05f, "земля камеру не пропускает");
            Check((low - pivot()).magnitude < 1.5f, "под землю камера не уходит, а подъезжает к машине");

            // ---- без возврата: в движении внешняя камера остаётся там, куда её повернули
            Input.SimAxes["Mouse Y"] = -3f;
            Step(14);
            Input.SimAxes["Mouse Y"] = 0f;
            Input.SimAxes["Mouse X"] = 3f;
            Step(27);
            Input.SimAxes["Mouse X"] = 0f;
            Step(30);
            float look0 = cc.LookYaw, pitch0 = cc.LookPitch;
            for (int i = 0; i < 400; i++) { SetRolling(car, 10f); Tick(); }
            Say("   поворот " + F(look0, "0") + "° на стоянке → после 8 с езды " + F(cc.LookYaw, "0") + "°");
            Check(Mathf.Abs(Mathf.DeltaAngle(cc.LookYaw, look0)) < 0.5f && Mathf.Abs(cc.LookPitch - pitch0) < 0.5f, "внешняя камера сама не возвращается: повернули — стоит");
            Vector3 relNow = root.transform.InverseTransformPoint(cam.transform.position);
            Check(relNow.z > 2f, "камера осталась спереди (смотрит на машину в лоб), хотя она едет");

            // ---- C назад: опять кабина; выход возвращает камеру игроку
            Press(KeyCode.C);
            Step(80);
            Check(cc.mode == UazVehicleCamera.Mode.Cockpit && (cam.transform.position - eye()).magnitude < 0.05f, "C ещё раз — снова из кабины");
            Check(cam.nearClipPlane < 0.1f, "и ближняя плоскость снова малая");
            cc.Detach();
            Check(Mathf.Abs(cam.nearClipPlane - 0.3f) < 0.001f && Mathf.Abs(cam.fieldOfView - 62f) < 0.001f, "Detach вернул ближнюю плоскость и поле зрения игрока");

            // ---- повторная посадка всегда начинается с первого лица, даже если выходили из внешнего вида
            cc.Attach(cam, 62f);
            Press(KeyCode.C);
            Step(30);
            Check(cc.mode == UazVehicleCamera.Mode.Orbit, "(подготовка) переключились наружу");
            cc.Detach();
            cc.Attach(cam, 62f);
            Step(80);
            Check(cc.mode == UazVehicleCamera.Mode.Cockpit && (cam.transform.position - eye()).magnitude < 0.05f, "новая посадка снова начинается с вида из кабины");
            cc.Detach();
        }
    }
}
