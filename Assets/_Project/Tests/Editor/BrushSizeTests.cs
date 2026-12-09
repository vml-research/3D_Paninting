using NUnit.Framework;
using UnityEngine;
using Wonju.PaintApp;

namespace Wonju.Tests
{
    /// <summary>붓 크기 막대(로그 눈금)와 반지름 변환.</summary>
    public class BrushSizeTests
    {
        [TestCase(0f, PaintTools.MinRadius)]
        [TestCase(1f, PaintTools.MaxRadius)]
        [TestCase(-0.5f, PaintTools.MinRadius)]
        [TestCase(2f, PaintTools.MaxRadius)]
        public void SliderEndsMapToRange(float t, float expected)
        {
            Assert.AreEqual(expected, PaintTools.SliderToRadius(t), 1e-6f);
        }

        [TestCase(0.004f)]
        [TestCase(0.01f)]
        [TestCase(0.03f)]
        [TestCase(0.08f)]
        public void SliderRoundTrip(float radius)
        {
            Assert.AreEqual(radius, PaintTools.SliderToRadius(PaintTools.RadiusToSlider(radius)), 1e-5f);
        }

        [Test]
        public void SmallSizesGetMoreOfTheSlider()
        {
            // 로그 눈금: 1cm 이하(작은 곳 칠하기)가 막대의 거의 1/3을 차지해야 세밀하게 고를 수 있습니다.
            Assert.That(PaintTools.RadiusToSlider(0.01f), Is.GreaterThan(0.25f));
        }

        [Test]
        public void PresetsAreInsideRangeAndIncreasing()
        {
            float previous = 0f;
            foreach (var preset in PaintTools.Presets)
            {
                Assert.That(preset, Is.InRange(PaintTools.MinRadius, PaintTools.MaxRadius));
                Assert.That(preset, Is.GreaterThan(previous));
                previous = preset;
            }
        }

        [Test]
        public void SetRadiusClampsAndNotifies()
        {
            var go = new GameObject("Tools");
            try
            {
                var tools = go.AddComponent<PaintTools>();
                int changes = 0;
                tools.Changed += () => changes++;
                tools.SetRadius(1f);
                Assert.AreEqual(PaintTools.MaxRadius, tools.Radius, 1e-6f);
                tools.SetRadius(1f); // 같은 값이면 알리지 않음
                tools.SetSize01(0f);
                Assert.AreEqual(PaintTools.MinRadius, tools.Radius, 1e-6f);
                Assert.AreEqual(2, changes);
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }
    }
}
