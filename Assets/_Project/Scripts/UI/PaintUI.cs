using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;
using Wonju.CharacterShared;

namespace Wonju.PaintApp.UI
{
    /// <summary>
    /// 색칠 앱 화면을 코드로 만들고 PaintTools·PaintController와 연결합니다.
    /// 배치(1920×1080 기준): 왼쪽 도구 막대, 위 가운데 단계 표시, 아래 24색 팔레트, 오른쪽 위 연결 상태와 완료,
    /// 오른쪽 아래 시점 버튼·얼굴 보기·처음 보기와 마우스 안내. 시작할 때마다 조작 안내를 한 번 띄웁니다.
    /// </summary>
    public class PaintUI : MonoBehaviour
    {
        [Serializable]
        public struct Icons
        {
            public Sprite brush, eraser, fill, picker, undo, redo, viewReset, faceView, rotateLeft, rotateRight, done, wifi, wifiOff, mouseLeft, mouseRight, mouseWheel;
            [Tooltip("코인 표시용 컬러 아이콘 (색을 입히지 않음)")] public Sprite coin;
        }

        static readonly (string name, int rgb)[] Palette =
        {
            ("빨강", 0xE53935), ("주황", 0xFB8C00), ("노랑", 0xFDD835), ("연두", 0x7CB342), ("초록", 0x2E7D32), ("하늘", 0x29B6F6),
            ("파랑", 0x1E88E5), ("남색", 0x283593), ("보라", 0x8E24AA), ("분홍", 0xEC407A), ("갈색", 0x6D4C41), ("검정", 0x212121),
            ("흰색", 0xFFFFFF), ("연회색", 0xBDBDBD), ("회색", 0x757575), ("피부 1", 0xFFE0C4), ("피부 2", 0xF1C27D), ("피부 3", 0xC68642),
            ("피부 4", 0x8D5524), ("연분홍", 0xF8BBD0), ("연노랑", 0xFFF59D), ("민트", 0xA5D6A7), ("연하늘", 0xB3E5FC), ("연보라", 0xD1C4E9),
        };

        [SerializeField] PaintTools tools;
        [SerializeField] PaintController controller;
        [SerializeField] OrbitCamera orbit;
        [SerializeField] Renderer character;
        [SerializeField] Light headlight;
        [SerializeField] private AccessoryRig _rig;
        [SerializeField] private DecorateController _decorate;
        [SerializeField] private ScanLibrary _scans;
        [SerializeField] private BodyShaper _body;

        /// <summary>
        /// 체형 모드의 버튼. build는 규약의 body.build 값입니다.
        /// 몸에 대한 평가로 들리지 않도록 번호로만 부릅니다 (체형 3이 기본).
        /// </summary>
        static readonly (string label, float build)[] BodyPresets =
        {
            ("체형 1", -1f), ("체형 2", -0.5f), ("체형 3", 0f), ("체형 4", 0.5f), ("체형 5", 1f),
        };

        /// <summary>왼쪽 막대 맨 위의 모드. 체형은 체형 패널, 색칠은 도구·팔레트, 꾸미기는 장식 서랍을 보여 줍니다.</summary>
        enum Mode { Paint, Decorate, Body }

        /// <summary>시작과 새 회차의 첫 단계. 체형 셰이프가 없는 모델이면 SetMode가 색칠로 바꿉니다.</summary>
        const Mode FirstMode = Mode.Body;

        [Header("에셋")]
        [SerializeField] Font regularFont;
        [SerializeField] Font semiBoldFont;
        [SerializeField] Sprite roundSprite;
        [SerializeField] Sprite roundOutlineSprite;
        [SerializeField] Sprite circleSprite;
        [SerializeField] Icons icons;

        UIFactory ui;
        Text studentLabel;
        RectTransform _receivePhotos;
        Image statusIcon;
        Text statusText;
        IconButton doneButton;
        readonly Dictionary<PaintTool, IconButton> toolButtons = new();
        Slider _sizeSlider;
        CanvasGroup _sizeGroup, _strokeOptionsGroup;
        IconButton _stabilizeButton, _insideLinesButton;
        Image _sizePreview, _sizePreviewRing;
        IconButton undoButton, redoButton;
        Image currentColor;
        readonly List<(Color color, Image outline)> swatches = new();
        SubmitDialog dialog;
        PhotoDialog photos;
        public void RegisterPhotoStation(AppConfig config) => StartCoroutine(photos.Register(config));
        RenderTexture frontPreview, backPreview;
        RectTransform toast;
        Text toastText;
        float toastHideAt;
        RectTransform _palette, _drawer, _drawerContent, _selectionBar, _toolDivider, _bodyPanel;
        IconButton _paintModeButton, _decorateModeButton, _bodyModeButton, _builtinTab, _scanTab, _smallerButton, _biggerButton;
        Text _drawerMessage;
        readonly List<IconButton> _drawerButtons = new();
        // 기본 장식 줄: 가격·착용 상태를 RefreshDecorations에서 갱신
        readonly List<(AccessoryDatabase.Definition definition, IconButton button, Text price, Image coin)> _builtinRows = new();
        readonly List<(string itemId, IconButton button, Text price, Image coin)> _scanRows = new();
        Text _leftClickHint;
        Text _coinText;
        RectTransform _dragHint, _dragHintTail, _canvasRect;
        readonly List<(float build, IconButton button)> _bodyButtons = new();
        readonly List<IconButton> _transformButtons = new();
        readonly List<(string bone, IconButton button)> _boneButtons = new();
        readonly List<(Mode mode, IconButton button)> _stepButtons = new();
        RectTransform _guide;
        Mode _mode;
        bool _scanTabOpen;
        int _category; // 기본 장식 분류 탭 (Categories 순서)
        readonly List<IconButton> _categoryButtons = new();
        RectTransform _drawerViewport;

        /// <summary>기본 장식 분류 탭: 이름과 들어가는 AccessoryDatabase 분류. 날개는 가장 비싼 장식이라 따로 둡니다.</summary>
        static readonly (string label, string[] categories)[] Categories =
        {
            ("머리", new[] { "head" }),
            ("몸·꼬리", new[] { "body", "tail" }),
            ("날개", new[] { "wings" }),
            ("손", new[] { "hand" }),
        };

        /// <summary>처음 자리가 본보다 이만큼(m) 뒤에 있는 장식은 등 뒤 장식으로 보고, 달 때 BackViewAngle에서 보여 줍니다.</summary>
        const float BackAccessoryDepth = -0.03f, BackViewAngle = 150f;
        const float GridCellWidth = 92f, GridCellHeight = 96f, GridPitchX = 98f, GridPitchY = 100f; // 머리 탭(11개)이 스크롤 없이 4줄에 다 보이게
        bool _inputEnabled = true;

        bool _painting => _mode == Mode.Paint;
        bool _decorating => _mode == Mode.Decorate;

        /// <summary>완료 창에서 [보내기]를 눌렀을 때. 받는 쪽이 업로드 후 Dialog.ShowSuccess/ShowFailure를 호출합니다.</summary>
        public event Action<SubmitDialog> SubmitRequested;
        public SubmitDialog Dialog => dialog;

        void Awake()
        {
            ui = new UIFactory(regularFont, semiBoldFont, roundSprite, roundOutlineSprite, circleSprite);
            EnsureEventSystem();
            var canvas = CreateCanvas();

            BuildHeader(canvas);
            BuildToolbar(canvas);
            BuildPalette(canvas);
            BuildViewControls(canvas);
            BuildDrawer(canvas);
            BuildBodyPanel(canvas);
            BuildSelectionBar(canvas);
            BuildSteps(canvas);
            BuildDragHint(canvas);

            frontPreview = new RenderTexture(488, 540, 24) { name = "SubmitPreviewFront", antiAliasing = 4 };
            backPreview = new RenderTexture(488, 540, 24) { name = "SubmitPreviewBack", antiAliasing = 4 };
            dialog = SubmitDialog.Create(canvas, ui, frontPreview, backPreview);
            photos = PhotoDialog.Create(canvas, ui, () => SetPaintingEnabled(true));
            dialog.Submitted += OnSubmit;
            dialog.Closed += () => SetPaintingEnabled(true);

            BuildGuide(canvas);

            // 단계 표시 아래에 뜹니다.
            toast = UIFactory.Rect("Toast", canvas, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -100f), new Vector2(320f, 56f));
            ui.RoundedImage(toast, UIStyle.TooltipBg, 16f).raycastTarget = false;
            toastText = ui.Label(UIFactory.Stretch("Text", toast), "", 22, true, Color.white);
            toast.gameObject.SetActive(false);

