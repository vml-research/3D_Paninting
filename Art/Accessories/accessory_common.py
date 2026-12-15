"""장식 Blender 스크립트들이 함께 쓰는 설정과 도구.

Blender 안에서 실행됩니다 (bpy). 직접 실행하지 않고 build_reference.py · drafts.py ·
export_accessories.py가 불러옵니다.

좌표
    Blender: 위 = +Z, 캐릭터 정면 = -Y, 캐릭터 왼쪽 = +X (캐릭터 FBX를 불러온 그대로)
    Unity:   위 = +Y, 캐릭터 정면 = +Z, 캐릭터 왼쪽 = -X
    Unity (x, y, z) = (-x, z, -y)  →  TO_UNITY 행렬
"""

from __future__ import annotations

import sys
from pathlib import Path

import bpy
from mathutils import Matrix, Vector

ROOT = Path(__file__).resolve().parents[2]
CHARACTER_FBX = ROOT / "Packages/com.wonju.character-shared/Runtime/Models/character_vr_paint3d.fbx"
BLEND = Path(__file__).resolve().parent / "accessories.blend"
MODELS_DIR = ROOT / "Packages/com.wonju.character-shared/Runtime/Accessories/Models"
MANIFEST = MODELS_DIR / "accessories.json"

REFERENCE_COLLECTION = "Reference"
ATTACH_COLLECTION = "AttachPoints"
ACCESSORY_COLLECTION = "Accessories"

# 장식을 붙일 수 있는 본 (AccessoryDatabase.attachableBones와 같음)
ATTACH_BONES = ["Head", "Chest", "Hips", "Left_Hand_Socket", "Right_Hand_Socket"]

# 분류별 삼각형 상한. Unity AccessoryImporter.Budget과 같아야 합니다.
BUDGET = {"head": 800, "body": 1200, "tail": 1200, "hand": 1200, "wings": 2000}
MAX_SIZE = 0.5  # m, 가장 긴 변

# 공유 색 팔레트 (sRGB). Unity AccessoryPalette와 이름·색이 같아야 합니다.
# 재질 이름이 곧 팔레트 이름이며, Unity에서 Accessory_<이름>.mat으로 바뀝니다.
PALETTE = {
    "Red": (0.86, 0.2, 0.2),
    "Cream": (0.98, 0.93, 0.8),
    "Dark": (0.12, 0.13, 0.16),
    "Gold": (0.98, 0.76, 0.18),
    "Blue": (0.2, 0.45, 0.85),
    "Purple": (0.55, 0.3, 0.8),
    "Yellow": (1.0, 0.9, 0.3),
    "Pink": (0.96, 0.62, 0.72),
    "Brown": (0.55, 0.36, 0.22),
    "Orange": (0.95, 0.52, 0.18),
    "Green": (0.36, 0.68, 0.36),
    "White": (0.97, 0.97, 0.97),
    "Cyan": (0.25, 0.8, 0.95),
    "Silver": (0.78, 0.8, 0.85),
}

TO_UNITY = Matrix(((-1.0, 0.0, 0.0), (0.0, 0.0, 1.0), (0.0, -1.0, 0.0)))

# 내보내기 검사용 대각선 방향 (Unity 좌표). Unity AccessoryImporter.SupportDirections와 같아야 합니다.
SUPPORT_DIRECTIONS = [Vector((1, 1, 1)), Vector((1, 1, -1)), Vector((1, -1, 1)), Vector((-1, 1, 1))]


def script_args() -> list[str]:
    """blender ... --python x.py -- a b  →  [a, b]"""
    return sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []


def srgb_to_linear(c: float) -> float:
    return c / 12.92 if c <= 0.04045 else ((c + 0.055) / 1.055) ** 2.4


def palette_material(name: str) -> bpy.types.Material:
    """팔레트 색 재질. 없으면 만듭니다 (Blender 화면에서 비슷한 색으로 보이도록)."""
    if name not in PALETTE:
        raise ValueError(f"팔레트에 없는 색: {name} (가능: {', '.join(PALETTE)})")
    mat = bpy.data.materials.get(name) or bpy.data.materials.new(name)
    linear = tuple(srgb_to_linear(c) for c in PALETTE[name])
    mat.diffuse_color = (*linear, 1.0)
    if mat.node_tree is not None:
        bsdf = mat.node_tree.nodes.get("Principled BSDF")
        if bsdf is not None:
            bsdf.inputs["Base Color"].default_value = (*linear, 1.0)
            bsdf.inputs["Roughness"].default_value = 0.6
    return mat


def collection(name: str) -> bpy.types.Collection:
    col = bpy.data.collections.get(name)
    if col is None:
        col = bpy.data.collections.new(name)
        bpy.context.scene.collection.children.link(col)
    return col


def body_object() -> bpy.types.Object:
    for obj in collection(REFERENCE_COLLECTION).all_objects:
        if obj.type == "MESH":
            return obj
    raise RuntimeError("기준 캐릭터가 없습니다. build_reference.py를 먼저 실행하세요.")


def attach_point(bone: str):
    """기준 파일의 Attach_<본> 위치 (월드)."""
    obj = bpy.data.objects.get(f"Attach_{bone}")
    if obj is None:
        raise RuntimeError(f"Attach_{bone}이 없습니다. build_reference.py를 다시 실행하세요.")
    return obj.matrix_world.translation.copy()


def accessory_objects() -> list[bpy.types.Object]:
    """Accessories 컬렉션의 장식 (맨 위 메시 오브젝트 하나 = 장식 하나, 이름 = itemId)."""
    return sorted((o for o in collection(ACCESSORY_COLLECTION).objects if o.type == "MESH" and o.parent is None),
                  key=lambda o: o.name)


def triangle_count(mesh: bpy.types.Mesh) -> int:
    return sum(len(p.vertices) - 2 for p in mesh.polygons)
