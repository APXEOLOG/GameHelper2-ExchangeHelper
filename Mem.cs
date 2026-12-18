// <copyright file="Mem.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace ExchangeHelper
{
    using System.Collections.Concurrent;
    using System.Reflection;
    using GameHelper;
    using GameOffsets.Natives;

    /// <summary>
    ///     Read-only access to the game's memory through GameHelper's internal SafeMemoryHandle
    ///     (reached by reflection, the same way LootValue does). Never writes.
    /// </summary>
    internal static class Mem
    {
        private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private static readonly ConcurrentDictionary<(string, Type), MethodInfo> Generic = new();
        private static MethodInfo? readWString;

        /// <summary>Gets the live memory handle (it changes when the game restarts).</summary>
        private static object? Handle =>
            typeof(GameProcess).GetProperty("Handle", AnyInstance)?.GetValue(Core.Process);

        public static bool TryRead<T>(IntPtr address, out T value)
            where T : struct
        {
            value = default;
            var handle = Handle;
            if (handle == null || address == IntPtr.Zero) return false;
            var m = GetGeneric(handle, "TryReadMemory", typeof(T), 2);
            var args = new object?[] { address, null };
            if (m.Invoke(handle, args) is true && args[1] is T v)
            {
                value = v;
                return true;
            }

            return false;
        }

        public static T[] ReadArray<T>(IntPtr address, int count)
            where T : struct
        {
            var handle = Handle;
            if (handle == null || address == IntPtr.Zero || count <= 0) return Array.Empty<T>();
            var m = GetGeneric(handle, "ReadMemoryArray", typeof(T), 2);
            return m.Invoke(handle, new object[] { address, count }) as T[] ?? Array.Empty<T>();
        }

        public static IntPtr[] ReadPtrVector(StdVector vector)
        {
            var handle = Handle;
            if (handle == null) return Array.Empty<IntPtr>();
            var bytes = vector.Last.ToInt64() - vector.First.ToInt64();
            if (vector.First == IntPtr.Zero || bytes <= 0 || bytes > 8 * 100_000) return Array.Empty<IntPtr>();
            var m = GetGeneric(handle, "ReadStdVector", typeof(IntPtr), 1);
            return m.Invoke(handle, new object[] { vector }) as IntPtr[] ?? Array.Empty<IntPtr>();
        }

        public static string ReadWString(StdWString s)
        {
            if (s.Length is <= 0 or > 512) return string.Empty;
            var handle = Handle;
            if (handle == null) return string.Empty;
            readWString ??= handle.GetType().GetMethod("ReadStdWString", AnyInstance);
            try
            {
                return readWString?.Invoke(handle, new object[] { s }) as string ?? string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        private static MethodInfo GetGeneric(object handle, string name, Type t, int paramCount) =>
            Generic.GetOrAdd((name, t), _ => handle.GetType().GetMethods(AnyInstance)
                .First(m => m.Name == name && m.IsGenericMethodDefinition && m.GetParameters().Length == paramCount)
                .MakeGenericMethod(t));
    }
}
