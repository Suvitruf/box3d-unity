using System;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

namespace Box3D.Hybrid
{
    /// <summary>Base class for shape components, analogous to Unity's Collider. When the GameObject
    /// (or an ancestor) has a <see cref="Box3DBody"/>, the shape attaches to it — including shapes
    /// on child GameObjects (compound colliders). A shape with no body anywhere above it creates
    /// its own static body, mirroring Unity's "collider without a rigidbody is static".
    /// Adding a shape in the editor auto-adds a <see cref="Box3DBody"/> when the hierarchy has
    /// none (set its type to Static for non-moving geometry).
    /// Friction and restitution can be changed at runtime; density is baked at creation.
    /// <see cref="Shape"/> is the native shape and <see cref="AttachedBody"/> the owning component;
    /// <see cref="Box3DWorld.TryGetShape"/> maps a query hit or event back to the component.</summary>
    public abstract class Box3DShape : MonoBehaviour
    {
        [SerializeField, Min(0f), Tooltip("Density in kg/m³ (mass = density × volume). Baked at creation.")]
        private float Density = 1000f;

        [SerializeField, Range(0f, 1f), Tooltip("Coulomb friction coefficient.")]
        private float Friction = 0.6f;

        [SerializeField, Range(0f, 1f), Tooltip("Bounciness. Only applies above the world's restitution speed threshold (~1 m/s), so gentle settling never bounces.")]
        private float Restitution;

        [SerializeField, Tooltip("Local offset of the shape from the body origin.")]
        private Vector3 Center = Vector3.zero;

        private Shape _shape;
        private WorldId _collisionWorldId;
        private CollisionLayerState _collisionLayerState;
        private Body _attachedBody; // the body this shape was created on (rebuilds recreate on it)
        private Body _ownBody; // only set when this shape has no Box3DBody and creates a static one
        private Box3DBody _owner; // the component whose body this is attached to (null for an orphan)
        private bool _defersMassUpdate; // the body updates its mass once after its last shape attaches

        // Every live component shape by native id, so a query result or event (a ShapeId) maps back
        // to its component — see Box3DWorld.TryGetShape. Shape userData already carries the owner
        // body's GCHandle for contact events, hence a separate table.
        private static readonly Dictionary<ShapeId, Box3DShape> Registry = new Dictionary<ShapeId, Box3DShape>();

        // The attach frame from AttachTo, kept so Inspector edits can rebuild geometry in place.
        private float3 _attachPosition;
        private quaternion _attachRotation = quaternion.identity;
        private float3 _attachScale = new float3(1f);

        protected float3 LocalCenter => Center;

        /// <summary>The underlying Box3D shape (valid while the component is active and attached to
        /// a live body). Its id changes whenever the shape is re-created, e.g. on re-enable.</summary>
        public Shape Shape => _shape;

        /// <summary>The <see cref="Box3DBody"/> component this shape is attached to, or null for a
        /// shape with no body on it or above it (it owns a private static body then). Valid alongside
        /// <see cref="Shape"/> — the component-layer twin of <c>Collider.attachedRigidbody</c>.</summary>
        public Box3DBody AttachedBody => _owner;

        /// <summary>The live component shape with this native id, or null. Backs
        /// <see cref="Box3DWorld.TryGetShape"/>.</summary>
        internal static Box3DShape FromId(ShapeId id)
        {
            if (!Registry.TryGetValue(id, out Box3DShape shape)) return null;
            if (shape && shape._shape.Id.Equals(id)) return shape;
            Registry.Remove(id); // the component went away without releasing (edit-mode teardown)
            return null;
        }

        protected float3 AttachedPosition => _attachPosition;
        protected quaternion AttachedRotation => _attachRotation;
        protected float3 AttachedScale => _attachScale;

        /// <summary>Sets friction, updating the live shape if it exists.</summary>
        public void SetFriction(float value)
        {
            Friction = value;
            if (_shape.IsValid) _shape.SetFriction(value);
        }

        /// <summary>Sets bounciness, updating the live shape if it exists.</summary>
        public void SetRestitution(float value)
        {
            Restitution = value;
            if (_shape.IsValid) _shape.SetRestitution(value);
        }

        /// <summary>Sets density (kg/m³), updating the live shape and its body's mass if it exists.
        /// Set before the body is created to have it apply at build time.</summary>
        public void SetDensity(float value)
        {
            Density = value;
            if (_shape.IsValid) _shape.SetDensity(value, updateBodyMass: true);
        }

#if UNITY_EDITOR
        // Runs when the component is added in the editor (and on context-menu Reset). Like
        // RequireComponent, but hierarchy-aware: a compound shape on a child of a body must NOT
        // get its own body (a nested Box3DBody splits the compound), so only orphan shapes get one.
        // For static geometry, set the auto-added body's type to Static.
        private void Reset()
        {
            if (!GetComponentInParent<Box3DBody>(true))
            {
                UnityEditor.Undo.AddComponent<Box3DBody>(gameObject);
            }
        }
#endif

