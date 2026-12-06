using UnityEngine;

namespace WindTurbinePark
{
    /// <summary>
    /// Расстановка машин в сцене «в поле».
    ///
    /// Два режима:
    ///   * useSites = true  — машины ставятся по точкам из field.json
    ///     (то же поле 6400 × 6400 м = 6.4 км, что и в браузерном превью):
    ///     позиция, высота и поворот берутся с карты, ничего подгонять
    ///     руками не нужно;
    ///   * useSites = false — сетка с разбросом, если карты под рукой нет.
    ///
    /// Меню Tools/ВЭУ/3 заполняет sites автоматически.
    /// </summary>
    public class TurbineParkSpawner : MonoBehaviour
    {
        [System.Serializable]
        public class Site
        {
            public int prefabIndex;
            public Vector3 position;
            public float yaw;
            public float groundY;
        }

        [Header("Источник расстановки")]
        public bool useSites = false;
        public Site[] sites = new Site[0];

        [Header("Сетка (если карты нет)")]
        public GameObject[] turbinePrefabs = new GameObject[0];
        public int count = 8;
        public float spacing = 95f;
        public Vector2 jitter = new Vector2(14f, 14f);
        public bool randomYaw = true;

        [Header("Обороты (индивидуальный характер машины)")]
        [Tooltip("Диапазон номинальных оборотов ротора, об/мин")]
        public Vector2 windRange = new Vector2(10.5f, 12.5f);

        void Start()
        {
            // небо с облаками и время суток по реальным часам появляются сами,
            // даже если сцену собрали до их появления
            ParkSky.Ensure();
            DaylightCycle.Ensure();
            ParkHud.Ensure();
        }

        [ContextMenu("Spawn")]
        public void Spawn()
        {
            if (useSites && sites != null && sites.Length > 0)
            {
                SpawnFromSites();
                return;
            }
            if (turbinePrefabs == null || turbinePrefabs.Length == 0) return;
            int cols = Mathf.CeilToInt(Mathf.Sqrt(count));
            for (int i = 0; i < count; i++)
            {
                var prefab = turbinePrefabs[i % turbinePrefabs.Length];
                int cx = i % cols, cz = i / cols;
                Vector3 p = new Vector3((cx - cols * 0.5f) * spacing, 0f,
                                        (cz - cols * 0.5f) * spacing);
                p.x += Random.Range(-jitter.x, jitter.x);
                p.z += Random.Range(-jitter.y, jitter.y);
                var go = Instantiate(prefab, p, Quaternion.identity, transform);
                if (randomYaw) go.transform.rotation = Quaternion.Euler(0f, Random.Range(0f, 360f), 0f);
                Tune(go, prefab.name + "_" + i.ToString("00"));
            }
        }

        /// <summary>Машины строго по точкам карты: подошва на высоте рельефа.</summary>
        public void SpawnFromSites()
        {
            for (int i = 0; i < sites.Length; i++)
            {
                var s = sites[i];
                if (turbinePrefabs == null || turbinePrefabs.Length == 0) return;
                int pi = Mathf.Clamp(s.prefabIndex, 0, turbinePrefabs.Length - 1);
                var prefab = turbinePrefabs[pi];
                var go = Instantiate(prefab, s.position, Quaternion.Euler(0f, s.yaw, 0f), transform);
                Tune(go, $"WTG_{i + 1:00}");
            }
        }

        void Tune(GameObject go, string niceName)
        {
            var ctl = go.GetComponent<WindTurbineController>();
            if (ctl != null)
            {
                // поля windFactor у контроллера нет: сила ветра теперь общая
                // (WindSystem), а индивидуальным остаётся только темп ротора
                ctl.nominalRpm = Random.Range(windRange.x, windRange.y);
                // все машины смотрят в одну сторону — общий ветер
                ctl.followWind = true;
                ctl.yawJitter = 0f;
            }
            go.name = niceName;
        }
    }
}
