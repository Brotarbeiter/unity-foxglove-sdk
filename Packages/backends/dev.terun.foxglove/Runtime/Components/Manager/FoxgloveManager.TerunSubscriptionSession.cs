// Copyright (c) 2026 Jianbin Liu and Unity2Foxglove contributors.
// SPDX-License-Identifier: Apache-2.0
//
// Module: Runtime/Components/Manager
// Purpose: Owns the Terun subscription session independently of server output via TerunTransportSessionController.

using System;
using Terun.Core;

namespace Terun.Foxglove.Unity
{
    public partial class FoxgloveManager
    {
        /// <summary>Current immutable subscription-session snapshot.</summary>
        public TerunSubscriptionSessionPolicy ActiveTerunSubscriptionSessionPolicy =>
            _terunSessionController.ActiveSubscriptionSessionPolicy;

        /// <summary>
        /// Raised when subscriptions begin or end. Optional providers can use
        /// the session generation to reject stale callbacks and diagnostics.
        /// Callbacks run on the Unity main thread after the current snapshot has been updated.
        /// Late subscribers must read ActiveTerunSubscriptionSessionPolicy immediately after attaching.
        /// </summary>
        public event Action<TerunSubscriptionSessionPolicy> TerunSubscriptionSessionChanged
        {
            add => _terunSessionController.SubscriptionSessionChanged += value;
            remove => _terunSessionController.SubscriptionSessionChanged -= value;
        }

        internal void BeginTerunSubscriptionSessionIfNeeded()
        {
            _terunSessionController.BeginSubscriptionSessionIfNeeded(
                _enableTerunInbound,
                DefaultTerunSubscribeTransportId,
                DefaultTerunSubscriptionEncoding,
                TerunDeliveryPolicy.ProviderDefault,
                ConfiguredTerunSubscriptionMaxMessagesPerSecondPerTopic,
                ConfiguredTerunDefaultSubscribeRateHz,
                TerunSubscriptionMaxPayloadBytes);
        }

        internal void EndTerunSubscriptionSession()
        {
            _terunSessionController.EndSubscriptionSession();
        }

        private void SyncTerunSubscriptionSession()
        {
            if (ActiveTerunTransportSession == null
                && !BeginTerunTransportSessionIfNeeded())
            {
                EndTerunSubscriptionSession();
                return;
            }

            BeginTerunPublishSessionIfNeeded();
            if (_enableTerunInbound)
                BeginTerunSubscriptionSessionIfNeeded();
            else
                EndTerunSubscriptionSession();
        }
    }
}
