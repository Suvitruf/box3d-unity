using System.Collections.Generic;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine.TestTools.Constraints;
using Is = UnityEngine.TestTools.Constraints.Is;

namespace Box3D.Tests
{
    /// <summary>Polling contacts into a list the caller keeps.</summary>
    public class ContactSnapshotTests
    {
        private World _world;

        [SetUp]
        public void SetUp()
        {
            _world = World.Create(WorldDef.Default);
        }

        [TearDown]
        public void TearDown()
        {
            _world.Destroy();
        }

        [Test]
        public void List_HoldsTheSameContactsAsTheArray([Values(1, 4, 49)] int supports)
        {
            Body body = CreateBoxOnSupports(supports);
            // Leftovers from a larger earlier result.
            var contacts = new List<ContactData>(new ContactData[supports + 3]);

            Assert.AreEqual(supports, body.GetContacts(contacts));
            AssertEqual(body.GetContacts(), contacts);

            Shape shape = FirstShape(body);
            Assert.AreEqual(shape.GetContacts().Length, shape.GetContacts(contacts));
            AssertEqual(shape.GetContacts(), contacts);
        }

        [Test]
        public void StableContacts_DoNotAllocate()
        {
            Body body = CreateBoxOnSupports(4);
            Shape shape = FirstShape(body);
            var contacts = new List<ContactData>();
            body.GetContacts(contacts);
            shape.GetContacts(contacts);
            Assert.That(() => { body.GetContacts(contacts); }, Is.Not.AllocatingGCMemory());
            Assert.That(() => { shape.GetContacts(contacts); }, Is.Not.AllocatingGCMemory());
        }

        [Test]
        public void NoContacts_ClearTheList()
        {
            Body body = CreateBoxOnSupports(1);
            var contacts = new List<ContactData>();
            Assert.AreEqual(1, body.GetContacts(contacts));
            body.SetTransform(new float3(0f, 50f, 0f), quaternion.identity);
            _world.Step(1f / 60f, 4);
            Assert.AreEqual(0, body.GetContacts(contacts));
            Assert.IsEmpty(contacts);
        }

        private static void AssertEqual(ContactData[] expected, List<ContactData> actual)
        {
            Assert.AreEqual(expected.Length, actual.Count);
            for (int i = 0; i < expected.Length; i++)
            {
                Assert.AreEqual(expected[i].ShapeA, actual[i].ShapeA);
                Assert.AreEqual(expected[i].ShapeB, actual[i].ShapeB);
                CollectionAssert.AreEqual(expected[i].Manifolds, actual[i].Manifolds);
            }
        }

        private static Shape FirstShape(Body body)
        {
            var ids = new ShapeId[1];
            body.GetShapes(ids);
            return new Shape(ids[0]);
        }

        // A wide box resting on a row of small static boxes: one contact per support.
        private Body CreateBoxOnSupports(int supports)
        {
            for (int i = 0; i < supports; i++)
            {
                BodyDef support = BodyDef.Default;
                support.Position = new float3(i - (supports - 1) * 0.5f, 0f, 0f);
                BoxHull hull = BoxHull.CreateCube(0.25f);
                _world.CreateBody(support).CreateHullShape(ShapeDef.Default, in hull);
            }

            BodyDef def = BodyDef.Default;
            def.Type = BodyType.Dynamic;
            def.Position = new float3(0f, 0.5f, 0f);
            Body body = _world.CreateBody(def);
            BoxHull box = BoxHull.Create(supports * 0.5f + 0.5f, 0.25f, 0.5f);
            body.CreateHullShape(ShapeDef.Default, in box);
            for (int i = 0; i < 5; i++) _world.Step(1f / 60f, 4);
            return body;
        }
    }
}
