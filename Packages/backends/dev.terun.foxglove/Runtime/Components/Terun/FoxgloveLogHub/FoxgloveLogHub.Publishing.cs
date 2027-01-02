// Copyright (c) 2026 Jianbin Liu and Unity2Foxglove contributors.
// SPDX-License-Identifier: Apache-2.0
//
// Module: Runtime/Components/Terun
// Purpose: Foxglove primary backend and Unity source adapter for TerunPublishLoop.

using System;
using System.Collections.Generic;
using Terun;
using Terun.Foxglove;
using Terun.Foxglove.Unity;
using UnityEngine;

namespace Terun.Core.Unity
{
    public sealed partial class FoxgloveLogHub : MonoBehaviour
    {
        private sealed class FoxgloveLogSourceAdapter : ITerunPublishSourceAdapter
        {
            internal static readonly FoxgloveLogSourceAdapter Instance =
                new FoxgloveLogSourceAdapter();

            public bool IsAlive(object source)
                => source != null && (!(source is MonoBehaviour behaviour) || behaviour != null);

            public bool IsEnabled(object source)
                => !(source is MonoBehaviour behaviour) || behaviour.isActiveAndEnabled;

            public int GetTopicCount(object source)
                => source is IFoxgloveLogSource logSource
                    ? logSource.FoxgloveLog_TopicCount
                    : 0;

            public FoxgloveLogTopicInfo GetTopic(object source, int index)
                => source is IFoxgloveLogSource logSource
                    ? logSource.FoxgloveLog_GetTopic(index)
                    : default;

            public string GetFallbackOrigin(object source)
            {
                var type = source.GetType();
                var instance = source is UnityEngine.Object value
                    ? value.GetInstanceID()
                    : source.GetHashCode();
                return (type.FullName ?? type.Name) + ":" + instance;
            }
        }

        private sealed class FoxgloveLogPrimaryBackend : ITerunPublishLoopPrimaryBackend
        {
            internal static readonly FoxgloveLogPrimaryBackend Instance =
                new FoxgloveLogPrimaryBackend();

            public TerunEncoding ResolveAdditiveSinkEncoding(
                ITerunHost host,
                FoxgloveLogTopicInfo info)
                => ResolveWebSocketEncoding(AsLiveManager(host), info);

            public IReadOnlyList<TerunTransportId> GetConfiguredFallbackPublishTransportIds(
                ITerunHost host)
            {
                var manager = AsLiveManager(host);
                return manager != null
                    ? manager.ConfiguredTerunPublishTransportIds
                    : Array.Empty<TerunTransportId>();
            }

            public float GetFallbackDefaultPublishRateHz(ITerunHost host)
            {
                var manager = AsLiveManager(host);
                return manager != null
                    ? manager.ActiveTerunDefaultPublishRateHz
                    : 10f;
            }

            public TerunTransportSessionController TryGetSessionController(ITerunHost host)
            {
                var manager = AsLiveManager(host);
                return manager != null ? manager.TerunSessionController : null;
            }

            private static FoxgloveManager AsLiveManager(ITerunHost host)
                => host is FoxgloveManager manager && manager != null ? manager : null;

            public TerunPublishPrimaryContext PrepareCapture(
                ITerunHost host,
                object source,
                int topicIndex,
                FoxgloveLogTopicInfo info,
                string suppressedTransportId,
                ulong suppressedGeneration,
                Action<object, int, Exception> warnOnce)
            {
                var manager = AsLiveManager(host);
                var publishWebSocket =
                    manager?.ActiveTerunTransportSession != null
                    && SelectsWebSocket(manager, info)
                    && !(string.Equals(
                             suppressedTransportId,
                             FoxgloveWebSocketTransport.Id,
                             StringComparison.Ordinal)
                         && manager.IsActiveTerunPublishTransport(
                             suppressedTransportId,
                             suppressedGeneration));

                if (publishWebSocket
                    && source is ITerunWebSocketCaptureSource encodingSource)
                {
                    var encoding = ResolveWebSocketEncoding(manager, info);
                    encodingSource.FoxgloveLog_SetWebSocketEncoding(topicIndex, encoding);
                }

                var recordingSource = !publishWebSocket
                    ? source as IFoxglovePublishRecordingSource
                    : null;
                var recordingReady = false;
                var recordingAllowed = true;
                if (recordingSource != null)
                {
                    if (source is IFoxglovePublishRecordingPolicySource recordingPolicy)
                    {
                        try
                        {
                            recordingAllowed = recordingPolicy.FoxgloveLog_ShouldRecord(topicIndex);
                        }
                        catch (Exception exception) when (TerunExceptionPolicy.IsRecoverable(exception))
                        {
                            warnOnce?.Invoke(source, topicIndex, exception);
                            recordingAllowed = false;
                        }
                    }

                    if (recordingAllowed)
                    {
                        try
                        {
                            recordingReady = recordingSource.FoxgloveLog_IsRecordingReady(
                                topicIndex,
                                manager,
                                out var recordingReason);
                            if (!recordingReady && !string.IsNullOrWhiteSpace(recordingReason))
                            {
                                warnOnce?.Invoke(
                                    source,
                                    topicIndex,
                                    new InvalidOperationException(recordingReason));
                            }
                        }
                        catch (Exception exception) when (TerunExceptionPolicy.IsRecoverable(exception))
                        {
                            warnOnce?.Invoke(source, topicIndex, exception);
                        }
                    }
                }

                return new TerunPublishPrimaryContext(
                    publishWebSocket,
                    recordingReady,
                    recordingSource);
            }

            public bool PublishPrimary(
                ITerunHost host,
                object source,
                int topicIndex,
                ulong nowNs,
                in TerunPublishPrimaryContext context)
            {
                var manager = AsLiveManager(host);
                if (manager == null
                    || !(source is IFoxgloveLogSource logSource))
                {
                    return false;
                }

                logSource.FoxgloveLog_Publish(topicIndex, manager, nowNs);
                return true;
            }

            public bool RecordAfterPublish(
                ITerunHost host,
                object source,
                int topicIndex,
                ulong nowNs,
                in TerunPublishPrimaryContext context,
                Action<object, int, Exception> warnOnce)
            {
                var manager = AsLiveManager(host);
                if (manager == null
                    || !(context.State is IFoxglovePublishRecordingSource recordingSource))
                {
                    return false;
                }

                try
                {
                    if (recordingSource.FoxgloveLog_RecordCaptured(
                            topicIndex,
                            manager,
                            nowNs,
                            out var recordingReason))
                    {
                        if (source is IFoxglovePublishRecordingPolicySource recordingPolicy)
                        {
                            try
                            {
                                recordingPolicy.FoxgloveLog_MarkRecorded(topicIndex);
                            }
                            catch (Exception exception) when (TerunExceptionPolicy.IsRecoverable(exception))
                            {
                                warnOnce?.Invoke(source, topicIndex, exception);
                            }
                        }

                        return true;
                    }

                    if (!string.IsNullOrWhiteSpace(recordingReason))
                    {
                        warnOnce?.Invoke(
                            source,
                            topicIndex,
                            new InvalidOperationException(recordingReason));
                    }
                }
                catch (Exception exception) when (TerunExceptionPolicy.IsRecoverable(exception))
                {
                    warnOnce?.Invoke(source, topicIndex, exception);
                }

                return false;
            }
        }
    }
}
