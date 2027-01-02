// Copyright (c) 2026 Jianbin Liu and Unity2Foxglove contributors.
// SPDX-License-Identifier: Apache-2.0
//
// Module: Runtime/Components/Terun/Transport
// Purpose: Engine-independent Terun transport registration, session lifecycle, and fan-out controller.

using System;
using System.Collections.Generic;
using System.Linq;
using Terun;

namespace Terun.Core
{
    /// <summary>
    /// Owns neutral Terun transport provider registration, frozen transport
    /// session capture/disposal, publish and subscription session policies,
    /// and fan-out coordination for any <see cref="ITerunHost"/>.
    /// </summary>
    public sealed class TerunTransportSessionController
    {
        private readonly TerunTransportProviderRegistry _providerRegistry =
            new TerunTransportProviderRegistry();
        private readonly TerunTransportCoordinator _coordinator =
            new TerunTransportCoordinator();
        private readonly TerunPublishSessionState _publishSessionState =
            new TerunPublishSessionState();
        private readonly TerunSubscriptionSessionState _subscriptionSessionState =
            new TerunSubscriptionSessionState();
        private readonly TerunDefaultTransportRegistry _defaultTransports;
        private readonly Action<string> _warn;
        private readonly Action<Exception> _logException;

        private TerunTransportSessionSnapshot _activeTransportSession;
        private TerunTransportSessionCaptureError? _lastCaptureError;
        private ulong _lastTransportSessionGeneration;

        /// <summary>
        /// Initializes a new transport session controller with optional
        /// default-transport registry and diagnostic callbacks.
        /// </summary>
        public TerunTransportSessionController(
            TerunDefaultTransportRegistry defaultTransports = null,
            Action<string> warn = null,
            Action<Exception> logException = null)
        {
            _defaultTransports = defaultTransports ?? TerunDefaultTransportRegistry.Shared;
            _warn = warn;
            _logException = logException;
        }

        /// <summary>Default transport registry consulted when explicit transport lists are omitted.</summary>
        public TerunDefaultTransportRegistry DefaultTransports => _defaultTransports;

        /// <summary>Frozen neutral provider session snapshot for the active host lifetime.</summary>
        public TerunTransportSessionSnapshot ActiveTransportSession => _activeTransportSession;

        /// <summary>Most recent capture error, cleared once a session captures cleanly.</summary>
        public TerunTransportSessionCaptureError? LastCaptureError => _lastCaptureError;

        /// <summary>Current immutable publish-session policy.</summary>
        public TerunPublishSessionPolicy ActivePublishSessionPolicy => _publishSessionState.Current;

        /// <summary>Current immutable subscription-session policy.</summary>
        public TerunSubscriptionSessionPolicy ActiveSubscriptionSessionPolicy =>
            _subscriptionSessionState.Current;

        /// <summary>Raised after <see cref="ActivePublishSessionPolicy"/> transitions.</summary>
        public event Action<TerunPublishSessionPolicy> PublishSessionChanged;

        /// <summary>Raised after <see cref="ActiveSubscriptionSessionPolicy"/> transitions.</summary>
        public event Action<TerunSubscriptionSessionPolicy> SubscriptionSessionChanged;

        /// <summary>Registers one transport provider for subsequent session captures.</summary>
        public TerunTransportRegistrationResult RegisterProvider(ITerunTransportProvider provider)
            => _providerRegistry.Register(provider);

        /// <summary>Idempotently removes one transport provider from subsequent session captures.</summary>
        public bool UnregisterProvider(ITerunTransportProvider provider)
            => _providerRegistry.Unregister(provider);

        /// <summary>Captures observed statuses from all providers in the active frozen session.</summary>
        public IReadOnlyList<TerunTransportStatusSnapshot> CaptureStatuses()
            => _activeTransportSession?.CaptureStatuses()
               ?? Array.Empty<TerunTransportStatusSnapshot>();

