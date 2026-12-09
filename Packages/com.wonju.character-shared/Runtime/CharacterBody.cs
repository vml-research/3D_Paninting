using UnityEngine;

namespace Wonju.CharacterShared
{
    /// <summary>
    /// 체형. 캐릭터 메시의 블렌드셰이프 Slim·Chubby 두 개를 build 값 하나(-1 날씬 ~ 0 보통 ~ 1 통통)로 조절합니다.
    /// 셰이프는 관절(본) 위치를 바꾸지 않으므로 장식 배치와 애니메이션은 체형과 무관하게 그대로 맞습니다.
    /// 메시는 Tools > Character > Bake Body Shapes로 만듭니다. 두 앱 모두 이 함수로 적용해 같은 모양을 냅니다.
    /// </summary>
    public static class CharacterBody
    {
        public const string SlimShape = "Slim";
        public const string ChubbyShape = "Chubby";
        public const float MinBuild = -1f;
        public const float MaxBuild = 1f;

        public static bool IsValidBuild(float build) => build >= MinBuild && build <= MaxBuild; // NaN은 false

        /// <summary>메시에 체형 셰이프가 들어 있는지. 없으면 Apply는 아무것도 하지 않습니다.</summary>
        public static bool HasShapes(SkinnedMeshRenderer renderer) =>
            renderer != null && renderer.sharedMesh != null
            && renderer.sharedMesh.GetBlendShapeIndex(SlimShape) >= 0
            && renderer.sharedMesh.GetBlendShapeIndex(ChubbyShape) >= 0;

        /// <summary>체형을 적용합니다. 범위를 벗어난 값은 잘라 쓰고, NaN은 보통(0)으로 봅니다.</summary>
        public static void Apply(SkinnedMeshRenderer renderer, float build)
        {
            if (renderer == null || renderer.sharedMesh == null) return;
            build = float.IsNaN(build) ? 0f : Mathf.Clamp(build, MinBuild, MaxBuild);
            SetWeight(renderer, SlimShape, Mathf.Max(0f, -build) * 100f);
            SetWeight(renderer, ChubbyShape, Mathf.Max(0f, build) * 100f);
        }

        static void SetWeight(SkinnedMeshRenderer renderer, string shape, float weight)
        {
            int index = renderer.sharedMesh.GetBlendShapeIndex(shape);
            if (index >= 0) renderer.SetBlendShapeWeight(index, weight);
        }
    }
}
