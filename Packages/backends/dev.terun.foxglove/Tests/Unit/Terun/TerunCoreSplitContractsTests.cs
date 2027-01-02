// Copyright (c) 2026 Jianbin Liu and Unity2Foxglove contributors.
// SPDX-License-Identifier: Apache-2.0
//
// Module: Tests/Unit/Terun
// Purpose: Behavioral tests for Stage 2 P1 Terun.Core split boundaries.

using System;
using System.Collections.Generic;
using Terun;
using Terun.Core;
using Terun.Foxglove;
using Terun.Foxglove.Schemas;
using Terun.Foxglove.Schemas.PointCloud;
using Xunit;

namespace Unity.FoxgloveSDK.UnitTests.Terun
{
    [Trait("Domain", "Terun")]
    public sealed class TerunCoreSplitContractsTests
    {
        [Fact]
        public void LoadedSceneContractProbeDelegatesToRegisteredProviderAndHandlesNullGracefully()
        {
            try
            {
                TerunLoadedSceneContractProbe.RegisterSceneCaptureProvider(null);
                var empty = TerunLoadedSceneContractProbe.CaptureLoadedScenes();
                Assert.NotNull(empty);
                Assert.False(empty.ContainsDeclaringType("Demo.Host"));
                Assert.False(empty.HasExplicitPublishTransport("ros2.native"));

                TerunLoadedSceneContractProbe.RegisterSceneCaptureProvider(() => null);
                var coalesced = TerunLoadedSceneContractProbe.CaptureLoadedScenes();
                Assert.NotNull(coalesced);
                Assert.False(coalesced.ContainsDeclaringType("Demo.Host"));

                var expected = TerunLoadedSceneContractProbe.InspectContracts(new[]
                {
                    new TerunLoadedSceneContractDescriptor(
                        " Demo.Host ",
                        new[] { " ros2.native " },
                        " ros2.bridge "),
                    new TerunLoadedSceneContractDescriptor("Demo.NullPub", null, null)
                });
                TerunLoadedSceneContractProbe.RegisterSceneCaptureProvider(() => expected);

                var captured = TerunLoadedSceneContractProbe.CaptureLoadedScenes();
                Assert.True(captured.ContainsDeclaringType("Demo.Host"));
                Assert.True(captured.HasExplicitPublishTransport("ros2.native"));
                Assert.True(captured.HasExplicitSubscribeTransport("ros2.bridge"));
                Assert.True(captured.ContainsDeclaringType("Demo.NullPub"));

                var nullContracts = TerunLoadedSceneContractProbe.InspectContracts(null);
                Assert.NotNull(nullContracts);
                Assert.False(nullContracts.ContainsDeclaringType("Demo.Host"));
            }
            finally
            {
                TerunLoadedSceneContractProbe.RegisterSceneCaptureProvider(null);
            }
        }

