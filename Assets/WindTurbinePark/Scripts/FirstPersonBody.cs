using System.Collections.Generic;
using UnityEngine;

namespace WindTurbinePark
{
    /// <summary>Лёгкое тело техника: суставы ног/рук, ботинки и служебный комбинезон.</summary>
    public class FirstPersonBody : MonoBehaviour
    {
        GameObject _body;
        PlayerClimber _player;
        Mesh _suitMesh, _torsoMesh, _shoeMesh;
        Material _suit, _dark, _trim;
        Transform _hipL, _hipR, _kneeL, _kneeR, _shoulderL, _shoulderR, _elbowL, _elbowR;
        Vector3 _last;
        float _phase, _swing;

        void Start()
        {
            _player = GetComponent<PlayerClimber>();
            Shader shader = Shader.Find("WindTurbinePark/RetroPS1");
            if (shader == null) shader = Shader.Find("Standard");
            if (shader == null) return;
            _suit = MakeMaterial(shader, "Grey coverall", new Color(0.35f, 0.38f, 0.39f));
            _dark = MakeMaterial(shader, "Boots and gloves", new Color(0.11f, 0.12f, 0.13f));
            _trim = MakeMaterial(shader, "Coverall details", new Color(0.23f, 0.26f, 0.27f));
            _suitMesh = Shape(0.82f, 0.68f);
            _torsoMesh = Shape(1f, 0.76f);
            _shoeMesh = Shape(0.93f, 0.88f);
            _body = new GameObject("TechnicianBody");
            _body.transform.SetParent(transform, false);
            // Камера находится на eyeHeight (1.68 м). Верх торса должен быть
            // ниже глаз, а грудь — немного впереди: тогда при обычном взгляде
            // виден мир, а при взгляде вниз — естественный низ комбинезона.
            Part(_body.transform, "coverall torso", new Vector3(0f, 1.49f, 0.20f),
                 new Vector3(0.44f, 0.48f, 0.25f), _suit, _torsoMesh);
            Part(_body.transform, "belt", new Vector3(0f, 0.85f, 0.20f),
                 new Vector3(0.38f, 0.065f, 0.27f), _trim, _suitMesh);
            Part(_body.transform, "zipper", new Vector3(0f, 1.43f, 0.332f),
                 new Vector3(0.018f, 0.34f, 0.018f), _trim, _suitMesh);
            Part(_body.transform, "pocket left", new Vector3(-0.125f, 1.25f, 0.326f),
                 new Vector3(0.105f, 0.13f, 0.025f), _trim, _suitMesh);
            Part(_body.transform, "pocket right", new Vector3(0.125f, 1.25f, 0.326f),
                 new Vector3(0.105f, 0.13f, 0.025f), _trim, _suitMesh);
            // Шея/затылок находятся за оптической осью и ниже глаз: при
            // обычном взгляде их не видно, при взгляде вниз голова не
            // выпячивается вперёд и не закрывает обзор.
            Part(_body.transform, "neck and back of head", new Vector3(0f, 1.60f, -0.055f),
                 new Vector3(0.19f, 0.22f, 0.19f), _suit, _suitMesh);
            _hipL = Joint(_body.transform, "hip L", new Vector3(-0.115f, 0.83f, 0.16f));
            _hipR = Joint(_body.transform, "hip R", new Vector3(0.115f, 0.83f, 0.16f));
            BuildLeg(_hipL, out _kneeL); BuildLeg(_hipR, out _kneeR);
            _shoulderL = Joint(_body.transform, "shoulder L", new Vector3(-0.25f, 1.44f, 0.18f));
            _shoulderR = Joint(_body.transform, "shoulder R", new Vector3(0.25f, 1.44f, 0.18f));
            BuildArm(_shoulderL, out _elbowL); BuildArm(_shoulderR, out _elbowR);
            _last = transform.position;
        }

        static Material MakeMaterial(Shader shader, string name, Color color)
        {
            var mat = new Material(shader) { name = name };
            mat.SetColor("_Color", color);
            return mat;
        }

        Transform Joint(Transform parent, string name, Vector3 pos)
        {
            var go = new GameObject(name); go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            return go.transform;
        }

        void Part(Transform parent, string name, Vector3 pos, Vector3 scale, Material mat, Mesh mesh)
        {
            Transform t = Joint(parent, name, pos);
            t.localScale = scale;
            t.gameObject.AddComponent<MeshFilter>().sharedMesh = mesh;
            var r = t.gameObject.AddComponent<MeshRenderer>();
            r.sharedMaterial = mat;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        }

        void BuildLeg(Transform hip, out Transform knee)
        {
            Part(hip, "thigh", Vector3.zero, new Vector3(0.21f, 0.39f, 0.23f), _suit, _suitMesh);
            knee = Joint(hip, "knee", new Vector3(0, -0.38f, 0));
            Part(knee, "shin", Vector3.zero, new Vector3(0.17f, 0.30f, 0.19f), _suit, _suitMesh);
            Part(knee, "boot", new Vector3(0, -0.29f, 0.075f), new Vector3(0.19f, 0.15f, 0.34f), _dark, _shoeMesh);
        }

