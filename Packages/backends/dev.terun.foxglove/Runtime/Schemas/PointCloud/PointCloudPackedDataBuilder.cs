// Copyright (c) 2026 Jianbin Liu and Unity2Foxglove contributors.
// SPDX-License-Identifier: Apache-2.0
//
// Module: Runtime/Schemas/PointCloud
// Purpose: Shared packed point-cloud data construction for serializers.

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Terun.Core;
using Terun.Foxglove.Schemas.PointCloud;

namespace Terun.Foxglove.Schemas.PointCloud
{
    /// <summary>Packed PointCloud.data bytes plus their field layout.</summary>
    public sealed class PointCloudPackedData : IDisposable
    {
        private int _recycled;

        /// <summary>Create packed point-cloud data.</summary>
        public PointCloudPackedData(uint pointStride, IReadOnlyList<PointCloudPackedField> fields, byte[] data)
            : this(pointStride, fields, data, ownsPooledData: false, validPointCount: null, preferPooledDataRetention: false)
        {
        }

        internal PointCloudPackedData(uint pointStride, IReadOnlyList<PointCloudPackedField> fields, byte[] data, bool ownsPooledData)
            : this(pointStride, fields, data, ownsPooledData, validPointCount: null, preferPooledDataRetention: false)
        {
        }

        internal PointCloudPackedData(uint pointStride, IReadOnlyList<PointCloudPackedField> fields, byte[] data, bool ownsPooledData, int? validPointCount)
            : this(pointStride, fields, data, ownsPooledData, validPointCount, preferPooledDataRetention: false)
        {
        }

        internal PointCloudPackedData(
            uint pointStride,
            IReadOnlyList<PointCloudPackedField> fields,
            byte[] data,
            bool ownsPooledData,
            int? validPointCount,
            bool preferPooledDataRetention)
        {
            PointStride = pointStride;
            Fields = fields ?? Array.Empty<PointCloudPackedField>();
            Data = data ?? Array.Empty<byte>();
            if (PointStride != 0U && (ulong)Data.Length % PointStride != 0UL)
                throw new ArgumentException("Packed point-cloud data length must be an even multiple of point stride.", nameof(data));

            PointCount = PointStride == 0U ? 0 : checked((int)((ulong)Data.Length / PointStride));
            ValidPointCount = validPointCount ?? PointCount;
            if (ValidPointCount < 0 || ValidPointCount > PointCount)
                throw new ArgumentOutOfRangeException(nameof(validPointCount));

            OwnsPooledData = ownsPooledData && Data.Length != 0;
            PreferPooledDataRetention = OwnsPooledData && preferPooledDataRetention;
        }

        /// <summary>Bytes per packed point.</summary>
        public uint PointStride { get; }
        /// <summary>Field descriptors.</summary>
        public IReadOnlyList<PointCloudPackedField> Fields { get; }
        /// <summary>
        /// Raw packed point bytes owned by this value. Treat as read-only; callers
        /// that need to retain mutable data should clone it first.
        /// </summary>
        public byte[] Data { get; }
        /// <summary>Number of point slots stored in <see cref="Data"/>.</summary>
        public int PointCount { get; }
        /// <summary>Number of valid source points represented by the payload.</summary>
        public int ValidPointCount { get; }
        internal bool OwnsPooledData { get; }
        internal bool PreferPooledDataRetention { get; }

        internal void RecycleData()
            => Dispose();

        /// <summary>
        /// Returns an owned pooled buffer exactly once. Calling this for data
        /// returned by <see cref="PointCloudPackedDataBuilder.Build(PointCloudFrame)"/>
        /// is a safe no-op.
        /// </summary>
        public void Dispose()
        {
            if (OwnsPooledData
                && Interlocked.Exchange(ref _recycled, 1) == 0)
            {
                PointCloudPackedByteBufferPool.Return(Data, PreferPooledDataRetention);
            }
        }
    }

