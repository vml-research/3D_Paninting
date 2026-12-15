using System.Collections.Generic;
using UnityEngine;

namespace Wonju.CharacterShared.Editor
{
    /// <summary>
    /// 장식 코인 가격의 정본 (지시서 026). AccessoryImporter가 가져올 때 DB에 넣고, AccessoryIdExporter가 item_ids.json에 내보내
    /// 서버가 같은 값으로 예산을 검사합니다. 기본 코인은 CharacterContract.BasePoints, 스캔 장식은 AccessoryDatabase.ScanPrice.
    /// 가격을 바꾸면 Tools > Character > Export Accessory IDs를 실행하고, A PC 서버의 item_ids.json도 바꿉니다.
    /// </summary>
    public static class AccessoryPrices
    {
        static readonly Dictionary<string, int> Prices = new()
        {
            // 지시서 026에서 정한 가격 (멋질수록 비싸게)
            ["glasses_01"] = 10,
            ["hat_01"] = 20, ["backpack_01"] = 20, ["bunny_ears_01"] = 20, ["bear_ears_01"] = 20, ["cat_ears_01"] = 20, ["cat_tail_01"] = 20,
            ["halo_01"] = 30, ["devil_horns_01"] = 30, ["devil_tail_01"] = 30, ["wand_01"] = 30, ["water_gun_01"] = 30,
            ["crown_01"] = 40, ["sword_01"] = 40, ["staff_01"] = 40,
            ["wings_01"] = 50,
            // Blender로 새로 만든 장식
            ["dog_ears_01"] = 20, ["santa_hat_01"] = 25, ["reindeer_antlers_01"] = 25,
            ["dog_tail_01"] = 15, ["fox_tail_01"] = 15, ["scarf_01"] = 15,
            ["balloon_01"] = 10, ["candy_cane_01"] = 10, ["flower_01"] = 10, ["ice_cream_01"] = 10,
            ["angel_wings_01"] = 50, ["butterfly_wings_01"] = 50, ["devil_wings_01"] = 50,
        };

        public static bool Has(string itemId) => Prices.ContainsKey(itemId);

        /// <summary>표에 없으면 0을 돌려주고 오류를 남깁니다 (테스트 EveryItemHasPrice가 잡음).</summary>
        public static int Of(string itemId)
        {
            if (Prices.TryGetValue(itemId, out int price)) return price;
            Debug.LogError($"[AccessoryPrices] {itemId}: 가격 없음 → 0 (AccessoryPrices에 추가하세요)");
            return 0;
        }

        public static void Apply(AccessoryDatabase db)
        {
            foreach (var d in db.Items)
                d.price = Of(d.itemId);
            UnityEditor.EditorUtility.SetDirty(db);
        }
    }
}