        void BuildArm(Transform shoulder, out Transform elbow)
        {
            Part(shoulder, "upper sleeve", Vector3.zero, new Vector3(0.17f, 0.29f, 0.19f), _suit, _suitMesh);
            elbow = Joint(shoulder, "elbow", new Vector3(0, -0.28f, 0));
            Part(elbow, "lower sleeve", Vector3.zero, new Vector3(0.14f, 0.25f, 0.15f), _suit, _suitMesh);
            Part(elbow, "glove", new Vector3(0, -0.24f, 0), new Vector3(0.13f, 0.14f, 0.13f), _dark, _shoeMesh);
        }

        /// <summary>Восьмигранная трапеция от сустава вниз: силуэт без прямоугольных коробок.</summary>
        static Mesh Shape(float top, float bottom)
        {
            const int sides = 8;
            var v = new List<Vector3>(); var uv = new List<Vector2>(); var tri = new List<int>();
            for (int i = 0; i < sides; i++)
            {
                float a = (i + 0.5f) * 2f * Mathf.PI / sides;
                float b = (i + 1.5f) * 2f * Mathf.PI / sides;
                int n = v.Count;
                v.Add(new Vector3(Mathf.Cos(a) * top * 0.5f, 0, Mathf.Sin(a) * top * 0.5f));
                v.Add(new Vector3(Mathf.Cos(b) * top * 0.5f, 0, Mathf.Sin(b) * top * 0.5f));
                v.Add(new Vector3(Mathf.Cos(b) * bottom * 0.5f, -1, Mathf.Sin(b) * bottom * 0.5f));
                v.Add(new Vector3(Mathf.Cos(a) * bottom * 0.5f, -1, Mathf.Sin(a) * bottom * 0.5f));
                uv.Add(new Vector2(0, 1)); uv.Add(new Vector2(1, 1)); uv.Add(new Vector2(1, 0)); uv.Add(new Vector2(0, 0));
                tri.Add(n); tri.Add(n + 1); tri.Add(n + 2); tri.Add(n); tri.Add(n + 2); tri.Add(n + 3);
            }
            // Закрываем торцы: сверху игрок действительно видит плечи и ноги.
            for (int cap = 0; cap < 2; cap++)
            {
                int center = v.Count; float y = cap == 0 ? 0f : -1f;
                float radius = (cap == 0 ? top : bottom) * 0.5f;
                v.Add(new Vector3(0f, y, 0f)); uv.Add(new Vector2(0.5f, 0.5f));
                for (int j = 0; j < sides; j++)
                {
                    float a = (j + 0.5f) * 2f * Mathf.PI / sides;
                    v.Add(new Vector3(Mathf.Cos(a) * radius, y, Mathf.Sin(a) * radius));
                    uv.Add(new Vector2(0.5f + Mathf.Cos(a) * 0.5f, 0.5f + Mathf.Sin(a) * 0.5f));
                }
                for (int j = 0; j < sides; j++)
                {
                    int a = center + 1 + j, b = center + 1 + (j + 1) % sides;
                    tri.Add(center); tri.Add(cap == 0 ? b : a); tri.Add(cap == 0 ? a : b);
                }
            }
            var mesh = new Mesh { name = "Technician low poly" };
            mesh.SetVertices(v); mesh.SetUVs(0, uv); mesh.SetTriangles(tri, 0); mesh.RecalculateNormals();
            return mesh;
        }

        void LateUpdate()
        {
            if (_body == null) return;
            bool visible = _player != null && _player.enabled;
            if (_body.activeSelf != visible) _body.SetActive(visible);
            float speed = (transform.position - _last).magnitude / Mathf.Max(Time.deltaTime, 0.001f);
            _last = transform.position;
            _phase += Time.deltaTime * Mathf.Min(speed, 6f) * 3f;
            _swing = Mathf.Lerp(_swing, Mathf.Clamp01(speed / 2f), Mathf.Clamp01(Time.deltaTime * 8f));
            float angle = Mathf.Sin(_phase) * 28f * _swing;
            bool climb = _player != null && _player.IsClimbing;
            _hipL.localRotation = Quaternion.Euler(angle, 0, 0);
            _hipR.localRotation = Quaternion.Euler(-angle, 0, 0);
            _kneeL.localRotation = Quaternion.Euler(Mathf.Max(0, -angle) * 0.8f, 0, 0);
            _kneeR.localRotation = Quaternion.Euler(Mathf.Max(0, angle) * 0.8f, 0, 0);
            _shoulderL.localRotation = Quaternion.Euler((climb ? -110f : 0f) - angle, 0, -6f);
            _shoulderR.localRotation = Quaternion.Euler((climb ? -110f : 0f) + angle, 0, 6f);
            _elbowL.localRotation = Quaternion.Euler(climb ? -25f : -5f, 0, 0);
            _elbowR.localRotation = Quaternion.Euler(climb ? -25f : -5f, 0, 0);
        }

        void OnDestroy()
        {
            if (_suitMesh != null) Destroy(_suitMesh);
            if (_torsoMesh != null) Destroy(_torsoMesh);
            if (_shoeMesh != null) Destroy(_shoeMesh);
            if (_suit != null) Destroy(_suit);
            if (_dark != null) Destroy(_dark);
            if (_trim != null) Destroy(_trim);
        }
    }
}
