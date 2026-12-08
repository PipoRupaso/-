using UnityEngine;

namespace WindTurbinePark
{
    /// <summary>
    /// Приборная панель на экране (OnGUI, без Canvas): скорость, передача, обороты с красной зоной, индикаторы
    /// 4L/АБС/ручник/фары, сообщения («Остановитесь, чтобы выйти»), памятка по клавишам. Памятка показывается 14 секунд
    /// после посадки и пока зажат Tab.
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(UazVehicle))]
    public class UazVehicleHud : MonoBehaviour
    {
        public bool show = true;
        [Tooltip("Сколько секунд показывать памятку по клавишам после посадки")]
        public float helpSeconds = 14f;

        UazVehicle _car;
        GUIStyle _big, _mid, _small, _help, _msg;
        float _since;
        bool _wasDriver;

        void Awake()
        {
            _car = GetComponent<UazVehicle>();
        }

        void Update()
        {
            if (_car == null) return;
            if (_car.HasDriver && !_wasDriver) _since = 0f;
            _wasDriver = _car.HasDriver;
            if (_car.HasDriver) _since += Time.unscaledDeltaTime;
        }

        void EnsureStyles()
        {
            if (_big != null) return;
            _big = new GUIStyle(GUI.skin.label) { fontSize = 46, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleRight };
            _big.normal.textColor = new Color(1f, 0.97f, 0.88f);
            _mid = new GUIStyle(GUI.skin.label) { fontSize = 30, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
            _mid.normal.textColor = new Color(1f, 0.85f, 0.45f);
            _small = new GUIStyle(GUI.skin.label) { fontSize = 14, alignment = TextAnchor.MiddleLeft };
            _small.normal.textColor = new Color(1f, 1f, 1f, 0.85f);
            _help = new GUIStyle(GUI.skin.label) { fontSize = 15, alignment = TextAnchor.UpperLeft, richText = true };
            _help.normal.textColor = new Color(1f, 1f, 1f, 0.92f);
            _msg = new GUIStyle(GUI.skin.label) { fontSize = 20, alignment = TextAnchor.MiddleCenter };
            _msg.normal.textColor = new Color(1f, 0.9f, 0.55f);
        }

        static void Fill(Rect r, Color c)
        {
            Color old = GUI.color;
            GUI.color = c;
            GUI.DrawTexture(r, Texture2D.whiteTexture);
            GUI.color = old;
        }

        void OnGUI()
        {
            if (!show || !Application.isPlaying || _car == null || !_car.HasDriver) return;
            EnsureStyles();
            float sw = Screen.width, sh = Screen.height;
            float w = 392f, h = 118f;
            var panel = new Rect((sw - w) * 0.5f, sh - h - 22f, w, h);
            Fill(panel, new Color(0.03f, 0.04f, 0.05f, 0.72f));

            // скорость
            GUI.Label(new Rect(panel.x + 8f, panel.y + 6f, 150f, 56f), Mathf.RoundToInt(_car.SpeedKmh).ToString(), _big);
            GUI.Label(new Rect(panel.x + 162f, panel.y + 26f, 60f, 24f), "км/ч", _small);

            // передача
            Fill(new Rect(panel.x + w - 74f, panel.y + 10f, 60f, 56f), new Color(0.12f, 0.13f, 0.14f, 0.9f));
            GUI.Label(new Rect(panel.x + w - 74f, panel.y + 10f, 60f, 56f), _car.GearLabel, _mid);
            GUI.Label(new Rect(panel.x + w - 130f, panel.y + 26f, 56f, 24f), _car.Shifting ? "перекл." : "", _small);

            // обороты 0…5000, красная зона после 4300
            float maxRpm = 5000f;
            var bar = new Rect(panel.x + 12f, panel.y + 72f, w - 24f, 12f);
            Fill(bar, new Color(0f, 0f, 0f, 0.55f));
            float f = Mathf.Clamp01(_car.Rpm / maxRpm);
            Color c = _car.Rpm > 4300f ? new Color(0.95f, 0.25f, 0.2f) : (_car.Rpm > 3600f ? new Color(0.95f, 0.8f, 0.25f) : new Color(0.45f, 0.85f, 0.45f));
            Fill(new Rect(bar.x, bar.y, bar.width * f, bar.height), c);
            for (int i = 1; i < 5; i++) Fill(new Rect(bar.x + bar.width * i / 5f - 0.5f, bar.y, 1f, bar.height), new Color(1f, 1f, 1f, 0.35f));
            GUI.Label(new Rect(panel.x + 12f, panel.y + 84f, 200f, 20f), Mathf.RoundToInt(_car.Rpm / 10f) * 10 + " об/мин", _small);

            // индикаторы
            string flags = "";
            flags += _car.LowRange ? "[4L] " : "[4H] ";
            if (_car.tuning.abs) flags += "[АБС] ";
            if (_car.Handbrake > 0.5f) flags += "[РУЧНИК] ";
            if (_car.Headlights) flags += "[ФАРЫ] ";
            if (_car.Parked) flags += "[СТОЯНКА] ";
            GUI.Label(new Rect(panel.x + 150f, panel.y + 84f, w - 160f, 20f), flags, _small);

            string msg = _car.Status;
            if (!string.IsNullOrEmpty(msg))
                GUI.Label(new Rect(panel.x - 60f, panel.y - 40f, w + 120f, 32f), msg, _msg);

            if (_since < helpSeconds || ParkInput.Held(KeyCode.Tab))
            {
                string text =
                    "<b>Управление машиной</b>\n" +
                    "W / S — газ / тормоз (S на месте — задний ход)\n" +
                    "A / D — руль        Пробел — ручник\n" +
                    "L — фары   H — сигнал   X — понижающая\n" +
                    "C — вид (из глаз / снаружи)   колесо мыши — расстояние\n" +
                    "Мышь — осмотр: в кабине голова, снаружи — вокруг машины\n" +
                    "R (держать) — поставить на колёса\n" +
                    "F — выйти (на малой скорости)    Tab — эта памятка";
                var hr = new Rect(16f, sh - 214f, 520f, 194f);
                Fill(hr, new Color(0.03f, 0.04f, 0.05f, 0.6f));
                GUI.Label(new Rect(hr.x + 10f, hr.y + 6f, hr.width - 20f, hr.height - 10f), text, _help);
            }
        }
    }
}
