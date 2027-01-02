// Copyright (c) 2026 Jianbin Liu and Unity2Foxglove contributors.
// SPDX-License-Identifier: Apache-2.0
//
// Module: Runtime/Components/Manager
// Purpose: Manager-local neutral Terun transport selection and session capture delegated to TerunTransportSessionController.

using System;
using System.Collections.Generic;
using Terun.Core;
using Terun.Foxglove.IO;
using UnityEngine;

namespace Terun.Foxglove.Unity
{
    public partial class FoxgloveManager
    {
        [SerializeField]
        private string[] _terunPublishTransportIds =
        {
            FoxgloveWebSocketTransport.Id
        };

        [SerializeField]
        private string _terunSubscribeTransportId =
            FoxgloveWebSocketTransport.Id;

        private readonly TerunTransportSessionController
            _terunSessionController = CreateTerunSessionController();

        private BuiltInFoxgloveTransportProvider _builtInFoxgloveTransportProvider;
        private bool _startServerAfterTransportCapture;

        internal TerunTransportSessionController TerunSessionController =>
            _terunSessionController;

        /// <summary>Frozen neutral Provider sessions for the current Manager lifetime.</summary>
        public TerunTransportSessionSnapshot ActiveTerunTransportSession =>
            _terunSessionController.ActiveTransportSession;

        /// <summary>
        /// Current observed Provider states. With no captured session this is
        /// empty; configured capture failures remain explicit through
        /// <see cref="LastTerunTransportSessionCaptureError"/>.
        /// </summary>
        public IReadOnlyList<TerunTransportStatusSnapshot>
            CaptureTerunTransportStatuses()
            => _terunSessionController.CaptureStatuses();

        public IReadOnlyList<TerunTransportRetirementInfo>
            CaptureRetiredTerunTransportWorkers()
            => TerunTransportRetirementOwner.Shared.CaptureRetired();

        public IReadOnlyList<TerunTransportRetirementExitInfo>
            CaptureTerunTransportWorkerFinalExits()
            => TerunTransportRetirementOwner.Shared.CaptureFinalExits();

        public TerunTransportSessionCaptureError?
            LastTerunTransportSessionCaptureError =>
                _terunSessionController.LastCaptureError;

        /// <summary>Canonical configured publish IDs for the next Manager session.</summary>
        public IReadOnlyList<TerunTransportId> ConfiguredTerunPublishTransportIds =>
            _terunSessionController.ResolvePublishTransportIds(
                _terunPublishTransportIds ?? Array.Empty<string>());

        /// <summary>Configured subscribe ID for the next Manager session.</summary>
        public TerunTransportId ConfiguredTerunSubscribeTransportId =>
            _terunSessionController.ResolveSubscribeTransportId(
                _terunSubscribeTransportId ?? string.Empty);

        /// <summary>
        /// Register one same-GameObject Provider. Duplicate instances claiming
        /// the same ID remain conflicted until only one is registered.
        /// </summary>
        public TerunTransportRegistrationResult RegisterTerunTransportProvider(
            ITerunTransportProvider provider)
        {
            if (provider is Component component
                && !ReferenceEquals(component.gameObject, gameObject))
            {
                throw new InvalidOperationException(
                    "Terun transport Providers must register with the Manager on the same GameObject.");
            }

            return _terunSessionController.RegisterProvider(provider);
        }

        /// <summary>Idempotently remove one Provider from next-session selection.</summary>
        public bool UnregisterTerunTransportProvider(
            ITerunTransportProvider provider)
            => _terunSessionController.UnregisterProvider(provider);

        /// <summary>
        /// Replaces the next-session neutral selection. Active snapshots are
        /// immutable and are not recaptured.
        /// </summary>
        public void ConfigureTerunTransports(
            IEnumerable<string> publishTransportIds,
            bool subscriptionsEnabled,
            string subscribeTransportId)
        {
            var selection = new TerunTransportSelection(
                publishTransportIds,
                subscriptionsEnabled,
                subscribeTransportId);
            var publish = new string[selection.PublishTransportIds.Count];
            for (var i = 0; i < publish.Length; i++)
                publish[i] = selection.PublishTransportIds[i].Value;
            _terunPublishTransportIds = publish;
            _terunSubscribeTransportId = selection.SubscribeTransportId?.Value
                                          ?? string.Empty;
            _enableTerunInbound = subscriptionsEnabled;
        }

