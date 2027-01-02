// Copyright (c) 2026 Jianbin Liu and Unity2Foxglove contributors.
// SPDX-License-Identifier: Apache-2.0
//
// Module: Tests/Unit/Terun
// Purpose: Behavioral tests for Plan 244 Stage 2 P2 (ITerunHost, TerunDefaultTransportRegistry, TerunTransportSessionController, and TerunPublishLoop).

using System;
using System.Collections.Generic;
using System.Linq;
using Terun;
using Terun.Core;
using Terun.Foxglove;
using Xunit;

namespace Unity.FoxgloveSDK.UnitTests.Terun
{
    [Trait("Domain", "Terun")]
    public sealed class TerunHostSessionLoopTests
    {
        [Fact]
        public void SingleSampleCaptureDeliversSameValueAndTimestampToPrimaryBackendAndFakeRos2Transport()
        {
            var defaults = new TerunDefaultTransportRegistry();
            var ros2Id = new TerunTransportId("fake.ros2");
            var ros2Provider = new FakeGeneratedTransportProvider(ros2Id);
            var host = new FakeTerunHost(defaults);
            host.RegisterTerunTransportProvider(ros2Provider);
            Assert.True(host.BeginSession(new[] { ros2Id.Value }, defaultRateHz: 10f));

            var source = new FakeGeneratedSource("/robot/speed", TerunPolicy.FixedRate, hz: 10f);
            var primaryBackend = new FakePrimaryBackend(host.Controller, (h, s, idx, nowNs) =>
            {
                // Mutate live value and host clock mid-fanout to prove secondary transport
                // receives the already-captured value and the exact same single timestamp.
                source.LiveValue = 9999.0d;
                host.NowNs = 9_999_999_999UL;
            });
            var loop = new TerunPublishLoop(primaryBackend: primaryBackend);
            loop.RegisterSource(source, host);

            host.NowNs = 1_234_567_890UL;
            source.LiveValue = 42.5d;
            loop.Tick(host, gameTimeSeconds: 0.0, realtimeSeconds: 0.0);

            Assert.Equal(1, source.BeginCaptureCount);
            Assert.Equal(1, source.EndCaptureCount);
            var primarySample = Assert.Single(primaryBackend.Samples);
            var ros2Sample = Assert.Single(ros2Provider.Samples);
            Assert.Equal(42.5d, primarySample.Value);
            Assert.Equal(42.5d, ros2Sample.Value);
            Assert.Equal(1_234_567_890UL, primarySample.TimestampNs);
            Assert.Equal(1_234_567_890UL, ros2Sample.TimestampNs);
            Assert.Equal("/robot/speed", primarySample.Topic);
            Assert.Equal("/robot/speed", ros2Sample.Topic);
            Assert.Equal(1UL, ros2Sample.CaptureSequence);

            host.NowNs = 2_000_000_000UL;
            source.LiveValue = 99.25d;
            loop.Tick(host, gameTimeSeconds: 0.2, realtimeSeconds: 0.2);

            Assert.Equal(2, source.BeginCaptureCount);
            Assert.Equal(2, source.EndCaptureCount);
            Assert.Equal(2, primaryBackend.Samples.Count);
            Assert.Equal(2, ros2Provider.Samples.Count);
            Assert.Equal(99.25d, primaryBackend.Samples[1].Value);
            Assert.Equal(99.25d, ros2Provider.Samples[1].Value);
            Assert.Equal(2_000_000_000UL, primaryBackend.Samples[1].TimestampNs);
            Assert.Equal(2_000_000_000UL, ros2Provider.Samples[1].TimestampNs);
        }

