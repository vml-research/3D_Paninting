"""장식 모델링 기준 파일 accessories.blend를 만듭니다.

    blender -b --factory-startup --python Art/Accessories/build_reference.py
    blender -b Art/Accessories/accessories.blend --python Art/Accessories/build_reference.py   # 기준만 다시

- Reference: 캐릭터 FBX (선택 잠금). 장식은 이 캐릭터 위에 실제 크기로 얹어 만듭니다.
- AttachPoints: 장식이 붙는 본 위치 표시 (Attach_Head 등, 선택 잠금).
- Accessories: 장식. 메시 오브젝트 하나가 장식 하나이고, 이름이 itemId입니다.
- 팔레트 색 재질(Red, Cream, ...)을 미리 만들어 둡니다.

이미 있는 파일을 열고 실행하면 Reference·AttachPoints만 새로 만들고 장식은 그대로 둡니다.
"""

import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

import bpy  # noqa: E402

import accessory_common as ac  # noqa: E402


def clear_collection(name: str) -> None:
    col = bpy.data.collections.get(name)
    if col is None:
        return
    for obj in list(col.all_objects):
        data = obj.data
        bpy.data.objects.remove(obj, do_unlink=True)
        if data is not None and data.users == 0:
            if isinstance(data, bpy.types.Mesh):
                bpy.data.meshes.remove(data)
            elif isinstance(data, bpy.types.Armature):
                bpy.data.armatures.remove(data)


def import_character() -> None:
    clear_collection(ac.REFERENCE_COLLECTION)
    reference = ac.collection(ac.REFERENCE_COLLECTION)
    before = set(bpy.data.objects)
    bpy.ops.import_scene.fbx(filepath=str(ac.CHARACTER_FBX))
    for obj in set(bpy.data.objects) - before:
        for col in list(obj.users_collection):
            col.objects.unlink(obj)
        reference.objects.link(obj)
        obj.hide_select = True
        if obj.type == "MESH":
            obj.name = "CharacterBody"
            body = bpy.data.materials.get("ReferenceBody") or bpy.data.materials.new("ReferenceBody")
            body.diffuse_color = (0.85, 0.85, 0.85, 1.0)
            obj.data.materials.clear()
            obj.data.materials.append(body)
        elif obj.type == "ARMATURE":
            obj.name = "CharacterRig"
            obj.show_in_front = False
            obj.hide_set(True)


def add_attach_points() -> None:
    clear_collection(ac.ATTACH_COLLECTION)
    points = ac.collection(ac.ATTACH_COLLECTION)
    rig = bpy.data.objects["CharacterRig"]
    for bone in ac.ATTACH_BONES:
        empty = bpy.data.objects.new(f"Attach_{bone}", None)
        empty.empty_display_type = "SPHERE"
        empty.empty_display_size = 0.015
        empty.location = (rig.matrix_world @ rig.data.bones[bone].matrix_local).translation
        empty.hide_select = True
        points.objects.link(empty)


def main() -> None:
    if not bpy.data.filepath:
        bpy.ops.wm.read_factory_settings(use_empty=True)
    scene = bpy.context.scene
    scene.unit_settings.system = "METRIC"
    scene.unit_settings.scale_length = 1.0
    import_character()
    add_attach_points()
    ac.collection(ac.ACCESSORY_COLLECTION)
    for name in ac.PALETTE:
        ac.palette_material(name).use_fake_user = True
    bpy.ops.wm.save_as_mainfile(filepath=str(ac.BLEND))
    print(f"[build_reference] {ac.BLEND} 저장 (장식 {len(ac.accessory_objects())}개)")


main()
