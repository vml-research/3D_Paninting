using UnityEngine;

namespace Wonju.PaintApp
{
    /// <summary>
    /// 손떨림 보정("줄로 끄는 붓"). 칠하는 점이 마우스에 보이지 않는 줄로 매달려 끌려갑니다. 마우스가 줄 길이 안에서
    /// 흔들리면 칠하는 점은 움직이지 않고, 줄이 팽팽해진 만큼만 마우스 쪽으로 따라가서 선이 매끈해집니다.
    /// 프레임 속도와 상관없이 같은 선이 나옵니다.
    /// </summary>
    public static class BrushStabilizer
    {
        /// <summary>줄 길이 = 화면 높이 × 이 값 (1080p에서 약 16px). 해상도가 달라도 손에 느껴지는 길이가 같습니다.</summary>
        public const float StringFraction = 0.015f;

        public static float StringLength(float screenHeight) => Mathf.Max(1f, screenHeight * StringFraction);

        /// <summary>마우스(pointer)가 줄 길이(length)보다 멀어진 만큼만 칠하는 점(brush)을 끌어당긴 새 위치.</summary>
        public static Vector2 Follow(Vector2 brush, Vector2 pointer, float length)
        {
            var delta = pointer - brush;
            float distance = delta.magnitude;
            if (distance <= length) return brush;
            return brush + delta * ((distance - length) / distance);
        }
    }
}
