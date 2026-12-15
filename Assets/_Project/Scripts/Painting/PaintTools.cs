using System;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Wonju.PaintApp
{
    public enum PaintTool
    {
        Brush,
        Eraser,
        Fill,
        Picker,
    }

    /// <summary>
    /// 현재 도구·색·붓 크기와 도구 단축키를 관리합니다. UI와 PaintController가 이 상태를 함께 봅니다.
    /// 단축키는 포토샵 관례를 따릅니다: B 붓, E 지우개, G 채우기, I 스포이드(Alt를 누르는 동안 임시),
    /// 1·2·3 크기 빠른 선택, [ ] 한 단계씩 작게·크게.
    /// </summary>
    public class PaintTools : MonoBehaviour
    {
        /// <summary>붓·지우개 반지름 범위(m). 눈·입처럼 작은 곳부터 몸통을 한 번에 칠할 크기까지.</summary>
        public const float MinRadius = 0.004f;
        public const float MaxRadius = 0.08f;
        /// <summary>[ ] 한 번에 바뀌는 배율.</summary>
        public const float StepFactor = 1.25f;
        /// <summary>1·2·3 키로 고르는 크기 (작게·보통·크게).</summary>
        public static readonly float[] Presets = { 0.01f, 0.03f, 0.06f };

        [SerializeField] PaintTool tool = PaintTool.Brush;
        [SerializeField] Color color = new(0.898f, 0.224f, 0.208f); // 팔레트의 빨강 #E53935
        [Tooltip("붓·지우개 반지름 (m)")]
        [Range(MinRadius, MaxRadius)]
        [SerializeField] float radius = 0.03f;
        [Tooltip("손떨림 보정 (BrushStabilizer). 붓·지우개 획에 씁니다.")]
        [SerializeField] bool stabilize = true;
        [Tooltip("선 안에만 칠하기. 붓·지우개 획이 시작한 부위(채우기 범위) 밖으로 나가지 않습니다.")]
        [SerializeField] bool insideLines;

        PaintTool beforePicker = PaintTool.Brush;
        bool altPicker;
        PaintTool defaultTool;
        Color defaultColor;
        float defaultRadius;
        bool defaultStabilize;
        bool defaultInsideLines;

        readonly InputAction brushKey = new("Brush", InputActionType.Button, "<Keyboard>/b");
        readonly InputAction eraserKey = new("Eraser", InputActionType.Button, "<Keyboard>/e");
        readonly InputAction fillKey = new("Fill", InputActionType.Button, "<Keyboard>/g");
        readonly InputAction pickerKey = new("Picker", InputActionType.Button, "<Keyboard>/i");
        readonly InputAction altKey = new("AltPicker", InputActionType.Button);
        readonly InputAction size1Key = new("Size1", InputActionType.Button, "<Keyboard>/1");
        readonly InputAction size2Key = new("Size2", InputActionType.Button, "<Keyboard>/2");
        readonly InputAction size3Key = new("Size3", InputActionType.Button, "<Keyboard>/3");
        readonly InputAction smallerKey = new("Smaller", InputActionType.Button, "<Keyboard>/leftBracket");
        readonly InputAction biggerKey = new("Bigger", InputActionType.Button, "<Keyboard>/rightBracket");

        /// <summary>도구·색·크기·손떨림 보정·선 안에만 칠하기 중 하나라도 바뀌면 호출됩니다.</summary>
        public event Action Changed;

        /// <summary>선택된 도구. Alt를 누르는 동안에는 Picker를 돌려줍니다.</summary>
        public PaintTool Tool => altPicker ? PaintTool.Picker : tool;
        public PaintTool SelectedTool => tool;
        public Color Color => color;
        public float Radius => radius;
        public bool Stabilize => stabilize;
        public bool InsideLines => insideLines;
        /// <summary>크기 막대 위치(0~1). 작은 크기를 세밀하게 고를 수 있도록 로그 눈금입니다.</summary>
        public float Size01 => RadiusToSlider(radius);
        public bool ShortcutsEnabled { get; set; } = true;

        public static float RadiusToSlider(float r) =>
            Mathf.Clamp01(Mathf.Log(Mathf.Clamp(r, MinRadius, MaxRadius) / MinRadius) / Mathf.Log(MaxRadius / MinRadius));

        public static float SliderToRadius(float t) =>
            MinRadius * Mathf.Pow(MaxRadius / MinRadius, Mathf.Clamp01(t));

        void Awake()
        {
            altKey.AddBinding("<Keyboard>/leftAlt");
            altKey.AddBinding("<Keyboard>/rightAlt");
            defaultTool = tool;
            defaultColor = color;
            defaultRadius = radius;
            defaultStabilize = stabilize;
            defaultInsideLines = insideLines;
        }

        /// <summary>회차 초기화: 시작할 때의 도구·색·크기·손떨림 보정·선 안에만 칠하기로 되돌립니다.</summary>
        public void ResetToDefaults()
        {
            tool = defaultTool;
            color = defaultColor;
            radius = defaultRadius;
            stabilize = defaultStabilize;
            insideLines = defaultInsideLines;
            beforePicker = PaintTool.Brush;
            Changed?.Invoke();
        }

        void OnEnable()
        {
            foreach (var a in Actions()) a.Enable();
        }

        void OnDisable()
        {
            foreach (var a in Actions()) a.Disable();
            SetAltPicker(false);
        }

        void Update()
        {
            if (!ShortcutsEnabled || IsCtrlHeld())
            {
                SetAltPicker(false);
                return;
            }
            if (brushKey.WasPressedThisFrame()) SelectTool(PaintTool.Brush);
            if (eraserKey.WasPressedThisFrame()) SelectTool(PaintTool.Eraser);
            if (fillKey.WasPressedThisFrame()) SelectTool(PaintTool.Fill);
            if (pickerKey.WasPressedThisFrame()) SelectTool(PaintTool.Picker);
            if (size1Key.WasPressedThisFrame()) SetRadius(Presets[0]);
            if (size2Key.WasPressedThisFrame()) SetRadius(Presets[1]);
            if (size3Key.WasPressedThisFrame()) SetRadius(Presets[2]);
            if (smallerKey.WasPressedThisFrame()) SetRadius(radius / StepFactor);
            if (biggerKey.WasPressedThisFrame()) SetRadius(radius * StepFactor);
            SetAltPicker(altKey.IsPressed());
        }

        public void SelectTool(PaintTool value)
        {
            if (value == PaintTool.Picker && tool != PaintTool.Picker)
                beforePicker = tool;
            if (tool == value) return;
            tool = value;
            Changed?.Invoke();
        }

        public void SetColor(Color value)
        {
            value.a = 1f;
            if (color == value) return;
            color = value;
            Changed?.Invoke();
        }

        /// <summary>붓·지우개 반지름(m). 범위를 벗어나면 잘라 씁니다.</summary>
        public void SetRadius(float value)
        {
            value = Mathf.Clamp(value, MinRadius, MaxRadius);
            if (Mathf.Approximately(radius, value)) return;
            radius = value;
            Changed?.Invoke();
        }

        public void SetStabilize(bool value)
        {
            if (stabilize == value) return;
            stabilize = value;
            Changed?.Invoke();
        }

        public void SetInsideLines(bool value)
        {
            if (insideLines == value) return;
            insideLines = value;
            Changed?.Invoke();
        }

        /// <summary>크기 막대 위치(0~1)로 반지름을 정합니다.</summary>
        public void SetSize01(float t) => SetRadius(SliderToRadius(t));

        /// <summary>스포이드로 색을 집은 뒤 호출합니다. 선택해서 쓰던 스포이드면 직전 도구로 돌아갑니다.</summary>
        public void FinishPicking(Color picked)
        {
            SetColor(picked);
            if (tool == PaintTool.Picker)
                SelectTool(beforePicker == PaintTool.Picker ? PaintTool.Brush : beforePicker);
        }

        void SetAltPicker(bool value)
        {
            if (altPicker == value) return;
            altPicker = value;
            Changed?.Invoke();
        }

        static bool IsCtrlHeld() => Keyboard.current != null && Keyboard.current.ctrlKey.isPressed;

        InputAction[] Actions() => new[]
        {
            brushKey, eraserKey, fillKey, pickerKey, altKey, size1Key, size2Key, size3Key, smallerKey, biggerKey,
        };
    }
}
