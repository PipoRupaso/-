using UnityEngine;

namespace WindTurbinePark
{
    /// <summary>Нормированная кривая сцепления шины.</summary>
    public static class UazTire
    {
        /// <summary>
        /// g(σ): 0 в нуле, наклон 2 (упругий участок), максимум 1 при σ = 1, затем плавный спад к slide (юз).
        /// σ — нормированное суммарное скольжение: единица там, где сила максимальна.
        /// </summary>
        public static float Curve(float sigma, float slide)
        {
            if (sigma <= 0f) return 0f;
            if (sigma < 1f) return sigma * (2f - sigma);
            float d = sigma - 1f;
            return slide + (1f - slide) / (1f + 0.8f * d * d);
        }
    }

    /// <summary>
    /// Одно колесо: геометрия стойки, состояние подвески и шины. Объекты Unity (визуал колеса) нужны только для
    /// отрисовки; физика работает с числами и лучом вниз.
    /// </summary>
    public class UazWheel
    {
        // ---- настройка (из модели и тюнинга)
        public string name;
        public bool front;
        /// <summary>+1 — колесо справа от оси (локальный x &gt; 0), -1 — слева.</summary>
        public float side;
        public Transform visual;
        /// <summary>Поворот визуала колеса относительно корня машины в покое (у правых колёс разворот на 180°).</summary>
        public Quaternion visualBaseRot = Quaternion.identity;
        /// <summary>Верх хода подвески (положение ступицы при полном сжатии) в системе машины.</summary>
        public Vector3 topLocal;
        /// <summary>Положение ступицы в покое (как в модели) в системе машины.</summary>
        public Vector3 restHubLocal;
        public float radius = 0.46f;
        public float springRate;
        public float dampBump;
        public float dampRebound;
        public float droop;
        public float staticLoad;

        // ---- подвеска
        public bool grounded;
        /// <summary>Сжатие, м: 0 — полностью «вывешено», travel — пробой.</summary>
        public float compression;
        public float compressionVelocity;
        public float load;
        public Vector3 contactPoint;
        public Vector3 contactNormal = Vector3.up;
        public Collider ground;
        public UazSurfaceType surfaceType;
        public UazSurfaceParams surface;

        // ---- колесо и шина
        /// <summary>Угловая скорость, рад/с (вперёд +).</summary>
        public float omega;
        public float spinAngle;
        /// <summary>Угол поворота колеса, радианы (вправо +).</summary>
        public float steerAngle;
        public float slipRatio;
        public float slipTan;
        /// <summary>0…1 — насколько колесо в юзе/пробуксовке (звук, следы).</summary>
        public float skid;
        public float driveTorque;
        public float brakeTorque;
        public float fx;
        public float fy;
        public Vector3 forwardDir = Vector3.forward;
        public Vector3 rightDir = Vector3.right;

        // ---- визуал
        public float visualDrop;

        /// <summary>
        /// Силы шины в пятне контакта. vLong/vLat — скорость точки контакта вдоль и поперёк колеса, м/с.
        /// fx — вдоль колеса (вперёд +), fy — поперёк (вправо +); stiffX — жёсткость dFx/d(скольжение), Н·с/м,
        /// нужна неявному шагу вращения колеса.
        /// </summary>
        public void Tire(UazTuning t, float dt, float gravity, float vLong, float vLat, float wheelOmega,
                         out float outFx, out float outFy, out float stiffX)
        {
            float sx = wheelOmega * radius - vLong;
            float vRef = Mathf.Sqrt(vLong * vLong + t.slipSpeedFloor * t.slipSpeedFloor);
            float kappaPeak = t.peakSlipRatio * surface.slipScale;
            float alphaPeak = t.peakSlipTan * surface.slipScale;
            float ls = 1f - t.loadSensitivity * (load / Mathf.Max(1f, staticLoad) - 1f);
            ls = Mathf.Clamp(ls, 0.55f, 1.25f);
            float mu = t.tireGrip * surface.grip * ls;

            float sigX = sx / (vRef * kappaPeak);
            float sigY = vLat / (vRef * alphaPeak);
            float sigma = Mathf.Sqrt(sigX * sigX + sigY * sigY);
            float force = mu * load * UazTire.Curve(sigma, t.slideRatio);
            if (sigma > 1e-5f)
            {
                outFx = force * sigX / sigma;
                outFy = -force * sigY / sigma;
            }
            else
            {
                outFx = 0f; outFy = 0f;
            }

            // на малой скорости явная сила, которая за шаг разворачивает скольжение, даёт дребезг и «ползание»;
            // ограничиваем долей массы, приходящейся на колесо
            float mEff = load / Mathf.Max(0.1f, gravity);
            float maxFx = t.stickGain * mEff * Mathf.Abs(sx) / dt;
            float maxFy = t.stickGain * mEff * Mathf.Abs(vLat) / dt;
            outFx = Mathf.Clamp(outFx, -maxFx, maxFx);
            outFy = Mathf.Clamp(outFy, -maxFy, maxFy);

            float kMax = t.stickGain * mEff / dt;
            stiffX = Mathf.Min(2f * mu * load / (kappaPeak * vRef), kMax);

            slipRatio = sx / vRef;
            slipTan = vLat / vRef;
            skid = Mathf.Clamp01((sigma - 0.95f) / 1.6f);
        }
    }
}