        private void OnEnable()
        {
            if (_shape.IsValid) return; // the body may already have attached us from Awake
            Box3DBody owner = GetComponentInParent<Box3DBody>(true);
            if (owner)
            {
                owner.AttachShape(this);
                return;
            }

            Box3DWorld world = Box3DWorld.Instance;
            BodyDef def = BodyDef.Default; // static by default
            def.Position = transform.position;
            def.Rotation = transform.rotation;
            _ownBody = world.World.CreateBody(def);
            AttachTo(_ownBody, float3.zero, quaternion.identity, transform.lossyScale);
        }

        private void OnDisable()
        {
            ReleaseCollision();
            ReleaseGeometryOnDisable();
        }

        private void OnDestroy()
        {
            ReleaseCollision();
            // Geometry (mesh/height-field) is user-owned memory independent of the world — free it
            // even when the world was destroyed first. ReleaseGeometry is idempotent, so the owning
            // Box3DBody's sweep may run before or after this in any teardown order.
            ReleaseGeometry();
        }

        private void ReleaseCollision()
        {
            Registry.Remove(_shape.Id);
            Box3DBody owner = _owner;
            _owner = null;
            if (_ownBody.IsValid)
            {
                // Orphan shape: the self-created static body is ours (destroying it destroys the shape).
                _ownBody.Destroy();
            }
            else if (_shape.IsValid)
            {
                // Body-managed shape destroyed individually (component removed, or its child
                // GameObject destroyed while the body lives): remove the native shape so its
                // collision doesn't linger, and re-derive the body's mass. During whole-body
                // teardown the body's destroy already invalidated the id, so this no-ops there.
                bool isBodyActive = !owner || owner.gameObject.activeInHierarchy;
                if (!isBodyActive) owner.MarkMassOutdated();
                _shape.Destroy(updateBodyMass: isBodyActive);
            }
        }

        /// <summary>A shape definition seeded from this component's material fields and the
        /// GameObject's Unity collision layer (so Project Settings → Physics → Layer Collision
        /// Matrix is honored).</summary>
        protected ShapeDef BuildDef()
        {
            ShapeDef def = ShapeDef.Default;
            def.Density = Density;
            def.BaseMaterial.Friction = Friction;
            def.BaseMaterial.Restitution = Restitution;
            def.Filter.CategoryBits = 1UL << gameObject.layer;
            def.Filter.MaskBits = CollisionMaskForLayer(gameObject.layer);
            def.UpdateBodyMass = !_defersMassUpdate;
            return def;
        }

        // Builds a box3d mask from Unity's layer collision matrix: bit L is set for every layer
        // this layer is allowed to collide with.
        internal static ulong CollisionMaskForLayer(int layer)
        {
            ulong mask = 0;
            for (int other = 0; other < 32; other++)
            {
                if (!Physics.GetIgnoreLayerCollision(layer, other)) mask |= 1UL << other;
            }
            return mask;
        }

        internal static void SyncCollisionFilters(WorldId worldId, ulong[] layerMasks, bool force)
        {
            foreach (Box3DShape component in Registry.Values)
            {
                if (!component || !component._collisionWorldId.Equals(worldId)) continue;
                if (component._collisionLayerState.Refresh(layerMasks, force))
                {
                    component._collisionLayerState.Apply(component._shape);
                }
            }
        }

        /// <summary>Creates the native shape on the given body. <paramref name="localPosition"/> and
        /// <paramref name="localRotation"/> place the shape relative to the body's frame (identity
        /// for a shape on the body's own GameObject); <paramref name="scale"/> is the shape
        /// GameObject's lossy scale, baked into the dimensions. <paramref name="owner"/> is the
        /// Box3DBody component the body belongs to (null for an orphan shape's own static body).
        /// With <paramref name="deferMassUpdate"/> the caller must apply the body's mass afterwards.</summary>
        internal void AttachTo(Body body, float3 localPosition, quaternion localRotation, float3 scale,
            Box3DBody owner = null, IntPtr ownerData = default, bool enableHitEvents = false,
            bool deferMassUpdate = false)
        {
            if (_shape.IsValid) return;
            _attachPosition = localPosition;
            _attachRotation = localRotation;
            _attachScale = scale;
            _attachedBody = body;
            _owner = owner;
            if (!isActiveAndEnabled) return;
            _defersMassUpdate = deferMassUpdate;
            try
            {
                _shape = CreateShape(body, localPosition, localRotation, scale);
            }
            finally
            {
                _defersMassUpdate = false;
            }
            if (!_shape.IsValid) return;
            Registry[_shape.Id] = this;
            _collisionWorldId = body.GetWorld();
            _collisionLayerState = new CollisionLayerState(gameObject);

            // The owning Box3DBody's GCHandle rides in shape userData, so a contact event maps its
            // ShapeId straight back to the component — the shape-level twin of the body-move channel.
            if (ownerData != IntPtr.Zero) _shape.UserData = ownerData;
            if (enableHitEvents) _shape.EnableHitEvents(true);
        }

#if UNITY_EDITOR
        private void OnValidate()
        {
            // Push Inspector edits to the live shape during play. SetDensity with updateBodyMass
            // re-derives mass from the current geometry, so size edits update mass too.
            if (!Application.isPlaying || !_shape.IsValid) return;
            _shape.SetFriction(Friction);
            _shape.SetRestitution(Restitution);
            UpdateLiveGeometry();
            _shape.SetDensity(Density, updateBodyMass: true);
        }
#endif

