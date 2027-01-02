// Copyright (c) 2026 Jianbin Liu and Unity2Foxglove contributors.
// SPDX-License-Identifier: Apache-2.0
//
// Module: Runtime/Components/Terun
// Purpose: Engine-independent publish loop source, adapter, and primary-backend hook contracts.

using System;
using System.Collections.Generic;
using Terun;

namespace Terun.Core
{
    /// <summary>
    /// Neutral source metadata interface consumed directly by <see cref="TerunPublishLoop"/>
    /// without Unity or backend-specific dependencies.
    /// </summary>
    public interface ITerunPublishSource
    {
        /// <summary>Number of published topics exposed by this source.</summary>
        int Terun_TopicCount { get; }

        /// <summary>Returns topic metadata at <paramref name="index"/>.</summary>
        FoxgloveLogTopicInfo Terun_GetTopic(int index);
    }

    /// <summary>
    /// Zero-allocation per-tick source adapter allowing engine shells (such as
    /// <c>FoxgloveLogHub</c>) to supply legacy source interfaces and liveness checks.
    /// </summary>
    public interface ITerunPublishSourceAdapter
    {
        /// <summary>Returns false once the underlying source has been destroyed.</summary>
        bool IsAlive(object source);

        /// <summary>Returns false while an alive source is temporarily disabled.</summary>
        bool IsEnabled(object source);

        /// <summary>Returns the number of topics declared by <paramref name="source"/>.</summary>
        int GetTopicCount(object source);

        /// <summary>Returns topic metadata for <paramref name="index"/>.</summary>
        FoxgloveLogTopicInfo GetTopic(object source, int index);

        /// <summary>Computes a fallback origin string when the source does not implement <see cref="IFoxgloveTopicContractSource"/>.</summary>
        string GetFallbackOrigin(object source);
    }

    /// <summary>
    /// Allocation-free pre-capture state passed between prepare, publish, and
    /// post-publish recording hooks of an optional host-specific primary backend.
    /// </summary>
    public readonly struct TerunPublishPrimaryContext
    {
        /// <summary>Creates a new primary-backend context snapshot.</summary>
        public TerunPublishPrimaryContext(
            bool publishPrimary,
            bool recordingReady,
            object state = null)
        {
            PublishPrimary = publishPrimary;
            RecordingReady = recordingReady;
            State = state;
        }

        /// <summary>True when the primary backend should publish this sample.</summary>
        public bool PublishPrimary { get; }

        /// <summary>True when hidden recording should run after live outputs.</summary>
        public bool RecordingReady { get; }

        /// <summary>Optional opaque state forwarded to publish and recording hooks.</summary>
        public object State { get; }
    }

    /// <summary>
    /// Optional host-specific primary output and hidden-recording seam plugged
    /// into <see cref="TerunPublishLoop"/> by a backend shell (for example Foxglove SDK).
    /// </summary>
    public interface ITerunPublishLoopPrimaryBackend
    {
        /// <summary>Resolves additive sink wire encoding for a registered topic.</summary>
        TerunEncoding ResolveAdditiveSinkEncoding(ITerunHost host, FoxgloveLogTopicInfo info);

        /// <summary>Returns configured publish transport IDs used before a publish session activates.</summary>
        IReadOnlyList<TerunTransportId> GetConfiguredFallbackPublishTransportIds(ITerunHost host);

        /// <summary>Returns the host's configured default publish rate before a publish session activates.</summary>
        float GetFallbackDefaultPublishRateHz(ITerunHost host);

        /// <summary>Optionally provides the host's <see cref="TerunTransportSessionController"/> for shared sequence tracking.</summary>
        TerunTransportSessionController TryGetSessionController(ITerunHost host);

        /// <summary>Prepares backend-specific pre-capture state (such as encoding and recording readiness).</summary>
        TerunPublishPrimaryContext PrepareCapture(
            ITerunHost host,
            object source,
            int topicIndex,
            FoxgloveLogTopicInfo info,
            string suppressedTransportId,
            ulong suppressedGeneration,
            Action<object, int, Exception> warnOnce);

        /// <summary>Publishes the captured sample to the host's primary output.</summary>
        bool PublishPrimary(
            ITerunHost host,
            object source,
            int topicIndex,
            ulong nowNs,
            in TerunPublishPrimaryContext context);

        /// <summary>Runs hidden recording after live outputs complete.</summary>
        bool RecordAfterPublish(
            ITerunHost host,
            object source,
            int topicIndex,
            ulong nowNs,
            in TerunPublishPrimaryContext context,
            Action<object, int, Exception> warnOnce);
    }
}
