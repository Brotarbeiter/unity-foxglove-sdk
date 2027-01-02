// Copyright (c) 2026 Jianbin Liu and Unity2Foxglove contributors.
// SPDX-License-Identifier: Apache-2.0
//
// Module: Runtime/Components/Terun
// Purpose: Engine-independent due-time scheduling, single-sample capture, and multi-output publish loop.

using System;
using System.Collections.Generic;
using Terun;

namespace Terun.Core
{
    /// <summary>
    /// Engine-independent publish loop that evaluates due-time schedules,
    /// captures each sample once, and fans the single captured value and
    /// timestamp out to all active outputs (primary backend, neutral transport
    /// providers, topic bus, observers, additive sinks, and hidden recording).
    /// </summary>
    public sealed class TerunPublishLoop
    {
        private const int MaximumReportedFailures = 256;

        private readonly Dictionary<object, SourceEntry> _entriesBySource =
            new Dictionary<object, SourceEntry>();
        private readonly List<SourceEntry> _entries = new List<SourceEntry>();
        private readonly List<object> _stale = new List<object>();
        private readonly List<object> _deferredAdds = new List<object>();
        private readonly List<object> _deferredRemoves = new List<object>();
        private readonly List<DeferredTrigger> _deferredTriggers =
            new List<DeferredTrigger>();
        private readonly HashSet<string> _reportedFailures =
            new HashSet<string>(StringComparer.Ordinal);
        private readonly Queue<string> _reportedFailureOrder = new Queue<string>();
        private readonly TerunTransportCoordinator _fallbackCoordinator =
            new TerunTransportCoordinator();
        private readonly ITerunPublishSourceAdapter _adapter;
        private readonly ITerunPublishLoopPrimaryBackend _primaryBackend;
        private readonly TerunTransportSessionController _sessionController;
        private readonly Action<string> _warn;
        private readonly Action<object, int, Exception> _warnExceptionCallback;

        private TerunTopicBus _topicBus;
        private TerunTopicSinkRouter _sinkRouter;
        private TerunTransportSessionSnapshot _syncedFallbackSnapshot;
        private TerunPublishSessionPolicy _syncedFallbackPolicy;
        private bool _iterating;

        /// <summary>
        /// Initializes a new publish loop over the supplied topic bus and sink router.
        /// </summary>
        public TerunPublishLoop(
            TerunTopicBus topicBus = null,
            TerunTopicSinkRouter sinkRouter = null,
            ITerunPublishSourceAdapter adapter = null,
            ITerunPublishLoopPrimaryBackend primaryBackend = null,
            Action<string> warn = null,
            TerunTransportSessionController sessionController = null)
        {
            _topicBus = topicBus ?? new TerunTopicBus();
            _sinkRouter = sinkRouter ?? new TerunTopicSinkRouter();
            _adapter = adapter ?? NeutralPublishSourceAdapter.Instance;
            _primaryBackend = primaryBackend;
            _sessionController = sessionController;
            _warn = warn;
            _warnExceptionCallback = WarnOnce;
        }

        /// <summary>Topic bus owned or bound by this publish loop.</summary>
        public TerunTopicBus TopicBus => _topicBus;

        /// <summary>Additive topic sink router owned or bound by this publish loop.</summary>
        public TerunTopicSinkRouter TopicSinkRouter => _sinkRouter;

        /// <summary>Number of currently registered sources.</summary>
        public int SourceCount => _entries.Count;

        /// <summary>True while <see cref="Tick"/> is actively iterating sources.</summary>
        public bool IsIterating => _iterating;

