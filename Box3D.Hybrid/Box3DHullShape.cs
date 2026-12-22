using System;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace Box3D.Hybrid
{
    /// <summary>A convex hull shape built from a mesh's vertices, analogous to a convex
    /// MeshCollider. The hull is cloned into the world at creation, so it works on dynamic bodies
    /// (unlike the concave <see cref="Box3DMeshShape"/>).</summary>
    [Icon("Packages/com.suvitruf.box3d/Box3D.Hybrid.Editor/Icons/Box3DHullShape.png")]
    [AddComponentMenu("Box3D/Shapes/Hull Shape")]
    public class Box3DHullShape : Box3DShape
    {
        [SerializeField, Tooltip("Mesh whose vertices define the convex hull. Must be Read/Write enabled.")]
        private Mesh Mesh;

        [SerializeField, Range(4, 64), Tooltip("Maximum hull vertices kept from the mesh. Round meshes are limited to 44 by the engine.")]
        private int MaxVertices = 64;

        // The engine rejects hulls with 255 or more half-edges. A hull made only of triangles has
        // 6V - 12 of them, so 44 vertices always fit; flat-sided hulls can keep more.
        private const int SafeMaxVertices = 44;

        private bool _exceedsHullLimit; // remembered so rebuilds don't retry a size that failed

        /// <summary>Sets the source mesh. Must be set before the body creates the shape (Awake).</summary>
        public void SetMesh(Mesh mesh)
        {
            Mesh = mesh;
            _exceedsHullLimit = false;
        }

        protected override Shape CreateShape(Body body, float3 localPosition, quaternion localRotation, float3 scale)
        {
            if (!Mesh)
            {
                Debug.LogError($"[Box3D] {name}: Box3DHullShape has no mesh assigned.", this);
                return default;
            }

            Vector3[] vertices = Mesh.vertices;
            if (vertices.Length < 4)
            {
                Debug.LogError($"[Box3D] {name}: mesh '{Mesh.name}' has too few readable vertices " +
                               "(is Read/Write enabled?).", this);
                return default;
            }

            Shape shape = CreateHullShape(body, vertices, localPosition, localRotation, scale);
            if (!shape.IsValid)
            {
                Debug.LogError($"[Box3D] {name}: no convex hull could be built from mesh '{Mesh.name}' " +
                               "(flat or degenerate geometry?).", this);
            }
            return shape;
        }

        private Shape CreateHullShape(Body body, Vector3[] vertices, float3 position, quaternion rotation, float3 scale)
        {
            // Native scratch memory: a denting body rebuilds often, and this array is large.
            using var scratch = new NativeArray<float3>(vertices.Length, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
            Span<float3> points = scratch.AsSpan();
            for (int i = 0; i < vertices.Length; i++)
            {
                points[i] = position + math.mul(rotation, ((float3)vertices[i] + LocalCenter) * scale);
            }

            Hull hull = Hull.Create(points, _exceedsHullLimit ? math.min(MaxVertices, SafeMaxVertices) : MaxVertices);
            if (!hull.IsCreated && !_exceedsHullLimit && MaxVertices > SafeMaxVertices)
            {
                hull = Hull.Create(points, SafeMaxVertices);
                _exceedsHullLimit = hull.IsCreated;
            }
            if (!hull.IsCreated) return default;

            try
            {
                return body.CreateHullShape(BuildDef(), hull);
            }
            finally
            {
                hull.Destroy(); // cloned into the world — safe to free immediately
            }
        }

        // Convex recompute from the dented vertices. Hulls bridge over craters, so this only
        // changes collision where the deformation flattens corners or edges.
        internal override Shape CreateRebuiltShape(Vector3[] vertices, int[] triangles)
        {
            if (vertices.Length < 4) return default;

            // Invalid when degenerate — the old hull stays.
            return CreateHullShape(AttachedNativeBody, vertices, AttachedPosition, AttachedRotation, AttachedScale);
        }

        private void OnDrawGizmosSelected()
        {
            // Approximate: draws the source mesh, not the exact convex hull (close enough to place).
            if (!Mesh) return;
            Gizmos.color = new Color(0.5f, 0.9f, 0.6f, 0.9f);
            Gizmos.matrix = transform.localToWorldMatrix;
            Gizmos.DrawWireMesh(Mesh, (Vector3)LocalCenter);
        }
    }
}
