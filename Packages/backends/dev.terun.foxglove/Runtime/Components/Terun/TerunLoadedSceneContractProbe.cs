// Copyright (c) 2026 Jianbin Liu and Unity2Foxglove contributors.
// SPDX-License-Identifier: Apache-2.0
//
// Module: Runtime/Components/Terun
// Purpose: Scene-scoped neutral transport declaration evidence.

using System;
using System.Collections.Generic;
using System.Threading;

namespace Terun.Core
{
    public readonly struct TerunLoadedSceneContractDescriptor
    {
        public TerunLoadedSceneContractDescriptor(
            string declaringType,
            IReadOnlyList<string> publishTransportIds,
            string subscribeTransportId)
        {
            DeclaringType = declaringType ?? string.Empty;
            PublishTransportIds = publishTransportIds;
            SubscribeTransportId = subscribeTransportId;
        }

        public string DeclaringType { get; }
        public IReadOnlyList<string> PublishTransportIds { get; }
        public string SubscribeTransportId { get; }
    }

    /// <summary>
    /// Immutable scene-scoped transport evidence. Project-wide generated
    /// metadata is deliberately excluded so unrelated scripts and samples
    /// cannot expose Provider controls for the scene being edited.
    /// </summary>
    public sealed class TerunLoadedSceneContractSnapshot
    {
        private readonly HashSet<string> _declaringTypes;
        private readonly HashSet<string> _publishTransportIds;
        private readonly HashSet<string> _subscribeTransportIds;

        internal TerunLoadedSceneContractSnapshot(
            HashSet<string> declaringTypes,
            HashSet<string> publishTransportIds,
            HashSet<string> subscribeTransportIds)
        {
            _declaringTypes = declaringTypes
                              ?? new HashSet<string>(StringComparer.Ordinal);
            _publishTransportIds = publishTransportIds
                                   ?? new HashSet<string>(StringComparer.Ordinal);
            _subscribeTransportIds = subscribeTransportIds
                                     ?? new HashSet<string>(StringComparer.Ordinal);
        }

        public bool ContainsDeclaringType(string declaringType)
            => !string.IsNullOrEmpty(declaringType)
               && _declaringTypes.Contains(declaringType);

        public bool HasExplicitPublishTransport(string transportId)
            => !string.IsNullOrWhiteSpace(transportId)
               && _publishTransportIds.Contains(transportId.Trim());

        internal IEnumerable<string> ExplicitPublishTransportIds =>
            _publishTransportIds;

        public bool HasExplicitSubscribeTransport(string transportId)
            => !string.IsNullOrWhiteSpace(transportId)
               && _subscribeTransportIds.Contains(transportId.Trim());
    }

    public static class TerunLoadedSceneContractProbe
    {
        private static Func<TerunLoadedSceneContractSnapshot> _sceneCaptureProvider;

        /// <summary>Registers the host-specific loaded-scene contract scanner.</summary>
        public static void RegisterSceneCaptureProvider(
            Func<TerunLoadedSceneContractSnapshot> provider)
            => Volatile.Write(ref _sceneCaptureProvider, provider);

        public static TerunLoadedSceneContractSnapshot InspectContracts(
            IEnumerable<TerunLoadedSceneContractDescriptor> contracts)
        {
            var declaringTypes = NewSet();
            var publishIds = NewSet();
            var subscribeIds = NewSet();
            if (contracts != null)
            {
                foreach (var contract in contracts)
                {
                    Add(declaringTypes, contract.DeclaringType);
                    AddRange(publishIds, contract.PublishTransportIds);
                    Add(subscribeIds, contract.SubscribeTransportId);
                }
            }

            return new TerunLoadedSceneContractSnapshot(
                declaringTypes,
                publishIds,
                subscribeIds);
        }

        /// <summary>Captures explicit Terun transport declarations from active objects in loaded scenes.</summary>
        public static TerunLoadedSceneContractSnapshot CaptureLoadedScenes()
        {
            var provider = Volatile.Read(ref _sceneCaptureProvider);
            return provider?.Invoke()
                   ?? new TerunLoadedSceneContractSnapshot(null, null, null);
        }

        private static HashSet<string> NewSet()
            => new HashSet<string>(StringComparer.Ordinal);

        private static void Add(ISet<string> destination, string value)
        {
            if (!string.IsNullOrWhiteSpace(value))
                destination.Add(value.Trim());
        }

        private static void AddRange(
            ISet<string> destination,
            IEnumerable<string> values)
        {
            if (values == null)
                return;
            foreach (var value in values)
                Add(destination, value);
        }
    }
}