        /// <summary>Rebinds the loop's topic bus and sink router (for example after domain reload).</summary>
        public void RebindRouting(
            TerunTopicBus topicBus,
            TerunTopicSinkRouter sinkRouter,
            ITerunHost host = null)
        {
            if (topicBus == null)
                throw new ArgumentNullException(nameof(topicBus));
            if (sinkRouter == null)
                throw new ArgumentNullException(nameof(sinkRouter));
            if (ReferenceEquals(_topicBus, topicBus) && ReferenceEquals(_sinkRouter, sinkRouter))
                return;
            if (_iterating)
                throw new InvalidOperationException("Cannot rebind routing while TerunPublishLoop is iterating.");

            if (_entries.Count == 0)
            {
                _topicBus = topicBus;
                _sinkRouter = sinkRouter;
                return;
            }

            for (var index = 0; index < _entries.Count; index++)
                ReleaseContracts(_entries[index]);

            _topicBus = topicBus;
            _sinkRouter = sinkRouter;

            for (var index = 0; index < _entries.Count; index++)
            {
                var entry = _entries[index];
                if (entry.Detached)
                    continue;
                RegisterEntryContracts(entry, host);
            }
        }

        /// <summary>Registers a neutral source immediately or queues it if iterating.</summary>
        public void RegisterSource(ITerunPublishSource source, ITerunHost host = null)
            => QueueAdd(source, host);

        /// <summary>Unregisters a neutral source immediately or queues removal if iterating.</summary>
        public void UnregisterSource(ITerunPublishSource source)
            => QueueRemove(source);

        /// <summary>Queues or immediately registers a source handled by the configured adapter.</summary>
        public void QueueAdd(object source, ITerunHost host = null)
        {
            if (source == null)
                return;
            if (_iterating)
            {
                if (!_deferredAdds.Contains(source))
                    _deferredAdds.Add(source);
                if (!_entriesBySource.TryGetValue(source, out var existing) || !existing.Detached)
                    _deferredRemoves.Remove(source);
                return;
            }

            AddSourceNow(source, host);
        }

        /// <summary>Queues or immediately removes a source.</summary>
        public void QueueRemove(object source)
        {
            if (source == null)
                return;
            if (_iterating)
            {
                if (!_deferredRemoves.Contains(source))
                    _deferredRemoves.Add(source);
                _deferredAdds.Remove(source);
                return;
            }

            RemoveSourceNow(source);
        }

        /// <summary>Immediately adds a source if not already registered, or defers when iterating.</summary>
        public bool AddSourceNow(object source, ITerunHost host = null)
        {
            if (source == null)
                return false;
            if (_iterating)
            {
                QueueAdd(source, host);
                return false;
            }

            if (_entriesBySource.TryGetValue(source, out var existing))
            {
                if (!existing.Detached)
                    return false;
                RemoveSourceNow(source);
            }

            var count = Math.Max(0, _adapter.GetTopicCount(source));
            var topics = new FoxgloveLogTopicInfo[count];
            var accepted = new bool[count];
            var timers = new FixedRatePublishState[count];
            var contracts = new TerunTopicContract[count];
            var contractSource = source as IFoxgloveTopicContractSource;
            var origin = contractSource?.FoxgloveLog_Origin ?? _adapter.GetFallbackOrigin(source);
            for (var index = 0; index < count; index++)
            {
                try
                {
                    var info = _adapter.GetTopic(source, index);
                    topics[index] = info;
                    if (string.IsNullOrWhiteSpace(info.Topic))
                        continue;

                    contracts[index] = contractSource?.FoxgloveLog_GetContract(index) ?? FallbackContract(info);
                }
                catch (Exception exception) when (TerunExceptionPolicy.IsRecoverable(exception))
                {
                    WarnOnce(source, index, exception);
                }
            }

            var entry = new SourceEntry(source, topics, timers, accepted, contracts, origin);
            RegisterEntryContracts(entry, host);
            _entriesBySource.Add(source, entry);
            _entries.Add(entry);
            return true;
        }

        /// <summary>Immediately removes a registered source and releases its bus/sink contracts, or defers when iterating.</summary>
        public bool RemoveSourceNow(object source)
        {
            if (source == null)
                return false;
            if (_iterating)
            {
                QueueRemove(source);
                return false;
            }

            if (!_entriesBySource.TryGetValue(source, out var entry))
                return false;

            _entriesBySource.Remove(source);
            _entries.Remove(entry);
            ReleaseContracts(entry);
            return true;
        }

