using UnityEngine;

namespace HumanCrane
{
    /// <summary>Point-in-box test that respects the BoxCollider's center, size, rotation and scale.</summary>
    public static class BoxVolume
    {
        public static bool Contains(BoxCollider box, Vector3 worldPoint)
        {
            if (box == null) return false;
            Vector3 local = box.transform.InverseTransformPoint(worldPoint) - box.center;
            Vector3 half = box.size * 0.5f;
            return Mathf.Abs(local.x) <= half.x && Mathf.Abs(local.y) <= half.y && Mathf.Abs(local.z) <= half.z;
        }

        public static Vector3 Center(BoxCollider box)
        {
            return box != null ? box.transform.TransformPoint(box.center) : Vector3.zero;
        }

        public static void DrawGizmo(BoxCollider box, Color color)
        {
            if (box == null) return;
            Gizmos.matrix = box.transform.localToWorldMatrix;
            Gizmos.color = new Color(color.r, color.g, color.b, 0.15f);
            Gizmos.DrawCube(box.center, box.size);
            Gizmos.color = color;
            Gizmos.DrawWireCube(box.center, box.size);
            Gizmos.matrix = Matrix4x4.identity;
        }
    }
}