        /// <summary>
        /// Resolves configured publish transport IDs. When <paramref name="configuredPublishTransportIds"/>
        /// is null, falls back to registered default publish transports (empty when none are registered).
        /// </summary>
        public IReadOnlyList<TerunTransportId> ResolvePublishTransportIds(
            IEnumerable<string> configuredPublishTransportIds)
        {
            if (configuredPublishTransportIds == null)
                return _defaultTransports.GetDefaultPublishTransportIds();

            return TerunTransportSelection.TryCreate(
                configuredPublishTransportIds,
                subscriptionsEnabled: false,
                subscribeTransportId: null,
                out var selection,
                out _)
                ? selection.PublishTransportIds
                : Array.Empty<TerunTransportId>();
        }

        /// <summary>
        /// Resolves the configured subscribe transport ID. When <paramref name="configuredSubscribeTransportId"/>
        /// is null, falls back to the registered default subscribe transport (default when none is registered).
        /// </summary>
        public TerunTransportId ResolveSubscribeTransportId(
            string configuredSubscribeTransportId)
        {
            if (configuredSubscribeTransportId == null)
            {
                return _defaultTransports.TryGetDefaultSubscribeTransportId(out var registeredDefault)
                    ? registeredDefault
                    : default;
            }

            return TerunTransportId.TryCreate(configuredSubscribeTransportId, out var configured)
                ? configured
                : default;
        }

        /// <summary>
        /// Captures a frozen transport session if one is not already active.
        /// </summary>
        public bool BeginTransportSessionIfNeeded(
            IEnumerable<string> configuredPublishTransportIds,
            bool subscriptionsEnabled,
            string configuredSubscribeTransportId,
            IEnumerable<string> explicitLoadedPublishTransportIds = null)
        {
            if (_activeTransportSession != null)
                return true;

            var generation = Math.Max(
                _lastTransportSessionGeneration,
                Math.Max(
                    _publishSessionState.Current.SessionGeneration,
                    _subscriptionSessionState.Current.SessionGeneration));
            if (generation == ulong.MaxValue)
                throw new InvalidOperationException(
                    "Terun transport session generation is exhausted.");

            var effectiveConfigured = configuredPublishTransportIds == null
                ? _defaultTransports.GetDefaultPublishTransportIdStrings()
                : configuredPublishTransportIds.ToArray();
            var effectiveSubscribe = configuredSubscribeTransportId;
            if (effectiveSubscribe == null
                && _defaultTransports.TryGetDefaultSubscribeTransportId(out var defaultSub))
            {
                effectiveSubscribe = defaultSub.Value;
            }

            string selectionReason = null;
            TerunTransportSelection selection = null;
            if (!TerunTransportSelection.TryCreate(
                    effectiveConfigured,
                    subscriptionsEnabled: false,
                    subscribeTransportId: null,
                    out var configuredSelection,
                    out var configuredReason)
                || !TryCreateCapturedSelection(
                    effectiveConfigured,
                    explicitLoadedPublishTransportIds,
                    subscriptionsEnabled,
                    effectiveSubscribe,
                    out selection,
                    out selectionReason))
            {
                var configuredText = subscriptionsEnabled
                    ? effectiveSubscribe
                    : effectiveConfigured?.FirstOrDefault();
                TerunTransportId.TryCreate(configuredText, out var configuredId);
                return ReportCaptureFailure(
                    new TerunTransportSessionCaptureError(
                        TerunTransportSessionCaptureFailure.Missing,
                        configuredId,
                        "Configured transport selection is invalid: "
                        + (configuredSelection == null ? configuredReason : selectionReason)));
            }

            var inherited = configuredSelection.PublishTransportIds;
            if (!_providerRegistry.TryCaptureSession(
                    selection,
                    generation + 1UL,
                    out _activeTransportSession,
                    out var failure))
            {
                return ReportCaptureFailure(failure);
            }

            _lastTransportSessionGeneration = _activeTransportSession.Generation;
            _lastCaptureError = null;
            TerunProviderDiagnostics.BeginGeneration(_activeTransportSession.Generation);
            _coordinator.SetSession(_activeTransportSession, inherited);
            return true;
        }

