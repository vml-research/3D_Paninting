"""accessories.blend의 장식을 Unity 공유 패키지로 내보냅니다.

    blender -b Art/Accessories/accessories.blend --python Art/Accessories/export_accessories.py
    blender -b Art/Accessories/accessories.blend --python Art/Accessories/export_accessories.py -- cat_ears_01

출력 (Packages/com.wonju.character-shared/Runtime/Accessories/Models/)
    <itemId>.fbx       장식 메시. 원점 = 몸에 닿는 지점, 오브젝트 변환은 빼고 메시만
    accessories.json   장식 목록: 이름·본·분류, 기준 캐릭터 위의 자리(Unity 좌표), 재질, 면 수, 바운드

그다음 Unity 메뉴 Tools > Character > Import Accessories (Blender)가 프리팹·DB·썸네일을 만듭니다.
Unity는 바운드를 다시 재어 축이 어긋났으면 가져오기를 멈춥니다.
"""

from __future__ import annotations

import json
import math
import re
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

import bpy  # noqa: E402
from mathutils import Matrix  # noqa: E402

import accessory_common as ac  # noqa: E402

ID_PATTERN = re.compile(r"^[a-z][a-z0-9_]*$")


def check(obj: bpy.types.Object, mesh: bpy.types.Mesh) -> list[str]:
    problems = []
    if not ID_PATTERN.match(obj.name):
        problems.append("이름은 itemId 형식(영문 소문자·숫자·_)이어야 합니다")
    for key in ("wonju_name", "wonju_bones", "wonju_category"):
        if not str(obj.get(key, "")).strip():
            problems.append(f"사용자 속성 {key}가 없습니다")
    category = str(obj.get("wonju_category", ""))
    if category and category not in ac.BUDGET:
        problems.append(f"wonju_category는 {', '.join(ac.BUDGET)} 중 하나여야 합니다")
    for bone in str(obj.get("wonju_bones", "")).split(","):
        if bone.strip() and bone.strip() not in ac.ATTACH_BONES:
            problems.append(f"붙일 수 없는 본: {bone.strip()}")
    if any(abs(s - 1.0) > 1e-4 for s in obj.matrix_world.to_scale()):
        problems.append("크기가 1이 아닙니다 (Ctrl+A > Scale로 적용)")
    used = {p.material_index for p in mesh.polygons}
    for i, mat in enumerate(mesh.materials):
        if i in used and (mat is None or mat.name not in ac.PALETTE):
            problems.append(f"팔레트에 없는 재질: {mat.name if mat else '(비어 있음)'}")
    tris = ac.triangle_count(mesh)
    if category in ac.BUDGET and tris > ac.BUDGET[category]:
        problems.append(f"면 {tris}개 > 상한 {ac.BUDGET[category]} ({category})")
    if mesh.vertices:
        size = max(max(v.co[i] for v in mesh.vertices) - min(v.co[i] for v in mesh.vertices) for i in range(3))
        if size > ac.MAX_SIZE:
            problems.append(f"가장 긴 변 {size:.2f}m > {ac.MAX_SIZE}m")
    return problems


def export_fbx(item_id: str, mesh: bpy.types.Mesh) -> None:
    """
    메시만 원점에 둔 임시 오브젝트로 FBX를 씁니다.
    Unity는 FBX의 축 정보를 읽어 되돌리므로(bakeAxisConversion) 아래 axis 설정과 상관없이
    이 설정으로 쓴 Blender (x, y, z)를 Unity (x, z, y)로 가져옵니다 (좌우가 다른 시험 장식으로 실측).
    캐릭터 FBX는 (-x, z, -y)라서 그대로면 장식이 앞뒤·좌우로 돌아갑니다. 그래서 내보내기 전에 메시를
    Z축으로 180° 돌려 결과가 TO_UNITY = (-x, z, -y)가 되게 합니다
    (캐릭터 정면 -Y → Unity +Z, 캐릭터 왼쪽 +X → Unity -X).
    가져오기 검사가 바운드와 대각선 방향 최댓값(거울상)으로 이 관계를 매번 확인합니다.
    """
    mesh.transform(Matrix.Rotation(math.pi, 4, "Z"))
    temp = bpy.data.objects.new(item_id, mesh)
    bpy.context.scene.collection.objects.link(temp)
    for o in bpy.context.view_layer.objects:
        o.select_set(False)
    temp.select_set(True)
    bpy.context.view_layer.objects.active = temp
    try:
        bpy.ops.export_scene.fbx(
            filepath=str(ac.MODELS_DIR / f"{item_id}.fbx"),
            use_selection=True,
            object_types={"MESH"},
            use_mesh_modifiers=False,
            mesh_smooth_type="OFF",
            axis_forward="-Z",
            axis_up="Y",
            bake_space_transform=True,
            apply_scale_options="FBX_SCALE_ALL",
            add_leaf_bones=False,
            use_custom_props=False,
            path_mode="STRIP",
            bake_anim=False,
        )
    finally:
        bpy.data.objects.remove(temp, do_unlink=True)


