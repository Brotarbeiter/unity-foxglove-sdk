#if MANAGER_PRODUCTION_BOUNDARY
// Copyright (c) 2026 Jianbin Liu and Unity2Foxglove contributors.
// SPDX-License-Identifier: Apache-2.0
//
// Module: Tests/Unit/Fixtures
// Purpose: Preserve generated Terun contract names while the boundary lane
//          intentionally excludes the full Unity FoxgloveLogHub host.
// Contract source of truth: Runtime/Components/Terun/FoxgloveLogHub/FoxgloveLogSourceContracts.cs.
// Keep these declarations signature-identical to that production host while
// the boundary lane links only the Manager wiring under test.

using Terun;
using Terun.Core;

namespace Terun.Foxglove.Unity
{
    public interface IFoxgloveLogSource
    {
        int FoxgloveLog_TopicCount { get; }
        FoxgloveLogTopicInfo FoxgloveLog_GetTopic(int index);
        void FoxgloveLog_Publish(int topicIndex, FoxgloveManager manager, ulong nowNs);
    }

    public interface IFoxglovePublishRecordingSource
    {
        bool FoxgloveLog_IsRecordingReady(int topicIndex, FoxgloveManager manager, out string reason);
        bool FoxgloveLog_RecordCaptured(int topicIndex, FoxgloveManager manager, ulong nowNs, out string reason);
    }
}

namespace Terun.Foxglove
{
    public interface IFoxglovePublishRecordingPolicySource
    {
        bool FoxgloveLog_ShouldRecord(int topicIndex);
        void FoxgloveLog_MarkRecorded(int topicIndex);
    }

    public interface ITerunWebSocketCaptureSource
    {
        void FoxgloveLog_SetWebSocketEncoding(int topicIndex, TerunEncoding encoding);
    }
}
#endif
