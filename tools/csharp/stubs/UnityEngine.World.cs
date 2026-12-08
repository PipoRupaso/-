// Заглушки UnityEngine — объекты сцены, физика, жизненный цикл. См. шапку UnityEngine.Core.cs.
//
// Это МИНИ-Unity для проверки и прогона: GameObject/Transform с иерархией, AddComponent с RequireComponent,
// Rigidbody с интегратором (силы в точке, тензор инерции, гироскопика), Physics.Raycast через обработчик,
// который задаёт тест (плоскость, склон, кочки). Настоящий PhysX заменить нельзя — это для логики и устойчивости
// управления, а не для точных цифр.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;

namespace UnityEngine
{
    // ------------------------------------------------------------------ атрибуты
    [AttributeUsage(AttributeTargets.Field | AttributeTargets.Property | AttributeTargets.Class, AllowMultiple = true)]
    public sealed class HeaderAttribute : Attribute { public HeaderAttribute(string header) { } }
    [AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
    public sealed class TooltipAttribute : Attribute { public TooltipAttribute(string tooltip) { } }
    [AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
    public sealed class RangeAttribute : Attribute { public RangeAttribute(float min, float max) { } }
    [AttributeUsage(AttributeTargets.Field)]
    public sealed class SerializeField : Attribute { }
    [AttributeUsage(AttributeTargets.Field)]
    public sealed class HideInInspector : Attribute { }
    [AttributeUsage(AttributeTargets.Field)]
    public sealed class SpaceAttribute : Attribute { public SpaceAttribute() { } public SpaceAttribute(float height) { } }
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class DisallowMultipleComponent : Attribute { }
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class ExecuteAlways : Attribute { }
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class DefaultExecutionOrder : Attribute { public DefaultExecutionOrder(int order) { } }
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class ContextMenu : Attribute { public ContextMenu(string itemName) { } }
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class AddComponentMenu : Attribute { public AddComponentMenu(string menuName) { } }
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class RuntimeInitializeOnLoadMethodAttribute : Attribute
    {
        public RuntimeInitializeOnLoadMethodAttribute() { }
        public RuntimeInitializeOnLoadMethodAttribute(RuntimeInitializeLoadType loadType) { }
    }
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
    public sealed class RequireComponent : Attribute
    {
        public Type m_Type0, m_Type1, m_Type2;
        public RequireComponent(Type requiredComponent) { m_Type0 = requiredComponent; }
        public RequireComponent(Type requiredComponent, Type requiredComponent2) { m_Type0 = requiredComponent; m_Type1 = requiredComponent2; }
        public RequireComponent(Type requiredComponent, Type requiredComponent2, Type requiredComponent3) { m_Type0 = requiredComponent; m_Type1 = requiredComponent2; m_Type2 = requiredComponent3; }
    }

    // ------------------------------------------------------------------ Object
    public enum HideFlags { None = 0, DontSave = 52 }
    public class Object
    {
        public HideFlags hideFlags;
        public string name { get; set; } = "";
        internal bool __destroyed;
        static int __nextId = 1000;
        readonly int __id = __nextId++;
#if UNITY_6000_6_OR_NEWER
        // в Unity 6.6 (6000.6) — ошибка компиляции CS0619; проект считает по ссылке на объект, а не по номеру
        [System.Obsolete("Use GetEntityId instead.", true)]
#endif
        public int GetInstanceID() => __id;

        public static implicit operator bool(Object exists) => !ReferenceEquals(exists, null) && !exists.__destroyed;
        public static bool operator ==(Object x, Object y)
        {
            bool xn = ReferenceEquals(x, null) || x.__destroyed;
            bool yn = ReferenceEquals(y, null) || y.__destroyed;
            if (xn && yn) return true;
            if (xn || yn) return false;
            return ReferenceEquals(x, y);
        }
        public static bool operator !=(Object x, Object y) => !(x == y);
        public override bool Equals(object other) => other is Object o ? this == o : (other == null && this == null);
        public override int GetHashCode() => __id;
        public override string ToString() => name + " (" + GetType().Name + ")";

        public static void Destroy(Object obj) { if (!ReferenceEquals(obj, null)) World.Destroy(obj); }
        public static void Destroy(Object obj, float t) { Destroy(obj); }
        public static void DestroyImmediate(Object obj) { Destroy(obj); }
        public static void DontDestroyOnLoad(Object target) { }

        public static T Instantiate<T>(T original) where T : Object => throw new NotSupportedException("Instantiate в заглушках не поддержан");
        public static T Instantiate<T>(T original, Vector3 position, Quaternion rotation) where T : Object => throw new NotSupportedException("Instantiate в заглушках не поддержан");
        public static T Instantiate<T>(T original, Transform parent) where T : Object => throw new NotSupportedException("Instantiate в заглушках не поддержан");

#if UNITY_6000_4_OR_NEWER
        // перегрузка без FindObjectsSortMode появилась в 6000.4; в 6000.0–6000.3 её нет
        public static T[] FindObjectsByType<T>(FindObjectsInactive findObjectsInactive) where T : Object => World.FindAll<T>();
#endif
        public static T[] FindObjectsByType<T>(FindObjectsSortMode sortMode) where T : Object => World.FindAll<T>();
#if UNITY_6000_6_OR_NEWER
        [System.Obsolete("FindFirstObjectByType has been deprecated because it relies on instance ID ordering. Use FindAnyObjectByType instead, which does not depend on ordering.", false)]
#endif
        public static T FindFirstObjectByType<T>(FindObjectsInactive findObjectsInactive) where T : Object => World.FindFirst<T>();
        public static T FindAnyObjectByType<T>(FindObjectsInactive findObjectsInactive) where T : Object => World.FindFirst<T>();
        public static T FindAnyObjectByType<T>() where T : Object => World.FindFirst<T>();
#if UNITY_2023_1_OR_NEWER
        [System.Obsolete("Object.FindObjectsOfType has been deprecated. Use Object.FindObjectsByType instead.", false)]
#endif
        public static T[] FindObjectsOfType<T>() where T : Object => World.FindAll<T>();
#if UNITY_2023_1_OR_NEWER
        [System.Obsolete("Object.FindObjectOfType has been deprecated. Use Object.FindFirstObjectByType instead.", false)]
#endif
        public static T FindObjectOfType<T>() where T : Object => World.FindFirst<T>();
    }

    // ------------------------------------------------------------------ Component / GameObject
    public class Component : Object
    {
        public GameObject gameObject { get; internal set; }
        public Transform transform => gameObject.transform;
        public string tag { get => gameObject.tag; set { gameObject.tag = value; } }
        public T GetComponent<T>() => gameObject.GetComponent<T>();
        public bool TryGetComponent<T>(out T component) { component = gameObject.GetComponent<T>(); return !ReferenceEquals(component, null); }
        public T GetComponentInChildren<T>() => gameObject.GetComponentInChildren<T>(false);
        public T GetComponentInChildren<T>(bool includeInactive) => gameObject.GetComponentInChildren<T>(includeInactive);
        public T[] GetComponents<T>() => gameObject.GetComponents<T>();
        public T[] GetComponentsInChildren<T>() => gameObject.GetComponentsInChildren<T>(false);
        public T[] GetComponentsInChildren<T>(bool includeInactive) => gameObject.GetComponentsInChildren<T>(includeInactive);
        public T GetComponentInParent<T>() => gameObject.GetComponentInParent<T>();
    }

    public class Behaviour : Component
    {
        public bool enabled = true;
        public bool isActiveAndEnabled => enabled && gameObject != null && gameObject.activeInHierarchy;
    }

    public class MonoBehaviour : Behaviour
    {
        public static void print(object message) { Debug.Log(message); }
    }

    public class GameObject : Object
    {
        public Transform transform { get; private set; }
        public int layer;
        public string tag = "Untagged";
        bool _active = true;
        internal readonly List<Component> components = new List<Component>();

        public GameObject() : this("GameObject") { }
        public GameObject(string name)
        {
            this.name = name;
            transform = new Transform { gameObject = this, name = name };
            components.Add(transform);
            World.Register(this);
        }
        public GameObject(string name, params Type[] components) : this(name)
        {
            foreach (var t in components) AddComponent(t);
        }

        public UnityEngine.SceneManagement.Scene scene => default(UnityEngine.SceneManagement.Scene);
        public bool activeSelf => _active;
        public bool activeInHierarchy
        {
            get
            {
                for (Transform t = transform; t != null; t = t.parent) if (!t.gameObject._active) return false;
                return true;
            }
        }
        public void SetActive(bool value) { _active = value; }
        public bool CompareTag(string t) => tag == t;

        public T AddComponent<T>() where T : Component => (T)AddComponent(typeof(T));
        public Component AddComponent(Type type)
        {
            // RequireComponent: Unity добавляет недостающие зависимости раньше самого компонента
            foreach (var attr in type.GetCustomAttributes(typeof(RequireComponent), true))
            {
                var rc = (RequireComponent)attr;
                foreach (var req in new[] { rc.m_Type0, rc.m_Type1, rc.m_Type2 })
                    if (req != null && !HasComponent(req)) AddComponent(req);
            }
            var c = (Component)Activator.CreateInstance(type);
            c.gameObject = this;
            c.name = name;
            components.Add(c);
            World.OnComponentAdded(c);
            return c;
        }
        bool HasComponent(Type t)
        {
            foreach (var c in components) if (t.IsInstanceOfType(c)) return true;
            return false;
        }

        public T GetComponent<T>()
        {
            foreach (var c in components) if (c is T t && !c.__destroyed) return t;
            return default(T);
        }
        public Component GetComponent(Type type)
        {
            foreach (var c in components) if (type.IsInstanceOfType(c) && !c.__destroyed) return c;
            return null;
        }
        public T[] GetComponents<T>()
        {
            var l = new List<T>();
            foreach (var c in components) if (c is T t && !c.__destroyed) l.Add(t);
            return l.ToArray();
        }
        public T GetComponentInChildren<T>() => GetComponentInChildren<T>(false);
        public T GetComponentInChildren<T>(bool includeInactive)
        {
            var all = GetComponentsInChildren<T>(includeInactive);
            return all.Length > 0 ? all[0] : default(T);
        }
        public T[] GetComponentsInChildren<T>(bool includeInactive)
        {
            var l = new List<T>();
            Collect(transform, includeInactive, l);
            return l.ToArray();
        }
        static void Collect<T>(Transform t, bool includeInactive, List<T> into)
        {
            if (!includeInactive && !t.gameObject._active) return;
            foreach (var c in t.gameObject.components) if (c is T x && !c.__destroyed) into.Add(x);
            foreach (var ch in t.children) Collect(ch, includeInactive, into);
        }
        public T GetComponentInParent<T>()
        {
            for (Transform t = transform; t != null; t = t.parent)
            {
                var c = t.gameObject.GetComponent<T>();
                if (!ReferenceEquals(c, null)) return c;
            }
            return default(T);
        }

        public static GameObject Find(string name) => World.FindByName(name);
    }

    // ------------------------------------------------------------------ Transform
    public class Transform : Component, IEnumerable
    {
        public Vector3 localPosition = Vector3.zero;
        public Quaternion localRotation = Quaternion.identity;
        public Vector3 localScale = Vector3.one;
        public Transform parent { get; private set; }
        internal readonly List<Transform> children = new List<Transform>();

        public int childCount => children.Count;
        public Transform GetChild(int index) => children[index];
        public IEnumerator GetEnumerator() => children.GetEnumerator();
        public Transform root { get { var t = this; while (t.parent != null) t = t.parent; return t; } }

        Vector3 ParentScale => parent != null ? parent.lossyScale : Vector3.one;
        public Vector3 lossyScale => Vector3.Scale(ParentScale, localScale);

        public Vector3 position
        {
            get => parent == null ? localPosition : parent.position + parent.rotation * Vector3.Scale(parent.lossyScale, localPosition);
            set
            {
                if (parent == null) localPosition = value;
                else
                {
                    Vector3 d = Quaternion.Inverse(parent.rotation) * (value - parent.position);
                    var s = parent.lossyScale;
                    localPosition = new Vector3(d.x / s.x, d.y / s.y, d.z / s.z);
                }
            }
        }
        public Quaternion rotation
        {
            get => parent == null ? localRotation : parent.rotation * localRotation;
            set => localRotation = parent == null ? value : Quaternion.Inverse(parent.rotation) * value;
        }
        public Vector3 eulerAngles { get => rotation.eulerAngles; set { rotation = Quaternion.Euler(value); } }
        public Vector3 localEulerAngles { get => localRotation.eulerAngles; set { localRotation = Quaternion.Euler(value); } }
        public Vector3 forward => rotation * Vector3.forward;
        public Vector3 right => rotation * Vector3.right;
        public Vector3 up => rotation * Vector3.up;

        public void SetPositionAndRotation(Vector3 position, Quaternion rotation) { this.position = position; this.rotation = rotation; }
        public Vector3 TransformPoint(Vector3 p) => position + rotation * Vector3.Scale(lossyScale, p);
        public Vector3 InverseTransformPoint(Vector3 p)
        {
            Vector3 d = Quaternion.Inverse(rotation) * (p - position);
            var s = lossyScale;
            return new Vector3(d.x / s.x, d.y / s.y, d.z / s.z);
        }
        public Vector3 TransformDirection(Vector3 d) => rotation * d;
        public Vector3 InverseTransformDirection(Vector3 d) => Quaternion.Inverse(rotation) * d;
        public Vector3 TransformVector(Vector3 v) => rotation * Vector3.Scale(lossyScale, v);
        public Vector3 InverseTransformVector(Vector3 v)
        {
            Vector3 d = Quaternion.Inverse(rotation) * v;
            var s = lossyScale;
            return new Vector3(d.x / s.x, d.y / s.y, d.z / s.z);
        }

        public void SetParent(Transform p) => SetParent(p, true);
        public void SetParent(Transform p, bool worldPositionStays)
        {
            Vector3 wp = position; Quaternion wr = rotation;
            if (parent != null) parent.children.Remove(this);
            parent = p;
            if (p != null) p.children.Add(this);
            if (worldPositionStays) { position = wp; rotation = wr; }
        }
        public bool IsChildOf(Transform p) { for (var t = this; t != null; t = t.parent) if (t == p) return true; return false; }
        public Transform Find(string n)
        {
            var parts = n.Split('/');
            Transform cur = this;
            foreach (var part in parts)
            {
                Transform next = null;
                foreach (var ch in cur.children) if (ch.name == part) { next = ch; break; }
                if (next == null) return null;
                cur = next;
            }
            return cur;
        }
        public int GetSiblingIndex() => parent == null ? 0 : parent.children.IndexOf(this);

        public void Rotate(float xAngle, float yAngle, float zAngle) => Rotate(new Vector3(xAngle, yAngle, zAngle), Space.Self);
        public void Rotate(Vector3 eulers) => Rotate(eulers, Space.Self);
        public void Rotate(Vector3 eulers, Space relativeTo)
        {
            Quaternion q = Quaternion.Euler(eulers);
            if (relativeTo == Space.Self) localRotation = localRotation * q;
            else rotation = q * rotation;
        }
        public void RotateAround(Vector3 point, Vector3 axis, float angle)
        {
            Quaternion q = Quaternion.AngleAxis(angle, axis);
            Vector3 d = position - point;
            position = point + q * d;
            rotation = q * rotation;
        }
        public void Translate(Vector3 translation) => position += rotation * translation;
        public void LookAt(Vector3 worldPosition) => rotation = Quaternion.LookRotation(worldPosition - position, Vector3.up);
        public void LookAt(Vector3 worldPosition, Vector3 worldUp) => rotation = Quaternion.LookRotation(worldPosition - position, worldUp);
    }

    // ------------------------------------------------------------------ Rigidbody
    public class Rigidbody : Component
    {
        public float mass = 1f;
        public bool useGravity = true;
        public bool isKinematic;
        public bool detectCollisions = true;
        public Vector3 centerOfMass = Vector3.zero;
        public Vector3 inertiaTensor = Vector3.one;
        public Quaternion inertiaTensorRotation = Quaternion.identity;
        public bool automaticCenterOfMass = true;
        public bool automaticInertiaTensor = true;
        public Vector3 angularVelocity;
        public float maxAngularVelocity = 7f;
        public float sleepThreshold = 0.005f;
        public int solverIterations = 6;
        public RigidbodyInterpolation interpolation;
        public CollisionDetectionMode collisionDetectionMode;
        public RigidbodyConstraints constraints;

        // ВАЖНО: в Unity velocity/linearVelocity — СВОЙСТВА. Здесь они тоже
        // свойства: иначе код вида `rb.velocity.y += f` соберётся в стенде и
        // упадёт в Unity с CS1612. Та же ловушка, что была с Particle.velocity
        // (см. AGENTS.md, v15-fix).
        Vector3 _velocity;
#if UNITY_6000_0_OR_NEWER
        public Vector3 linearVelocity { get { return _velocity; } set { _velocity = value; } }
        public float linearDamping;
        public float angularDamping = 0.05f;
        [Obsolete("Please use Rigidbody.linearVelocity instead.", true)]
        public Vector3 velocity { get { return _velocity; } set { _velocity = value; } }
#else
        public Vector3 velocity { get { return _velocity; } set { _velocity = value; } }
        public float drag;
        public float angularDrag = 0.05f;
#endif

        Vector3 _force, _torque;
        public bool __asleep;

        Vector3 Vel
        {
#if UNITY_6000_0_OR_NEWER
            get => linearVelocity; set { linearVelocity = value; }
#else
            get => velocity; set { velocity = value; }
#endif
        }
        float LinDrag
        {
#if UNITY_6000_0_OR_NEWER
            get => linearDamping;
#else
            get => drag;
#endif
        }
        float AngDrag
        {
#if UNITY_6000_0_OR_NEWER
            get => angularDamping;
#else
            get => angularDrag;
#endif
        }

        public Vector3 position { get => transform.position; set { transform.position = value; } }
        public Quaternion rotation { get => transform.rotation; set { transform.rotation = value; } }
        public Vector3 worldCenterOfMass => transform.TransformPoint(centerOfMass);

        public void AddForce(Vector3 force) => AddForce(force, ForceMode.Force);
        public void AddForce(float x, float y, float z) => AddForce(new Vector3(x, y, z), ForceMode.Force);
        public void AddForce(Vector3 force, ForceMode mode)
        {
            switch (mode)
            {
                case ForceMode.Force: _force += force; break;
                case ForceMode.Acceleration: _force += force * mass; break;
                case ForceMode.Impulse: Vel = Vel + force / mass; break;
                case ForceMode.VelocityChange: Vel = Vel + force; break;
            }
        }
        public void AddRelativeForce(Vector3 force) => AddForce(transform.TransformDirection(force), ForceMode.Force);
        public void AddForceAtPosition(Vector3 force, Vector3 position) => AddForceAtPosition(force, position, ForceMode.Force);
        public void AddForceAtPosition(Vector3 force, Vector3 position, ForceMode mode)
        {
            if (mode == ForceMode.Force)
            {
                _force += force;
                _torque += Vector3.Cross(position - worldCenterOfMass, force);
            }
            else throw new NotSupportedException("в заглушке AddForceAtPosition только Force");
        }
        public void AddTorque(Vector3 torque) => AddTorque(torque, ForceMode.Force);
        public void AddTorque(Vector3 torque, ForceMode mode)
        {
            if (mode == ForceMode.Force) _torque += torque;
            else if (mode == ForceMode.Acceleration) _torque += WorldInertia(torque);
            else throw new NotSupportedException("в заглушке AddTorque только Force/Acceleration");
        }
        public void AddRelativeTorque(Vector3 torque) => AddTorque(transform.TransformDirection(torque), ForceMode.Force);

        public Vector3 GetPointVelocity(Vector3 worldPoint) => Vel + Vector3.Cross(angularVelocity, worldPoint - worldCenterOfMass);
        public Vector3 GetRelativePointVelocity(Vector3 relativePoint) => GetPointVelocity(transform.TransformPoint(relativePoint));
        public void MovePosition(Vector3 p) { transform.position = p; }
        public void MoveRotation(Quaternion q) { transform.rotation = q; }
        public void WakeUp() { __asleep = false; }
        public void Sleep() { __asleep = true; }
        public bool IsSleeping() => __asleep;
        public void ResetCenterOfMass() { centerOfMass = Vector3.zero; automaticCenterOfMass = true; }
        public void ResetInertiaTensor() { automaticInertiaTensor = true; }

        Vector3 WorldInertia(Vector3 torqueAsAccel)
        {
            Quaternion r = rotation * inertiaTensorRotation;
            Vector3 l = Quaternion.Inverse(r) * torqueAsAccel;
            return r * new Vector3(l.x * inertiaTensor.x, l.y * inertiaTensor.y, l.z * inertiaTensor.z);
        }

        /// <summary>Шаг интегратора (его вызывает World.PhysicsStep): полунеявный Эйлер, как у PhysX.</summary>
        internal void Integrate(float dt)
        {
            if (isKinematic) { _force = Vector3.zero; _torque = Vector3.zero; return; }
            Vector3 F = _force; Vector3 T = _torque;
            _force = Vector3.zero; _torque = Vector3.zero;
            if (useGravity) F += Physics.gravity * mass;

            Vector3 v = Vel + F / mass * dt;
            v = v * Mathf.Clamp01(1f - LinDrag * dt);

            Quaternion R = rotation * inertiaTensorRotation;
            Vector3 wl = Quaternion.Inverse(R) * angularVelocity;
            Vector3 tl = Quaternion.Inverse(R) * T;
            Vector3 I = inertiaTensor;
            Vector3 Iw = new Vector3(I.x * wl.x, I.y * wl.y, I.z * wl.z);
            Vector3 gyro = Vector3.Cross(wl, Iw);
            Vector3 al = new Vector3((tl.x - gyro.x) / I.x, (tl.y - gyro.y) / I.y, (tl.z - gyro.z) / I.z);
            wl += al * dt;
            Vector3 w = R * wl;
            w = w * Mathf.Clamp01(1f - AngDrag * dt);
            float wm = w.magnitude;
            if (wm > maxAngularVelocity) w = w / wm * maxAngularVelocity;

            Vector3 com = worldCenterOfMass + v * dt;
            Quaternion q = rotation;
            Quaternion dq = new Quaternion(w.x * dt * 0.5f, w.y * dt * 0.5f, w.z * dt * 0.5f, 0f) * q;
            q = Quaternion.Normalize(new Quaternion(q.x + dq.x, q.y + dq.y, q.z + dq.z, q.w + dq.w));
            transform.rotation = q;
            transform.position = com - q * centerOfMass;
            Vel = v;
            angularVelocity = w;
        }
    }

    // ------------------------------------------------------------------ коллайдеры
    public class Collider : Component
    {
        public bool enabled = true;
        public bool isTrigger;
        public Rigidbody attachedRigidbody
        {
            get { for (var t = transform; t != null; t = t.parent) { var rb = t.gameObject.GetComponent<Rigidbody>(); if (!ReferenceEquals(rb, null)) return rb; } return null; }
        }
        public Bounds bounds => new Bounds(transform.position, Vector3.one);
        public Vector3 ClosestPoint(Vector3 position) => position;
    }
    public class BoxCollider : Collider { public Vector3 center = Vector3.zero; public Vector3 size = Vector3.one; }
    public class SphereCollider : Collider { public Vector3 center = Vector3.zero; public float radius = 0.5f; }
    public class CapsuleCollider : Collider { public Vector3 center = Vector3.zero; public float radius = 0.5f; public float height = 2f; public int direction = 1; }
    public class MeshCollider : Collider { public Mesh sharedMesh; public bool convex; }
    public class CharacterController : Collider
    {
        public float height = 2f, radius = 0.5f, slopeLimit = 45f, stepOffset = 0.3f, skinWidth = 0.08f;
        public Vector3 center = Vector3.zero;
        public bool isGrounded { get; internal set; }
        public Vector3 velocity { get; internal set; }
        public CollisionFlags Move(Vector3 motion)
        {
            transform.position += motion;
            isGrounded = false;
            RaycastHit h;
            if (Physics.Handler != null && Physics.Handler(transform.position + Vector3.up * 1.0f, Vector3.down, 3f, Physics.DefaultRaycastLayers, out h))
            {
                if (transform.position.y <= h.point.y + 0.02f)
                {
                    Vector3 p = transform.position; p.y = h.point.y; transform.position = p;   // как земля под ногами
                    isGrounded = true;
                }
            }
            return isGrounded ? CollisionFlags.Below : CollisionFlags.None;
        }
    }
    public enum CollisionFlags { None = 0, Sides = 1, Above = 2, Below = 4 }

    public struct ContactPoint
    {
        public Vector3 point { get; set; }
        public Vector3 normal { get; set; }
        public Collider thisCollider { get; set; }
        public Collider otherCollider { get; set; }
        public float separation { get; set; }
    }
    public class Collision
    {
        public Vector3 relativeVelocity { get; set; }
        public Vector3 impulse { get; set; }
        public Collider collider { get; set; }
        public GameObject gameObject { get; set; }
        public int contactCount { get; set; }
        public ContactPoint GetContact(int index) => default(ContactPoint);
    }

    public struct RaycastHit
    {
        public Vector3 point { get; set; }
        public Vector3 normal { get; set; }
        public float distance { get; set; }
        public Collider collider { get; set; }
        public Transform transform => collider != null ? collider.transform : null;
        public Rigidbody rigidbody => collider != null ? collider.attachedRigidbody : null;
    }

    public delegate bool RaycastHandler(Vector3 origin, Vector3 direction, float maxDistance, int layerMask, out RaycastHit hit);
    public delegate bool SphereCastHandler(Vector3 origin, float radius, Vector3 direction, float maxDistance, int layerMask, out RaycastHit hit);

    public static class Physics
    {
        public const int DefaultRaycastLayers = -5;
        public const int IgnoreRaycastLayer = 4;
        public const int AllLayers = -1;
        public static Vector3 gravity = new Vector3(0f, -9.81f, 0f);
        public static bool queriesHitTriggers = true;
        public static void SyncTransforms() { }

        /// <summary>Подставляет тест: что считать землёй (плоскость, склон, кочки). null — пустота.</summary>
        public static RaycastHandler Handler;
        /// <summary>То же для сферы; если не задан, SphereCast ведёт себя как луч.</summary>
        public static SphereCastHandler SphereHandler;
        /// <summary>Свободно ли место для капсулы/бокса — тест может переопределить (по умолчанию свободно).</summary>
        public static Func<Vector3, float, bool> OverlapHandler;

        public static bool Raycast(Vector3 origin, Vector3 direction, float maxDistance = Mathf.Infinity, int layerMask = DefaultRaycastLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
        {
            RaycastHit h; return Raycast(origin, direction, out h, maxDistance, layerMask, queryTriggerInteraction);
        }
        public static bool Raycast(Vector3 origin, Vector3 direction, out RaycastHit hitInfo, float maxDistance = Mathf.Infinity, int layerMask = DefaultRaycastLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
        {
            if (Handler == null) { hitInfo = default(RaycastHit); return false; }
            return Handler(origin, direction.normalized, maxDistance, layerMask, out hitInfo);
        }
        public static bool Raycast(Ray ray, out RaycastHit hitInfo, float maxDistance = Mathf.Infinity, int layerMask = DefaultRaycastLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
            => Raycast(ray.origin, ray.direction, out hitInfo, maxDistance, layerMask, queryTriggerInteraction);
        public static bool SphereCast(Vector3 origin, float radius, Vector3 direction, out RaycastHit hitInfo, float maxDistance = Mathf.Infinity, int layerMask = DefaultRaycastLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
        {
            if (SphereHandler != null) return SphereHandler(origin, radius, direction.normalized, maxDistance, layerMask, out hitInfo);
            return Raycast(origin, direction, out hitInfo, maxDistance, layerMask, queryTriggerInteraction);
        }
        public static bool CheckSphere(Vector3 position, float radius, int layerMask = DefaultRaycastLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
            => OverlapHandler != null && OverlapHandler(position, radius);
        public static bool CheckCapsule(Vector3 start, Vector3 end, float radius, int layerMask = DefaultRaycastLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
            => OverlapHandler != null && (OverlapHandler(start, radius) || OverlapHandler(end, radius));
        public static bool CheckBox(Vector3 center, Vector3 halfExtents, Quaternion orientation, int layerMask = DefaultRaycastLayers, QueryTriggerInteraction queryTriggerInteraction = QueryTriggerInteraction.UseGlobal)
            => OverlapHandler != null && OverlapHandler(center, halfExtents.magnitude);
        public static void IgnoreCollision(Collider collider1, Collider collider2, bool ignore = true) { }
    }

    // ------------------------------------------------------------------ мир-симуляция (нет в настоящем Unity)
    public static class World
    {
        internal static readonly List<GameObject> Objects = new List<GameObject>();
        static readonly List<MonoBehaviour> _behaviours = new List<MonoBehaviour>();
        static readonly HashSet<MonoBehaviour> _started = new HashSet<MonoBehaviour>();
        static readonly Dictionary<Type, Dictionary<string, MethodInfo>> _methods = new Dictionary<Type, Dictionary<string, MethodInfo>>();

        public static void Reset()
        {
            Objects.Clear(); _behaviours.Clear(); _started.Clear();
            Physics.Handler = null; Physics.OverlapHandler = null;
            Time.time = 0f; Time.fixedTime = 0f; Time.frameCount = 0;
        }
        internal static void Register(GameObject go) { Objects.Add(go); }
        internal static void Destroy(Object o)
        {
            o.__destroyed = true;
            if (o is GameObject go)
            {
                foreach (var c in go.components) c.__destroyed = true;
                if (go.transform.parent != null) go.transform.SetParent(null, false);
                foreach (var ch in new List<Transform>(go.transform.children)) Destroy(ch.gameObject);
            }
            else if (o is Component comp && comp.gameObject != null) comp.gameObject.components.Remove(comp);
        }
        internal static void OnComponentAdded(Component c)
        {
            var mb = c as MonoBehaviour;
            if (mb == null) return;
            _behaviours.Add(mb);
            Call(mb, "Awake");
            if (mb.enabled) Call(mb, "OnEnable");
        }
        internal static T[] FindAll<T>() where T : Object
        {
            var l = new List<T>();
            foreach (var go in Objects)
            {
                if (go.__destroyed || !go.activeInHierarchy) continue;
                foreach (var c in go.components) if (c is T t && !c.__destroyed) l.Add(t);
                if (go is T g && !l.Contains(g)) l.Add(g);
            }
            return l.ToArray();
        }
        internal static T FindFirst<T>() where T : Object { var a = FindAll<T>(); return a.Length > 0 ? a[0] : null; }
        internal static GameObject FindByName(string n)
        {
            foreach (var go in Objects) if (!go.__destroyed && go.name == n && go.activeInHierarchy) return go;
            return null;
        }
        internal static GameObject[] AllObjects() => Objects.ToArray();

        static MethodInfo Find(Type t, string name)
        {
            if (!_methods.TryGetValue(t, out var d)) { d = new Dictionary<string, MethodInfo>(); _methods[t] = d; }
            if (!d.TryGetValue(name, out var m))
            {
                m = null;
                for (var tt = t; tt != null && tt != typeof(MonoBehaviour) && m == null; tt = tt.BaseType)
                    m = tt.GetMethod(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null);
                d[name] = m;
            }
            return m;
        }
        internal static void Call(MonoBehaviour mb, string name)
        {
            var m = Find(mb.GetType(), name);
            if (m == null) return;
            try { m.Invoke(mb, null); }
            catch (TargetInvocationException e) { throw new Exception(mb.GetType().Name + "." + name + ": " + e.InnerException, e.InnerException); }
        }
        internal static void CallWith(MonoBehaviour mb, string name, object arg)
        {
            for (var tt = mb.GetType(); tt != null && tt != typeof(MonoBehaviour); tt = tt.BaseType)
            {
                var m = tt.GetMethod(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                if (m == null) continue;
                try { m.Invoke(mb, new object[] { arg }); }
                catch (TargetInvocationException e) { throw new Exception(mb.GetType().Name + "." + name + ": " + e.InnerException, e.InnerException); }
                return;
            }
        }

        static IEnumerable<MonoBehaviour> Live()
        {
            foreach (var mb in _behaviours.ToArray())
                if (!mb.__destroyed && mb.enabled && mb.gameObject != null && !mb.gameObject.__destroyed && mb.gameObject.activeInHierarchy)
                    yield return mb;
        }
        static void StartNew()
        {
            foreach (var mb in Live())
                if (_started.Add(mb)) Call(mb, "Start");
        }

        /// <summary>Один шаг физики: FixedUpdate всех, затем интегратор Rigidbody.</summary>
        public static void FixedStep(float dt)
        {
            Time.fixedDeltaTime = dt;
            StartNew();
            foreach (var mb in Live()) Call(mb, "FixedUpdate");
            foreach (var go in Objects.ToArray())
            {
                if (go.__destroyed) continue;
                var rb = go.GetComponent<Rigidbody>();
                if (!ReferenceEquals(rb, null)) rb.Integrate(dt);
            }
            Time.fixedTime += dt;
        }
        /// <summary>Кадр: Update, LateUpdate (Time.deltaTime = dt).</summary>
        public static void Frame(float dt)
        {
            Time.deltaTime = dt; Time.unscaledDeltaTime = dt;
            StartNew();
            foreach (var mb in Live()) Call(mb, "Update");
            foreach (var mb in Live()) Call(mb, "LateUpdate");
            Time.time += dt; Time.frameCount++;
        }
        public static void SendCollision(MonoBehaviour target, Collision c) => CallWith(target, "OnCollisionEnter", c);
    }
}