            Tooltip.Create(canvas, ui);

            SetStudent(null);
            SetConnection(null);
            SetMode(FirstMode);
            ShowGuide();
        }

        void OnEnable()
        {
            tools.Changed += RefreshTools;
            controller.HistoryChanged += RefreshHistory;
            if (_decorate != null) _decorate.HistoryChanged += RefreshHistory;
            if (_decorate != null) _decorate.TransformModeChanged += RefreshTransformMode;
            if (_rig != null) _rig.Changed += RefreshDecorations;
            if (_scans != null) _scans.Changed += RebuildDrawer;
            if (_body != null) _body.Changed += RefreshBody;
            RebuildDrawer();
            RefreshTools();
            RefreshHistory();
        }

        void OnDisable()
        {
            tools.Changed -= RefreshTools;
            controller.HistoryChanged -= RefreshHistory;
            if (_decorate != null) _decorate.HistoryChanged -= RefreshHistory;
            if (_decorate != null) _decorate.TransformModeChanged -= RefreshTransformMode;
            if (_rig != null) _rig.Changed -= RefreshDecorations;
            if (_scans != null) _scans.Changed -= RebuildDrawer;
            if (_body != null) _body.Changed -= RefreshBody;
        }

        void OnDestroy()
        {
            if (frontPreview != null) frontPreview.Release();
            if (backPreview != null) backPreview.Release();
        }

        /// <summary>왼쪽 위 표시. null이면 "색칠하기"만 보입니다.</summary>
        public void SetStudent(string studentId)
        {
            studentLabel.text = string.IsNullOrEmpty(studentId) ? "색칠하기" : $"학생 {studentId} · 색칠하기";
            PlaceReceivePhotos();
        }

        // 내 사진 받기 버튼은 학생 이름 글자 바로 오른쪽 (왼쪽 도구 막대·가운데 단계 표시와 겹치지 않게)
        void PlaceReceivePhotos() =>
            _receivePhotos.anchoredPosition = new Vector2(32f + studentLabel.preferredWidth + 20f, -26f);

        /// <summary>서버 연결 표시. null이면 숨깁니다 (아직 확인 전).</summary>
        public void SetConnection(bool? connected)
        {
            statusIcon.transform.parent.gameObject.SetActive(connected.HasValue);
            if (!connected.HasValue) return;
            statusIcon.sprite = connected.Value ? icons.wifi : icons.wifiOff;
            statusIcon.color = connected.Value ? UIStyle.Good : UIStyle.Bad;
            statusText.text = connected.Value ? "연결됨" : "연결 끊김";
            statusText.color = connected.Value ? UIStyle.Quiet : UIStyle.Bad;
        }

        /// <summary>한 번 보낸 뒤에는 완료 버튼을 "다시 보내기"로 바꿉니다.</summary>
        public void MarkSubmitted() => doneButton.SetLabel("다시 보내기");

        /// <summary>회차 초기화: 완료 버튼과 창을 처음 상태로 되돌리고 잠깐 안내를 띄웁니다.</summary>
        public void ResetRound()
        {
            doneButton.SetLabel("완료");
            photos.Close();
            if (dialog.IsOpen) dialog.Close();
            dialog.ClearNickName();
            SetMode(FirstMode);
            ShowToast("새 회차를 시작했어요");
            ShowGuide();
        }

        /// <summary>화면 위쪽 가운데에 잠깐 보이는 안내. 운영자 동작을 확인하는 용도입니다.</summary>
        public void ShowToast(string message, float seconds = 2f)
        {
            toastText.text = message;
            toast.sizeDelta = new Vector2(toastText.preferredWidth + 48f, 56f);
            toast.gameObject.SetActive(true);
            toastHideAt = Time.unscaledTime + seconds;
        }

        void Update()
        {
            if (toast.gameObject.activeSelf && Time.unscaledTime >= toastHideAt)
                toast.gameObject.SetActive(false);
            // 안내는 화면 아무 곳이나 누르거나(GuideCatcher) 아무 키나 누르면 닫힙니다.
            UpdateDragHint();
            if (_guide.gameObject.activeSelf && UnityEngine.InputSystem.Keyboard.current != null
                && UnityEngine.InputSystem.Keyboard.current.anyKey.wasPressedThisFrame)
                HideGuide();
        }

        /// <summary>처음 시작과 새 회차마다 띄우는 마우스 조작 안내. 학생마다 한 번씩 봅니다.</summary>
        public void ShowGuide()
        {
            _guide.gameObject.SetActive(true);
            _guide.SetAsLastSibling();
        }

        void HideGuide() => _guide.gameObject.SetActive(false);

        /// <summary>
        /// 장식을 끌어서 옮길 수 있다는 것을 모르는 학생이 많아, 선택된 장식 위에 말풍선을 띄웁니다.
        /// 이번 회차에 한 번 옮기면 다시 나오지 않습니다 (DecorateController.HasMovedAccessory).
        /// </summary>
        void BuildDragHint(Transform canvas)
        {
            _canvasRect = (RectTransform)canvas;
            _dragHint = UIFactory.Rect("DragHint", canvas, new Vector2(0.5f, 0.5f), new Vector2(0f, 0.5f), Vector2.zero, new Vector2(300f, 56f));
            ui.RoundedImage(_dragHint, UIStyle.Accent, 18f).raycastTarget = false;
            // 장식 쪽을 가리키는 꼬리 (45° 돌린 사각형). 말풍선이 어느 쪽에 뜨는지에 따라 옮깁니다.
            _dragHintTail = UIFactory.Rect("Tail", _dragHint, new Vector2(0f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(18f, 18f));
            _dragHintTail.localRotation = Quaternion.Euler(0f, 0f, 45f);
            var tailImage = _dragHintTail.gameObject.AddComponent<Image>();
            tailImage.color = UIStyle.Accent;
            tailImage.raycastTarget = false;
            _dragHintTail.SetAsFirstSibling();
            var icon = UIFactory.IconImage(UIFactory.Rect("Icon", _dragHint, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(16f, 0f), new Vector2(30f, 30f)), icons.mouseLeft, Color.white);
            icon.raycastTarget = false;
            var text = ui.Label(UIFactory.Rect("Text", _dragHint, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(54f, 0f), new Vector2(240f, 40f)),
                "꾹 누른 채 끌면 옮겨져요", 21, true, Color.white, TextAnchor.MiddleLeft);
            text.raycastTarget = false;
            _dragHint.sizeDelta = new Vector2(54f + text.preferredWidth + 20f, 56f);
            _dragHint.gameObject.SetActive(false);
        }

        void UpdateDragHint()
        {
            if (_dragHint == null) return;
            var selected = _rig != null ? _rig.Selected : null;
            var cam = Camera.main;
            bool show = _decorating && _decorate != null && _inputEnabled && !_decorate.HasMovedAccessory && !_decorate.IsDragging
                        && selected != null && selected.Instance != null && cam != null && !_guide.gameObject.activeSelf && !dialog.IsOpen;
            if (show) show = PlaceDragHint(selected, cam);
            if (_dragHint.gameObject.activeSelf != show) _dragHint.gameObject.SetActive(show);
        }

        /// <summary>장식을 가리지 않게 화면에서 장식 오른쪽(자리가 없으면 왼쪽)에 붙여 띄웁니다.</summary>
        bool PlaceDragHint(AccessoryRig.Placed selected, Camera cam)
        {
            var renderer = selected.Instance.GetComponentInChildren<Renderer>();
            if (renderer == null) return false;
            var b = renderer.bounds;
            Vector2 min = new(float.MaxValue, float.MaxValue), max = new(float.MinValue, float.MinValue);
            for (int k = 0; k < 8; k++)
            {
                var corner = b.center + Vector3.Scale(b.extents, new Vector3((k & 1) == 0 ? -1 : 1, (k & 2) == 0 ? -1 : 1, (k & 4) == 0 ? -1 : 1));
                var screen = cam.WorldToScreenPoint(corner);
                if (screen.z <= 0f) return false;
                if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(_canvasRect, screen, null, out var local)) return false;
                min = Vector2.Min(min, local);
                max = Vector2.Max(max, local);
            }
            var half = _canvasRect.rect.size * 0.5f;
            float width = _dragHint.sizeDelta.x;
            const float gap = 22f, leftLimit = 150f, rightLimit = 360f; // 왼쪽 도구 막대, 오른쪽 장식 목록
            bool right = max.x + gap + width <= half.x - rightLimit;
            float bob = Mathf.Sin(Time.unscaledTime * 4f) * 6f; // 옆으로 살짝 들썩여 눈에 띄게
            float x = right ? max.x + gap + bob : Mathf.Max(min.x - gap - bob, -half.x + leftLimit + width);
            float y = Mathf.Clamp((min.y + max.y) * 0.5f, -half.y + 260f, half.y - 110f);
            _dragHint.pivot = new Vector2(right ? 0f : 1f, 0.5f);
            _dragHint.anchoredPosition = new Vector2(x, y);
            _dragHintTail.anchorMin = _dragHintTail.anchorMax = new Vector2(right ? 0f : 1f, 0.5f);
            _dragHintTail.anchoredPosition = Vector2.zero;
            return true;
        }

