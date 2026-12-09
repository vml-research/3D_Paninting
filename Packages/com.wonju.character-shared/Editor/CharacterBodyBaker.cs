using System;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace Wonju.CharacterShared.Editor
{
    /// <summary>
    /// 베이스 모델에 체형 블렌드셰이프(Slim·Chubby)를 넣은 메시를 만들고 Character 프리팹에 연결합니다.
    /// FBX에 같은 이름의 셰이프가 있으면(모델러가 직접 다듬은 셰이프) 그대로 쓰고, 없으면 계산해 넣습니다.
    /// 계산: 정점마다 영향 본의 축(본 → 다음 본 직선)에서 정점까지의 수직 거리를 부위별 비율만큼 늘이거나 줄입니다.
    /// 본 위치·UV·가중치는 그대로라 텍스처·부위 마스크·장식 배치·애니메이션은 바뀌지 않습니다.
    /// 캐릭터 FBX를 바꾸면 Bake Part Mask와 함께 이 메뉴도 다시 실행합니다.
    /// </summary>
    public static class CharacterBodyBaker
    {
        public const string MeshPath = CharacterAssetBaker.PackageRoot + "/Models/CharacterBody.asset";
        public const string PrefabPath = CharacterAssetBaker.PackageRoot + "/Prefabs/Character.prefab";

        /// <summary>본 축에서의 거리에 더하는 비율. 머리·목은 모자·안경 자리가 그대로이도록 0입니다.</summary>
        public static float Gain(string bone, bool chubby)
        {
            // 이웃 평균(Smooth)이 봉우리를 깎으므로 보이는 변화보다 크게 잡습니다.
            if (bone.Contains("Hand")) return chubby ? 0.25f : -0.15f;
            return CharacterParts.FromBoneName(bone) switch
            {
                CharacterPart.Head => 0f,
                CharacterPart.Torso or CharacterPart.Pelvis => chubby ? 0.80f : -0.40f,
                CharacterPart.LeftFoot or CharacterPart.RightFoot => chubby ? 0.15f : -0.08f,
                _ => chubby ? 0.60f : -0.35f, // 팔·다리
            };
        }

        [MenuItem("Tools/Character/Bake Body Shapes")]
        static void BakeMenu() => Debug.Log(Bake());

        public static string Bake()
        {
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(CharacterAssetBaker.ModelPath);
            if (model == null) return $"[CharacterBodyBaker] 모델이 없습니다: {CharacterAssetBaker.ModelPath}";
            var source = model.GetComponentInChildren<SkinnedMeshRenderer>();
            var mesh = UnityEngine.Object.Instantiate(source.sharedMesh);
            mesh.name = "CharacterBody";

            var report = new StringBuilder($"[CharacterBodyBaker] {source.sharedMesh.name}: 정점 {mesh.vertexCount}, 본 {source.bones.Length}\n");
            float maxDelta = 0f;
            foreach (bool chubby in new[] { false, true })
            {
                string shape = chubby ? CharacterBody.ChubbyShape : CharacterBody.SlimShape;
                if (mesh.GetBlendShapeIndex(shape) >= 0)
                {
                    report.AppendLine($"  {shape}: FBX의 셰이프를 그대로 씀");
                    continue;
                }
                var deltas = ComputeDeltas(mesh.vertices, mesh.boneWeights, mesh.bindposes, source.bones, chubby);
                Smooth(deltas, mesh.vertices, mesh.triangles, HeadWeights(mesh.boneWeights, source.bones), SmoothIterations);
                mesh.AddBlendShapeFrame(shape, 100f, deltas, NormalDeltas(mesh, deltas), null);
                float max = 0f;
                foreach (var d in deltas) max = Mathf.Max(max, d.magnitude);
                maxDelta = Mathf.Max(maxDelta, max);
                report.AppendLine($"  {shape}: 계산해 넣음, 최대 이동 {max * 100f:F1}cm");
            }

            // 셰이프가 넓힌 만큼 바운드를 키워 화면 가장자리에서 잘려 보이지 않게 합니다.
            var bounds = mesh.bounds;
            bounds.Expand(maxDelta * 2f);
            mesh.bounds = bounds;

            mesh = SaveMesh(mesh);
            AssignToPrefab(mesh);
            report.Append($"메시: {MeshPath} → {PrefabPath}");
            return report.ToString();
        }

        /// <summary>정점 이동량(메시 공간). 본 축은 바인드 포즈의 본 위치에서 이어지는 자식 본 방향 직선입니다.</summary>
        public static Vector3[] ComputeDeltas(Vector3[] vertices, BoneWeight[] weights, Matrix4x4[] bindposes, Transform[] bones, bool chubby)
        {
            int n = bones.Length;
            var origin = new Vector3[n];
            for (int i = 0; i < n; i++) origin[i] = bindposes[i].inverse.MultiplyPoint3x4(Vector3.zero);

            var axis = new Vector3[n];
            var gain = new float[n];
            for (int i = 0; i < n; i++)
            {
                axis[i] = BoneAxis(bones, origin, i);
                gain[i] = Gain(bones[i].name, chubby);
            }

            var deltas = new Vector3[vertices.Length];
            for (int v = 0; v < vertices.Length; v++)
            {
                var w = weights[v];
                var p = vertices[v];
                deltas[v] = w.weight0 * Push(p, w.boneIndex0) + w.weight1 * Push(p, w.boneIndex1)
                          + w.weight2 * Push(p, w.boneIndex2) + w.weight3 * Push(p, w.boneIndex3);
            }
            return deltas;

            Vector3 Push(Vector3 p, int bone)
            {
                if (gain[bone] == 0f) return Vector3.zero;
                var offset = p - origin[bone];
                var radial = axis[bone] == Vector3.zero ? offset : offset - Vector3.Dot(offset, axis[bone]) * axis[bone];
                return gain[bone] * radial;
            }
        }

        const int SmoothIterations = 8;

        /// <summary>
        /// 이웃 정점과 이동량을 고르게 섞어 부위 경계(허리 ↔ 다리)의 계단을 없앱니다.
        /// 같은 위치의 정점(UV 이음새)은 하나로 묶어 갈라지지 않게 하고, 머리 가중치만큼은 움직이지 않게 고정합니다.
        /// </summary>
        public static void Smooth(Vector3[] deltas, Vector3[] vertices, int[] triangles, float[] pinned, int iterations)
        {
            var group = new int[vertices.Length];
            var keys = new System.Collections.Generic.Dictionary<Vector3Int, int>();
            for (int v = 0; v < vertices.Length; v++)
            {
                var key = Vector3Int.RoundToInt(vertices[v] * 1e5f);
                if (!keys.TryGetValue(key, out group[v])) keys[key] = group[v] = keys.Count;
            }
            int groups = keys.Count;
            var neighbors = new System.Collections.Generic.HashSet<int>[groups];
            for (int g = 0; g < groups; g++) neighbors[g] = new System.Collections.Generic.HashSet<int>();
            for (int t = 0; t < triangles.Length; t += 3)
            for (int k = 0; k < 3; k++)
            {
                int a = group[triangles[t + k]], b = group[triangles[t + (k + 1) % 3]];
                if (a == b) continue;
                neighbors[a].Add(b);
                neighbors[b].Add(a);
            }

            var value = new Vector3[groups];
            var pin = new float[groups];
            var count = new int[groups];
            for (int v = 0; v < vertices.Length; v++)
            {
                value[group[v]] += deltas[v];
                pin[group[v]] = Mathf.Max(pin[group[v]], pinned[v]);
                count[group[v]]++;
            }
            for (int g = 0; g < groups; g++) value[g] /= count[g];

            var next = new Vector3[groups];
            for (int it = 0; it < iterations; it++)
            {
                for (int g = 0; g < groups; g++)
                {
                    if (neighbors[g].Count == 0) { next[g] = value[g]; continue; }
                    var sum = Vector3.zero;
                    foreach (int n in neighbors[g]) sum += value[n];
                    next[g] = 0.5f * value[g] + 0.5f * sum / neighbors[g].Count;
                }
                (value, next) = (next, value);
            }
            for (int v = 0; v < vertices.Length; v++)
                deltas[v] = value[group[v]] * (1f - pin[group[v]]);
        }

        /// <summary>정점마다 머리 부위(Head·Neck) 본 가중치의 합.</summary>
        static float[] HeadWeights(BoneWeight[] weights, Transform[] bones)
        {
            var head = new float[bones.Length];
            for (int i = 0; i < bones.Length; i++)
                head[i] = CharacterParts.FromBoneName(bones[i].name) == CharacterPart.Head ? 1f : 0f;
            var result = new float[weights.Length];
            for (int v = 0; v < weights.Length; v++)
            {
                var w = weights[v];
                result[v] = Mathf.Clamp01(w.weight0 * head[w.boneIndex0] + w.weight1 * head[w.boneIndex1]
                                        + w.weight2 * head[w.boneIndex2] + w.weight3 * head[w.boneIndex3]);
            }
            return result;
        }

        /// <summary>
        /// 본이 뻗는 방향(단위 벡터). 자식이 여럿이면 부모에서 이어지는 방향과 가장 가까운 자식을 고릅니다
        /// (Hips → Spine, Chest → Neck, Hand → Grip). 자식이 없으면 부모에서 오는 방향, 그것도 없으면 0.
        /// </summary>
        static Vector3 BoneAxis(Transform[] bones, Vector3[] origin, int i)
        {
            int parent = Array.IndexOf(bones, bones[i].parent);
            var incoming = parent >= 0 ? (origin[i] - origin[parent]).normalized : Vector3.zero;
            Vector3 best = Vector3.zero;
            float bestScore = float.NegativeInfinity;
            for (int j = 0; j < bones.Length; j++)
            {
                if (bones[j].parent != bones[i]) continue;
                var dir = origin[j] - origin[i];
                if (dir.sqrMagnitude < 1e-8f) continue;
                dir.Normalize();
                float score = incoming == Vector3.zero ? 0f : Vector3.Dot(dir, incoming);
                if (score > bestScore) { bestScore = score; best = dir; }
            }
            return best != Vector3.zero ? best : incoming;
        }

        /// <summary>법선 변화량. 원래 법선을 그대로 두고, 다시 계산한 법선의 차이만 더합니다.</summary>
        static Vector3[] NormalDeltas(Mesh mesh, Vector3[] deltas)
        {
            var vertices = mesh.vertices;
            var triangles = mesh.triangles;
            var before = Recalculate(vertices, triangles, mesh.indexFormat);
            for (int i = 0; i < vertices.Length; i++) vertices[i] += deltas[i];
            var after = Recalculate(vertices, triangles, mesh.indexFormat);
            for (int i = 0; i < after.Length; i++) after[i] -= before[i];
            return after;
        }

        static Vector3[] Recalculate(Vector3[] vertices, int[] triangles, UnityEngine.Rendering.IndexFormat format)
        {
            var temp = new Mesh { indexFormat = format, vertices = vertices, triangles = triangles };
            temp.RecalculateNormals();
            var normals = temp.normals;
            UnityEngine.Object.DestroyImmediate(temp);
            return normals;
        }

        /// <summary>기존 에셋이 있으면 내용만 바꿔 GUID(프리팹 참조)를 유지합니다.</summary>
        static Mesh SaveMesh(Mesh mesh)
        {
            var existing = AssetDatabase.LoadAssetAtPath<Mesh>(MeshPath);
            if (existing == null)
            {
                AssetDatabase.CreateAsset(mesh, MeshPath);
                existing = mesh;
            }
            else
            {
                EditorUtility.CopySerialized(mesh, existing);
                UnityEngine.Object.DestroyImmediate(mesh);
                EditorUtility.SetDirty(existing);
            }
            AssetDatabase.SaveAssets();
            return existing;
        }

        static void AssignToPrefab(Mesh mesh)
        {
            var root = PrefabUtility.LoadPrefabContents(PrefabPath);
            try
            {
                var renderer = root.GetComponentInChildren<SkinnedMeshRenderer>();
                if (renderer.sharedMesh == mesh) return;
                renderer.sharedMesh = mesh;
                PrefabUtility.SaveAsPrefabAsset(root, PrefabPath);
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(root);
            }
        }
    }
}
