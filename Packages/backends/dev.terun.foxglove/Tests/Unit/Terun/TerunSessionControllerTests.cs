// Copyright (c) 2026 Jianbin Liu and Unity2Foxglove contributors.
// SPDX-License-Identifier: Apache-2.0
//
// Module: Tests/Unit/Terun
// Purpose: Behavioral tests for TerunDefaultTransportRegistry and TerunTransportSessionController.

using System;
using System.Collections.Generic;
using Terun;
using Terun.Core;
using Terun.Foxglove;
using Xunit;

namespace Unity.FoxgloveSDK.UnitTests.Terun
{
    [Trait("Domain", "Terun")]
    public sealed class TerunSessionControllerTests
    {
        [Fact]
        public void NoRegisteredBackendYieldsEmptyDefaultOutputsAndNeverFallsBackToFoxgloveWebSocket()
        {
            var emptyDefaults = new TerunDefaultTransportRegistry();
            Assert.Empty(emptyDefaults.GetDefaultPublishTransportIds());
            Assert.Empty(emptyDefaults.GetDefaultPublishTransportIdStrings());
            Assert.False(emptyDefaults.TryGetDefaultSubscribeTransportId(out var subscribeId));
            Assert.Equal(default, subscribeId);
            Assert.False(emptyDefaults.SupportsTerunEncoding(FoxgloveWebSocketTransport.TransportId));
            Assert.False(emptyDefaults.SupportsTerunEncoding(default));

            var controller = new TerunTransportSessionController(emptyDefaults);
            var resolvedPublish = controller.ResolvePublishTransportIds(configuredPublishTransportIds: null);
            Assert.Empty(resolvedPublish);
            Assert.DoesNotContain(FoxgloveWebSocketTransport.TransportId, resolvedPublish);
            Assert.Equal(default, controller.ResolveSubscribeTransportId(configuredSubscribeTransportId: null));

            // Subscriptions enabled with no default subscribe transport must fail closed.
            Assert.False(controller.BeginTransportSessionIfNeeded(
                configuredPublishTransportIds: null,
                subscriptionsEnabled: true,
                configuredSubscribeTransportId: null));
            Assert.NotNull(controller.LastCaptureError);
            Assert.Null(controller.ActiveTransportSession);

            // Without subscriptions, empty default outputs capture an empty session cleanly.
            Assert.True(controller.BeginTransportSessionIfNeeded(
                configuredPublishTransportIds: null,
                subscriptionsEnabled: false,
                configuredSubscribeTransportId: null));
            Assert.NotNull(controller.ActiveTransportSession);
            Assert.Null(controller.LastCaptureError);
            Assert.Empty(controller.ActiveTransportSession.PublishTransportIds);
            Assert.DoesNotContain(
                FoxgloveWebSocketTransport.TransportId,
                controller.ActiveTransportSession.PublishTransportIds);

            var publishPolicy = controller.BeginPublishSessionIfNeeded(
                publishTransportIds: null,
                defaultPublishEncoding: TerunEncoding.Protobuf,
                defaultPublishRateHz: 10f);
            Assert.True(publishPolicy.SessionActive);
            Assert.Empty(publishPolicy.PublishTransportIds);
            Assert.DoesNotContain(
                FoxgloveWebSocketTransport.TransportId,
                publishPolicy.PublishTransportIds);

            controller.EndPublishSession();
            Assert.Null(controller.ActiveTransportSession);
            Assert.False(controller.ActivePublishSessionPolicy.SessionActive);
        }

        [Fact]
        public void DefaultTransportRegistryValidatesSortsIsolatesAndUnregistersEntries()
        {
            var registry = new TerunDefaultTransportRegistry();
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                registry.Register(new TerunTransportId("bad.none"), (TerunTransportCapabilities)0));
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                registry.Register(new TerunTransportId("bad.bits"), (TerunTransportCapabilities)0x100));

            var idZ = new TerunTransportId("backend.zeta");
            var idA = new TerunTransportId("backend.alpha");
            var idSubOnly = new TerunTransportId("backend.sub");

