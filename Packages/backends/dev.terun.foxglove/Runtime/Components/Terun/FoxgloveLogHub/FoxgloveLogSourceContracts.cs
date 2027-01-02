// Copyright (c) 2026 Jianbin Liu and Unity2Foxglove contributors.
// SPDX-License-Identifier: Apache-2.0
//
// Module: Runtime/Components/Terun
// Purpose: Generated source contract interfaces consumed by FoxgloveLogHub.

using Terun;
using Terun.Core;
using Terun.Foxglove.Unity;

namespace Terun.Foxglove.Unity
{
    public interface IFoxgloveLogSource
    {
        int FoxgloveLog_TopicCount { get; }
        FoxgloveLogTopicInfo FoxgloveLog_GetTopic(int index);
        void FoxgloveLog_Publish(
            int topicIndex,
            FoxgloveManager manager,
            ulong nowNs);
    }

    /// <summary>
    /// Optional generated MCAP seam for a topic whose selected publish
    /// transports do not include the built-in WebSocket transport. When
    /// WebSocket is selected, its ordinary Manager publish already records the
    /// same channel and this seam must not be invoked.
    /// </summary>
    public interface IFoxglovePublishRecordingSource
    {
        bool FoxgloveLog_IsRecordingReady(
            int topicIndex,
            FoxgloveManager manager,
            out string reason);

        bool FoxgloveLog_RecordCaptured(
            int topicIndex,
            FoxgloveManager manager,
            ulong nowNs,
            out string reason);
    }
}

namespace Terun.Foxglove
{
    /// <summary>
    /// Optional generated policy seam for hidden recording. It lets a source
    /// remember that the current logical Change revision has already been
    /// accepted by MCAP while a selected live Provider remains pending.
    /// </summary>
    public interface IFoxglovePublishRecordingPolicySource
    {
        bool FoxgloveLog_ShouldRecord(int topicIndex);
        void FoxgloveLog_MarkRecorded(int topicIndex);
    }

    /// <summary>
    /// Optional generated seam used to freeze an inherited WebSocket encoding
    /// before capture. Other Providers own their wire encoding independently.
    /// </summary>
    public interface ITerunWebSocketCaptureSource
    {
        void FoxgloveLog_SetWebSocketEncoding(
            int topicIndex,
            TerunEncoding encoding);
    }
}
