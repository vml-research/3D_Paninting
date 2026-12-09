using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Wonju.CharacterShared;

namespace Wonju.Tests
{
    /// <summary>
    /// 공유 패키지 Character 프리팹의 체형 블렌드셰이프 검증. 메시는 Tools > Character > Bake Body Shapes로 만듭니다.
    /// 두 앱이 장식을 본 기준으로 붙이므로, 체형이 바뀌어도 머리는 그대로여야 모자·안경 자리가 맞습니다.
    /// </summary>
    public class CharacterBodyTests
    {
        const string CharacterPrefab = "Packages/com.wonju.character-shared/Runtime/Prefabs/Character.prefab";

        static SkinnedMeshRenderer LoadRenderer()
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(CharacterPrefab);
            Assert.IsNotNull(prefab, CharacterPrefab);
            return prefab.GetComponentInChildren<SkinnedMeshRenderer>();
        }

        [Test]
        public void PrefabMeshHasBodyShapes()
        {
            Assert.IsTrue(CharacterBody.HasShapes(LoadRenderer()), "Bake Body Shapes를 실행하세요");
        }

        [TestCase(CharacterBody.SlimShape)]
        [TestCase(CharacterBody.ChubbyShape)]
        public void ShapeMovesBodyButNotHead(string shape)
        {
            var renderer = LoadRenderer();
            var mesh = renderer.sharedMesh;
            var deltas = new Vector3[mesh.vertexCount];
            mesh.GetBlendShapeFrameVertices(mesh.GetBlendShapeIndex(shape), 0, deltas, null, null);

            var bones = renderer.bones;
            var weights = mesh.boneWeights;
            float headMax = 0f, bodyMax = 0f;
            for (int v = 0; v < weights.Length; v++)
            {
                var w = weights[v];
                bool head = w.weight0 > 0.99f && CharacterParts.FromBoneName(bones[w.boneIndex0].name) == CharacterPart.Head;
                if (head) headMax = Mathf.Max(headMax, deltas[v].magnitude);
                else bodyMax = Mathf.Max(bodyMax, deltas[v].magnitude);
            }
            Assert.That(headMax, Is.LessThan(0.001f), "머리 정점은 1mm 이내로 고정");
            Assert.That(bodyMax, Is.GreaterThan(0.01f), "몸은 1cm 이상 바뀜");
        }

        [Test]
        public void ApplyMapsBuildToShapeWeights()
        {
            var go = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(CharacterPrefab));
            try
            {
                var renderer = go.GetComponentInChildren<SkinnedMeshRenderer>();
                int slim = renderer.sharedMesh.GetBlendShapeIndex(CharacterBody.SlimShape);
                int chubby = renderer.sharedMesh.GetBlendShapeIndex(CharacterBody.ChubbyShape);

                CharacterBody.Apply(renderer, -0.5f);
                Assert.AreEqual(50f, renderer.GetBlendShapeWeight(slim), 1e-3f);
                Assert.AreEqual(0f, renderer.GetBlendShapeWeight(chubby));

                CharacterBody.Apply(renderer, 3f); // 범위 밖은 잘라 씀
                Assert.AreEqual(0f, renderer.GetBlendShapeWeight(slim));
                Assert.AreEqual(100f, renderer.GetBlendShapeWeight(chubby), 1e-3f);

                CharacterBody.Apply(renderer, float.NaN); // NaN은 보통
                Assert.AreEqual(0f, renderer.GetBlendShapeWeight(slim));
                Assert.AreEqual(0f, renderer.GetBlendShapeWeight(chubby));
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }
    }
}
