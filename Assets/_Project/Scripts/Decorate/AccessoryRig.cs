using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Wonju.CharacterShared;

namespace Wonju.PaintApp
{
    /// <summary>
    /// 캐릭터에 달린 장식을 관리합니다: 달기, 고르기, 표면을 따라 옮기기, 돌리기·기울이기·크기, 처음 자리로, 빼기.
    /// 장식의 상태는 항상 규약 값(AccessoryEntry: 본 기준 pos·rot·scale)과 맞춰 두어 그대로 JSON으로 보냅니다.
    /// </summary>
    public class AccessoryRig : MonoBehaviour
    {
        public const float AngleStep = 15f;
        public const float ScaleStep = 0.1f;
        public const float MinScaleFactor = 0.5f;
        public const float MaxScaleFactor = 2f;

        // 장식을 끌어다 놓을 수 있는 본과, 그 본에 해당하는 캐릭터 부위 (부위 마스크로 판정)
        static readonly Dictionary<string, CharacterPart[]> BoneParts = new()
        {
            ["Head"] = new[] { CharacterPart.Head },
            ["Chest"] = new[] { CharacterPart.Torso },
            ["Hips"] = new[] { CharacterPart.Torso, CharacterPart.Pelvis },
            ["Left_Hand_Socket"] = new[] { CharacterPart.LeftArm },
            ["Right_Hand_Socket"] = new[] { CharacterPart.RightArm },
        };

        static readonly string[] HandSockets = { "Right_Hand_Socket", "Left_Hand_Socket" };

        [SerializeField] AccessoryDatabase database;
        [SerializeField] Transform characterRoot;
        [SerializeField] PaintCanvas canvas;
        [Tooltip("스캔 장식을 처음 달 때 가장 긴 변의 길이 (m)")]
        [SerializeField] float scanDefaultLength = 0.15f;
        [Tooltip("양손이 다 찼을 때 스캔 장식을 다는 가슴 앞 자리 (Chest 기준)")]
        [SerializeField] Vector3 scanChestPosition = new(0f, 0.06f, 0.13f);
        [Tooltip("체형이 바뀌면 몸통(엉덩이·가슴) 장식을 표면을 따라 옮깁니다. 비우면 옮기지 않습니다.")]
        [SerializeField] BodyShaper body;

        public class Placed
        {
            public AccessoryEntry Entry;     // 지금 상태 (규약 값)
            public AccessoryEntry Origin;    // 처음 달았을 때 (처음 자리로, 크기 범위 기준)
            public string DisplayName;
            public string[] AllowedBones;
            public Transform Instance;
            public Collider Collider;
            public bool IsScan => Entry.IsScan;
        }

        /// <summary>되돌리기용 상태 하나 (장식 순서 그대로). 위치는 Build 체형 기준입니다.</summary>
        public sealed class State
        {
            public readonly List<(AccessoryEntry entry, AccessoryEntry origin, string name)> Items = new();
            public float Build;
        }

        /// <summary>스캔 장식의 원본(비활성 템플릿)과 이름을 찾습니다. 세션이 ScanLibrary로 채웁니다.</summary>
        public Func<string, (GameObject template, string name)?> ScanResolver;

        readonly List<Placed> items = new();
        Placed selected;
        float fittedBuild; // 달린 장식 위치가 맞춰진 체형 (AccessoryDatabase 기본 자리는 보통 체형 0 기준)

        public IReadOnlyList<Placed> Items => items;
        public Placed Selected => selected;
        public AccessoryDatabase Database => database;
        public Transform ModelRoot => characterRoot != null ? characterRoot : transform;
        public int ScanCount => items.Count(p => p.IsScan);

        /// <summary>장식이 달리거나, 빠지거나, 바뀌거나, 선택이 바뀌면 호출됩니다.</summary>
        public event Action Changed;

        /// <summary>코인 예산 (서버 basePoints + VR 경기장에서 번 코인, PaintSession이 서버에서 받아 넣음). 바뀌면 Changed.</summary>
        public int Budget
        {
            get => budget;
            set
            {
                if (budget == value) return;
                budget = value;
                Changed?.Invoke();
            }
        }
        int budget = CharacterContract.BasePoints;

        /// <summary>붙인 장식 값의 합. 예산을 넘었으면(초기화 뒤 등) 새로 붙이기만 막고 떼기는 그대로 둡니다.</summary>
        public int TotalPrice => database != null ? CharacterContract.TotalPrice(items.Select(p => p.Entry), database.PriceOf) : 0;

