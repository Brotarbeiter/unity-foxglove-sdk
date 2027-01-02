// Copyright (c) 2026 Jianbin Liu and Unity2Foxglove contributors.
// SPDX-License-Identifier: Apache-2.0
//
// Module: Runtime/Components/Manager
// Purpose: Directional Provider-neutral Terun publish policy delegated to TerunTransportSessionController.

using System;
using UnityEngine;
using Terun.Core;

namespace Terun.Foxglove.Unity
{
    public partial class FoxgloveManager
    {
        [SerializeField]
        private TerunEncoding _defaultTerunPublishEncoding =
            TerunEncoding.Protobuf;

        public TerunPublishSessionPolicy
            ActiveTerunPublishSessionPolicy =>
                _terunSessionController.ActivePublishSessionPolicy;

        public event Action<TerunPublishSessionPolicy>
            TerunPublishSessionChanged
        {
            add => _terunSessionController.PublishSessionChanged += value;
            remove => _terunSessionController.PublishSessionChanged -= value;
        }

        public TerunEncoding DefaultTerunPublishEncoding
        {
            get => _defaultTerunPublishEncoding
                   == (TerunEncoding)0
                ? TerunEncoding.Protobuf
                : TerunEncodingResolver
                    .ValidateProfileDefault(
                        _defaultTerunPublishEncoding);
            set => _defaultTerunPublishEncoding =
                TerunEncodingResolver
                    .ValidateProfileDefault(value);
        }

        public TerunEncoding ActiveTerunPublishEncoding =>
            ActiveTerunPublishSessionPolicy.SessionActive
                ? ActiveTerunPublishSessionPolicy
                    .WebSocketEncoding
                : DefaultTerunPublishEncoding;

        public float ActiveTerunDefaultPublishRateHz =>
            ActiveTerunPublishSessionPolicy.SessionActive
                ? ActiveTerunPublishSessionPolicy
                    .DefaultPublishRateHz
                : DefaultPublishRateHz;

        internal void BeginTerunPublishSessionIfNeeded()
        {
            _terunSessionController.BeginPublishSessionIfNeeded(
                ConfiguredTerunPublishTransportIds,
                DefaultTerunPublishEncoding,
                DefaultPublishRateHz,
                TerunDeliveryPolicy.ProviderDefault);
        }

        internal void EndTerunPublishSession()
        {
            _terunSessionController.EndPublishSession(endTransportSession: true);
        }
    }
}
