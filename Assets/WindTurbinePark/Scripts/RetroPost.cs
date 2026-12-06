using UnityEngine;
using UnityEngine.UI;

namespace WindTurbinePark
{
    /// <summary>
    /// Ретро-фильтр поверх кадра: виньетка, «мыло» по краям, зерно, полосы
    /// развёртки и лёгкий сдвиг каналов.
    ///
    /// ПОЧЕМУ ТАК. В URP (а твой проект — URP Empty) метод OnRenderImage НЕ
    /// ВЫЗЫВАЕТСЯ вообще: в Scriptable Render Pipeline его нет. Именно поэтому
    /// прошлая версия «просто не давала эффекта». Сейчас работают два пути, и
    /// компонент сам выбирает нужный:
    ///
    ///   • URP — создаётся Canvas (Screen Space Overlay) и RawImage на весь
    ///     экран; камера рендерит в RenderTexture, а RawImage показывает её
    ///     через наш шейдер. Это штатный способ, без пакетов постобработки и
    ///     без правки URP Asset.
    ///   • Built-in — классический OnRenderImage + Graphics.Blit.
    ///
    /// Управление: инспектор (ползунки силы эффекта) или клавиша F4 в игре.
    /// </summary>
    [RequireComponent(typeof(Camera))]
    [DisallowMultipleComponent]
    public class RetroPost : MonoBehaviour
    {
        /// <summary>
        /// Аварийный обход. По умолчанию FALSE и трогать не нужно:
        /// фильтр должен быть включён всегда. Оставлено на случай, если на
        /// конкретной машине пост-обработка рисует пустой кадр.
        /// </summary>
        [Tooltip("Аварийно выключить фильтр (по умолчанию выключено = фильтр работает)")]
        public bool bypass = false;

        [Header("Сила эффекта")]
        [Range(0f, 1f)] public float vignette = 0.62f;
        [Tooltip("Размытие к краям экрана — выкручено на максимум")]
        [Range(0f, 1f)] public float edgeBlur = 1.0f;
        [Tooltip("Зерно — выкручено на максимум (0.55 = 55% от полной амплитуды)")]
        [Range(0f, 1f)] public float grain = 0.55f;
        [Range(0f, 0.02f)] public float aberration = 0.0028f;
        [Range(0f, 1f)] public float scanlines = 0.12f;
        [Range(0f, 1f)] public float desaturate = 0.14f;

        [Header("Блум (пересвет)")]
        [Tooltip("Сила свечения ярких участков. Больше 3 — «выжженная» картинка")]
        [Range(0f, 6f)] public float bloom = 2.4f;
        [Tooltip("С какого уровня яркости начинается свечение (0 — всё подряд)")]
        [Range(0f, 1.5f)] public float bloomThreshold = 0.62f;

        [Header("Поведение")]
        [Tooltip("Разрешить выключение фильтра клавишей F4. По умолчанию НЕТ: " +
                 "фильтр включён всегда")]
        public bool allowToggle = false;
        [Tooltip("Клавиша переключения (работает только если allowToggle включён)")]
        public KeyCode toggleKey = KeyCode.F4;
        [Tooltip("Фильтр включён на старте")]
        public bool startEnabled = true;

        const string ShaderName = "WindTurbinePark/RetroPost";
        internal const string DummyName = "RetroDummyCamera";

        Material _mat;
        bool _on;

        // путь для URP
        Camera _cam;
        RenderTexture _rt;
        Canvas _canvas;         // оставлено для совместимости сцены
        RawImage _image;
        Material _guiMaterial;
        bool _warnedNoCamera;
        bool _urp;
        int _lastW, _lastH;

        // Камера-«пустышка» (см. UpdateDummyCamera).
        Camera _dummy;

