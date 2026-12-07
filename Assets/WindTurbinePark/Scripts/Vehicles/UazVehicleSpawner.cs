using UnityEngine;

namespace WindTurbinePark
{
    /// <summary>
    /// Ставит «буханку» рядом с игроком. Два пути:
    ///  1) меню Tools → ВЭУ → 8 кладёт машину в сцену (она сохраняется вместе со сценой);
    ///  2) если в сцене машины нет, после нажатия Play она появляется сама — берётся префаб из
    ///     Resources/Vehicles/UAZ_Bukhanka (его собирает редактор сам после импорта модели, меню 8 тоже).
    /// Так машина есть даже в сцене, собранной до её появления в проекте, и без лишних кнопок.
    /// </summary>
    public static class UazVehicleSpawner
    {
        /// <summary>Путь префаба внутри Resources (без расширения).</summary>
        public const string ResourcePath = "Vehicles/UAZ_Bukhanka";

        static bool _warned;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void AutoSpawn()
        {
            if (!Application.isPlaying) return;
            if (ParkFind.First<UazVehicle>() != null) return;                 // машина уже стоит в сцене
            if (ParkFind.First<PlayerClimber>() == null) return;              // не сцена парка
            var go = new GameObject("UazSpawn");
            go.AddComponent<UazSpawnOnce>();
        }

        /// <summary>Вызывает UazSpawnOnce на первом кадре.</summary>
        public static void TrySpawn()
        {
            if (ParkFind.First<UazVehicle>() != null) return;
            var player = ParkFind.First<PlayerClimber>();
            if (player == null) return;
            var prefab = Resources.Load<GameObject>(ResourcePath);
            if (prefab == null)
            {
                if (!_warned)
                {
                    _warned = true;
                    Debug.LogWarning("[Буханка] префаба нет в Resources/" + ResourcePath + ". " +
                                     "Подождите конца импорта и выберите Tools → ВЭУ → 8. Буханка: собрать и поставить в сцену");
                }
                return;
            }
            SpawnNear(player.transform, prefab);
        }

        /// <summary>
        /// Найти ровное свободное место на кольце 6,5–14 м от точки anchor (игрок): пологая земля под кузовом и
        /// никаких коллайдеров в габарите. Сначала сзади и сбоку от игрока — спереди у ВЭУ обычно башня.
        /// Возвращает true, если место найдено физикой; иначе pos — запасная точка.
        /// </summary>
        public static bool FindSpot(Transform anchor, out Vector3 pos, out Vector3 toAnchor)
        {
            Vector3 p = anchor.position;
            Vector3 fwd = Vector3.ProjectOnPlane(anchor.forward, Vector3.up);
            if (fwd.sqrMagnitude < 0.01f) fwd = Vector3.forward;
            fwd.Normalize();

            float[] radii = { 6.5f, 8.5f, 11f, 14f };
            float[] angles = { 150f, -150f, 115f, -115f, 180f, 80f, -80f, 45f, -45f, 0f };
            pos = p - fwd * 7f;
            toAnchor = fwd;
            for (int ri = 0; ri < radii.Length; ri++)
            {
                for (int ai = 0; ai < angles.Length; ai++)
                {
                    Vector3 dir = Quaternion.Euler(0f, angles[ai], 0f) * fwd;
                    Vector3 c = p + dir * radii[ri];
                    RaycastHit hit;
                    if (!Physics.Raycast(c + Vector3.up * 40f, Vector3.down, out hit, 120f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                        continue;
                    if (hit.normal.y < 0.97f) continue;
                    Quaternion rot = Quaternion.LookRotation(dir, Vector3.up);
                    if (Physics.CheckBox(hit.point + Vector3.up * 1.3f, new Vector3(1.4f, 1.1f, 2.8f), rot,
                                         Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                        continue;
                    pos = hit.point;
                    Vector3 back = p - pos;
                    back.y = 0f;
                    toAnchor = back.sqrMagnitude > 0.01f ? back.normalized : fwd;
                    return true;
                }
            }
            RaycastHit h2;
            if (Physics.Raycast(pos + Vector3.up * 40f, Vector3.down, out h2, 120f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                pos = h2.point;
            else pos = new Vector3(pos.x, p.y, pos.z);
            Vector3 b2 = p - pos;
            b2.y = 0f;
            if (b2.sqrMagnitude > 0.01f) toAnchor = b2.normalized;
            return false;
        }

        /// <summary>Курс машины так, чтобы водительская дверь (сторона driverSide) смотрела на игрока.</summary>
        public static Quaternion YawForDriverDoor(Vector3 toAnchor, float driverSide)
        {
            Vector3 carForward = Quaternion.Euler(0f, -90f * driverSide, 0f) * toAnchor;
            return Quaternion.LookRotation(carForward, Vector3.up);
        }

        /// <summary>Поставить машину рядом с игроком (рантайм).</summary>
        public static UazVehicle SpawnNear(Transform anchor, GameObject prefab)
        {
            Vector3 pos, toAnchor;
            FindSpot(anchor, out pos, out toAnchor);
            GameObject go = Object.Instantiate(prefab, pos + Vector3.up * 0.25f, Quaternion.identity);
            go.name = "UAZ_Bukhanka";
            var car = go.GetComponent<UazVehicle>();
            if (car == null) return null;
            car.Teleport(pos + Vector3.up * 0.25f, YawForDriverDoor(toAnchor, car.DriverSide));
            return car;
        }
    }
}
