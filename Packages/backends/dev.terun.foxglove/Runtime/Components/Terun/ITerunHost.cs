// Copyright (c) 2026 Jianbin Liu and Unity2Foxglove contributors.
// SPDX-License-Identifier: Apache-2.0
//
// Module: Runtime/Components/Terun
// Purpose: Engine-independent Terun host contract implemented by FoxgloveManager, RerunManager, and headless hosts.

using System;

namespace Terun.Core
{
    /// <summary>
    /// Engine-independent runtime host contract exposing neutral Terun transport
    /// provider registration, publish/subscription session policies, replay
    /// suppression, and host clock state.
    /// </summary>
    public interface ITerunHost
    {
        /// <summary>
        /// Registers one neutral transport provider with this host for subsequent sessions.
        /// </summary>
        TerunTransportRegistrationResult RegisterTerunTransportProvider(
            ITerunTransportProvider provider);

        /// <summary>
        /// Idempotently removes one neutral transport provider from subsequent sessions.
        /// </summary>
        bool UnregisterTerunTransportProvider(
            ITerunTransportProvider provider);

        /// <summary>
        /// Frozen neutral transport session snapshot for the active host lifetime, or null when inactive.
        /// </summary>
        TerunTransportSessionSnapshot ActiveTerunTransportSession { get; }

        /// <summary>
        /// Current immutable publish-session policy snapshot.
        /// </summary>
        TerunPublishSessionPolicy ActiveTerunPublishSessionPolicy { get; }

        /// <summary>
        /// Raised after <see cref="ActiveTerunPublishSessionPolicy"/> transitions between active and inactive states.
        /// </summary>
        event Action<TerunPublishSessionPolicy> TerunPublishSessionChanged;

        /// <summary>
        /// Current immutable subscription-session policy snapshot.
        /// </summary>
        TerunSubscriptionSessionPolicy ActiveTerunSubscriptionSessionPolicy { get; }

        /// <summary>
        /// Raised after <see cref="ActiveTerunSubscriptionSessionPolicy"/> transitions between enabled and disabled states.
        /// </summary>
        event Action<TerunSubscriptionSessionPolicy> TerunSubscriptionSessionChanged;

        /// <summary>
        /// True while replay mode suppresses live publishing across all outputs.
        /// </summary>
        bool SuppressLivePublishersForReplay { get; }

        /// <summary>
        /// True while timestamps and publish schedules follow engine game time instead of wall/system time.
        /// </summary>
        bool FollowsGameTime { get; }

        /// <summary>
        /// Current nanosecond timestamp on the host's active clock.
        /// </summary>
        ulong NowNs { get; }
    }
}
