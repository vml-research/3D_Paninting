using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Wonju.CharacterShared;
using Wonju.PaintApp;

namespace Wonju.Tests
{
    /// <summary>
    /// 체형이 바뀔 때 몸통 장식을 옮기는 비율(AccessoryRig.FitToBuild)이 실제 체형 셰이프와 맞는지 검사합니다.
    /// 기본 장식의 처음 자리가 보통 체형 표면에서 떨어진 거리를, 체형 1·5에서도 거의 그대로 지켜야
    /// 꼬리·가방이 통통한 몸에 묻히거나 날씬한 몸에서 뜨지 않습니다.
    /// </summary>
    public class AccessoryBodyFitTests
    {
        const string CharacterPrefab = "Packages/com.wonju.character-shared/Runtime/Prefabs/Character.prefab";
        const string DatabasePath = "Packages/com.wonju.character-shared/Runtime/AccessoryDatabase.asset";
        const float Tolerance = 0.012f; // m

        [Test]
        public void SpreadIsOneAtNormalBuildAndFadesAtNeck()
        {
            Assert.AreEqual(1f, AccessoryRig.Spread(0f, 0.4f, 0.65f), 1e-6f);
            Assert.AreEqual(1f + AccessoryRig.ChubbySpread, AccessoryRig.Spread(1f, 0.4f, 0.65f), 1e-6f);
            Assert.AreEqual(1f - AccessoryRig.SlimSpread, AccessoryRig.Spread(-1f, 0.4f, 0.65f), 1e-6f);
            Assert.AreEqual(1f, AccessoryRig.Spread(1f, 0.7f, 0.65f), 1e-6f, "목 위(머리)는 체형과 무관");
        }

        [Test]
        public void FitToBuildRoundTrips()
        {
            var axis = new Vector3(0f, 0.385f, -0.006f);
            var point = new Vector3(0.02f, 0.36f, -0.12f);
            var fat = AccessoryRig.FitToBuild(point, axis, 0.65f, 0f, 1f);
            Assert.AreEqual(point.y, fat.y, 1e-6f, "높이는 그대로");
            Assert.Greater(Vector2.Distance(new Vector2(fat.x, fat.z), new Vector2(axis.x, axis.z)),
                Vector2.Distance(new Vector2(point.x, point.z), new Vector2(axis.x, axis.z)));
            var back = AccessoryRig.FitToBuild(AccessoryRig.FitToBuild(fat, axis, 0.65f, 1f, -0.5f), axis, 0.65f, -0.5f, 0f);
            Assert.Less(Vector3.Distance(point, back), 1e-5f);
        }

        [TestCase(1f)]
        [TestCase(-1f)]
        public void TorsoAccessoriesKeepTheirDistanceToTheSurface(float build)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(CharacterPrefab);
            var database = AssetDatabase.LoadAssetAtPath<AccessoryDatabase>(DatabasePath);
            Assert.IsNotNull(prefab, CharacterPrefab);
            Assert.IsNotNull(database, DatabasePath);

            var character = Object.Instantiate(prefab);
            var surface = new GameObject("BodySurface").AddComponent<MeshCollider>();
            var normal = new Mesh();
            var shaped = new Mesh();
            try
            {
                var renderer = character.GetComponentInChildren<SkinnedMeshRenderer>();
                Assert.IsTrue(CharacterBody.HasShapes(renderer), "Bake Body Shapes를 실행하세요");
                CharacterBody.Apply(renderer, 0f);
                renderer.BakeMesh(normal, true);
                CharacterBody.Apply(renderer, build);
                renderer.BakeMesh(shaped, true);
                surface.transform.SetPositionAndRotation(renderer.transform.position, renderer.transform.rotation);

                var root = character.transform;
                var axis = root.InverseTransformPoint(CharacterContract.FindBone(root, "Hips").position);
                float neck = root.InverseTransformPoint(CharacterContract.FindBone(root, "Neck").position).y;
                int checkedCount = 0;
                foreach (var definition in database.Items)
                {
                    var entry = definition.CreateEntry();
                    if (entry.bone != "Hips" && entry.bone != "Chest") continue;
                    var bone = CharacterContract.FindBone(root, entry.bone);
                    var point = root.InverseTransformPoint(bone.TransformPoint(new Vector3(entry.pos[0], entry.pos[1], entry.pos[2])));
                    var radial = new Vector3(point.x - axis.x, 0f, point.z - axis.z);
                    if (radial.magnitude < 0.03f) continue; // 목도리처럼 축 위에 원점이 있으면 옮기지 않음

                    var fitted = AccessoryRig.FitToBuild(point, axis, neck, 0f, build);
                    float before = radial.magnitude - SurfaceRadius(surface, normal, root, axis, point.y, radial.normalized);
                    float after = new Vector3(fitted.x - axis.x, 0f, fitted.z - axis.z).magnitude
                                  - SurfaceRadius(surface, shaped, root, axis, point.y, radial.normalized);
                    Assert.AreEqual(before, after, Tolerance,
                        $"{definition.itemId}: 체형 {build}에서 표면과의 거리 {before * 100f:F1}cm → {after * 100f:F1}cm");
                    checkedCount++;
                }
                Assert.Greater(checkedCount, 0, "몸통 장식이 없습니다");
            }
            finally
            {
                Object.DestroyImmediate(character);
                Object.DestroyImmediate(surface.gameObject);
                Object.DestroyImmediate(normal);
                Object.DestroyImmediate(shaped);
            }
        }

        /// <summary>몸통 축에서 direction 방향, height 높이의 바깥 표면까지 거리 (캐릭터 기준 좌표).</summary>
        static float SurfaceRadius(MeshCollider surface, Mesh mesh, Transform root, Vector3 axis, float height, Vector3 direction)
        {
            surface.sharedMesh = null;
            surface.sharedMesh = mesh;
            Physics.SyncTransforms();
            var center = new Vector3(axis.x, height, axis.z);
            var start = root.TransformPoint(center + direction * 1f);
            Assert.IsTrue(surface.Raycast(new Ray(start, root.TransformDirection(-direction)), out var hit, 2f), "몸통 표면을 찾지 못함");
            var local = root.InverseTransformPoint(hit.point) - center;
            return new Vector2(local.x, local.z).magnitude;
        }
    }
}
