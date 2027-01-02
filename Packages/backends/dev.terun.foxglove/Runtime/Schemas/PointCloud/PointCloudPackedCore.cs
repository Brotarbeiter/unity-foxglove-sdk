// Copyright (c) 2026 Jianbin Liu and Unity2Foxglove contributors.
// SPDX-License-Identifier: Apache-2.0
//
// Module: Runtime/Schemas/PointCloud
// Purpose: Engine-independent packed point-cloud field descriptors and shared byte-buffer pool.

using System;
using System.Collections.Generic;

namespace Terun.Core
{
    /// <summary>Foxglove packed numeric type values used by PackedElementField.</summary>
    public enum PointCloudPackedNumericType
    {
        Unknown = 0,
        Uint8 = 1,
        Int8 = 2,
        Uint16 = 3,
        Int16 = 4,
        Uint32 = 5,
        Int32 = 6,
        Float32 = 7,
        Float64 = 8
    }

    /// <summary>One field inside a packed point-cloud element.</summary>
    public sealed class PointCloudPackedField
    {
        /// <summary>Create a packed field descriptor.</summary>
        public PointCloudPackedField(string name, uint offset, PointCloudPackedNumericType type)
        {
            Name = name ?? string.Empty;
            Offset = offset;
            Type = type;
        }

        /// <summary>Field name.</summary>
        public string Name { get; }
        /// <summary>Byte offset from the start of each point.</summary>
        public uint Offset { get; }
        /// <summary>Numeric storage type.</summary>
        public PointCloudPackedNumericType Type { get; }
    }

    /// <summary>Shared bounded byte-buffer pool for inbound point-cloud adapters.</summary>
    public static class PointCloudPackedByteBufferPool
    {
        /// <summary>Maximum packed point-cloud byte buffer accepted by the shared pool.</summary>
        public const int MaxPackedDataBytes = 64 * 1024 * 1024;
        private const int MaxBuffersPerSize = 4;
        private const int MaxPreferredSizes = 4;
        private const long MaxRetainedBytes = 64L * 1024L * 1024L;
        private static readonly object Gate = new object();
        private static readonly Dictionary<int, Stack<byte[]>> BuffersBySize = new Dictionary<int, Stack<byte[]>>();
        private static readonly HashSet<int> PreferredSizes = new HashSet<int>();
        private static readonly List<int> PreferredSizeOrder = new List<int>(MaxPreferredSizes);
        private static long RetainedBytes;

        public static byte[] Rent(int length)
            => Rent(length, out _);

        /// <summary>
        /// Snapshot of buffers currently held by the pool. Zero retained while rents
        /// still miss means every pooled buffer is in flight (completed results not
        /// yet recycled), not a size-key mismatch.
        /// </summary>
        public static void SnapshotRetained(out int retainedBufferCount, out long retainedBytes)
        {
            lock (Gate)
            {
                var count = 0;
                foreach (var buffers in BuffersBySize.Values)
                    count += buffers.Count;
                retainedBufferCount = count;
                retainedBytes = RetainedBytes;
            }
        }

        internal static void ClearCachedBuffers()
        {
            lock (Gate)
            {
                BuffersBySize.Clear();
                PreferredSizes.Clear();
                PreferredSizeOrder.Clear();
                RetainedBytes = 0L;
            }
        }

        public static byte[] Rent(int length, out bool reused)
        {
            reused = false;
            if (length < 0)
                throw new ArgumentOutOfRangeException(nameof(length));
            if (length == 0)
                return Array.Empty<byte>();

            lock (Gate)
            {
                if (BuffersBySize.TryGetValue(length, out var buffers) && buffers.Count > 0)
                {
                    RetainedBytes -= length;
                    var buffer = buffers.Pop();
                    if (buffers.Count == 0)
                        BuffersBySize.Remove(length);
                    reused = true;
                    return buffer;
                }
            }

            return new byte[length];
        }

        public static void Return(byte[] buffer)
            => Return(buffer, preferRetention: false);

        public static void Return(byte[] buffer, bool preferRetention)
        {
            if (buffer == null || buffer.Length == 0)
                return;
            if (buffer.Length > MaxPackedDataBytes)
                return;

            lock (Gate)
            {
                if (preferRetention)
                {
                    RememberPreferredSize(buffer.Length);
                    EvictNonPreferredBuffersFor(buffer.Length, buffer.Length);
                }

                if (RetainedBytes + buffer.Length > MaxRetainedBytes)
                    return;

                if (!BuffersBySize.TryGetValue(buffer.Length, out var buffers))
                {
                    buffers = new Stack<byte[]>(MaxBuffersPerSize);
                    BuffersBySize[buffer.Length] = buffers;
                }

                if (buffers.Count < MaxBuffersPerSize)
                {
                    buffers.Push(buffer);
                    RetainedBytes += buffer.Length;
                }
            }
        }

        private static void EvictNonPreferredBuffersFor(int requestedBytes, int preferredSize)
        {
            while (RetainedBytes + requestedBytes > MaxRetainedBytes)
            {
                var evicted = false;
                int? emptySizeToRemove = null;
                foreach (var pair in BuffersBySize)
                {
                    if (pair.Value.Count == 0)
                    {
                        emptySizeToRemove = pair.Key;
                        break;
                    }

                    if (pair.Key == preferredSize || PreferredSizes.Contains(pair.Key))
                        continue;

                    pair.Value.Pop();
                    RetainedBytes -= pair.Key;
                    if (pair.Value.Count == 0)
                        emptySizeToRemove = pair.Key;
                    evicted = true;
                    break;
                }

                if (emptySizeToRemove.HasValue)
                    BuffersBySize.Remove(emptySizeToRemove.Value);

                if (!evicted)
                    break;
            }
        }

        private static void RememberPreferredSize(int size)
        {
            var existingIndex = PreferredSizeOrder.IndexOf(size);
            if (existingIndex >= 0)
            {
                PreferredSizeOrder.RemoveAt(existingIndex);
            }
            else
            {
                PreferredSizes.Add(size);
            }

            PreferredSizeOrder.Add(size);
            while (PreferredSizeOrder.Count > MaxPreferredSizes)
            {
                var evictedSize = PreferredSizeOrder[0];
                PreferredSizeOrder.RemoveAt(0);
                PreferredSizes.Remove(evictedSize);
            }
        }
    }
}
