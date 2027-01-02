// Copyright (c) 2026 Jianbin Liu and Unity2Foxglove contributors.
// SPDX-License-Identifier: Apache-2.0
//
// Module: Runtime/Schemas/MessageDefinitions
// Purpose: Foxglove sensor schema DTOs for PointCloud, LaserScan, and CameraCalibration.

using System.Collections.Generic;
using Newtonsoft.Json;
using Terun.Foxglove.Schemas;

namespace Terun.Foxglove.Schemas
{
    /// <summary>Foxglove packed binary field descriptor.</summary>
    public class PackedElementFieldMessage
    {
        /// <summary>Field name inside a packed point or cell.</summary>
        [JsonProperty("name")] public string Name { get; set; }
        /// <summary>Byte offset from the start of the packed element.</summary>
        [JsonProperty("offset")] public uint Offset { get; set; }
        /// <summary>Foxglove numeric type enum value.</summary>
        [JsonProperty("type")] public int Type { get; set; }
    }

    /// <summary>foxglove.PointCloud JSON message.</summary>
    [Terun.Foxglove.Protocol.FoxgloveSchema("foxglove.PointCloud")]
    [Terun.Foxglove.Publishing.MessagePack.ComponentMessagePackIgnore]
    public class PointCloudMessage
    {
        /// <summary>Timestamp of the point cloud.</summary>
        [JsonProperty("timestamp")] public FoxgloveTime Timestamp { get; set; }
        /// <summary>Frame of reference.</summary>
        [JsonProperty("frame_id")] public string FrameId { get; set; }
        /// <summary>Point cloud origin relative to the frame.</summary>
        [JsonProperty("pose")] public FoxglovePose Pose { get; set; }
        /// <summary>Number of bytes per point.</summary>
        [JsonProperty("point_stride")] public uint PointStride { get; set; }
        /// <summary>Fields packed into each point.</summary>
        [JsonProperty("fields")] public List<PackedElementFieldMessage> Fields { get; set; } = new List<PackedElementFieldMessage>();
        /// <summary>Base64-encoded packed point bytes.</summary>
        [JsonProperty("data")] public string Data { get; set; }
    }

    /// <summary>foxglove.LaserScan JSON message.</summary>
    [Terun.Foxglove.Protocol.FoxgloveSchema("foxglove.LaserScan")]
    public class LaserScanMessage
    {
        /// <summary>Timestamp of the scan.</summary>
        [JsonProperty("timestamp")] public FoxgloveTime Timestamp { get; set; }
        /// <summary>Frame of reference.</summary>
        [JsonProperty("frame_id")] public string FrameId { get; set; }
        /// <summary>Scan origin relative to the frame.</summary>
        [JsonProperty("pose")] public FoxglovePose Pose { get; set; }
        /// <summary>Bearing of the first point, in radians.</summary>
        [JsonProperty("start_angle")] public double StartAngle { get; set; }
        /// <summary>Bearing of the last point, in radians.</summary>
        [JsonProperty("end_angle")] public double EndAngle { get; set; }
        /// <summary>Range values in meters.</summary>
        [JsonProperty("ranges")] public List<double> Ranges { get; set; } = new List<double>();
        /// <summary>Optional intensity values.</summary>
        [JsonProperty("intensities")] public List<double> Intensities { get; set; } = new List<double>();
    }

    /// <summary>foxglove.CameraCalibration JSON message.</summary>
    [Terun.Foxglove.Protocol.FoxgloveSchema("foxglove.CameraCalibration")]
    public class CameraCalibrationMessage
    {
        /// <summary>Timestamp of calibration data.</summary>
        [JsonProperty("timestamp")] public FoxgloveTime Timestamp { get; set; }
        /// <summary>Camera optical frame.</summary>
        [JsonProperty("frame_id")] public string FrameId { get; set; }
        /// <summary>Image width in pixels.</summary>
        [JsonProperty("width")] public uint Width { get; set; }
        /// <summary>Image height in pixels.</summary>
        [JsonProperty("height")] public uint Height { get; set; }
        /// <summary>Distortion model name.</summary>
        [JsonProperty("distortion_model")] public string DistortionModel { get; set; }
        /// <summary>Distortion coefficients.</summary>
        [JsonProperty("D")] public List<double> D { get; set; } = new List<double>();
        /// <summary>3x3 intrinsic camera matrix.</summary>
        [JsonProperty("K")] public List<double> K { get; set; } = new List<double>();
        /// <summary>3x3 rectification matrix.</summary>
        [JsonProperty("R")] public List<double> R { get; set; } = new List<double>();
        /// <summary>3x4 projection matrix.</summary>
        [JsonProperty("P")] public List<double> P { get; set; } = new List<double>();
    }
}
