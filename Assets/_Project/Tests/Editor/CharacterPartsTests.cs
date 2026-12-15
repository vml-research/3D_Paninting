using System;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Wonju.CharacterShared;

namespace Wonju.Tests
{
    /// <summary>부위 마스크 규칙. 엉덩이(Pelvis)는 다리와 함께 하의로 채워져 사타구니만 다른 색이 되지 않아야 합니다.</summary>
    public class CharacterPartsTests
    {
        const string MaskPath = "Packages/com.wonju.character-shared/Runtime/Textures/Masks/PartMask.png";

        static CharacterPart[] AllParts() =>
            Enum.GetValues(typeof(CharacterPart)).Cast<CharacterPart>().ToArray();

        [TestCaseSource(nameof(AllParts))]
        public void EncodeDecodeRoundTrip(CharacterPart part)
        {
            Assert.AreEqual(part, CharacterParts.Decode(CharacterParts.Encode(part)));
        }

        [Test]
        public void EveryPartFitsInOneByte()
        {
            Assert.That((int)CharacterParts.MaxPart * CharacterParts.MaskValueStep, Is.LessThanOrEqualTo(255));
            Assert.AreEqual(AllParts().Max(), CharacterParts.MaxPart);
        }

        [TestCase("Hips", CharacterPart.Pelvis)]
        [TestCase("Spine", CharacterPart.Torso)]
        [TestCase("Root", CharacterPart.Torso)]
        [TestCase("Left_UpperLeg", CharacterPart.LeftLeg)]
        [TestCase("Right_Foot", CharacterPart.RightFoot)]
        [TestCase("Neck", CharacterPart.Head)]
        public void BonesMapToParts(string bone, CharacterPart expected)
        {
            Assert.AreEqual(expected, CharacterParts.FromBoneName(bone));
        }

        [TestCase(CharacterPart.Pelvis)]
        [TestCase(CharacterPart.LeftLeg)]
        [TestCase(CharacterPart.RightLeg)]
        public void LowerBodyFillsTogether(CharacterPart clicked)
        {
            foreach (var part in new[] { CharacterPart.Pelvis, CharacterPart.LeftLeg, CharacterPart.RightLeg })
                Assert.IsTrue(CharacterParts.InFillGroup(clicked, part), $"{clicked} 채우기에 {part} 포함");
            foreach (var part in new[] { CharacterPart.Torso, CharacterPart.LeftFoot, CharacterPart.RightFoot })
                Assert.IsFalse(CharacterParts.InFillGroup(clicked, part), $"{clicked} 채우기에 {part} 제외");
        }

        [Test]
        public void TorsoFillDoesNotReachPelvis()
        {
            Assert.AreEqual(1 << (int)CharacterPart.Torso, CharacterParts.FillGroupBits(CharacterPart.Torso));
            Assert.AreEqual(0, CharacterParts.FillGroupBits(CharacterPart.None));
        }

        /// <summary>
        /// 채우기 셰이더가 경계를 계단 없이 그리려면, 묶음이 바뀌는 이웃 텍셀 쌍에서 G(건너편 부위)가 서로를 가리키고
        /// B(경계까지 거리)가 작아야 합니다. 대부분의 경계가 그런지 봅니다 (UV 이음새 쪽은 예외가 있음).
        /// </summary>
        [Test]
        public void BakedMaskStoresBoundaryDistance()
        {
            var mask = AssetDatabase.LoadAssetAtPath<Texture2D>(MaskPath);
            var px = mask.GetPixels32();
            int size = mask.width, boundaries = 0, good = 0;
            for (int y = 0; y < size; y++)
            for (int x = 0; x + 1 < size; x++)
            {
                Color32 a = px[y * size + x], b = px[y * size + x + 1];
                var pa = CharacterParts.Decode(a.r);
                var pb = CharacterParts.Decode(b.r);
                if (pa == CharacterPart.None || pb == CharacterPart.None || CharacterParts.InFillGroup(pa, pb)) continue;
                boundaries++;
                bool pointsAcross = CharacterParts.InFillGroup(pb, CharacterParts.Decode(a.g)) && CharacterParts.InFillGroup(pa, CharacterParts.Decode(b.g));
                if (pointsAcross && a.b < 128 && b.b < 128) good++;
            }
            Assert.That(boundaries, Is.GreaterThan(100));
            Assert.That((float)good / boundaries, Is.GreaterThan(0.9f), $"경계 {boundaries}쌍 중 {good}쌍만 거리 정보가 맞습니다.");
        }

        [Test]
        public void BakedMaskContainsEveryPart()
        {
            var mask = AssetDatabase.LoadAssetAtPath<Texture2D>(MaskPath);
            Assert.IsNotNull(mask, MaskPath);
            var found = mask.GetPixels32().Select(p => CharacterParts.Decode(p.r)).Distinct().ToArray();
            foreach (var part in AllParts().Where(p => p != CharacterPart.None))
                Assert.Contains(part, found, $"마스크에 {part}가 없습니다. Tools > Character > Bake Part Mask and Default Texture를 실행하세요.");
        }
    }
}
