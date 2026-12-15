using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Wonju.CharacterShared;
using Wonju.CharacterShared.Editor;

namespace Wonju.Tests
{
    /// <summary>
    /// Blender에서 가져온 장식이 제작 규격(면 수 예산, 팔레트 재질, 크기, 붙는 자리)을 지키는지 확인합니다.
    /// 가져오기(AccessoryImporter)에서도 같은 검사를 하지만, 손으로 고친 프리팹·DB가 어긋나지 않게 다시 봅니다.
    /// </summary>
    public class AccessoryImportTests
    {
        [Serializable]
        class Manifest
        {
            [Serializable]
            public class Item
            {
                public string itemId;
            }

            public Item[] items = Array.Empty<Item>();
        }

        static AccessoryDatabase Db => AssetDatabase.LoadAssetAtPath<AccessoryDatabase>(AccessoryIdExporter.DatabasePath);

        [Test]
        public void ManifestItemsAreInDatabase()
        {
            Assume.That(File.Exists(AccessoryImporter.ManifestPath), "아직 가져온 장식이 없습니다");
            var manifest = JsonUtility.FromJson<Manifest>(File.ReadAllText(AccessoryImporter.ManifestPath));
            foreach (var item in manifest.items)
            {
                var definition = Db.Find(item.itemId);
                Assert.IsNotNull(definition, $"{item.itemId}: Blender에서 내보냈지만 DB에 없습니다. Tools > Character > Import Accessories (Blender)를 실행하세요.");
                Assert.IsTrue(AccessoryImporter.IsImported(definition), $"{item.itemId}: DB 항목이 가져온 모델을 쓰지 않습니다");
            }
        }

        [Test]
        public void ImportedItemsFollowModelingSpec()
        {
            var imported = Db.Items.Where(AccessoryImporter.IsImported).ToList();
            Assume.That(imported, Is.Not.Empty, "아직 가져온 장식이 없습니다");
            foreach (var d in imported)
            {
                Assert.Contains(d.category, AccessoryImporter.Categories, $"{d.itemId}: 분류 '{d.category}'가 목록에 없습니다");

                var filter = d.prefab.GetComponentInChildren<MeshFilter>();
                var renderer = d.prefab.GetComponentInChildren<MeshRenderer>();
                Assert.IsNotNull(filter, $"{d.itemId}: 메시 없음");
                var mesh = filter.sharedMesh;

                int triangles = 0;
                for (int i = 0; i < mesh.subMeshCount; i++) triangles += (int)mesh.GetIndexCount(i) / 3;
                Assert.LessOrEqual(triangles, AccessoryImporter.Budget(d.category), $"{d.itemId}: 면 수 예산 초과");

                foreach (var mat in renderer.sharedMaterials)
                    Assert.IsTrue(AccessoryPalette.Contains(mat), $"{d.itemId}: 팔레트 밖의 재질 {(mat ? mat.name : "없음")}");
                Assert.AreEqual(mesh.subMeshCount, renderer.sharedMaterials.Length, $"{d.itemId}: 재질 수가 서브메시 수와 다릅니다");

                var size = mesh.bounds.size;
                Assert.LessOrEqual(Mathf.Max(size.x, size.y, size.z), AccessoryImporter.MaxSize + 1e-4f, $"{d.itemId}: 너무 큽니다");
                Assert.LessOrEqual(d.defaultPosition.magnitude, AccessoryImporter.MaxPivotDistance, $"{d.itemId}: 붙는 자리가 본에서 너무 멉니다");
                Assert.AreEqual(1f, d.defaultScale, 1e-4f, $"{d.itemId}: 기본 크기는 1이어야 합니다 (크기는 Blender에서)");
            }
        }

        [Test]
        public void PricesFollowCategoryOrder()
        {
            const int startingCoins = 100; // AccessoryRig.startingCoins 기본값
            foreach (var d in Db.Items)
            {
                Assert.Contains(d.category, AccessoryImporter.Categories, $"{d.itemId}: 분류 '{d.category}'가 없거나 목록에 없습니다 (가격 순서를 정할 수 없음)");
                Assert.Greater(d.price, 0, $"{d.itemId}: 가격이 없습니다");
                Assert.LessOrEqual(d.price, startingCoins, $"{d.itemId}: 처음 받는 코인으로 살 수 없습니다");
            }
            // 날개 > 머리 > 몸·꼬리·손: 높은 등급의 가장 싼 장식이 낮은 등급의 가장 비싼 장식보다 비싸야 합니다.
            var tiers = Db.Items.GroupBy(d => AccessoryImporter.PriceTier(d.category)).OrderBy(g => g.Key).ToList();
            for (int i = 1; i < tiers.Count; i++)
            {
                var cheapest = tiers[i].OrderBy(d => d.price).First();
                var priciest = tiers[i - 1].OrderByDescending(d => d.price).First();
                Assert.Greater(cheapest.price, priciest.price,
                    $"{cheapest.itemId}({cheapest.category}, {cheapest.price})이 {priciest.itemId}({priciest.category}, {priciest.price})보다 비싸야 합니다");
            }
        }

        [Test]
        public void EveryItemHasThumbnail()
        {
            foreach (var d in Db.Items)
                Assert.IsNotNull(d.icon, $"{d.itemId}: 썸네일 없음. Tools > Character > Render Accessory Icons를 실행하세요.");
        }

        [Test]
        public void EveryItemIsBlenderModel()
        {
            foreach (var d in Db.Items)
                Assert.IsTrue(AccessoryImporter.IsImported(d), $"{d.itemId}: Blender에서 가져온 모델이 아닙니다");
        }

        // 처음 5종은 기본 도형 임시 모델이던 시절의 처음 자리. 이미 저장된 캐릭터 파일의 pos·rot가 이 원점·축을 기준으로 하므로
        // 모델을 다시 만들어도 바뀌면 안 됩니다 (drafts.py의 LEGACY).
        [TestCase("hat_01", "Head", 0f, 0.25f, 0f, 0f, 0f, 0f)]
        [TestCase("glasses_01", "Head", 0f, 0.14f, 0.16f, 0f, 0f, 0f)]
        [TestCase("backpack_01", "Chest", 0f, 0.07f, -0.1f, 0f, 0f, 0f)]
        [TestCase("crown_01", "Head", 0f, 0.27f, 0f, 0f, 0f, 0f)]
        [TestCase("wand_01", "Right_Hand_Socket", 0f, 0f, 0f, 90f, 0f, 0f)]
        public void LegacyItemsKeepTheirPlacement(string itemId, string bone, float px, float py, float pz, float rx, float ry, float rz)
        {
            var d = Db.Find(itemId);
            Assert.IsNotNull(d, itemId);
            Assert.AreEqual(bone, d.allowedBones[0], $"{itemId}: 처음 붙는 본");
            Assert.Less(Vector3.Distance(new Vector3(px, py, pz), d.defaultPosition), 0.002f, $"{itemId}: 처음 자리 {d.defaultPosition}");
            Assert.Less(Quaternion.Angle(Quaternion.Euler(rx, ry, rz), Quaternion.Euler(d.defaultRotation)), 0.5f, $"{itemId}: 처음 회전 {d.defaultRotation}");
        }
    }
}
