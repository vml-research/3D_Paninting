using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Wonju.CharacterShared.Editor
{
    /// <summary>
    /// 장식 DB 위치와, 서버가 같은 목록으로 검사하도록 내보내는 Contract/item_ids.json.
    /// 장식 자체는 Blender에서 만들어 AccessoryImporter로 가져옵니다 (README "장식 만들기").
    /// </summary>
    public static class AccessoryIdExporter
    {
        public const string DatabasePath = "Packages/com.wonju.character-shared/Runtime/AccessoryDatabase.asset";
        const string ItemIdsPath = "Contract/item_ids.json";

        [MenuItem("Tools/Character/Export Accessory IDs")]
        static void ExportMenu()
        {
            ExportItemIds(AssetDatabase.LoadAssetAtPath<AccessoryDatabase>(DatabasePath));
            Debug.Log($"[AccessoryIdExporter] {ItemIdsPath} 갱신");
        }

        /// <summary>서버(Server/contract.py)가 같은 목록으로 검사하도록 itemId와 본 목록을 내보냅니다.</summary>
        internal static void ExportItemIds(AccessoryDatabase db)
        {
            var export = new ItemIdExport
            {
                bones = db.AttachableBones.ToArray(),
                items = db.Items.Select(d => new ItemIdExport.Item { itemId = d.itemId, displayName = d.displayName, allowedBones = d.allowedBones }).ToArray(),
            };
            File.WriteAllText(ItemIdsPath, JsonUtility.ToJson(export, true) + "\n", new System.Text.UTF8Encoding(false));
        }

        [System.Serializable]
        class ItemIdExport
        {
            [System.Serializable]
            public class Item
            {
                public string itemId;
                public string displayName;
                public string[] allowedBones;
            }

            public string[] bones;
            public Item[] items;
        }
    }
}
