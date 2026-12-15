using System;
using UnityEngine;
using Wonju.CharacterShared;

namespace Wonju.PaintApp
{
    /// <summary>
    /// 체형 모드의 체형 조절. 캐릭터 블렌드셰이프를 바꾸고, 칠하기·장식 끌기에 쓰는 판정 메쉬를 다시 굽습니다.
    /// 값은 규약의 body.build(-1 날씬 ~ 1 통통)이며 보내기 때 그대로 JSON에 들어갑니다.
    /// </summary>
    public class BodyShaper : MonoBehaviour
    {
        [SerializeField] SkinnedMeshRenderer target;
        [SerializeField] PaintCanvas canvas;

        float build;

        public float Build => build;
        /// <summary>캐릭터 메시에 체형 셰이프가 있는지 (없으면 Tools > Character > Bake Body Shapes).</summary>
        public bool Supported => CharacterBody.HasShapes(target);
        public event Action Changed;

        void Start()
        {
            if (!Supported) Debug.LogWarning("[BodyShaper] 캐릭터 메시에 체형 셰이프가 없습니다. Tools > Character > Bake Body Shapes를 실행하세요.");
            CharacterBody.Apply(target, build);
        }

        public void SetBuild(float value)
        {
            value = Mathf.Clamp(value, CharacterBody.MinBuild, CharacterBody.MaxBuild);
            if (Mathf.Approximately(value, build)) return;
            build = value;
            CharacterBody.Apply(target, build);
            if (canvas != null) canvas.RefreshMesh();
            Changed?.Invoke();
        }

        /// <summary>회차 초기화: 보통 체형으로.</summary>
        public void ResetSession() => SetBuild(0f);
    }
}
