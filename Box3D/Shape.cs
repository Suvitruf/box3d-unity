using System;
using System.Buffers;
using System.Collections.Generic;

namespace Box3D
{
    /// <summary>A collision shape attached to a body. Thin value wrapper over a shape id.</summary>
    public partial struct Shape : IEquatable<Shape>
    {
        public ShapeId Id;

        /// <summary>Wraps a shape id — the way back into the wrapper API from ids delivered by
        /// events (e.g. <see cref="ContactBeginTouchEvent.ShapeIdA"/>) or query results. Cheap and
        /// unchecked; test <see cref="IsValid"/>, or use <see cref="World.TryGetShape"/> for the
        /// validated form.</summary>
        public Shape(ShapeId id) => Id = id;

        public bool IsValid => UnsafeBindings.b3Shape_IsValid(Id);

        public void Destroy(bool updateBodyMass = true)
        {
            if (Id.IsNull || !IsValid)
            {
                Id = default;
                return;
            }
            UnsafeBindings.b3DestroyShape(Id, updateBodyMass);
            Id = default;
        }

        /// <summary>Application-specific data attached to the shape.</summary>
        public unsafe IntPtr UserData
        {
            get => (IntPtr)UnsafeBindings.b3Shape_GetUserData(Id);
            set => UnsafeBindings.b3Shape_SetUserData(Id, (void*)value);
        }

        /// <summary>The body-local bounding box of a hull shape's vertices. Only valid for
        /// <see cref="ShapeType.Hull"/> shapes; box hulls are exactly this box. Useful for building
        /// an oriented-box approximation of the hull in world space (bounds × body transform).</summary>
        public unsafe B3Aabb GetHullLocalBounds() => UnsafeBindings.b3Shape_GetHull(Id)->Aabb;

        /// <summary>Replaces the sphere geometry of a sphere shape.</summary>
        public unsafe void SetSphere(in Sphere sphere)
        {
            Sphere local = sphere;
            UnsafeBindings.b3Shape_SetSphere(Id, &local);
        }

        /// <summary>Replaces the capsule geometry of a capsule shape.</summary>
        public unsafe void SetCapsule(in Capsule capsule)
        {
            Capsule local = capsule;
            UnsafeBindings.b3Shape_SetCapsule(Id, &local);
        }

        /// <summary>Snapshots every contact currently on this shape — the touching shapes and their
        /// manifold(s) (points, normal, separation, impulses), as of the last <c>World.Step</c>.
        ///
        /// <para>Each native b3ContactData reaches its manifolds through internal engine memory that
        /// may become invalid — that pointer must never be stored. This copies the manifold data into
        /// managed memory here, so every returned <see cref="ContactData"/> is a safe snapshot.
        /// Querying contacts needs no opt-in (unlike the contact <i>event</i> stream, which requires
        /// <c>ShapeDef.EnableContactEvents</c>).</para>
        ///
        /// <para>Because box3d uses speculative collision, some points may be separated (positive
        /// <see cref="ManifoldPoint.Separation"/>) — near but not yet touching. Filter on
        /// <c>Separation &lt;= 0</c> if you only want points in contact. (<see cref="Body.GetContacts"/>
        /// returns only touching contacts.)</para></summary>
        public unsafe ContactData[] GetContacts()
        {
            int capacity = UnsafeBindings.b3Shape_GetContactCapacity(Id);
            if (capacity == 0) return Array.Empty<ContactData>();

            Span<b3ContactData> buffer = capacity <= 32
                ? stackalloc b3ContactData[capacity]
                : new b3ContactData[capacity];
            int count;
            fixed (b3ContactData* p = buffer)
            {
                count = UnsafeBindings.b3Shape_GetContactData(Id, p, capacity);
            }

            var result = new ContactData[count];
            for (int i = 0; i < count; i++)
            {
                result[i] = ContactData.FromNative(buffer[i]);
            }
            return result;
        }

        /// <summary>Snapshots the contacts like <see cref="GetContacts()"/>, but into a list you keep:
        /// it is overwritten, its <see cref="ContactData.Manifolds"/> arrays are reused, and a stable set
        /// of contacts costs no allocations. Contacts taken from the list change on the next call, so
        /// copy what you need to keep. Returns the number of contacts.</summary>
        public unsafe int GetContacts(List<ContactData> results)
        {
            if (results == null) throw new ArgumentNullException(nameof(results));

            const int StackCapacity = 32;
            int capacity = UnsafeBindings.b3Shape_GetContactCapacity(Id);
            b3ContactData[] rented = null;
            Span<b3ContactData> buffer = capacity <= StackCapacity
                ? stackalloc b3ContactData[StackCapacity]
                : rented = ArrayPool<b3ContactData>.Shared.Rent(capacity);
            int count = 0;
            if (capacity > 0)
            {
                fixed (b3ContactData* p = buffer)
                {
                    count = UnsafeBindings.b3Shape_GetContactData(Id, p, capacity);
                }
            }

            ContactData.Fill(results, buffer.Slice(0, count));
            if (rented != null) ArrayPool<b3ContactData>.Shared.Return(rented);
            return count;
        }

        public bool Equals(Shape other)
        {
            return Id.Equals(other.Id);
        }

        public override bool Equals(object obj)
        {
            return obj is Shape other && Equals(other);
        }

        public override int GetHashCode()
        {
            return Id.GetHashCode();
        }
        public static bool operator ==(Shape left, Shape right)
        {
            return left.Equals(right);
        }

        public static bool operator !=(Shape left, Shape right)
        {
            return !left.Equals(right);
        }

    }
}
