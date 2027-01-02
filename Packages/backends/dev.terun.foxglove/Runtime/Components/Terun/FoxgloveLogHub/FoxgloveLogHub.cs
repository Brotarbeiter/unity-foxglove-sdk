// Copyright (c) 2026 Jianbin Liu and Unity2Foxglove contributors.
// SPDX-License-Identifier: Apache-2.0
//
// Module: Runtime/Components/Terun
// Purpose: Unity MonoBehaviour shell hosting TerunPublishLoop for generated Terun sources.

using System;
using System.Collections.Generic;
using Terun.Core;
using Terun.Foxglove.Unity;
using UnityEngine;

namespace Terun.Core.Unity
{
    [AddComponentMenu("")]
    public sealed partial class FoxgloveLogHub : MonoBehaviour
    {
        private const float ManagerSearchIntervalSeconds = 3f;
        private const float ScanIntervalSeconds = 2f;
        private const float MaxScanIntervalSeconds = 30f;

        private static FoxgloveLogHub _instance;
        private static readonly object PendingGate = new object();
        private static readonly List<IFoxgloveLogSource> Pending =
            new List<IFoxgloveLogSource>();
        private static readonly HashSet<IFoxgloveLogSource> PendingSet =
            new HashSet<IFoxgloveLogSource>();

        [SerializeField]
        private bool _enableFallbackSceneScan = true;

        private static TerunTopicBus _topicBus = new TerunTopicBus();
        private static TerunTopicSinkRouter _sinkRouter =
            new TerunTopicSinkRouter();

        private readonly TerunPublishLoop _publishLoop;
        private readonly Func<bool> _continueTick;
        private readonly List<object> _reattachScratch = new List<object>();

        private FoxgloveManager _manager;
        private float _managerSearchCooldown;
        private float _scanTimer;
        private float _scanInterval = ScanIntervalSeconds;

        /// <summary>Initializes the Unity hub shell with its engine-independent publish loop.</summary>
        public FoxgloveLogHub()
        {
            _publishLoop = new TerunPublishLoop(
                _topicBus,
                _sinkRouter,
                FoxgloveLogSourceAdapter.Instance,
                FoxgloveLogPrimaryBackend.Instance,
                Debug.LogWarning);
            _continueTick = IsActiveInstance;
        }

        public TerunTopicBus TopicBus => _topicBus;
        public TerunTopicSinkRouter TopicSinkRouter => _sinkRouter;
        internal TerunPublishLoop PublishLoop => _publishLoop;
        private ITerunHost ActiveHost => _manager != null ? _manager : null;

        private bool IsActiveInstance() => _instance == this;
    }
}
