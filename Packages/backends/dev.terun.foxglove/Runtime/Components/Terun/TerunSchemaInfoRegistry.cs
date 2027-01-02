// Copyright (c) 2026 Jianbin Liu and Unity2Foxglove contributors.
// SPDX-License-Identifier: Apache-2.0
//
// Module: Runtime/Components/Terun
// Purpose: Runtime registry for generated Terun schema metadata.

using System;
using System.Collections.Generic;
using System.Linq;
using Terun;

namespace Terun.Core
{
    /// <summary>Holds the generated Terun manifest snapshot for runtime evidence consumers.</summary>
    public static class TerunSchemaInfoRegistry
    {
        private static readonly object Sync = new();
        private static TerunSchemaManifestInfo _current;
        private static bool _hasConflict;
        private static string _conflictMessage = string.Empty;
        private static string _conflictingHash = string.Empty;

        /// <summary>Raised after generated schema registry state is reset.</summary>
        public static event Action StateReset;

        public static bool HasGeneratedSchemaInfo { get { lock (Sync) return _current != null; } }
        public static bool HasConflict { get { lock (Sync) return _hasConflict; } }
        public static string ConflictMessage { get { lock (Sync) return _conflictMessage; } }
        public static string ConflictingHash { get { lock (Sync) return _conflictingHash; } }
        public static TerunSchemaManifestInfo Current { get { lock (Sync) return _current; } }

        /// <summary>Builds Inspector-friendly effective topic contracts from generated metadata.</summary>
        public static IReadOnlyList<TerunTopicSummary> GetTopicSummaries(TerunEncoding managerDefault)
            => GetTopicSummaries(managerDefault, managerDefault);

        /// <summary>
        /// Builds Inspector-friendly effective topic contracts from generated metadata using
        /// independent defaults for Unity output and client subscriptions.
        /// </summary>
        public static IReadOnlyList<TerunTopicSummary> GetTopicSummaries(
            TerunEncoding publishDefault,
            TerunEncoding subscriptionDefault)
        {
            publishDefault = TerunEncodingResolver.ValidateProfileDefault(publishDefault);
            subscriptionDefault = TerunEncodingResolver.ValidateProfileDefault(subscriptionDefault);
            lock (Sync)
            {
                if (_current == null)
                    return Array.Empty<TerunTopicSummary>();

                var summaries = new List<TerunTopicSummary>();
                foreach (var type in _current.Types)
                {
                    if (type == null)
                        continue;

                    foreach (var group in type.Contracts
                                 .Where(contract => contract != null
                                                    && IsWebSocketEncoding(contract.Encoding))
                                 .GroupBy(contract => contract.Topic, StringComparer.Ordinal))
                    {
                        var contracts = group.ToList();
                        var publishContracts = contracts
                            .Where(contract => FlowSupports(contract.Flow, TerunFlow.Publish))
                            .ToList();
                        if (publishContracts.Count > 0)
                        {
                            AppendDirectionalSummary(
                                summaries,
                                type.DeclaringType,
                                publishContracts,
                                ResolveDeclaredEncoding(publishContracts),
                                TerunFlow.Publish,
                                publishDefault);
                        }

                        var subscribeContracts = contracts
                            .Where(contract => FlowSupports(contract.Flow, TerunFlow.Subscribe))
                            .ToList();
                        if (subscribeContracts.Count > 0)
                        {
                            AppendDirectionalSummary(
                                summaries,
                                type.DeclaringType,
                                subscribeContracts,
                                ResolveDeclaredEncoding(subscribeContracts),
                                TerunFlow.Subscribe,
                                subscriptionDefault);
                        }
                    }
                }

                return summaries
                    .OrderBy(summary => summary.Topic, StringComparer.Ordinal)
                    .ThenBy(summary => summary.DeclaringType, StringComparer.Ordinal)
                    .ThenBy(summary => summary.Direction, StringComparer.Ordinal)
                    .ToArray();
            }
        }

        /// <summary>
        /// Resolves the generated contract selected by one active MessagePack
        /// session direction. This is a registration gate, not a display-only
        /// summary lookup: absent, ambiguous, or unavailable metadata fails
        /// closed before a codec or route can be registered.
        /// </summary>
        internal static bool TryResolveSessionContract(
            string declaringType,
            string topic,
            TerunFlow direction,
            TerunEncoding selectedEncoding,
            out TerunSchemaContractInfo contract,
            out string diagnostic)
            => TryResolveSessionContract(
                string.IsNullOrEmpty(declaringType)
                    ? new HashSet<string>(StringComparer.Ordinal)
                    : new HashSet<string>(
                        new[] { NormalizeDeclaringType(declaringType) },
                        StringComparer.Ordinal),
                topic,
                direction,
                selectedEncoding,
                out contract,
                out diagnostic);

