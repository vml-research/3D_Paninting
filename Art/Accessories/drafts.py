"""장식 초안을 스크립트로 만들어 accessories.blend의 Accessories 컬렉션에 넣습니다.

    blender -b Art/Accessories/accessories.blend --python Art/Accessories/drafts.py -- cat_ears_01
    blender -b Art/Accessories/accessories.blend --python Art/Accessories/drafts.py -- cat_ears_01 --force

이미 있는 장식은 손으로 다듬었을 수 있으므로 건드리지 않습니다 (--force면 다시 만듦).
초안은 출발점입니다. Blender에서 열어 모양을 다듬은 뒤 export_accessories.py로 내보냅니다.

장식 오브젝트 규칙 (export가 검사)
- 이름 = itemId, 원점 = 몸에 닿는 지점 (크기 조절·회전의 기준)
- 사용자 속성: wonju_name(표시 이름), wonju_bones(붙일 본, 쉼표로; 첫 번째가 처음 붙는 본),
  wonju_category(head/body/tail/hand/wings)
- 재질은 팔레트 이름만, 크기(scale)는 1로 적용된 상태
"""

from __future__ import annotations

import math
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

import bmesh  # noqa: E402
import bpy  # noqa: E402
from mathutils import Matrix, Vector  # noqa: E402
from mathutils.bvhtree import BVHTree  # noqa: E402

import accessory_common as ac  # noqa: E402


# ───────────────────────── 기준 캐릭터에서 읽는 값 ─────────────────────────

class Body:
    """기준 캐릭터 표면에 장식을 얹기 위한 도구."""

    def __init__(self) -> None:
        self.obj = ac.body_object()
        depsgraph = bpy.context.evaluated_depsgraph_get()
        self.bvh = BVHTree.FromObject(self.obj, depsgraph)
        self.head_center = self._group_center("Head")
        self.head_top, _ = self.surface(self.head_center, Vector((0, 0, 1)))
        self.head_radius = (self.head_top - self.head_center).length
        rig = bpy.data.objects["CharacterRig"]
        self.hips = ac.attach_point("Hips")
        self.neck = (rig.matrix_world @ rig.data.bones["Neck"].matrix_local).translation.copy()

    def radius_at(self, height: float, angle: float) -> float:
        """몸통 축(엉덩이 본을 지나는 세로선)에서 height 높이, angle 방향(0 = 정면 -Y, +90° = +X)으로
        안에서 바깥으로 쏘아 처음 만나는 표면까지 거리 (목 둘레처럼 팔·어깨 너머가 아닌 가까운 표면)."""
        center = Vector((self.hips.x, self.hips.y, height))
        hit, _, _, distance = self.bvh.ray_cast(center, Vector((math.sin(angle), -math.cos(angle), 0.0)), 0.4)
        if hit is None:
            raise RuntimeError(f"몸통 표면을 찾지 못했습니다: 높이 {height:.3f}, 방향 {math.degrees(angle):.0f}°")
        return distance

    def tail_root(self, drop: float = 0.03) -> tuple[Vector, Vector]:
        """꼬리 뿌리: 엉덩이 본보다 drop만큼 아래, 등 뒤(+Y) 표면 점과 법선."""
        return self.surface(Vector((self.hips.x, self.hips.y, self.hips.z - drop)), Vector((0, 1, 0)))

    def _group_center(self, group: str) -> Vector:
        index = self.obj.vertex_groups[group].index
        points = [self.obj.matrix_world @ v.co for v in self.obj.data.vertices
                  if any(g.group == index and g.weight > 0.5 for g in v.groups)]
        return sum(points, Vector()) / len(points)

    def surface(self, origin: Vector, direction: Vector) -> tuple[Vector, Vector]:
        """origin에서 direction 쪽으로 바깥에서 쏘아 맞힌 표면 점과 법선 (월드)."""
        direction = direction.normalized()
        start = origin + direction * 1.0
        hit, normal, _, _ = self.bvh.ray_cast(start, -direction)
        if hit is None:
            raise RuntimeError(f"표면을 찾지 못했습니다: {origin} 방향 {direction}")
        # 캐릭터 메시의 면 방향과 상관없이 바깥(쏘아 온 쪽)을 향하게
        if normal.dot(direction) < 0:
            normal = -normal
        return hit, normal.normalized()


# ───────────────────────── 모양 도구 ─────────────────────────

def rounded_polygon(corners: list[Vector], radius: float, segments: int = 4) -> list[Vector]:
    """꼭짓점을 radius로 둥글린 다각형 외곽선 (2D, 반시계)."""
    out: list[Vector] = []
    n = len(corners)
    for i in range(n):
        p, prev, nxt = corners[i], corners[i - 1], corners[(i + 1) % n]
        a, b = (prev - p).normalized(), (nxt - p).normalized()
        half = math.acos(max(-1.0, min(1.0, a.dot(b)))) / 2.0
        r = min(radius, 0.45 * min((prev - p).length, (nxt - p).length) * math.tan(half))
        dist = r / math.tan(half)
        t0, t1 = p + a * dist, p + b * dist
        center = p + (a + b).normalized() * (r / math.sin(half))
        a0 = math.atan2(t0.y - center.y, t0.x - center.x)
        a1 = math.atan2(t1.y - center.y, t1.x - center.x)
        sweep = (a1 - a0 + math.pi) % (2 * math.pi) - math.pi
        for s in range(segments + 1):
            ang = a0 + sweep * s / segments
            out.append(Vector((center.x + r * math.cos(ang), center.y + r * math.sin(ang))))
    return out


def surface_frame(point: Vector, normal: Vector) -> Matrix:
    """표면 점의 좌표계: 로컬 +Z = 법선, 로컬 -Y = 캐릭터 정면(-Y)에 가깝게, +X = 오른쪽(캐릭터 왼쪽)."""
    up = normal.normalized()
    front = Vector((0, -1, 0))
    front = (front - up * up.dot(front)).normalized()
    back = -front
    right = back.cross(up).normalized()
    frame = Matrix((right, back, up)).transposed().to_4x4()
    frame.translation = point
    return frame


def slab(bm: bmesh.types.BMesh, outline: list[Vector], thickness: float, matrix: Matrix,
         material: int, bevel: float) -> None:
    """2D 외곽선(x = 오른쪽, y = 위)을 두께만큼 앞뒤(로컬 -Y/+Y)로 세운 판. 모서리를 bevel로 둥글립니다."""
    front = [bm.verts.new(matrix @ Vector((p.x, -thickness / 2, p.y))) for p in outline]
    back = [bm.verts.new(matrix @ Vector((p.x, thickness / 2, p.y))) for p in outline]
    faces = [bm.faces.new(list(reversed(front))), bm.faces.new(back)]
    n = len(outline)
    for i in range(n):
        j = (i + 1) % n
        faces.append(bm.faces.new((front[i], front[j], back[j], back[i])))
    for f in faces:
        f.material_index = material
    rim = [e for e in bm.edges if e.verts[0] in front + back and e.verts[1] in front + back
           and ((e.verts[0] in front) == (e.verts[1] in front))]
    bmesh.ops.bevel(bm, geom=rim, offset=bevel, segments=2, profile=0.5, affect="EDGES", clamp_overlap=True)


def frame_axes(origin: Vector, x_axis: Vector, z_axis: Vector) -> Matrix:
    """로컬 +Z = z_axis, +X = x_axis(직교화), +Y = Z×X 인 좌표계."""
    z = z_axis.normalized()
    x = (x_axis - z * z.dot(x_axis)).normalized()
    y = z.cross(x)
    frame = Matrix((x, y, z)).transposed().to_4x4()
    frame.translation = origin
    return frame