        [Fact]
        public void StoppingOrFailingPrimaryOrRos2BackendLeavesOtherBackendUnaffected()
        {
            var defaults = new TerunDefaultTransportRegistry();
            var ros2Id = new TerunTransportId("fake.ros2.iso");
            var ros2Provider = new FakeGeneratedTransportProvider(ros2Id);
            var warnings = new List<string>();

            var host = new FakeTerunHost(defaults);
            host.RegisterTerunTransportProvider(ros2Provider);
            Assert.True(host.BeginSession(new[] { ros2Id.Value }, defaultRateHz: 10f));

            var source = new FakeGeneratedSource("/robot/temp", TerunPolicy.FixedRate, hz: 10f);
            var primaryBackend = new FakePrimaryBackend(host.Controller);
            var loop = new TerunPublishLoop(primaryBackend: primaryBackend, warn: warnings.Add);
            loop.RegisterSource(source, host);

            // 1. Primary throws in PublishPrimary; ROS 2 backend and bus must still receive the sample.
            primaryBackend.ThrowOnPublish = true;
            host.NowNs = 100UL;
            source.LiveValue = 11.0d;
            loop.Tick(host, 0.0, 0.0);

            Assert.Empty(primaryBackend.Samples);
            var ros2First = Assert.Single(ros2Provider.Samples);
            Assert.Equal(11.0d, ros2First.Value);
            Assert.Equal(100UL, ros2First.TimestampNs);
            Assert.Equal(1, source.BusPublishCount);
            Assert.Contains(warnings, w => w.Contains("Injected primary publish fault", StringComparison.Ordinal));

            // 2. Primary throws in PrepareCapture; ROS 2 backend must still receive next sample.
            primaryBackend.ThrowOnPublish = false;
            primaryBackend.ThrowOnPrepare = true;
            host.NowNs = 150UL;
            source.LiveValue = 15.0d;
            loop.Tick(host, 0.2, 0.2);

            Assert.Empty(primaryBackend.Samples);
            Assert.Equal(2, ros2Provider.Samples.Count);
            Assert.Equal(15.0d, ros2Provider.Samples[1].Value);
            Assert.Equal(150UL, ros2Provider.Samples[1].TimestampNs);

            // 3. Primary stops (does not publish); ROS 2 still receives sample.
            primaryBackend.ThrowOnPrepare = false;
            primaryBackend.Stopped = true;
            host.NowNs = 200UL;
            source.LiveValue = 22.0d;
            loop.Tick(host, 0.4, 0.4);

            Assert.Empty(primaryBackend.Samples);
            Assert.Equal(3, ros2Provider.Samples.Count);
            Assert.Equal(22.0d, ros2Provider.Samples[2].Value);

            // 4. ROS 2 throws on publish while primary is running; primary receives sample & diagnostics record ROS 2 fault.
            primaryBackend.Stopped = false;
            ros2Provider.ThrowOnPublish = true;
            host.NowNs = 300UL;
            source.LiveValue = 33.0d;
            loop.Tick(host, 0.6, 0.6);

            var primaryReceived = Assert.Single(primaryBackend.Samples);
            Assert.Equal(33.0d, primaryReceived.Value);
            Assert.Equal(300UL, primaryReceived.TimestampNs);
            Assert.Equal(3, ros2Provider.Samples.Count);
            Assert.Contains(warnings, w => w.Contains(ros2Id.Value, StringComparison.Ordinal));
            Assert.Contains(
                TerunProviderDiagnostics.Snapshot(host.ActiveTerunTransportSession.Generation),
                d => d.ProviderId == ros2Id.Value && d.Topic == "/robot/temp");

            // 5. ROS 2 stops (returns Unavailable); primary still receives next sample.
            ros2Provider.ThrowOnPublish = false;
            ros2Provider.Stopped = true;
            host.NowNs = 400UL;
            source.LiveValue = 44.0d;
            loop.Tick(host, 0.8, 0.8);

            Assert.Equal(2, primaryBackend.Samples.Count);
            Assert.Equal(44.0d, primaryBackend.Samples[1].Value);
            Assert.Equal(3, ros2Provider.Samples.Count);
        }

