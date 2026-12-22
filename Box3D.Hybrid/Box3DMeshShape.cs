using Unity.Mathematics;
using UnityEngine;

namespace Box3D.Hybrid
{
    /// <summary>A triangle mesh shape from a mesh asset, analogous to a non-convex MeshCollider.
    /// STATIC BODIES ONLY (box3d mesh shapes don't move). The mesh data is referenced by the shape,
    /// so this component keeps it alive until it is destroyed itself. Shapes with the same mesh, scale
    /// and placement on their body share one copy.</summary>
    [Icon("Packages/com.suvitruf.box3d/Box3D.Hybrid.Editor/Icons/Box3DMeshShape.png")]
    [AddComponentMenu("Box3D/Shapes/Mesh Shape")]
    public class Box3DMeshShape : Box3DShape
    {
        [SerializeField, Tooltip("Mesh to collide against. Must be Read/Write enabled.")]
        private Mesh Mesh;

        private MeshGeometry _geometry;

        /// <summary>Sets the source mesh. Must be set before the body creates the shape (Awake).</summary>
        public void SetMesh(Mesh mesh)
        {
            Mesh = mesh;
        }

        protected override Shape CreateShape(Body body, float3 localPosition, quaternion localRotation, float3 scale)
        {
            // Acquire before releasing what a disabled shape kept, so unchanged geometry is reused.
            MeshGeometry previous = _geometry;
            _geometry = null;
            try
            {
                return BuildShape(body, localPosition, localRotation, scale, out _geometry);
            }
            finally
            {
                previous?.Release();
            }
        }

        private Shape BuildShape(Body body, float3 localPosition, quaternion localRotation, float3 scale,
            out MeshGeometry geometry)
        {
            geometry = null;
            if (!Mesh)
            {
                Debug.LogError($"[Box3D] {name}: Box3DMeshShape has no mesh assigned.", this);
                return default;
            }
            if (body.GetBodyType() != Box3D.BodyType.Static)
            {
                Debug.LogWarning($"[Box3D] {name}: mesh shapes only work on Static bodies; " +
                                 "use Box3DHullShape (convex) for dynamic bodies.", this);
            }

            Vector3[] vertices = Mesh.vertices;
            int[] triangles = Mesh.triangles;
            if (vertices.Length < 3 || triangles.Length < 3)
            {
                Debug.LogError($"[Box3D] {name}: mesh '{Mesh.name}' has no readable geometry " +
                               "(is Read/Write enabled?).", this);
                return default;
            }

            MeshGeometry acquired = MeshGeometry.Acquire(vertices, triangles, LocalCenter, localPosition, localRotation, scale);
            Shape shape = CreateMeshShape(body, acquired);
            if (shape.IsValid) geometry = acquired;
            return shape;
        }

        // Takes over the caller's use of the geometry only when the shape is valid.
        private Shape CreateMeshShape(Body body, MeshGeometry geometry)
        {
            if (geometry == null) return default;

            Shape shape = default;
            try
            {
                shape = body.CreateMeshShape(BuildDef(), geometry.Mesh);
                return shape;
            }
            finally
            {
                if (!shape.IsValid) geometry.Release();
            }
        }

        // True crater collision from the dented vertices, reusing the visual mesh's topology.
        // The old geometry is referenced by the old shape, so it is stashed here and released
        // in ReleaseRebuiltGeometry once the base has destroyed that shape.
        private MeshGeometry _preRebuildGeometry;

        internal override Shape CreateRebuiltShape(Vector3[] vertices, int[] triangles)
        {
            if (vertices.Length < 3 || triangles == null || triangles.Length < 3) return default;

            MeshGeometry rebuilt = MeshGeometry.CreateUnique(vertices, triangles, LocalCenter,
                AttachedPosition, AttachedRotation, AttachedScale);
            Shape shape = CreateMeshShape(AttachedNativeBody, rebuilt);
            if (!shape.IsValid) return default;
            _preRebuildGeometry = _geometry;
            _geometry = rebuilt;
            return shape;
        }

        internal override void ReleaseRebuiltGeometry()
        {
            _preRebuildGeometry?.Release();
            _preRebuildGeometry = null;
        }

        // Kept while disabled, so pooled objects don't rebuild it each time. Dented geometry isn't:
        // enabling starts from the source mesh again.
        internal override void ReleaseGeometryOnDisable()
        {
            if (_geometry != null && !_geometry.IsShared) ReleaseGeometry();
        }

        internal override void ReleaseGeometry()
        {
            _geometry?.Release();
            _geometry = null; // idempotent: both the shape and its Box3DBody may call this
        }

#if UNITY_EDITOR
        internal override DetachedShape CreateDetachedShape(Body body, float3 localPosition, quaternion localRotation)
        {
            Shape shape = BuildShape(body, localPosition, localRotation, transform.lossyScale, out MeshGeometry geometry);
            return new DetachedShape(shape) { Mesh = geometry };
        }
#endif

        private void OnDrawGizmosSelected()
        {
            if (!Mesh) return;
            Gizmos.color = new Color(0.5f, 0.9f, 0.6f, 0.9f);
            Gizmos.matrix = transform.localToWorldMatrix;
            Gizmos.DrawWireMesh(Mesh, (Vector3)LocalCenter);
        }
    }
}
