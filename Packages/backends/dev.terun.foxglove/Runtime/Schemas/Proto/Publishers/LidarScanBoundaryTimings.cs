// Copyright (c) 2026 Jianbin Liu and Unity2Foxglove contributors.
// SPDX-License-Identifier: Apache-2.0
//
// Module: Runtime/Schemas/Proto/Publishers
// Purpose: LiDAR scan-boundary timing contract shared across sensors and point-cloud publishers.

using Stopwatch = System.Diagnostics.Stopwatch;

namespace Terun.Core
{
    internal delegate void LidarScanBoundaryHandler(ref LidarScanBoundaryTimings timings);

    /// <summary>Sub-stage timing buckets captured inside a scan-boundary callback.</summary>
    internal struct LidarScanBoundaryTimings
    {
        public LidarScanBoundaryTimings(bool enabled)
        {
            Enabled = enabled;
            PublishActiveScanMs = 0d;
            MotionRequestMs = 0d;
            EnqueueMs = 0d;
            StartNewScanMs = 0d;
        }

        public bool Enabled { get; }
        public double PublishActiveScanMs;
        public double MotionRequestMs;
        public double EnqueueMs;
        public double StartNewScanMs;

        public long Start()
            => Enabled ? Stopwatch.GetTimestamp() : 0L;

        public double ElapsedMs(long startTicks)
            => startTicks == 0L
                ? 0d
                : (Stopwatch.GetTimestamp() - startTicks) * 1000d / Stopwatch.Frequency;
    }
}