        [Fact]
        public void SuppressLivePublishersForReplayStopsPrimaryBackendRos2BusSinksAndTrigger()
        {
            var defaults = new TerunDefaultTransportRegistry();
            var ros2Id = new TerunTransportId("fake.ros2");
            var ros2Provider = new FakeGeneratedTransportProvider(ros2Id);

            var host = new FakeTerunHost(defaults);
            host.RegisterTerunTransportProvider(ros2Provider);
            Assert.True(host.BeginSession(new[] { ros2Id.Value }, defaultRateHz: 10f));

            var source = new FakeGeneratedSource("/robot/pose", TerunPolicy.FixedRate, hz: 10f);
            var triggerSource = new FakeGeneratedSource("/robot/event", TerunPolicy.Trigger, hz: 0f);
            var primaryBackend = new FakePrimaryBackend(host.Controller);
            var loop = new TerunPublishLoop(primaryBackend: primaryBackend);
            loop.RegisterSource(source, host);
            loop.RegisterSource(triggerSource, host);

            var sinkCount = 0;
            loop.TopicSinkRouter.AddSink(new CallbackTopicSink(() => sinkCount++));

            host.SuppressLivePublishersForReplay = true;
            host.NowNs = 500UL;
            source.LiveValue = 7.0d;
            loop.Tick(host, 0.0, 0.0);
            Assert.False(loop.Trigger(host, triggerSource, 0));

            Assert.Empty(primaryBackend.Samples);
            Assert.Empty(ros2Provider.Samples);
            Assert.Equal(0, source.BusPublishCount);
            Assert.Equal(0, sinkCount);
            Assert.Equal(1, source.EndCaptureCount);
            Assert.Equal(1, triggerSource.EndCaptureCount);

            // Disabling replay suppression resumes delivery to both backends, bus, sinks, and Trigger.
            host.SuppressLivePublishersForReplay = false;
            host.NowNs = 600UL;
            source.LiveValue = 8.0d;
            loop.Tick(host, 0.2, 0.2);
            triggerSource.LiveValue = 9.0d;
            Assert.True(loop.Trigger(host, triggerSource, 0));

            Assert.Equal(2, primaryBackend.Samples.Count);
            Assert.Equal(2, ros2Provider.Samples.Count);
            Assert.Equal(8.0d, primaryBackend.Samples[0].Value);
            Assert.Equal(8.0d, ros2Provider.Samples[0].Value);
            Assert.Equal(600UL, primaryBackend.Samples[0].TimestampNs);
            Assert.Equal(600UL, ros2Provider.Samples[0].TimestampNs);
            Assert.Equal(9.0d, primaryBackend.Samples[1].Value);
            Assert.Equal(9.0d, ros2Provider.Samples[1].Value);
            Assert.Equal(1, source.BusPublishCount);
            Assert.Equal(2, sinkCount);
        }

