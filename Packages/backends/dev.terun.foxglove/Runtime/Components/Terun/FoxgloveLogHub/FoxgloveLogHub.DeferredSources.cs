// Copyright (c) 2026 Jianbin Liu and Unity2Foxglove contributors.
// SPDX-License-Identifier: Apache-2.0
//
// Module: Runtime/Components/Terun
// Purpose: Deferred source queueing helpers delegating to TerunPublishLoop.

using Terun.Foxglove.Unity;
using UnityEngine;

namespace Terun.Core.Unity
{
    public sealed partial class FoxgloveLogHub : MonoBehaviour
    {
        private void QueueAdd(IFoxgloveLogSource source)
            => _publishLoop.QueueAdd(source, ActiveHost);

        private void QueueRemove(IFoxgloveLogSource source)
            => _publishLoop.QueueRemove(source);

        private bool AddSourceNow(IFoxgloveLogSource source)
            => _publishLoop.AddSourceNow(source, ActiveHost);
    }
}
