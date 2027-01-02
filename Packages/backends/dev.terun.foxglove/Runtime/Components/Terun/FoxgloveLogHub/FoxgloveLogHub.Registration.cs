// Copyright (c) 2026 Jianbin Liu and Unity2Foxglove contributors.
// SPDX-License-Identifier: Apache-2.0
//
// Module: Runtime/Components/Terun
// Purpose: Static source registration and explicit trigger facade over TerunPublishLoop.

using System;
using Terun.Foxglove.Unity;
using UnityEngine;

namespace Terun.Core.Unity
{
    public sealed partial class FoxgloveLogHub : MonoBehaviour
    {
        public static void RegisterSource(
            IFoxgloveLogSource source)
        {
            if (source == null)
                return;
            var instance = _instance;
            if (instance != null)
            {
                instance.QueueAdd(source);
                return;
            }

            lock (PendingGate)
            {
                if (PendingSet.Add(source))
                    Pending.Add(source);
            }
        }

        public static void UnregisterSource(
            IFoxgloveLogSource source)
        {
            if (source == null)
                return;
            lock (PendingGate)
            {
                if (PendingSet.Remove(source))
                    Pending.Remove(source);
            }

            _instance?.QueueRemove(source);
        }

        public static bool Trigger(
            IFoxgloveLogSource source,
            int topicIndex)
        {
            if (source == null)
                return false;
            var instance = EnsureInstance();
            var fallbackNowNs = checked(
                (ulong)Math.Max(
                    0d,
                    Time.realtimeSinceStartupAsDouble * 1_000_000_000d));
            return instance._publishLoop.Trigger(
                instance.ActiveHost,
                source,
                topicIndex,
                fallbackNowNs);
        }

        public static bool TryGetTopicBus(
            out TerunTopicBus bus)
        {
            var instance = EnsureInstance();
            bus = instance != null ? instance.TopicBus : null;
            return bus != null;
        }

        public static bool TryGetTopicSinkRouter(
            out TerunTopicSinkRouter router)
        {
            var instance = EnsureInstance();
            router = instance != null ? instance.TopicSinkRouter : null;
            return router != null;
        }
    }
}