        [Fact]
        public void TriggerChangeDeferredQueueingDetachReattachRebindAndCapturePairingHold()
        {
            var defaults = new TerunDefaultTransportRegistry();
            var backendId = new TerunTransportId("fake.backend");
            var provider = new FakeGeneratedTransportProvider(backendId);
            var host = new FakeTerunHost(defaults);
            host.RegisterTerunTransportProvider(provider);
            Assert.True(host.BeginSession(new[] { backendId.Value }, defaultRateHz: 10f));

            var loop = new TerunPublishLoop(sessionController: host.Controller);
            var fixedSource = new FakeGeneratedSource("/fixed", TerunPolicy.FixedRate, hz: 10f);
            var triggerSource = new FakeGeneratedSource("/events/click", TerunPolicy.Trigger, hz: 0f);
            var deferredAdded = new FakeGeneratedSource("/deferred/add", TerunPolicy.FixedRate, hz: 10f);
            var reentrantTriggered = new FakeGeneratedSource("/deferred/trig", TerunPolicy.Trigger, hz: 0f);

            // Trigger auto-registers an unregistered Trigger source and rejects FixedRate sources.
            host.NowNs = 1000UL;
            triggerSource.LiveValue = 5.0d;
            Assert.True(loop.Trigger(host, triggerSource, 0));
            Assert.Single(provider.Samples);
            loop.RegisterSource(fixedSource, host);
            Assert.False(loop.Trigger(host, fixedSource, 0));

            // Re-entrant Tick (no-op), QueueAdd, QueueRemove, Trigger, and DetachAllSources + QueueAdd during iteration.
            var firedCallback = false;
            var detachSource = new FakeGeneratedSource("/detach/reattach", TerunPolicy.FixedRate, hz: 10f);
            var preserved = new List<object>();
            TerunPublishLoop reentrantLoop = null;
            var primary = new FakePrimaryBackend(host.Controller, (h, s, idx, ts) =>
            {
                if (!firedCallback && ReferenceEquals(s, detachSource))
                {
                    firedCallback = true;
                    // Re-entrant Tick must safely no-op.
                    reentrantLoop.Tick(host, 0.1, 0.1);
                    // Detach all sources and immediately re-queue detachSource (simulating OnDisable -> OnEnable mid-Tick).
                    reentrantLoop.DetachAllSources(preserved);
                    reentrantLoop.QueueAdd(detachSource, host);
                    reentrantLoop.QueueAdd(deferredAdded, host);
                    Assert.False(reentrantLoop.Trigger(host, reentrantTriggered, 0));
                }
            });
            reentrantLoop = new TerunPublishLoop(primaryBackend: primary, sessionController: host.Controller);
            reentrantLoop.RegisterSource(detachSource, host);

            host.NowNs = 1500UL;
            detachSource.LiveValue = 1.0d;
            reentrantTriggered.LiveValue = 77.0d;
            reentrantLoop.Tick(host, 0.0, 0.0);

            Assert.True(firedCallback);
            Assert.Contains(detachSource, preserved);
            Assert.Contains(provider.Samples, s => s.Topic == "/deferred/trig" && s.Value == 77.0d);

            // Next tick proves detachSource was NOT zombified and deferredAdded is active.
            host.NowNs = 2500UL;
            detachSource.LiveValue = 2.0d;
            deferredAdded.LiveValue = 3.0d;
            reentrantLoop.Tick(host, 0.5, 0.5);
            Assert.Contains(provider.Samples, s => s.Topic == "/detach/reattach" && s.Value == 2.0d && s.TimestampNs == 2500UL);
            Assert.Contains(provider.Samples, s => s.Topic == "/deferred/add" && s.Value == 3.0d && s.TimestampNs == 2500UL);

            // RebindRouting migrates active contracts cleanly so new sink router receives publishes.
            var newBus = new TerunTopicBus();
            var newRouter = new TerunTopicSinkRouter();
            var newSinkHits = 0;
            newRouter.AddSink(new CallbackTopicSink(() => newSinkHits++));
            reentrantLoop.RebindRouting(newBus, newRouter, host);
            host.NowNs = 3500UL;
            reentrantLoop.Tick(host, 1.0, 1.0);
            Assert.True(newSinkHits > 0);
            Assert.True(newBus.IsRegistered(detachSource.FoxgloveLog_GetContract(0), detachSource.FoxgloveLog_Origin));

            // Change policy: MarkPublished only runs when publish actually succeeds.
            var changeSource = new FakeGeneratedSource("/state/flag", TerunPolicy.Change, hz: 0f);
            loop.RegisterSource(changeSource, host);
            changeSource.ShouldPublishFlag = true;
            host.SuppressLivePublishersForReplay = true;
            host.NowNs = 2000UL;
            loop.Tick(host, 0.1, 0.1);
            Assert.Equal(0, changeSource.MarkPublishedCount);

            host.SuppressLivePublishersForReplay = false;
            host.NowNs = 3000UL;
            loop.Tick(host, 0.2, 0.2);
            Assert.Equal(1, changeSource.MarkPublishedCount);

            // EndCapture must always pair with BeginCapture even if host.SuppressLivePublishersForReplay throws.
            var throwingHost = new ThrowingReplayHost();
            var captureSource = new FakeGeneratedSource("/capture/pair", TerunPolicy.Trigger, hz: 0f);
            loop.RegisterSource(captureSource, host);
            Assert.False(loop.Trigger(throwingHost, captureSource, 0));
            Assert.Equal(1, captureSource.BeginCaptureCount);
            Assert.Equal(1, captureSource.EndCaptureCount);
        }

