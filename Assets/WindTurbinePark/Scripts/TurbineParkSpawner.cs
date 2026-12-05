using UnityEngine;

namespace WindTurbinePark
{
    /// <summary>
    /// Расстановка машин в сцене «в поле»: сетка с разбросом, случайный
    /// поворот и ветер. Полезно, чтобы сразу увидеть парк, а не одну башню.
    /// </summary>
    public class TurbineParkSpawner : MonoBehaviour
    {
        public GameObject[] turbinePrefabs = new GameObject[0];
        public int count = 8;
        public float spacing = 95f;
        public Vector2 jitter = new Vector2(14f, 14f);
        public bool randomYaw = true;
        public Vector2 windRange = new Vector2(0.5f, 1.2f);

        [ContextMenu("Spawn")]
        public void Spawn()
        {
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
                var ctl = go.GetComponent<WindTurbineController>();
                if (ctl != null)
                {
                    ctl.windFactor = Random.Range(windRange.x, windRange.y);
                    ctl.nominalRpm = Random.Range(11f, 18f);
                }
                go.name = $"{prefab.name}_{i:00}";
            }
        }
    }
}
