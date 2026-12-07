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
                    // Глазы строго на заданной высоте: при 0.92×eyeHeight
                    // взгляд был слишком низким, и тело перекрывало обзор.
                    camGo.transform.localPosition = new Vector3(0f, eyeHeight, 0f);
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
                // Исправляем уже собранную сцену: старая камера была на
                // 0.92×eyeHeight и из-за этого тело перекрывало обзор.
                if (player.view.transform.parent == transform)
                    player.view.transform.localPosition = new Vector3(0f, eyeHeight, 0f);
            }

            if (Application.isPlaying && GetComponent<FirstPersonBody>() == null)
                gameObject.AddComponent<FirstPersonBody>();

            // ретро-фильтр на камере игрока: виньетка, зерно, «мыло» по краям
            if (player.view != null)
            {
                player.view.nearClipPlane = 0.05f;
                player.view.farClipPlane = 12000f;  // карта 6.4 км + небесный купол с запасом
                // Если купол не успел построиться или отсечётся, за ним должен
                // оставаться чёрный фон, а не светлый default-skybox URP.
                player.view.clearFlags = CameraClearFlags.SolidColor;
                player.view.backgroundColor = Color.black;
                RetroPost.Ensure(player.view);
            }

            // Камера могла уже существовать в сцене (или её создали до нас) —
            // отдельно следим, чтобы фильтр был на ней и в этом случае.
            RetroPost.AttachToAllCameras();
        }
    }
}
