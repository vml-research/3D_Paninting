using UnityEngine;

namespace Wonju.PaintApp
{
    /// <summary>선택한 장식에 테두리를 그립니다. 놓을 수 있으면 파랑, 놓을 수 없는 자리로 끌면 빨강.
    /// 마우스가 올라간 (선택 안 된) 장식에는 옅은 파랑 테두리를 그려 잡을 수 있음을 보여 줍니다.</summary>
    public class SelectionOutline : MonoBehaviour
    {
        static readonly int ColorId = Shader.PropertyToID("_OutlineColor");
        static readonly int WidthId = Shader.PropertyToID("_OutlineWidth");

        [SerializeField] AccessoryRig rig;
        [SerializeField] Shader shader;
        [SerializeField] float width = 0.004f;
        [SerializeField] Color validColor = new(0.18f, 0.44f, 0.93f);
        [SerializeField] Color invalidColor = new(0.85f, 0.23f, 0.23f);
        [SerializeField] Color hoverColor = new(0.55f, 0.74f, 1f);

        Material material;

        /// <summary>끄는 중 놓을 수 없는 자리면 true (빨간 테두리).</summary>
        public bool Invalid { get; set; }

        /// <summary>마우스가 올라간 장식 (없으면 null). DecorateController가 매 프레임 정합니다.</summary>
        public AccessoryRig.Placed Hovered { get; set; }

        void Awake() => material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };

        void OnDestroy()
        {
            Destroy(material);
            if (hoverMaterial != null) Destroy(hoverMaterial);
        }

        Material hoverMaterial;

        void LateUpdate()
        {
            var selected = rig.Selected;
            if (selected != null) Draw(selected, material, Invalid ? invalidColor : validColor);
            var hovered = Hovered;
            if (hovered != null && hovered != selected) // 빠진 장식은 Instance가 파괴돼 Draw에서 걸러짐
            {
                if (hoverMaterial == null) hoverMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                Draw(hovered, hoverMaterial, hoverColor);
            }
        }

        void Draw(AccessoryRig.Placed placed, Material mat, Color color)
        {
            if (placed.Instance == null) return;
            var filter = placed.Instance.GetComponent<MeshFilter>();
            if (filter == null || filter.sharedMesh == null) return;
            mat.SetVector(ColorId, color.linear);
            mat.SetFloat(WidthId, width);
            var renderParams = new RenderParams(mat) { layer = placed.Instance.gameObject.layer };
            var matrix = placed.Instance.localToWorldMatrix;
            for (int i = 0; i < filter.sharedMesh.subMeshCount; i++)
                Graphics.RenderMesh(renderParams, filter.sharedMesh, i, matrix);
        }
    }
}