        [Fact]
        public void PublishLoopWarnOnceDeduplicatesBoundsTo256AndEvictsFifo()
        {
            var warnings = new List<string>();
            var loop = new TerunPublishLoop(warn: warnings.Add);
            var source = new FakeGeneratedSource("/warn/test", TerunPolicy.FixedRate, hz: 10f);

            loop.WarnOnce(source, 3, new InvalidOperationException("first"));
            loop.WarnOnce(source, 3, new InvalidOperationException("second"));
            Assert.Equal(1, loop.ReportedFailureCount);
            Assert.Single(warnings);

            for (var index = 0; index < 300; index++)
                loop.WarnOnce("key-" + index, "msg-" + index);

            Assert.Equal(256, loop.ReportedFailureCount);
            var beforeCount = warnings.Count;

            // Most recent key is still deduplicated.
            loop.WarnOnce("key-299", "msg-299-dup");
            Assert.Equal(beforeCount, warnings.Count);

            // Oldest evicted key is accepted again.
            loop.WarnOnce("key-0", "msg-0-again");
            Assert.Equal(beforeCount + 1, warnings.Count);
            Assert.Equal(256, loop.ReportedFailureCount);
        }

        [Fact]
        public void HighFrequencyPublishLoopTickHasZeroIdleAllocationsAndTightActiveAllocationBound()
        {
            var defaults = new TerunDefaultTransportRegistry();
            var backendId = new TerunTransportId("fake.perf");
            var provider = new FakeGeneratedTransportProvider(backendId, recordSamples: false);
            var host = new FakeTerunHost(defaults);
            host.RegisterTerunTransportProvider(provider);
            Assert.True(host.BeginSession(new[] { backendId.Value }, defaultRateHz: 10f));

            var source = new FakeGeneratedSource("/perf/value", TerunPolicy.FixedRate, hz: 10f);
            var loop = new TerunPublishLoop(sessionController: host.Controller);
            loop.RegisterSource(source, host);

            // Warm up JIT and dictionaries.
            for (var i = 0; i < 64; i++)
            {
                host.NowNs = (ulong)(i + 1) * 100_000_000UL;
                source.LiveValue = i;
                loop.Tick(host, i * 0.1, i * 0.1);
            }

            // 1. Non-due ticks must allocate strictly 0 bytes.
            var idleStart = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 500; i++)
                loop.Tick(host, 6.31, 6.31);
            var idleAllocated = GC.GetAllocatedBytesForCurrentThread() - idleStart;
            Assert.Equal(0L, idleAllocated);

            // 2. Active due ticks must stay tightly bounded (only the small TerunGeneratedTransportTargetResult[1] array).
            var beforeCount = provider.PublishCount;
            var activeStart = GC.GetAllocatedBytesForCurrentThread();
            const int iterations = 2000;
            for (var i = 64; i < 64 + iterations; i++)
            {
                host.NowNs = (ulong)(i + 1) * 100_000_000UL;
                source.LiveValue = i;
                loop.Tick(host, i * 0.1, i * 0.1);
            }
            var activeAllocated = GC.GetAllocatedBytesForCurrentThread() - activeStart;

            Assert.Equal(iterations, provider.PublishCount - beforeCount);
            Assert.True(
                activeAllocated <= iterations * 96L,
                $"Expected tightly bounded hot-path allocations (<= 96 B/tick), observed {activeAllocated} bytes over {iterations} ticks.");
        }

        private sealed class ThrowingReplayHost : ITerunHost
        {
            public TerunTransportRegistrationResult RegisterTerunTransportProvider(ITerunTransportProvider provider)
                => TerunTransportRegistrationResult.Added;
            public bool UnregisterTerunTransportProvider(ITerunTransportProvider provider) => false;
            public TerunTransportSessionSnapshot ActiveTerunTransportSession => null;
            public TerunPublishSessionPolicy ActiveTerunPublishSessionPolicy => TerunPublishSessionPolicy.Disabled(0);
            public event Action<TerunPublishSessionPolicy> TerunPublishSessionChanged { add { } remove { } }
            public TerunSubscriptionSessionPolicy ActiveTerunSubscriptionSessionPolicy => TerunSubscriptionSessionPolicy.Disabled(0);
            public event Action<TerunSubscriptionSessionPolicy> TerunSubscriptionSessionChanged { add { } remove { } }
            public bool SuppressLivePublishersForReplay => throw new InvalidOperationException("Host disposed.");
            public bool FollowsGameTime => false;
            public ulong NowNs => 0UL;
        }

