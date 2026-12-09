using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;

namespace Wonju.PaintApp.UI
{
    /// <summary>
    /// 색칠 앱 화면을 코드로 만들고 PaintTools·PaintController와 연결합니다.
    /// 배치(1920×1080 기준): 왼쪽 도구 막대, 아래 24색 팔레트, 오른쪽 위 연결 상태와 완료, 오른쪽 아래 얼굴 보기·처음 보기와 마우스 안내.
    /// </summary>
    public class PaintUI : MonoBehaviour
    {
        [Serializable]
        public struct Icons
        {
            public Sprite brush, eraser, fill, picker, undo, redo, viewReset, faceView, done, wifi, wifiOff, mouseLeft, mouseRight, mouseWheel;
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

        /// <summary>왼쪽 막대 맨 위의 모드. 색칠은 도구·팔레트, 꾸미기는 장식 서랍, 체형은 체형 패널을 보여 줍니다.</summary>
        enum Mode { Paint, Decorate, Body }

        [Header("에셋")]
        [SerializeField] Font regularFont;
        [SerializeField] Font semiBoldFont;
        [SerializeField] Sprite roundSprite;
        [SerializeField] Sprite roundOutlineSprite;
        [SerializeField] Sprite circleSprite;
        [SerializeField] Icons icons;

        UIFactory ui;
        Text studentLabel;
        Image statusIcon;
        Text statusText;
        IconButton doneButton;
        readonly Dictionary<PaintTool, IconButton> toolButtons = new();
        Slider _sizeSlider;
        CanvasGroup _sizeGroup;
        IconButton _stabilizeButton;
        Image _sizePreview, _sizePreviewRing;
        IconButton undoButton, redoButton;
        Image currentColor;
        readonly List<(Color color, Image outline)> swatches = new();
        SubmitDialog dialog;
        RenderTexture frontPreview, backPreview;
        RectTransform toast;
        Text toastText;
        float toastHideAt;
        RectTransform _palette, _drawer, _drawerContent, _selectionBar, _toolDivider, _bodyPanel;
        IconButton _paintModeButton, _decorateModeButton, _bodyModeButton, _builtinTab, _scanTab, _smallerButton, _biggerButton;
        Text _drawerMessage;
        readonly List<IconButton> _drawerButtons = new();
        readonly List<(float build, IconButton button)> _bodyButtons = new();
        readonly List<IconButton> _transformButtons = new();
        readonly List<(string bone, IconButton button)> _boneButtons = new();
        Mode _mode;
        bool _scanTabOpen;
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

            frontPreview = new RenderTexture(488, 540, 24) { name = "SubmitPreviewFront", antiAliasing = 4 };
            backPreview = new RenderTexture(488, 540, 24) { name = "SubmitPreviewBack", antiAliasing = 4 };
            dialog = SubmitDialog.Create(canvas, ui, frontPreview, backPreview);
            dialog.Submitted += OnSubmit;
            dialog.Closed += () => SetPaintingEnabled(true);

            toast = UIFactory.Rect("Toast", canvas, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -24f), new Vector2(320f, 56f));
            ui.RoundedImage(toast, UIStyle.TooltipBg, 16f).raycastTarget = false;
            toastText = ui.Label(UIFactory.Stretch("Text", toast), "", 22, true, Color.white);
            toast.gameObject.SetActive(false);

            Tooltip.Create(canvas, ui);