        internal static bool TryResolveSessionContract(
            Type runtimeType,
            string topic,
            TerunFlow direction,
            TerunEncoding selectedEncoding,
            out TerunSchemaContractInfo contract,
            out string diagnostic)
            => TryResolveSessionContract(
                RuntimeDeclaringTypes(runtimeType),
                topic,
                direction,
                selectedEncoding,
                out contract,
                out diagnostic);

        private static bool TryResolveSessionContract(
            ISet<string> declaringTypes,
            string topic,
            TerunFlow direction,
            TerunEncoding selectedEncoding,
            out TerunSchemaContractInfo contract,
            out string diagnostic)
        {
            contract = null;
            diagnostic = string.Empty;
            if (selectedEncoding != TerunEncoding.MessagePack)
                return true;

            var protocolEncoding = TerunEncodingResolver.ToProtocolEncoding(selectedEncoding);
            lock (Sync)
            {
                if (_current == null)
                {
                    diagnostic = MissingSessionContractDiagnostic(
                        direction,
                        topic,
                        "no generated schema metadata is registered");
                    return false;
                }

                var matches = new List<TerunSchemaContractInfo>();
                foreach (var type in _current.Types)
                {
                    if (type == null)
                        continue;
                    if (declaringTypes.Count > 0
                        && !declaringTypes.Contains(
                            NormalizeDeclaringType(type.DeclaringType)))
                    {
                        continue;
                    }

                    foreach (var candidate in type.Contracts)
                    {
                        if (candidate == null
                            || !string.Equals(candidate.Topic, topic, StringComparison.Ordinal)
                            || !string.Equals(candidate.Encoding, protocolEncoding, StringComparison.Ordinal)
                            || !FlowSupports(candidate.Flow, direction))
                        {
                            continue;
                        }

                        matches.Add(candidate);
                    }
                }

                if (matches.Count != 1)
                {
                    var reason = matches.Count == 0
                        ? "the selected encoding variant is absent from generated contract metadata"
                        : "generated contract metadata is ambiguous for the selected topic and direction";
                    diagnostic = MissingSessionContractDiagnostic(direction, topic, reason);
                    return false;
                }

                contract = matches[0];
                var available = direction == TerunFlow.Subscribe
                    ? contract.SubscribeAvailable
                    : contract.PublishAvailable;
                if (available)
                    return true;

                var directionalDiagnosticId = direction == TerunFlow.Subscribe
                    ? contract.SubscribeUnavailableDiagnosticId
                    : contract.PublishUnavailableDiagnosticId;
                var directionalReason = direction == TerunFlow.Subscribe
                    ? contract.SubscribeUnavailableReason
                    : contract.PublishUnavailableReason;
                var diagnosticId = string.IsNullOrWhiteSpace(directionalDiagnosticId)
                    ? direction == TerunFlow.Subscribe ? "TERUN618" : "TERUN619"
                    : directionalDiagnosticId;
                var reasonText = string.IsNullOrWhiteSpace(directionalReason)
                    ? "the generated MessagePack contract is unavailable for this direction"
                    : directionalReason;
                diagnostic = diagnosticId
                             + ": MessagePack "
                             + DirectionName(direction)
                             + " session for topic '"
                             + (topic ?? string.Empty)
                             + "' is unavailable: "
                             + reasonText
                             + ".";
                contract = null;
                return false;
            }
        }

        private static TerunEncoding ResolveDeclaredEncoding(
            IReadOnlyList<TerunSchemaContractInfo> contracts)
        {
            var concrete = contracts
                .Where(contract => contract != null)
                .Select(contract => TerunEncodingResolver.FromProtocolEncoding(contract.Encoding))
                .Distinct()
                .ToArray();
            return concrete.Length == 1 ? concrete[0] : (TerunEncoding)0;
        }

        private static HashSet<string> RuntimeDeclaringTypes(Type runtimeType)
        {
            var declaringTypes = new HashSet<string>(StringComparer.Ordinal);
            for (var current = runtimeType;
                 current != null && current != typeof(object);
                 current = current.BaseType)
            {
                declaringTypes.Add(NormalizeDeclaringType(current.FullName));
            }
            return declaringTypes;
        }