        /// <summary>개수 상한만 봅니다 (안내 문구용).</summary>
        public bool CanAdd(bool scan) =>
            items.Count < CharacterContract.MaxAccessories && (!scan || ScanCount < CharacterContract.MaxScanAccessories);

        /// <summary>개수 상한 + 코인 예산.</summary>
        public bool CanAdd(bool scan, int price) => CanAdd(scan) && CharacterContract.FitsBudget(TotalPrice, price, Budget);

        // ───────────────────────── 코인 ─────────────────────────
        // 남은 코인은 따로 저장하지 않고 예산에서 지금 달린 장식 값을 빼서 계산합니다. 그래서 빼기·되돌리기·새 회차에서 항상 맞습니다.
        // 가격은 AccessoryDatabase(기본 장식)와 AccessoryDatabase.ScanPrice(스캔 장식)이며 서버도 같은 값으로 검사합니다.

        public int Coins => Budget - TotalPrice;
        public bool CanAfford(AccessoryDatabase.Definition definition) => definition != null && definition.price <= Coins;

        /// <summary>같은 장식은 하나만 달 수 있습니다.</summary>
        public Placed FindWorn(string itemId) => items.FirstOrDefault(p => p.Entry.itemId == itemId);
        public bool IsWorn(string itemId) => FindWorn(itemId) != null;

        public bool CanAddBuiltin(AccessoryDatabase.Definition definition) =>
            definition != null && !IsWorn(definition.itemId) && CanAdd(false, definition.price);

        // ───────────────────────── 달기·빼기 ─────────────────────────

        public Placed AddBuiltin(AccessoryDatabase.Definition definition)
        {
            if (!CanAddBuiltin(definition)) return null;
            var entry = definition.CreateEntry();
            // 손 장식은 처음 손이 차 있으면 빈 손에 듭니다 (양손 소켓은 같은 방향이라 자리·회전은 그대로).
            if (Array.IndexOf(HandSockets, entry.bone) >= 0 && items.Any(p => p.Entry.bone == entry.bone))
            {
                string free = definition.allowedBones.FirstOrDefault(b => Array.IndexOf(HandSockets, b) >= 0 && items.All(p => p.Entry.bone != b));
                if (free != null) entry.bone = free;
            }
            RefitEntry(entry, 0f, fittedBuild);
            return Spawn(entry, entry.Clone(), definition.displayName, definition.allowedBones, definition.prefab);
        }

        /// <summary>스캔 장식을 빈 손에, 양손이 다 찼으면 가슴 앞에 답니다. 가장 긴 변이 scanDefaultLength가 되게 줄입니다.</summary>
        public Placed AddScan(string itemId, string file, string displayName, GameObject template)
        {
            if (template == null || !CanAdd(true, AccessoryDatabase.ScanPrice) || IsWorn(itemId)) return null;
            var bounds = template.GetComponent<MeshFilter>().sharedMesh.bounds;
            float longest = Mathf.Max(bounds.size.x, Mathf.Max(bounds.size.y, bounds.size.z));
            float scale = longest > 0f ? Mathf.Clamp(scanDefaultLength / longest, 0.1f, 1f) : 1f;

            string hand = HandSockets.FirstOrDefault(h => items.All(p => p.Entry.bone != h));
            var entry = new AccessoryEntry
            {
                itemId = itemId,
                source = AccessoryEntry.SourceScan,
                file = file,
                bone = hand ?? "Chest",
                pos = hand != null ? new[] { 0f, 0f, 0f } : new[] { scanChestPosition.x, scanChestPosition.y, scanChestPosition.z },
                rot = new[] { 0f, 0f, 0f },
                scale = (float)Math.Round(scale, 4),
            };
            RefitEntry(entry, 0f, fittedBuild);
            return Spawn(entry, entry.Clone(), displayName, BoneParts.Keys.ToArray(), template);
        }

        public void Remove(Placed placed)
        {
            if (placed == null || !items.Remove(placed)) return;
            if (selected == placed) selected = null;
            Destroy(placed.Instance.gameObject);
            Changed?.Invoke();
        }

        public void Clear()
        {
            foreach (var p in items) Destroy(p.Instance.gameObject);
            items.Clear();
            selected = null;
            Changed?.Invoke();
        }

        public void Select(Placed placed)
        {
            if (selected == placed) return;
            selected = placed;
            Changed?.Invoke();
        }

