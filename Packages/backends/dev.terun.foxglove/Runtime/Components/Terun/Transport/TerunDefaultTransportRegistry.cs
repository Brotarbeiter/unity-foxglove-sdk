// Copyright (c) 2026 Jianbin Liu and Unity2Foxglove contributors.
// SPDX-License-Identifier: Apache-2.0
//
// Module: Runtime/Components/Terun/Transport
// Purpose: Backend-registered default transport outputs and Terun encoding capability registry.

using System;
using System.Collections.Generic;

namespace Terun.Core
{
    /// <summary>
    /// Stores default transport outputs registered by the active host backend
    /// (for example Foxglove SDK or Rerun). When no backend has registered a
    /// default, resolved default outputs are empty rather than falling back to
    /// any backend-specific transport.
    /// </summary>
    public sealed class TerunDefaultTransportRegistry
    {
        private readonly object _gate = new object();
        private readonly Dictionary<TerunTransportId, Entry> _entries =
            new Dictionary<TerunTransportId, Entry>();

        /// <summary>
        /// Process-wide default transport registry populated by installed backends.
        /// </summary>
        public static TerunDefaultTransportRegistry Shared { get; } =
            new TerunDefaultTransportRegistry();

        /// <summary>
        /// Registers or updates one default transport descriptor.
        /// </summary>
        public void Register(
            TerunTransportId id,
            TerunTransportCapabilities capabilities,
            bool supportsTerunEncoding = false)
        {
            var canonical = new TerunTransportId(id.Value);
            var validMask = TerunTransportCapabilities.Publish
                            | TerunTransportCapabilities.Subscribe;
            if (capabilities == 0 || (capabilities & ~validMask) != 0)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(capabilities),
                    "Default transport must declare Publish, Subscribe, or both.");
            }

            lock (_gate)
            {
                _entries[canonical] = new Entry(
                    canonical,
                    capabilities,
                    supportsTerunEncoding);
            }
        }

        /// <summary>
        /// Removes one default transport registration if present.
        /// </summary>
        public bool Unregister(TerunTransportId id)
        {
            if (string.IsNullOrWhiteSpace(id.Value))
                return false;

            lock (_gate)
                return _entries.Remove(id);
        }

        /// <summary>
        /// Removes all registered default transports.
        /// </summary>
        public void Clear()
        {
            lock (_gate)
                _entries.Clear();
        }

        /// <summary>
        /// Returns canonical sorted default publish transport IDs, or an empty
        /// list when no backend has registered a publish default.
        /// </summary>
        public IReadOnlyList<TerunTransportId> GetDefaultPublishTransportIds()
        {
            lock (_gate)
            {
                if (_entries.Count == 0)
                    return Array.Empty<TerunTransportId>();

                var list = new List<TerunTransportId>(_entries.Count);
                foreach (var entry in _entries.Values)
                {
                    if ((entry.Capabilities & TerunTransportCapabilities.Publish) != 0)
                        list.Add(entry.Id);
                }

                if (list.Count == 0)
                    return Array.Empty<TerunTransportId>();

                list.Sort((left, right) => string.CompareOrdinal(left.Value, right.Value));
                return list.ToArray();
            }
        }

        /// <summary>
        /// Returns canonical sorted default publish transport ID strings, or an
        /// empty array when no backend has registered a publish default.
        /// </summary>
        public string[] GetDefaultPublishTransportIdStrings()
        {
            var ids = GetDefaultPublishTransportIds();
            if (ids.Count == 0)
                return Array.Empty<string>();

            var result = new string[ids.Count];
            for (var index = 0; index < ids.Count; index++)
                result[index] = ids[index].Value;
            return result;
        }

        /// <summary>
        /// Resolves the canonical default subscribe transport ID, or returns
        /// false when no backend has registered a subscribe default.
        /// </summary>
        public bool TryGetDefaultSubscribeTransportId(out TerunTransportId id)
        {
            lock (_gate)
            {
                var found = false;
                TerunTransportId best = default;
                foreach (var entry in _entries.Values)
                {
                    if ((entry.Capabilities & TerunTransportCapabilities.Subscribe) == 0)
                        continue;
                    if (!found
                        || string.CompareOrdinal(entry.Id.Value, best.Value) < 0)
                    {
                        best = entry.Id;
                        found = true;
                    }
                }

                id = best;
                return found;
            }
        }

        /// <summary>
        /// Returns true when the given transport ID is registered as supporting
        /// Terun wire-encoding selection (JSON/Protobuf/MessagePack).
        /// </summary>
        public bool SupportsTerunEncoding(TerunTransportId id)
        {
            if (string.IsNullOrWhiteSpace(id.Value))
                return false;

            lock (_gate)
            {
                return _entries.TryGetValue(id, out var entry)
                       && entry.SupportsTerunEncoding;
            }
        }

        private readonly struct Entry
        {
            internal Entry(
                TerunTransportId id,
                TerunTransportCapabilities capabilities,
                bool supportsTerunEncoding)
            {
                Id = id;
                Capabilities = capabilities;
                SupportsTerunEncoding = supportsTerunEncoding;
            }

            internal TerunTransportId Id { get; }
            internal TerunTransportCapabilities Capabilities { get; }
            internal bool SupportsTerunEncoding { get; }
        }
    }
}
