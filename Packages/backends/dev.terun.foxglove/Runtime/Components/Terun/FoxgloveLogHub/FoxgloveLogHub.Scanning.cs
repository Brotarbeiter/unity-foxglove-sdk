// Copyright (c) 2026 Jianbin Liu and Unity2Foxglove contributors.
// SPDX-License-Identifier: Apache-2.0
//
// Module: Runtime/Components/Terun
// Purpose: Unity scene fallback scan, pending drain, and sink fault handler for FoxgloveLogHub.

using Terun.Foxglove.Unity;
using UnityEngine;

namespace Terun.Core.Unity
{
    public sealed partial class FoxgloveLogHub : MonoBehaviour
    {
        private int Scan()
        {
            var added = 0;
            var behaviours = FindObjectsByType<MonoBehaviour>(
                FindObjectsInactive.Exclude,
                FindObjectsSortMode.None);
            foreach (var behaviour in behaviours)
            {
                if (behaviour is IFoxgloveLogSource source
                    && AddSourceNow(source))
                {
                    added++;
                }
            }

            return added;
        }

        private void DrainPending()
        {
            IFoxgloveLogSource[] copy;
            lock (PendingGate)
            {
                copy = Pending.ToArray();
                Pending.Clear();
                PendingSet.Clear();
            }

            foreach (var source in copy)
            {
                if (!(source is UnityEngine.Object component) || component != null)
                    QueueAdd(source);
            }
        }

        private static void OnSinkFaulted(TerunTopicSinkFault fault)
        {
            if (fault?.Exception != null)
                Debug.LogException(fault.Exception);
        }
    }
}
