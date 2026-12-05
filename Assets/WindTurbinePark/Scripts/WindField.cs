using UnityEngine;

namespace WindTurbinePark
{
    /// <summary>
    /// Общее «поле ветра»: порывы, которые раздаются всем машинам в сцене.
    /// Направление используется для рыскания (гондола доворачивается по ветру).
    /// </summary>
    public class WindField : MonoBehaviour
    {
        public float baseSpeed = 8f;
        public float gustAmplitude = 3.5f;
        public float gustPeriodA = 23f;
        public float gustPeriodB = 7f;
        public float direction = 210f;

        public float CurrentSpeed { get; private set; }
        public Vector3 Direction => Quaternion.Euler(0f, direction, 0f) * Vector3.forward;

        private WindTurbineController[] _turbines;

        private void Start() { _turbines = Object.FindObjectsOfType<WindTurbineController>(); }

        private void Update()
        {
            float t = Time.time;
            float gust = Mathf.Sin(t * Mathf.PI * 2f / gustPeriodA) * 0.6f
                       + Mathf.Sin(t * Mathf.PI * 2f / gustPeriodB + 1.7f) * 0.4f;
            CurrentSpeed = Mathf.Max(0f, baseSpeed + gust * gustAmplitude);
            if (Random.value < 0.002f) direction += Random.Range(-12f, 12f);

            float factor = Mathf.Clamp01((CurrentSpeed - 3f) / 12f);
            foreach (var c in _turbines)
                if (c != null) c.SetWind(factor);

            Shader.SetGlobalVector("_WindDir", Direction);
            Shader.SetGlobalFloat("_WindSpeed", CurrentSpeed);
        }
    }
}
