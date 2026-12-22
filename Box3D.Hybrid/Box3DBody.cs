using System;
using System.Runtime.InteropServices;
using Unity.Mathematics;
using UnityEngine;

namespace Box3D.Hybrid
{
    /// <summary>Motion type of a <see cref="Box3DBody"/>, mirroring Unity's static collider /
    /// kinematic / dynamic Rigidbody distinction.</summary>
    public enum Box3DBodyType
    {
        Static,
        Kinematic,
        Dynamic,
    }

    /// <summary>A physics body, analogous to Unity's Rigidbody. The native body is created once
    /// (Awake) and destroyed once (OnDestroy); enabling/disabling toggles it in the simulation
    /// without recreating it. Dynamic bodies drive their Transform (synced from body-move events);
    /// kinematic bodies follow it. To move a body from code use <see cref="Position"/> /
    /// <see cref="Rotation"/> (like Unity's Rigidbody.position), not transform.position directly.</summary>
    [Icon("Packages/com.suvitruf.box3d/Box3D.Hybrid.Editor/Icons/Box3DBody.png")]
    [AddComponentMenu("Box3D/Body")]
    [DisallowMultipleComponent]
    public class Box3DBody : MonoBehaviour
    {
        [SerializeField, Tooltip("Static: never moves. Kinematic: moved by its Transform. Dynamic: moved by the solver.")]
        private Box3DBodyType Type = Box3DBodyType.Dynamic;

        [SerializeField, Min(0f), Tooltip("Linear velocity damping.")]
        private float LinearDamping;

        [SerializeField, Min(0f), Tooltip("Angular velocity damping.")]
        private float AngularDamping = 0.05f;

        [SerializeField, Tooltip("Start awake, or asleep until disturbed.")]
        private bool StartAwake = true;

        [SerializeField, Tooltip("Allow fast rotation (e.g. spinning wheels) without box3d clamping angular velocity.")]
        private bool AllowFastRotation;

        private Box3DWorld _world;
        private Body _body;
        private Box3DShape[] _shapes;
        private IBox3DHitReceiver[] _hitReceivers;
        // A handle to this component lives in the native body's userData, so a body-move event
        // dereferences straight back here — no managed-side lookup list.
        private GCHandle _handle;
        // A mass update walks every shape on the body. Activating a compound attaches its shapes one
        // by one from their OnEnable, so the update waits for the last of them.
        private int _activatingShapes;
        private bool _isMassOutdated;

        /// <summary>The underlying Box3D body (valid between Awake and OnDestroy).</summary>
        public Body Body => _body;

        /// <summary>Motion type. Setting it at runtime re-types the live body (like toggling
        /// Rigidbody.isKinematic).</summary>
        public Box3DBodyType BodyType
        {
            get => Type;
            set
            {
                if (Type == value) return;
                bool wasKinematic = Type == Box3DBodyType.Kinematic;
                Type = value;
                if (!_body.IsValid) return;

                _body.SetType(ToNative(value));
                bool isKinematic = value == Box3DBodyType.Kinematic;
                if (isKinematic && !wasKinematic) _world.AddKinematic(this);
                else if (!isKinematic && wasKinematic) _world.RemoveKinematic(this);
            }
        }

        /// <summary>World position. Setting it teleports the body (and wakes a dynamic one) — the
        /// correct way to move a body from code.</summary>
        public Vector3 Position
        {
            get => transform.position;
            set => Warp(value, transform.rotation);
        }

        /// <summary>World rotation. Setting it teleports the body (and wakes a dynamic one).</summary>
        public Quaternion Rotation
        {
            get => transform.rotation;
            set => Warp(transform.position, value);
        }

        /// <summary>Enables fast rotation (spinning wheels). Set before the body is created (Awake).</summary>
        public void SetAllowFastRotation(bool value)
        {
            AllowFastRotation = value;
        }

        // Serialized damping, readable without a live body — the editor physics simulation builds
        // its preview bodies with the same damping the runtime will use.
        internal float LinearDampingValue => LinearDamping;
        internal float AngularDampingValue => AngularDamping;

