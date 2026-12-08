using UnityEngine;

namespace WindTurbinePark
{
    /// <summary>
    /// Минимальный комплект ходьбы: ставит на объект CharacterController и
    /// камеру от первого лица. Нужен, чтобы сцена запускалась «из коробки» —
    /// без ручной сборки игрока.
    ///
    /// Повесить на пустой объект у подножия ВЭУ (это делает меню
    /// Tools → ВЭУ → 5). PlayerClimber сам подхватит эту камеру, если поле
    /// view пустое.
    /// </summary>
    [RequireComponent(typeof(CharacterController))]
    [RequireComponent(typeof(PlayerClimber))]
    public class FirstPersonRig : MonoBehaviour
    {
        [Tooltip("Высота глаз над землёй, м")]
        public float eyeHeight = 1.68f;
        [Tooltip("Радиус капсулы игрока, м")]
        public float radius = 0.32f;
        [Tooltip("Угол обзора, градусы")]
        public float fieldOfView = 62f;

        void Awake()
        {
            var cc = GetComponent<CharacterController>();
            cc.height = eyeHeight;
            cc.radius = radius;
            cc.center = new Vector3(0f, eyeHeight * 0.5f, 0f);
            cc.slopeLimit = 50f;
            cc.stepOffset = 0.45f;          // чтобы не спотыкаться о бетонную плиту
            cc.skinWidth = 0.04f;

            var player = GetComponent<PlayerClimber>();
            if (player == null) return;

            if (player.view == null)
            {
                var camT = transform.Find("View");
                if (camT == null)
                {
                    var camGo = new GameObject("View");
                    camGo.transform.SetParent(transform, false);
                    camGo.transform.localPosition = new Vector3(0f, eyeHeight * 0.92f, 0f);
                    var cam = camGo.AddComponent<Camera>();
                    cam.tag = "MainCamera";
                    cam.nearClipPlane = 0.05f;
                    cam.farClipPlane = 3000f;
                    cam.fieldOfView = fieldOfView;
                    cam.allowHDR = false;
                    cam.allowMSAA = false;
                    camT = camGo.transform;
                }
                player.view = camT.GetComponent<Camera>();
            }
            else
            {
                player.view.fieldOfView = fieldOfView;
            }

            // Тело игрока (FirstPersonBody) удалено по просьбе: вид строго от
            // первого лица, тело не рисуется. Если на объекте игрока остался
            // компонент из старой сборки (v13 и раньше), старые сцены хранят
            // ссылку на удалённый скрипт — Unity покажет «Missing (Mono Script)».
            // Поэтому пробуем снять такой компонент по имени, не заходя в типы.
            RemoveLegacyBody();

            // ретро-фильтр на камере игрока: виньетка, зерно, «мыло» по краям
            if (player.view != null)
            {
                player.view.nearClipPlane = 0.05f;
                player.view.farClipPlane = 8000f;   // карта 6.4 км + купол неба
                RetroPost.Ensure(player.view);
            }

            // Камера могла уже существовать в сцене (или её создали до нас) —
            // отдельно следим, чтобы фильтр был на ней и в этом случае.
            RetroPost.AttachToAllCameras();

            // Сильная пикселизация: значения в сцене могли остаться старыми
            // (pixelSize 4 со сборки v13), поэтому усилитель выставляет их сам.
            RetroPixelBoost.AttachToAllCameras();
        }

        /// <summary>
        /// Снять с объекта игрока остатки старого «тела техника».
        ///
        /// Почему по имени, а не через тип: скрипт FirstPersonBody удалён из
        /// проекта, и любое упоминание типа не собралось бы. Проверяем имя
        /// класса у компонентов MonoBehaviour — этого достаточно, чтобы убрать
        /// и сам компонент, и созданный им меш из старой сцены.
        /// </summary>
        void RemoveLegacyBody()
        {
            foreach (var mb in GetComponents<MonoBehaviour>())
            {
                if (mb == null) continue;
                if (mb.GetType().Name != "FirstPersonBody") continue;
                Destroy(mb);
                Debug.Log("[ВЭУ] старое тело техника снято с игрока: вид только от первого лица.");
            }

            // Дочерний меш от старой версии называется TechnicianBody.
            var legacy = transform.Find("TechnicianBody");
            if (legacy != null)
            {
                legacy.SetParent(null, false);
                Destroy(legacy.gameObject);
            }
        }
    }
}