        /// <summary>Disposes the active frozen transport session and clears fan-out state.</summary>
        public void EndTransportSession()
        {
            var snapshot = _activeTransportSession;
            _activeTransportSession = null;
            _coordinator.ClearSession();
            snapshot?.Dispose();
        }

        /// <summary>Transitions the publish session to active when currently inactive.</summary>
        public TerunPublishSessionPolicy BeginPublishSessionIfNeeded(
            IEnumerable<TerunTransportId> publishTransportIds,
            TerunEncoding defaultPublishEncoding,
            float defaultPublishRateHz)
            => BeginPublishSessionIfNeeded(
                publishTransportIds,
                defaultPublishEncoding,
                defaultPublishRateHz,
                TerunDeliveryPolicy.ProviderDefault);

        /// <summary>Transitions the publish session to active when currently inactive.</summary>
        public TerunPublishSessionPolicy BeginPublishSessionIfNeeded(
            IEnumerable<TerunTransportId> publishTransportIds,
            TerunEncoding defaultPublishEncoding,
            float defaultPublishRateHz,
            TerunDeliveryPolicy defaultDeliveryPolicy)
        {
            if (_publishSessionState.Current.SessionActive)
                return _publishSessionState.Current;

            var policy = _publishSessionState.BeginIfNeeded(
                publishTransportIds ?? _defaultTransports.GetDefaultPublishTransportIds(),
                defaultPublishEncoding,
                defaultPublishRateHz,
                defaultDeliveryPolicy);
            NotifyPublishSessionChanged(policy);
            return policy;
        }

        /// <summary>Ends the publish session and optionally tears down the transport session.</summary>
        public void EndPublishSession(bool endTransportSession = true)
        {
            try
            {
                if (_publishSessionState.Current.SessionActive)
                {
                    NotifyPublishSessionChanged(_publishSessionState.End());
                }
            }
            finally
            {
                if (endTransportSession)
                    EndTransportSession();
            }
        }

        /// <summary>Transitions the subscription session to enabled when requested and inactive.</summary>
        public TerunSubscriptionSessionPolicy BeginSubscriptionSessionIfNeeded(
            bool subscriptionsEnabled,
            TerunTransportId defaultSubscribeTransportId,
            TerunEncoding defaultSubscriptionEncoding,
            TerunDeliveryPolicy defaultDeliveryPolicy,
            int transportAdmissionRateLimitHz,
            int defaultSubscribeRateHz,
            int maxPayloadBytes)
        {
            if (!subscriptionsEnabled || _subscriptionSessionState.Current.SubscriptionsEnabled)
                return _subscriptionSessionState.Current;

            var policy = _subscriptionSessionState.BeginIfNeeded(
                defaultSubscribeTransportId,
                defaultSubscriptionEncoding,
                defaultDeliveryPolicy,
                transportAdmissionRateLimitHz,
                defaultSubscribeRateHz,
                maxPayloadBytes);
            NotifySubscriptionSessionChanged(policy);
            return policy;
        }

        /// <summary>Ends the subscription session when currently enabled.</summary>
        public void EndSubscriptionSession()
        {
            if (!_subscriptionSessionState.Current.SubscriptionsEnabled)
                return;

            NotifySubscriptionSessionChanged(_subscriptionSessionState.End());
        }

        /// <summary>Publishes one raw transport route to a single selected provider session.</summary>
        public TerunTransportPublishResult PublishTransport(
            string providerId,
            in TerunTransportPublishRoute route)
        {
            TerunTransportId id;
            try
            {
                id = new TerunTransportId(providerId);
            }
            catch (ArgumentException ex)
            {
                return TerunTransportPublishResult.Rejected(ex.Message);
            }

            var snapshot = _activeTransportSession;
            if (snapshot == null || !snapshot.TryGetPublishTransport(id, out var session))
            {
                return TerunTransportPublishResult.Unavailable(
                    "The selected Provider is not present in the frozen transport session.");
            }

            try
            {
                return session.Publish(in route);
            }
            catch (Exception ex)
            {
                TerunProviderDiagnostics.Record(
                    session.Id.Value,
                    "Publish",
                    ex,
                    session.Generation,
                    route.Topic);
                return TerunTransportPublishResult.Failed(ex.Message);
            }
        }

