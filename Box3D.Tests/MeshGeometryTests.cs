using System.Text.RegularExpressions;
using Box3D.Hybrid;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.TestTools;

namespace Box3D.Tests
{
    /// <summary>Sharing rules and lifetime of the native geometry behind mesh shapes.</summary>
    public class MeshGeometryTests
    {
        private static readonly int[] Triangles = { 0, 1, 2, 2, 1, 3 };
        private static readonly float3 One = new float3(1f);

        [Test]
        public void EqualContentAndPlacement_ShareOneGeometry()
        {
            int sharedBefore = MeshGeometry.SharedCount;
            int bytesBefore = UnsafeBindings.b3GetByteCount();
            MeshGeometry first = Acquire(Square(), float3.zero, quaternion.identity, One);
            int bytesForOne = UnsafeBindings.b3GetByteCount();

            quaternion turned = quaternion.Euler(1f, 2f, 3f);
            quaternion noisyIdentity = math.mul(math.inverse(turned), turned);
            var noisyScale = new float3(1f, 0.99999994f, 1.0000001f);
            MeshGeometry second = Acquire(Square(), new float3(-1e-7f, 0f, 1e-7f), noisyIdentity, noisyScale);

            Assert.AreSame(first, second);
            Assert.AreEqual(bytesForOne, UnsafeBindings.b3GetByteCount());
            first.Release();
            Assert.IsTrue(second.Mesh.IsCreated);
            Assert.AreEqual(bytesForOne, UnsafeBindings.b3GetByteCount());
            second.Release();
            Assert.AreEqual(sharedBefore, MeshGeometry.SharedCount);
            Assert.AreEqual(bytesBefore, UnsafeBindings.b3GetByteCount());
        }

        [Test]
        public void AnyDifference_GetsItsOwnGeometry()
        {
            int bytesBefore = UnsafeBindings.b3GetByteCount();
            Vector3[] edited = Square();
            edited[0].y = 0.001f;
            MeshGeometry[] all =
            {
                Acquire(Square(), float3.zero, quaternion.identity, One),
                Acquire(edited, float3.zero, quaternion.identity, One),
                Acquire(Square(), new float3(0f, 0.001f, 0f), quaternion.identity, One),
                Acquire(Square(), float3.zero, quaternion.RotateY(0.001f), One),
                Acquire(Square(), float3.zero, quaternion.identity, new float3(1f, 1f, 1.001f)),
                Acquire(Square(), float3.zero, quaternion.identity, new float3(-1f, 1f, 1f)),
                MeshGeometry.Acquire(Square(), Triangles, new float3(0f, 0.001f, 0f), float3.zero, quaternion.identity, One),
                MeshGeometry.Acquire(Square(), new[] { 0, 1, 2 }, float3.zero, float3.zero, quaternion.identity, One),
                MeshGeometry.CreateUnique(Square(), Triangles, float3.zero, float3.zero, quaternion.identity, One),
            };
            CollectionAssert.AllItemsAreUnique(all);
            foreach (MeshGeometry geometry in all) geometry.Release();
            Assert.AreEqual(bytesBefore, UnsafeBindings.b3GetByteCount());
        }

        [Test]
        public void DegenerateMesh_IsRejectedAndNotRemembered()
        {
            int sharedBefore = MeshGeometry.SharedCount;
            Assert.IsNull(Acquire(new Vector3[4], float3.zero, quaternion.identity, One));
            Assert.AreEqual(sharedBefore, MeshGeometry.SharedCount);
        }

        [Test]
        public void ExtraRelease_ReportsAnErrorInsteadOfFreeingTwice()
        {
            MeshGeometry geometry = Acquire(Square(), float3.zero, quaternion.identity, One);
            geometry.Release();
            int bytes = UnsafeBindings.b3GetByteCount();
            LogAssert.Expect(LogType.Error, new Regex("released more often"));
            geometry.Release();
            Assert.AreEqual(bytes, UnsafeBindings.b3GetByteCount());
        }

        [Test]
        public void SharedGeometry_OutlivesTheWorldOfItsFirstUser()
        {
            World first = World.Create(WorldDef.Default);
            World second = World.Create(WorldDef.Default);
            MeshGeometry a = Acquire(Square(), float3.zero, quaternion.identity, One);
            MeshGeometry b = Acquire(Square(), float3.zero, quaternion.identity, One);
            try
            {
                first.CreateBody(BodyDef.Default).CreateMeshShape(ShapeDef.Default, a.Mesh);
                second.CreateBody(BodyDef.Default).CreateMeshShape(ShapeDef.Default, b.Mesh);
                BodyDef sphereDef = BodyDef.Default;
                sphereDef.Type = BodyType.Dynamic;
                sphereDef.Position = new float3(0f, 0.6f, 0f);
                Body sphere = second.CreateBody(sphereDef);
                sphere.CreateSphereShape(ShapeDef.Default, new Sphere { Radius = 0.3f });

                first.Destroy();
                a.Release();
                for (int i = 0; i < 60; i++) second.Step(1f / 60f);
                Assert.AreEqual(0.3f, (float)sphere.Position.y, 0.02f);
            }
            finally
            {
                second.Destroy();
                b.Release();
            }
        }

        private static MeshGeometry Acquire(Vector3[] vertices, float3 position, quaternion rotation, float3 scale)
        {
            return MeshGeometry.Acquire(vertices, Triangles, float3.zero, position, rotation, scale);
        }

        // 4 x 4 m, facing up.
        private static Vector3[] Square()
        {
            return new[] { new Vector3(-2f, 0f, -2f), new Vector3(-2f, 0f, 2f), new Vector3(2f, 0f, -2f), new Vector3(2f, 0f, 2f) };
        }
    }
}