        private static bool IsWebSocketEncoding(string encoding)
            => string.Equals(encoding, "json", StringComparison.Ordinal)
               || string.Equals(encoding, "protobuf", StringComparison.Ordinal)
               || string.Equals(encoding, "msgpack", StringComparison.Ordinal);

        private static void AppendDirectionalSummary(
            ICollection<TerunTopicSummary> summaries,
            string declaringType,
            IReadOnlyList<TerunSchemaContractInfo> contracts,
            TerunEncoding declared,
            TerunFlow direction,
            TerunEncoding profileDefault)
        {
            var effective = TerunEncodingResolver.Resolve(declared, profileDefault);
            var protocolEncoding = TerunEncodingResolver.ToProtocolEncoding(effective);
            var contract = contracts.FirstOrDefault(candidate =>
                string.Equals(candidate.Encoding, protocolEncoding, StringComparison.Ordinal));
            var directionName = direction == TerunFlow.Publish ? "Publish" : "Subscribe";
            if (contract == null)
            {
                var first = contracts[0];
                summaries.Add(new TerunTopicSummary(
                    declaringType,
                    first.Topic,
                    directionName,
                    declared,
                    effective,
                    string.Empty,
                    first.LogicalSchemaName,
                    available: false,
                    unavailableDiagnosticId: "TERUN616",
                    unavailableReason: "The selected encoding variant is absent from generated contract metadata."));
                return;
            }

            var available = direction == TerunFlow.Publish
                ? contract.PublishAvailable
                : contract.SubscribeAvailable;
            var unavailableDiagnosticId = direction == TerunFlow.Publish
                ? contract.PublishUnavailableDiagnosticId
                : contract.SubscribeUnavailableDiagnosticId;
            var unavailableReason = direction == TerunFlow.Publish
                ? contract.PublishUnavailableReason
                : contract.SubscribeUnavailableReason;
            summaries.Add(new TerunTopicSummary(
                declaringType,
                contract.Topic,
                directionName,
                declared,
                effective,
                contract.WireSchemaName,
                contract.LogicalSchemaName,
                available,
                unavailableDiagnosticId,
                unavailableReason));
        }

        public static void RegisterGenerated(TerunSchemaManifestInfo manifest)
        {
            if (manifest == null)
                throw new ArgumentNullException(nameof(manifest));

            lock (Sync)
            {
                if (_current == null)
                {
                    _current = manifest;
                    return;
                }

                if (string.Equals(_current.GlobalManifestHash, manifest.GlobalManifestHash, StringComparison.Ordinal))
                    return;

                _hasConflict = true;
                _conflictingHash = manifest.GlobalManifestHash ?? string.Empty;
                _conflictMessage =
                    "A generated Terun schema info snapshot with a different manifest hash attempted to register. " +
                    "The first snapshot remains active.";
            }
        }

        private static bool FlowSupports(string flow, TerunFlow direction)
        {
            if (direction == TerunFlow.Publish)
            {
                return string.Equals(flow, "Publish", StringComparison.Ordinal)
                       || string.Equals(flow, "PublishAndSubscribe", StringComparison.Ordinal);
            }

            if (direction == TerunFlow.Subscribe)
            {
                return string.Equals(flow, "Subscribe", StringComparison.Ordinal)
                       || string.Equals(flow, "PublishAndSubscribe", StringComparison.Ordinal);
            }

            return false;
        }

        private static string NormalizeDeclaringType(string declaringType)
            => (declaringType ?? string.Empty).Replace('+', '.');

        private static string DirectionName(TerunFlow direction)
            => direction == TerunFlow.Subscribe ? "Subscribe" : "Publish";

        private static string MissingSessionContractDiagnostic(
            TerunFlow direction,
            string topic,
            string reason)
            => "TERUN616: MessagePack "
               + DirectionName(direction)
               + " session for topic '"
               + (topic ?? string.Empty)
               + "' cannot start because "
               + reason
               + ".";

        /// <summary>Clears generated registry state for validation tests.</summary>
        internal static void ClearForTests()
        {
            ResetState();
        }

        internal static void ResetState()
        {
            Action resetHandlers;
            lock (Sync)
            {
                _current = null;
                _hasConflict = false;
                _conflictMessage = string.Empty;
                _conflictingHash = string.Empty;
                resetHandlers = StateReset;
            }

            resetHandlers?.Invoke();
        }
    }
}