        /// <summary>
        /// Copies all currently registered and pending-add sources (excluding pending removes)
        /// into <paramref name="preserveForReattach"/>, clears deferred queues, and releases contracts.
        /// </summary>
        public void DetachAllSources(ICollection<object> preserveForReattach = null)
        {
            if (preserveForReattach != null)
            {
                var seen = new HashSet<object>();
                for (var index = 0; index < _entries.Count; index++)
                {
                    var source = _entries[index].Source;
                    if (!_deferredRemoves.Contains(source) && seen.Add(source))
                        preserveForReattach.Add(source);
                }

                for (var index = 0; index < _deferredAdds.Count; index++)
                {
                    var source = _deferredAdds[index];
                    if (seen.Add(source))
                        preserveForReattach.Add(source);
                }
            }

            _deferredAdds.Clear();
            _deferredTriggers.Clear();
            var snapshot = new object[_entries.Count];
            for (var index = 0; index < _entries.Count; index++)
                snapshot[index] = _entries[index].Source;

            for (var index = 0; index < snapshot.Length; index++)
            {
                var source = snapshot[index];
                if (_iterating && _entriesBySource.TryGetValue(source, out var entry))
                {
                    entry.Detached = true;
                    ReleaseContracts(entry);
                }
                QueueRemove(source);
            }
        }

        /// <summary>Immediately clears all registered sources and releases their contracts, or detaches when iterating.</summary>
        public void ClearAllSourcesNow()
        {
            if (_iterating)
            {
                DetachAllSources();
                return;
            }

            _deferredAdds.Clear();
            _deferredRemoves.Clear();
            _deferredTriggers.Clear();
            for (var index = _entries.Count - 1; index >= 0; index--)
                RemoveSourceNow(_entries[index].Source);
        }

        /// <summary>Triggers an explicit <see cref="TerunPolicy.Trigger"/> publish for one topic.</summary>
        public bool Trigger(
            ITerunHost host,
            object source,
            int topicIndex,
            ulong fallbackNowNs = 0)
        {
            if (source == null)
                return false;

            if (_iterating)
            {
                QueueAdd(source, host);
                _deferredTriggers.Add(new DeferredTrigger(source, topicIndex));
                return false;
            }

            ApplyDeferred(host, fallbackNowNs);
            if (!_entriesBySource.ContainsKey(source))
                AddSourceNow(source, host);
            return TryPublish(host, source, topicIndex, explicitTrigger: true, fallbackNowNs);
        }

        /// <summary>Applies queued additions, removals, and triggers when not iterating.</summary>
        public void ApplyDeferred(ITerunHost host, ulong fallbackNowNs = 0)
        {
            if (_iterating)
                return;

            if (_deferredRemoves.Count > 0)
            {
                var removes = _deferredRemoves.ToArray();
                _deferredRemoves.Clear();
                for (var index = 0; index < removes.Length; index++)
                    RemoveSourceNow(removes[index]);
            }

            if (_deferredAdds.Count > 0)
            {
                var adds = _deferredAdds.ToArray();
                _deferredAdds.Clear();
                for (var index = 0; index < adds.Length; index++)
                    AddSourceNow(adds[index], host);
            }

            if (_deferredTriggers.Count > 0)
            {
                var triggers = _deferredTriggers.ToArray();
                _deferredTriggers.Clear();
                for (var index = 0; index < triggers.Length; index++)
                {
                    TryPublish(
                        host,
                        triggers[index].Source,
                        triggers[index].TopicIndex,
                        explicitTrigger: true,
                        fallbackNowNs);
                }
            }
        }