        /// <summary>
        /// Отключить режим рендера в RenderTexture.
        ///
        /// Зачем: окно Game пишет «No cameras rendering», когда включённая
        /// камера не выводит кадр на экран. Наш фильтр рендерит камеру в RT
        /// (targetTexture), а кадр показывает OnGUI — для Unity такая камера
        /// «не выводит ничего», отсюда и плашка, хотя картинка на месте.
        /// </summary>
        public static void DisableInPlay()
        {
            var all = ParkFind.All<RetroPost>();
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i] == null) continue;
                all[i].enabled = false;
                all[i].RestoreCamera();
            }
            Debug.Log("[ВЭУ] ретро-фильтр выключен, камера рисует напрямую");
        }

        void Awake()
        {
            _cam = GetComponent<Camera>();
            _on = startEnabled;
            var sh = Shader.Find(ShaderName);
            if (sh == null || !sh.isSupported)
            {
                Debug.LogWarning("[ВЭУ] шейдер ретро-фильтра не найден — " +
                                 "эффект отключён, картинка обычная.");
                enabled = false;
                return;
            }
            _mat = new Material(sh) { name = "M_retro_post", hideFlags = HideFlags.DontSave };
            _mat.SetFloat("_Tiling", 1f);

            _urp = IsScriptablePipeline();
            BuildOverlay();          // материал для OnGUI нужен в любом пайплайне
            // В URP камера должна начать рендерить в RT ДО первого кадра,
            // иначе OnGUI покажет пустоту и фильтр «не появится».
            if (_urp && _on && !bypass) UpdateTarget();
        }

        /// <summary>
        /// Работаем ли под Scriptable Render Pipeline (URP/HDRP).
        ///
        /// Определяем по АКТИВНОМУ пайплайну из настроек графики, а не перебором
        /// сборок: перебор через AppDomain.GetAssemblies() Unity помечает
        /// предупреждением UAC0005 (возвращает уже выгруженные сборки), да и
        /// медленнее. В Built-in currentRenderPipeline == null.
        /// </summary>
        static bool IsScriptablePipeline()
        {
            var rp = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline;
            return rp != null;
        }

        void BuildOverlay()
        {
            // ВАЖНО. Раньше здесь был Canvas + RawImage (Screen Space Overlay).
            // В URP это не работает как пост-эффект: камера рисует в
            // RenderTexture, а Overlay-канвас рисует ПОВЕРХ экрана, минуя
            // render pipeline — кадр из RT туда не попадает, экран остаётся
            // пустым. Поэтому камеру рендерим в RT, а показываем её сами
            // через OnGUI: он идёт после всех камер и работает в любом
            // пайплайне без пакетов постобработки.
            _canvas = null;
            _image = null;
            _guiMaterial = _mat;
        }

        /// <summary>
        /// Рисуем кадр камеры из RenderTexture через наш шейдер.
        /// Cameras.onPostRender не подходит в URP, а OnGUI идёт после всех
        /// камер — поэтому фильтр гарантированно ложится поверх сцены.
        /// </summary>
        void OnGUI()
        {
            if (!_urp || !_on || bypass) return;
            if (_cam == null || _mat == null)
            {
                if (!_warnedNoCamera)
                {
                    _warnedNoCamera = true;
                    Debug.LogWarning("[ВЭУ] ретро-фильтр: камера не найдена — " +
                                     "эффект выключен. Прогоните Tools → ВЭУ → 4в.");
                }
                return;
            }
            // Если RT почему-то не создался (например, кончилась память на 4K),
            // лучше показать обычный кадр, чем чёрный экран.
            if (_rt == null || !_rt.IsCreated())
            {
                if (!_warnedNoCamera)
                {
                    _warnedNoCamera = true;
                    Debug.LogWarning("[ВЭУ] ретро-фильтр: не создался RenderTexture " +
                                     $"{Screen.width}×{Screen.height} — показываю кадр без эффекта.");
                }
                return;
            }

            var e = Event.current;
            if (e != null && e.type != EventType.Repaint) return;

            PushParams();
            // DrawTexture на весь экран: Unity берёт _MainTex из RT и прогоняет
            // через наш материал. Картинка отстаёт на один кадр — OnGUI в
            // Unity вызывается до рендера камеры в этом же кадре. На 60 FPS
            // это незаметно, зато работает в любом пайплайне без пакетов.
            GUI.depth = 1000;                  // ниже HUD (HUD рисует 0)
            Graphics.DrawTexture(new Rect(0f, 0f, Screen.width, Screen.height),
                                 _rt, _mat);
        }

        void OnEnable()
        {
            // восстановление после перезагрузки сцены: фильтр снова включён
            if (!allowToggle) _on = true;
        }

        void Update()
        {
            if (allowToggle && ParkInput.Down(toggleKey))
            {
                _on = !_on;
                Debug.Log($"[ВЭУ] ретро-фильтр: {(_on ? "включён" : "выключен")}");
            }
            if (_urp) UpdateTarget();
            PushParams();
            _warnedNoCamera = false;
        }

        void PushParams()
        {
            if (_mat == null) return;
            _mat.SetFloat("_Vignette", vignette);
            _mat.SetFloat("_Blur", edgeBlur);
            _mat.SetFloat("_Grain", grain);
            _mat.SetFloat("_Aberration", aberration);
            _mat.SetFloat("_Scanline", scanlines);
            _mat.SetFloat("_Desat", desaturate);
            _mat.SetFloat("_Bloom", bloom);
            _mat.SetFloat("_BloomThreshold", bloomThreshold);
            // DrawTexture не выставляет _MainTex_TexelSize сам — задаём вручную.
            // Ноль здесь означает «блум и размытие не работают», поэтому берём
            // размер экрана как запасной вариант.
            int rw = _rt != null ? _rt.width : Screen.width;
            int rh = _rt != null ? _rt.height : Screen.height;
            _mat.SetVector("_MainTex_TexelSize",
                new Vector4(1f / Mathf.Max(1, rw), 1f / Mathf.Max(1, rh), rw, rh));
        }

        /// <summary>
        /// URP: камера рендерит в RenderTexture, а кадр показывает OnGUI.
        ///
        /// ЭТО БЫЛА ГЛАВНАЯ ОШИБКА ПРОШЛОЙ СБОРКИ. Проверка начиналась с
        /// `if (_cam == null || _image == null) return;`, то есть требовала
        /// RawImage — который мы сами же и убрали, когда перешли на OnGUI.
        /// Итог: камера НИКОГДА не получала targetTexture, _rt оставался
        /// пустым, OnGUI показывать было нечего — «фильтра нет».
        /// Теперь достаточно камеры.
        /// </summary>
        void UpdateTarget()
        {
            if (_cam == null) return;

            bool active = _on && !bypass;
            var rt = active ? EnsureRT() : null;
            if (_cam.targetTexture != rt) _cam.targetTexture = rt;

            if (!active && _canvas != null) _canvas.enabled = false;
            if (active) UpdateDummyCamera(); else ReleaseDummyCamera();
        }

        /// <summary>
        /// Пустая камера-«заглушка», чтобы Unity не писала «No cameras rendering».
        ///
        /// Почему это вообще нужно: фильтр рендерит камеру игрока в
        /// RenderTexture, а готовый кадр показывает OnGUI. С точки зрения
        /// Unity камера с targetTexture ничего не выводит на экран, и если
        /// такая камера в сцене одна, Game-окно показывает поверх картинки
        /// служебную плашку «Display 1 · No cameras rendering». Сама сцена при
        /// этом рисуется нормально — плашка просто висит сверху.
        ///
        /// Лечится камерой, которая действительно «выводит» кадр, но ничего
        /// не стоит: clearFlags = Nothing, cullingMask = 0, depth сильно ниже
        /// камеры игрока. Она не рисует ни одного объекта и не заливает фон —
        /// её задача только снять плашку. Создаётся в рантайме (единственный
        /// надёжный способ) и удаляется вместе с фильтром.
        /// </summary>
        void UpdateDummyCamera()
        {
            if (_dummy == null)
            {
                var go = new GameObject(DummyName);
                go.hideFlags = HideFlags.DontSave;
                go.transform.SetParent(transform, false);
                _dummy = go.AddComponent<Camera>();
                _dummy.clearFlags = CameraClearFlags.Nothing;
                _dummy.cullingMask = 0;          // не рисует ни одного объекта
                // ВЫШЕ камеры игрока и без заливки (clearFlags = Nothing):
                // если камера выводится на экран ПОСЛЕ нас, её кадр — пустой
                // «ничего» — вытер бы нашу картинку, которую мы показали в
                // OnGUI. С depth -100 было именно так: экран шёл в зелёный
                // туман, пока камера игрока рисовала в RenderTexture.
                _dummy.depth = _cam != null ? _cam.depth + 100f : 100f;
                _dummy.nearClipPlane = 0.3f;
                _dummy.farClipPlane = Mathf.Max(10f, _cam != null ? _cam.farClipPlane : 1000f);
                _dummy.allowHDR = false;
                _dummy.allowMSAA = false;
                _dummy.useOcclusionCulling = false;
                _dummy.targetTexture = null;     // именно вывод на экран снимает плашку
            }
            _dummy.enabled = true;
        }

        void ReleaseDummyCamera()
        {
            if (_dummy == null) return;
            _dummy.enabled = false;
        }

        void DestroyDummyCamera()
        {
            if (_dummy == null) return;
            var go = _dummy.gameObject;
            _dummy = null;
            if (Application.isPlaying) Destroy(go); else DestroyImmediate(go);
        }

        RenderTexture EnsureRT()
        {
            int w = Mathf.Max(1, Screen.width), h = Mathf.Max(1, Screen.height);
            if (_rt != null && _lastW == w && _lastH == h && _rt.IsCreated()) return _rt;

            ReleaseRT();
            // HDR выключен намеренно: наш шейдер ждёт обычный LDR-кадр,
            // а HDR в URP часто ломал цвет и «съедал» виньетку
            _rt = new RenderTexture(w, h, 24, RenderTextureFormat.Default)
            {
                name = "RetroFrame",
                useMipMap = false,
                antiAliasing = 1,
            };
            _rt.Create();
            _lastW = w; _lastH = h;
            return _rt;
        }

        void ReleaseRT()
        {
            if (_rt == null) return;
            _rt.Release();
            if (Application.isPlaying) Destroy(_rt); else DestroyImmediate(_rt);
            _rt = null;
        }

        // --- путь Built-in -------------------------------------------------
        void OnRenderImage(RenderTexture src, RenderTexture dst)
        {
            if (_urp || _mat == null || !_on || bypass)
            {
                Graphics.Blit(src, dst);
                return;
            }
            PushParams();
            Graphics.Blit(src, dst, _mat);
        }

        /// <summary>Вернуть камеру в обычный режим (кадр снова идёт на экран).</summary>
        public void RestoreCamera()
        {
            if (_cam != null) _cam.targetTexture = null;
            ReleaseDummyCamera();
            ReleaseRT();
        }

        void OnDisable()
        {
            RestoreCamera();
            if (_canvas != null) _canvas.enabled = false;
            // Пустышку убираем совсем. Иначе при выключенном фильтре камера
            // игрока снова рисует на экран, а поверх неё остаётся висеть наша
            // пустая камера — с clearFlags = Nothing она «ничего» вытирает.
            DestroyDummyCamera();
        }

        void OnDestroy()
        {
            if (_cam != null) _cam.targetTexture = null;
            DestroyDummyCamera();
            ReleaseRT();
            if (_mat != null)
            {
                if (Application.isPlaying) Destroy(_mat); else DestroyImmediate(_mat);
            }
            if (_canvas != null)
            {
                if (Application.isPlaying) Destroy(_canvas.gameObject);
                else DestroyImmediate(_canvas.gameObject);
            }
        }

        /// <summary>
        /// Повесить фильтр на все активные камеры сцены.
        /// Нужно потому, что камера игрока может быть создана раньше нас, и
        /// тогда Ensure(cam) из FirstPersonRig до неё не доходит.
        /// </summary>
        public static void AttachToAllCameras()
        {
            foreach (var cam in ParkFind.All<Camera>())
            {
                // Пустышку фильтра пропускаем: она служебная, и повесить
                // фильтр на неё — значит завести фильтр на фильтре
                // (бесконечная цепочка камер и RenderTexture).
                if (cam == null || !cam.isActiveAndEnabled) continue;
                if (cam.name == DummyName) continue;
                Ensure(cam);
            }
        }

        /// <summary>Повесить фильтр на камеру, если его там ещё нет.</summary>
        public static RetroPost Ensure(Camera cam)
        {
            if (cam == null) return null;
            var rp = cam.GetComponent<RetroPost>();
            if (rp != null) return rp;
            return cam.gameObject.AddComponent<RetroPost>();
        }
    }
}