def tube(bm: bmesh.types.BMesh, path: list[Vector], radii: list[float], segments: int, material: int,
         closed: bool = False, materials: list[int] | None = None) -> None:
    """경로를 따라 굵기가 변하는 관 (뿔·고리·모자 몸통·꼬리). 열린 관은 양 끝을 막습니다.
    materials를 주면 i번째 마디(고리 i → i+1)의 재질입니다 (줄무늬, 꼬리 끝 색)."""
    n = len(path)
    tangents = []
    for i in range(n):
        if closed:
            t = path[(i + 1) % n] - path[i - 1]
        else:
            t = path[min(i + 1, n - 1)] - path[max(i - 1, 0)]
        tangents.append(t.normalized())
    ref = Vector((0, 0, 1)) if abs(tangents[0].z) < 0.9 else Vector((1, 0, 0))
    normal = (ref - tangents[0] * tangents[0].dot(ref)).normalized()
    rings = []
    for i in range(n):
        if i > 0:  # 평행 이동으로 비틀림 없이 법선을 옮김
            axis = tangents[i - 1].cross(tangents[i])
            if axis.length > 1e-6:
                normal = Matrix.Rotation(tangents[i - 1].angle(tangents[i]), 3, axis.normalized()) @ normal
        binormal = tangents[i].cross(normal)
        rings.append([bm.verts.new(path[i] + (normal * math.cos(a) + binormal * math.sin(a)) * radii[i])
                      for a in (2 * math.pi * k / segments for k in range(segments))])
    spans = n if closed else n - 1

    def span_material(i: int) -> int:
        return materials[min(i, len(materials) - 1)] if materials else material

    for i in range(spans):
        a, b = rings[i], rings[(i + 1) % n]
        for k in range(segments):
            k2 = (k + 1) % segments
            bm.faces.new((a[k], a[k2], b[k2], b[k])).material_index = span_material(i)
    if not closed:
        bm.faces.new(list(reversed(rings[0]))).material_index = span_material(0)
        bm.faces.new(rings[-1]).material_index = span_material(spans - 1)


def circle(center: Vector, axis: Vector, radius: float, count: int) -> list[Vector]:
    """axis에 수직인 원 위의 점들 (고리 경로)."""
    frame = frame_axes(center, Vector((1, 0, 0)) if abs(axis.x) < 0.9 else Vector((0, 1, 0)), axis)
    return [frame @ Vector((radius * math.cos(a), radius * math.sin(a), 0.0))
            for a in (2 * math.pi * k / count for k in range(count))]


def bezier(p0: Vector, p1: Vector, p2: Vector, count: int) -> list[Vector]:
    """2차 베지어 곡선 위의 점 count개."""
    out = []
    for i in range(count):
        t = i / (count - 1)
        out.append(p0 * (1 - t) ** 2 + p1 * 2 * (1 - t) * t + p2 * t * t)
    return out


def spline(points: list[Vector], count: int) -> list[Vector]:
    """제어점을 모두 지나는 부드러운 곡선(Catmull-Rom) 위의 점 count개. 꼬리처럼 여러 번 휘는 경로에 씁니다."""
    pts = [points[0] * 2 - points[1], *points, points[-1] * 2 - points[-2]]
    spans = len(points) - 1
    out = []
    for i in range(count):
        u = i / (count - 1) * spans
        j = min(int(u), spans - 1)
        t = u - j
        p0, p1, p2, p3 = pts[j], pts[j + 1], pts[j + 2], pts[j + 3]
        out.append(0.5 * ((2 * p1) + (p2 - p0) * t + (2 * p0 - 5 * p1 + 4 * p2 - p3) * t * t
                          + (3 * p1 - p0 - 3 * p2 + p3) * t * t * t))
    return out


def tail_radii(count: int, profile: list[float], round_tip: int = 3) -> list[float]:
    """꼬리 굵기: profile(뿌리 → 끝)을 고리 수에 맞게 늘리고, 끝 고리 round_tip개를 반구처럼 둥글게 오므립니다."""
    radii = []
    for i in range(count):
        u = i / (count - 1) * (len(profile) - 1)
        j = min(int(u), len(profile) - 2)
        radii.append(profile[j] + (profile[j + 1] - profile[j]) * (u - j))
    base = radii[count - 1 - round_tip]
    for k in range(1, round_tip + 1):
        radii[count - 1 - round_tip + k] = base * math.cos(math.pi / 2 * k / (round_tip + 0.5))
    return radii


def sphere(bm: bmesh.types.BMesh, center: Vector, radius: float, material: int,
           u: int = 12, v: int = 8, scale: tuple[float, float, float] = (1.0, 1.0, 1.0)) -> None:
    matrix = Matrix.Translation(center) @ Matrix.Diagonal((*scale, 1.0))
    result = bmesh.ops.create_uvsphere(bm, u_segments=u, v_segments=v, radius=radius, matrix=matrix)
    for f in {f for vert in result["verts"] for f in vert.link_faces}:
        f.material_index = material


def ear_pair(bm: bmesh.types.BMesh, body: "Body", spread_deg: float, lean_deg: float, sink: float,
             outer: list[Vector], inner: list[Vector] | None, thickness: float, inner_lift: float,
             bevel: float = 0.008) -> None:
    """머리 위 양쪽에 선 판 모양 귀 한 쌍. outline 좌표는 x = 옆, y = 위 (side=+1 기준, 왼쪽은 거울)."""
    for side in (-1, 1):
        spread = math.radians(spread_deg) * side
        base, normal = body.surface(body.head_center, Vector((math.sin(spread), 0.015, math.cos(spread))))
        lean = math.radians(lean_deg) * side
        frame = surface_frame(base, Vector((math.sin(lean), 0.0, math.cos(lean))))
        frame.translation = base - normal * sink
        mirror = [Vector((p.x * side, p.y)) for p in outer]
        slab(bm, mirror if side > 0 else list(reversed(mirror)), thickness, frame, 0, bevel=bevel)
        if inner:
            inner_frame = frame @ Matrix.Translation((0, -thickness / 2 - 0.001, inner_lift))
            mirror = [Vector((p.x * side, p.y)) for p in inner]
            slab(bm, mirror if side > 0 else list(reversed(mirror)), 0.006, inner_frame, 1, bevel=0.0025)


def finish(name: str, bm: bmesh.types.BMesh, origin: Vector, materials: list[str],
           display_name: str, bones: list[str], category: str, sharp_angle: float = 50.0,
           rotation: Matrix | None = None) -> bpy.types.Object:
    """bmesh(월드 좌표)를 원점 origin인 장식 오브젝트로 만듭니다.
    rotation(월드 회전)을 주면 오브젝트를 그만큼 돌려 두고 메시는 그 로컬 좌표로 바꿉니다 (예전 자리·회전을 그대로 쓸 때)."""
    bmesh.ops.translate(bm, verts=bm.verts, vec=-origin)
    if rotation is not None:
        bmesh.ops.transform(bm, matrix=rotation.transposed().to_4x4(), verts=bm.verts)
    bmesh.ops.recalc_face_normals(bm, faces=bm.faces)
    for e in bm.edges:
        e.smooth = not (e.is_manifold and e.calc_face_angle(0.0) > math.radians(sharp_angle))
    for f in bm.faces:
        f.smooth = True

    old = bpy.data.objects.get(name)
    if old is not None:
        mesh_old = old.data
        bpy.data.objects.remove(old, do_unlink=True)
        if mesh_old.users == 0:
            bpy.data.meshes.remove(mesh_old)
    mesh = bpy.data.meshes.new(name)
    bm.to_mesh(mesh)
    bm.free()
    for m in materials:
        mesh.materials.append(ac.palette_material(m))
    obj = bpy.data.objects.new(name, mesh)
    obj.location = origin
    if rotation is not None:
        obj.rotation_mode = "QUATERNION"
        obj.rotation_quaternion = rotation.to_quaternion()
    obj["wonju_name"] = display_name
    obj["wonju_bones"] = ",".join(bones)
    obj["wonju_category"] = category
    ac.collection(ac.ACCESSORY_COLLECTION).objects.link(obj)
    return obj


# ───────────────────────── 장식 초안 ─────────────────────────