        Placed Spawn(AccessoryEntry entry, AccessoryEntry origin, string displayName, string[] allowedBones, GameObject template)
        {
            var bone = CharacterContract.FindBone(characterRoot, entry.bone);
            if (bone == null || template == null)
            {
                Debug.LogWarning($"[AccessoryRig] 달 수 없음: {entry.itemId} → {entry.bone}");
                return null;
            }
            var instance = Instantiate(template).transform;
            instance.name = entry.itemId;
            instance.gameObject.SetActive(true);
            CharacterContract.Apply(entry, bone, instance);

            // 고르기용 충돌체 (프리팹에는 넣지 않으므로 여기서 붙입니다)
            var mesh = instance.GetComponent<MeshFilter>().sharedMesh;
            var box = instance.gameObject.AddComponent<BoxCollider>();
            box.center = mesh.bounds.center;
            box.size = Vector3.Max(mesh.bounds.size, Vector3.one * 0.02f);

            var placed = new Placed
            {
                Entry = entry,
                Origin = origin,
                DisplayName = displayName,
                AllowedBones = allowedBones,
                Instance = instance,
                Collider = box,
            };
            items.Add(placed);
            selected = placed;
            Changed?.Invoke();
            return placed;
        }

        // ───────────────────────── 옮기기 ─────────────────────────

        /// <summary>끄는 중: 표면의 hit 위치로 옮깁니다. 이 장식을 달 수 없는 부위면 false (자리는 그대로).</summary>
        public bool TryMoveTo(Placed placed, RaycastHit hit)
        {
            var part = canvas.PartAt(hit.textureCoord);
            Transform best = null;
            float bestDistance = float.MaxValue;
            foreach (var boneName in placed.AllowedBones)
            {
                if (!BoneParts.TryGetValue(boneName, out var parts) || Array.IndexOf(parts, part) < 0) continue;
                var bone = CharacterContract.FindBone(characterRoot, boneName);
                if (bone == null) continue;
                float d = Vector3.Distance(bone.position, hit.point);
                if (d < bestDistance)
                {
                    bestDistance = d;
                    best = bone;
                }
            }
            if (best == null) return false;

            var instance = placed.Instance;
            bool socket = Array.IndexOf(HandSockets, best.name) >= 0;
            if (instance.parent != best)
            {
                instance.SetParent(best, true);
                // 손에 쥐는 장식은 손 방향 기준의 처음 회전을 씁니다 (양손 소켓은 같은 방향).
                if (socket && Array.IndexOf(HandSockets, placed.Origin.bone) >= 0)
                    instance.localRotation = Quaternion.Euler(placed.Origin.rot[0], placed.Origin.rot[1], placed.Origin.rot[2]);
            }
            if (socket) instance.localPosition = Vector3.zero;
            else instance.position = hit.point;
            Sync(placed, false);
            return true;
        }

        /// <summary>끌기를 마쳤을 때 호출합니다 (상태 변경 알림).</summary>
        public void CommitMove(Placed placed) => Sync(placed, true);

        /// <summary>본을 유지하며 기즈모의 로컬 변환을 적용하고 규약 값과 동기화합니다.</summary>
        public bool TrySetTransform(Placed placed, Vector3 localPosition, Quaternion localRotation, float scale, bool notify)
        {
            if (placed == null || !items.Contains(placed) || placed.Instance == null || placed.Origin == null
                || !TransformGizmoMath.IsFinite(localPosition) || !TransformGizmoMath.IsFinite(localRotation)
                || !TransformGizmoMath.IsFinite(scale) || scale <= 0
                || Quaternion.Dot(localRotation, localRotation) < 1e-8f) return false;
            float minimum = placed.Origin.scale * MinScaleFactor;
            float maximum = placed.Origin.scale * MaxScaleFactor;
            if (!TransformGizmoMath.IsFinite(minimum) || !TransformGizmoMath.IsFinite(maximum)) return false;
            placed.Instance.SetLocalPositionAndRotation(localPosition, localRotation.normalized);
            placed.Instance.localScale = Vector3.one * Mathf.Clamp(scale, minimum, maximum);
            Sync(placed, notify);
            return true;
        }

        public bool CanAttachTo(Placed placed, string boneName) =>
            placed != null && items.Contains(placed) && placed.Instance != null && placed.AllowedBones != null
            && Array.IndexOf(placed.AllowedBones, boneName) >= 0 && CharacterContract.FindBone(characterRoot, boneName) != null;

