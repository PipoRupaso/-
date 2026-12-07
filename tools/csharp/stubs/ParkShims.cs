// «Ширмы» вместо тяжёлых скриптов парка, чтобы проверять новый код, не таща в заглушки всю графику травы и
// ретро-фильтра. Должны ТОЧНО повторять публичные члены настоящих классов, которые используют проверяемые файлы.
// Если проверяются реальные GrassInstancer.cs / RetroPost.cs — эти ширмы не подключают (см. check.mjs, SHIMS).
using UnityEngine;

namespace WindTurbinePark
{
#if !REAL_PARK_SKY
    public class ParkSky : MonoBehaviour
    {
        public float coverage;
        public float night;
        public Vector3 sunDirection;
        public Color zenith, horizon, cloudLit, cloudShade;
        public static ParkSky Ensure() => null;
    }
#endif
#if !REAL_RETRO
    public class RetroPost : MonoBehaviour
    {
        public static void DisableInPlay() { }
        public static void AttachToAllCameras() { }
        public static RetroPost Ensure(Camera cam) { return null; }
    }
#endif
}