        internal bool BeginTerunTransportSessionIfNeeded()
        {
            if (_terunSessionController.ActiveTransportSession != null)
                return true;

            EnsureBuiltInFoxgloveProviderRegistered();
            RegisterSameObjectTransportProviders();

            var loaded = TerunLoadedSceneContractProbe.CaptureLoadedScenes();
            return _terunSessionController.BeginTransportSessionIfNeeded(
                _terunPublishTransportIds ?? Array.Empty<string>(),
                _enableTerunInbound,
                _terunSubscribeTransportId ?? string.Empty,
                loaded.ExplicitPublishTransportIds);
        }

        internal void EndTerunTransportSession()
            => _terunSessionController.EndTransportSession();

        internal TerunTransportPublishResult PublishTerunTransport(
            string providerId,
            in TerunTransportPublishRoute route)
            => _terunSessionController.PublishTransport(providerId, in route);

        /// <summary>
        /// Maps and publishes one ordinary publisher value through a selected,
        /// frozen Provider session. No optional package type crosses this API.
        /// </summary>
        public TerunTransportPublishResult PublishOrdinaryTransport(
            string providerId,
            in TerunOrdinaryPayloadRequest request)
            => _terunSessionController.PublishOrdinary(
                providerId,
                in request,
                SuppressLivePublishersForReplay);

        /// <summary>
        /// True when the frozen session holds an ordinary-payload Provider
        /// mapper selected by the same inherited IDs that ordinary fan-out uses.
        /// </summary>
        public bool HasOrdinaryTransportDemand =>
            _terunSessionController.HasOrdinaryTransportDemand(
                SuppressLivePublishersForReplay);

        /// <summary>
        /// Fan out one captured ordinary value to every selected Provider
        /// mapper in the frozen session. The value is captured once by the
        /// publisher; each Provider owns only its wire mapping.
        /// </summary>
        public TerunOrdinaryTransportFanoutResult PublishOrdinaryTransports(
            in TerunOrdinaryPayloadRequest request)
            => _terunSessionController.PublishOrdinaryTransports(
                in request,
                SuppressLivePublishersForReplay);

        /// <summary>
        /// Fan out one captured generated topic to each selected Provider
        /// which owns a physical emitter for that generated source.
        /// </summary>
        public TerunGeneratedTransportFanoutResult
            PublishGeneratedTransports(
                ITerunGeneratedTransportSource source,
                int topicIndex,
                string topic,
                IReadOnlyList<string> explicitTransportIds,
                ulong logTimeNs,
                string suppressedTransportId = "",
                ulong suppressedGeneration = 0)
            => _terunSessionController.PublishGeneratedTransports(
                source,
                topicIndex,
                topic,
                explicitTransportIds,
                logTimeNs,
                SuppressLivePublishersForReplay,
                suppressedTransportId,
                suppressedGeneration);

        internal bool IsActiveTerunPublishTransport(
            string transportId,
            ulong generation)
            => _terunSessionController.IsActivePublishTransport(
                transportId,
                generation);

        /// <summary>Resolve one schema from a frozen Provider session.</summary>
        public bool TryResolveTransportSchema(
            string providerId,
            in TerunTransportSchemaRequest request,
            out TerunTransportSchemaContribution contribution,
            out string reason)
            => _terunSessionController.TryResolveTransportSchema(
                providerId,
                in request,
                out contribution,
                out reason);