        /// <summary>
        /// Advances one scheduling tick over all active registered sources.
        /// </summary>
        public void Tick(
            ITerunHost host,
            double gameTimeSeconds,
            double realtimeSeconds,
            ulong fallbackNowNs = 0,
            Func<bool> shouldContinue = null)
        {
            if (_iterating)
                return;

            ApplyDeferred(host, fallbackNowNs);
            _stale.Clear();
            _iterating = true;
            try
            {
                var stopRequested = false;
                for (var sourceIndex = 0; sourceIndex < _entries.Count && !stopRequested; sourceIndex++)
                {
                    var entry = _entries[sourceIndex];
                    if (entry.Detached)
                        continue;

                    var source = entry.Source;
                    if (!_adapter.IsAlive(source))
                    {
                        _stale.Add(source);
                        continue;
                    }

                    if (!_adapter.IsEnabled(source))
                        continue;

                    for (var topicIndex = 0; topicIndex < entry.Topics.Length; topicIndex++)
                    {
                        if (shouldContinue != null && !shouldContinue())
                        {
                            stopRequested = true;
                            break;
                        }

                        TryPublishScheduled(
                            host,
                            entry,
                            topicIndex,
                            gameTimeSeconds,
                            realtimeSeconds,
                            fallbackNowNs);
                    }
                }
            }
            finally
            {
                _iterating = false;
            }

            for (var index = 0; index < _stale.Count; index++)
                RemoveSourceNow(_stale[index]);

            ApplyDeferred(host, fallbackNowNs);
        }

        private void TryPublishScheduled(
            ITerunHost host,
            SourceEntry entry,
            int topicIndex,
            double gameTimeSeconds,
            double realtimeSeconds,
            ulong fallbackNowNs)
        {
            var info = entry.Topics[topicIndex];
            if (info.Policy != TerunPolicy.FixedRate && info.Policy != TerunPolicy.Change)
                return;

            var nowSeconds = FixedRatePublishScheduler.SelectTime(
                host != null && host.FollowsGameTime,
                gameTimeSeconds,
                realtimeSeconds,
                ref entry.Timers[topicIndex]);
            if (info.Policy == TerunPolicy.FixedRate)
            {
                var inheritedRate = ResolveDefaultPublishRateHz(host);
                var rate = info.HasExplicitHz ? info.Hz : inheritedRate;
                if (!FixedRatePublishScheduler.ShouldPublish(
                        nowSeconds,
                        rate,
                        ref entry.Timers[topicIndex],
                        nonPositivePublishesEveryFrame: false))
                {
                    return;
                }
            }
            else
            {
                entry.Timers[topicIndex] = default;
            }

            if (entry.Source is IFoxgloveLogPolicySource policy
                && !policy.FoxgloveLog_ShouldPublish(topicIndex, nowSeconds))
            {
                return;
            }

            if (TryPublishEntry(host, entry, topicIndex, explicitTrigger: false, fallbackNowNs)
                && entry.Source is IFoxgloveLogPolicySource publishedPolicy)
            {
                publishedPolicy.FoxgloveLog_MarkPublished(topicIndex, nowSeconds);
            }
        }

        internal bool TryPublish(
            ITerunHost host,
            object source,
            int topicIndex,
            bool explicitTrigger,
            ulong fallbackNowNs = 0)
        {
            if (source == null || !_entriesBySource.TryGetValue(source, out var entry))
                return false;

            return TryPublishEntry(host, entry, topicIndex, explicitTrigger, fallbackNowNs);
        }