        private void Awake()
        {
            _world = Box3DWorld.Instance;

            BodyDef def = BodyDef.Default;
            def.Type = ToNative(Type);
            def.Position = transform.position;
            def.Rotation = transform.rotation;
            def.LinearDamping = LinearDamping;
            def.AngularDamping = AngularDamping;
            def.IsAwake = StartAwake;
            def.IsEnabled = isActiveAndEnabled;
            def.AllowFastRotation = AllowFastRotation;

            _handle = GCHandle.Alloc(this);
            def.UserData = GCHandle.ToIntPtr(_handle);
            _body = _world.World.CreateBody(def);
            _body.SetName(gameObject.name); // recorded — lets the visual replayer map replay bodies to scene objects

            var shapes = new System.Collections.Generic.List<Box3DShape>();
            GatherShapes(transform, shapes, isRoot: true);
            _shapes = shapes.ToArray();

            var receivers = new System.Collections.Generic.List<IBox3DHitReceiver>();
            GatherHitReceivers(transform, receivers, isRoot: true);
            _hitReceivers = receivers.ToArray();

            // Covers shapes that enabled before this body existed; the others attach from their OnEnable.
            _activatingShapes = _shapes.Length;
            foreach (Box3DShape shape in _shapes)
            {
                AttachShape(shape);
            }

            if (Type == Box3DBodyType.Kinematic) _world.AddKinematic(this);
            transform.hasChanged = false;
        }

        internal void AttachShape(Box3DShape shape)
        {
            if (!_body.IsValid) return; // the shape may enable before its owner's Awake
            bool defersMassUpdate = _activatingShapes > 0;
            if (defersMassUpdate)
            {
                _activatingShapes--;
                _isMassOutdated = true;
            }
            try
            {
                AttachShape(shape, defersMassUpdate);
            }
            finally
            {
                if (_activatingShapes == 0) UpdateOutdatedMass();
            }
        }

        private void AttachShape(Box3DShape shape, bool defersMassUpdate)
        {
            Transform shapeTransform = shape.transform;
            float3 localPosition = ToBodyLocal(transform, shapeTransform.position);
            quaternion localRotation = math.mul(math.inverse((quaternion)transform.rotation), shapeTransform.rotation);
            shape.AttachTo(_body, localPosition, localRotation, shapeTransform.lossyScale,
                this, GCHandle.ToIntPtr(_handle), WantsHits, defersMassUpdate);
        }

        /// <summary>Called by a shape removed while this body is inactive: the mass is only needed
        /// again once the body activates.</summary>
        internal void MarkMassOutdated() => _isMassOutdated = true;

        /// <summary>Applies a postponed mass update. The world calls it before each step in case a
        /// shape that was about to attach never did (disabled by another component's Awake).</summary>
        internal void UpdateOutdatedMass()
        {
            _activatingShapes = 0;
            if (!_isMassOutdated) return;
            _isMassOutdated = false;
            if (_body.IsValid) _body.ApplyMassFromShapes();
        }

        // During activation Unity enables components one by one: those still waiting for OnEnable
        // are switched on but don't report isActiveAndEnabled yet.
        private void PostponeMassUpdate()
        {
            _activatingShapes = 0;
            foreach (Box3DShape shape in _shapes)
            {
                if (shape && shape.enabled && shape.gameObject.activeInHierarchy && !shape.isActiveAndEnabled)
                {
                    _activatingShapes++;
                }
            }
            if (_activatingShapes > 0) _world.AddOutdatedMass(this);
            else UpdateOutdatedMass();
        }

        private void OnEnable()
        {
            if (!_body.IsValid) return;
            _body.SetTransform(transform.position, transform.rotation);
            _body.Enable();
            transform.hasChanged = false;
            PostponeMassUpdate();
        }

        private void OnDisable()
        {
            if (_body.IsValid) _body.Disable();
        }

        private void OnDestroy()
        {
            if (Type == Box3DBodyType.Kinematic && _world) _world.RemoveKinematic(this);
            if (_body.IsValid) _body.Destroy();
            // Free referenced geometry (meshes) only after the body — and its shapes — are gone.
            if (_shapes != null)
            {
                foreach (Box3DShape shape in _shapes)
                {
                    if (shape) shape.ReleaseGeometry();
                }
            }
            if (_handle.IsAllocated) _handle.Free();
        }

        // Collects shape components on this GameObject and descendants, stopping at any nested
        // Box3DBody (that subtree belongs to the other body). Unity's compound-collider gathering.
        // Internal so the editor physics simulation builds its preview bodies from the same rules.
        internal static void GatherShapes(Transform node, System.Collections.Generic.List<Box3DShape> result, bool isRoot)
        {
            if (!isRoot && node.GetComponent<Box3DBody>()) return;

            node.GetComponents(TempShapes);
            result.AddRange(TempShapes);

            for (int i = 0; i < node.childCount; i++)
            {
                GatherShapes(node.GetChild(i), result, isRoot: false);
            }
        }