        /// <summary>
        /// Builds one immutable-by-convention decode-options snapshot. Caller
        /// factories retain order and precede Provider and SDK built-ins.
        /// </summary>
        public McapDecodeOptions CreateMcapDecodeOptionsSnapshot(
            McapDecodeOptions callerOptions = null)
        {
            callerOptions ??= new McapDecodeOptions();
            var snapshot = new McapDecodeOptions
            {
                UseBuiltInDecoders = callerOptions.UseBuiltInDecoders,
                FailurePolicy = callerOptions.FailurePolicy,
                DecoderFactories = new List<IMcapMessageDecoderFactory>()
            };
            var stableIds = new HashSet<string>(StringComparer.Ordinal);
            AppendStableFactories(
                callerOptions.DecoderFactories,
                snapshot.DecoderFactories,
                stableIds);

            var sessions = ActiveTerunTransportSession?.AllTransports;
            if (sessions == null)
                return snapshot;
            for (var index = 0; index < sessions.Count; index++)
            {
                if (!(sessions[index] is ITerunMcapDecoderContribution contribution))
                    continue;
                var factory = contribution.CreateFactory();
                AppendStableFactories(
                    new[] { factory },
                    snapshot.DecoderFactories,
                    stableIds);
            }
            return snapshot;
        }