def main() -> None:
    wanted = set(ac.script_args())
    ac.MODELS_DIR.mkdir(parents=True, exist_ok=True)
    manifest = json.loads(ac.MANIFEST.read_text(encoding="utf-8")) if ac.MANIFEST.exists() else {"items": []}
    entries = {e["itemId"]: e for e in manifest.get("items", [])}

    depsgraph = bpy.context.evaluated_depsgraph_get()
    failures, done = [], []
    for obj in ac.accessory_objects():
        if wanted and obj.name not in wanted:
            continue
        # 모디파이어를 적용한 결과를 오브젝트 로컬 좌표로
        mesh = bpy.data.meshes.new_from_object(obj.evaluated_get(depsgraph), preserve_all_data_layers=False, depsgraph=depsgraph)
        mesh.name = f"{obj.name}_export"
        problems = check(obj, mesh)
        if problems:
            failures.append(f"{obj.name}: " + "; ".join(problems))
            bpy.data.meshes.remove(mesh)
            continue

        world = obj.matrix_world
        rotation = ac.TO_UNITY @ world.to_3x3().normalized() @ ac.TO_UNITY.transposed()
        q = rotation.to_quaternion()
        position = ac.TO_UNITY @ world.translation
        local = [ac.TO_UNITY @ v.co for v in mesh.vertices]
        used = sorted({p.material_index for p in mesh.polygons})
        entry = {
            "itemId": obj.name,
            "displayName": str(obj["wonju_name"]),
            "category": str(obj["wonju_category"]),
            "bones": [b.strip() for b in str(obj["wonju_bones"]).split(",") if b.strip()],
            # 기준 캐릭터(루트 = 원점) 위의 자리. Unity 좌표, 회전은 쿼터니언 x y z w
            "position": [round(c, 5) for c in position],
            "rotation": [round(q.x, 6), round(q.y, 6), round(q.z, 6), round(q.w, 6)],
            "materials": [mesh.materials[i].name for i in used],
            "triangles": ac.triangle_count(mesh),
            "boundsMin": [round(min(v[i] for v in local), 5) for i in range(3)],
            "boundsMax": [round(max(v[i] for v in local), 5) for i in range(3)],
            # 대각선 네 방향으로 가장 멀리 나간 정도. 좌우가 다른 장식이 거울상으로 뒤집혔는지 Unity가 확인합니다
            # (바운드로는 안 보임. Unity가 정점을 나눠도 최댓값은 그대로).
            "support": [round(max(v.dot(d) for v in local), 5) for d in ac.SUPPORT_DIRECTIONS],
        }
        export_fbx(obj.name, mesh)
        bpy.data.meshes.remove(mesh)
        entries[obj.name] = entry
        done.append(f"{obj.name}({entry['triangles']}면)")

    manifest = {"items": [entries[k] for k in sorted(entries)]}
    ac.MANIFEST.write_text(json.dumps(manifest, ensure_ascii=False, indent=2) + "\n", encoding="utf-8", newline="\n")
    print(f"[export] 내보냄: {', '.join(done) or '없음'} → {ac.MODELS_DIR}")
    if failures:
        print("[export] 내보내지 못함:\n  " + "\n  ".join(failures))
        sys.exit(1)


main()