    /// <summary>Builds the shared packed PointCloud.data layout.</summary>
    public static class PointCloudPackedDataBuilder
    {
        /// <summary>Maximum packed point-cloud byte buffer built in one call.</summary>
        public const int MaxPackedDataBytes = PointCloudPackedByteBufferPool.MaxPackedDataBytes;

        /// <summary>Build shared packed point bytes and field descriptors for a frame.</summary>
        public static PointCloudPackedData Build(PointCloudFrame frame)
        {
            if (frame == null)
                throw new ArgumentNullException(nameof(frame));

            var layout = PointCloudLayout.From(frame);
            return Build(frame, layout);
        }

        /// <summary>Build packed point bytes using a previously resolved layout.</summary>
        public static PointCloudPackedData Build(
            PointCloudFrame frame,
            PointCloudLayout layout)
        {
            if (frame == null)
                throw new ArgumentNullException(nameof(frame));
            if (layout == null)
                throw new ArgumentNullException(nameof(layout));

            var data = Pack(frame, layout);
            return new PointCloudPackedData(layout.Stride, layout.Fields, data);
        }

        /// <summary>
        /// Build packed point bytes in a pooled buffer. The returned value must
        /// be disposed after the payload has been consumed.
        /// </summary>
        public static PointCloudPackedData BuildPooled(
            PointCloudFrame frame,
            PointCloudLayout layout)
        {
            if (frame == null)
                throw new ArgumentNullException(nameof(frame));
            if (layout == null)
                throw new ArgumentNullException(nameof(layout));

            var data = Pack(frame, layout, usePool: true);
            return new PointCloudPackedData(
                layout.Stride,
                layout.Fields,
                data,
                ownsPooledData: true,
                validPointCount: null,
                preferPooledDataRetention: true);
        }

        /// <summary>Resolve the immutable packed layout for a point-cloud frame.</summary>
        public static PointCloudLayout BuildLayout(PointCloudFrame frame)
        {
            if (frame == null)
                throw new ArgumentNullException(nameof(frame));

            return PointCloudLayout.From(frame);
        }

        private static byte[] Pack(PointCloudFrame frame, PointCloudLayout layout)
            => Pack(frame, layout, usePool: false);

        private static byte[] Pack(PointCloudFrame frame, PointCloudLayout layout, bool usePool)
        {
            var pointCount = frame.GetPointCount();
            var capacity = ValidatePackedDataBudget(pointCount, layout);
            var data = usePool
                ? PointCloudPackedByteBufferPool.Rent(capacity)
                : new byte[capacity];
            try
            {
                using (var stream = new MemoryStream(data, 0, capacity, true, true))
                using (var writer = new BinaryWriter(stream))
                {
                    for (var i = 0; i < pointCount; i++)
                    {
                        var point = frame.Points[i];
                        writer.Write(point.X);
                        writer.Write(point.Y);
                        writer.Write(point.Z);

                        if (layout.HasIntensity) writer.Write(point.HasIntensity ? point.Intensity : 0f);
                        if (layout.HasReflectivity) writer.Write(point.HasReflectivity ? point.Reflectivity : 0f);
                        if (layout.HasRing) writer.Write(point.HasRing ? point.Ring : (ushort)0);
                        if (layout.HasTimeOffset) writer.Write(point.HasTimeOffset ? point.TimeOffsetSeconds : 0f);
                        if (layout.HasAbsoluteTime)
                            writer.Write(point.HasTimeOffset ? TimeOffsetSecondsToNanoseconds(point.TimeOffsetSeconds) : 0u);
                    }

                    return data;
                }
            }
            catch
            {
                if (usePool)
                    PointCloudPackedByteBufferPool.Return(data);
                throw;
            }
        }

