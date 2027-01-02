// Copyright (c) 2026 Jianbin Liu and Unity2Foxglove contributors.
// SPDX-License-Identifier: Apache-2.0
//
// Module: Runtime/Components/Terun
// Purpose: Registers generated Terun JSON and Protobuf schemas into a Foxglove ISchemaRegistry.

using System;
using System.Collections.Generic;
using System.Linq;
using Terun;
using Terun.Core;
using Terun.Foxglove.Schemas;

namespace Terun.Foxglove
{
    /// <summary>Publishes generated Terun schema metadata into a Foxglove runtime schema registry.</summary>
    public static class FoxgloveGeneratedSchemaRegistry
    {
        private static readonly object Sync = new();
        private static readonly Dictionary<string, string> GeneratedSchemaCache =
            new Dictionary<string, string>(StringComparer.Ordinal);

        static FoxgloveGeneratedSchemaRegistry()
        {
            TerunSchemaInfoRegistry.StateReset += ClearState;
        }

        /// <summary>Raised when a generated Terun schema fails preparation or registration.</summary>
        public static event Action<string, Exception> GeneratedSchemaRegistrationFailed;

        /// <summary>Registers generated Terun JSON and Protobuf schemas into a runtime schema registry.</summary>
        public static void RegisterGeneratedSchemas(ISchemaRegistry registry)
        {
            if (registry == null)
                throw new ArgumentNullException(nameof(registry));

            var current = TerunSchemaInfoRegistry.Current;
            if (current == null)
                return;

            var candidates = new List<GeneratedSchemaRegistrationCandidate>();
            var blockedKeys = new HashSet<GeneratedSchemaRegistrationKey>();
            foreach (var type in current.Types)
            {
                if (type == null)
                    continue;

                foreach (var contract in type.Contracts)
                {
                    if (contract == null
                        || string.IsNullOrWhiteSpace(contract.SchemaName)
                        || !FlowSupportsPublish(contract.Flow))
                    {
                        continue;
                    }

                    if (!TryGetGeneratedSchemaRegistrationKey(
                            contract,
                            out var registrationKey))
                    {
                        continue;
                    }

                    try
                    {
                        SchemaEntry entry;
                        if (string.Equals(contract.Encoding, "json", StringComparison.Ordinal))
                        {
                            entry = new SchemaEntry
                            {
                                Name = registrationKey.Name,
                                Encoding = registrationKey.Encoding,
                                Content = GetOrBuildGeneratedSchema(contract)
                            };
                        }
                        else
                        {
                            entry = new SchemaEntry
                            {
                                Name = registrationKey.Name,
                                Encoding = registrationKey.Encoding,
                                Content = Convert.ToBase64String(contract.ProtobufDescriptorSet),
                                RawContent = contract.ProtobufDescriptorSet
                            };
                        }

                        candidates.Add(new GeneratedSchemaRegistrationCandidate(
                            contract,
                            entry,
                            registrationKey));
                    }
                    catch (Exception ex) when (IsRecoverableSchemaException(ex))
                    {
                        blockedKeys.Add(registrationKey);
                        ReportGeneratedSchemaRegistrationFailure(
                            "Failed to prepare generated Terun " + (contract.Encoding ?? string.Empty) + " schema for topic '"
                            + (contract.Topic ?? string.Empty)
                            + "' and schema '"
                            + (contract.SchemaName ?? string.Empty)
                            + "': "
                            + ex.Message,
                            ex);
                    }
                }
            }

            foreach (var group in candidates.GroupBy(
                         candidate => candidate.RegistrationKey))
            {
                var registrations = group.ToList();
                var first = registrations[0];
                if (blockedKeys.Contains(group.Key))
                    continue;

                if (registrations.Skip(1).Any(candidate =>
                        !SchemaEntriesEqual(first.Entry, candidate.Entry)))
                {
                    var message =
                        "Refused conflicting generated Terun publish schemas for schema '"
                        + first.Entry.Name
                        + "' and schema encoding '"
                        + first.Entry.Encoding
                        + "'. No entry for this key was registered.";
                    ReportGeneratedSchemaRegistrationFailure(
                        message,
                        new InvalidOperationException(message));
                    continue;
                }

                try
                {
                    registry.Register(first.Entry);
                }
                catch (Exception ex) when (IsRecoverableSchemaException(ex))
                {
                    ReportGeneratedSchemaRegistrationFailure(
                        "Failed to register generated Terun "
                        + (first.Contract.Encoding ?? string.Empty)
                        + " schema for topic '"
                        + (first.Contract.Topic ?? string.Empty)
                        + "' and schema '"
                        + (first.Contract.SchemaName ?? string.Empty)
                        + "': "
                        + ex.Message,
                        ex);
                }
            }
        }

        internal static void ClearState()
        {
            lock (Sync)
            {
                GeneratedSchemaCache.Clear();
                GeneratedSchemaRegistrationFailed = null;
            }
        }

