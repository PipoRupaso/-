using UnityEngine;

namespace WindTurbinePark
{
    /// <summary>
    /// Посадка и высадка по F. Рядом с машиной (≤ enterRange от кузова) в HUD появляется «F — сесть»; по нажатию
    /// открывается ближайшая передняя дверь, игрок плавно «втягивается» на место водителя, дверь закрывается,
    /// заводится двигатель и камера переходит к UazVehicleCamera. Повторное F (на скорости ниже maxExitSpeed)
    /// глушит двигатель, ставит игрока у двери на безопасную землю и возвращает ему управление.
    ///
    /// Что отключается на время поездки: PlayerClimber (ходьба и мышь) и CharacterController. Сам объект игрока и
    /// его камера остаются: трава следует за игроком, небо — за камерой, ретро-фильтр висит на той же камере.
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(UazVehicle))]
    public class UazVehicleEntry : MonoBehaviour
    {
        [Tooltip("Клавиша посадки и высадки")]
        public KeyCode useKey = KeyCode.F;
        [Tooltip("Насколько близко к кузову надо подойти, м")]
        public float enterRange = 3.0f;
        [Tooltip("Быстрее этой скорости выйти нельзя, м/с")]
        public float maxExitSpeed = 3.5f;
        [Tooltip("Длительность посадки, с")]
        public float enterTime = 0.85f;
        [Tooltip("Длительность высадки, с")]
        public float exitTime = 0.7f;
        [Tooltip("Угол открытия двери, градусы")]
        public float doorAngle = 66f;
        [Tooltip("Название машины в подсказке")]
        public string carName = "«Буханку»";

        public enum State { Idle, Entering, Driving, Exiting }
        public State Current { get { return _state; } }

        sealed class Door
        {
            public Transform node;
            public Transform pivot;
            public float side;
            public float open;
            public float target;
        }

        UazVehicle _car;
        UazVehicleAudio _audio;
        UazVehicleCamera _camCtl;
        PlayerClimber _player;
        CharacterController _cc;
        Camera _view;
        Transform _playerParent;
        State _state = State.Idle;
        float _t;
        float _findTimer;
        bool _promptShown;
        float _closeDoorAt;

        Vector3 _fromPos;
        Quaternion _fromRot;
        Quaternion _camFromRot;
        Vector3 _camFromPos;
        Vector3 _camLocalPos0;
        Quaternion _camLocalRot0 = Quaternion.identity;
        float _fov0;
        Vector3 _exitPos;
        float _exitYaw;
        Door[] _doors = new Door[2];
        Door _activeDoor;

        void Start()
        {
            _car = GetComponent<UazVehicle>();
            _audio = GetComponent<UazVehicleAudio>();
            _camCtl = GetComponent<UazVehicleCamera>();
            BuildDoors();
        }

        void OnDisable()
        {
            ClearPrompt();
        }

        void OnDestroy()
        {
            ClearPrompt();
        }

        // ================================================================== двери
        void BuildDoors()
        {
            if (_car == null || !_car.IsReady) return;
            string[] names = { "door_front_L", "door_front_R" };
            string[] hinges = { "door_front_L", "door_front_R" };
            for (int i = 0; i < 2; i++)
            {
                Transform node = UazVehicle.FindDeep(_car.model, names[i]);
                if (node == null) continue;
                Vector3 dc = _car.LocalCenterOf(node);
                float side = dc.x >= 0f ? 1f : -1f;

                // ось петель — по узлам hinge_front_X_0/1, иначе по передней кромке двери
                Transform h0 = UazVehicle.FindDeep(_car.model, "hinge_" + hinges[i].Substring(5) + "_0");
                Transform h1 = UazVehicle.FindDeep(_car.model, "hinge_" + hinges[i].Substring(5) + "_1");
                Vector3 hingeLocal;
                if (h0 != null && h1 != null) hingeLocal = (_car.LocalCenterOf(h0) + _car.LocalCenterOf(h1)) * 0.5f;
                else hingeLocal = new Vector3(dc.x, dc.y, dc.z + 0.45f);
                hingeLocal.y = dc.y;

                var pivotGo = new GameObject("DoorPivot_" + node.name);
                Transform pivot = pivotGo.transform;
                pivot.SetParent(node.parent, false);
                pivot.position = _car.transform.TransformPoint(hingeLocal);
                pivot.rotation = node.parent.rotation;
                node.SetParent(pivot, true);                 // дверь остаётся на месте, но вращается вокруг петель

                var d = new Door { node = node, pivot = pivot, side = side, open = 0f, target = 0f };
                _doors[i] = d;
            }
        }

        Door NearestDoor(Vector3 localPlayer)
        {
            Door best = null;
            float bestD = 1e9f;
            for (int i = 0; i < 2; i++)
            {
                Door d = _doors[i];
                if (d == null) continue;
                float dist = Mathf.Abs(localPlayer.x - d.side * 0.95f);
                if (dist < bestD) { bestD = dist; best = d; }
            }
            return best;
        }

        void UpdateDoors(float dt)
        {
            for (int i = 0; i < 2; i++)
            {
                Door d = _doors[i];
                if (d == null) continue;
                d.open = Mathf.MoveTowards(d.open, d.target, dt / 0.38f);
                float k = d.open * d.open * (3f - 2f * d.open);
                d.pivot.localRotation = Quaternion.AngleAxis(-d.side * doorAngle * k, Vector3.up);
            }
        }

        // ================================================================== поиск игрока
        void FindPlayer()
        {
            if (_player != null) return;
            _findTimer -= Time.deltaTime;
            if (_findTimer > 0f) return;
            _findTimer = 0.5f;
            _player = ParkFind.First<PlayerClimber>();
            if (_player != null)
            {
                _cc = _player.GetComponent<CharacterController>();
                _view = _player.view != null ? _player.view : _player.GetComponentInChildren<Camera>(true);
            }
        }

        /// <summary>Расстояние от игрока до прямоугольника кузова в плане, м.</summary>
        float DistanceToBody(out Vector3 localPlayer)
        {
            localPlayer = _car.transform.InverseTransformPoint(_player.transform.position);
            float dx = Mathf.Max(Mathf.Abs(localPlayer.x) - 0.95f, 0f);
            float dz = Mathf.Max(Mathf.Abs(localPlayer.z) - 2.3f, 0f);
            float dy = Mathf.Max(Mathf.Abs(localPlayer.y - 1.0f) - 1.6f, 0f);
            return Mathf.Sqrt(dx * dx + dz * dz + dy * dy);
        }

        void ClearPrompt()
        {
            if (_promptShown)
            {
                ParkHud.ExtraPrompt = null;
                _promptShown = false;
            }
        }

        void ShowPrompt(string text)
        {
            ParkHud.ExtraPrompt = text;
            _promptShown = true;
        }

        // ================================================================== цикл
        void Update()
        {
            if (_car == null || !_car.IsReady) return;
            float dt = Time.deltaTime;
            FindPlayer();
            if (_player == null) { UpdateDoors(dt); return; }

            switch (_state)
            {
                case State.Idle: UpdateIdle(); break;
                case State.Entering: UpdateEntering(dt); break;
                case State.Driving: UpdateDriving(); break;
                case State.Exiting: UpdateExiting(dt); break;
            }
            if (_closeDoorAt > 0f && Time.time > _closeDoorAt)
            {
                _closeDoorAt = 0f;
                bool closing = false;
                for (int i = 0; i < 2; i++)
                    if (_doors[i] != null && _doors[i].target > 0.5f) closing = true;
                for (int i = 0; i < 2; i++) if (_doors[i] != null) _doors[i].target = 0f;
                // скрип, лязг замка и бум кузова — только если дверь реально закрывается
                if (closing && _audio != null) _audio.DoorClosing();
            }
            UpdateDoors(dt);
        }

        void UpdateIdle()
        {
            Vector3 lp;
            float dist = DistanceToBody(out lp);
            bool near = dist < enterRange && !_player.IsClimbing;
            if (near)
            {
                string p = _player.CurrentPrompt;
                if (string.IsNullOrEmpty(p)) ShowPrompt("F — сесть в " + carName);
                else ClearPrompt();
                if (ParkInput.Down(useKey)) BeginEnter(lp);
            }
            else ClearPrompt();
        }

        // ------------------------------------------------------------------ посадка
        void BeginEnter(Vector3 localPlayer)
        {
            ClearPrompt();
            _activeDoor = NearestDoor(localPlayer);
            if (_activeDoor != null) _activeDoor.target = 1f;
            // щелчок замка и скрип петель: звук синтезируется, файлов в проекте нет
            if (_audio != null) _audio.DoorOpening();

            Transform pt = _player.transform;
            _playerParent = pt.parent;
            if (_view != null)
            {
                _camLocalPos0 = _view.transform.localPosition;
                _camLocalRot0 = _view.transform.localRotation;
                _fov0 = _view.fieldOfView;
                _camFromRot = _view.transform.rotation;
            }
            _player.ResetMotion();
            _player.enabled = false;
            if (_cc != null) _cc.enabled = false;
            _fromPos = pt.position;
            _fromRot = pt.rotation;
            _t = 0f;
            _state = State.Entering;
        }

        void UpdateEntering(float dt)
        {
            _t += dt / Mathf.Max(0.2f, enterTime);
            float s = Mathf.SmoothStep(0f, 1f, _t);
            Transform pt = _player.transform;
            pt.position = Vector3.Lerp(_fromPos, _car.Seat.position, s);
            Quaternion carYaw = Quaternion.Euler(0f, _car.transform.eulerAngles.y, 0f);
            pt.rotation = Quaternion.Slerp(_fromRot, carYaw, s);
            if (_view != null)
                _view.transform.rotation = Quaternion.Slerp(_camFromRot, _car.transform.rotation, s);
            if (_t >= 1f) FinishEnter();
        }

        void FinishEnter()
        {
            Transform pt = _player.transform;
            pt.SetParent(_car.Seat, true);
            pt.localPosition = Vector3.zero;
            pt.localRotation = Quaternion.identity;
            _car.SetDriver(true);
            if (_camCtl != null && _view != null) _camCtl.Attach(_view, _fov0);
            _closeDoorAt = Time.time + 0.25f;
            _state = State.Driving;
        }

        // ------------------------------------------------------------------ в пути
        void UpdateDriving()
        {
            bool slowEnough = Mathf.Abs(_car.ForwardSpeed) < maxExitSpeed && _car.Speed < maxExitSpeed + 1f;
            if (ParkInput.Down(useKey))
            {
                if (slowEnough) BeginExit();
                else { _car.Notify("Остановитесь, чтобы выйти (F)", 1.6f); }
            }
        }

        // ------------------------------------------------------------------ высадка
        void BeginExit()
        {
            // безопасная точка у двери — до того, как игрок покинет салон
            FindExitPoint(out _exitPos, out _exitYaw);
            Door door = null;
            for (int i = 0; i < 2; i++)
            {
                Door d = _doors[i];
                if (d != null && Mathf.Sign(_car.transform.InverseTransformPoint(_exitPos).x) == d.side) door = d;
            }
            if (door == null) door = _doors[0] != null ? _doors[0] : _doors[1];
            if (door != null) door.target = 1f;
            _activeDoor = door;
            if (_audio != null) _audio.DoorOpening();

            _car.SetDriver(false);
            if (_camCtl != null) _camCtl.Detach();

            Transform pt = _player.transform;
            pt.SetParent(_playerParent, true);
            _fromPos = pt.position;
            _fromRot = pt.rotation;
            if (_view != null)
            {
                _camFromPos = _view.transform.position;
                _camFromRot = _view.transform.rotation;
            }
            _t = 0f;
            _state = State.Exiting;
        }

        void UpdateExiting(float dt)
        {
            _t += dt / Mathf.Max(0.2f, exitTime);
            float s = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(_t));
            Transform pt = _player.transform;
            // сначала немного в сторону от сиденья, затем к точке на земле
            pt.position = Vector3.Lerp(_fromPos, _exitPos, s);
            pt.rotation = Quaternion.Slerp(_fromRot, Quaternion.Euler(0f, _exitYaw, 0f), s);
            if (_view != null)
            {
                Vector3 goalPos = pt.TransformPoint(_camLocalPos0);
                Quaternion goalRot = pt.rotation * _camLocalRot0;
                _view.transform.position = Vector3.Lerp(_camFromPos, goalPos, s);
                _view.transform.rotation = Quaternion.Slerp(_camFromRot, goalRot, s);
            }
            if (_t >= 1f) FinishExit();
        }

        void FinishExit()
        {
            Transform pt = _player.transform;
            pt.position = _exitPos;
            pt.rotation = Quaternion.Euler(0f, _exitYaw, 0f);
            if (_view != null)
            {
                _view.transform.localPosition = _camLocalPos0;
                _view.transform.localRotation = _camLocalRot0;
                _view.fieldOfView = _fov0;
            }
            if (_cc != null) _cc.enabled = true;
            _player.enabled = true;
            _player.ResetMotion();
            float pitch = _camLocalRot0.eulerAngles.x;
            if (pitch > 180f) pitch -= 360f;
            _player.SetLook(_exitYaw, pitch);
            _closeDoorAt = Time.time + 1.0f;
            _state = State.Idle;
        }

        /// <summary>
        /// Точка высадки: со стороны водителя у двери, затем с другой стороны, сзади, спереди. Берётся первая, где под
        /// ногами есть пологая земля и место для капсулы игрока. Запасной вариант — над крышей (игрок упадёт на землю).
        /// </summary>
        void FindExitPoint(out Vector3 pos, out float yaw)
        {
            float side = _car.DriverSide;
            float doorZ = _car.Seat.localPosition.z;
            Vector3[] cands =
            {
                new Vector3(side * 1.75f, 0f, doorZ),
                new Vector3(-side * 1.75f, 0f, doorZ),
                new Vector3(side * 1.75f, 0f, doorZ - 1.4f),
                new Vector3(-side * 1.75f, 0f, doorZ - 1.4f),
                new Vector3(0f, 0f, -3.4f),
                new Vector3(0f, 0f, 3.4f),
            };
            Transform ct = _car.transform;
            Vector3 flatFwd = Vector3.ProjectOnPlane(ct.forward, Vector3.up);
            if (flatFwd.sqrMagnitude < 0.01f) flatFwd = Vector3.forward;
            Quaternion flatRot = Quaternion.LookRotation(flatFwd.normalized, Vector3.up);
            for (int i = 0; i < cands.Length; i++)
            {
                Vector3 wp = ct.position + flatRot * cands[i];
                RaycastHit hit;
                if (!Physics.Raycast(wp + Vector3.up * 3f, Vector3.down, out hit, 8f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                    continue;
                if (hit.normal.y < 0.6f) continue;
                Vector3 feet = hit.point + Vector3.up * 0.04f;
                if (Physics.CheckCapsule(feet + Vector3.up * 0.4f, feet + Vector3.up * 1.3f, 0.3f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                    continue;
                pos = feet;
                Vector3 outward = flatRot * new Vector3(Mathf.Sign(cands[i].x) * (Mathf.Abs(cands[i].x) > 0.5f ? 1f : 0f), 0f, Mathf.Abs(cands[i].x) > 0.5f ? 0f : Mathf.Sign(cands[i].z));
                yaw = Mathf.Atan2(outward.x, outward.z) * Mathf.Rad2Deg;
                return;
            }
            pos = ct.position + Vector3.up * 2.6f;
            yaw = ct.eulerAngles.y;
        }
    }
}