        private bool TryPublishEntry(
            ITerunHost host,
            SourceEntry entry,
            int topicIndex,
            bool explicitTrigger,
            ulong fallbackNowNs)
        {
            var source = entry.Source;
            try
            {
                if (topicIndex < 0
                    || topicIndex >= entry.Topics.Length
                    || !entry.Accepted[topicIndex])
                {
                    return false;
                }

                var info = entry.Topics[topicIndex];
                if (explicitTrigger && info.Policy != TerunPolicy.Trigger)
                    return false;

                if (source is IFoxgloveLogConditionSource condition
                    && !condition.FoxgloveLog_CanPublish(topicIndex))
                {
                    return false;
                }

                var suppressedTransportId = string.Empty;
                var suppressedGeneration = 0UL;
                if (source is IFoxglovePublishOriginSource origin
                    && !origin.FoxgloveLog_CanPublishOrigin(topicIndex, explicitTrigger)
                    && (!(source is ITerunRemoteOwnershipSource remoteOwnership)
                        || !remoteOwnership.TerunOrigin_TryGetRemoteApplied(
                            topicIndex,
                            out suppressedTransportId,
                            out suppressedGeneration)
                        || suppressedGeneration == 0
                        || string.IsNullOrWhiteSpace(suppressedTransportId)))
                {
                    return false;
                }

                TerunPublishPrimaryContext primaryContext = default;
                if (_primaryBackend != null)
                {
                    try
                    {
                        primaryContext = _primaryBackend.PrepareCapture(
                            host,
                            source,
                            topicIndex,
                            info,
                            suppressedTransportId,
                            suppressedGeneration,
                            _warnExceptionCallback);
                    }
                    catch (Exception exception) when (TerunExceptionPolicy.IsRecoverable(exception))
                    {
                        WarnOnce(source, topicIndex, exception);
                    }
                }

                var capture = source as IFoxglovePublishCaptureSource;
                if (capture != null && !capture.FoxgloveLog_BeginCapture(topicIndex))
                    return false;

                var published = false;
                var recorded = false;
                try
                {
                    var suppressLiveOutputs = host?.SuppressLivePublishersForReplay == true;
                    var nowNs = host != null ? host.NowNs : fallbackNowNs;
                    if (!suppressLiveOutputs
                        && primaryContext.PublishPrimary
                        && _primaryBackend != null)
                    {
                        try
                        {
                            if (_primaryBackend.PublishPrimary(
                                    host,
                                    source,
                                    topicIndex,
                                    nowNs,
                                    in primaryContext))
                            {
                                published = true;
                            }
                        }
                        catch (Exception exception) when (TerunExceptionPolicy.IsRecoverable(exception))
                        {
                            WarnOnce(source, topicIndex, exception);
                        }
                    }

                    if (!suppressLiveOutputs
                        && host != null
                        && source is ITerunGeneratedTransportSource generatedSource)
                    {
                        var providerResult = PublishGeneratedTransports(
                            host,
                            generatedSource,
                            topicIndex,
                            info.Topic,
                            info.PublishTransportIds,
                            nowNs,
                            suppressedTransportId,
                            suppressedGeneration);
                        if (providerResult.AnyAccepted)
                            published = true;
                        if (providerResult.Rejected > 0
                            || providerResult.Unavailable > 0
                            || providerResult.Failed > 0)
                        {
                            var fanoutMessage = TerunGeneratedTransportFanout.FormatFailure(in providerResult);
                            var sourceType = source?.GetType().FullName ?? "unknown";
                            WarnOnce(
                                sourceType + "|" + topicIndex + "|TransportFanout",
                                sourceType + "|" + topicIndex + "|TransportFanout|" + fanoutMessage);
                        }
                    }

                    if (!suppressLiveOutputs && source is IFoxgloveTopicBusSource busSource)
                    {
                        var demanded = !(source is IFoxgloveTopicBusDemandSource demand)
                                       || demand.FoxgloveLog_HasBusSubscribers(topicIndex, _topicBus);
                        if (demanded)
                        {
                            busSource.FoxgloveLog_PublishToBus(topicIndex, _topicBus, nowNs);
                            published = true;
                        }
                    }

                    if (!suppressLiveOutputs
                        && source is IFoxgloveTopicObserverSource observers
                        && observers.FoxgloveLog_HasObservers(topicIndex, _topicBus))
                    {
                        observers.FoxgloveLog_PublishCapturedToObservers(topicIndex, _topicBus, nowNs);
                        published = true;
                    }

                    if (!suppressLiveOutputs
                        && _sinkRouter.HasSinks
                        && source is IFoxgloveTopicSinkSource sinks)
                    {
                        sinks.FoxgloveLog_PublishToSinks(topicIndex, _sinkRouter, nowNs);
                        published = true;
                    }

                    if (!suppressLiveOutputs
                        && primaryContext.RecordingReady
                        && _primaryBackend != null
                        && _primaryBackend.RecordAfterPublish(
                            host,
                            source,
                            topicIndex,
                            nowNs,
                            in primaryContext,
                            _warnExceptionCallback))
                    {
                        recorded = true;
                    }

                    return published
                           || (!HasSelectedPublishProviders(host, info) && recorded);
                }
                finally
                {
                    capture?.FoxgloveLog_EndCapture(topicIndex);
                }
            }
            catch (Exception exception) when (TerunExceptionPolicy.IsRecoverable(exception))
            {
                WarnOnce(source, topicIndex, exception);
                return false;
            }
        }

