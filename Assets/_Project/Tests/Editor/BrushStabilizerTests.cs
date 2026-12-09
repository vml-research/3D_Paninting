using NUnit.Framework;
using UnityEngine;
using Wonju.PaintApp;

namespace Wonju.Tests
{
    /// <summary>손떨림 보정(줄로 끄는 붓).</summary>
    public class BrushStabilizerTests
    {
        [Test]
        public void StaysPutWhileInsideString()
        {
            var brush = new Vector2(100f, 100f);
            Assert.AreEqual(brush, BrushStabilizer.Follow(brush, new Vector2(110f, 95f), 16f));
        }

        [Test]
        public void FollowsUntilStringIsTaut()
        {
            var next = BrushStabilizer.Follow(Vector2.zero, new Vector2(50f, 0f), 16f);
            Assert.AreEqual(34f, next.x, 1e-4f);
            Assert.AreEqual(0f, next.y, 1e-4f);
        }

        [Test]
        public void SmoothsJitterAlongAStraightLine()
        {
            // 오른쪽으로 곧게 가면서 위아래로 ±6px 떨리는 손. 칠하는 점은 떨림이 훨씬 작아야 합니다.
            var brush = Vector2.zero;
            float maxOffset = 0f;
            for (int i = 1; i <= 200; i++)
            {
                var pointer = new Vector2(i * 3f, (i % 2 == 0 ? 6f : -6f));
                brush = BrushStabilizer.Follow(brush, pointer, 16f);
                if (i > 20) maxOffset = Mathf.Max(maxOffset, Mathf.Abs(brush.y));
            }
            Assert.Less(maxOffset, 2f);
            Assert.Greater(brush.x, 200f * 3f - 20f, "줄 길이 이상 뒤처지지 않음");
        }

        [Test]
        public void StringScalesWithScreenHeight()
        {
            Assert.AreEqual(2f * BrushStabilizer.StringLength(1080f), BrushStabilizer.StringLength(2160f), 1e-4f);
        }
    }
}
