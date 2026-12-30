using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Unity.IL2CPP;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace BepInEx.Bootstrap
{
    /// <summary>SPT 4.1 Chainloader.PluginInfos, mapped onto BepInEx 6's IL2CPP chainloader.</summary>
    internal static class Chainloader
    {
        public static Dictionary<string, BepInEx.PluginInfo> PluginInfos => IL2CPPChainloader.Instance.Plugins;
    }
}

namespace ComplicatedCharactersCore
{
    internal static class Il2CppCompat
    {
        public const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

        public static MemberInfo FieldOrProperty(Type type, string name, BindingFlags flags = All)
        {
            if (type == null || string.IsNullOrEmpty(name)) return null;
            return (MemberInfo)type.GetField(name, flags) ?? type.GetProperty(name, flags);
        }

        public static object GetValue(MemberInfo member, object target)
        {
            if (member is FieldInfo field) return field.GetValue(target);
            if (member is PropertyInfo property) return property.GetValue(target);
            return null;
        }

        public static void SetValue(MemberInfo member, object target, object value)
        {
            if (member is FieldInfo field) field.SetValue(target, value);
            else if (member is PropertyInfo property) property.SetValue(target, value);
        }

        public static T[] ToManaged<T>(Il2CppStructArray<T> array) where T : unmanaged
        {
            if (array == null) return null;
            var copy = new T[array.Length];
            for (int i = 0; i < array.Length; i++) copy[i] = array[i];
            return copy;
        }

        public static T[] ToManaged<T>(Il2CppReferenceArray<T> array) where T : class
        {
            if (array == null) return null;
            var copy = new T[array.Length];
            for (int i = 0; i < array.Length; i++) copy[i] = array[i];
            return copy;
        }

        public static T[] ToManaged<T>(T[] array) => array;

        public static Vector3[] Vertices(Mesh mesh) => mesh == null ? null : ToManaged(mesh.vertices);
        public static Vector3[] Normals(Mesh mesh) => mesh == null ? null : ToManaged(mesh.normals);
        public static Vector4[] Tangents(Mesh mesh) => mesh == null ? null : ToManaged(mesh.tangents);
        public static Vector2[] Uv(Mesh mesh) => mesh == null ? null : ToManaged(mesh.uv);
        public static BoneWeight[] BoneWeights(Mesh mesh) => mesh == null ? null : ToManaged(mesh.boneWeights);
        public static Matrix4x4[] Bindposes(Mesh mesh) => mesh == null ? null : ToManaged(mesh.bindposes);
        public static int[] Triangles(Mesh mesh) => mesh == null ? null : ToManaged(mesh.triangles);
        public static Transform[] Bones(SkinnedMeshRenderer renderer) => renderer == null ? null : ToManaged(renderer.bones);

        public static Transform[] Copy(Il2CppReferenceArray<Transform> array) => ToManaged(array);

        public static GameObject UiObject(string name)
        {
            return new GameObject(name, new[] { Il2CppType.From(typeof(RectTransform)) });
        }

        /// <summary>
        /// Mesh.GetVertexBuffer on this IL2CPP build stores the native GraphicsBuffer pointer as the object pointer.
        /// Rebuild a real IL2CPP GraphicsBuffer around that native buffer before reading count, stride or data.
        /// </summary>
        public static GraphicsBuffer MeshBuffer(GraphicsBuffer fromMesh)
        {
            if (fromMesh == null) return null;
            IntPtr native = fromMesh.Pointer;
            if (native == IntPtr.Zero) return null;
            var klass = Il2CppClassPointerStore<GraphicsBuffer>.NativeClassPtr;
            IL2CPP.il2cpp_runtime_class_init(klass);
            var wrapped = new GraphicsBuffer(IL2CPP.il2cpp_object_new(klass));
            wrapped.m_Ptr = native;
            return wrapped;
        }

        public static byte[] ReadBytes(GraphicsBuffer buffer)
        {
            buffer = MeshBuffer(buffer);
            if (buffer == null || buffer.m_Ptr == IntPtr.Zero) return null;
            int bytes = buffer.count * buffer.stride;
            if (bytes <= 0) return Array.Empty<byte>();
            var data = new Il2CppStructArray<byte>(bytes);
            buffer.GetData(new Il2CppSystem.Array(data.Pointer));
            return ToManaged(data);
        }

        public static Il2CppStructArray<T> ToIl2Cpp<T>(T[] array) where T : unmanaged => array;

        static readonly System.Text.Json.JsonSerializerOptions JsonReadOptions = new System.Text.Json.JsonSerializerOptions
        {
            IncludeFields = true,
            PropertyNameCaseInsensitive = true
        };

        public static T JsonRead<T>(string json)
        {
            return System.Text.Json.JsonSerializer.Deserialize<T>(json, JsonReadOptions);
        }
    }

    public class CccHost : MonoBehaviour
    {
        public CccHost(IntPtr pointer) : base(pointer) { }

        void Update()
        {
            CccPlugin.Instance?.Tick();
            RetargetProto.RetargetPlugin.Instance?.Tick();
        }

        void OnGUI()
        {
            CccPlugin.Instance?.DrawGui();
        }

        void OnApplicationQuit()
        {
            CccApi.Save();
        }
    }
}
