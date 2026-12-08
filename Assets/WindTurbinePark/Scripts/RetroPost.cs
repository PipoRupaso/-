using UnityEngine;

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
        [Tooltip("«Мыло» по краям кадра. По умолчанию выключено: на дальних планах " +
                 "оно давало второй, смазанный контур объектов")]
        [Range(0f, 1f)] public float edgeBlur = 0f;
        [Tooltip("Почти незаметное зерно; 0 — полностью выключить")]
        [Range(0f, 1f)] public float grain = 0.035f;
        [Range(0f, 0.02f)] public float aberration = 0f;
        [Range(0f, 1f)] public float scanlines = 0f;
        [Range(0f, 1f)] public float desaturate = 0f;
        [Tooltip("Мягкое направленное размытие от движения и поворота камеры. " +
                 "По умолчанию выключено: оно давало «второй контур» светлых объектов")]
        [Range(0f, 1f)] public float motionBlur = 0f;

        // --- «настоящий» PS1: картинка собирается из крупных квадратов ---
        [Tooltip("Размер пикселя в текселях кадра: вместе с Render Scale даёт сторону квадрата " +
                 "(3 при 0.6 — квадрат ≈5 экранных пикселей, мягче, чем в v14)")]
        [Range(1f, 32f)] public float pixelSize = 3f;
        [Tooltip("Сдвиг красного и синего каналов по целым пикселям: лёгкая цветная кайма")]
        [Range(0f, 1f)] public float pixelChroma = 0.4f;
        [Tooltip("Сколько уровней у каждого цветового канала: 28 — палитра PS1 с дизерингом, без грубых ступеней")]
        [Range(2f, 64f)] public float colorSteps = 28f;
        [Tooltip("Доля разрешения экрана, в котором рисуется кадр: 0.6 — и пиксели видны, и картинка читается")]
        [Range(0.1f, 1f)] public float renderScale = 0.6f;

        [Header("Блум (пересвет)")]
        [Tooltip("Сила свечения ярких участков. 1 — лёгкий ореол у лампы и солнца")]
        [Range(0f, 6f)] public float bloom = 1f;
        [Tooltip("С какого уровня яркости начинается свечение: 0.88 — только настоящий пересвет. " +
                 "Меньше 0.7 — свечение расползается по всему горизонту")]
        [Range(0f, 1.5f)] public float bloomThreshold = 0.88f;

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
        Vector3 _previousPosition, _previousForward;
        Vector2 _motionDirection;
        float _motionForward;
        bool _motionReady;

        // путь для URP
        Camera _cam;
        RenderTexture _rt;
        Canvas _canvas;         // оставлено для совместимости сцены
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

        void MigrateLegacyDefaults()
        {
            // Unity хранит значения компонента в сцене. Обновляем только старые
            // значения по умолчанию, пользовательские настройки не перезаписываем.
            // Старые значения 1/2/4 (и нули у компонентов, сохранённых до
            // появления полей) давали «просто мутную» картинку без пикселей —
            // мигрируем их в новые значения по умолчанию.
            // v14 ставила 5/0.5/20/0.7 — эффект был слишком грубым, поэтому
            // ровно эти значения мигрируют в новые. Индивидуальные настройки
            // пользователя (например 8 или 12) остаются как есть.
            if (pixelSize <= 0f || pixelSize < 2.5f || Mathf.Abs(pixelSize - 5f) < 0.01f) pixelSize = 3f;
            if (pixelChroma <= 0f || Mathf.Abs(pixelChroma - 0.7f) < 0.01f) pixelChroma = 0.4f;
            if (colorSteps < 2.5f || Mathf.Abs(colorSteps - 20f) < 0.01f) colorSteps = 28f;
            if (renderScale <= 0.05f || renderScale > 1f ||
                Mathf.Abs(renderScale - 0.5f) < 0.001f) renderScale = 0.6f;
            if (Mathf.Abs(edgeBlur - 1f) < 0.0001f) edgeBlur = 0f;   // старое «мыло» по краям
            if (Mathf.Abs(edgeBlur - 0.35f) < 0.0001f) edgeBlur = 0f;
            if (Mathf.Abs(grain - 0.55f) < 0.0001f || Mathf.Abs(grain - 0.01f) < 0.0001f) grain = 0.035f;
            if (Mathf.Abs(aberration - 0.0028f) < 0.00001f) aberration = 0f;
            if (Mathf.Abs(scanlines - 0.12f) < 0.0001f) scanlines = 0f;
            if (Mathf.Abs(desaturate - 0.14f) < 0.0001f) desaturate = 0f;
            // Свечение и «дубль» (см. v14c): старые 2.4/0.62 давали широкое
            // белое пятно на горизонте и сдвинутые контуры. Переводим ровно
            // эти значения; свои настройки не трогаем.
            if (Mathf.Abs(bloom - 2.4f) < 0.01f) bloom = 1f;
            if (Mathf.Abs(bloomThreshold - 0.62f) < 0.001f) bloomThreshold = 0.88f;
            if (Mathf.Abs(motionBlur - 0.45f) < 0.001f) motionBlur = 0f;
        }

        void Awake()
        {
            MigrateLegacyDefaults();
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
            _mat.SetFloat("_PixelSize", Mathf.Max(1f, pixelSize));
            _mat.SetFloat("_PixelChroma", Mathf.Clamp01(pixelChroma));
            _mat.SetFloat("_ColorSteps", Mathf.Clamp(colorSteps, 2f, 64f));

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
            var e = Event.current;
            if (e != null && e.type != EventType.Repaint) return;

            // Кадр мог быть снят в другом разрешении (сменили renderScale или
            // размер окна) — пересобираем RT до отрисовки.
            UpdateTarget();
            // Если RT почему-то не создался (например, кончилась память на 4K),
            // лучше показать кадр без эффекта, чем чёрный экран.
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

            PushParams();
            // DrawTexture на весь экран: Unity берёт _MainTex из RT и прогоняет
            // через наш материал. Картинка отстаёт на один кадр — OnGUI в
            // Unity вызывается до рендера камеры в этом же кадре. На 60 FPS
            // это незаметно, зато работает в любом пайплайне без пакетов.
            GUI.depth = 1000;                  // ниже HUD (HUD рисует 0)
            // Point-фильтр у RT + целые координаты экрана: кадр растягивается
            // ровными квадратами, без полутоновых полос на стыках.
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
            // RT нужен в обоих путях: в URP это цель камеры, в Built-in —
            // маленький буфер для OnRenderImage.
            if (_urp) UpdateTarget();
            else if (_on && !bypass) EnsureRT();
            UpdateMotion();
            PushParams();
            _warnedNoCamera = false;
        }

        void UpdateMotion()
        {
            if (_cam == null) return;
            Transform t = _cam.transform;
            Vector3 pos = t.position, fwd = t.forward;
            if (!_motionReady || Time.deltaTime <= 0f)
            {
                _previousPosition = pos; _previousForward = fwd; _motionDirection = Vector2.zero; _motionForward = 0f;
                _motionReady = true; return;
            }
            Vector3 travel = pos - _previousPosition;
            Vector3 turn = fwd - _previousForward;
            // A teleport/camera cut is not a continuous movement.
            if (travel.magnitude > 4f || Vector3.Dot(fwd, _previousForward) < 0.5f)
            {
                _motionDirection = Vector2.zero;
                _motionForward = 0f;
            }
            else
            {
                float x = Vector3.Dot(turn, t.right) * 0.45f + Vector3.Dot(travel, t.right) * 0.006f;
                float y = Vector3.Dot(turn, t.up) * 0.45f + Vector3.Dot(travel, t.up) * 0.006f;
                _motionDirection = new Vector2(Mathf.Clamp(x, -0.02f, 0.02f), Mathf.Clamp(y, -0.02f, 0.02f));
                _motionForward = Mathf.Clamp(Vector3.Dot(travel, fwd) * 0.012f, -0.012f, 0.012f);
            }
            _previousPosition = pos; _previousForward = fwd;
        }

        // ОПТИМИЗАЦИЯ: настройки фильтра почти никогда не меняются от кадра к
        // кадру, а SetFloat/SetVector каждый кадр — лишняя работа в горячем
        // пути. Кэшируем последние отправленные значения.
        int _pfKey = int.MinValue;
        float _pfVignette, _pfBlur, _pfGrain, _pfAberration, _pfScanline, _pfDesat, _pfBloom, _pfBloomThreshold;
        Vector4 _pfMotion, _pfTexel, _pfFrame;

        void PushParams()
        {
            if (_mat == null) return;

            // значения, зависящие от инспектора: сравниваем по «упакованному» ключу
            int key = Mathf.RoundToInt(pixelSize * 10f) * 73856093
                    ^ Mathf.RoundToInt(pixelChroma * 100f) * 19349663
                    ^ Mathf.RoundToInt(colorSteps) * 83492791;

            if (key != _pfKey ||
                !Mathf.Approximately(_pfVignette, vignette) || !Mathf.Approximately(_pfBlur, edgeBlur) ||
                !Mathf.Approximately(_pfGrain, grain) || !Mathf.Approximately(_pfAberration, aberration) ||
                !Mathf.Approximately(_pfScanline, scanlines) || !Mathf.Approximately(_pfDesat, desaturate) ||
                !Mathf.Approximately(_pfBloom, bloom) || !Mathf.Approximately(_pfBloomThreshold, bloomThreshold))
            {
                _pfKey = key;
                _pfVignette = vignette; _pfBlur = edgeBlur; _pfGrain = grain; _pfAberration = aberration;
                _pfScanline = scanlines; _pfDesat = desaturate; _pfBloom = bloom; _pfBloomThreshold = bloomThreshold;

                _mat.SetFloat("_PixelSize", Mathf.Max(1f, pixelSize));
                _mat.SetFloat("_PixelChroma", Mathf.Clamp01(pixelChroma));
                _mat.SetFloat("_ColorSteps", Mathf.Clamp(colorSteps, 2f, 64f));
                _mat.SetFloat("_Vignette", vignette);
                _mat.SetFloat("_Blur", edgeBlur);
                _mat.SetFloat("_Grain", grain);
                _mat.SetFloat("_Aberration", aberration);
                _mat.SetFloat("_Scanline", scanlines);
                _mat.SetFloat("_Desat", desaturate);
                _mat.SetFloat("_Bloom", bloom);
                _mat.SetFloat("_BloomThreshold", bloomThreshold);
            }

            var motion = new Vector4(_motionDirection.x * motionBlur, _motionDirection.y * motionBlur,
                                     _motionForward * motionBlur, 0f);
            if ((_pfMotion - motion).sqrMagnitude > 1e-10f)
            {
                _pfMotion = motion;
                _mat.SetVector("_MotionBlur", motion);
            }

            // DrawTexture не выставляет _MainTex_TexelSize сам — задаём вручную.
            // Ноль здесь означает «блум и размытие не работают», поэтому берём
            // размер экрана как запасной вариант.
            int rw = _rt != null ? _rt.width : Screen.width;
            int rh = _rt != null ? _rt.height : Screen.height;
            var texel = new Vector4(1f / Mathf.Max(1, rw), 1f / Mathf.Max(1, rh), rw, rh);
            if ((_pfTexel - texel).sqrMagnitude > 1e-12f)
            {
                _pfTexel = texel;
                _mat.SetVector("_MainTex_TexelSize", texel);
            }
            // Размер кадра передаём отдельно: DrawTexture (URP-путь) не
            // заполняет _MainTex_TexelSize сам, и шейдер считал сетку
            // «1 пиксель на кадр» — пикселизация из-за этого не появлялась.
            var frame = new Vector4(rw, rh, 1f / Mathf.Max(1, rw), 1f / Mathf.Max(1, rh));
            if ((_pfFrame - frame).sqrMagnitude > 1e-6f)
            {
                _pfFrame = frame;
                _mat.SetVector("_FrameSize", frame);
            }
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
            // Кадр рисуется в УМЕНЬШЕННУЮ текстуру (renderScale от разрешения
            // экрана) и потом растягивается на весь экран с Point-фильтром.
            // Это и есть главная причина, почему «пикселизация» раньше не
            // читалась: фильтр лишь усреднял цвет по квадратам экранного
            // кадра, а сама картинка оставалась полноразмерной и гладкой.
            // Теперь в квадрате лежит настоящий один тексель — как на PS1.
            int w = Mathf.Max(64, Mathf.RoundToInt(Screen.width * Mathf.Clamp(renderScale, 0.1f, 1f)));
            int h = Mathf.Max(64, Mathf.RoundToInt(Screen.height * Mathf.Clamp(renderScale, 0.1f, 1f)));
            if (_rt != null && _lastW == w && _lastH == h && _rt.IsCreated()) return _rt;

            ReleaseRT();
            // HDR выключен намеренно: наш шейдер ждёт обычный LDR-кадр,
            // а HDR в URP часто ломал цвет и «съедал» виньетку
            _rt = new RenderTexture(w, h, 24, RenderTextureFormat.Default)
            {
                name = "RetroFrame",
                useMipMap = false,
                antiAliasing = 1,
                // «Пиксель» без сглаживания: соседние тексели не смешиваются,
                // иначе растянутая картинка снова становилась мылом.
                filterMode = FilterMode.Point,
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
            // Как и в URP: сначала рисуем кадр в маленькую RT (Point), потом
            // растягиваем её на экран. Один Blit «на месте» давал бы только
            // усреднение по квадратам, без настоящих крупных пикселей.
            var low = _on ? EnsureRT() : null;
            if (low != null && low.IsCreated() && low.width < src.width)
            {
                Graphics.Blit(src, low, _mat);
                Graphics.Blit(low, dst);
                return;
            }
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
