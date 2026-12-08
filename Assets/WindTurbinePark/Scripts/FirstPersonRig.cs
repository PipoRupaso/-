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

            if (Application.isPlaying && GetComponent<FirstPersonBody>() == null)
                gameObject.AddComponent<FirstPersonBody>();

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
        }
    }
}
