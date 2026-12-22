using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace Box3D.Hybrid
{
    /// <summary>Native triangle mesh behind mesh shapes. Building one is slow, so shapes with the same
    /// mesh content and placement share it. Native shapes reference this memory: release it only after
    /// the shape is destroyed. Main thread only.</summary>
    internal sealed class MeshGeometry
    {
        private static readonly Dictionary<Key, MeshGeometry> Shared = new Dictionary<Key, MeshGeometry>();

        private readonly Key _key;
        private TriangleMesh _mesh;
        private int _users = 1;

        private MeshGeometry(TriangleMesh mesh, bool isShared, Key key)
        {
            _mesh = mesh;
            IsShared = isShared;
            _key = key;
        }

        internal TriangleMesh Mesh => _mesh;

        internal bool IsShared { get; }

        /// <summary>Number of different geometries currently shared.</summary>
        internal static int SharedCount => Shared.Count;

        /// <summary>Returns the shared geometry for this mesh and placement, building it on first use.
        /// Null when the engine rejects it. Each call needs its own <see cref="Release"/>.</summary>
        internal static MeshGeometry Acquire(Vector3[] vertices, int[] triangles, float3 center,
            float3 position, quaternion rotation, float3 scale)
        {
            // Equal placements differ by float noise once they went through world space.
            position = RoundToStep(position, 1f / (1 << 17));
            rotation = math.normalizesafe(new quaternion(RoundToStep(rotation.value, 1f / (1 << 20))));
            scale = RoundMantissa(scale);

            // Compare content, not the Mesh reference: code may edit a mesh between two uses.
            var content = new Hash128();
            content.Append(vertices);
            content.Append(triangles);
            var key = new Key(content, vertices.Length, triangles.Length, center, position, rotation, scale);
            if (Shared.TryGetValue(key, out MeshGeometry geometry))
            {
                geometry._users++;
                return geometry;
            }

            TriangleMesh mesh = Build(vertices, triangles, center, position, rotation, scale);
            if (!mesh.IsCreated) return null;
            geometry = new MeshGeometry(mesh, isShared: true, key);
            Shared.Add(key, geometry);
            return geometry;
        }

        /// <summary>Builds geometry for a single user, such as a dented mesh. Null when the engine
        /// rejects it.</summary>
        internal static MeshGeometry CreateUnique(Vector3[] vertices, int[] triangles, float3 center,
            float3 position, quaternion rotation, float3 scale)
        {
            TriangleMesh mesh = Build(vertices, triangles, center, position, rotation, scale);
            return mesh.IsCreated ? new MeshGeometry(mesh, isShared: false, default) : null;
        }

        /// <summary>Gives up one use; the last one frees the native memory.</summary>
        internal void Release()
        {
            if (_users == 0)
            {
                Debug.LogError("[Box3D] Mesh geometry was released more often than it was acquired.");
                return;
            }
            if (--_users > 0) return;
            if (IsShared) Shared.Remove(_key);
            _mesh.Destroy();
        }

        // Bakes placement and scale into the vertices: mesh creation takes no transform, and the engine
        // drops tiny triangles before applying a shape's scale.
        private static TriangleMesh Build(Vector3[] vertices, int[] triangles, float3 center,
            float3 position, quaternion rotation, float3 scale)
        {
            // Native scratch memory: a denting body rebuilds often, and these arrays are large.
            using var points = new NativeArray<float3>(vertices.Length, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
            Span<float3> destination = points.AsSpan();
            for (int i = 0; i < vertices.Length; i++)
            {
                destination[i] = position + math.mul(rotation, ((float3)vertices[i] + center) * scale);
            }
            if (scale.x * scale.y * scale.z >= 0f) return TriangleMesh.Create(destination, triangles);

            // Mesh collision is one-sided, and mirroring the vertices turns every triangle inside out.
            using var flipped = new NativeArray<int>(triangles, Allocator.Temp);
            Span<int> indices = flipped.AsSpan();
            for (int i = 0; i + 2 < indices.Length; i += 3)
            {
                (indices[i + 1], indices[i + 2]) = (indices[i + 2], indices[i + 1]);
            }
            return TriangleMesh.Create(destination, indices);
        }

        // Adding zero turns -0 into 0, which hash differently.
        private static float3 RoundToStep(float3 value, float step) => math.round(value / step) * step + 0f;

        private static float4 RoundToStep(float4 value, float step) => math.round(value / step) * step + 0f;

        // Relative rounding (to a few units in the last place): scales can be tiny or huge.
        private static float3 RoundMantissa(float3 value) => math.asfloat((math.asuint(value) + 4u) & ~7u) + 0f;

        private readonly struct Key : IEquatable<Key>
        {
            private readonly Hash128 _content;
            private readonly int2 _counts;
            private readonly float3 _center;
            private readonly float3 _position;
            private readonly quaternion _rotation;
            private readonly float3 _scale;

            internal Key(Hash128 content, int vertexCount, int indexCount, float3 center, float3 position,
                quaternion rotation, float3 scale)
            {
                _content = content;
                _counts = new int2(vertexCount, indexCount);
                _center = center;
                _position = position;
                _rotation = rotation;
                _scale = scale;
            }

            public bool Equals(Key other)
            {
                return _content == other._content && _counts.Equals(other._counts) && _center.Equals(other._center) &&
                       _position.Equals(other._position) && _rotation.Equals(other._rotation) && _scale.Equals(other._scale);
            }

            public override bool Equals(object obj) => obj is Key other && Equals(other);

            public override int GetHashCode()
            {
                return HashCode.Combine(_content, _position, _rotation, _scale);
            }
        }
    }
}