def cat_ears_01(body: Body) -> bpy.types.Object:
    """고양이 귀: 정수리 양옆에 비스듬히 선 둥근 삼각형 두 개. 바깥 Dark, 안쪽 Pink."""
    bm = bmesh.new()
    top, _ = body.surface(body.head_center, Vector((0, 0, 1)))
    width, height, thickness = 0.1, 0.12, 0.032
    for side in (-1, 1):
        spread = math.radians(34) * side  # 정수리에서 옆으로 떨어진 자리
        direction = Vector((math.sin(spread), 0.015, math.cos(spread)))
        base, normal = body.surface(body.head_center, direction)
        # 판은 법선보다 덜 기울여(10°) 귀가 위로 서게, 앞(-Y)은 캐릭터 정면 그대로
        lean = math.radians(10) * side
        frame = surface_frame(base, Vector((math.sin(lean), 0.0, math.cos(lean))))
        frame.translation = base - normal * 0.015  # 머리에 살짝 묻어 틈이 안 보이게
        outer = rounded_polygon([Vector((-width / 2, 0)), Vector((width / 2, 0)), Vector((0.01 * side, height))], 0.018)
        slab(bm, outer, thickness, frame, 0, bevel=0.009)
        inner_frame = frame @ Matrix.Translation((0, -thickness / 2 - 0.001, 0.012))
        inner = rounded_polygon([Vector((-width * 0.3, 0)), Vector((width * 0.3, 0)), Vector((0.008 * side, height * 0.68))], 0.012)
        slab(bm, inner, 0.006, inner_frame, 1, bevel=0.0025)
    return finish("cat_ears_01", bm, top, ["Dark", "Pink"], "고양이 귀", ["Head"], "head")


def bunny_ears_01(body: Body) -> bpy.types.Object:
    """토끼 귀: 정수리 가까이 거의 곧게 선 긴 귀. 바깥 Cream, 안쪽 Pink."""
    bm = bmesh.new()
    outer = rounded_polygon([Vector((-0.024, 0)), Vector((0.024, 0)), Vector((0.032, 0.2)), Vector((-0.032, 0.2))], 0.03, 3)
    inner = rounded_polygon([Vector((-0.011, 0)), Vector((0.011, 0)), Vector((0.016, 0.15)), Vector((-0.016, 0.15))], 0.015, 2)
    ear_pair(bm, body, spread_deg=20, lean_deg=8, sink=0.015, outer=outer, inner=inner, thickness=0.026, inner_lift=0.03)
    return finish("bunny_ears_01", bm, body.head_top, ["Cream", "Pink"], "토끼 귀", ["Head"], "head")


def bear_ears_01(body: Body) -> bpy.types.Object:
    """곰 귀: 머리 위 양옆의 동그란 귀. 바깥 Brown, 안쪽 Cream."""
    bm = bmesh.new()
    outer = rounded_polygon([Vector((-0.05, -0.012)), Vector((0.05, -0.012)), Vector((0.05, 0.088)), Vector((-0.05, 0.088))], 0.05, 3)
    inner = rounded_polygon([Vector((-0.027, 0)), Vector((0.027, 0)), Vector((0.027, 0.054)), Vector((-0.027, 0.054))], 0.027, 2)
    ear_pair(bm, body, spread_deg=42, lean_deg=28, sink=0.02, outer=outer, inner=inner, thickness=0.03, inner_lift=0.008)
    return finish("bear_ears_01", bm, body.head_top, ["Brown", "Cream"], "곰 귀", ["Head"], "head")


def dog_ears_01(body: Body) -> bpy.types.Object:
    """강아지 귀: 머리 옆으로 축 늘어진 넓적한 귀. Brown."""
    bm = bmesh.new()
    thickness = 0.022
    outline = rounded_polygon([Vector((-0.036, -0.01)), Vector((0.036, -0.01)), Vector((0.056, 0.15)), Vector((-0.056, 0.15))], 0.045, 3)
    for side in (-1, 1):
        spread = math.radians(58)
        base, normal = body.surface(body.head_center, Vector((math.sin(spread) * side, 0.0, math.cos(spread))))
        down = Vector((math.cos(spread) * side, 0.0, -math.sin(spread)))  # 머리 곡면을 따라 아래로
        down = (down + Vector((0.0, 0.0, -0.35))).normalized()        # 조금 더 늘어지게
        # 판을 앞쪽으로 조금 틀어(바깥으로 벌어지게) 정면에서도 귀 모양이 보이게
        frame = frame_axes(base + normal * (thickness * 0.3), Vector((0.45 * side, -1.0, 0.0)), down)
        slab(bm, outline, thickness, frame, 0, bevel=0.008)
    return finish("dog_ears_01", bm, body.head_top, ["Brown"], "강아지 귀", ["Head"], "head")


def santa_hat_01(body: Body) -> bpy.types.Object:
    """산타 모자: 뒤로 늘어진 빨간 원뿔, 흰 털 테두리와 방울."""
    bm = bmesh.new()
    r, c = body.head_radius, body.head_center
    axis = Vector((0.0, 0.22, 1.0)).normalized()  # 살짝 뒤로 젖혀 씀
    h = 0.5 * r
    brim_center = c + axis * h
    brim_radius = math.sqrt(r * r - h * h) + 0.012
    tube(bm, circle(brim_center, axis, brim_radius, 20), [0.022] * 20, 8, 1, closed=True)
    tip = brim_center + axis * 0.1 + Vector((0.0, 0.17, -0.03))
    path = bezier(brim_center, brim_center + axis * 0.17, tip, 9)
    radii = [(brim_radius - 0.004) * (1 - i / 8) ** 0.75 + 0.008 for i in range(9)]
    tube(bm, path, radii, 14, 0)
    sphere(bm, tip, 0.032, 1, u=10, v=7)
    return finish("santa_hat_01", bm, body.head_top, ["Red", "Cream"], "산타 모자", ["Head"], "head")


def reindeer_antlers_01(body: Body) -> bpy.types.Object:
    """루돌프: 갈래진 사슴뿔 한 쌍과 빨간 코."""
    bm = bmesh.new()
    up, front = Vector((0, 0, 1)), Vector((0, -1, 0))
    for side in (-1, 1):
        out = Vector((side, 0, 0))
        spread = math.radians(30) * side
        base, normal = body.surface(body.head_center, Vector((math.sin(spread), 0.0, math.cos(spread))))
        start = base - normal * 0.012
        main = [start, base + up * 0.05 + out * 0.012, base + up * 0.1 + out * 0.04, base + up * 0.14 + out * 0.085]
        tube(bm, main, [0.015, 0.013, 0.01, 0.006], 8, 0)
        fork = base + up * 0.085 + out * 0.03
        tube(bm, [fork, fork + up * 0.03 - out * 0.008, fork + up * 0.055 - out * 0.02], [0.009, 0.007, 0.004], 7, 0)
        low = base + up * 0.04 + out * 0.012
        tube(bm, [low, low + up * 0.02 + front * 0.02, low + up * 0.035 + front * 0.04], [0.009, 0.007, 0.004], 7, 0)
    nose, normal = body.surface(body.head_center, Vector((0.0, -1.0, -0.12)))
    sphere(bm, nose + normal * 0.012, 0.028, 1)
    return finish("reindeer_antlers_01", bm, body.head_top, ["Brown", "Red"], "루돌프", ["Head"], "head")


def halo_01(body: Body) -> bpy.types.Object:
    """천사 고리: 머리 위에 뜬 금색 고리."""
    bm = bmesh.new()
    axis = Vector((0.0, 0.15, 1.0)).normalized()
    center = body.head_top + Vector((0.0, 0.01, 0.07))
    tube(bm, circle(center, axis, 0.085, 24), [0.012] * 24, 8, 0, closed=True)
    return finish("halo_01", bm, body.head_top, ["Gold"], "천사 고리", ["Head"], "head")


def devil_horns_01(body: Body) -> bpy.types.Object:
    """악마 뿔: 이마 위 양쪽의 빨간 뿔. 위로 솟다가 끝이 살짝 안쪽으로."""
    bm = bmesh.new()
    front = Vector((0, -1, 0))
    for side in (-1, 1):
        out = Vector((side, 0, 0))
        spread = math.radians(30) * side
        base, normal = body.surface(body.head_center, Vector((math.sin(spread), -0.25, math.cos(spread))))
        path = [base - normal * 0.012, base + normal * 0.035 + out * 0.012, base + normal * 0.075 + out * 0.008 + front * 0.006,
                base + normal * 0.105 - out * 0.016 + front * 0.012]
        tube(bm, path, [0.032, 0.024, 0.013, 0.003], 10, 0)
    return finish("devil_horns_01", bm, body.head_top, ["Red"], "악마 뿔", ["Head"], "head")