        private static void AppendStableFactories(
            IEnumerable<IMcapMessageDecoderFactory> source,
            ICollection<IMcapMessageDecoderFactory> destination,
            ISet<string> stableIds)
        {
            if (source == null)
                return;
            foreach (var factory in source)
            {
                if (factory == null)
                {
                    throw new ArgumentException(
                        "MCAP decoder factory snapshots reject null entries.",
                        nameof(source));
                }
                if (!(factory is IStableMcapMessageDecoderFactory stable)
                    || string.IsNullOrWhiteSpace(stable.StableDecoderId))
                {
                    throw new ArgumentException(
                        "MCAP decoder factories require a non-empty stable decoder ID.",
                        nameof(source));
                }
                if (!stableIds.Add(stable.StableDecoderId))
                {
                    throw new ArgumentException(
                        "Duplicate MCAP decoder factory ID: "
                        + stable.StableDecoderId,
                        nameof(source));
                }
                destination.Add(factory);
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void RegisterDefaultFoxgloveTransportBeforeSceneLoad()
            => FoxgloveWebSocketTransport.RegisterDefault();

        private static TerunTransportSessionController CreateTerunSessionController()
        {
            FoxgloveWebSocketTransport.RegisterDefault();
            return new TerunTransportSessionController(
                TerunDefaultTransportRegistry.Shared,
                Debug.LogWarning,
                Debug.LogException);
        }

        private void EnsureBuiltInFoxgloveProviderRegistered()
        {
            FoxgloveWebSocketTransport.RegisterDefault();
            _builtInFoxgloveTransportProvider ??=
                new BuiltInFoxgloveTransportProvider(this);
            _terunSessionController.RegisterProvider(
                _builtInFoxgloveTransportProvider);
        }

        private void RegisterSameObjectTransportProviders()
        {
            var components = GetComponents<MonoBehaviour>();
            for (var i = 0; i < components.Length; i++)
            {
                if (components[i] == null)
                    continue;
                if (!components[i].isActiveAndEnabled)
                    continue;
                if (components[i] is ITerunTransportProvider provider)
                    RegisterTerunTransportProvider(provider);
            }
        }

        private sealed class BuiltInFoxgloveTransportProvider :
            ITerunTransportProvider
        {
            private readonly FoxgloveManager _manager;

            internal BuiltInFoxgloveTransportProvider(FoxgloveManager manager)
            {
                _manager = manager;
            }

            public TerunTransportId Id => FoxgloveWebSocketTransport.TransportId;
            public TerunTransportCapabilities Capabilities =>
                TerunTransportCapabilities.Publish
                | TerunTransportCapabilities.Subscribe;
            public TerunTransportLifecycleState LifecycleState =>
                TerunTransportLifecycleState.Available;

            public bool TryCaptureSession(
                ulong generation,
                out ITerunTransportSession session,
                out string reason)
            {
                session = new BuiltInFoxgloveTransportSession(_manager, generation);
                reason = string.Empty;
                return true;
            }
        }

        private sealed class BuiltInFoxgloveTransportSession :
            ITerunTransportSession,
            ITerunTransportStatusSource
        {
            private FoxgloveManager _manager;

            internal BuiltInFoxgloveTransportSession(
                FoxgloveManager manager,
                ulong generation)
            {
                _manager = manager;
                Generation = generation;
            }

            public TerunTransportId Id => FoxgloveWebSocketTransport.TransportId;
            public TerunTransportCapabilities Capabilities =>
                TerunTransportCapabilities.Publish
                | TerunTransportCapabilities.Subscribe;
            public ulong Generation { get; }

            public TerunTransportStatusSnapshot CaptureStatus(
                TerunTransportCapabilities selectedDirections)
            {
                var manager = _manager;
                var state = manager != null && manager.IsRunning
                    ? TerunTransportObservedState.Ready
                    : TerunTransportObservedState.Stopped;
                var publishSelected =
                    (selectedDirections
                     & TerunTransportCapabilities.Publish) != 0;
                var subscribeSelected =
                    (selectedDirections
                     & TerunTransportCapabilities.Subscribe) != 0;
                return new TerunTransportStatusSnapshot(
                    Id,
                    Generation,
                    publishSelected
                        ? new TerunTransportDirectionStatus(
                            TerunTransportDirection.Publish,
                            selected: true,
                            state,
                            0,
                            0,
                            0)
                        : TerunTransportDirectionStatus.Unselected(
                            TerunTransportDirection.Publish),
                    subscribeSelected
                        ? new TerunTransportDirectionStatus(
                            TerunTransportDirection.Subscribe,
                            selected: true,
                            state,
                            0,
                            0,
                            0)
                        : TerunTransportDirectionStatus.Unselected(
                            TerunTransportDirection.Subscribe));
            }

            public TerunTransportPublishResult Publish(
                in TerunTransportPublishRoute route)
            {
                var manager = _manager;
                if (manager == null)
                    return TerunTransportPublishResult.Unavailable(
                        "Foxglove transport session has ended.");

                var payload = ExactArray(route.Payload);
                try
                {
                    switch (route.MessageEncoding)
                    {
                        case "json":
                            manager.PublishTerunJsonBytes(
                                route.Topic,
                                route.LogicalSchemaName,
                                payload,
                                route.LogTimeNs);
                            return TerunTransportPublishResult.Accepted();
                        case "protobuf":
                            manager.PublishProtoFromTerun(
                                route.Topic,
                                route.LogicalSchemaName,
                                payload,
                                route.LogTimeNs);
                            return TerunTransportPublishResult.Accepted();
                        case "msgpack":
                            manager.PublishTerunMessagePackBytes(
                                route.Topic,
                                payload,
                                route.LogTimeNs);
                            return TerunTransportPublishResult.Accepted();
                        default:
                            return TerunTransportPublishResult.Rejected(
                                "Foxglove transport requires json, protobuf, or msgpack encoding.");
                    }
                }
                catch (Exception ex)
                {
                    TerunProviderDiagnostics.Record(
                        Id.Value,
                        "Publish",
                        ex,
                        Generation,
                        route.Topic);
                    return TerunTransportPublishResult.Failed(ex.Message);
                }
            }

            public TerunTransportSubscribeResult Subscribe(
                in TerunTransportSubscribeRoute route)
                => TerunTransportSubscribeResult.Unavailable(
                    "Generated Foxglove subscription bindings own inbound registration.");

            public void Dispose()
            {
                _manager = null;
            }

            private static byte[] ExactArray(ReadOnlyMemory<byte> payload)
            {
                if (System.Runtime.InteropServices.MemoryMarshal.TryGetArray(payload, out var segment)
                    && segment.Array != null
                    && segment.Offset == 0
                    && segment.Count == segment.Array.Length)
                {
                    return segment.Array;
                }

                return payload.ToArray();
            }
        }
    }
}
