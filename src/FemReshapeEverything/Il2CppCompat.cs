using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace FemReshapeEverything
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

        public static MemberInfo Field(Type type, string name)
        {
            return FieldOrProperty(type, name);
        }

        public static void SetValue(MemberInfo member, object target, object value)
        {
            if (member is FieldInfo field) field.SetValue(target, value);
            else if (member is PropertyInfo property) property.SetValue(target, value);
        }

        public static Type MemberType(MemberInfo member)
        {
            if (member is FieldInfo field) return field.FieldType;
            if (member is PropertyInfo property) return property.PropertyType;
            return null;
        }

        public static string[] Strings(object value)
        {
            if (value == null) return null;
            if (value is string[] managed) return managed;
            if (value is Il2CppStringArray array)
            {
                var copy = new string[array.Length];
                for (int i = 0; i < array.Length; i++) copy[i] = array[i];
                return copy;
            }
            return null;
        }

        public static bool IsMeshArray(Type type)
        {
            return type == typeof(Mesh[]) || type == typeof(Il2CppReferenceArray<Mesh>);
        }

        public static Type ArrayElement(Type type)
        {
            if (type == null) return null;
            if (type.IsArray) return type.GetElementType();
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Il2CppReferenceArray<>))
                return type.GetGenericArguments()[0];
            return null;
        }

        public static int MeshArrayLength(object value)
        {
            if (value is Mesh[] managed) return managed.Length;
            if (value is Il2CppReferenceArray<Mesh> il2cpp) return il2cpp.Length;
            return -1;
        }

        public static Mesh MeshArrayGet(object value, int index)
        {
            if (value is Mesh[] managed) return index >= 0 && index < managed.Length ? managed[index] : null;
            if (value is Il2CppReferenceArray<Mesh> il2cpp) return index >= 0 && index < il2cpp.Length ? il2cpp[index] : null;
            return null;
        }

        public static void MeshArraySet(object value, int index, Mesh mesh)
        {
            if (value is Mesh[] managed && index >= 0 && index < managed.Length) managed[index] = mesh;
            else if (value is Il2CppReferenceArray<Mesh> il2cpp && index >= 0 && index < il2cpp.Length) il2cpp[index] = mesh;
        }

        public static object[] ObjectArray(object value)
        {
            if (value == null) return null;
            if (value is Array array)
            {
                var copy = new object[array.Length];
                for (int i = 0; i < array.Length; i++) copy[i] = array.GetValue(i);
                return copy;
            }
            var type = value.GetType();
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Il2CppReferenceArray<>) && value is System.Collections.IEnumerable items)
            {
                var list = new List<object>();
                foreach (var item in items) list.Add(item);
                return list.ToArray();
            }
            return null;
        }

        public static object FieldOrPropertyValue(object target, string name)
        {
            if (target == null) return null;
            var member = FieldOrProperty(target.GetType(), name);
            return GetValue(member, target);
        }

        public static T[] ToManaged<T>(Il2CppStructArray<T> array) where T : unmanaged
        {
            if (array == null) return null;
            var copy = array.AsSpan().ToArray();
            GC.KeepAlive(array);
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

        // This Unity wrapper calls AsSpan on all three arguments, including optional outputs.
        // A managed array is copied on input only. Read back the buffer Unity actually wrote.
        internal static Vector3[] FrameDeltas(Mesh mesh, int shape, int frame, int count)
        {
            var vertices = new Il2CppStructArray<Vector3>(count);
            var unused = new Il2CppStructArray<Vector3>(0);
            mesh.GetBlendShapeFrameVertices(shape, frame, vertices, unused, unused);
            return ToManaged(vertices);
        }

        public static Vector3[] Vertices(Mesh mesh) => mesh == null ? null : ToManaged(mesh.vertices);
        public static Vector3[] Normals(Mesh mesh) => mesh == null ? null : ToManaged(mesh.normals);
        public static Vector4[] Tangents(Mesh mesh) => mesh == null ? null : ToManaged(mesh.tangents);
        public static Vector2[] Uv(Mesh mesh) => mesh == null ? null : ToManaged(mesh.uv);
        public static BoneWeight[] BoneWeights(Mesh mesh) => mesh == null ? null : ToManaged(mesh.boneWeights);
        public static Matrix4x4[] Bindposes(Mesh mesh) => mesh == null ? null : ToManaged(mesh.bindposes);
        public static int[] Triangles(Mesh mesh) => mesh == null ? null : ToManaged(mesh.triangles);
        public static Transform[] Bones(SkinnedMeshRenderer renderer) => renderer == null ? null : ToManaged(renderer.bones);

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

        public static byte[] ReadBytes(GraphicsBuffer fromMesh)
        {
            // GetVertexBuffer hands back a view of the mesh's own GPU buffer. The view has to be disposed after the
            // read: its finalizer only logs, and the native view stays allocated. Disposing the view leaves the mesh.
            GraphicsBuffer buffer = MeshBuffer(fromMesh);
            try
            {
                if (buffer == null || buffer.m_Ptr == IntPtr.Zero) return null;
                int bytes = buffer.count * buffer.stride;
                if (bytes <= 0) return Array.Empty<byte>();
                var data = new Il2CppStructArray<byte>(bytes);
                buffer.GetData(new Il2CppSystem.Array(data.Pointer));
                return ToManaged(data);
            }
            finally
            {
                if (buffer != null)
                {
                    buffer.Dispose();
                }
                // The object the mesh returned is not a usable wrapper on this build, but its finalizer still reports
                // the leak. The view was released through the wrapper above.
                if (fromMesh != null && !ReferenceEquals(fromMesh, buffer))
                {
                    GC.SuppressFinalize(fromMesh);
                }
            }
        }

        public static Il2CppStructArray<T> ToIl2Cpp<T>(T[] array) where T : unmanaged => array;

        /// <summary>
        /// RectTransform.GetWorldCorners on this IL2CPP build writes an Il2CppStructArray.
        /// A managed Vector3[] is left unchanged, so every corner stays zero.
        /// </summary>
        public static Vector3[] WorldCorners(RectTransform rect)
        {
            var corners = new Vector3[4];
            if (rect == null)
            {
                return corners;
            }
            var raw = new Il2CppStructArray<Vector3>(4);
            rect.GetWorldCorners(raw);
            for (int i = 0; i < 4; i++)
            {
                corners[i] = raw[i];
            }
            return corners;
        }

        static readonly System.Text.Json.JsonSerializerOptions JsonReadOptions = new System.Text.Json.JsonSerializerOptions
        {
            IncludeFields = true,
            PropertyNameCaseInsensitive = true
        };

        public static string Json(object value) => System.Text.Json.JsonSerializer.Serialize(value, JsonWriteOptions(false, false));

        public static string JsonIndented(object value, bool ignoreNull = false)
        {
            return System.Text.Json.JsonSerializer.Serialize(value, JsonWriteOptions(true, ignoreNull));
        }

        public static T JsonRead<T>(string json)
        {
            return System.Text.Json.JsonSerializer.Deserialize<T>(json, JsonReadOptions);
        }

        static System.Text.Json.JsonSerializerOptions JsonWriteOptions(bool indented, bool ignoreNull)
        {
            var options = new System.Text.Json.JsonSerializerOptions { IncludeFields = true, WriteIndented = indented };
            if (ignoreNull) options.DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull;
            return options;
        }
    }

    [DefaultExecutionOrder(30000)]
    public class FemHost : MonoBehaviour
    {
        public FemHost(IntPtr pointer) : base(pointer) { }

        void Update() => Plugin.Instance?.Tick();
        void LateUpdate() => Plugin.Instance?.LateTick();
    }
}
