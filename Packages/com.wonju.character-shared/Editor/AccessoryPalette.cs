using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Wonju.CharacterShared.Editor
{
    /// <summary>
    /// 장식 공유 색 팔레트. 장식은 텍스처 없이 이 단색 재질(Accessory_이름.mat)만 씁니다.
    /// Blender 쪽 Art/Accessories/accessory_common.py의 PALETTE와 이름·색이 같아야 합니다
    /// (Blender 재질 이름 = 팔레트 이름 → 가져올 때 이 재질로 바꿈).
    /// </summary>
    public static class AccessoryPalette
    {
        public const string MaterialsDir = "Packages/com.wonju.character-shared/Runtime/Accessories/Materials";

        /// <summary>sRGB 색</summary>
        public static readonly IReadOnlyDictionary<string, Color> Colors = new Dictionary<string, Color>
        {
            ["Red"] = new(0.86f, 0.2f, 0.2f),
            ["Cream"] = new(0.98f, 0.93f, 0.8f),
            ["Dark"] = new(0.12f, 0.13f, 0.16f),
            ["Gold"] = new(0.98f, 0.76f, 0.18f),
            ["Blue"] = new(0.2f, 0.45f, 0.85f),
            ["Purple"] = new(0.55f, 0.3f, 0.8f),
            ["Yellow"] = new(1f, 0.9f, 0.3f),
            ["Pink"] = new(0.96f, 0.62f, 0.72f),
            ["Brown"] = new(0.55f, 0.36f, 0.22f),
            ["Orange"] = new(0.95f, 0.52f, 0.18f),
            ["Green"] = new(0.36f, 0.68f, 0.36f),
            ["White"] = new(0.97f, 0.97f, 0.97f),
            ["Cyan"] = new(0.25f, 0.8f, 0.95f),
            ["Silver"] = new(0.78f, 0.8f, 0.85f),
        };

        public static string PathOf(string name) => $"{MaterialsDir}/Accessory_{name}.mat";

        /// <summary>팔레트 재질. 없으면 만들고, 색은 팔레트 값으로 맞춥니다.</summary>
        public static Material Get(string name)
        {
            if (!Colors.TryGetValue(name, out var color)) return null;
            var path = PathOf(name);
            var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                mat = new Material(Shader.Find("Wonju/CharacterPaint"));
                AssetDatabase.CreateAsset(mat, path);
            }
            if (mat.GetColor("_BaseColor") != color)
            {
                mat.SetColor("_BaseColor", color); // _BaseMap은 셰이더 기본값(흰색)
                EditorUtility.SetDirty(mat);
            }
            return mat;
        }

        /// <summary>이 재질이 팔레트 재질인지 (경로로 판정)</summary>
        public static bool Contains(Material mat)
        {
            if (mat == null) return false;
            var path = AssetDatabase.GetAssetPath(mat);
            foreach (var name in Colors.Keys)
                if (path == PathOf(name)) return true;
            return false;
        }
    }
}