            SetStudent(null);
            SetConnection(null);
            SetMode(Mode.Paint);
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
        public void SetStudent(string studentId) =>
            studentLabel.text = string.IsNullOrEmpty(studentId) ? "색칠하기" : $"학생 {studentId} · 색칠하기";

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
            if (dialog.IsOpen) dialog.Close();
            dialog.ClearNickName();
            SetMode(Mode.Paint);
            ShowToast("새 회차를 시작했어요");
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
            _paintModeButton = TextButton(UIFactory.Rect("PaintMode", bar, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, y), new Vector2(inner, 44f)), "색칠", () => SetMode(Mode.Paint));
            y -= 52f;
            _decorateModeButton = TextButton(UIFactory.Rect("DecorateMode", bar, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, y), new Vector2(inner, 44f)), "꾸미기", () => SetMode(Mode.Decorate));
            y -= 52f;
            _bodyModeButton = TextButton(UIFactory.Rect("BodyMode", bar, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, y), new Vector2(inner, 44f)), "체형", () => SetMode(Mode.Body));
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
            const float swatch = 44f, gap = 8f, pad = 12f, current = 72f, sizeSection = 236f;
            float swatchesEnd = pad + current + 16f + 12 * swatch + 11 * gap;
            float width = swatchesEnd + 18f + sizeSection + pad;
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

            // 손떨림 보정 켜기/끄기. 켜져 있으면 강조색 칸으로 보입니다.
            var stabilize = UIFactory.Rect("Stabilize", section, new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(0f, 2f), new Vector2(116f, 32f));
            var stabilizeBackground = ui.RoundedImage(stabilize, Color.clear, 10f);
            var stabilizeLabel = ui.Label(UIFactory.Stretch("Label", stabilize), "손떨림 보정", 16, false, UIStyle.Ink);
            _stabilizeButton = stabilize.gameObject.AddComponent<IconButton>();
            _stabilizeButton.Init(stabilizeBackground, null, stabilizeLabel, "켜면 붓이 마우스를 살짝 늦게 따라가서 선이 떨리지 않아요");
            _stabilizeButton.Clicked += () => tools.SetStabilize(!tools.Stabilize);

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

        IconButton TextButton(RectTransform rect, string text, Action clicked)
        {
            var background = ui.RoundedImage(rect, Color.clear, 12f);
            var label = ui.Label(UIFactory.Stretch("Label", rect), text, 18, false, UIStyle.Ink);
            var button = rect.gameObject.AddComponent<IconButton>();
            button.Init(background, null, label, text);
            button.Clicked += clicked;
            return button;
        }

        void BuildDrawer(Transform canvas)
        {
            _drawer = UIFactory.Rect("DecorateDrawer", canvas, new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-24f, -112f), new Vector2(320f, 640f));
            ui.RoundedImage(_drawer, UIStyle.Panel, 20f);
            _builtinTab = TextButton(UIFactory.Rect("BuiltinTab", _drawer, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(12f, -12f), new Vector2(144f, 44f)), "장식", () => SetDrawerTab(false));
            _scanTab = TextButton(UIFactory.Rect("ScanTab", _drawer, new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-12f, -12f), new Vector2(144f, 44f)), "스캔", () => SetDrawerTab(true));
            _drawerMessage = ui.Label(UIFactory.Rect("Message", _drawer, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 8f), new Vector2(300f, 44f)), "", 18, false, UIStyle.Quiet);

            var viewport = UIFactory.Stretch("Viewport", _drawer);
            viewport.offsetMin = new Vector2(12f, 60f);
            viewport.offsetMax = new Vector2(-12f, -68f);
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

        /// <summary>체형 모드에서 꾸미기 서랍 자리에 보이는 패널. 누르면 바로 캐릭터에 반영됩니다.</summary>
        void BuildBodyPanel(Transform canvas)
        {
            const float pad = 12f, row = 64f, title = 56f;
            _bodyPanel = UIFactory.Rect("BodyPanel", canvas, new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-24f, -112f),
                new Vector2(320f, pad + title + BodyPresets.Length * row + pad));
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
            _builtinTab.SetSelected(!_scanTabOpen);
            _scanTab.SetSelected(_scanTabOpen);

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
                        var thumbRect = UIFactory.Rect("Thumbnail", rect, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -4f), new Vector2(80f, 80f));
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
                        var label = ui.Label(UIFactory.Rect("Name", rect, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 4f), new Vector2(80f, 24f)), scan.Name, 16, false, UIStyle.Ink);
                        label.horizontalOverflow = HorizontalWrapMode.Wrap;
                        label.verticalOverflow = VerticalWrapMode.Truncate;
                        var button = rect.gameObject.AddComponent<IconButton>();
                        button.Init(background, null, label, scan.Name);
                        button.Clicked += () => { if (_decorate != null) _decorate.AddScan(scan.ItemId, scan.File, scan.Name, scan.Template); };
                        _drawerButtons.Add(button);
                        index++;
                    }
                _drawerContent.sizeDelta = new Vector2(296f, Mathf.CeilToInt(index / 3f) * 124f);
            }
            else
            {
                if (_rig != null && _rig.Database != null)
                    foreach (var definition in _rig.Database.Items)
                    {
                        if (definition == null) continue;
                        var entry = definition;
                        var rect = UIFactory.Rect(entry.itemId, _drawerContent, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, -index * 64f), new Vector2(296f, 56f));
                        var background = ui.RoundedImage(rect, Color.clear, 12f);
                        var icon = UIFactory.IconImage(UIFactory.Rect("Icon", rect, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(12f, 0f), new Vector2(40f, 40f)), entry.icon, UIStyle.Ink);
                        var label = ui.Label(UIFactory.Rect("Name", rect, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(64f, 0f), new Vector2(220f, 40f)), entry.displayName, 20, false, UIStyle.Ink, TextAnchor.MiddleLeft);
                        var button = rect.gameObject.AddComponent<IconButton>();
                        button.Init(background, icon, label, entry.displayName);
                        button.Clicked += () => { if (_decorate != null) _decorate.AddBuiltin(entry); };
                        _drawerButtons.Add(button);
                        index++;
                    }
                _drawerContent.sizeDelta = new Vector2(296f, index * 64f);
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
                new Vector2(476f, 106f), new Vector2(384f, 36f)), "축을 끌어 조절 · Esc 취소", 20, false, UIStyle.Quiet, TextAnchor.MiddleLeft);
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
            bool canAdd = _rig != null && _decorate != null && _rig.CanAdd(_scanTabOpen);
            foreach (var button in _drawerButtons) button.SetInteractable(canAdd);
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
            HintRow(hint, icons.mouseLeft, "왼쪽: 칠하기", 0);
            HintRow(hint, icons.mouseRight, "오른쪽: 돌리기", 1);
            HintRow(hint, icons.mouseWheel, "휠: 크게 보기", 2);

            float y = 24f + 140f + 12f;
            ViewButton(canvas, "ViewReset", icons.viewReset, "처음 보기 (Home)", "캐릭터를 정면으로 (Home)", y, width).Clicked += orbit.ResetView;
            y += 60f + 12f;
            ViewButton(canvas, "FaceView", icons.faceView, "얼굴 보기 (F)", "얼굴을 가까이 보며 칠해요 (F)", y, width).Clicked += orbit.FocusFace;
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

        void HintRow(RectTransform panel, Sprite sprite, string text, int row)
        {
            float y = -16f - row * 38f;
            UIFactory.IconImage(UIFactory.Rect("Icon", panel, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(20f, y), new Vector2(30f, 30f)), sprite, UIStyle.Quiet);
            ui.Label(UIFactory.Rect("Text", panel, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(62f, y), new Vector2(170f, 30f)),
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
            _sizeSlider.SetValueWithoutNotify(tools.Size01);
            _stabilizeButton.SetSelected(tools.Stabilize);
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
            dialog.Open();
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
