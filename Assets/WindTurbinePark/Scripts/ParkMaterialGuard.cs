using UnityEngine;

namespace WindTurbinePark
{
    /// <summary>
    /// Страховка от «магенты»: следит, чтобы у каждого материала в сцене был рабочий шейдер.
    ///
    /// Зачем. В Unity материал, у которого шейдер не скомпилировался (или который
    /// ссылается на потерянный шейдер), рисуется ЯРКО-РОЗОВЫМ. Именно так под
    /// машиной появился «непонятный фиолетовый объект», а поле осталось без травы:
    /// ошибка компиляции шейдера видна только в Console, а в кадре — розовое пятно
    /// или пропавшая геометрия, и непонятно, что именно сломалось.
    ///
    /// Что делает:
    ///  • несколько раз в секунду проходит по всем Renderer'ам сцены;
    ///  • если материал пустой или его шейдер не поддерживается — пишет в Console
    ///    ОДНУ понятную строку с именем объекта и материала и подменяет материал
    ///    на безопасный серый (магента в кадре больше не появляется);
    ///  • отдельно проверяет шейдер травы и сообщает, если он не собрался.
    ///
    /// Компонент ставится сам в рантайме (см. RuntimeInitializeOnLoadMethod),
    /// поэтому менять сцену не нужно.
    /// </summary>
    [DisallowMultipleComponent]
    public class ParkMaterialGuard : MonoBehaviour
    {
        [Tooltip("Как часто проверять материалы сцены, секунды")]
        public float interval = 2f;
        [Tooltip("Сколько первых секунд проверять чаще — ошибки шейдеров нужны сразу")]
        public float warmup = 6f;

        Material _fallback;
        Shader _fallbackShader;
        float _next;
        float _elapsed;
        int _fixed;
        const string GrassShaderName = "WindTurbinePark/Grass";

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install()
        {
            if (FindFirst() != null) return;
            var go = new GameObject("ParkMaterialGuard");
            go.AddComponent<ParkMaterialGuard>();
        }

        /// <summary>Найти уже установленный компонент (без FindObjectOfType, чтобы не тянуть сцену дважды).</summary>
        static ParkMaterialGuard FindFirst()
        {
            var all = ParkFind.All<ParkMaterialGuard>();
            return all != null && all.Length > 0 ? all[0] : null;
        }

        void Update()
        {
            _elapsed += Time.unscaledDeltaTime;
            if (_elapsed < _next) return;
            // первые секунды проверяем вдвое чаще: сломанный материал виден сразу
            _next = _elapsed + (_elapsed < warmup ? interval * 0.5f : interval);
            Scan();
        }

        void Scan()
        {
            CheckGrassShader();
            var rs = ParkFind.All<Renderer>();
            if (rs == null) return;
            for (int i = 0; i < rs.Length; i++)
            {
                Renderer r = rs[i];
                if (r == null) continue;
                Material[] mats = r.sharedMaterials;
                if (mats == null) continue;
                for (int m = 0; m < mats.Length; m++)
                {
                    if (IsBroken(mats[m]))
                    {
                        Report(r, mats[m]);
                        mats[m] = Fallback();
                        r.sharedMaterials = mats;
                    }
                }
            }
        }

        static bool IsBroken(Material mat)
        {
            if (mat == null) return true;
            Shader sh = mat.shader;
            if (sh == null) return true;
            // внутренний шейдер ошибок Unity: им рисуется всё «розовое»
            if (sh.name == "Hidden/InternalErrorShader") return true;
            return !sh.isSupported;
        }

        void Report(Renderer r, Material mat)
        {
            _fixed++;
            // не спамим одинаковыми строками: первые 20 сообщений и потом молча
            if (_fixed > 20) return;
            string matName = mat != null ? mat.name : "(пустой материал)";
            string shName = mat != null && mat.shader != null ? mat.shader.name : "(шейдера нет)";
            Debug.LogError("[ВЭУ] материал «" + matName + "» (шейдер " + shName + ") на объекте «" +
                           r.gameObject.name + "» не работает — Unity рисовала бы его розовым. " +
                           "Материал заменён на безопасный. Это ошибка компиляции шейдера: " +
                           "точный текст ищется в Console по слову «Shader error».");
        }

        void CheckGrassShader()
        {
            if (_grassReported) return;
            Shader grass = Shader.Find(GrassShaderName);
            if (grass == null)
            {
                _grassReported = true;
                Debug.LogError("[ВЭУ] шейдер травы " + GrassShaderName + " не найден — трава не будет рисоваться. " +
                               "Проверьте, что Assets/WindTurbinePark/Shaders/GrassTuft.shader импортирован.");
                return;
            }
            if (!grass.isSupported)
            {
                _grassReported = true;
                Debug.LogError("[ВЭУ] шейдер травы " + GrassShaderName + " НЕ СКОМПИЛИРОВАЛСЯ — травы не будет. " +
                               "В Console ищите «Shader error in 'WindTurbinePark/Grass'» и пришлите эту строку: " +
                               "в ней указан номер строки шейдера.");
            }
        }
        bool _grassReported;

        Material Fallback()
        {
            if (_fallback != null) return _fallback;
            if (_fallbackShader == null)
            {
                _fallbackShader = Shader.Find("Unlit/Color");
                if (_fallbackShader == null) _fallbackShader = Shader.Find("Sprites/Default");
                if (_fallbackShader == null) _fallbackShader = Shader.Find("WindTurbinePark/RetroPS1");
            }
            if (_fallbackShader == null) return null;
            _fallback = new Material(_fallbackShader) { name = "M_fallback_guard" };
            if (_fallback.HasProperty("_Color")) _fallback.SetColor("_Color", new Color(0.35f, 0.35f, 0.35f, 1f));
            return _fallback;
        }
    }
}