# 꼬리·목도리는 몸통에 붙습니다. 체형 5(통통)에서는 엉덩이 뒤 표면이 약 5.5cm 밀려나지만,
# 색칠 앱이 체형을 바꿀 때 몸통 장식을 표면을 따라 옮기므로(AccessoryRig.RefitToBuild) 보통 체형 표면에 맞춰 만듭니다.
# 목도리는 고리 가운데가 몸통 축 위라 옮겨지지 않으므로, 통통한 목에도 맞게 넉넉히 만듭니다.

TAIL_SINK = 0.012  # 뿌리를 몸에 묻는 깊이 (틈이 안 보이게)


def tail(body: Body, name: str, display_name: str, colors: list[str], offsets: list[tuple[float, float, float]],
         profile: list[float], tip_share: float = 0.0, segments: int = 10, rings: int = 22, round_tip: int = 3,
         decorate=None) -> bpy.types.Object:
    """꼬리 공통: 뿌리에서 offsets(뿌리 기준 x 옆, y 뒤, z 위)를 지나는 관.
    tip_share만큼 끝을 두 번째 색으로 칠하고, decorate(bm, path)로 끝 장식을 더합니다."""
    bm = bmesh.new()
    root, _ = body.tail_root()
    points = [root - Vector((0, TAIL_SINK, 0))] + [root + Vector(o) for o in offsets]
    path = spline(points, rings)
    spans = rings - 1
    tip_from = spans - round(spans * tip_share)
    tube(bm, path, tail_radii(rings, profile, round_tip), segments, 0,
         materials=[0 if i < tip_from else 1 for i in range(spans)])
    if decorate is not None:
        decorate(bm, path)
    return finish(name, bm, root, colors, display_name, ["Hips"], "tail")


def cat_tail_01(body: Body) -> bpy.types.Object:
    """고양이 꼬리: 가늘고 길게 뒤로 뻗었다가 위로 서고, 끝이 살짝 말립니다. Dark (고양이 귀와 같은 색)."""
    return tail(body, "cat_tail_01", "고양이 꼬리", ["Dark"],
                [(0, 0.06, -0.01), (0, 0.13, 0.02), (0.015, 0.17, 0.11), (0.0, 0.16, 0.21), (-0.035, 0.12, 0.26)],
                [0.02, 0.019, 0.017, 0.016, 0.015])


def dog_tail_01(body: Body) -> bpy.types.Object:
    """강아지 꼬리: 짧고 통통하게 위로 말려 올라간 꼬리. Brown, 끝은 Cream."""
    return tail(body, "dog_tail_01", "강아지 꼬리", ["Brown", "Cream"],
                [(0, 0.05, 0.025), (0, 0.085, 0.09), (0, 0.075, 0.155), (0, 0.035, 0.18)],
                [0.026, 0.026, 0.024, 0.021], tip_share=0.25, rings=18)


def fox_tail_01(body: Body) -> bpy.types.Object:
    """여우 꼬리: 뿌리는 가늘고 가운데가 크게 부푼 털 꼬리. Orange, 끝은 Cream."""
    return tail(body, "fox_tail_01", "여우 꼬리", ["Orange", "Cream"],
                [(0, 0.07, -0.025), (0.02, 0.16, 0.0), (0.04, 0.23, 0.09), (0.035, 0.235, 0.2)],
                [0.018, 0.04, 0.058, 0.062, 0.052], tip_share=0.3, segments=14, round_tip=4)


def devil_tail_01(body: Body) -> bpy.types.Object:
    """악마 꼬리: 가는 빨간 꼬리가 S자로 올라가고 끝에 화살촉 모양."""
    def spade(bm: bmesh.types.BMesh, path: list[Vector]) -> None:
        direction = (path[-1] - path[-2]).normalized()
        frame = frame_axes(path[-1] - direction * 0.008, Vector((1, 0, 0)), direction)
        outline = rounded_polygon([Vector((0, -0.012)), Vector((0.032, 0.012)), Vector((0, 0.058)), Vector((-0.032, 0.012))], 0.008, 3)
        slab(bm, outline, 0.014, frame, 0, bevel=0.005)

    return tail(body, "devil_tail_01", "악마 꼬리", ["Red"],
                [(0, 0.07, -0.035), (0, 0.15, -0.01), (0, 0.19, 0.08), (0, 0.17, 0.16)],
                [0.012, 0.011, 0.01, 0.009, 0.008], segments=8, rings=20, round_tip=0, decorate=spade)