        private static bool SchemaEntriesEqual(SchemaEntry left, SchemaEntry right)
            => string.Equals(left.Name, right.Name, StringComparison.Ordinal)
               && string.Equals(left.Encoding, right.Encoding, StringComparison.Ordinal)
               && string.Equals(left.Content, right.Content, StringComparison.Ordinal)
               && (left.RawContent ?? Array.Empty<byte>())
               .SequenceEqual(right.RawContent ?? Array.Empty<byte>());

        private static void ReportGeneratedSchemaRegistrationFailure(
            string message,
            Exception error)
        {
            var handlers = GeneratedSchemaRegistrationFailed;
            if (handlers != null)
            {
                foreach (var subscriber in handlers.GetInvocationList())
                {
                    try
                    {
                        ((Action<string, Exception>)subscriber)(message, error);
                    }
                    catch (Exception observerException)
                        when (TerunExceptionPolicy.IsRecoverable(observerException))
                    {
#if UNITY_5_3_OR_NEWER
                        UnityEngine.Debug.LogException(observerException);
#else
                        Console.Error.WriteLine(
                            "[Terun] Generated schema observer failed: "
                            + observerException);
#endif
                    }
                }
            }
#if UNITY_5_3_OR_NEWER
            UnityEngine.Debug.LogWarning("[Terun] " + message);
#else
            Console.Error.WriteLine("[Terun] " + message);
#endif
        }

        private static bool IsRecoverableSchemaException(Exception ex)
        {
            return !(ex is OutOfMemoryException)
                   && !(ex is StackOverflowException)
                   && !(ex is AccessViolationException)
                   && !(ex is AppDomainUnloadedException);
        }

        private static bool TryGetGeneratedSchemaRegistrationKey(
            TerunSchemaContractInfo contract,
            out GeneratedSchemaRegistrationKey key)
        {
            key = default;
            if (string.Equals(contract.Encoding, "json", StringComparison.Ordinal))
            {
                if (!IsGeneratedAggregateContract(contract))
                    return false;

                key = new GeneratedSchemaRegistrationKey(
                    contract.SchemaName,
                    FoxgloveSchemaDefinitions.JsonSchemaEncoding);
                return true;
            }

            if (string.Equals(contract.Encoding, "protobuf", StringComparison.Ordinal)
                && contract.ProtobufDescriptorSet.Length > 0)
            {
                key = new GeneratedSchemaRegistrationKey(
                    contract.SchemaName,
                    "protobuf");
                return true;
            }

            return false;
        }

        private static string GetOrBuildGeneratedSchema(TerunSchemaContractInfo contract)
        {
            var key = !string.IsNullOrEmpty(contract.ContractHash)
                ? contract.ContractHash
                : contract.SchemaName ?? string.Empty;

            lock (Sync)
            {
                if (GeneratedSchemaCache.TryGetValue(key, out var schema))
                    return schema;
            }

            var built = TerunJsonSchemaBuilder.Build(contract);

            lock (Sync)
            {
                if (GeneratedSchemaCache.TryGetValue(key, out var schema))
                    return schema;

                GeneratedSchemaCache[key] = built;
                return built;
            }
        }

        private static bool FlowSupportsPublish(string flow)
            => string.Equals(flow, "Publish", StringComparison.Ordinal)
               || string.Equals(flow, "PublishAndSubscribe", StringComparison.Ordinal);

        private static bool IsGeneratedAggregateContract(TerunSchemaContractInfo contract)
        {
            if (contract.Fields == null || contract.Fields.Count == 0)
                return false;

            foreach (var field in contract.Fields)
            {
                if (field == null || !field.Aggregate)
                    return false;
            }

            return true;
        }

        private sealed class GeneratedSchemaRegistrationCandidate
        {
            public GeneratedSchemaRegistrationCandidate(
                TerunSchemaContractInfo contract,
                SchemaEntry entry,
                GeneratedSchemaRegistrationKey registrationKey)
            {
                Contract = contract;
                Entry = entry;
                RegistrationKey = registrationKey;
            }

            public TerunSchemaContractInfo Contract { get; }
            public SchemaEntry Entry { get; }
            public GeneratedSchemaRegistrationKey RegistrationKey { get; }
        }

        private readonly struct GeneratedSchemaRegistrationKey :
            IEquatable<GeneratedSchemaRegistrationKey>
        {
            public GeneratedSchemaRegistrationKey(string name, string encoding)
            {
                Name = name ?? string.Empty;
                Encoding = encoding ?? string.Empty;
            }

            public string Name { get; }
            public string Encoding { get; }

            public bool Equals(GeneratedSchemaRegistrationKey other)
                => string.Equals(Name, other.Name, StringComparison.Ordinal)
                   && string.Equals(Encoding, other.Encoding, StringComparison.Ordinal);

            public override bool Equals(object obj)
                => obj is GeneratedSchemaRegistrationKey other && Equals(other);

            public override int GetHashCode()
            {
                unchecked
                {
                    return (StringComparer.Ordinal.GetHashCode(Name) * 397)
                           ^ StringComparer.Ordinal.GetHashCode(Encoding);
                }
            }
        }
    }
}