        // ───────────────────────── 화면 구성 ─────────────────────────

        Transform CreateCanvas()
        {
            var go = new GameObject("PaintUICanvas", typeof(RectTransform));
            go.transform.SetParent(transform, false);
            var canvas = go.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 10;
            var scaler = go.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;
            go.AddComponent<GraphicRaycaster>();
            return go.transform;
        }

        static void EnsureEventSystem()
        {
            if (EventSystem.current != null || FindFirstObjectByType<EventSystem>() != null) return;
            var go = new GameObject("EventSystem", typeof(EventSystem), typeof(InputSystemUIInputModule));
            DontDestroyOnLoad(go);
        }

        void BuildHeader(Transform canvas)
        {
            studentLabel = ui.Label(UIFactory.Rect("Student", canvas, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(32f, -28f), new Vector2(600f, 48f)),
                "", 28, true, UIStyle.Ink, TextAnchor.MiddleLeft);

            var done = UIFactory.Rect("Done", canvas, new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-32f, -24f), new Vector2(208f, 64f));
            var bg = ui.RoundedImage(done, Color.clear, 16f);
            var icon = UIFactory.IconImage(UIFactory.Rect("Icon", done, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(24f, 0f), new Vector2(32f, 32f)), icons.done, Color.white);
            var label = ui.Label(UIFactory.Rect("Label", done, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(68f, 0f), new Vector2(124f, 40f)),
                "완료", 26, true, Color.white, TextAnchor.MiddleLeft);
            doneButton = done.gameObject.AddComponent<IconButton>();
            doneButton.Init(bg, icon, label, "다 칠했으면 눌러서 보내요");
            doneButton.SetNormalColors(UIStyle.Accent, Color.white);
            doneButton.Clicked += OpenDialog;