            registry.Register(idZ, TerunTransportCapabilities.Publish, supportsTerunEncoding: false);
            registry.Register(idA, TerunTransportCapabilities.Publish | TerunTransportCapabilities.Subscribe, supportsTerunEncoding: true);
            registry.Register(idSubOnly, TerunTransportCapabilities.Subscribe, supportsTerunEncoding: false);

            Assert.Equal(new[] { idA, idZ }, registry.GetDefaultPublishTransportIds());
            Assert.Equal(new[] { "backend.alpha", "backend.zeta" }, registry.GetDefaultPublishTransportIdStrings());
            Assert.True(registry.TryGetDefaultSubscribeTransportId(out var chosenSub));
            Assert.Equal(idA, chosenSub);
            Assert.True(registry.SupportsTerunEncoding(idA));
            Assert.False(registry.SupportsTerunEncoding(idZ));

            // Overwrite idA to disable encoding and publish.
            registry.Register(idA, TerunTransportCapabilities.Subscribe, supportsTerunEncoding: false);
            Assert.Equal(new[] { idZ }, registry.GetDefaultPublishTransportIds());
            Assert.False(registry.SupportsTerunEncoding(idA));

            Assert.True(registry.Unregister(idA));
            Assert.False(registry.Unregister(idA));
            Assert.False(registry.Unregister(default));
            Assert.True(registry.TryGetDefaultSubscribeTransportId(out chosenSub));
            Assert.Equal(idSubOnly, chosenSub);