        private sealed class FakePrimaryBackend : ITerunPublishLoopPrimaryBackend
        {
            private readonly TerunTransportSessionController _controller;
            private readonly Action<ITerunHost, object, int, ulong> _onPublish;

            public FakePrimaryBackend(
                TerunTransportSessionController controller,
                Action<ITerunHost, object, int, ulong> onPublish = null)
            {
                _controller = controller;
                _onPublish = onPublish;
            }

            public bool ThrowOnPrepare { get; set; }
            public bool ThrowOnPublish { get; set; }
            public bool Stopped { get; set; }
            public List<ObservedSample> Samples { get; } = new List<ObservedSample>();

            public TerunEncoding ResolveAdditiveSinkEncoding(ITerunHost host, FoxgloveLogTopicInfo info)
                => TerunEncoding.Protobuf;

            public IReadOnlyList<TerunTransportId> GetConfiguredFallbackPublishTransportIds(ITerunHost host)
                => Array.Empty<TerunTransportId>();

            public float GetFallbackDefaultPublishRateHz(ITerunHost host) => 10f;

            public TerunTransportSessionController TryGetSessionController(ITerunHost host)
                => _controller;

            public TerunPublishPrimaryContext PrepareCapture(
                ITerunHost host,
                object source,
                int topicIndex,
                FoxgloveLogTopicInfo info,
                string suppressedTransportId,
                ulong suppressedGeneration,
                Action<object, int, Exception> warnOnce)
            {
                if (ThrowOnPrepare)
                    throw new InvalidOperationException("Injected primary prepare fault.");
                return new TerunPublishPrimaryContext(publishPrimary: !Stopped, recordingReady: false, state: info.Topic);
            }

            public bool PublishPrimary(
                ITerunHost host,
                object source,
                int topicIndex,
                ulong nowNs,
                in TerunPublishPrimaryContext context)
            {
                if (ThrowOnPublish)
                    throw new InvalidOperationException("Injected primary publish fault.");
                if (Stopped)
                    return false;

                var value = source is ITerunGeneratedTransportSource gen
                    && gen.TerunTransport_GetMember(topicIndex) is TerunGeneratedMemberAccess<double> typed
                    ? typed.Read()
                    : double.NaN;
                Samples.Add(new ObservedSample((string)context.State, value, nowNs, 0UL));
                _onPublish?.Invoke(host, source, topicIndex, nowNs);
                return true;
            }

            public bool RecordAfterPublish(
                ITerunHost host,
                object source,
                int topicIndex,
                ulong nowNs,
                in TerunPublishPrimaryContext context,
                Action<object, int, Exception> warnOnce)
                => false;
        }

        private sealed class FakeTerunHost : ITerunHost
        {
            private readonly TerunTransportSessionController _controller;

            public FakeTerunHost(TerunDefaultTransportRegistry defaults)
            {
                _controller = new TerunTransportSessionController(defaults);
            }

            public TerunTransportSessionController Controller => _controller;

            public TerunTransportRegistrationResult RegisterTerunTransportProvider(
                ITerunTransportProvider provider)
                => _controller.RegisterProvider(provider);

            public bool UnregisterTerunTransportProvider(ITerunTransportProvider provider)
                => _controller.UnregisterProvider(provider);

            public TerunTransportSessionSnapshot ActiveTerunTransportSession =>
                _controller.ActiveTransportSession;

            public TerunPublishSessionPolicy ActiveTerunPublishSessionPolicy =>
                _controller.ActivePublishSessionPolicy;

            public event Action<TerunPublishSessionPolicy> TerunPublishSessionChanged
            {
                add => _controller.PublishSessionChanged += value;
                remove => _controller.PublishSessionChanged -= value;
            }

            public TerunSubscriptionSessionPolicy ActiveTerunSubscriptionSessionPolicy =>
                _controller.ActiveSubscriptionSessionPolicy;