            var coins = UIFactory.Rect("Coins", canvas, new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-430f, -30f), new Vector2(140f, 52f));
            ui.RoundedImage(coins, UIStyle.Panel, 26f).raycastTarget = false;
            var coinIcon = UIFactory.IconImage(UIFactory.Rect("Icon", coins, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(12f, 0f), new Vector2(34f, 34f)), icons.coin, Color.white);
            coinIcon.raycastTarget = false;
            _coinText = ui.Label(UIFactory.Rect("Count", coins, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(54f, 0f), new Vector2(76f, 40f)),
                "", 26, true, UIStyle.Ink, TextAnchor.MiddleLeft);
            _coinText.raycastTarget = false;
            coins.gameObject.SetActive(_rig != null);

            var receive = _receivePhotos = UIFactory.Rect("ReceivePhotos", canvas, new Vector2(0f, 1f), new Vector2(0f, 1f),
                Vector2.zero, new Vector2(170f, 52f));
            PlaceReceivePhotos();
            TextButton(receive, "내 사진 받기", () =>
            {
                if (!_inputEnabled || dialog.IsOpen) return;
                SetPaintingEnabled(false);
                photos.Open();
            }, 24, true).SetNormalColors(UIStyle.Hover, UIStyle.Accent);

            var status = UIFactory.Rect("Status", canvas, new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-260f, -36f), new Vector2(150f, 40f));
            statusIcon = UIFactory.IconImage(UIFactory.Rect("Icon", status, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), Vector2.zero, new Vector2(28f, 28f)), icons.wifi, UIStyle.Good);
            statusText = ui.Label(UIFactory.Rect("Text", status, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(38f, 0f), new Vector2(112f, 32f)),
                "", 20, false, UIStyle.Quiet, TextAnchor.MiddleLeft);
        }

        void BuildToolbar(Transform canvas)
        {
            const float width = 104f, inner = 80f, pad = 12f;
            var bar = UIFactory.Rect("Toolbar", canvas, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(24f, 0f), new Vector2(width, 588f));
            ui.RoundedImage(bar, UIStyle.Panel, 20f);
            float y = -pad;
            _bodyModeButton = TextButton(UIFactory.Rect("BodyMode", bar, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, y), new Vector2(inner, 44f)), "체형", () => SetMode(Mode.Body));
            y -= 52f;
            _paintModeButton = TextButton(UIFactory.Rect("PaintMode", bar, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, y), new Vector2(inner, 44f)), "색칠", () => SetMode(Mode.Paint));
            y -= 52f;
            _decorateModeButton = TextButton(UIFactory.Rect("DecorateMode", bar, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, y), new Vector2(inner, 44f)), "꾸미기", () => SetMode(Mode.Decorate));
            y -= 60f;

            (PaintTool tool, Sprite icon, string label, string tip)[] items =
            {
                (PaintTool.Brush, icons.brush, "붓", "붓 (B)"),
                (PaintTool.Eraser, icons.eraser, "지우개", "지우개 (E)"),
                (PaintTool.Fill, icons.fill, "채우기", "부위 채우기 (G)"),
                (PaintTool.Picker, icons.picker, "스포이드", "색 가져오기 (I, Alt)"),
            };
            foreach (var item in items)
            {
                var button = ToolButton(bar, item.icon, item.label, item.tip, y, inner, 80f, 36f);
                var tool = item.tool;
                button.Clicked += () => tools.SelectTool(tool);
                toolButtons[tool] = button;
                y -= 80f + 8f;
            }

            y -= 8f;
            var divider = UIFactory.Rect("Divider", bar, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, y), new Vector2(inner - 8f, 2f));
            divider.gameObject.AddComponent<Image>().color = UIStyle.Border;
            _toolDivider = divider;
            y -= 2f + 14f;

            undoButton = ToolButton(bar, icons.undo, "되돌리기", "되돌리기 (Ctrl+Z)", y, inner, 64f, 28f);
            undoButton.Clicked += () => { if (_decorating) _decorate.Undo(); else if (_painting) controller.Undo(); };
            y -= 64f + 8f;
            redoButton = ToolButton(bar, icons.redo, "다시하기", "다시하기 (Ctrl+Y)", y, inner, 64f, 28f);
            redoButton.Clicked += () => { if (_decorating) _decorate.Redo(); else if (_painting) controller.Redo(); };
            y -= 64f + pad;

            bar.sizeDelta = new Vector2(width, -y);
        }

        IconButton ToolButton(RectTransform bar, Sprite sprite, string text, string tip, float y, float width, float height, float iconSize)
        {
            var rt = UIFactory.Rect(text, bar, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, y), new Vector2(width, height));
            var bg = ui.RoundedImage(rt, Color.clear, 14f);
            var icon = UIFactory.IconImage(UIFactory.Rect("Icon", rt, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -8f), new Vector2(iconSize, iconSize)), sprite, UIStyle.Ink);
            var label = ui.Label(UIFactory.Rect("Label", rt, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 6f), new Vector2(width, 22f)),
                text, 16, false, UIStyle.Ink);
            var button = rt.gameObject.AddComponent<IconButton>();
            button.Init(bg, icon, label, tip);
            return button;
        }

        void BuildPalette(Transform canvas)
        {
            const float swatch = 44f, gap = 8f, pad = 12f, current = 72f, sizeSection = 236f, options = 140f;
            float swatchesEnd = pad + current + 16f + 12 * swatch + 11 * gap;
            float sizeEnd = swatchesEnd + 18f + sizeSection;
            float width = sizeEnd + 18f + options + pad;
            float height = pad + 2 * swatch + gap + pad;
            var bar = UIFactory.Rect("Palette", canvas, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 24f), new Vector2(width, height));
            _palette = bar;
            ui.RoundedImage(bar, UIStyle.Panel, 20f);

            var currentRect = UIFactory.Rect("Current", bar, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(pad, 0f), new Vector2(current, current));
            currentColor = ui.RoundedImage(currentRect, Color.white, 14f);
            currentColor.raycastTarget = false;
            ui.RoundedImage(UIFactory.Stretch("Outline", currentRect), UIStyle.Border, 14f, true).raycastTarget = false;

            for (int i = 0; i < Palette.Length; i++)
            {
                int col = i % 12, row = i / 12;
                var rt = UIFactory.Rect(Palette[i].name, bar, new Vector2(0f, 1f), new Vector2(0f, 1f),
                    new Vector2(pad + current + 16f + col * (swatch + gap), -pad - row * (swatch + gap)), new Vector2(swatch, swatch));
                var color = UIStyle.Hex(Palette[i].rgb);
                var fill = ui.RoundedImage(rt, color, 10f);
                // 흰색처럼 밝은 칸도 경계가 보이도록 옅은 테두리
                ui.RoundedImage(UIFactory.Stretch("Edge", rt), UIStyle.Border, 10f, true).raycastTarget = false;
                var selected = UIFactory.Rect("Selected", rt, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(swatch + 10f, swatch + 10f));
                var outline = ui.RoundedImage(selected, UIStyle.Ink, 14f, true);
                outline.raycastTarget = false;
                var button = rt.gameObject.AddComponent<IconButton>();
                button.Init(null, null, null, Palette[i].name);
                button.Clicked += () => tools.SetColor(color);
                fill.raycastTarget = true;
                swatches.Add((color, outline));
            }

            var divider = UIFactory.Rect("SizeDivider", bar, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(swatchesEnd + 8f, 0f), new Vector2(2f, height - 2 * pad));
            divider.gameObject.AddComponent<Image>().color = UIStyle.Border;
            BuildSizeControl(UIFactory.Rect("BrushSize", bar, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(swatchesEnd + 18f, 0f), new Vector2(sizeSection, height - 2 * pad)));

            var optionsDivider = UIFactory.Rect("OptionsDivider", bar, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(sizeEnd + 8f, 0f), new Vector2(2f, height - 2 * pad));
            optionsDivider.gameObject.AddComponent<Image>().color = UIStyle.Border;
            BuildStrokeOptions(UIFactory.Rect("StrokeOptions", bar, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(sizeEnd + 18f, 0f), new Vector2(options, height - 2 * pad)));
        }

        /// <summary>
        /// 붓·지우개 크기 막대. 오른쪽 원은 지금 크기를 보여 주며, 캐릭터 위에서는 실제 크기의 원(BrushCursor)이 따로 보입니다.
        /// 채우기·스포이드일 때는 흐리게 막아 둡니다.
        /// </summary>
        void BuildSizeControl(RectTransform section)
        {
            const float preview = 52f, handle = 28f;
            _sizeGroup = section.gameObject.AddComponent<CanvasGroup>();
            ui.Label(UIFactory.Rect("Label", section, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(4f, 0f), new Vector2(110f, 28f)),
                "붓 크기  [ ]", 18, true, UIStyle.Ink, TextAnchor.MiddleLeft);

            var sliderRect = UIFactory.Rect("Slider", section, new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(0f, 4f), new Vector2(section.sizeDelta.x - preview - 8f, 52f));
            sliderRect.gameObject.AddComponent<Image>().color = Color.clear; // 막대 어디를 눌러도 그 위치로
            var track = UIFactory.Rect("Track", sliderRect, new Vector2(0f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero);
            track.anchorMax = new Vector2(1f, 0.5f);
            track.offsetMin = new Vector2(handle / 2f, -4f);
            track.offsetMax = new Vector2(-handle / 2f, 4f);
            ui.RoundedImage(track, UIStyle.Border, 4f).raycastTarget = false;

            var fillArea = UIFactory.Stretch("FillArea", track);
            var fill = UIFactory.Stretch("Fill", fillArea);
            ui.RoundedImage(fill, UIStyle.Accent, 4f).raycastTarget = false;

            var handleArea = UIFactory.Rect("HandleArea", sliderRect, new Vector2(0f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero);
            handleArea.anchorMax = new Vector2(1f, 0.5f);
            handleArea.offsetMin = new Vector2(handle / 2f, 0f);
            handleArea.offsetMax = new Vector2(-handle / 2f, 0f);
            var knob = UIFactory.Rect("Handle", handleArea, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(handle, handle));
            var knobImage = ui.CircleImage(knob, UIStyle.Accent);
            var dot = ui.CircleImage(UIFactory.Rect("Dot", knob, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(12f, 12f)), Color.white);
            dot.raycastTarget = false;

            _sizeSlider = sliderRect.gameObject.AddComponent<Slider>();
            _sizeSlider.fillRect = fill;
            _sizeSlider.handleRect = knob;
            _sizeSlider.targetGraphic = knobImage;
            _sizeSlider.transition = Selectable.Transition.None;
            _sizeSlider.navigation = new Navigation { mode = Navigation.Mode.None }; // 방향키가 막대를 움직이지 않게
            _sizeSlider.direction = Slider.Direction.LeftToRight;
            _sizeSlider.minValue = 0f;
            _sizeSlider.maxValue = 1f;
            _sizeSlider.onValueChanged.AddListener(tools.SetSize01);

            var previewRect = UIFactory.Rect("Preview", section, new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(0f, 4f), new Vector2(preview, preview));
            ui.RoundedImage(previewRect, UIStyle.Hover, 12f).raycastTarget = false;
            _sizePreviewRing = ui.CircleImage(UIFactory.Rect("Ring", previewRect, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero), UIStyle.Border);
            _sizePreviewRing.raycastTarget = false;
            _sizePreview = ui.CircleImage(UIFactory.Rect("Dot", previewRect, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero), UIStyle.Ink);
            _sizePreview.raycastTarget = false;
        }

        /// <summary>
        /// 붓·지우개 획 옵션 두 개(켜면 강조색). 손떨림 보정과 선 안에만 칠하기.
        /// 크기 막대처럼 채우기·스포이드일 때는 흐리게 막힙니다(_sizeGroup과 함께 RefreshTools에서).
        /// </summary>
        void BuildStrokeOptions(RectTransform section)
        {
            _strokeOptionsGroup = section.gameObject.AddComponent<CanvasGroup>();
            _stabilizeButton = OptionChip(section, "손떨림 보정", "켜면 붓이 마우스를 살짝 늦게 따라가서 선이 떨리지 않아요", 0f);
            _stabilizeButton.Clicked += () => tools.SetStabilize(!tools.Stabilize);
            _insideLinesButton = OptionChip(section, "선 안에만", "켜면 칠하기 시작한 부위 밖으로 칠이 나가지 않아요 (얼굴, 옷 경계)", 1f);
            _insideLinesButton.Clicked += () => tools.SetInsideLines(!tools.InsideLines);
        }

        IconButton OptionChip(RectTransform section, string text, string tip, float row)
        {
            float height = (section.sizeDelta.y - 8f) / 2f;
            var rect = UIFactory.Rect(text, section, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, -row * (height + 8f)), new Vector2(section.sizeDelta.x, height));
            var background = ui.RoundedImage(rect, UIStyle.Hover, 12f);
            var label = ui.Label(UIFactory.Stretch("Label", rect), text, 17, false, UIStyle.Ink);
            var button = rect.gameObject.AddComponent<IconButton>();
            button.Init(background, null, label, tip);
            button.SetNormalColors(UIStyle.Hover, UIStyle.Ink); // 꺼져 있어도 누를 수 있는 칸으로 보이게
            return button;
        }

        IconButton TextButton(RectTransform rect, string text, Action clicked, int size = 18, bool bold = false)
        {
            var background = ui.RoundedImage(rect, Color.clear, 12f);
            var label = ui.Label(UIFactory.Stretch("Label", rect), text, size, bold, UIStyle.Ink);
            var button = rect.gameObject.AddComponent<IconButton>();
            button.Init(background, null, label, text);
            button.Clicked += clicked;
            return button;
        }

        void BuildDrawer(Transform canvas)
        {
            // 높이는 오른쪽 아래 보기 버튼(아래에서 380px까지)과 겹치지 않게 잡습니다.
            _drawer = UIFactory.Rect("DecorateDrawer", canvas, new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-24f, -112f), new Vector2(320f, 576f));
            ui.RoundedImage(_drawer, UIStyle.Panel, 20f);
            _builtinTab = TextButton(UIFactory.Rect("BuiltinTab", _drawer, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(12f, -12f), new Vector2(144f, 44f)), "장식", () => SetDrawerTab(false));
            _scanTab = TextButton(UIFactory.Rect("ScanTab", _drawer, new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-12f, -12f), new Vector2(144f, 44f)), "스캔", () => SetDrawerTab(true));
            _drawerMessage = ui.Label(UIFactory.Rect("Message", _drawer, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 6f), new Vector2(300f, 40f)), "", 18, false, UIStyle.Quiet);

            // 기본 장식의 분류 탭 (머리 / 몸·꼬리 / 날개 / 손)
            float tabWidth = (296f - (Categories.Length - 1) * 4f) / Categories.Length;
            for (int i = 0; i < Categories.Length; i++)
            {
                int index = i;
                var tab = TextButton(UIFactory.Rect("Category_" + Categories[i].label, _drawer, new Vector2(0f, 1f), new Vector2(0f, 1f),
                    new Vector2(12f + i * (tabWidth + 4f), -62f), new Vector2(tabWidth, 40f)), Categories[i].label, () => SetCategory(index));
                tab.SetNormalColors(UIStyle.Hover, UIStyle.Ink);
                _categoryButtons.Add(tab);
            }

            var viewport = _drawerViewport = UIFactory.Stretch("Viewport", _drawer);
            viewport.offsetMin = new Vector2(12f, 48f);
            viewport.offsetMax = new Vector2(-12f, -112f);
            viewport.gameObject.AddComponent<Image>().color = Color.clear;
            viewport.gameObject.AddComponent<RectMask2D>();
            _drawerContent = UIFactory.Rect("Content", viewport, new Vector2(0f, 1f), new Vector2(0f, 1f), Vector2.zero, new Vector2(296f, 0f));
            var scroll = _drawer.gameObject.AddComponent<ScrollRect>();
            scroll.viewport = viewport;
            scroll.content = _drawerContent;
            scroll.horizontal = false;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.scrollSensitivity = 32f;
        }

        void SetDrawerTab(bool scan)
        {
            _scanTabOpen = scan;
            RebuildDrawer();
            _drawerContent.anchoredPosition = Vector2.zero;
        }

        void SetCategory(int index)
        {
            _category = index;
            RebuildDrawer();
            _drawerContent.anchoredPosition = Vector2.zero;
        }

        static int CategoryOf(AccessoryDatabase.Definition definition)
        {
            for (int i = 0; i < Categories.Length; i++)
                if (Array.IndexOf(Categories[i].categories, definition.category) >= 0) return i;
            return 1; // 분류가 없으면 몸 탭
        }

        static Vector2 GridPosition(int index) => new(4f + index % 3 * GridPitchX, -index / 3 * GridPitchY);

        /// <summary>체형 모드에서 꾸미기 서랍 자리에 보이는 패널. 누르면 바로 캐릭터에 반영됩니다.</summary>
        void BuildBodyPanel(Transform canvas)
        {
            const float pad = 12f, row = 64f, title = 56f;
            _bodyPanel = UIFactory.Rect("BodyPanel", canvas, new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-24f, -112f),
                new Vector2(320f, pad + title + (BodyPresets.Length + 1) * row + pad));
            ui.RoundedImage(_bodyPanel, UIStyle.Panel, 20f);
            ui.Label(UIFactory.Rect("Title", _bodyPanel, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(24f, -pad), new Vector2(272f, 44f)),
                "체형 고르기", 22, true, UIStyle.Ink, TextAnchor.MiddleLeft);
            for (int i = 0; i < BodyPresets.Length; i++)
            {
                var (label, build) = BodyPresets[i];
                var rect = UIFactory.Rect(label, _bodyPanel, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(pad, -pad - title - i * row), new Vector2(296f, 56f));
                var background = ui.RoundedImage(rect, Color.clear, 12f);
                var text = ui.Label(UIFactory.Rect("Name", rect, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(20f, 0f), new Vector2(256f, 40f)), label, 20, false, UIStyle.Ink, TextAnchor.MiddleLeft);
                var button = rect.gameObject.AddComponent<IconButton>();
                button.Init(background, null, text, label);
                button.Clicked += () => { if (_body != null) _body.SetBuild(build); };
                _bodyButtons.Add((build, button));
            }

            // 체형을 고른 뒤 다음 단계로
            var next = UIFactory.Rect("Next", _bodyPanel, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(pad, -pad - title - BodyPresets.Length * row - 8f), new Vector2(296f, 56f));
            var nextButton = TextButton(next, "다음: 색칠하기 ›", () => SetMode(Mode.Paint));
            nextButton.SetNormalColors(UIStyle.Accent, Color.white);
            RefreshBody();
        }

        void RebuildDrawer()
        {
            if (_drawerContent == null) return;
            foreach (Transform child in _drawerContent)
            {
                child.gameObject.SetActive(false);
                Destroy(child.gameObject);
            }
            _drawerButtons.Clear();
            _builtinRows.Clear();
            _scanRows.Clear();
            _builtinTab.SetSelected(!_scanTabOpen);
            _scanTab.SetSelected(_scanTabOpen);
            for (int i = 0; i < _categoryButtons.Count; i++)
            {
                _categoryButtons[i].gameObject.SetActive(!_scanTabOpen);
                _categoryButtons[i].SetSelected(i == _category);
            }
            // 스캔 탭에는 분류 탭이 없어 목록을 위로 올립니다.
            _drawerViewport.offsetMax = new Vector2(-12f, _scanTabOpen ? -68f : -112f);

            int index = 0;
            if (_scanTabOpen)
            {
                if (_scans != null)
                    foreach (var item in _scans.Items)
                    {
                        var scan = item;
                        var rect = UIFactory.Rect(scan.ItemId, _drawerContent, new Vector2(0f, 1f), new Vector2(0f, 1f),
                            new Vector2(8f + index % 3 * 96f, -index / 3 * 124f), new Vector2(88f, 116f));
                        var background = ui.RoundedImage(rect, UIStyle.Hover, 12f);
                        var thumbRect = UIFactory.Rect("Thumbnail", rect, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -4f), new Vector2(64f, 64f));
                        if (scan.Thumb != null)
                        {
                            var image = thumbRect.gameObject.AddComponent<RawImage>();
                            image.texture = scan.Thumb;
                            image.raycastTarget = false;
                        }
                        else
                        {
                            ui.Label(thumbRect, string.IsNullOrEmpty(scan.Name) ? "?" : scan.Name.Substring(0, 1), 32, true, UIStyle.Ink);
                        }
                        var label = ui.Label(UIFactory.Rect("Name", rect, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 26f), new Vector2(80f, 22f)), scan.Name, 16, false, UIStyle.Ink);
                        label.horizontalOverflow = HorizontalWrapMode.Wrap;
                        label.verticalOverflow = VerticalWrapMode.Truncate;
                        // 스캔 장식은 모두 같은 가격 (AccessoryDatabase.ScanPrice)
                        var coin = UIFactory.IconImage(UIFactory.Rect("Coin", rect, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(-15f, 5f), new Vector2(18f, 18f)), icons.coin, Color.white);
                        coin.raycastTarget = false;
                        var price = ui.Label(UIFactory.Rect("Price", rect, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(20f, 3f), new Vector2(48f, 22f)),
                            AccessoryDatabase.ScanPrice.ToString(), 17, true, UIStyle.Ink, TextAnchor.MiddleLeft);
                        price.raycastTarget = false;
                        var button = rect.gameObject.AddComponent<IconButton>();
                        button.Init(background, null, label, $"{scan.Name} · 코인 {AccessoryDatabase.ScanPrice}개");
                        button.Clicked += () =>
                        {
                            if (_decorate == null || _rig == null) return;
                            if (!_rig.IsWorn(scan.ItemId) && _rig.Coins < AccessoryDatabase.ScanPrice)
                            {
                                ShowToast($"코인이 {AccessoryDatabase.ScanPrice - _rig.Coins}개 모자라요");
                                return;
                            }
                            bool wasWorn = _rig.IsWorn(scan.ItemId);
                            _decorate.ToggleScan(scan.ItemId, scan.File, scan.Name, scan.Template);
                            if (wasWorn && !_rig.IsWorn(scan.ItemId))
                                ShowToast($"{scan.Name} 장식을 뺐어요 (코인 +{AccessoryDatabase.ScanPrice})");
                        };
                        _drawerButtons.Add(button);
                        _scanRows.Add((scan.ItemId, button, price, coin));
                        index++;
                    }
                _drawerContent.sizeDelta = new Vector2(296f, Mathf.CeilToInt(index / 3f) * 124f);
            }
            else
            {
                // 썸네일 3열 격자: 썸네일 · 이름 · 코인 가격 (달고 있으면 "착용 중")
                if (_rig != null && _rig.Database != null)
                    foreach (var definition in _rig.Database.Items)
                    {
                        if (definition == null || CategoryOf(definition) != _category) continue;
                        var entry = definition;
                        var rect = UIFactory.Rect(entry.itemId, _drawerContent, new Vector2(0f, 1f), new Vector2(0f, 1f), GridPosition(index), new Vector2(GridCellWidth, GridCellHeight));
                        var background = ui.RoundedImage(rect, Color.clear, 12f);
                        // 썸네일(AccessoryImporter가 렌더한 컬러 이미지)은 색을 입히지 않고 그대로 보여 줍니다.
                        var icon = UIFactory.IconImage(UIFactory.Rect("Icon", rect, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -3f), new Vector2(50f, 50f)), entry.icon, Color.white);
                        icon.raycastTarget = false;
                        icon.enabled = entry.icon != null;
                        var label = ui.Label(UIFactory.Rect("Name", rect, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 25f), new Vector2(GridCellWidth - 4f, 20f)), entry.displayName, 15, false, UIStyle.Ink);
                        label.horizontalOverflow = HorizontalWrapMode.Overflow;
                        var coin = UIFactory.IconImage(UIFactory.Rect("Coin", rect, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(-15f, 5f), new Vector2(18f, 18f)), icons.coin, Color.white);
                        coin.raycastTarget = false;
                        var price = ui.Label(UIFactory.Rect("Price", rect, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 3f), new Vector2(GridCellWidth - 4f, 22f)),
                            entry.price.ToString(), 17, true, UIStyle.Ink);
                        price.raycastTarget = false;
                        var button = rect.gameObject.AddComponent<IconButton>();
                        button.Init(background, null, label, $"{entry.displayName} · 코인 {entry.price}개");
                        button.Clicked += () =>
                        {
                            if (_decorate == null || _rig == null) return;
                            if (!_rig.IsWorn(entry.itemId) && !_rig.CanAfford(entry))
                            {
                                ShowToast($"코인이 {entry.price - _rig.Coins}개 모자라요");
                                return;
                            }
                            bool wasWorn = _rig.IsWorn(entry.itemId);
                            _decorate.ToggleBuiltin(entry);
                            if (wasWorn && !_rig.IsWorn(entry.itemId))
                                ShowToast($"{entry.displayName} 장식을 뺐어요 (코인 +{entry.price})");
                            // 꼬리·가방처럼 등 뒤에 다는 장식은 정면에서 안 보이므로, 달자마자 뒤쪽에서 비스듬히 보여 줍니다.
                            if (!wasWorn && _rig.IsWorn(entry.itemId) && entry.defaultPosition.z < BackAccessoryDepth && orbit != null)
                                orbit.ViewFrom(BackViewAngle);
                        };
                        _drawerButtons.Add(button);
                        _builtinRows.Add((entry, button, price, coin));
                        index++;
                    }
                _drawerContent.sizeDelta = new Vector2(296f, Mathf.CeilToInt(index / 3f) * GridPitchY);
            }
            RefreshDecorations();
        }

        void BuildSelectionBar(Transform canvas)
        {
            _selectionBar = UIFactory.Rect("SelectedAccessory", canvas, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 24f), new Vector2(872f, 202f));
            ui.RoundedImage(_selectionBar, UIStyle.Panel, 20f);
            ui.Label(UIFactory.Rect("AttachmentLabel", _selectionBar, Vector2.zero, new Vector2(0f, 0.5f),
                new Vector2(16f, 168f), new Vector2(130f, 36f)), "붙일 부위", 20, true, UIStyle.Ink, TextAnchor.MiddleLeft);
            (string label, string bone)[] bones = { ("머리", "Head"), ("몸통", "Chest"), ("허리", "Hips"),
                ("왼손", "Left_Hand_Socket"), ("오른손", "Right_Hand_Socket") };
            for (int i = 0; i < bones.Length; i++)
            {
                string boneName = bones[i].bone;
                var button = TextButton(UIFactory.Rect(bones[i].label, _selectionBar, Vector2.zero, new Vector2(0f, 0.5f),
                    new Vector2(150f + i * 142f, 168f), new Vector2(136f, 44f)), bones[i].label, () => _decorate.AttachSelected(boneName));
                _boneButtons.Add((boneName, button));
            }
            string[] modes = { "이동 (W)", "회전 (E)", "크기 (R)" };
            for (int i = 0; i < modes.Length; i++)
            {
                var mode = (AccessoryTransformMode)i;
                _transformButtons.Add(TextButton(UIFactory.Rect(modes[i], _selectionBar,
                    new Vector2(0f, 0f), new Vector2(0f, 0.5f), new Vector2(12f + i * 150f, 106f), new Vector2(144f, 44f)),
                    modes[i], () => _decorate.SetTransformMode(mode)));
            }
            ui.Label(UIFactory.Rect("TransformHint", _selectionBar, new Vector2(0f, 0f), new Vector2(0f, 0.5f),
                new Vector2(476f, 106f), new Vector2(384f, 36f)), "장식을 끌어서 옮기기 · 축으로 세밀하게", 20, false, UIStyle.Quiet, TextAnchor.MiddleLeft);
            RefreshTransformMode();
            (string label, Action clicked)[] actions =
            {
                ("← 돌리기", () => _decorate.RotateSelected(-1, 0)),
                ("돌리기 →", () => _decorate.RotateSelected(1, 0)),
                ("기울이기", () => _decorate.RotateSelected(0, 1)),
                ("작게", () => _decorate.ScaleSelected(-1)),
                ("크게", () => _decorate.ScaleSelected(1)),
                ("처음 자리", () => _decorate.ResetSelected()),
                ("빼기", () => _decorate.RemoveSelected()),
            };
            for (int i = 0; i < actions.Length; i++)
            {
                var button = TextButton(UIFactory.Rect(actions[i].label, _selectionBar, new Vector2(0f, 0f), new Vector2(0f, 0.5f), new Vector2(12f + i * 122f, 40f), new Vector2(116f, 56f)), actions[i].label, actions[i].clicked);
                if (i == 3) _smallerButton = button;
                if (i == 4) _biggerButton = button;
            }
        }

        void RefreshTransformMode()
        {
            for (int i = 0; i < _transformButtons.Count; i++)
                _transformButtons[i].SetSelected(_decorate != null && (int)_decorate.TransformMode == i);
        }

        bool CanDecorate => _decorate != null && _rig != null;
        bool CanShapeBody => _body != null && _body.Supported;

        void SetMode(Mode mode)
        {
            if (mode == Mode.Decorate && !CanDecorate || mode == Mode.Body && !CanShapeBody) mode = Mode.Paint;
            _mode = mode;
            _paintModeButton.SetSelected(_painting);
            _decorateModeButton.SetSelected(_decorating);
            _decorateModeButton.SetInteractable(CanDecorate);
            _bodyModeButton.SetSelected(_mode == Mode.Body);
            _bodyModeButton.SetInteractable(CanShapeBody);
            foreach (var (step, button) in _stepButtons)
            {
                button.SetSelected(step == _mode);
                button.SetInteractable(step == Mode.Paint || step == Mode.Decorate && CanDecorate || step == Mode.Body && CanShapeBody);
            }
            foreach (var button in toolButtons.Values) button.gameObject.SetActive(_painting);
            _toolDivider.gameObject.SetActive(_painting);
            _palette.gameObject.SetActive(_painting);
            _drawer.gameObject.SetActive(_decorating);
            _bodyPanel.gameObject.SetActive(_mode == Mode.Body);
            SetPaintingEnabled(_inputEnabled);
            RefreshTools();
            RefreshDecorations();
            RefreshBody();
        }

        void RefreshDecorations()
        {
            bool ready = _rig != null && _decorate != null;
            if (_coinText != null && _rig != null) _coinText.text = _rig.Coins.ToString();
            // 달고 있는 장식은 눌러서 선택할 수 있고, 같은 장식을 또 달 수는 없습니다.
            foreach (var (definition, button, price, coin) in _builtinRows)
            {
                bool worn = ready && _rig.IsWorn(definition.itemId);
                bool affordable = ready && _rig.CanAfford(definition);
                button.SetSelected(worn);
                // 코인이 모자란 장식은 흐리게 두되 눌리게 해서 얼마나 모자란지 알려 줍니다.
                button.SetInteractable(ready && (worn || _rig.CanAdd(false)));
                price.text = worn ? "착용 중" : definition.price.ToString();
                // 가격은 코인 아이콘 오른쪽, "착용 중"은 가운데
                price.rectTransform.anchoredPosition = new Vector2(worn ? 0f : 20f, 3f);
                price.alignment = worn ? TextAnchor.MiddleCenter : TextAnchor.MiddleLeft;
                price.rectTransform.sizeDelta = new Vector2(worn ? GridCellWidth - 4f : 48f, 22f);
                price.color = worn ? Color.white : affordable ? UIStyle.Ink : UIStyle.Bad; // 착용 중 줄은 강조색 배경
                coin.enabled = !worn && icons.coin != null;
            }
            foreach (var (itemId, button, price, coin) in _scanRows)
            {
                bool worn = ready && _rig.IsWorn(itemId);
                bool affordable = ready && _rig.Coins >= AccessoryDatabase.ScanPrice;
                button.SetSelected(worn);
                button.SetInteractable(ready && (worn || _rig.CanAdd(true)));
                price.text = worn ? "착용 중" : AccessoryDatabase.ScanPrice.ToString();
                price.rectTransform.anchoredPosition = new Vector2(worn ? 0f : 20f, 3f);
                price.alignment = worn ? TextAnchor.MiddleCenter : TextAnchor.MiddleLeft;
                price.rectTransform.sizeDelta = new Vector2(worn ? 84f : 48f, 22f);
                price.color = worn ? Color.white : affordable ? UIStyle.Ink : UIStyle.Bad;
                coin.enabled = !worn && icons.coin != null;
            }
            if (_leftClickHint != null) _leftClickHint.text = _decorating ? "왼쪽: 고르기·옮기기" : "왼쪽: 칠하기";
            _drawerMessage.text = _rig != null && !_rig.CanAdd(false) ? "장식은 5개까지"
                : _scanTabOpen && _rig != null && !_rig.CanAdd(true) ? "스캔은 2개까지"
                : _scanTabOpen && (_scans == null || _scans.Items.Count == 0) ? "아직 스캔한 물건이 없어요" : "";
            var selected = _rig != null ? _rig.Selected : null;
            _selectionBar.gameObject.SetActive(_decorating && selected != null);
            _smallerButton.SetInteractable(selected != null && _rig.CanScale(selected, -1));
            _biggerButton.SetInteractable(selected != null && _rig.CanScale(selected, 1));
            foreach (var (bone, button) in _boneButtons)
            {
                button.SetSelected(selected != null && selected.Entry.bone == bone);
                button.SetInteractable(selected != null && _rig.CanAttachTo(selected, bone));
            }
        }

        void RefreshBody()
        {
            foreach (var (build, button) in _bodyButtons)
                button.SetSelected(_body != null && Mathf.Approximately(_body.Build, build));
        }

        void BuildViewControls(Transform canvas)
        {
            const float width = 248f;
            var hint = UIFactory.Rect("MouseHint", canvas, new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(-24f, 24f), new Vector2(width, 140f));
            ui.RoundedImage(hint, UIStyle.Panel, 20f);
            _leftClickHint = HintRow(hint, icons.mouseLeft, "왼쪽: 칠하기", 0);
            HintRow(hint, icons.mouseRight, "오른쪽: 돌리기", 1);
            HintRow(hint, icons.mouseWheel, "휠: 크게 보기", 2);

            float y = 24f + 140f + 12f;
            ViewButton(canvas, "ViewReset", icons.viewReset, "처음 보기 (Home)", "캐릭터를 정면으로 (Home)", y, width).Clicked += orbit.ResetView;
            y += 60f + 12f;
            ViewButton(canvas, "FaceView", icons.faceView, "얼굴 보기 (F)", "얼굴을 가까이 보며 칠해요 (F)", y, width).Clicked += orbit.FocusFace;
            y += 60f + 12f;
            BuildTurnButtons(canvas, y, width);
        }

        /// <summary>
        /// ◀ 앞 옆 뒤 ▶ 시점 버튼. 우클릭 드래그를 몰라도 캐릭터를 돌려 볼 수 있습니다.
        /// 화살표는 45°씩, 앞·옆·뒤는 그 방향으로 바로 갑니다(가까이 본 상태는 유지).
        /// </summary>
        void BuildTurnButtons(Transform canvas, float y, float width)
        {
            const float pad = 8f, gap = 4f, height = 60f;
            var row = UIFactory.Rect("TurnButtons", canvas, new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(-24f, y), new Vector2(width, height));
            ui.RoundedImage(row, UIStyle.Panel, 16f);
            float button = (width - 2f * pad - 4f * gap) / 5f;
            (Sprite icon, string text, string tip, Action clicked)[] items =
            {
                (icons.rotateLeft, null, "왼쪽으로 돌리기", () => orbit.Turn(-45f)),
                (null, "앞", "앞에서 보기", () => orbit.ViewFrom(0f)),
                (null, "옆", "옆에서 보기", () => orbit.ViewFrom(90f)),
                (null, "뒤", "뒤에서 보기", () => orbit.ViewFrom(180f)),
                (icons.rotateRight, null, "오른쪽으로 돌리기", () => orbit.Turn(45f)),
            };
            for (int i = 0; i < items.Length; i++)
            {
                var rt = UIFactory.Rect(items[i].tip, row, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(pad + i * (button + gap), 0f), new Vector2(button, height - 2f * pad));
                var bg = ui.RoundedImage(rt, Color.clear, 12f);
                var icon = items[i].icon != null
                    ? UIFactory.IconImage(UIFactory.Rect("Icon", rt, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(28f, 28f)), items[i].icon, UIStyle.Ink)
                    : null;
                var label = items[i].text != null ? ui.Label(UIFactory.Stretch("Label", rt), items[i].text, 20, false, UIStyle.Ink) : null;
                var b = rt.gameObject.AddComponent<IconButton>();
                b.Init(bg, icon, label, items[i].tip);
                b.Clicked += items[i].clicked;
            }
        }

        /// <summary>
        /// 위 가운데 단계 표시 ① 체형 › ② 색칠 › ③ 꾸미기 › ④ 완료. 몸 모양을 먼저 정해야 칠할 때 완성된 모습을 보며 칠할 수 있어서 체형이 먼저입니다. 지금 단계를 강조하고, 눌러서 그 단계로 갈 수 있습니다.
        /// 왼쪽 막대의 모드 버튼과 같은 동작입니다.
        /// </summary>
        void BuildSteps(Transform canvas)
        {
            const float pad = 6f, chip = 112f, arrow = 22f, height = 52f;
            (string text, Mode? mode)[] steps = { ("① 체형", Mode.Body), ("② 색칠", Mode.Paint), ("③ 꾸미기", Mode.Decorate), ("④ 완료", null) };
            float width = 2f * pad + steps.Length * chip + (steps.Length - 1) * arrow;
            var bar = UIFactory.Rect("Steps", canvas, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -24f), new Vector2(width, height));
            ui.RoundedImage(bar, UIStyle.Panel, 18f);
            float x = pad;
            for (int i = 0; i < steps.Length; i++)
            {
                if (i > 0)
                {
                    ui.Label(UIFactory.Rect("Arrow", bar, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(x, 0f), new Vector2(arrow, height)),
                        "›", 24, false, UIStyle.Quiet).raycastTarget = false;
                    x += arrow;
                }
                var mode = steps[i].mode;
                var button = TextButton(UIFactory.Rect(steps[i].text, bar, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(x, 0f), new Vector2(chip, height - 2f * pad)),
                    steps[i].text, mode.HasValue ? () => SetMode(mode.Value) : OpenDialog);
                if (mode.HasValue) _stepButtons.Add((mode.Value, button));
                x += chip;
            }
        }

        void BuildGuide(Transform canvas)
        {
            _guide = UIFactory.Stretch("Guide", canvas);
            _guide.gameObject.AddComponent<Image>().color = UIStyle.Dim; // 뒤의 캐릭터·버튼이 눌리지 않게 막습니다
            _guide.gameObject.AddComponent<GuideCatcher>().Pressed += HideGuide;

            var card = UIFactory.Rect("Card", _guide, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(560f, 400f));
            ui.RoundedImage(card, Color.white, 24f).raycastTarget = false;
            ui.Label(UIFactory.Rect("Title", card, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -28f), new Vector2(480f, 44f)),
                "마우스로 이렇게 해요", 32, true, UIStyle.Ink).raycastTarget = false;
            (Sprite icon, string text)[] rows =
            {
                (icons.mouseLeft, "왼쪽 버튼: 칠하기"),
                (icons.mouseRight, "오른쪽 버튼 끌기: 돌리기"),
                (icons.mouseWheel, "휠: 크게 보기"),
            };
            for (int i = 0; i < rows.Length; i++)
            {
                float y = -100f - i * 72f;
                UIFactory.IconImage(UIFactory.Rect("Icon", card, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(96f, y), new Vector2(52f, 52f)), rows[i].icon, UIStyle.Accent).raycastTarget = false;
                ui.Label(UIFactory.Rect("Text", card, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(172f, y), new Vector2(340f, 52f)),
                    rows[i].text, 28, false, UIStyle.Ink, TextAnchor.MiddleLeft).raycastTarget = false;
            }
            ui.Label(UIFactory.Rect("Start", card, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 28f), new Vector2(480f, 36f)),
                "아무 곳이나 누르면 시작해요", 22, true, UIStyle.Accent).raycastTarget = false;
            _guide.gameObject.SetActive(false);
        }

        /// <summary>안내 화면 어디를 눌러도(왼쪽·오른쪽 버튼 모두) 닫히게 합니다.</summary>
        sealed class GuideCatcher : MonoBehaviour, IPointerDownHandler
        {
            public event Action Pressed;
            public void OnPointerDown(PointerEventData eventData) => Pressed?.Invoke();
        }

        IconButton ViewButton(Transform canvas, string name, Sprite sprite, string text, string tip, float y, float width)
        {
            var rect = UIFactory.Rect(name, canvas, new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(-24f, y), new Vector2(width, 60f));
            ui.RoundedImage(rect, UIStyle.Panel, 16f);
            var bg = ui.RoundedImage(UIFactory.Stretch("Background", rect), Color.clear, 16f);
            var icon = UIFactory.IconImage(UIFactory.Rect("Icon", rect, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(20f, 0f), new Vector2(30f, 30f)), sprite, UIStyle.Ink);
            var label = ui.Label(UIFactory.Rect("Label", rect, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(62f, 0f), new Vector2(170f, 32f)),
                text, 20, false, UIStyle.Ink, TextAnchor.MiddleLeft);
            var button = bg.gameObject.AddComponent<IconButton>();
            button.Init(bg, icon, label, tip);
            return button;
        }

        Text HintRow(RectTransform panel, Sprite sprite, string text, int row)
        {
            float y = -16f - row * 38f;
            UIFactory.IconImage(UIFactory.Rect("Icon", panel, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(20f, y), new Vector2(30f, 30f)), sprite, UIStyle.Quiet);
            return ui.Label(UIFactory.Rect("Text", panel, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(62f, y), new Vector2(170f, 30f)),
                text, 20, false, UIStyle.Ink, TextAnchor.MiddleLeft);
        }

        // ───────────────────────── 상태 반영 ─────────────────────────

        void RefreshTools()
        {
            foreach (var pair in toolButtons)
                pair.Value.SetSelected(pair.Key == tools.Tool);

            bool sized = tools.Tool is PaintTool.Brush or PaintTool.Eraser;
            _sizeGroup.alpha = sized ? 1f : UIStyle.DisabledAlpha;
            _sizeGroup.interactable = sized;
            _sizeGroup.blocksRaycasts = sized;
            _strokeOptionsGroup.alpha = _sizeGroup.alpha;
            _strokeOptionsGroup.interactable = sized;
            _strokeOptionsGroup.blocksRaycasts = sized;
            _sizeSlider.SetValueWithoutNotify(tools.Size01);
            _stabilizeButton.SetSelected(tools.Stabilize);
            _insideLinesButton.SetSelected(tools.InsideLines);
            // 미리보기 원: 막대 위치에 따라 6~44px, 지우개는 회색. 흰색도 보이도록 테두리 원을 2px 크게 깝니다.
            float diameter = Mathf.Lerp(6f, 44f, tools.Size01);
            _sizePreview.rectTransform.sizeDelta = new Vector2(diameter, diameter);
            _sizePreviewRing.rectTransform.sizeDelta = new Vector2(diameter + 4f, diameter + 4f);
            _sizePreview.color = tools.Tool == PaintTool.Eraser ? UIStyle.Quiet : tools.Color;

            currentColor.color = tools.Color;
            foreach (var (color, outline) in swatches)
                outline.enabled = SameColor(color, tools.Color);
        }

        void RefreshHistory()
        {
            undoButton.SetInteractable(_inputEnabled && (_decorating ? _decorate != null && _decorate.CanUndo : _painting && controller.CanUndo));
            redoButton.SetInteractable(_inputEnabled && (_decorating ? _decorate != null && _decorate.CanRedo : _painting && controller.CanRedo));
        }

        static bool SameColor(Color a, Color b) =>
            Mathf.Abs(a.r - b.r) < 0.002f && Mathf.Abs(a.g - b.g) < 0.002f && Mathf.Abs(a.b - b.b) < 0.002f;

        // ───────────────────────── 완료 흐름 ─────────────────────────

        void OpenDialog()
        {
            SetPaintingEnabled(false);
            CharacterSnapshot.Capture(Camera.main, character, headlight, 180f, frontPreview);
            CharacterSnapshot.Capture(Camera.main, character, headlight, 0f, backPreview);
            // 예산이 줄어(관제의 코인 초기화 등) 달린 장식 값이 넘으면 서버가 넘는 장식을 뺍니다 (규약 "코인").
            dialog.Open(_rig != null && _rig.TotalPrice > _rig.Budget ? "코인을 넘은 장식은 빠져요" : null);
        }

        void OnSubmit()
        {
            if (SubmitRequested == null)
            {
                dialog.ShowFailure("업로드는 아직 연결되지 않았어요.");
                return;
            }
            dialog.ShowSending();
            SubmitRequested.Invoke(dialog);
        }

        void SetPaintingEnabled(bool value)
        {
            _inputEnabled = value;
            controller.InputEnabled = value && _painting;
            tools.ShortcutsEnabled = value && _painting;
            if (_decorate != null) _decorate.InputEnabled = value && _decorating;
            orbit.enabled = value;
            RefreshHistory();
        }
    }
}