        [Fact]
        public void SchemaInfoRegistryResetDetachesObserversAndSurvivesMultipleResets()
        {
            var failures = new List<string>();
            Action<string, Exception> handler = (msg, _) => failures.Add(msg);
            var badField = new TerunSchemaFieldInfo("payload", "_payload", "field", "object", false, false, aggregate: true);
            var badContract = new TerunSchemaContractInfo(
                "P1.BadHost",
                "/p1/bad",
                "p1.Bad",
                "json",
                "p1-bad-hash",
                "binding",
                "policy",
                "FixedRate",
                10f,
                0f,
                new[] { badField });
            var manifest = new TerunSchemaManifestInfo(
                1,
                "Terun",
                "Terun",
                1,
                "p1-global-hash",
                "terun",
                new[] { new TerunSchemaTypeInfo("P1.BadHost", new[] { badContract }) });

            TerunSchemaInfoRegistry.ClearForTests();
            try
            {
                // Positive control: before reset, badContract triggers the failure observer.
                FoxgloveGeneratedSchemaRegistry.GeneratedSchemaRegistrationFailed += handler;
                TerunSchemaInfoRegistry.RegisterGenerated(manifest);
                FoxgloveGeneratedSchemaRegistry.RegisterGeneratedSchemas(new DefaultSchemaRegistry());
                Assert.Single(failures);

                // First reset clears current manifest and detaches observers.
                failures.Clear();
                TerunSchemaInfoRegistry.ClearForTests();
                Assert.Null(TerunSchemaInfoRegistry.Current);
                TerunSchemaInfoRegistry.RegisterGenerated(manifest);
                FoxgloveGeneratedSchemaRegistry.RegisterGeneratedSchemas(new DefaultSchemaRegistry());
                Assert.Empty(failures);

                // Second reset proves StateReset subscription survives across multiple reset cycles.
                FoxgloveGeneratedSchemaRegistry.GeneratedSchemaRegistrationFailed += handler;
                TerunSchemaInfoRegistry.ClearForTests();
                TerunSchemaInfoRegistry.RegisterGenerated(manifest);
                FoxgloveGeneratedSchemaRegistry.RegisterGeneratedSchemas(new DefaultSchemaRegistry());
                Assert.Empty(failures);
            }
            finally
            {
                FoxgloveGeneratedSchemaRegistry.GeneratedSchemaRegistrationFailed -= handler;
                TerunSchemaInfoRegistry.ClearForTests();
            }
        }

        [Fact]
        public void DisabledSubscriptionPolicyUsesNeutralDefaultProviderAndCatalogHandlesNullProvider()
        {
            var disabled = TerunSubscriptionSessionPolicy.Disabled(7UL);
            Assert.Equal(7UL, disabled.SessionGeneration);
            Assert.False(disabled.SubscriptionsEnabled);
            Assert.Equal(default(TerunTransportId), disabled.DefaultProvider);
            Assert.Equal(64 * 1024, disabled.MaxPayloadBytes);

            var state = new TerunSubscriptionSessionState();
            state.BeginIfNeeded(
                FoxgloveWebSocketTransport.TransportId,
                TerunEncoding.Protobuf,
                TerunDeliveryPolicy.ProviderDefault,
                10,
                10,
                4096);
            var ended = state.End();
            Assert.False(ended.SubscriptionsEnabled);
            Assert.Equal(default(TerunTransportId), ended.DefaultProvider);

            var response = TerunSubscriptionCatalog.BuildResponse(
                manifest: null,
                subscriptionsEnabled: false,
                publishDefault: TerunEncoding.Protobuf,
                subscriptionDefault: TerunEncoding.Protobuf,
                defaultSubscribeTransportId: ended.DefaultProvider.Value,
                subscriptionRateLimitHz: ended.TransportAdmissionRateLimitHz,
                requestedTopic: null,
                includeDescriptor: false);
            Assert.False((bool)response["subscriptionsEnabled"]);
        }

        [Fact]
        public void PointCloudPackedMaxBytesConstantStaysConsistentAcrossSplit()
        {
            Assert.Equal(64 * 1024 * 1024, PointCloudPackedByteBufferPool.MaxPackedDataBytes);
            Assert.Equal(PointCloudPackedByteBufferPool.MaxPackedDataBytes, PointCloudPackedDataBuilder.MaxPackedDataBytes);

            PointCloudPackedByteBufferPool.ClearCachedBuffers();
            try
            {
                var buf = PointCloudPackedByteBufferPool.Rent(128, out var reusedBefore);
                Assert.False(reusedBefore);
                PointCloudPackedByteBufferPool.Return(buf);
                var buf2 = PointCloudPackedByteBufferPool.Rent(128, out var reusedAfter);
                Assert.True(reusedAfter);
                Assert.Same(buf, buf2);
            }
            finally
            {
                PointCloudPackedByteBufferPool.ClearCachedBuffers();
            }
        }
    }
}
