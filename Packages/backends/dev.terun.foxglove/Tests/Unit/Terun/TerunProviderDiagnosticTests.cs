// Copyright (c) 2026 Jianbin Liu and Unity2Foxglove contributors.
// SPDX-License-Identifier: Apache-2.0

using System;
using Terun.Core;
#if UNITY2FOXGLOVE_ROS2_FOR_UNITY
using Terun.Core.Unity;
#endif
using Terun.Foxglove.Unity;
using Xunit;

namespace Unity.FoxgloveSDK.UnitTests.Terun
{
    public sealed class TerunProviderDiagnosticTests
    {
        [Fact]
        public void StructuredFailureCapturesFieldsWithoutRetainingException()
        {
            TerunProviderDiagnostics.Clear();
            try
            {
                throw new InvalidOperationException("credential=secret payload=bytes");
            }
            catch (Exception exception)
            {
                TerunProviderDiagnostics.Record("provider", "Publish", exception, 7, "/topic");
            }

            var diagnostic = Assert.Single(TerunProviderDiagnostics.Snapshot());
            Assert.Equal("provider", diagnostic.ProviderId);
            Assert.Equal("Publish", diagnostic.Operation);
            Assert.Equal(typeof(InvalidOperationException).FullName, diagnostic.ExceptionType);
            Assert.NotEmpty(diagnostic.Stack);
            Assert.Equal((ulong)7, diagnostic.Generation);
            Assert.Equal("/topic", diagnostic.Topic);
            Assert.Null(diagnostic.GetType().GetProperty("Exception"));
        }

        [Fact]
        public void BeginningANewGenerationHidesPreviousProviderFailures()
        {
            TerunProviderDiagnostics.Clear();
            TerunProviderDiagnostics.Record(
                "provider",
                "Publish",
                new InvalidOperationException("old"),
                7,
                "/old");

            TerunProviderDiagnostics.BeginGeneration(8);

            Assert.Empty(TerunProviderDiagnostics.Snapshot());
            Assert.Empty(TerunProviderDiagnostics.Snapshot(7));
            Assert.Empty(TerunProviderDiagnostics.Snapshot(8));

            TerunProviderDiagnostics.Record(
                "provider",
                "Publish",
                new InvalidOperationException("new"),
                8,
                "/new");

            var snapshot = Assert.Single(TerunProviderDiagnostics.Snapshot());
            Assert.Equal((ulong)8, snapshot.Generation);
            Assert.Single(TerunProviderDiagnostics.Snapshot(8));
            Assert.Empty(TerunProviderDiagnostics.Snapshot(7));
        }

#if UNITY2FOXGLOVE_ROS2_FOR_UNITY
        [Fact]
        public void LogHubWarnOnceUsesStableFailureIdentity()
        {
            var hub = new FoxgloveLogHub();
            var loop = hub.PublishLoop;
            loop.WarnOnce(new Source(), 3, new InvalidOperationException("first"));
            loop.WarnOnce(new Source(), 3, new InvalidOperationException("second"));

            Assert.Equal(1, loop.ReportedFailureCount);

            for (var index = 0; index < 300; index++)
            {
                loop.WarnOnce("dynamic-" + index, "detail-" + index);
            }

            Assert.Equal(256, loop.ReportedFailureCount);
        }

        private sealed class Source : IFoxgloveLogSource
        {
            public int FoxgloveLog_TopicCount => 0;

            public FoxgloveLogTopicInfo FoxgloveLog_GetTopic(int index)
                => throw new ArgumentOutOfRangeException(nameof(index));

            public void FoxgloveLog_Publish(
                int topicIndex,
                FoxgloveManager manager,
                ulong nowNs)
            {
            }
        }
#endif
    }
}
