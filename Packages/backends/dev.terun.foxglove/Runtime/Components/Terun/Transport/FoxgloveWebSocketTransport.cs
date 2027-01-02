// Copyright (c) 2026 Jianbin Liu and Unity2Foxglove contributors.
// SPDX-License-Identifier: Apache-2.0
//
// Module: Runtime/Components/Terun/Transport
// Purpose: SDK-owned built-in Foxglove WebSocket transport identity.

using Terun.Core;

namespace Terun.Foxglove
{
    /// <summary>The SDK-owned built-in Foxglove WebSocket transport identity.</summary>
    public static class FoxgloveWebSocketTransport
    {
        public const string Id = "foxglove.websocket";
        public static readonly TerunTransportId TransportId = new TerunTransportId(Id);

        /// <summary>
        /// Registers Foxglove WebSocket as a default publish/subscribe transport
        /// supporting Terun wire encodings in the target (or shared) registry.
        /// </summary>
        public static void RegisterDefault(TerunDefaultTransportRegistry registry = null)
        {
            (registry ?? TerunDefaultTransportRegistry.Shared).Register(
                TransportId,
                TerunTransportCapabilities.Publish | TerunTransportCapabilities.Subscribe,
                supportsTerunEncoding: true);
        }

        internal static bool SelectsFoxglove(TerunTransportSessionSnapshot snapshot)
            => TerunOrdinaryTransportFanout.SelectsTransport(snapshot, TransportId);
    }
}