        /// <summary>보이는 위치와 방향을 유지하며 따라갈 본을 바꿉니다.</summary>
        public bool TrySetBone(Placed placed, string boneName)
        {
            if (!CanAttachTo(placed, boneName)) return false;
            var bone = CharacterContract.FindBone(characterRoot, boneName);
            if (placed.Instance.parent == bone) return false;
            float scale = placed.Instance.localScale.x;
            placed.Instance.SetParent(bone, true);
            placed.Instance.localScale = Vector3.one * scale;
            Sync(placed, true);
            return true;
        }

        // ───────────────────────── 패널 버튼 ─────────────────────────

        public void Rotate(Placed placed, float yawSteps, float tiltSteps)
        {
            if (placed == null) return;
            placed.Instance.localRotation *= Quaternion.Euler(tiltSteps * AngleStep, yawSteps * AngleStep, 0f);
            Sync(placed, true);
        }

        public void Scale(Placed placed, int steps)
        {
            if (placed == null) return;
            float origin = placed.Origin.scale;
            float scale = Mathf.Clamp(placed.Instance.localScale.x + steps * ScaleStep * origin, origin * MinScaleFactor, origin * MaxScaleFactor);
            placed.Instance.localScale = Vector3.one * scale;
            Sync(placed, true);
        }

        public bool CanScale(Placed placed, int steps)
        {
            if (placed == null) return false;
            float origin = placed.Origin.scale, current = placed.Instance.localScale.x;
            return steps > 0 ? current < origin * MaxScaleFactor - 1e-4f : current > origin * MinScaleFactor + 1e-4f;
        }

        public void ResetPlacement(Placed placed)
        {
            if (placed == null) return;
            var bone = CharacterContract.FindBone(characterRoot, placed.Origin.bone);
            CharacterContract.Apply(placed.Origin, bone, placed.Instance);
            Sync(placed, true);
        }

        void Sync(Placed placed, bool notify)
        {
            CharacterContract.Capture(placed.Instance, placed.Entry);
            if (notify) Changed?.Invoke();
        }

        // ───────────────────────── 체형 따라가기 ─────────────────────────
        // 체형 셰이프(CharacterBodyBaker)는 몸통을 본 축에서 바깥으로 넓히고 본은 그대로 둡니다. 그래서 몸통에 붙은 장식은
        // 그대로 두면 통통한 체형에 묻히고(엉덩이 뒤 약 5.5cm) 날씬한 체형에서 뜹니다. 체형이 바뀔 때 몸통 축에서의
        // 거리를 표면과 같은 비율로 늘이거나 줄여 따라가게 합니다. 보내는 pos는 이렇게 옮긴 값이라 VR 앱은 바꿀 것이 없습니다.

        /// <summary>체형 1(-1)·5(1)에서 몸통 표면이 축에서 멀어지는 비율 - 1. 색칠 앱에서 잰 값 (엉덩이 뒤: 0.081 / 0.110 / 0.165m).</summary>
        public const float ChubbySpread = 0.5f, SlimSpread = 0.26f;
        static readonly string[] TorsoBones = { "Hips", "Chest" };

        void OnEnable()
        {
            if (body == null) return;
            body.Changed += OnBodyChanged;
            OnBodyChanged();
        }

        void OnDisable()
        {
            if (body != null) body.Changed -= OnBodyChanged;
        }

        void OnBodyChanged()
        {
            float build = body.Build;
            if (Mathf.Approximately(build, fittedBuild)) return;
            foreach (var p in items)
            {
                RefitEntry(p.Origin, fittedBuild, build);
                if (!IsTorsoBone(p.Instance.parent != null ? p.Instance.parent.name : null)) continue;
                p.Instance.position = ModelRoot.TransformPoint(FitToBuild(ModelRoot.InverseTransformPoint(p.Instance.position), TorsoAxis(), NeckHeight(), fittedBuild, build));
                CharacterContract.Capture(p.Instance, p.Entry);
            }
            fittedBuild = build;
            if (items.Count > 0) Changed?.Invoke();
        }

        static bool IsTorsoBone(string bone) => bone != null && Array.IndexOf(TorsoBones, bone) >= 0;

        /// <summary>몸통 축이 지나는 점 (캐릭터 기준 좌표, Hips 본).</summary>
        Vector3 TorsoAxis()
        {
            var hips = CharacterContract.FindBone(characterRoot, "Hips");
            return hips != null ? ModelRoot.InverseTransformPoint(hips.position) : Vector3.zero;
        }