        private static readonly System.Collections.Generic.List<Box3DShape> TempShapes =
            new System.Collections.Generic.List<Box3DShape>();

        // Hit receivers follow the same subtree rule as shapes: a nested Box3DBody owns the
        // receivers (and shapes) below it.
        private static void GatherHitReceivers(Transform node,
            System.Collections.Generic.List<IBox3DHitReceiver> result, bool isRoot)
        {
            if (!isRoot && node.GetComponent<Box3DBody>()) return;

            node.GetComponents(TempReceivers);
            result.AddRange(TempReceivers);

            for (int i = 0; i < node.childCount; i++)
            {
                GatherHitReceivers(node.GetChild(i), result, isRoot: false);
            }
        }

        private static readonly System.Collections.Generic.List<IBox3DHitReceiver> TempReceivers =
            new System.Collections.Generic.List<IBox3DHitReceiver>();

        /// <summary>True when this body has hit receivers (its shapes opted into hit events).</summary>
        internal bool WantsHits => _hitReceivers != null && _hitReceivers.Length > 0;

        /// <summary>Called by the world after each step for every hit event on this body's shapes.</summary>
        internal void DispatchHit(in Box3DHit hit)
        {
            foreach (IBox3DHitReceiver receiver in _hitReceivers)
            {
                if (receiver is Behaviour behaviour && (!behaviour || !behaviour.isActiveAndEnabled)) continue;
                try
                {
                    receiver.OnBox3DHit(hit);
                }
                catch (Exception exception)
                {
                    // One faulty receiver must not cost the others their hits.
                    Debug.LogException(exception, receiver as UnityEngine.Object);
                }
            }
        }

        /// <summary>Called by the world (kinematic list only) before each step.</summary>
        internal void PushKinematic(float deltaTime)
        {
            if (!isActiveAndEnabled || !_body.IsValid) return;

            var target = new B3Transform { Position = transform.position, Rotation = transform.rotation };
            _body.SetTargetTransform(target, deltaTime, wake: true);
        }

        /// <summary>Called by the world after each step to write a body-move event to the Transform.</summary>
        internal void ApplyMoveEvent(B3WorldTransform moved)
        {
            // (Vector3) narrows in double mode — the component layer is render-space; large-world
            // users pair BOX3D_DOUBLE with a floating-origin strategy (see the docs).
            transform.SetPositionAndRotation((Vector3)moved.Position, moved.Rotation);
            transform.hasChanged = false; // our own write must not read back as a user move
        }

        private void Warp(Vector3 position, Quaternion rotation)
        {
            transform.SetPositionAndRotation(position, rotation);
            if (_body.IsValid)
            {
                _body.SetTransform(position, rotation);
                if (Type == Box3DBodyType.Dynamic) _body.SetAwake(true);
            }
            transform.hasChanged = false;
        }

#if UNITY_EDITOR
        private void Update()
        {
            // Editor authoring convenience: pick up Scene-view Transform drags during play for
            // non-kinematic bodies (kinematic ones already follow the Transform). Cheap bool check,
            // editor-only — shipped builds never poll.
            if (!Application.isPlaying || Type == Box3DBodyType.Kinematic || !_body.IsValid) return;
            if (!transform.hasChanged) return;

            transform.hasChanged = false;
            _body.SetTransform(transform.position, transform.rotation);
            if (Type == Box3DBodyType.Dynamic) _body.SetAwake(true);
        }
#endif

#if UNITY_EDITOR
        private void OnValidate()
        {
            // The field already holds the new value here, so push it straight to the body and
            // refresh kinematic-list membership (Add/Remove are idempotent).
            if (!Application.isPlaying || !_body.IsValid) return;
            _body.SetType(ToNative(Type));
            _body.SetLinearDamping(LinearDamping);
            _body.SetAngularDamping(AngularDamping);
            if (Type == Box3DBodyType.Kinematic) _world.AddKinematic(this);
            else _world.RemoveKinematic(this);
        }
#endif

        internal static float3 ToBodyLocal(Transform body, Vector3 worldPoint)
        {
            return math.mul(math.inverse((quaternion)body.rotation), (float3)(worldPoint - body.position));
        }

        private static Box3D.BodyType ToNative(Box3DBodyType type)
        {
            switch (type)
            {
                case Box3DBodyType.Static: return Box3D.BodyType.Static;
                case Box3DBodyType.Kinematic: return Box3D.BodyType.Kinematic;
                default: return Box3D.BodyType.Dynamic;
            }
        }
    }
}