            public event Action<TerunSubscriptionSessionPolicy> TerunSubscriptionSessionChanged
            {
                add => _controller.SubscriptionSessionChanged += value;
                remove => _controller.SubscriptionSessionChanged -= value;
            }

            public bool SuppressLivePublishersForReplay { get; set; }
            public bool FollowsGameTime { get; set; }
            public ulong NowNs { get; set; }

            public bool BeginSession(string[] publishIds, float defaultRateHz)
            {
                if (!_controller.BeginTransportSessionIfNeeded(
                        publishIds,
                        subscriptionsEnabled: false,
                        configuredSubscribeTransportId: null))
                {
                    return false;
                }

                _controller.BeginPublishSessionIfNeeded(
                    _controller.ResolvePublishTransportIds(publishIds),
                    TerunEncoding.Protobuf,
                    defaultRateHz);
                return true;
            }
        }

        private readonly struct ObservedSample
        {
            public ObservedSample(string topic, double value, ulong timestampNs, ulong captureSequence)
            {
                Topic = topic;
                Value = value;
                TimestampNs = timestampNs;
                CaptureSequence = captureSequence;
            }

            public string Topic { get; }
            public double Value { get; }
            public ulong TimestampNs { get; }
            public ulong CaptureSequence { get; }
        }

        private sealed class FakeGeneratedTransportProvider : ITerunTransportProvider
        {
            private readonly bool _recordSamples;

            public FakeGeneratedTransportProvider(TerunTransportId id, bool recordSamples = true)
            {
                Id = id;
                _recordSamples = recordSamples;
            }

            public TerunTransportId Id { get; }
            public TerunTransportCapabilities Capabilities => TerunTransportCapabilities.Publish;
            public TerunTransportLifecycleState LifecycleState => TerunTransportLifecycleState.Available;
            public bool ThrowOnPublish { get; set; }
            public bool Stopped { get; set; }
            public List<ObservedSample> Samples { get; } = new List<ObservedSample>();
            public int PublishCount { get; private set; }

            public bool TryCaptureSession(
                ulong generation,
                out ITerunTransportSession session,
                out string reason)
            {
                session = new Session(this, generation, _recordSamples);
                reason = string.Empty;
                return true;
            }

            private sealed class Session : ITerunTransportSession, ITerunGeneratedTransportSession
            {
                private readonly FakeGeneratedTransportProvider _owner;
                private readonly bool _recordSamples;

                public Session(FakeGeneratedTransportProvider owner, ulong generation, bool recordSamples)
                {
                    _owner = owner;
                    Generation = generation;
                    _recordSamples = recordSamples;
                }

                public TerunTransportId Id => _owner.Id;
                public TerunTransportCapabilities Capabilities => TerunTransportCapabilities.Publish;
                public ulong Generation { get; }

                public TerunTransportPublishResult Publish(in TerunTransportPublishRoute route)
                    => TerunTransportPublishResult.Rejected("Generated-only test transport.");

                public TerunTransportSubscribeResult Subscribe(in TerunTransportSubscribeRoute route)
                    => TerunTransportSubscribeResult.Unavailable("Subscribe not supported.");

                public TerunTransportPublishResult PublishGenerated(
                    in TerunGeneratedTransportPublishRequest request)
                {
                    if (_owner.ThrowOnPublish)
                        throw new InvalidOperationException("Injected backend fault.");
                    if (_owner.Stopped)
                        return TerunTransportPublishResult.Unavailable("Backend stopped.");

                    var member = request.Source.TerunTransport_GetMember(request.TopicIndex);
                    var value = member is TerunGeneratedMemberAccess<double> typed
                        ? typed.Read()
                        : double.NaN;
                    _owner.PublishCount++;
                    if (_recordSamples)
                    {
                        _owner.Samples.Add(new ObservedSample(
                            request.Topic,
                            value,
                            request.LogTimeNs,
                            request.CaptureSequence));
                    }

                    return TerunTransportPublishResult.Accepted();
                }

                public void Dispose() { }
            }
        }

