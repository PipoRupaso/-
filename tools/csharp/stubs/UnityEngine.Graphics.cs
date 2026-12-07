// Заглушки графики для GrassInstancer: GraphicsBuffer, Graphics.DrawMeshInstancedIndirect, GeometryUtility, Matrix4x4.
// Подписи сверены с UnityCsReference 6000.6 (tools/csharp/verify_stubs.py).
using System;
using System.Collections.Generic;
using UnityEngine.Rendering;

namespace UnityEngine
{
    public struct Matrix4x4
    {
        public float m00, m01, m02, m03, m10, m11, m12, m13, m20, m21, m22, m23, m30, m31, m32, m33;
        public static Matrix4x4 identity
        {
            get { var m = new Matrix4x4(); m.m00 = 1f; m.m11 = 1f; m.m22 = 1f; m.m33 = 1f; return m; }
        }
        public static Matrix4x4 operator *(Matrix4x4 lhs, Matrix4x4 rhs) => lhs;
    }

    public sealed class GeometryUtility
    {
        public static void CalculateFrustumPlanes(Matrix4x4 worldToProjectionMatrix, Plane[] planes) { }
    }

    public sealed class GraphicsBuffer : IDisposable
    {
        [Flags]
        public enum Target
        {
            Vertex = 1, Index = 2, Raw = 32, Append = 64, Counter = 128, IndirectArguments = 256, Structured = 16,
        }
        public GraphicsBuffer(Target target, int count, int stride) { }
        public void Release() { }
        public void Dispose() { }
        public void SetData(Array data) { }
        public void SetData<T>(List<T> data) where T : struct { }
        public void SetData(Array data, int managedBufferStartIndex, int graphicsBufferStartIndex, int count) { }
    }

    public sealed class Graphics
    {
        public static void DrawTexture(Rect screenRect, Texture texture, Material mat) { }
        public static void Blit(Texture source, RenderTexture dest) { }
        public static void Blit(Texture source, RenderTexture dest, Material mat) { }
        public static void DrawMeshInstancedIndirect(Mesh mesh, int submeshIndex, Material material, Bounds bounds,
            GraphicsBuffer bufferWithArgs, int argsOffset = 0, MaterialPropertyBlock properties = null,
            ShadowCastingMode castShadows = ShadowCastingMode.On, bool receiveShadows = true, int layer = 0,
            Camera camera = null, LightProbeUsage lightProbeUsage = LightProbeUsage.BlendProbes) { }
    }
}

namespace UnityEngine.Rendering
{
    public enum LightProbeUsage { Off = 0, BlendProbes = 1, UseProxyVolume = 2, CustomProvided = 4 }
    public enum ReflectionProbeUsage { Off = 0, BlendProbes = 1, BlendProbesAndSkybox = 2, Simple = 3 }
}
