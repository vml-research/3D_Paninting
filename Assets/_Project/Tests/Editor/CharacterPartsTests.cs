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