def scarf_01(body: Body) -> bpy.types.Object:
    """목도리: 목을 두르는 빨강·크림 줄무늬 고리와 앞의 매듭, 짧게 늘어진 두 끝."""
    bm = bmesh.new()
    thickness, count = 0.022, 32

    def chubby(height: float) -> float:
        """체형 5에서 몸통이 부푸는 비율 (색칠 앱에서 잰 값: 높이 0.62m 이하 약 1.5배, 0.66m 약 1.12배, 0.70m부터 1배)."""
        if height < 0.66:
            return min(1.5, 1.5 - (height - 0.62) / 0.04 * 0.38)
        return max(1.0, 1.12 - (height - 0.66) / 0.04 * 0.12)

    def fitted(height: float, angle: float) -> float | None:
        """통통한 목에 닿지 않는 고리 반지름. 옆에서는 광선이 어깨·팔 속으로 빠지므로 목 굵기를 넘는 값은 버립니다."""
        best = None
        for h in (height, height + thickness * 0.5):
            try:
                r = body.radius_at(h, angle)
            except RuntimeError:
                continue
            if r < 0.085:
                best = max(best or 0.0, r * chubby(h))
        return None if best is None else best + thickness + 0.004

    # 앞이 조금 낮게 기운 고리. 잴 수 없는 방향은 이웃 값으로 채우고 한 번 고르게 폅니다.
    heights = [body.neck.z + 0.008 - 0.008 * math.cos(2 * math.pi * k / count) for k in range(count)]
    radii = [fitted(heights[k], 2 * math.pi * k / count) for k in range(count)]
    known = [k for k in range(count) if radii[k] is not None]
    for k in range(count):
        if radii[k] is None:
            before = max((j for j in known if j < k), default=known[-1])
            after = min((j for j in known if j > k), default=known[0])
            radii[k] = (radii[before] + radii[after]) / 2
    radii = [(radii[k - 1] + 2 * radii[k] + radii[(k + 1) % count]) / 4 for k in range(count)]
    print("[drafts] scarf_01 고리 반지름(cm):", " ".join(f"{r * 100:.1f}" for r in radii))
    ring = [Vector((body.hips.x + math.sin(a) * r, body.hips.y - math.cos(a) * r, h))
            for a, r, h in ((2 * math.pi * k / count, radii[k], heights[k]) for k in range(count))]
    tube(bm, ring, [thickness] * count, 10, 0, closed=True, materials=[(k // 4) % 2 for k in range(count)])

    # 앞 매듭과 두 끝. 통통한 가슴에도 묻히지 않게 아래로 갈수록 앞으로 나옵니다.
    knot = ring[0] + Vector((0.0, -thickness * 0.7, -0.006))
    sphere(bm, knot, 0.026, 0, u=10, v=7, scale=(1.15, 0.85, 1.0))
    for side in (-1, 1):
        bottom = knot.z - 0.075
        reach = body.radius_at(bottom, math.radians(12 * side)) * chubby(bottom) + 0.02
        end = Vector((knot.x + 0.03 * side, body.hips.y - max(reach, -knot.y + body.hips.y), bottom))
        middle = (knot + end) / 2 + Vector((0.006 * side, -0.006, 0.0))
        tube(bm, bezier(knot, middle, end, 6), [0.017, 0.017, 0.016, 0.016, 0.015, 0.015], 8, 0, materials=[0, 0, 0, 1, 1])
    origin = Vector((body.hips.x, body.hips.y, body.neck.z))  # 고리 가운데 (몸통 축 위)
    return finish("scarf_01", bm, origin, ["Red", "Cream"], "목도리", ["Chest"], "body")


# 손 장식: 원점 = 오른손 소켓(쥐는 자리). 위(+Z)로 세워 만들면 양손 소켓이 같은 방향이라 왼손에 옮겨도 똑같이 섭니다.
HAND_BONES = ["Right_Hand_Socket", "Left_Hand_Socket"]


def hand_socket() -> Vector:
    return ac.attach_point("Right_Hand_Socket")


def candy_cane_01(body: Body) -> bpy.types.Object:
    """사탕 지팡이: 빨강·크림 줄무늬 막대, 위 끝이 앞으로 굽은 손잡이."""
    bm = bmesh.new()
    s = hand_socket()
    straight = [s + Vector((0, 0, z)) for z in (-0.06, -0.02, 0.02, 0.06, 0.1, 0.13)]
    hook_center = s + Vector((0, -0.035, 0.13))
    hook = [hook_center + Vector((0, 0.035 * math.cos(a), 0.035 * math.sin(a)))
            for a in (math.pi * k / 8 for k in range(1, 9))]
    path = straight + hook + [hook[-1] + Vector((0, 0, -0.02))]
    radii = [0.011] * (len(path) - 1) + [0.0105]
    tube(bm, path, radii, 8, 0, materials=[(i // 1) % 2 for i in range(len(path) - 1)])
    return finish("candy_cane_01", bm, s, ["Red", "Cream"], "사탕 지팡이", HAND_BONES, "hand")


def balloon_01(body: Body) -> bpy.types.Object:
    """풍선: 손에서 위로 뻗은 줄 끝의 빨간 풍선."""
    bm = bmesh.new()
    s = hand_socket()
    string = spline([s + Vector((0, 0, -0.02)), s + Vector((0.006, 0, 0.1)), s + Vector((-0.006, 0, 0.2)), s + Vector((0, 0, 0.29))], 10)
    tube(bm, string, [0.005] * 10, 6, 1)  # 얇아도 지름 1cm (VR에서 사라지지 않게)
    sphere(bm, s + Vector((0, 0, 0.3)), 0.013, 0, u=8, v=5)                       # 매듭
    sphere(bm, s + Vector((0, 0, 0.375)), 0.075, 0, u=16, v=12, scale=(1.0, 1.0, 1.15))
    return finish("balloon_01", bm, s, ["Red", "Cream"], "풍선", HAND_BONES, "hand")


def flower_01(body: Body) -> bpy.types.Object:
    """꽃 한 송이: 초록 줄기와 잎, 노란 가운데와 분홍 꽃잎 6장 (앞을 보고 핌)."""
    bm = bmesh.new()
    s = hand_socket()
    stem = spline([s + Vector((0, 0, -0.05)), s + Vector((0, 0, 0.05)), s + Vector((0, -0.01, 0.14))], 8)
    tube(bm, stem, [0.007] * 8, 6, 0)
    leaf_frame = frame_axes(s + Vector((0, 0, 0.06)), Vector((0, -1, 0)), Vector((0.7, 0, 0.7)))
    leaf = rounded_polygon([Vector((0, 0)), Vector((0.016, 0.03)), Vector((0, 0.06)), Vector((-0.016, 0.03))], 0.008, 2)
    slab(bm, leaf, 0.01, leaf_frame, 0, bevel=0.003)
    head = s + Vector((0, -0.012, 0.155))
    face = Vector((0, -1, 0.35)).normalized()                     # 꽃이 앞을 조금 올려다보게
    side = Vector((1, 0, 0))
    up = face.cross(side).normalized() * -1
    for k in range(6):
        a = 2 * math.pi * k / 6
        offset = (side * math.cos(a) + up * math.sin(a)) * 0.028
        petal = bmesh.ops.create_uvsphere(bm, u_segments=10, v_segments=6, radius=1.0,
                                          matrix=Matrix.Translation(head + offset - face * 0.004)
                                          @ frame_axes(Vector(), offset.normalized(), face).to_3x3().to_4x4()
                                          @ Matrix.Diagonal((0.022, 0.016, 0.007, 1.0)))
        for f in {f for v in petal["verts"] for f in v.link_faces}:
            f.material_index = 2
    sphere(bm, head + face * 0.004, 0.017, 1, u=10, v=7, scale=(1.0, 0.6, 1.0))
    return finish("flower_01", bm, s, ["Green", "Yellow", "Pink"], "꽃", HAND_BONES, "hand")


def ice_cream_01(body: Body) -> bpy.types.Object:
    """아이스크림: 갈색 콘 위에 분홍 한 덩이, 꼭대기에 빨간 체리."""
    bm = bmesh.new()
    s = hand_socket()
    cone = [s + Vector((0, 0, z)) for z in (-0.055, -0.03, 0.0, 0.03, 0.06)]
    tube(bm, cone, [0.006, 0.013, 0.021, 0.029, 0.036], 12, 0)
    sphere(bm, s + Vector((0, 0, 0.085)), 0.042, 1, u=14, v=10)
    sphere(bm, s + Vector((0, 0, 0.065)), 0.04, 1, u=14, v=6, scale=(1.05, 1.05, 0.45))  # 콘 위로 흘러내린 테
    sphere(bm, s + Vector((0, 0, 0.135)), 0.013, 2, u=8, v=6)
    return finish("ice_cream_01", bm, s, ["Brown", "Pink", "Red"], "아이스크림", HAND_BONES, "hand")


# 날개: 원점 = 등의 날갯죽지 사이 표면 (Chest). 두 날개는 판 모양이고, 등에서 옆으로 펼친 채 뒤로 조금 젖혀
# 정면에서도 보이게 합니다. 가장 긴 변 0.5m(VR에서 다른 사람 시야를 가리지 않게), 면 2000개 이하.
WING_HEIGHT = 0.55   # 등 뿌리 높이 (m)
WING_SINK = 0.012    # 뿌리를 등에 묻는 깊이


def wing_root(body: Body) -> Vector:
    hit, _ = body.surface(Vector((body.hips.x, body.hips.y, WING_HEIGHT)), Vector((0, 1, 0)))
    return hit


def wing_frame(root: Vector, side: int, sweep_deg: float) -> Matrix:
    """한쪽 날개 판의 좌표계: 로컬 x = 바깥(옆으로 펴고 sweep만큼 뒤로), 로컬 z = 위, 두께 = 로컬 y."""
    sweep = math.radians(sweep_deg)
    outward = Vector((side * math.cos(sweep), math.sin(sweep), 0.0))
    return frame_axes(root + Vector((side * 0.025, -WING_SINK, 0.0)), outward, Vector((0, 0, 1)))


def flat_ngons(bm: bmesh.types.BMesh) -> None:
    """오목한 외곽선 판의 큰 면을 Blender에서 미리 삼각형으로 나눕니다 (Unity가 오목한 면을 잘못 나누지 않게)."""
    bmesh.ops.triangulate(bm, faces=[f for f in bm.faces if len(f.verts) > 4], quad_method="BEAUTY", ngon_method="BEAUTY")


def scallops(start: Vector, end: Vector, count: int, bulge: float, center: Vector, samples: int = 5) -> list[Vector]:
    """start → end 사이를 count개의 둥근 혹(bulge > 0, center 반대쪽으로)이나 오목한 호(bulge < 0)로 잇는 점들 (end 제외)."""
    out = []
    direction = end - start
    normal = Vector((direction.y, -direction.x))
    if normal.dot((start + end) / 2 - center) < 0:
        normal = -normal
    normal.normalize()
    for k in range(count):
        a = start + direction * (k / count)
        b = start + direction * ((k + 1) / count)
        control = (a + b) / 2 + normal * bulge * 2
        out += bezier(a, control, b, samples + 1)[:-1]
    return out


def angel_wings_01(body: Body) -> bpy.types.Object:
    """천사 날개: 크림색 깃털 날개 한 쌍. 위 가장자리는 부드럽게 솟고 아래는 깃털 끝이 둥글게 늘어섭니다."""
    bm = bmesh.new()
    root = wing_root(body)
    tip, bottom = Vector((0.21, 0.15)), Vector((0.035, -0.1))
    center = Vector((0.08, 0.05))
    outline = bezier(Vector((0.0, 0.03)), Vector((0.05, 0.18)), tip, 9)[:-1]
    outline += scallops(tip, bottom, 5, 0.018, center)
    outline += [bottom, Vector((0.0, -0.035))]
    outline = list(reversed(outline))  # 반시계
    for side in (-1, 1):
        slab(bm, outline, 0.016, wing_frame(root, side, 20), 0, bevel=0.005)
    flat_ngons(bm)
    return finish("angel_wings_01", bm, root, ["Cream"], "천사 날개", ["Chest"], "wings")


def devil_wings_01(body: Body) -> bpy.types.Object:
    """악마 날개: 박쥐 날개. 검은 뼈대(팔과 손가락 세 개) 사이에 빨간 막이 오목하게 걸립니다."""
    bm = bmesh.new()
    root = wing_root(body)
    wrist = Vector((0.1, 0.165))
    tips = [Vector((0.23, 0.12)), Vector((0.2, 0.0)), Vector((0.13, -0.075)), Vector((0.04, -0.075))]
    outline = [Vector((0.0, 0.04)), wrist]
    for a, b in zip(tips, tips[1:]):
        outline += scallops(a, b, 1, -0.022, wrist, samples=6)
    outline += [tips[-1], Vector((0.0, -0.03))]
    outline = list(reversed(outline))
    for side in (-1, 1):
        frame = wing_frame(root, side, 20)
        slab(bm, outline, 0.012, frame, 1, bevel=0.004)

        def world(p: Vector, frame: Matrix = frame) -> Vector:
            return frame @ Vector((p.x, 0.0, p.y))

        tube(bm, [world(Vector((0.0, 0.04))), world(Vector((0.05, 0.12))), world(wrist)], [0.013, 0.012, 0.011], 8, 0)
        tube(bm, [world(wrist), world(wrist + Vector((-0.004, 0.03)))], [0.008, 0.002], 6, 0)  # 손목 발톱
        for t in tips:
            tube(bm, [world(wrist), world((wrist + t) / 2), world(t)], [0.009, 0.007, 0.005], 6, 0)
    flat_ngons(bm)
    return finish("devil_wings_01", bm, root, ["Dark", "Red"], "악마 날개", ["Chest"], "wings")


def butterfly_wings_01(body: Body) -> bpy.types.Object:
    """나비 날개: 둥근 보라 윗날개 밑에 겹친 분홍 아랫날개, 윗날개 뒷면에 노란 점 두 개."""
    bm = bmesh.new()
    root = wing_root(body)
    upper = rounded_polygon([Vector((0.0, 0.03)), Vector((0.06, 0.19)), Vector((0.21, 0.2)), Vector((0.22, 0.07)), Vector((0.04, 0.0))], 0.06, 4)
    lower = rounded_polygon([Vector((0.0, 0.04)), Vector((0.15, 0.01)), Vector((0.135, -0.11)), Vector((0.05, -0.14))], 0.05, 5)
    spots = [(Vector((0.15, 0.13)), 0.026), (Vector((0.09, 0.07)), 0.016)]
    for side in (-1, 1):
        frame = wing_frame(root, side, 15)
        # 거울 쪽 날개는 로컬 +y가 앞을 보므로, 등 뒤(+Y)를 향하는 쪽을 따로 구합니다.
        back = 1.0 if frame.col[1].to_3d().y > 0 else -1.0
        slab(bm, upper, 0.012, frame, 0, bevel=0.004)
        slab(bm, lower, 0.012, frame @ Matrix.Translation((0.0, -0.004 * back, 0.0)), 1, bevel=0.004)  # 윗날개 밑으로
        for center, radius in spots:
            spot = rounded_polygon([center + Vector((dx, dy)) * radius for dx, dy in ((-1, -1), (1, -1), (1, 1), (-1, 1))], radius, 2)
            slab(bm, spot, 0.004, frame @ Matrix.Translation((0.0, 0.0085 * back, 0.0)), 2, bevel=0.0015)
    flat_ngons(bm)
    return finish("butterfly_wings_01", bm, root, ["Purple", "Pink", "Yellow"], "나비 날개", ["Chest"], "wings")


# ───────────────────────── 예전 임시 장식 5종 (단계 4) ─────────────────────────
# 이미 저장된 캐릭터 파일의 pos·rot는 예전 기본 도형 임시 장식의 원점·축을 기준으로 합니다.
# 새 모델도 원점과 회전을 그 자리에 맞춰야 예전 파일을 열었을 때 같은 곳에 같은 방향으로 놓입니다.
# 값은 Unity에서 잰 처음 자리 (캐릭터 기준 Unity 좌표의 원점, 회전 행렬 행 단위).
IDENTITY = ((1.0, 0.0, 0.0), (0.0, 1.0, 0.0), (0.0, 0.0, 1.0))
LEGACY = {
    "hat_01": ((0.0, 0.96254, -0.00195), IDENTITY),
    "glasses_01": ((0.0, 0.85254, 0.15805), IDENTITY),
    "backpack_01": ((0.0, 0.53006, -0.1023), ((1.0, 0.0, 0.0), (0.0, 0.99797, 0.0637), (0.0, -0.0637, 0.99797))),
    "crown_01": ((0.0, 0.98254, -0.00195), IDENTITY),
    "wand_01": ((0.40296, 0.56601, -0.00765), ((0.0, 0.0, -1.0), (0.0, 1.0, 0.0), (1.0, 0.0, 0.0))),
}


def legacy_frame(item_id: str) -> tuple[Vector, Matrix]:
    """예전 임시 장식의 원점과 회전 (Blender 월드)."""
    position, rows = LEGACY[item_id]
    to_blender = ac.TO_UNITY.transposed()
    return to_blender @ Vector(position), to_blender @ Matrix(rows) @ ac.TO_UNITY


def place_local(bm: bmesh.types.BMesh, origin: Vector, rotation: Matrix) -> None:
    """장식 로컬 좌표로 만든 bmesh를 월드 자리로 옮깁니다 (finish가 다시 로컬로 되돌림)."""
    bmesh.ops.transform(bm, matrix=Matrix.Translation(origin) @ rotation.to_4x4(), verts=bm.verts)


def lathe(bm: bmesh.types.BMesh, center: Vector, profile: list[tuple[float, float]], segments: int,
          materials: int | list[int], closed: bool = False) -> None:
    """(반지름, 높이) 단면을 세로축(+Z) 둘레로 돌린 모양 (모자, 왕관 테). 반지름 0인 점은 꼭짓점 하나로 닫습니다."""
    rings = []
    for r, z in profile:
        if r < 1e-6:
            rings.append([bm.verts.new(center + Vector((0.0, 0.0, z)))])
        else:
            rings.append([bm.verts.new(center + Vector((r * math.cos(a), r * math.sin(a), z)))
                          for a in (2 * math.pi * k / segments for k in range(segments))])
    spans = len(rings) if closed else len(rings) - 1
    for i in range(spans):
        a, b = rings[i], rings[(i + 1) % len(rings)]
        material = materials[i] if isinstance(materials, list) else materials
        for k in range(segments):
            k2 = (k + 1) % segments
            if len(a) == 1:
                face = bm.faces.new((a[0], b[k], b[k2]))
            elif len(b) == 1:
                face = bm.faces.new((a[k], a[k2], b[0]))
            else:
                face = bm.faces.new((a[k], a[k2], b[k2], b[k]))
            face.material_index = material


def head_radius_at(body: Body, height: float) -> float:
    """머리(공에 가까움) 단면의 반지름."""
    dz = height - body.head_center.z
    return math.sqrt(max(body.head_radius ** 2 - dz * dz, 0.0))


def hat_01(body: Body) -> bpy.types.Object:
    """모자: 빨간 중절모 모양. 넓은 챙과 둥근 윗부분, 크림색 띠."""
    bm = bmesh.new()
    origin, rotation = legacy_frame("hat_01")
    crown = head_radius_at(body, origin.z) + 0.012
    profile = [(0.0, -0.006), (0.165, -0.006), (0.176, 0.0), (0.165, 0.008), (crown + 0.003, 0.008),
               (crown + 0.002, 0.032), (crown, 0.09), (crown - 0.012, 0.113), (crown - 0.04, 0.122), (0.0, 0.124)]
    lathe(bm, Vector(), profile, 28, [0, 0, 0, 0, 1, 0, 0, 0, 0])
    place_local(bm, origin, rotation)
    return finish("hat_01", bm, origin, ["Red", "Cream"], "모자", ["Head"], "head", rotation=rotation)


def crown_01(body: Body) -> bpy.types.Object:
    """왕관: 금색 테 위에 끝이 둥근 뾰족한 다섯 개, 앞에 빨간 보석."""
    bm = bmesh.new()
    origin, rotation = legacy_frame("crown_01")
    r = head_radius_at(body, origin.z) + 0.008
    lathe(bm, Vector(), [(r - 0.006, -0.004), (r + 0.006, -0.004), (r + 0.006, 0.034), (r - 0.006, 0.034)], 20, 0, closed=True)
    for k in range(5):
        a = 2 * math.pi * k / 5
        out = Vector((math.sin(a), -math.cos(a), 0.0))
        base = out * r + Vector((0, 0, 0.03))
        tip = out * (r + 0.006) + Vector((0, 0, 0.078))
        tube(bm, [base, (base + tip) / 2, tip], [0.016, 0.01, 0.004], 6, 0)
        sphere(bm, tip + Vector((0, 0, 0.004)), 0.009, 0, u=6, v=5)
    sphere(bm, Vector((0, -(r + 0.007), 0.015)), 0.013, 1, u=10, v=8, scale=(1.0, 0.6, 1.0))
    place_local(bm, origin, rotation)
    return finish("crown_01", bm, origin, ["Gold", "Red"], "왕관", ["Head"], "head", rotation=rotation)


def glasses_01(body: Body) -> bpy.types.Object:
    """안경: 둥근 검은 테 두 개와 코 다리, 머리 옆을 따라 뒤로 가는 다리."""
    bm = bmesh.new()
    origin, rotation = legacy_frame("glasses_01")
    c = body.head_center
    lens, wire = 0.032, 0.0055  # 테 굵기 지름 1.1cm
    for side in (-1, 1):
        center = origin + Vector((0.05 * side, 0.0, 0.0))
        tube(bm, circle(center, Vector((0, 1, 0)), lens, 16), [wire] * 16, 6, 0, closed=True)
        # 다리: 테 바깥 끝에서 머리 옆 표면을 0.9cm 띄워 따라 귀 쪽까지
        z = origin.z + 0.006
        reach = head_radius_at(body, z) + 0.009
        start = origin + Vector((side * (0.05 + lens), 0.004, 0.006))
        points = [start]
        for degrees in (45, 72, 98):
            a = math.radians(degrees)
            points.append(Vector((c.x + side * math.sin(a) * reach, c.y - math.cos(a) * reach, z)))
        tube(bm, spline(points, 8), [wire] * 8, 6, 0)
    bridge = [origin + Vector((-0.05 + lens, 0.0, 0.004)), origin + Vector((0.0, -0.002, 0.014)), origin + Vector((0.05 - lens, 0.0, 0.004))]
    tube(bm, bezier(*bridge, 5), [wire] * 5, 6, 0)
    return finish("glasses_01", bm, origin, ["Dark"], "안경", ["Head"], "head", rotation=rotation)


def backpack_01(body: Body) -> bpy.types.Object:
    """가방: 등에 멘 둥근 파란 가방, 노란 앞주머니와 검은 손잡이."""
    bm = bmesh.new()
    origin, rotation = legacy_frame("backpack_01")
    # 가방 로컬 좌표 (원점 = 등 표면, +Y = 뒤, +Z = 위)
    upright = frame_axes(Vector((0.0, 0.042, 0.0)), Vector((1, 0, 0)), Vector((0, 0, 1)))
    body_outline = rounded_polygon([Vector((-0.1, -0.11)), Vector((0.1, -0.11)), Vector((0.1, 0.11)), Vector((-0.1, 0.11))], 0.05, 4)
    slab(bm, body_outline, 0.084, upright, 0, bevel=0.018)
    pocket = rounded_polygon([Vector((-0.07, -0.095)), Vector((0.07, -0.095)), Vector((0.07, -0.01)), Vector((-0.07, -0.01))], 0.025, 3)
    slab(bm, pocket, 0.026, upright @ Matrix.Translation((0.0, 0.048, 0.0)), 1, bevel=0.008)
    tube(bm, bezier(Vector((-0.035, 0.042, 0.1)), Vector((0.0, 0.042, 0.165)), Vector((0.035, 0.042, 0.1)), 7), [0.0065] * 7, 6, 2)
    place_local(bm, origin, rotation)
    return finish("backpack_01", bm, origin, ["Blue", "Yellow", "Dark"], "가방", ["Chest", "Hips"], "body", rotation=rotation)


def wand_01(body: Body) -> bpy.types.Object:
    """요술봉: 보라 막대 끝에 노란 별. 별은 손에 들었을 때 정면을 봅니다."""
    bm = bmesh.new()
    origin, rotation = legacy_frame("wand_01")
    # 요술봉 로컬 좌표: 막대 = +Z, 별의 앞면 = -X (예전 임시 모델과 같은 축)
    tube(bm, [Vector((0, 0, z)) for z in (-0.045, 0.0, 0.08, 0.16)], [0.0085, 0.0085, 0.0085, 0.008], 8, 0)
    sphere(bm, Vector((0, 0, -0.045)), 0.011, 1, u=8, v=6)
    star = [Vector((math.cos(a) * r, math.sin(a) * r))
            for a, r in ((math.pi / 2 + math.pi / 5 * k, 0.05 if k % 2 == 0 else 0.023) for k in range(10))]
    slab(bm, star, 0.018, frame_axes(Vector((0, 0, 0.2)), Vector((0, 1, 0)), Vector((0, 0, 1))), 1, bevel=0.004)
    flat_ngons(bm)
    place_local(bm, origin, rotation)
    return finish("wand_01", bm, origin, ["Purple", "Yellow"], "요술봉", HAND_BONES, "hand", rotation=rotation)


# ───────────────────────── 원격(지시서 019) 장식 4종 ─────────────────────────
# PaintWorld 쪽 작업에서 도형·에셋으로 먼저 만든 장식. 원점·회전을 그 처음 자리에 맞춥니다 (LEGACY와 같은 이유).
LEGACY.update({
    "wings_01": ((0.0, 0.55872, -0.12417), ((1.0, 0.0, 0.0), (0.0, 0.99797, 0.0637), (0.0, -0.0637, 0.99797))),
    "water_gun_01": LEGACY["wand_01"],
    "sword_01": LEGACY["wand_01"],
    "staff_01": LEGACY["wand_01"],
})


def wings_01(body: Body) -> bpy.types.Object:
    """날개: 하얀 깃털 세 장을 부채처럼 겹쳐 펼치고, 뿌리를 둥근 덮깃으로 감싼 작은 날개 (천사 날개보다 단순하고 귀여운 모양)."""
    bm = bmesh.new()
    origin, rotation = legacy_frame("wings_01")
    root = wing_root(body)
    for side in (-1, 1):
        base = wing_frame(root, side, 18)
        for i, (length, width, lift) in enumerate(((0.25, 0.1, 32), (0.21, 0.09, 12), (0.165, 0.08, -8))):
            # 깃털 하나: 뿌리는 좁고 끝은 둥근 물방울. 위 깃털일수록 길고 높이 들림. 겹친 깃털이 맞붙지 않게 조금씩 뒤로
            feather = rounded_polygon([Vector((0.0, -width * 0.3)), Vector((length, -width * 0.5)),
                                       Vector((length, width * 0.5)), Vector((0.0, width * 0.3))], width * 0.48, 4)
            tilt = Matrix.Rotation(math.radians(lift), 4, "Y").inverted()
            offset = Matrix.Translation((0.0, 0.006 * i, 0.012 - 0.012 * i))
            slab(bm, feather, 0.014, base @ offset @ tilt, 0, bevel=0.004)
        covert = rounded_polygon([Vector((-0.01, -0.035)), Vector((0.095, -0.02)), Vector((0.095, 0.065)), Vector((-0.01, 0.06))], 0.035, 4)
        slab(bm, covert, 0.018, base @ Matrix.Translation((0.0, -0.006, 0.0)), 0, bevel=0.005)
    flat_ngons(bm)
    return finish("wings_01", bm, origin, ["White"], "날개", ["Chest"], "wings", rotation=rotation)


def water_gun_01(body: Body) -> bpy.types.Object:
    """물총: 하늘색 몸통이 앞을 보고, 주황 손잡이를 쥡니다. 위에 노란 물통, 앞에 주황 총구."""
    bm = bmesh.new()
    origin, rotation = legacy_frame("water_gun_01")
    s = hand_socket()
    side_view = frame_axes(s, Vector((0, -1, 0)), Vector((0, 0, 1)))  # 로컬 x = 앞, z = 위, 두께 = 좌우
    grip = rounded_polygon([Vector((-0.02, -0.05)), Vector((0.012, -0.05)), Vector((0.022, 0.05)), Vector((-0.014, 0.05))], 0.012, 3)
    slab(bm, grip, 0.034, side_view, 1, bevel=0.006)
    barrel = rounded_polygon([Vector((-0.045, 0.04)), Vector((0.12, 0.05)), Vector((0.12, 0.095)), Vector((-0.045, 0.105))], 0.022, 3)
    slab(bm, barrel, 0.05, side_view, 0, bevel=0.01)
    tank = s + Vector((0.0, 0.01, 0.13))
    sphere(bm, tank, 0.034, 2, u=12, v=8, scale=(0.85, 1.1, 0.85))
    tube(bm, [tank + Vector((0, 0, 0.02)), tank + Vector((0, 0, 0.042))], [0.012, 0.012], 8, 1)  # 물통 마개
    muzzle = side_view @ Vector((0.12, 0.0, 0.0725))
    tube(bm, [muzzle, muzzle + Vector((0, -0.035, 0)), muzzle + Vector((0, -0.04, 0))], [0.016, 0.016, 0.01], 10, 1)
    tube(bm, [s + Vector((0, -0.015, 0.03)), s + Vector((0, -0.035, 0.02)), s + Vector((0, -0.04, 0.035))], [0.006] * 3, 6, 1)  # 방아쇠
    flat_ngons(bm)
    return finish("water_gun_01", bm, origin, ["Cyan", "Orange", "Yellow"], "물총", HAND_BONES, "hand", rotation=rotation)


def sword_01(body: Body) -> bpy.types.Object:
    """검: 갈색 손잡이를 쥐고 은색 날이 위로. 금색 코등이와 손잡이 끝 구슬. 날의 넓은 면이 정면을 봅니다."""
    bm = bmesh.new()
    origin, rotation = legacy_frame("sword_01")
    s = hand_socket()
    tube(bm, [s + Vector((0, 0, z)) for z in (-0.05, 0.0, 0.05)], [0.013, 0.012, 0.013], 8, 0)
    sphere(bm, s + Vector((0, 0, -0.062)), 0.018, 1, u=10, v=8)
    guard = rounded_polygon([Vector((-0.065, -0.011)), Vector((0.065, -0.011)), Vector((0.065, 0.011)), Vector((-0.065, 0.011))], 0.01, 3)
    slab(bm, guard, 0.03, frame_axes(s + Vector((0, 0, 0.062)), Vector((1, 0, 0)), Vector((0, 0, 1))), 1, bevel=0.005)
    blade = [Vector((-0.022, 0.07)), Vector((0.022, 0.07)), Vector((0.022, 0.30)), Vector((0.0, 0.345)), Vector((-0.022, 0.30))]
    slab(bm, blade, 0.012, frame_axes(s, Vector((1, 0, 0)), Vector((0, 0, 1))), 2, bevel=0.004)
    flat_ngons(bm)
    return finish("sword_01", bm, origin, ["Brown", "Gold", "Silver"], "검", HAND_BONES, "hand", rotation=rotation)


def staff_01(body: Body) -> bpy.types.Object:
    """마법 지팡이: 살짝 굽은 갈색 나무 막대, 위 끝이 말려 하늘색 구슬을 감쌉니다. 금색 고리 두 개."""
    bm = bmesh.new()
    origin, rotation = legacy_frame("staff_01")
    s = hand_socket()
    shaft = spline([s + Vector((0, 0, -0.1)), s + Vector((0.004, 0, 0.05)), s + Vector((-0.004, 0, 0.18)), s + Vector((0, 0, 0.25))], 10)
    tube(bm, shaft, [0.012, 0.012, 0.0115, 0.0115, 0.011, 0.011, 0.0105, 0.0105, 0.01, 0.01], 8, 0)
    orb = s + Vector((0, 0, 0.295))
    curl = [orb + Vector((0.045 * math.sin(a), 0.0, -0.045 * math.cos(a))) for a in (math.radians(d) for d in range(0, 300, 30))]
    tube(bm, [s + Vector((0, 0, 0.24))] + curl, [0.01] * 3 + [0.009] * 4 + [0.007] * 3 + [0.004], 8, 0)
    sphere(bm, orb, 0.03, 2, u=14, v=10)
    for z in (0.0, 0.215):
        tube(bm, circle(s + Vector((0, 0, z)), Vector((0, 0, 1)), 0.0135, 12), [0.004] * 12, 6, 1, closed=True)
    return finish("staff_01", bm, origin, ["Brown", "Gold", "Cyan"], "마법 지팡이", HAND_BONES, "hand", rotation=rotation)


DRAFTS = {
    "cat_ears_01": cat_ears_01,
    "dog_ears_01": dog_ears_01,
    "bunny_ears_01": bunny_ears_01,
    "bear_ears_01": bear_ears_01,
    "santa_hat_01": santa_hat_01,
    "reindeer_antlers_01": reindeer_antlers_01,
    "halo_01": halo_01,
    "devil_horns_01": devil_horns_01,
    "cat_tail_01": cat_tail_01,
    "dog_tail_01": dog_tail_01,
    "fox_tail_01": fox_tail_01,
    "devil_tail_01": devil_tail_01,
    "scarf_01": scarf_01,
    "candy_cane_01": candy_cane_01,
    "balloon_01": balloon_01,
    "flower_01": flower_01,
    "ice_cream_01": ice_cream_01,
    "angel_wings_01": angel_wings_01,
    "devil_wings_01": devil_wings_01,
    "butterfly_wings_01": butterfly_wings_01,
    "hat_01": hat_01,
    "glasses_01": glasses_01,
    "backpack_01": backpack_01,
    "crown_01": crown_01,
    "wand_01": wand_01,
    "wings_01": wings_01,
    "water_gun_01": water_gun_01,
    "sword_01": sword_01,
    "staff_01": staff_01,
}


def main() -> None:
    args = ac.script_args()
    force = "--force" in args
    ids = [a for a in args if not a.startswith("--")] or list(DRAFTS)
    body = Body()
    made = []
    for item_id in ids:
        if item_id not in DRAFTS:
            raise SystemExit(f"초안이 없는 장식: {item_id} (가능: {', '.join(DRAFTS)})")
        if bpy.data.objects.get(item_id) is not None and not force:
            print(f"[drafts] {item_id}: 이미 있어 건너뜀 (--force로 다시 만들기)")
            continue
        obj = DRAFTS[item_id](body)
        made.append(f"{item_id}({ac.triangle_count(obj.data)}면)")
    bpy.ops.wm.save_mainfile()
    print(f"[drafts] 만듦: {', '.join(made) or '없음'}")


main()