        private TerunGeneratedTransportFanoutResult PublishGeneratedTransports(
            ITerunHost host,
            ITerunGeneratedTransportSource generatedSource,
            int topicIndex,
            string topic,
            IReadOnlyList<string> explicitTransportIds,
            ulong nowNs,
            string suppressedTransportId,
            ulong suppressedGeneration)
        {
            var controller = _sessionController ?? _primaryBackend?.TryGetSessionController(host);
            if (controller != null)
            {
                return controller.PublishGeneratedTransports(
                    generatedSource,
                    topicIndex,
                    topic,
                    explicitTransportIds,
                    nowNs,
                    suppressLivePublishersForReplay: false,
                    suppressedTransportId,
                    suppressedGeneration);
            }

            var snapshot = host.ActiveTerunTransportSession;
            var policy = host.ActiveTerunPublishSessionPolicy;
            if (!ReferenceEquals(_syncedFallbackSnapshot, snapshot)
                || !ReferenceEquals(_syncedFallbackPolicy, policy))
            {
                _syncedFallbackSnapshot = snapshot;
                _syncedFallbackPolicy = policy;
                var inherited = snapshot?.InheritedPublishIds
                                ?? (policy != null && policy.SessionActive
                                    ? policy.PublishTransportIds
                                    : null);
                _fallbackCoordinator.SetSession(
                    snapshot,
                    inherited,
                    updateSnapshotInherited: false);
            }

            return _fallbackCoordinator.PublishGenerated(
                generatedSource,
                topicIndex,
                topic,
                explicitTransportIds,
                nowNs,
                suppressedTransportId,
                suppressedGeneration);
        }

        private float ResolveDefaultPublishRateHz(ITerunHost host)
        {
            var active = host?.ActiveTerunPublishSessionPolicy;
            if (active != null && active.SessionActive)
                return active.DefaultPublishRateHz;

            return _primaryBackend != null
                ? _primaryBackend.GetFallbackDefaultPublishRateHz(host)
                : 10f;
        }

        private TerunEncoding ResolveAdditiveSinkEncoding(ITerunHost host, FoxgloveLogTopicInfo info)
        {
            if (_primaryBackend != null)
                return _primaryBackend.ResolveAdditiveSinkEncoding(host, info);

            if (info.HasExplicitEncoding)
                return TerunEncodingResolver.ValidateProfileDefault(info.DeclaredEncoding);

            var active = host?.ActiveTerunPublishSessionPolicy;
            return active != null && active.SessionActive
                ? active.WebSocketEncoding
                : TerunEncoding.Protobuf;
        }

        private bool HasSelectedPublishProviders(ITerunHost host, FoxgloveLogTopicInfo info)
        {
            var ids = info.PublishTransportIds;
            if (ids != null)
                return ids.Count > 0;

            if (host == null)
                return false;

            var active = host.ActiveTerunPublishSessionPolicy;
            if (active != null && active.SessionActive)
                return active.PublishTransportIds.Count > 0;

            var fallback = _primaryBackend?.GetConfiguredFallbackPublishTransportIds(host);
            return fallback != null && fallback.Count > 0;
        }

        private void RegisterEntryContracts(SourceEntry entry, ITerunHost host)
        {
            for (var index = 0; index < entry.Contracts.Length; index++)
            {
                var contract = entry.Contracts[index];
                if (contract == null)
                    continue;

                var registration = _topicBus.Register(contract, entry.Origin);
                if (!registration.Accepted)
                {
                    WarnOnce(registration.Diagnostic);
                    continue;
                }

                if (contract.Visibility == TerunTopicVisibility.Exported
                    && !_sinkRouter.Register(
                        contract,
                        ResolveAdditiveSinkEncoding(host, entry.Topics[index])))
                {
                    _topicBus.Unregister(contract.Topic, entry.Origin);
                    WarnOnce("Topic sink contract conflict for '" + contract.Topic + "'.");
                    continue;
                }

                entry.Accepted[index] = true;
            }
        }

