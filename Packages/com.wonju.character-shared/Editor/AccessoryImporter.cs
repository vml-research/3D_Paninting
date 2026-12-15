using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace Wonju.CharacterShared.Editor
{
    /// <summary>
    /// Blender에서 내보낸 장식(Art/Accessories/export_accessories.py)을 가져옵니다.
    /// Models/accessories.json의 항목마다
    ///   1. FBX 가져오기 설정 (축 변환, 재질 → 팔레트 재질)
    ///   2. 검사: 바운드가 Blender와 같은지(축), 면 수 상한, 팔레트 재질, 크기
    ///   3. 프리팹 (렌더러 1개) 저장
    ///   4. 처음 붙는 자리: Blender에서 기준 캐릭터 위에 놓은 자리를 첫 번째 본 기준으로 바꿈
    ///   5. 썸네일 렌더 → AccessoryDatabase에 넣거나 같은 itemId를 바꿈 → item_ids.json
    /// 검사에 걸린 장식은 건너뛰고 이유를 알려 줍니다.
    /// </summary>
    public static class AccessoryImporter
    {
        const string Root = "Packages/com.wonju.character-shared/Runtime/Accessories";
        public const string ModelsDir = Root + "/Models";
        public const string ManifestPath = ModelsDir + "/accessories.json";
        const string IconsDir = Root + "/Icons";
        const string CharacterPrefabPath = "Packages/com.wonju.character-shared/Runtime/Prefabs/Character.prefab";

        /// <summary>가장 긴 변 (m). 스캔 장식 규칙과 같고, VR에서 다른 사람 시야를 가리지 않게.</summary>
        public const float MaxSize = 0.5f;
        /// <summary>원점(몸에 닿는 지점)이 본에서 이보다 멀면 원점을 잘못 둔 것으로 봅니다.</summary>
        public const float MaxPivotDistance = 0.35f;
        const float BoundsTolerance = 0.002f;
        const int IconSize = 256;

        /// <summary>분류별 면(삼각형) 상한. 아바타 20명 × 장식 5개를 Quest에서 그립니다. Blender 쪽 BUDGET과 같아야 합니다.</summary>
        public static int Budget(string category) => category switch
        {
            "head" => 800,
            "body" or "tail" or "hand" => 1200,
            "wings" => 2000,
            _ => 800,
        };

        public static readonly string[] Categories = { "head", "body", "tail", "wings", "hand" };

        /// <summary>새 장식의 처음 가격 (코인). 가져온 뒤에는 DB에서 장식마다 고치며, 다시 가져와도 고친 값을 유지합니다.</summary>
        public static int DefaultPrice(string category) => category switch
        {
            "wings" => 50,
            "head" => 20,
            "body" or "tail" => 15,
            "hand" => 10,
            _ => 15,
        };

        /// <summary>가격 순서 규칙의 등급: 날개 2 > 머리 1 > 나머지 0. 높은 등급의 가장 싼 장식이 낮은 등급의 가장 비싼 장식보다 비싸야 합니다.</summary>
        public static int PriceTier(string category) => category switch
        {
            "wings" => 2,
            "head" => 1,
            _ => 0,
        };

        /// <summary>Blender에서 가져온 장식인지 (메시가 Models/의 FBX에서 옴)</summary>
        public static bool IsImported(AccessoryDatabase.Definition definition)
        {
            var mesh = definition?.prefab != null ? definition.prefab.GetComponent<MeshFilter>()?.sharedMesh : null;
            return mesh != null && AssetDatabase.GetAssetPath(mesh).StartsWith(ModelsDir + "/") ;
        }

        [Serializable]
        class Manifest
        {
            public Item[] items = Array.Empty<Item>();
        }

        [Serializable]
        class Item
        {
            public string itemId;
            public string displayName;
            public string category;
            public string[] bones;
            public float[] position;
            public float[] rotation; // x y z w
            public string[] materials;
            public int triangles;
            public float[] boundsMin;
            public float[] boundsMax;
            public float[] support;
        }

        [MenuItem("Tools/Character/Import Accessories (Blender)")]
        static void ImportMenu()
        {
            var report = Import();
            if (report.Contains("건너뜀")) Debug.LogWarning(report);
            else Debug.Log(report);
        }

        [MenuItem("Tools/Character/Render Accessory Icons")]
        static void RenderIconsMenu()
        {
            var db = AssetDatabase.LoadAssetAtPath<AccessoryDatabase>(AccessoryPlaceholderBuilder.DatabasePath);
            int count = 0;
            var items = db.Items.ToList();
            foreach (var d in items)
                if (d.prefab != null && (d.icon = RenderIcon(d.itemId, d.prefab)) != null) count++;
            db.SetItems(items);
            AssetDatabase.SaveAssets();
            Debug.Log($"[AccessoryImporter] 썸네일 {count}개 → {IconsDir}");
        }

        public static string Import(params string[] only)
        {
            if (!File.Exists(ManifestPath))
                return $"[AccessoryImporter] {ManifestPath}가 없습니다. Blender에서 export_accessories.py를 먼저 실행하세요.";
            var manifest = JsonUtility.FromJson<Manifest>(File.ReadAllText(ManifestPath));
            var db = AssetDatabase.LoadAssetAtPath<AccessoryDatabase>(AccessoryPlaceholderBuilder.DatabasePath);
            var character = AssetDatabase.LoadAssetAtPath<GameObject>(CharacterPrefabPath);
            Directory.CreateDirectory(Path.GetFullPath(IconsDir));

            var items = db.Items.ToList();
            var done = new List<string>();
            var skipped = new List<string>();
            foreach (var item in manifest.items)
            {
                if (only.Length > 0 && !only.Contains(item.itemId)) continue;
                try
                {
                    var definition = ImportItem(item, character, out var problems);
                    var previous = db.Find(item.itemId);
                    if (definition != null)
                        definition.price = previous != null && previous.price > 0 ? previous.price : DefaultPrice(item.category);
                    if (definition == null)
                    {
                        skipped.Add($"{item.itemId}: {string.Join("; ", problems)}");
                        continue;
                    }
                    int index = items.FindIndex(d => d.itemId == item.itemId);
                    if (index >= 0) items[index] = definition;
                    else items.Add(definition);
                    done.Add($"{item.itemId}({item.triangles}면)");
                }
                catch (Exception e)
                {
                    skipped.Add($"{item.itemId}: {e.Message}");
                }
            }
            db.SetItems(items);
            AssetDatabase.SaveAssets();
            AccessoryPlaceholderBuilder.ExportItemIds(db);

            var report = new StringBuilder($"[AccessoryImporter] 가져옴 {done.Count}개: {string.Join(", ", done)}");
            if (skipped.Count > 0)
                report.Append($"\n건너뜀 {skipped.Count}개:\n  ").Append(string.Join("\n  ", skipped));
            return report.ToString();
        }

        static AccessoryDatabase.Definition ImportItem(Item item, GameObject character, out List<string> problems)
        {
            problems = new List<string>();
            var fbxPath = $"{ModelsDir}/{item.itemId}.fbx";
            if (!(AssetImporter.GetAtPath(fbxPath) is ModelImporter importer))
            {
                problems.Add($"{fbxPath} 없음");
                return null;
            }

            // 1. 가져오기 설정
            importer.globalScale = 1f;
            importer.useFileScale = true;
            importer.bakeAxisConversion = true;
            importer.importCameras = false;
            importer.importLights = false;
            importer.importBlendShapes = false;
            importer.importAnimation = false;
            importer.animationType = ModelImporterAnimationType.None;
            importer.importNormals = ModelImporterNormals.Import;
            importer.importTangents = ModelImporterTangents.None;
            importer.isReadable = false;
            importer.materialImportMode = ModelImporterMaterialImportMode.ImportStandard;
            foreach (var name in item.materials)
            {
                var palette = AccessoryPalette.Get(name);
                if (palette == null) problems.Add($"팔레트에 없는 색 {name}");
                else importer.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), name), palette);
            }
            if (problems.Count > 0) return null;
            importer.SaveAndReimport();

            var model = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath);
            var filter = model.GetComponentInChildren<MeshFilter>();
            var renderer = filter != null ? filter.GetComponent<MeshRenderer>() : null;
            if (filter == null || renderer == null || model.GetComponentsInChildren<MeshFilter>().Length != 1)
            {
                problems.Add("FBX에 메시가 정확히 하나여야 합니다");
                return null;
            }
            var mesh = filter.sharedMesh;
            var materials = renderer.sharedMaterials;

            // 2. 검사
            var expectedMin = ToVector(item.boundsMin);
            var expectedMax = ToVector(item.boundsMax);
            if (Vector3.Distance(mesh.bounds.min, expectedMin) > BoundsTolerance || Vector3.Distance(mesh.bounds.max, expectedMax) > BoundsTolerance)
                problems.Add($"바운드가 Blender와 다름 (축 변환 확인): Unity {mesh.bounds.min:F3}~{mesh.bounds.max:F3}, Blender {expectedMin:F3}~{expectedMax:F3}");
            if (item.support != null && item.support.Length == SupportDirections.Length)
            {
                var support = Support(mesh);
                for (int i = 0; i < support.Length; i++)
                    if (Mathf.Abs(support[i] - item.support[i]) > BoundsTolerance)
                    {
                        problems.Add($"모양이 Blender와 거울상 (좌우·축 확인): 방향 {SupportDirections[i]}에서 Unity {support[i]:F3}, Blender {item.support[i]:F3}");
                        break;
                    }
            }
            int triangles = 0;
            for (int i = 0; i < mesh.subMeshCount; i++) triangles += (int)mesh.GetIndexCount(i) / 3;
            if (triangles > Budget(item.category))
                problems.Add($"면 {triangles}개 > 상한 {Budget(item.category)} ({item.category})");
            if (!Categories.Contains(item.category))
                problems.Add($"알 수 없는 분류 {item.category}");
            if (materials.Any(m => !AccessoryPalette.Contains(m)))
                problems.Add($"팔레트 재질이 아님: {string.Join(", ", materials.Where(m => !AccessoryPalette.Contains(m)).Select(m => m != null ? m.name : "(없음)"))}");
            var size = mesh.bounds.size;
            if (Mathf.Max(size.x, size.y, size.z) > MaxSize)
                problems.Add($"가장 긴 변 {Mathf.Max(size.x, size.y, size.z):F2}m > {MaxSize}m");
            if (item.bones == null || item.bones.Length == 0)
                problems.Add("붙일 본이 없음");

            // 4. 처음 붙는 자리 (첫 번째 본 기준)
            var bone = item.bones != null && item.bones.Length > 0 ? FindBone(character.transform, item.bones[0]) : null;
            if (bone == null && item.bones != null && item.bones.Length > 0)
                problems.Add($"캐릭터에 본 {item.bones[0]}이 없음");
            if (problems.Count > 0) return null;

            var root = character.transform;
            var boneRotation = Quaternion.Inverse(root.rotation) * bone.rotation;
            var bonePosition = root.InverseTransformPoint(bone.position);
            var worldPosition = ToVector(item.position);
            var worldRotation = new Quaternion(item.rotation[0], item.rotation[1], item.rotation[2], item.rotation[3]);
            var localPosition = Quaternion.Inverse(boneRotation) * (worldPosition - bonePosition);
            var localRotation = Quaternion.Inverse(boneRotation) * worldRotation;
            if (localPosition.magnitude > MaxPivotDistance)
            {
                problems.Add($"원점이 {item.bones[0]}에서 {localPosition.magnitude:F2}m 떨어짐 (> {MaxPivotDistance}m). 원점을 몸에 닿는 지점에 두세요");
                return null;
            }

            // 3. 프리팹: 렌더러 1개 (임시 장식과 같은 구조)
            var go = new GameObject(item.itemId);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterials = materials;
            var prefab = PrefabUtility.SaveAsPrefabAsset(go, $"{Root}/{item.itemId}.prefab");
            UnityEngine.Object.DestroyImmediate(go);

            // 5. DB 항목
            return new AccessoryDatabase.Definition
            {
                itemId = item.itemId,
                displayName = item.displayName,
                category = item.category,
                prefab = prefab,
                icon = RenderIcon(item.itemId, prefab),
                allowedBones = item.bones,
                defaultPosition = Round(localPosition),
                defaultRotation = Round(localRotation.eulerAngles),
                defaultScale = 1f,
            };
        }

        /// <summary>
        /// 목록에 쓰는 256px 썸네일. 장식을 비스듬한 앞쪽에서 비춰 투명 배경 PNG로 저장하고 스프라이트로 가져옵니다.
        /// (PreviewRenderUtility는 URP에서 이 셰이더를 그리지 못해, 열린 씬의 먼 곳에 숨긴 장식·카메라·조명을 잠깐 둡니다.)
        /// </summary>
        public static Sprite RenderIcon(string itemId, GameObject prefab)
        {
            var origin = new Vector3(0f, -5000f, 0f);
            var instance = (GameObject)UnityEngine.Object.Instantiate(prefab, origin, Quaternion.identity);
            var cameraObject = new GameObject("AccessoryIconCamera");
            var lightObject = new GameObject("AccessoryIconLight");
            foreach (var go in new[] { instance, cameraObject, lightObject }) go.hideFlags = HideFlags.HideAndDontSave;
            var target = RenderTexture.GetTemporary(IconSize, IconSize, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            try
            {
                var renderers = instance.GetComponentsInChildren<Renderer>();
                if (renderers.Length == 0) return null;
                var bounds = renderers[0].bounds;
                foreach (var r in renderers) bounds.Encapsulate(r.bounds);

                var light = lightObject.AddComponent<Light>();
                light.type = LightType.Directional;
                light.intensity = 1.2f;
                lightObject.transform.rotation = Quaternion.Euler(35f, 160f, 0f);

                var cam = cameraObject.AddComponent<Camera>();
                cam.enabled = false;
                cam.fieldOfView = 25f;
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = Color.clear;
                var direction = Quaternion.Euler(14f, 192f, 0f) * Vector3.forward; // 앞쪽(+Z)에서 살짝 위·옆
                float distance = bounds.extents.magnitude / Mathf.Sin(cam.fieldOfView * 0.5f * Mathf.Deg2Rad) * 1.02f;
                cam.transform.SetPositionAndRotation(bounds.center - direction * distance, Quaternion.LookRotation(direction));
                cam.nearClipPlane = distance * 0.05f;
                cam.farClipPlane = distance * 4f;
                cam.targetTexture = target;
                cam.Render();

                var previous = RenderTexture.active;
                RenderTexture.active = target;
                var texture = new Texture2D(IconSize, IconSize, TextureFormat.RGBA32, false);
                texture.ReadPixels(new Rect(0, 0, IconSize, IconSize), 0, 0);
                texture.Apply();
                RenderTexture.active = previous;

                var path = $"{IconsDir}/{itemId}.png";
                Directory.CreateDirectory(Path.GetFullPath(IconsDir));
                File.WriteAllBytes(Path.GetFullPath(path), texture.EncodeToPNG());
                UnityEngine.Object.DestroyImmediate(texture);
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                if (AssetImporter.GetAtPath(path) is TextureImporter ti && ti.textureType != TextureImporterType.Sprite)
                {
                    ti.textureType = TextureImporterType.Sprite;
                    ti.spriteImportMode = SpriteImportMode.Single;
                    ti.alphaIsTransparency = true;
                    ti.mipmapEnabled = false;
                    ti.SaveAndReimport();
                }
                return AssetDatabase.LoadAssetAtPath<Sprite>(path);
            }
            finally
            {
                RenderTexture.ReleaseTemporary(target);
                UnityEngine.Object.DestroyImmediate(instance);
                UnityEngine.Object.DestroyImmediate(cameraObject);
                UnityEngine.Object.DestroyImmediate(lightObject);
            }
        }

        /// <summary>Blender의 SUPPORT_DIRECTIONS와 같은 대각선 방향들</summary>
        static readonly Vector3[] SupportDirections = { new(1, 1, 1), new(1, 1, -1), new(1, -1, 1), new(-1, 1, 1) };

        /// <summary>방향마다 정점이 가장 멀리 나간 정도 (dot 최댓값). 정점이 나뉘어도 같고, 거울상이면 달라집니다.</summary>
        static float[] Support(Mesh mesh)
        {
            using var data = Mesh.AcquireReadOnlyMeshData(mesh); // 읽기 꺼진 메시도 에디터에서는 읽힘
            var vertices = new Unity.Collections.NativeArray<Vector3>(data[0].vertexCount, Unity.Collections.Allocator.Temp);
            data[0].GetVertices(vertices);
            var result = new float[SupportDirections.Length];
            for (int i = 0; i < result.Length; i++)
            {
                result[i] = float.NegativeInfinity;
                foreach (var v in vertices) result[i] = Mathf.Max(result[i], Vector3.Dot(v, SupportDirections[i]));
            }
            vertices.Dispose();
            return result;
        }

        static Transform FindBone(Transform root, string name)
        {
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
                if (t.name == name) return t;
            return null;
        }

        static Vector3 ToVector(float[] v) => new(v[0], v[1], v[2]);

        static Vector3 Round(Vector3 v) => new((float)Math.Round(v.x, 4), (float)Math.Round(v.y, 4), (float)Math.Round(v.z, 4));
    }
}