        private sealed class FakeGeneratedSource :
            ITerunPublishSource,
            IFoxgloveTopicContractSource,
            IFoxglovePublishCaptureSource,
            ITerunGeneratedTransportSource,
            IFoxgloveTopicBusSource,
            IFoxgloveTopicSinkSource,
            IFoxgloveLogPolicySource
        {
            private readonly FoxgloveLogTopicInfo _topicInfo;
            private readonly TerunTopicContract _contract;
            private readonly TerunGeneratedMemberAccess<double> _memberAccess;
            private readonly byte[] _sinkPayload = { 1, 2, 3, 4 };
            private double _capturedValue;
            private ulong _captureSequence;

            public FakeGeneratedSource(string topic, TerunPolicy policy, float hz)
            {
                _topicInfo = new FoxgloveLogTopicInfo(
                    topic,
                    hz,
                    policy,
                    tolerance: 0f,
                    flow: TerunFlow.Publish,
                    publishTransportIds: null,
                    subscribeTransportId: null,
                    declaredEncoding: (TerunEncoding)0,
                    hasExplicitEncoding: false,
                    deliveryPolicy: TerunDeliveryPolicy.ProviderDefault,
                    hasExplicitDeliveryPolicy: false,
                    hasExplicitHz: hz > 0f);
                _contract = new TerunTopicContract(
                    topic,
                    "Test.Double",
                    "json",
                    "hash-double",
                    "schema-double",
                    TerunTopicVisibility.Exported,
                    TerunTopicWriterPolicy.SingleWriter);
                _memberAccess = new TerunGeneratedMemberAccess<double>(
                    "FakeGeneratedSource.LiveValue",
                    () => _capturedValue);
            }

            public double LiveValue { get; set; }
            public int BeginCaptureCount { get; private set; }
            public int EndCaptureCount { get; private set; }
            public int BusPublishCount { get; private set; }
            public bool ShouldPublishFlag { get; set; } = true;
            public int MarkPublishedCount { get; private set; }

            public int Terun_TopicCount => 1;
            public FoxgloveLogTopicInfo Terun_GetTopic(int index) => _topicInfo;
            public string FoxgloveLog_Origin => "fake.source:" + _topicInfo.Topic;
            public TerunTopicContract FoxgloveLog_GetContract(int index) => _contract;

            public bool FoxgloveLog_BeginCapture(int topicIndex)
            {
                BeginCaptureCount++;
                _capturedValue = LiveValue;
                _captureSequence++;
                return true;
            }

            public void FoxgloveLog_EndCapture(int topicIndex)
            {
                EndCaptureCount++;
            }

            public int TerunTransport_MemberCount => 1;

            public ITerunGeneratedMemberAccess TerunTransport_GetMember(int index)
                => index == 0 ? _memberAccess : null;

            public ulong TerunTransport_GetCaptureSequence(int topicIndex) => _captureSequence;

            public void FoxgloveLog_PublishToBus(int topicIndex, TerunTopicBus bus, ulong nowNs)
            {
                BusPublishCount++;
            }

            public void FoxgloveLog_PublishToSinks(
                int topicIndex,
                TerunTopicSinkRouter router,
                ulong nowNs)
            {
                router.PublishCompatible(_contract, TerunEncoding.Protobuf, nowNs, _sinkPayload, FoxgloveLog_Origin);
            }

            public bool FoxgloveLog_ShouldPublish(int topicIndex, double nowSeconds)
                => ShouldPublishFlag;

            public void FoxgloveLog_MarkPublished(int topicIndex, double nowSeconds)
                => MarkPublishedCount++;
        }

        private sealed class CallbackTopicSink : ITerunTopicSink
        {
            private readonly Action _onPublish;

            public CallbackTopicSink(Action onPublish)
            {
                _onPublish = onPublish;
            }

            public string Name => "fake.sink";
            public TerunTopicSinkCapabilities Capabilities => TerunTopicSinkCapabilities.Test;
            public void Register(TerunTopicContract contract) { }

            public void Publish(
                TerunTopicContract contract,
                ulong timestampNs,
                byte[] payload,
                string origin)
            {
                _onPublish();
            }

            public void Flush() { }
            public void Dispose() { }
        }
    }
}
