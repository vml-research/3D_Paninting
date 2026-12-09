using UnityEngine;

namespace Wonju.CharacterShared
{
    /// <summary>
    /// 부위별 채우기에 쓰는 부위 ID. 마스크 텍스처의 R 채널에 ID × MaskValueStep으로 저장됩니다.
    /// G 채널은 가장 가까운 다른 채우기 묶음의 부위(같은 인코딩), B 채널은 그 경계까지의 거리입니다 (CharacterAssetBaker).
    /// </summary>
    public enum CharacterPart : byte
    {
        None = 0,
        Head = 1,
        Torso = 2,
        LeftArm = 3,
        RightArm = 4,
        LeftLeg = 5,
        RightLeg = 6,
        LeftFoot = 7,
        RightFoot = 8,
        Pelvis = 9,     // 엉덩이·사타구니 (Hips 본). 다리와 함께 하의로 채웁니다.
    }

    public static class CharacterParts
    {
        public const int TextureSize = 1024;
        public const int MaskValueStep = 28;    // 9 × 28 = 252, 255 이하
        public const CharacterPart MaxPart = CharacterPart.Pelvis;

        public static byte Encode(CharacterPart part) => (byte)((int)part * MaskValueStep);

        public static CharacterPart Decode(byte maskValue) =>
            (CharacterPart)Mathf.Clamp((maskValue + MaskValueStep / 2) / MaskValueStep, 0, (int)MaxPart);

        /// <summary>본 이름으로 부위를 정합니다. 손은 팔에, 어깨는 몸통에, 엉덩이(Hips)는 하의에 포함됩니다.</summary>
        public static CharacterPart FromBoneName(string bone)
        {
            bool left = bone.StartsWith("Left_");
            if (bone.Contains("Foot")) return left ? CharacterPart.LeftFoot : CharacterPart.RightFoot;
            if (bone.Contains("Leg")) return left ? CharacterPart.LeftLeg : CharacterPart.RightLeg;
            if (bone.Contains("Arm") || bone.Contains("Hand"))
                return left ? CharacterPart.LeftArm : CharacterPart.RightArm;
            if (bone == "Head" || bone == "Neck") return CharacterPart.Head;
            if (bone == "Hips") return CharacterPart.Pelvis;
            return CharacterPart.Torso; // Root, Spine, Chest, Shoulder
        }

        /// <summary>
        /// 채우기 한 번에 함께 칠해지는 부위들의 비트 묶음(1 &lt;&lt; 부위 ID). 셰이더에 그대로 넘깁니다.
        /// 엉덩이·양 다리는 하의 하나로 묶습니다. 따로 칠하면 사타구니만 다른 색인 속옷 모양이 생기기 때문입니다.
        /// </summary>
        public static int FillGroupBits(CharacterPart part) => part switch
        {
            CharacterPart.None => 0,
            CharacterPart.Pelvis or CharacterPart.LeftLeg or CharacterPart.RightLeg =>
                Bit(CharacterPart.Pelvis) | Bit(CharacterPart.LeftLeg) | Bit(CharacterPart.RightLeg),
            _ => Bit(part),
        };

        public static bool InFillGroup(CharacterPart group, CharacterPart part) =>
            part != CharacterPart.None && (FillGroupBits(group) & Bit(part)) != 0;

        static int Bit(CharacterPart part) => 1 << (int)part;

        /// <summary>색칠이 늦는 학생용 기본 컬러.</summary>
        public static Color32 DefaultColor(CharacterPart part) => part switch
        {
            CharacterPart.Head => new Color32(255, 224, 196, 255),
            CharacterPart.Torso => new Color32(142, 201, 240, 255),
            CharacterPart.LeftArm or CharacterPart.RightArm => new Color32(255, 224, 196, 255),
            CharacterPart.LeftLeg or CharacterPart.RightLeg or CharacterPart.Pelvis => new Color32(75, 101, 132, 255),
            CharacterPart.LeftFoot or CharacterPart.RightFoot => new Color32(61, 61, 61, 255),
            _ => new Color32(255, 255, 255, 255),
        };
    }
}