        /// <summary>Maps and publishes one ordinary payload value to a single selected provider session.</summary>
        public TerunTransportPublishResult PublishOrdinary(
            string providerId,
            in TerunOrdinaryPayloadRequest request,
            bool suppressLivePublishersForReplay = false)
        {
            if (suppressLivePublishersForReplay)
                return TerunTransportPublishResult.Unavailable("Live publishing is disabled during replay.");

            TerunTransportId id;
            try
            {
                id = new TerunTransportId(providerId);
            }
            catch (ArgumentException exception)
            {
                return TerunTransportPublishResult.Rejected(exception.Message);
            }

            var snapshot = _activeTransportSession;
            if (snapshot == null || !snapshot.TryGetPublishTransport(id, out var session))
            {
                return TerunTransportPublishResult.Unavailable(
                    "The selected Provider is not present in the frozen transport session.");
            }

            if (!(session is ITerunOrdinaryPayloadMapper mapper))
            {
                return TerunTransportPublishResult.Rejected(
                    "The selected Provider does not map ordinary publisher payloads.");
            }

            try
            {
                if (mapper is ITerunOrdinaryValueSession typed
                    && typed.TryPublishOrdinaryValue(in request, out var result))
                {
                    return result;
                }

                if (!mapper.TryMap(in request, out var contribution, out var reason))
                    return TerunTransportPublishResult.Rejected(reason);

                var route = new TerunTransportPublishRoute(
                    request.StablePublisherId,
                    request.Topic,
                    contribution.LogicalSchemaName,
                    contribution.Payload,
                    request.LogTimeNs,
                    request.Sequence,
                    request.DeliveryPolicy,
                    contribution.MessageEncoding,
                    contribution.SchemaEncoding);
                return session.Publish(in route);
            }
            catch (Exception exception)
            {
                TerunProviderDiagnostics.Record(
                    session.Id.Value,
                    "PublishOrdinary",
                    exception,
                    session.Generation,
                    request.Topic);
                return TerunTransportPublishResult.Failed(exception.Message);
            }
        }

