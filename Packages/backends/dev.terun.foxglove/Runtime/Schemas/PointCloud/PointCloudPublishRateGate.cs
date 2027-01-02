// Copyright (c) 2026 Jianbin Liu and Unity2Foxglove contributors.
// SPDX-License-Identifier: Apache-2.0
//
// Module: Runtime/Schemas/PointCloud
// Purpose: Publish rate gate used by FoxglovePointCloudPublisher Draco output.

using System;

namespace Terun.Core
{
    internal static class PointCloudPublishRateGate
    {
        internal static bool ShouldPublish(ref ulong lastPublishUnixNs, ulong timestampNs, ulong intervalNs)
        {
            if (intervalNs == 0UL)
                throw new ArgumentOutOfRangeException(nameof(intervalNs));

            if (lastPublishUnixNs != 0UL
                && timestampNs >= lastPublishUnixNs
                && timestampNs - lastPublishUnixNs < intervalNs)
            {
                return false;
            }

            lastPublishUnixNs = timestampNs;
            return true;
        }
    }
}
