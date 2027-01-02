// Copyright (c) 2026 Jianbin Liu and Unity2Foxglove contributors.
// SPDX-License-Identifier: Apache-2.0
//
// Module: Runtime/Components/Terun
// Purpose: Unity scene scanner backing TerunLoadedSceneContractProbe.CaptureLoadedScenes.

using System;
using System.Collections.Generic;
using Terun.Core;
#if UNITY_5_3_OR_NEWER
using Terun.Foxglove;
using Terun.Foxglove.Unity;
using UnityEngine;
#endif

namespace Terun.Core.Unity
{
    /// <summary>Scans loaded Unity scenes for explicit Terun transport declarations.</summary>
    public static class TerunLoadedSceneContractUnityProbe
    {
#if UNITY_5_3_OR_NEWER
        private const int MaxTopicsPerSource = 4096;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void RegisterForRuntime()
            => TerunLoadedSceneContractProbe.RegisterSceneCaptureProvider(CaptureLoadedScenes);

#if UNITY_EDITOR
        [UnityEditor.InitializeOnLoadMethod]
        private static void RegisterForEditor()
            => TerunLoadedSceneContractProbe.RegisterSceneCaptureProvider(CaptureLoadedScenes);
#endif

        /// <summary>Captures explicit Terun transport declarations from active objects in loaded scenes.</summary>
        public static TerunLoadedSceneContractSnapshot CaptureLoadedScenes()
        {
            var descriptors = new List<TerunLoadedSceneContractDescriptor>();
            foreach (var behaviour in Resources.FindObjectsOfTypeAll<MonoBehaviour>())
            {
                if (!IsLoadedActiveSceneObject(behaviour))
                    continue;

                var publishSource = behaviour as IFoxgloveLogSource;
                var inputSource = behaviour as IFoxgloveInputSource;
                if (publishSource == null && inputSource == null)
                    continue;

                var publishIds = new List<string>();
                InspectPublishIds(publishSource, publishIds);
                var subscribeIds = new List<string>();
                InspectSubscribeIds(inputSource, subscribeIds);

                if (subscribeIds.Count == 0)
                {
                    descriptors.Add(new TerunLoadedSceneContractDescriptor(
                        behaviour.GetType().FullName,
                        publishIds,
                        null));
                }
                else
                {
                    for (var i = 0; i < subscribeIds.Count; i++)
                    {
                        descriptors.Add(new TerunLoadedSceneContractDescriptor(
                            behaviour.GetType().FullName,
                            i == 0 ? publishIds : null,
                            subscribeIds[i]));
                    }
                }
            }

            return TerunLoadedSceneContractProbe.InspectContracts(descriptors);
        }

        private static bool IsLoadedActiveSceneObject(MonoBehaviour behaviour)
        {
            if (behaviour == null)
                return false;
            var gameObject = behaviour.gameObject;
            return gameObject != null
                   && gameObject.scene.IsValid()
                   && gameObject.scene.isLoaded
                   && gameObject.activeInHierarchy;
        }

        private static void InspectPublishIds(
            IFoxgloveLogSource source,
            ICollection<string> destination)
        {
            if (source == null)
                return;
            try
            {
                var count = Math.Min(
                    MaxTopicsPerSource,
                    Math.Max(0, source.FoxgloveLog_TopicCount));
                for (var index = 0; index < count; index++)
                {
                    var ids = source.FoxgloveLog_GetTopic(index).PublishTransportIds;
                    if (ids == null)
                        continue;
                    for (var i = 0; i < ids.Count; i++)
                        destination.Add(ids[i]);
                }
            }
            catch (Exception)
            {
                // The owning runtime hub reports malformed generated sources.
            }
        }

        private static void InspectSubscribeIds(
            IFoxgloveInputSource source,
            ICollection<string> destination)
        {
            if (source == null)
                return;
            try
            {
                var count = Math.Min(
                    MaxTopicsPerSource,
                    Math.Max(0, source.FoxgloveInput_TopicCount));
                for (var index = 0; index < count; index++)
                {
                    var id = source.FoxgloveInput_GetTopic(index).SubscribeTransportId;
                    if (!string.IsNullOrWhiteSpace(id))
                        destination.Add(id);
                }
            }
            catch (Exception)
            {
                // The owning runtime hub reports malformed generated sources.
            }
        }
#endif
    }
}