        internal static uint TimeOffsetSecondsToNanoseconds(float timeOffsetSeconds)
        {
            if (float.IsNaN(timeOffsetSeconds) || float.IsInfinity(timeOffsetSeconds) || timeOffsetSeconds == 0f)
                return 0u;
            if (timeOffsetSeconds < 0f)
                throw new ArgumentOutOfRangeException(
                    nameof(timeOffsetSeconds),
                    timeOffsetSeconds,
                    "PointCloud absolute time offsets must be non-negative.");

            var nanoseconds = Math.Round(
                (double)timeOffsetSeconds * 1_000_000_000d,
                MidpointRounding.AwayFromZero);
            if (nanoseconds >= uint.MaxValue)
                return uint.MaxValue;

            return (uint)nanoseconds;
        }

        private static int ValidatePackedDataBudget(int pointCount, PointCloudLayout layout)
        {
            var packedBytes = checked((long)pointCount * layout.Stride);
            if (packedBytes > MaxPackedDataBytes)
            {
                throw new InvalidOperationException(
                    $"PointCloud packed data exceeds {MaxPackedDataBytes} bytes ({packedBytes} requested).");
            }

            return (int)packedBytes;
        }

        public sealed class PointCloudLayout
        {
            public bool HasIntensity { get; private set; }
            public bool HasReflectivity { get; private set; }
            public bool HasRing { get; private set; }
            public bool HasTimeOffset { get; private set; }
            public bool HasAbsoluteTime { get; private set; }
            public uint Stride { get; private set; }
            public PointCloudPackedField[] Fields { get; private set; }

            public static PointCloudLayout From(PointCloudFrame frame)
            {
                var layout = new PointCloudLayout();
                var pointCount = frame.GetPointCount();
                for (var i = 0; i < pointCount; i++)
                {
                    var point = frame.Points[i];
                    layout.HasIntensity |= point.HasIntensity;
                    layout.HasReflectivity |= point.HasReflectivity;
                    layout.HasRing |= point.HasRing;
                    layout.HasTimeOffset |= point.HasTimeOffset;
                    if (layout.HasIntensity && layout.HasReflectivity && layout.HasRing && layout.HasTimeOffset)
                        break;
                }

                layout.HasAbsoluteTime = frame.EmitAbsoluteTimeNs && layout.HasTimeOffset;

                var fieldCount = 3
                    + (layout.HasIntensity ? 1 : 0)
                    + (layout.HasReflectivity ? 1 : 0)
                    + (layout.HasRing ? 1 : 0)
                    + (layout.HasTimeOffset ? 1 : 0)
                    + (layout.HasAbsoluteTime ? 1 : 0);
                var fields = new PointCloudPackedField[fieldCount];
                fields[0] = Field("x", 0, PointCloudPackedNumericType.Float32);
                fields[1] = Field("y", 4, PointCloudPackedNumericType.Float32);
                fields[2] = Field("z", 8, PointCloudPackedNumericType.Float32);

                uint offset = 12;
                var fieldIndex = 3;
                if (layout.HasIntensity) AddField(fields, ref fieldIndex, "intensity", PointCloudPackedNumericType.Float32, ref offset, 4);
                if (layout.HasReflectivity) AddField(fields, ref fieldIndex, "reflectivity", PointCloudPackedNumericType.Float32, ref offset, 4);
                if (layout.HasRing) AddField(fields, ref fieldIndex, "ring", PointCloudPackedNumericType.Uint16, ref offset, 2);
                if (layout.HasTimeOffset) AddField(fields, ref fieldIndex, "time_offset", PointCloudPackedNumericType.Float32, ref offset, 4);
                if (layout.HasAbsoluteTime) AddField(fields, ref fieldIndex, "t", PointCloudPackedNumericType.Uint32, ref offset, 4);

                layout.Stride = offset;
                layout.Fields = fields;
                return layout;
            }

            private static void AddField(
                PointCloudPackedField[] fields,
                ref int fieldIndex,
                string name,
                PointCloudPackedNumericType type,
                ref uint offset,
                uint width)
            {
                fields[fieldIndex++] = Field(name, offset, type);
                offset += width;
            }

            private static PointCloudPackedField Field(string name, uint offset, PointCloudPackedNumericType type)
            {
                return new PointCloudPackedField(name, offset, type);
            }
        }
    }
}