        /// <summary>True when at least one selected publish session can map ordinary payloads.</summary>
        public bool HasOrdinaryTransportDemand(bool suppressLivePublishersForReplay = false)
        {
            var sessions = _activeTransportSession?.PublishTransports;
            if (sessions == null || suppressLivePublishersForReplay)
                return false;

            for (var index = 0; index < sessions.Count; index++)
            {
                if (sessions[index] is ITerunOrdinaryPayloadMapper
                    && _coordinator.SelectsOrdinary(sessions[index].Id))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Fans out one captured ordinary payload to all selected provider mappers.</summary>
        public TerunOrdinaryTransportFanoutResult PublishOrdinaryTransports(
            in TerunOrdinaryPayloadRequest request,
            bool suppressLivePublishersForReplay = false)
        {
            return suppressLivePublishersForReplay
                ? default
                : _coordinator.PublishOrdinary(in request);
        }

        /// <summary>Fans out one captured generated topic to all selected generated provider sessions.</summary>
        public TerunGeneratedTransportFanoutResult PublishGeneratedTransports(
            ITerunGeneratedTransportSource source,
            int topicIndex,
            string topic,
            IReadOnlyList<string> explicitTransportIds,
            ulong logTimeNs,
            bool suppressLivePublishersForReplay = false,
            string suppressedTransportId = "",
            ulong suppressedGeneration = 0)
        {
            if (suppressLivePublishersForReplay)
                return default;

            return _coordinator.PublishGenerated(
                source,
                topicIndex,
                topic,
                explicitTransportIds,
                logTimeNs,
                suppressedTransportId,
                suppressedGeneration);
        }

        /// <summary>Checks whether a transport ID and generation match an active publish session.</summary>
        public bool IsActivePublishTransport(string transportId, ulong generation)
        {
            if (generation == 0 || string.IsNullOrWhiteSpace(transportId))
                return false;

            if (!TerunTransportId.TryCreate(transportId, out var id))
                return false;

            var snapshot = _activeTransportSession;
            return snapshot != null
                   && snapshot.TryGetPublishTransport(id, out var session)
                   && session.Generation == generation;
        }

        /// <summary>Resolves one schema contribution from a selected frozen provider session.</summary>
        public bool TryResolveTransportSchema(
            string providerId,
            in TerunTransportSchemaRequest request,
            out TerunTransportSchemaContribution contribution,
            out string reason)
        {
            contribution = default;
            reason = string.Empty;
            TerunTransportId id;
            try
            {
                id = new TerunTransportId(providerId);
            }
            catch (ArgumentException exception)
            {
                reason = exception.Message;
                return false;
            }

            var snapshot = _activeTransportSession;
            if (snapshot == null || !snapshot.TryGetPublishTransport(id, out var session))
            {
                reason = "The selected Provider is not present in the frozen transport session.";
                return false;
            }

            if (!(session is ITerunTransportSchemaContributor contributor))
            {
                reason = "The selected Provider does not contribute schemas.";
                return false;
            }

            try
            {
                if (!contributor.TryResolveSchema(in request, out contribution, out reason))
                {
                    contribution = default;
                    return false;
                }

                if (string.IsNullOrWhiteSpace(contribution.StableSchemaId))
                {
                    contribution = default;
                    reason = "Provider returned an invalid schema contribution without a stable schema ID.";
                    return false;
                }

                return true;
            }
            catch (Exception exception)
            {
                contribution = default;
                reason = exception.Message;
                return false;
            }
        }

        private static bool TryCreateCapturedSelection(
            string[] configuredPublishTransportIds,
            IEnumerable<string> explicitLoadedPublishTransportIds,
            bool subscriptionsEnabled,
            string subscribeTransportId,
            out TerunTransportSelection selection,
            out string reason)
        {
            var publishIds = new HashSet<string>(
                configuredPublishTransportIds ?? Array.Empty<string>(),
                StringComparer.Ordinal);
            if (explicitLoadedPublishTransportIds != null)
            {
                foreach (var id in explicitLoadedPublishTransportIds)
                    publishIds.Add(id);
            }

            var publish = new string[publishIds.Count];
            publishIds.CopyTo(publish);
            Array.Sort(publish, StringComparer.Ordinal);
            return TerunTransportSelection.TryCreate(
                publish,
                subscriptionsEnabled,
                subscriptionsEnabled ? subscribeTransportId : null,
                out selection,
                out reason);
        }

        private bool ReportCaptureFailure(TerunTransportSessionCaptureError failure)
        {
            var shouldReport =
                !_lastCaptureError.HasValue
                || _lastCaptureError.Value.Code != failure.Code
                || _lastCaptureError.Value.TransportId != failure.TransportId
                || !string.Equals(
                    _lastCaptureError.Value.Reason,
                    failure.Reason,
                    StringComparison.Ordinal);
            _lastCaptureError = failure;
            if (shouldReport)
            {
                _warn?.Invoke(
                    "[Terun] Transport session capture failed closed for '"
                    + (failure.TransportId.Value ?? "<unconfigured>")
                    + "': "
                    + failure.Reason);
            }

            return false;
        }

        private void NotifyPublishSessionChanged(TerunPublishSessionPolicy policy)
        {
            var handlers = PublishSessionChanged;
            if (handlers == null)
                return;

            foreach (var subscriber in handlers.GetInvocationList())
            {
                try
                {
                    ((Action<TerunPublishSessionPolicy>)subscriber)(policy);
                }
                catch (Exception exception)
                {
                    _logException?.Invoke(exception);
                }
            }
        }

        private void NotifySubscriptionSessionChanged(TerunSubscriptionSessionPolicy policy)
        {
            var handlers = SubscriptionSessionChanged;
            if (handlers == null)
                return;

            foreach (var subscriber in handlers.GetInvocationList())
            {
                try
                {
                    ((Action<TerunSubscriptionSessionPolicy>)subscriber)(policy);
                }
                catch (Exception exception)
                {
                    _logException?.Invoke(exception);
                }
            }
        }
    }
}