        private void ReleaseContracts(SourceEntry entry)
        {
            for (var index = 0; index < entry.Contracts.Length; index++)
            {
                if (!entry.Accepted[index] || entry.Contracts[index] == null)
                    continue;

                entry.Accepted[index] = false;
                var contract = entry.Contracts[index];
                _topicBus.Unregister(contract.Topic, entry.Origin);
                if (contract.Visibility == TerunTopicVisibility.Exported)
                    _sinkRouter.Unregister(contract.Topic);
            }
        }

        private static TerunTopicContract FallbackContract(FoxgloveLogTopicInfo info)
            => new TerunTopicContract(
                info.Topic,
                string.Empty,
                info.HasExplicitEncoding
                    ? TerunEncodingResolver.ToProtocolEncoding(info.DeclaredEncoding)
                    : "json",
                string.Empty,
                string.Empty,
                TerunTopicVisibility.Exported,
                TerunTopicWriterPolicy.SingleWriter);

        internal void WarnOnce(object source, int topicIndex, Exception exception)
        {
            var sourceType = source?.GetType().FullName ?? "unknown";
            var exceptionType = exception?.GetType().FullName ?? typeof(Exception).FullName;
            var key = sourceType + "|" + topicIndex + "|" + exceptionType;
            var message = key + "|" + (exception?.Message ?? string.Empty);
            WarnOnce(key, message);
        }

        internal void WarnOnce(string message)
            => WarnOnce(message, message);

        internal void WarnOnce(string key, string message)
        {
            if (string.IsNullOrWhiteSpace(key))
                return;

            lock (_reportedFailures)
            {
                if (!_reportedFailures.Add(key))
                    return;

                _reportedFailureOrder.Enqueue(key);
                if (_reportedFailureOrder.Count > MaximumReportedFailures)
                    _reportedFailures.Remove(_reportedFailureOrder.Dequeue());
            }

            _warn?.Invoke("[Terun] " + message);
        }

        internal int ReportedFailureCount
        {
            get
            {
                lock (_reportedFailures)
                    return _reportedFailures.Count;
            }
        }

        private sealed class NeutralPublishSourceAdapter : ITerunPublishSourceAdapter
        {
            internal static readonly NeutralPublishSourceAdapter Instance =
                new NeutralPublishSourceAdapter();

            public bool IsAlive(object source) => source != null;
            public bool IsEnabled(object source) => true;

            public int GetTopicCount(object source)
                => source is ITerunPublishSource publishSource
                    ? publishSource.Terun_TopicCount
                    : 0;

            public FoxgloveLogTopicInfo GetTopic(object source, int index)
                => source is ITerunPublishSource publishSource
                    ? publishSource.Terun_GetTopic(index)
                    : default;

            public string GetFallbackOrigin(object source)
            {
                var type = source.GetType();
                return (type.FullName ?? type.Name) + ":" + source.GetHashCode();
            }
        }

        private sealed class SourceEntry
        {
            internal SourceEntry(
                object source,
                FoxgloveLogTopicInfo[] topics,
                FixedRatePublishState[] timers,
                bool[] accepted,
                TerunTopicContract[] contracts,
                string origin)
            {
                Source = source;
                Topics = topics;
                Timers = timers;
                Accepted = accepted;
                Contracts = contracts;
                Origin = origin;
            }

            internal object Source { get; }
            internal FoxgloveLogTopicInfo[] Topics { get; }
            internal FixedRatePublishState[] Timers { get; }
            internal bool[] Accepted { get; }
            internal TerunTopicContract[] Contracts { get; }
            internal string Origin { get; }
            internal bool Detached { get; set; }
        }

        private readonly struct DeferredTrigger
        {
            internal DeferredTrigger(object source, int topicIndex)
            {
                Source = source;
                TopicIndex = topicIndex;
            }

            internal object Source { get; }
            internal int TopicIndex { get; }
        }
    }
}
