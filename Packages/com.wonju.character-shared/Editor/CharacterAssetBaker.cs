using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace Wonju.CharacterShared.Editor
{
    /// <summary>
    /// 베이스 캐릭터에서 부위 마스크와 기본 컬러 텍스처를 만들고 UV 겹침을 검사합니다.
    ///
    /// 부위는 뼈대로 정합니다. 본마다 그 둘레 살의 두께만 한 캡슐(원기둥 + 끝)을 만들고, 표면의 각 점은 캡슐 표면이
    /// 가장 가까운 본의 부위가 됩니다. 관절에서 이어지는 캡슐 끝은 평평하게 잘라 목·허리·소매선이 뼈에 수직인 곧은 선이 되고,
    /// 겨드랑이·목과 어깨 사이처럼 두 부위가 비스듬히 만나는 곳은 두 캡슐의 중간을 따라 매끈한 곡선이 됩니다.
    /// (스킨 가중치는 쓰지 않습니다. 저폴리 메쉬의 가중치는 정점마다 끊겨 경계가 지그재그·속옷 모양이 됐습니다.)
    ///
    /// 마스크 R = 부위, G = 가장 가까운 다른 채우기 묶음의 부위, B = 그 경계까지의 거리(2cm = 255).
    /// 채우기 셰이더가 G·B로 경계를 텍셀보다 촘촘하게 되살려 계단 없이 칠합니다.
    /// 캐릭터를 바꾸면 메뉴를 다시 실행합니다.
    /// </summary>
    public static class CharacterAssetBaker
    {
        public const string PackageRoot = "Packages/com.wonju.character-shared/Runtime";
        public const string ModelPath = PackageRoot + "/Models/character_vr_paint3d.fbx";
        public const string MaskPath = PackageRoot + "/Textures/Masks/PartMask.png";
        public const string DefaultTexturePath = PackageRoot + "/Textures/DefaultColor.png";
        const string DebugDir = "Temp/CharacterBake";
        const int DilatePixels = 4;
        const float InteriorMarginPx = 0.5f;
        const int ColorSubsamples = 4;
        /// <summary>경계까지 거리(m)를 마스크 B(0~1)로 바꾸는 배율: 2cm면 1. 경계 근처만 정밀하면 됩니다.</summary>
        const float MarginPerMeter = 50f;
        /// <summary>경계에서 이보다 먼 텍셀은 하위 샘플을 나눠 볼 필요가 없습니다 (텍셀 한 변 약 1.6mm의 3배 남짓).</summary>
        const float BoundaryTexelMeters = 0.005f;

        /// <summary>
        /// 본 하나의 캡슐. A→B 축, 반지름 Radius. 관절로 이어지는 끝은 평면(CutA·CutB)으로 자릅니다: 부위가 바뀌는 관절은 자식 본
        /// 방향(부모 캡슐 끝과 자식 캡슐 시작이 같은 평면), 같은 부위 안의 관절은 자기 축 방향. 둥근 끝이 이웃 부위(가슴 캡슐이
        /// 목, 머리 캡슐이 어깨)를 덮지 않게 합니다. 점수는 둥근 캡슐 거리와 평면 너머 거리 중 큰 값이라 어디서나 연속입니다.
        /// </summary>
        readonly struct Segment
        {
            public readonly int Part, Bone;
            public readonly Vector3 A, B;
            /// <summary>자르는 평면의 법선(바깥 = 다른 부위 쪽). 0이면 자르지 않음.</summary>
            public readonly Vector3 CutA, CutB;
            public readonly float Radius;
            /// <summary>
            /// 같은 부위 안의 관절에서 평면을 관절보다 이만큼 바깥으로 둡니다: 그 본에 묶인 정점이 관절 너머로 나온 만큼
            /// (머리 본 아래로 내려온 턱 밑). 부위가 바뀌는 관절은 0이라 부모·자식이 정확히 같은 평면을 씁니다.
            /// </summary>
            public readonly float SlackA, SlackB;

            public Segment(int part, int bone, Vector3 a, Vector3 b, Vector3 cutA, Vector3 cutB, float radius = 0f, float slackA = 0f, float slackB = 0f)
            {
                Part = part; Bone = bone; A = a; B = b; CutA = cutA; CutB = cutB; Radius = radius; SlackA = slackA; SlackB = slackB;
            }

            public Segment With(float radius, float slackA, float slackB) => new(Part, Bone, A, B, CutA, CutB, radius, slackA, slackB);

            /// <summary>축(선분)까지의 거리와 축 위 위치 t(0=A, 1=B).</summary>
            public float AxisDistance(Vector3 p, out float t)
            {
                var ab = B - A;
                t = Vector3.Dot(p - A, ab) / Mathf.Max(ab.sqrMagnitude, 1e-12f);
                return (p - (A + ab * Mathf.Clamp01(t))).magnitude;
            }

            /// <summary>캡슐 표면까지의 부호 거리(안쪽 음수)와 자르는 평면 너머 거리 중 큰 값.</summary>
            public float Score(Vector3 p)
            {
                float score = AxisDistance(p, out _) - Radius;
                if (CutA != Vector3.zero) score = Mathf.Max(score, Vector3.Dot(A - p, CutA) - SlackA);
                if (CutB != Vector3.zero) score = Mathf.Max(score, Vector3.Dot(p - B, CutB) - SlackB);
                return score;
            }
        }

        /// <summary>
        /// 가중치가 있는 본마다 자식 본 쪽으로 캡슐을 만듭니다(자식이 여럿이면 여러 개). 끝 본(머리·발 등)은 그 본에 주로 묶인
        /// 정점들의 중심 너머까지 늘입니다. 반지름은 그 본에 주로 묶인 정점들이 축에서 떨어진 거리의 중앙값입니다.
        /// </summary>
        static Segment[] BuildSegments(Transform[] bones, Matrix4x4[] bindposes, int[] bonePart, BoneWeight[] weights, Vector3[] positions)
        {
            int n = bones.Length;
            var used = new bool[n];
            var dominant = new int[weights.Length];
            for (int v = 0; v < weights.Length; v++)
            {
                var w = weights[v];
                if (w.weight0 > 0) used[w.boneIndex0] = true;
                if (w.weight1 > 0) used[w.boneIndex1] = true;
                if (w.weight2 > 0) used[w.boneIndex2] = true;
                if (w.weight3 > 0) used[w.boneIndex3] = true;
                dominant[v] = w.boneIndex0; // Unity는 가중치 큰 순으로 정렬해 둠
            }
            Vector3 Pos(int b) => bindposes[b].inverse.GetColumn(3);
            int Parent(int b) => bones[b].parent == null ? -1 : System.Array.IndexOf(bones, bones[b].parent);

            // 본마다 캡슐 끝점들: 가중치가 있는 자식 본들, 없으면(머리·발·손) 주로 묶인 정점 중심 너머
            var ends = new List<Vector3>[n];
            for (int b = 0; b < n; b++)
            {
                if (!used[b]) continue;
                ends[b] = new List<Vector3>();
                for (int c = 0; c < n; c++)
                    if (used[c] && Parent(c) == b) ends[b].Add(Pos(c));
                if (ends[b].Count > 0) continue;
                var sum = Vector3.zero;
                int count = 0;
                for (int v = 0; v < positions.Length; v++)
                    if (dominant[v] == b) { sum += positions[v]; count++; }
                if (count == 0) continue;
                var end = Pos(b) + 2f * (sum / count - Pos(b));
                if ((end - Pos(b)).sqrMagnitude >= 1e-6f) ends[b].Add(end);
            }
            // 관절 평면의 법선 = 자식 부위 본의 방향 (부모 캡슐의 끝과 자식 캡슐의 시작이 같은 평면으로 잘림)
            Vector3 Direction(int b) => ends[b] != null && ends[b].Count > 0 ? (ends[b][0] - Pos(b)).normalized : Vector3.zero;

            var segments = new List<Segment>();
            var sameA = new List<bool>();
            var sameB = new List<bool>();
            for (int b = 0; b < n; b++)
            {
                if (ends[b] == null) continue;
                int parent = Parent(b);
                bool cutA = parent >= 0 && used[parent];
                bool parentSame = cutA && bonePart[parent] == bonePart[b];
                for (int c = 0; c < n; c++)
                {
                    if (!used[c] || Parent(c) != b) continue;
                    var axis = (Pos(c) - Pos(b)).normalized;
                    var cutB = bonePart[c] != bonePart[b] ? Direction(c) : axis;
                    segments.Add(new Segment(bonePart[b], b, Pos(b), Pos(c), cutA ? axis : Vector3.zero, cutB));
                    sameA.Add(parentSame);
                    sameB.Add(bonePart[c] == bonePart[b]);
                }
                if (ends[b].Count == 1 && !segments.Any(s => s.Bone == b))
                {
                    segments.Add(new Segment(bonePart[b], b, Pos(b), ends[b][0], cutA ? Direction(b) : Vector3.zero, Vector3.zero));
                    sameA.Add(parentSame);
                    sameB.Add(false);
                }
            }

            // 반지름: 정점을 주 본의 캡슐 중 가장 가까운 축에 배정하고, 축 옆(끝 너머가 아닌)에 있는 것들의 거리 중앙값
            var distances = segments.Select(_ => new List<float>()).ToArray();
            var fallback = segments.Select(_ => new List<float>()).ToArray();
            var slackA = new float[segments.Count];
            var slackB = new float[segments.Count];
            for (int v = 0; v < positions.Length; v++)
            {
                int best = -1;
                float bestDistance = float.MaxValue, bestT = 0f;
                for (int s = 0; s < segments.Count; s++)
                {
                    if (segments[s].Bone != dominant[v]) continue;
                    float d = segments[s].AxisDistance(positions[v], out float t);
                    if (d < bestDistance) { bestDistance = d; best = s; bestT = t; }
                }
                if (best < 0) continue;
                fallback[best].Add(bestDistance);
                var seg = segments[best];
                if (sameA[best]) slackA[best] = Mathf.Max(slackA[best], Vector3.Dot(seg.A - positions[v], seg.CutA));
                if (sameB[best]) slackB[best] = Mathf.Max(slackB[best], Vector3.Dot(positions[v] - seg.B, seg.CutB));
                if (bestT >= 0f && bestT <= 1f) distances[best].Add(bestDistance);
            }
            for (int s = 0; s < segments.Count; s++)
            {
                var list = distances[s].Count >= 3 ? distances[s] : fallback[s];
                float radius = 0.03f;
                if (list.Count > 0)
                {
                    list.Sort();
                    radius = list[list.Count / 2];
                }
                segments[s] = segments[s].With(radius, slackA[s], slackB[s]);
            }
            return segments.ToArray();
        }

        [MenuItem("Tools/Character/Bake Part Mask and Default Texture")]
        static void BakeMenu() => Debug.Log(Bake(ModelPath));

        public static string Bake(string modelPath)
        {
            int size = CharacterParts.TextureSize;
            ConfigureModel(modelPath);
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(modelPath);
            var smr = model.GetComponentInChildren<SkinnedMeshRenderer>();
            var mesh = smr.sharedMesh;
            var uv = mesh.uv;
            var tris = mesh.triangles;
            var bones = smr.bones;
            var positions = mesh.vertices;

            const int partCount = (int)CharacterParts.MaxPart + 1;
            var bonePart = bones.Select(b => (int)CharacterParts.FromBoneName(b.name)).ToArray();
            var segments = BuildSegments(bones, mesh.bindposes, bonePart, mesh.boneWeights, positions);

            var ids = new byte[size * size];
            var secondIds = new byte[size * size];
            var margins = new byte[size * size];
            var interiorHits = new byte[size * size];
            var colorSum = new Vector3[size * size];
            var colorSamples = new int[size * size];
            var raster = new TriangleRaster(size, partCount, positions, segments, ids, secondIds, margins, interiorHits, colorSum, colorSamples);
            for (int t = 0; t < tris.Length; t += 3)
                raster.Draw(tris[t], tris[t + 1], tris[t + 2], uv);

            var pixelsPerPart = new int[partCount];
            for (int i = 0; i < ids.Length; i++)
                if (raster.Covered[i]) pixelsPerPart[ids[i]]++;

            int covered = raster.Covered.Count(c => c);
            int interior = interiorHits.Count(h => h >= 1);
            int overlap = interiorHits.Count(h => h >= 2);
            SaveDebugImage(ids, raster.Covered, interiorHits, size);

            // 경계 텍셀은 하위 샘플의 평균색이라 기본 텍스처의 부위 경계도 계단 없이 부드럽습니다.
            var colors = new Color32[size * size];
            var colorFilled = new bool[size * size];
            for (int i = 0; i < colors.Length; i++)
            {
                if (colorSamples[i] == 0) continue;
                var c = colorSum[i] / colorSamples[i];
                colors[i] = new Color32((byte)Mathf.RoundToInt(c.x), (byte)Mathf.RoundToInt(c.y), (byte)Mathf.RoundToInt(c.z), 255);
                colorFilled[i] = true;
            }
            Dilate(colors, colorFilled, size, DilatePixels);
            for (int i = 0; i < colors.Length; i++)
                if (!colorFilled[i]) colors[i] = CharacterParts.DefaultColor(CharacterPart.None);

            var mask = new Color32[size * size];
            var maskFilled = new bool[size * size];
            for (int i = 0; i < ids.Length; i++)
            {
                if (ids[i] == 0) continue;
                mask[i] = new Color32(CharacterParts.Encode((CharacterPart)ids[i]), CharacterParts.Encode((CharacterPart)secondIds[i]), margins[i], 255);
                maskFilled[i] = true;
            }
            Dilate(mask, maskFilled, size, DilatePixels);
            for (int i = 0; i < mask.Length; i++)
                if (!maskFilled[i]) mask[i] = new Color32(0, 0, 0, 255);

            WritePng(MaskPath, mask, size);
            WritePng(DefaultTexturePath, colors, size);
            ConfigureMask(MaskPath);
            ConfigureColor(DefaultTexturePath);

            var report = new StringBuilder();
            report.AppendLine($"[CharacterAssetBaker] {Path.GetFileName(modelPath)}: 삼각형 {tris.Length / 3}, 텍스처 {size}px");
            report.AppendLine($"UV 사용 면적 {100f * covered / ids.Length:F1}%, 겹침 {overlap}px ({100f * overlap / Mathf.Max(1, interior):F2}% of interior)");
            for (int p = 1; p < partCount; p++)
                report.AppendLine($"  {(CharacterPart)p}: {100f * pixelsPerPart[p] / ids.Length:F1}%");
            report.Append("캡슐: ");
            foreach (var s in segments)
                report.Append($"{bones[s.Bone].name}({(CharacterPart)s.Part}) r{s.Radius * 100f:0.0}cm"
                              + (s.SlackA > 0f ? $" A+{s.SlackA * 100f:0.0}" : "") + (s.SlackB > 0f ? $" B+{s.SlackB * 100f:0.0}" : "") + "  ");
            report.AppendLine();
            report.Append($"디버그 이미지: {DebugDir}/uv_overlap.png (빨강 = 겹침)");
            return report.ToString();
        }

        sealed class TriangleRaster
        {
            readonly int size;
            readonly Vector3[] positions;
            readonly Segment[] segments;
            readonly byte[] ids, secondIds, margins, interiorHits;
            readonly Vector3[] colorSum;
            readonly int[] colorSamples;
            readonly Vector3[] partColors;
            /// <summary>텍셀이 어느 삼각형 안에 있으면 true (padding 제외).</summary>
            public readonly bool[] Covered;
            readonly float[] padDistance;

            public TriangleRaster(int size, int partCount, Vector3[] positions, Segment[] segments,
                byte[] ids, byte[] secondIds, byte[] margins, byte[] interiorHits, Vector3[] colorSum, int[] colorSamples)
            {
                this.size = size;
                this.positions = positions;
                this.segments = segments;
                this.ids = ids;
                this.secondIds = secondIds;
                this.margins = margins;
                this.interiorHits = interiorHits;
                this.colorSum = colorSum;
                this.colorSamples = colorSamples;
                Covered = new bool[size * size];
                padDistance = new float[size * size];
                System.Array.Fill(padDistance, float.MaxValue);
                partColors = new Vector3[partCount];
                for (int p = 0; p < partCount; p++)
                {
                    Color32 c = CharacterParts.DefaultColor((CharacterPart)p);
                    partColors[p] = new Vector3(c.r, c.g, c.b);
                }
            }

            public void Draw(int i0, int i1, int i2, Vector2[] uv)
            {
                Vector2 a = uv[i0] * size, b = uv[i1] * size, c = uv[i2] * size;
                float area = Edge(a, b, c);
                if (Mathf.Abs(area) < 1e-6f) return;
                if (area < 0) { (b, c) = (c, b); (i1, i2) = (i2, i1); area = -area; }
                float lab = (b - a).magnitude, lbc = (c - b).magnitude, lca = (a - c).magnitude;
                var tangent = (positions[i1] - positions[i0]).normalized;
                var normal = Vector3.Cross(positions[i1] - positions[i0], positions[i2] - positions[i0]).normalized;
                var bitangent = Vector3.Cross(normal, tangent);

                // UV 섬 바깥 DilatePixels까지도 삼각형을 연장해 부위·거리를 계산합니다(padding). 이웃 텍셀을 복사해 채우면
                // 거리 값이 이음새에서 끊겨, 경계선이 이음새를 지나는 곳(어깨 위 등)에 계단·돌기가 생깁니다.
                int minX = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(a.x, b.x, c.x)) - DilatePixels);
                int maxX = Mathf.Min(size - 1, Mathf.CeilToInt(Mathf.Max(a.x, b.x, c.x)) + DilatePixels);
                int minY = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(a.y, b.y, c.y)) - DilatePixels);
                int maxY = Mathf.Min(size - 1, Mathf.CeilToInt(Mathf.Max(a.y, b.y, c.y)) + DilatePixels);

                for (int y = minY; y <= maxY; y++)
                for (int x = minX; x <= maxX; x++)
                {
                    int i = y * size + x;
                    var p = new Vector2(x + 0.5f, y + 0.5f);
                    float e0 = Edge(b, c, p), e1 = Edge(c, a, p), e2 = Edge(a, b, p);
                    float outside = Mathf.Max(-e0 / lbc, Mathf.Max(-e1 / lca, -e2 / lab)); // 삼각형 밖 거리(px), 안이면 ≤ 0
                    if (outside > DilatePixels) continue;
                    // 텍셀 중심(삼각형 밖이면 연장한 위치)의 부위. 경계에서 멀면 텍셀 전체가 같은 부위입니다.
                    Classify(Interpolate(i0, i1, i2, e0 / area, e1 / area, e2 / area), tangent, bitangent, out int best, out int second, out float distance);
                    bool nearBoundary = distance < BoundaryTexelMeters;

                    // 기본색: 텍셀 안 4×4 지점마다 부위를 정해 평균 (경계 안티에일리어싱)
                    for (int sy = 0; sy < ColorSubsamples; sy++)
                    for (int sx = 0; sx < ColorSubsamples; sx++)
                    {
                        var s = new Vector2(x + (sx + 0.5f) / ColorSubsamples, y + (sy + 0.5f) / ColorSubsamples);
                        float s0 = Edge(b, c, s), s1 = Edge(c, a, s), s2 = Edge(a, b, s);
                        if (s0 < 0 || s1 < 0 || s2 < 0) continue;
                        int part = best;
                        if (nearBoundary) Classify(Interpolate(i0, i1, i2, s0 / area, s1 / area, s2 / area), Vector3.zero, Vector3.zero, out part, out _, out _);
                        colorSum[i] += partColors[part];
                        colorSamples[i]++;
                    }

                    // 삼각형 안이면 항상, 바깥(padding)이면 아직 더 가까운 삼각형이 쓰지 않았을 때만 씁니다.
                    if (outside > 0f && outside >= padDistance[i]) continue;
                    ids[i] = (byte)best;
                    secondIds[i] = (byte)second;
                    margins[i] = (byte)Mathf.RoundToInt(Mathf.Clamp01(distance * MarginPerMeter) * 255f);
                    if (outside > 0f) { padDistance[i] = outside; continue; }
                    padDistance[i] = 0f;
                    Covered[i] = true;
                    if (e0 / lbc > InteriorMarginPx && e1 / lca > InteriorMarginPx && e2 / lab > InteriorMarginPx && interiorHits[i] < 255)
                        interiorHits[i]++;
                }
            }

            Vector3 Interpolate(int i0, int i1, int i2, float w0, float w1, float w2) =>
                w0 * positions[i0] + w1 * positions[i1] + w2 * positions[i2];

            /// <summary>
            /// 캡슐 점수가 가장 낮은 부위(best)와 다른 채우기 묶음 중 가장 낮은 부위(second), 표면을 따라 두 묶음 경계까지의
            /// 거리(m)를 구합니다. 거리는 f = (second 묶음 점수 − best 묶음 점수)를 표면 방향 기울기로 나눈 값이라(1차 근사),
            /// UV 이음새 양쪽 섬이 같은 경계 위치를 가리킵니다. tangent가 0이면 거리를 계산하지 않습니다(하위 샘플).
            /// </summary>
            void Classify(Vector3 position, Vector3 tangent, Vector3 bitangent, out int best, out int second, out float distance)
            {
                best = (int)CharacterPart.Torso;
                float bestScore = GroupScore(position, -1, ref best);
                second = best;
                float secondScore = GroupScore(position, best, ref second);
                distance = 1f;
                if (second == best || tangent == Vector3.zero) return;
                float f = secondScore - bestScore;
                if (f > 0.1f) { distance = f * 0.5f; return; } // 기울기는 2 이하라 어차피 2cm(B 최대) 넘음
                const float h = 0.002f;
                int b = best, c = second;
                float F(Vector3 q) => GroupScore(q, c) - GroupScore(q, b);
                float gx = (F(position + tangent * h) - F(position - tangent * h)) / (2f * h);
                float gy = (F(position + bitangent * h) - F(position - bitangent * h)) / (2f * h);
                distance = f / Mathf.Max(Mathf.Sqrt(gx * gx + gy * gy), 0.25f);
            }

            /// <summary>exclude 묶음을 뺀 캡슐 중 가장 낮은 점수와 그 부위.</summary>
            float GroupScore(Vector3 position, int exclude, ref int part)
            {
                float bestScore = float.MaxValue;
                foreach (var s in segments)
                {
                    if (exclude > 0 && CharacterParts.InFillGroup((CharacterPart)exclude, (CharacterPart)s.Part)) continue;
                    float score = s.Score(position);
                    if (score < bestScore) { bestScore = score; part = s.Part; }
                }
                return bestScore;
            }

            /// <summary>member와 같은 채우기 묶음 캡슐 중 가장 낮은 점수.</summary>
            float GroupScore(Vector3 position, int member)
            {
                float bestScore = float.MaxValue;
                foreach (var s in segments)
                    if (CharacterParts.InFillGroup((CharacterPart)member, (CharacterPart)s.Part))
                        bestScore = Mathf.Min(bestScore, s.Score(position));
                return bestScore;
            }
        }

        static float Edge(Vector2 a, Vector2 b, Vector2 p) => (b.x - a.x) * (p.y - a.y) - (b.y - a.y) * (p.x - a.x);

        /// <summary>UV 아일랜드 바깥 픽셀을 이웃 픽셀로 채워 이음새에서 배경이 비치지 않게 합니다.</summary>
        static void Dilate(Color32[] pixels, bool[] filled, int size, int iterations)
        {
            var nextFilled = new bool[filled.Length];
            for (int it = 0; it < iterations; it++)
            {
                System.Array.Copy(filled, nextFilled, filled.Length);
                for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    int i = y * size + x;
                    if (filled[i]) continue;
                    for (int dy = -1; dy <= 1 && !nextFilled[i]; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int nx = x + dx, ny = y + dy;
                        if (nx < 0 || ny < 0 || nx >= size || ny >= size) continue;
                        int n = ny * size + nx;
                        if (!filled[n]) continue;
                        pixels[i] = pixels[n];
                        nextFilled[i] = true;
                        break;
                    }
                }
                System.Array.Copy(nextFilled, filled, filled.Length);
            }
        }

        static void SaveDebugImage(byte[] ids, bool[] covered, byte[] interiorHits, int size)
        {
            var pixels = new Color32[size * size];
            for (int i = 0; i < pixels.Length; i++)
            {
                if (interiorHits[i] >= 2) pixels[i] = new Color32(255, 0, 0, 255);
                else if (covered[i])
                {
                    var c = CharacterParts.DefaultColor((CharacterPart)ids[i]);
                    pixels[i] = new Color32((byte)(c.r * 0.7f), (byte)(c.g * 0.7f), (byte)(c.b * 0.7f), 255);
                }
                else pixels[i] = new Color32(20, 20, 20, 255);
            }
            Directory.CreateDirectory(DebugDir);
            File.WriteAllBytes(Path.Combine(DebugDir, "uv_overlap.png"), ToPng(pixels, size));
        }

        static byte[] ToPng(Color32[] pixels, int size)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            tex.SetPixels32(pixels);
            tex.Apply();
            var png = tex.EncodeToPNG();
            Object.DestroyImmediate(tex);
            return png;
        }

        static void WritePng(string assetPath, Color32[] pixels, int size)
        {
            File.WriteAllBytes(Path.GetFullPath(assetPath), ToPng(pixels, size));
            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceSynchronousImport);
        }

        /// <summary>런타임 MeshCollider·BakeMesh용으로 읽기 가능하게 하고, 내장 머티리얼과 애니메이션은 쓰지 않습니다.</summary>
        static void ConfigureModel(string path)
        {
            var imp = (ModelImporter)AssetImporter.GetAtPath(path);
            if (imp.isReadable && imp.materialImportMode == ModelImporterMaterialImportMode.None && !imp.importAnimation)
                return;
            imp.isReadable = true;
            imp.materialImportMode = ModelImporterMaterialImportMode.None;
            imp.importAnimation = false;
            imp.SaveAndReimport();
        }

        static void ConfigureMask(string path)
        {
            var imp = (TextureImporter)AssetImporter.GetAtPath(path);
            imp.textureType = TextureImporterType.Default;
            imp.sRGBTexture = false;
            imp.mipmapEnabled = false;
            imp.filterMode = FilterMode.Point;
            imp.wrapMode = TextureWrapMode.Clamp;
            imp.textureCompression = TextureImporterCompression.Uncompressed;
            imp.isReadable = true;
            imp.npotScale = TextureImporterNPOTScale.None;
            imp.maxTextureSize = CharacterParts.TextureSize;
            imp.SaveAndReimport();
        }

        static void ConfigureColor(string path)
        {
            var imp = (TextureImporter)AssetImporter.GetAtPath(path);
            imp.textureType = TextureImporterType.Default;
            imp.sRGBTexture = true;
            imp.mipmapEnabled = true;
            imp.wrapMode = TextureWrapMode.Clamp;
            imp.textureCompression = TextureImporterCompression.Uncompressed;
            imp.maxTextureSize = CharacterParts.TextureSize;
            imp.SaveAndReimport();
        }
    }
}