        float NeckHeight()
        {
            var neck = CharacterContract.FindBone(characterRoot, "Neck");
            return neck != null ? ModelRoot.InverseTransformPoint(neck.position).y : float.PositiveInfinity;
        }

        /// <summary>규약 값 하나를 fromBuild 체형 자리에서 toBuild 체형 자리로 옮깁니다 (몸통 본만).</summary>
        void RefitEntry(AccessoryEntry entry, float fromBuild, float toBuild)
        {
            if (entry == null || entry.pos == null || entry.pos.Length < 3 || !IsTorsoBone(entry.bone) || Mathf.Approximately(fromBuild, toBuild)) return;
            var bone = CharacterContract.FindBone(characterRoot, entry.bone);
            if (bone == null) return;
            var point = ModelRoot.InverseTransformPoint(bone.TransformPoint(new Vector3(entry.pos[0], entry.pos[1], entry.pos[2])));
            var local = bone.InverseTransformPoint(ModelRoot.TransformPoint(FitToBuild(point, TorsoAxis(), NeckHeight(), fromBuild, toBuild)));
            entry.pos = new[] { (float)Math.Round(local.x, 4), (float)Math.Round(local.y, 4), (float)Math.Round(local.z, 4) };
        }

        /// <summary>체형별 몸통 굵기 비율 (보통 = 1). 목 근처는 머리가 고정이라 덜 부풉니다.</summary>
        public static float Spread(float build, float height, float neckHeight)
        {
            // 목 아래 3cm부터 목 위 3cm까지 점점 줄어듦 (잰 값: 0.62m 약 1.4배, 0.66m 약 1.1배)
            float weight = Mathf.Clamp01((neckHeight + 0.03f - height) / 0.09f);
            return 1f + weight * (build >= 0f ? ChubbySpread * build : SlimSpread * build);
        }

        /// <summary>캐릭터 기준 좌표의 점을 fromBuild 체형 표면 자리에서 toBuild 체형 자리로 옮깁니다 (세로 몸통 축에서의 거리만 바뀜).</summary>
        public static Vector3 FitToBuild(Vector3 point, Vector3 axis, float neckHeight, float fromBuild, float toBuild)
        {
            float ratio = Spread(toBuild, point.y, neckHeight) / Spread(fromBuild, point.y, neckHeight);
            return new Vector3(axis.x + (point.x - axis.x) * ratio, point.y, axis.z + (point.z - axis.z) * ratio);
        }

        // ───────────────────────── 내보내기·되돌리기 ─────────────────────────

        public List<AccessoryEntry> ToEntries() => items.Select(p => p.Entry.Clone()).ToList();

        public State Snapshot()
        {
            var state = new State { Build = fittedBuild };
            foreach (var p in items) state.Items.Add((p.Entry.Clone(), p.Origin.Clone(), p.DisplayName));
            return state;
        }

        /// <summary>저장한 상태로 되돌립니다. 템플릿을 찾을 수 없는 장식(지워진 스캔 등)은 건너뜁니다.</summary>
        public void Restore(State state)
        {
            foreach (var p in items) Destroy(p.Instance.gameObject);
            items.Clear();
            selected = null;
            foreach (var (saved, savedOrigin, name) in state.Items)
            {
                // 저장한 뒤 체형이 바뀌었으면 지금 체형에 맞춰 옮깁니다.
                var entry = saved.Clone();
                var origin = savedOrigin.Clone();
                RefitEntry(entry, state.Build, fittedBuild);
                RefitEntry(origin, state.Build, fittedBuild);
                if (entry.IsScan)
                {
                    var scan = ScanResolver?.Invoke(entry.itemId);
                    if (scan.HasValue) Spawn(entry, origin, name, BoneParts.Keys.ToArray(), scan.Value.template);
                }
                else
                {
                    var definition = database.Find(entry.itemId);
                    if (definition != null) Spawn(entry, origin, name, definition.allowedBones, definition.prefab);
                }
            }
            selected = null;
            Changed?.Invoke();
        }

        /// <summary>화면 광선에 가장 먼저 맞는 장식.</summary>
        public Placed Pick(Ray ray, out float distance)
        {
            Placed best = null;
            distance = float.MaxValue;
            foreach (var p in items)
            {
                if (p.Collider.Raycast(ray, out var hit, 100f) && hit.distance < distance)
                {
                    distance = hit.distance;
                    best = p;
                }
            }
            return best;
        }
    }
}