            registry.Clear();
            Assert.Empty(registry.GetDefaultPublishTransportIds());
            Assert.False(registry.TryGetDefaultSubscribeTransportId(out _));
        }

        [Fact]
        public void SessionControllerLifecycleIsolationMonotonicGenerationsAndOrdinaryRoutesHold()
        {
            var warnings = new List<string>();
            var exceptions = new List<Exception>();
            var defaults = new TerunDefaultTransportRegistry();
            var id = new TerunTransportId("fake.full");
            defaults.Register(id, TerunTransportCapabilities.Publish | TerunTransportCapabilities.Subscribe);

            var controller = new TerunTransportSessionController(defaults, warnings.Add, exceptions.Add);
            var provider = new FullFeatureFakeProvider(id);
            Assert.Equal(TerunTransportRegistrationResult.Added, controller.RegisterProvider(provider));

            // Duplicate configured publish IDs must fail closed instead of silently dropping inherited IDs.
            Assert.False(controller.BeginTransportSessionIfNeeded(
                new[] { id.Value, id.Value },
                subscriptionsEnabled: false,
                configuredSubscribeTransportId: null));
            Assert.Single(warnings);
            // Repeated identical failure is deduplicated.
            Assert.False(controller.BeginTransportSessionIfNeeded(
                new[] { id.Value, id.Value },
                subscriptionsEnabled: false,
                configuredSubscribeTransportId: null));
            Assert.Single(warnings);

            // Monotonic transport session generation even without advancing publish/subscribe sessions.
            Assert.True(controller.BeginTransportSessionIfNeeded(null, false, null));
            var gen1 = controller.ActiveTransportSession.Generation;
            Assert.True(controller.IsActivePublishTransport(id.Value, gen1));
            Assert.False(controller.IsActivePublishTransport(id.Value, gen1 + 1));
            Assert.False(controller.IsActivePublishTransport(string.Empty, gen1));
            Assert.Single(controller.CaptureStatuses());
            controller.EndTransportSession();

            Assert.True(controller.BeginTransportSessionIfNeeded(null, true, null));
            var gen2 = controller.ActiveTransportSession.Generation;
            Assert.True(gen2 > gen1, $"Expected strictly increasing generation, got {gen1} -> {gen2}.");

            // Event exception isolation for both PublishSessionChanged and SubscriptionSessionChanged.
            var pubObserved = new List<bool>();
            controller.PublishSessionChanged += _ => throw new InvalidOperationException("pub listener boom");
            controller.PublishSessionChanged += p => pubObserved.Add(p.SessionActive);

            var subObserved = new List<bool>();
            controller.SubscriptionSessionChanged += _ => throw new InvalidOperationException("sub listener boom");
            controller.SubscriptionSessionChanged += p => subObserved.Add(p.SubscriptionsEnabled);

            controller.BeginPublishSessionIfNeeded(null, TerunEncoding.Protobuf, 15f);
            controller.BeginSubscriptionSessionIfNeeded(
                subscriptionsEnabled: true,
                defaultSubscribeTransportId: id,
                defaultSubscriptionEncoding: TerunEncoding.JSON,
                defaultDeliveryPolicy: TerunDeliveryPolicy.ProviderDefault,
                transportAdmissionRateLimitHz: 50,
                defaultSubscribeRateHz: 10,
                maxPayloadBytes: 1024);

            Assert.Equal(new[] { true }, pubObserved);
            Assert.Equal(new[] { true }, subObserved);
            Assert.Equal(2, exceptions.Count);

            // PublishTransport, PublishOrdinary, HasOrdinaryTransportDemand, PublishOrdinaryTransports, PublishGeneratedTransports, TryResolveTransportSchema.
            Assert.True(controller.HasOrdinaryTransportDemand(suppressLivePublishersForReplay: false));
            Assert.False(controller.HasOrdinaryTransportDemand(suppressLivePublishersForReplay: true));

            var route = new TerunTransportPublishRoute(
                "pub-1", "/raw", "Raw.Schema", new byte[] { 1, 2 }, 100UL, 1UL,
                TerunDeliveryPolicy.ProviderDefault, "json", "jsonschema");
            Assert.Equal(TerunTransportRouteResultState.Accepted, controller.PublishTransport(id.Value, in route).State);
            Assert.Equal(TerunTransportRouteResultState.Rejected, controller.PublishTransport("INVALID ID!", in route).State);
            Assert.Equal(TerunTransportRouteResultState.Unavailable, controller.PublishTransport("missing.id", in route).State);

            var ordinaryReq = new TerunOrdinaryPayloadRequest(
                "pub-1", "/ord", "Ord.Schema", "hello", 200UL, 2UL, TerunDeliveryPolicy.ProviderDefault);
            Assert.Equal(
                TerunTransportRouteResultState.Unavailable,
                controller.PublishOrdinary(id.Value, in ordinaryReq, suppressLivePublishersForReplay: true).State);
            Assert.Equal(
                TerunTransportRouteResultState.Accepted,
                controller.PublishOrdinary(id.Value, in ordinaryReq, suppressLivePublishersForReplay: false).State);
            Assert.Equal(0, controller.PublishOrdinaryTransports(in ordinaryReq, suppressLivePublishersForReplay: true).Matched);
            Assert.Equal(1, controller.PublishOrdinaryTransports(in ordinaryReq, suppressLivePublishersForReplay: false).Accepted);

            var genSource = new MinimalGeneratedSource();
            Assert.Equal(
                0,
                controller.PublishGeneratedTransports(
                    genSource, 0, "/gen", null, 300UL, suppressLivePublishersForReplay: true).Matched);
            Assert.Equal(
                1,
                controller.PublishGeneratedTransports(
                    genSource, 0, "/gen", null, 300UL, suppressLivePublishersForReplay: false).Accepted);

            var schemaReq = new TerunTransportSchemaRequest("Ord.Schema", typeof(string));
            Assert.True(controller.TryResolveTransportSchema(id.Value, in schemaReq, out var contrib, out _));
            Assert.Equal("schema-stable-1", contrib.StableSchemaId);

            // EndPublishSession(endTransportSession: false) keeps transport session alive; endTransportSession: true tears it down even if listener throws.
            controller.EndPublishSession(endTransportSession: false);
            Assert.NotNull(controller.ActiveTransportSession);
            controller.BeginPublishSessionIfNeeded(null, TerunEncoding.Protobuf, 15f);
            controller.EndSubscriptionSession();
            controller.EndPublishSession(endTransportSession: true);
            Assert.Null(controller.ActiveTransportSession);
            Assert.False(controller.ActivePublishSessionPolicy.SessionActive);
            Assert.False(controller.ActiveSubscriptionSessionPolicy.SubscriptionsEnabled);

            Assert.True(controller.UnregisterProvider(provider));
            Assert.False(controller.UnregisterProvider(provider));
        }

        private sealed class MinimalGeneratedSource : ITerunGeneratedTransportSource
        {
            private readonly TerunGeneratedMemberAccess<int> _member =
                new TerunGeneratedMemberAccess<int>("Minimal.Value", () => 1);

            public int TerunTransport_MemberCount => 1;
            public ITerunGeneratedMemberAccess TerunTransport_GetMember(int index) => index == 0 ? _member : null;
            public ulong TerunTransport_GetCaptureSequence(int topicIndex) => 1UL;
        }

        private sealed class FullFeatureFakeProvider : ITerunTransportProvider
        {
            public FullFeatureFakeProvider(TerunTransportId id) => Id = id;
            public TerunTransportId Id { get; }
            public TerunTransportCapabilities Capabilities =>
                TerunTransportCapabilities.Publish | TerunTransportCapabilities.Subscribe;
            public TerunTransportLifecycleState LifecycleState => TerunTransportLifecycleState.Available;

            public bool TryCaptureSession(ulong generation, out ITerunTransportSession session, out string reason)
            {
                session = new Session(Id, generation);
                reason = string.Empty;
                return true;
            }

            private sealed class Session :
                ITerunTransportSession,
                ITerunTransportStatusSource,
                ITerunOrdinaryPayloadMapper,
                ITerunGeneratedTransportSession,
                ITerunTransportSchemaContributor
            {
                public Session(TerunTransportId id, ulong generation)
                {
                    Id = id;
                    Generation = generation;
                }

                public TerunTransportId Id { get; }
                public TerunTransportCapabilities Capabilities =>
                    TerunTransportCapabilities.Publish | TerunTransportCapabilities.Subscribe;
                public ulong Generation { get; }
                public string StableMapperId => "full.mapper";

                public TerunTransportStatusSnapshot CaptureStatus(TerunTransportCapabilities selectedDirections)
                {
                    var pub = (selectedDirections & TerunTransportCapabilities.Publish) != 0;
                    var sub = (selectedDirections & TerunTransportCapabilities.Subscribe) != 0;
                    return new TerunTransportStatusSnapshot(
                        Id,
                        Generation,
                        pub
                            ? new TerunTransportDirectionStatus(TerunTransportDirection.Publish, true, TerunTransportObservedState.Ready, 0, 0, 0)
                            : TerunTransportDirectionStatus.Unselected(TerunTransportDirection.Publish),
                        sub
                            ? new TerunTransportDirectionStatus(TerunTransportDirection.Subscribe, true, TerunTransportObservedState.Ready, 0, 0, 0)
                            : TerunTransportDirectionStatus.Unselected(TerunTransportDirection.Subscribe));
                }

                public bool TryMap(in TerunOrdinaryPayloadRequest request, out TerunOrdinaryPayloadContribution contribution, out string reason)
                {
                    contribution = new TerunOrdinaryPayloadContribution(
                        request.LogicalSchemaName, new byte[] { 9 }, "json", "jsonschema");
                    reason = string.Empty;
                    return true;
                }

                public TerunTransportPublishResult Publish(in TerunTransportPublishRoute route)
                    => TerunTransportPublishResult.Accepted();

                public TerunTransportSubscribeResult Subscribe(in TerunTransportSubscribeRoute route)
                    => TerunTransportSubscribeResult.Unavailable("Not used in this test.");

                public TerunTransportPublishResult PublishGenerated(in TerunGeneratedTransportPublishRequest request)
                    => TerunTransportPublishResult.Accepted();

                public bool TryResolveSchema(
                    in TerunTransportSchemaRequest request,
                    out TerunTransportSchemaContribution contribution,
                    out string reason)
                {
                    contribution = new TerunTransportSchemaContribution(
                        "schema-stable-1",
                        request.LogicalSchemaName,
                        "jsonschema",
                        new byte[] { 123, 125 });
                    reason = string.Empty;
                    return true;
                }

                public void Dispose() { }
            }
        }
    }
}