        /// <summary>Pushes edited geometry to the live native shape where the engine supports
        /// in-place replacement (sphere and capsule). Other shapes keep their creation geometry.</summary>
        protected virtual void UpdateLiveGeometry() { }

        /// <summary>The native body this shape was created on (valid alongside <see cref="Shape"/>);
        /// geometry rebuilds re-create the shape on it.</summary>
        protected Body AttachedNativeBody => _attachedBody;

        /// <summary>Rebuilds the live collision from deformed vertices in this GameObject's local
        /// space — the deformable's Update Collision mode. Hull and mesh shapes support it; other
        /// shapes return false and keep their creation geometry. The replacement is created first
        /// so a failed rebuild leaves the old collision in place; userData and event opt-ins carry
        /// over, and body mass is re-derived.</summary>
        internal bool TryRebuildGeometry(Vector3[] vertices, int[] triangles)
        {
            if (!_shape.IsValid || !_attachedBody.IsValid || vertices == null) return false;

            IntPtr userData = _shape.UserData;
            bool hitEvents = _shape.AreHitEventsEnabled();

            Shape rebuilt = CreateRebuiltShape(vertices, triangles);
            if (!rebuilt.IsValid) return false;

            Registry.Remove(_shape.Id);
            _shape.Destroy(updateBodyMass: true); // re-derives mass over remaining + rebuilt shapes
            ReleaseRebuiltGeometry();
            _shape = rebuilt;
            _collisionLayerState = new CollisionLayerState(gameObject);
            Registry[_shape.Id] = this;
            if (userData != IntPtr.Zero) _shape.UserData = userData;
            if (hitEvents) _shape.EnableHitEvents(true);
            return true;
        }

        /// <summary>Shape-specific rebuild: create the replacement native shape from the deformed
        /// vertices (and triangle topology, for mesh shapes), or default when unsupported. Runs
        /// while the old shape still exists — geometry it references must stay alive until
        /// <see cref="ReleaseRebuiltGeometry"/>.</summary>
        internal virtual Shape CreateRebuiltShape(Vector3[] vertices, int[] triangles) => default;

        /// <summary>Frees geometry the pre-rebuild shape referenced, once that shape is destroyed.</summary>
        internal virtual void ReleaseRebuiltGeometry() { }

#if UNITY_EDITOR
        /// <summary>Creates this shape on a body in a throwaway preview world (rope editor
        /// preview), leaving component state alone. The body must already sit at this shape's
        /// transform pose.</summary>
        internal DetachedShape CreateDetachedShape(Body body)
        {
            return CreateDetachedShape(body, float3.zero, quaternion.identity);
        }

        /// <summary>Compound variant for preview bodies that own several shapes (editor physics
        /// simulation): places the shape at a local frame within the body instead of assuming the
        /// body sits at the shape's own transform.</summary>
        internal virtual DetachedShape CreateDetachedShape(Body body, float3 localPosition, quaternion localRotation)
        {
            return new DetachedShape(CreateShape(body, localPosition, localRotation, transform.lossyScale));
        }
#endif

        protected abstract Shape CreateShape(Body body, float3 localPosition, quaternion localRotation, float3 scale);

        /// <summary>Frees any native geometry this shape owns. Called after the body — and its
        /// shapes — are destroyed, so referenced mesh/heightfield data outlives its shape.</summary>
        internal virtual void ReleaseGeometry() { }

        /// <summary>Called when the shape is disabled and its native shape is gone. Override to keep
        /// geometry that is expensive to rebuild; <see cref="ReleaseGeometry"/> still frees it later.</summary>
        internal virtual void ReleaseGeometryOnDisable() => ReleaseGeometry();

        /// <summary>The shape's local center offset, rotated and offset into the body frame.</summary>
        protected float3 ShapeCenter(float3 localPosition, quaternion localRotation, float3 scale)
        {
            return localPosition + math.mul(localRotation, LocalCenter * scale);
        }

        // The color Unity uses for collider gizmos, so these read as familiar.
        private static readonly Color GizmoColor = new Color(0.5f, 0.9f, 0.6f, 0.9f);

        /// <summary>Sets the gizmo color and a position+rotation frame at the shape's own Transform
        /// (which is where the physics shape ends up, self or compound child).</summary>
        protected void SetGizmoFrame()
        {
            Gizmos.color = GizmoColor;
            Gizmos.matrix = Matrix4x4.TRS(transform.position, transform.rotation, Vector3.one);
        }

        protected float3 ScaledCenter => (float3)Center * (float3)transform.lossyScale;
    }
}
