// Copyright (c) 2026 Jianbin Liu and Unity2Foxglove contributors.
// SPDX-License-Identifier: Apache-2.0
//
// Module: Runtime/Components/Terun
// Purpose: Unity lifecycle shell delegating Update ticks and teardown to TerunPublishLoop.

using System;
using Terun.Foxglove.Unity;
using UnityEngine;

namespace Terun.Core.Unity
{
    public sealed partial class FoxgloveLogHub : MonoBehaviour
    {
        [RuntimeInitializeOnLoadMethod(
            RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState()
        {
            _instance = null;
            TerunDefaultTransportRegistry.Shared.Clear();
            DisposeSessionSinks();
            _topicBus = new TerunTopicBus();
            _sinkRouter = new TerunTopicSinkRouter();
            _sinkRouter.SinkFaulted += OnSinkFaulted;
            Application.quitting -= DisposeSessionSinks;
            Application.quitting += DisposeSessionSinks;
            lock (PendingGate)
            {
                Pending.Clear();
                PendingSet.Clear();
            }
        }

        [RuntimeInitializeOnLoadMethod(
            RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void AutoCreate()
        {
            EnsureInstance();
        }

        private static FoxgloveLogHub EnsureInstance()
        {
            if (_instance != null)
                return _instance;
            foreach (var existing in FindObjectsByType<FoxgloveLogHub>(
                         FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            {
                if (existing.isActiveAndEnabled)
                {
                    _instance = existing;
                    _instance._publishLoop.RebindRouting(_topicBus, _sinkRouter);
                    _instance.DrainPending();
                    return _instance;
                }
            }

            var gameObject =
                new GameObject("[TerunLogHub]");
            DontDestroyOnLoad(gameObject);
            gameObject.hideFlags =
                HideFlags.HideAndDontSave;
            _instance =
                gameObject.AddComponent<FoxgloveLogHub>();
            _instance._publishLoop.RebindRouting(_topicBus, _sinkRouter);
            _instance.DrainPending();
            return _instance;
        }

        private static void DisposeSessionSinks()
        {
            _sinkRouter.Dispose();
        }

        private void OnEnable()
        {
            _publishLoop.RebindRouting(_topicBus, _sinkRouter);
            if (_instance == null)
            {
                _instance = this;
                DrainPending();
            }
        }

        private void Update()
        {
            if (_instance == null)
                _instance = this;
            if (_instance != this)
                return;
            _publishLoop.RebindRouting(_topicBus, _sinkRouter);
            ResolveManager();
            DrainPending();
            if (_enableFallbackSceneScan)
            {
                _scanTimer -= Time.unscaledDeltaTime;
                if (_scanTimer <= 0f)
                {
                    var added = Scan();
                    _scanInterval = added > 0
                        ? ScanIntervalSeconds
                        : Math.Min(
                            _scanInterval * 2f,
                            MaxScanIntervalSeconds);
                    _scanTimer = _scanInterval;
                }
            }

            var realtimeSeconds = Time.realtimeSinceStartupAsDouble;
            var fallbackNowNs = checked(
                (ulong)Math.Max(0d, realtimeSeconds * 1_000_000_000d));
            _publishLoop.Tick(
                ActiveHost,
                Time.timeAsDouble,
                realtimeSeconds,
                fallbackNowNs,
                _continueTick);
        }

        private void ResolveManager()
        {
            if (_manager != null)
                return;
            _manager = null;
            _managerSearchCooldown -= Time.unscaledDeltaTime;
            if (_managerSearchCooldown > 0f)
                return;
            _managerSearchCooldown =
                ManagerSearchIntervalSeconds;
            _manager =
                FindFirstObjectByType<FoxgloveManager>();
        }

        private void OnDisable()
        {
            if (_instance != this)
                return;
            _instance = null;
            _reattachScratch.Clear();
            try
            {
                _publishLoop.DetachAllSources(_reattachScratch);
                lock (PendingGate)
                {
                    for (var index = 0; index < _reattachScratch.Count; index++)
                    {
                        if (_reattachScratch[index] is IFoxgloveLogSource source
                            && PendingSet.Add(source))
                        {
                            Pending.Add(source);
                        }
                    }
                }
            }
            finally
            {
                _reattachScratch.Clear();
                _scanTimer = 0f;
            }
        }

        private void OnDestroy()
        {
            _publishLoop.ClearAllSourcesNow();
            if (_instance == this)
                _instance = null;
        }
    }
}
