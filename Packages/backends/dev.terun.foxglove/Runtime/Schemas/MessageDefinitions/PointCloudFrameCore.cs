// Copyright (c) 2026 Jianbin Liu and Unity2Foxglove contributors.
// SPDX-License-Identifier: Apache-2.0
//
// Module: Runtime/Schemas/MessageDefinitions
// Purpose: Engine-independent PointCloud point and frame models for Terun.Core.

using System.Collections.Generic;

namespace Terun.Core
{
    /// <summary>
    /// One point in a generated point cloud frame. Value type (struct) so dense
    /// scans store points in a contiguous buffer with no per-point heap allocation.
    /// Optional fields use sentinels (<see cref="float.NaN"/> / <see cref="ushort.MaxValue"/>)
    /// instead of nullables to stay blittable-friendly; use the Has* properties to test presence.
    /// </summary>
    public struct PointCloudPoint
    {
        /// <summary>Create a point with required XYZ fields; optional fields default to absent.</summary>
        public PointCloudPoint(float x, float y, float z)
        {
            X = x;
            Y = y;
            Z = z;
            Intensity = float.NaN;
            Reflectivity = float.NaN;
            TimeOffsetSeconds = float.NaN;
            Ring = ushort.MaxValue;
        }

        /// <summary>X coordinate.</summary>
        public float X { get; set; }
        /// <summary>Y coordinate.</summary>
        public float Y { get; set; }
        /// <summary>Z coordinate.</summary>
        public float Z { get; set; }
        /// <summary>Optional intensity value; <see cref="float.NaN"/> means absent.</summary>
        public float Intensity { get; set; }
        /// <summary>Optional reflectivity value; <see cref="float.NaN"/> means absent.</summary>
        public float Reflectivity { get; set; }
        /// <summary>Optional laser ring/channel index; <see cref="ushort.MaxValue"/> means absent.</summary>
        public ushort Ring { get; set; }
        /// <summary>Optional per-point time offset in seconds; <see cref="float.NaN"/> means absent.</summary>
        public float TimeOffsetSeconds { get; set; }

        /// <summary>Whether an intensity value is present.</summary>
        public bool HasIntensity => !float.IsNaN(Intensity);
        /// <summary>Whether a reflectivity value is present.</summary>
        public bool HasReflectivity => !float.IsNaN(Reflectivity);
        /// <summary>Whether a ring/channel index is present.</summary>
        public bool HasRing => Ring != ushort.MaxValue;
        /// <summary>Whether a per-point time offset is present.</summary>
        public bool HasTimeOffset => !float.IsNaN(TimeOffsetSeconds);
    }

    /// <summary>Input frame for building PointCloud JSON/protobuf payloads.</summary>
    public class PointCloudFrame
    {
        /// <summary>Unix timestamp in nanoseconds.</summary>
        public ulong UnixNs { get; set; }
        /// <summary>Frame of reference.</summary>
        public string FrameId { get; set; }
        /// <summary>
        /// Optional valid point count from native pipelines. A value below 0 means
        /// use <see cref="Points"/>.Count.
        /// </summary>
        public int ValidCount { get; set; } = -1;
        /// <summary>
        /// When true, the packed layout adds an Ouster-style <c>t</c> field
        /// (uint32, ns relative to the frame start, = round(TimeOffsetSeconds * 1e9))
        /// alongside <c>time_offset</c>, for SLAM front-ends (FAST-LIO/LIVO2). Off by
        /// default so existing point-cloud payloads are unchanged.
        /// </summary>
        public bool EmitAbsoluteTimeNs { get; set; }
        /// <summary>Points to pack.</summary>
        public List<PointCloudPoint> Points { get; } = new List<PointCloudPoint>();
    }
}
