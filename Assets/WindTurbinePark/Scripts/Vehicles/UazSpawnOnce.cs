using UnityEngine;

namespace WindTurbinePark
{
    /// <summary>
    /// Одноразовый помощник автопоявления машины: на первом кадре (физика уже знает о земле) просит
    /// UazVehicleSpawner поставить «буханку» рядом с игроком и удаляет себя.
    /// </summary>
    public class UazSpawnOnce : MonoBehaviour
    {
        void Start()
        {
            UazVehicleSpawner.TrySpawn();
            Destroy(gameObject);
        }
    }
}
