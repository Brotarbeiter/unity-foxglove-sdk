// Copyright (c) 2026 Jianbin Liu and Unity2Foxglove contributors.
// SPDX-License-Identifier: Apache-2.0
//
// Module: Runtime/Components/Terun
// Purpose: Foxglove WebSocket publish transport selection and encoding resolution.

using System;
using Terun;
using Terun.Foxglove;
using Terun.Foxglove.Unity;
using UnityEngine;

namespace Terun.Core.Unity
{
    public sealed partial class FoxgloveLogHub : MonoBehaviour
    {
        private static bool SelectsWebSocket(
            FoxgloveManager manager,
            FoxgloveLogTopicInfo info)
        {
            var ids = info.PublishTransportIds;
            if (ids != null)
            {
                for (var index = 0; index < ids.Count; index++)
                {
                    if (string.Equals(
                            ids[index],
                            FoxgloveWebSocketTransport.Id,
                            StringComparison.Ordinal))
                    {
                        return true;
                    }
                }

                return false;
            }

            if (manager == null)
                return false;

            var active = manager.ActiveTerunPublishSessionPolicy;
            var inherited = active != null && active.SessionActive
                ? active.PublishTransportIds
                : manager.ConfiguredTerunPublishTransportIds;
            for (var index = 0; index < inherited.Count; index++)
            {
                if (inherited[index] == FoxgloveWebSocketTransport.TransportId)
                    return true;
            }

            return false;
        }

        private static TerunEncoding ResolveWebSocketEncoding(
            FoxgloveManager manager,
            FoxgloveLogTopicInfo info)
        {
            if (info.HasExplicitEncoding)
            {
                return TerunEncodingResolver.ValidateProfileDefault(
                    info.DeclaredEncoding);
            }

            return manager != null
                ? manager.ActiveTerunPublishEncoding
                : TerunEncoding.Protobuf;
        }
    }
}
