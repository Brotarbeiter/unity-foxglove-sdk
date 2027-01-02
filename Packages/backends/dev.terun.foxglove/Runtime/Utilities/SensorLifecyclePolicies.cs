// Copyright (c) 2026 Jianbin Liu and Unity2Foxglove contributors.
// SPDX-License-Identifier: Apache-2.0
//
// Module: Runtime/Utilities
// Purpose: Engine-independent sensor generation and warning gate policies for Terun.Core.

using System;

namespace Terun.Core
{
    /// <summary>Applies a manager sensor-clock generation transition in a fixed order.</summary>
    internal static class SensorGenerationTransition
    {
        /// <summary>
        /// Retire queued work before resetting sensor epoch state and publishing the new generation.
        /// </summary>
        public static bool Apply(
            ref int observedGeneration,
            int currentGeneration,
            Action retireQueuedWork,
            Action resetEpoch)
        {
            if (observedGeneration == currentGeneration)
                return false;

            retireQueuedWork?.Invoke();
            resetEpoch?.Invoke();
            observedGeneration = currentGeneration;
            return true;
        }
    }

    /// <summary>Emits a Play Mode configuration warning at most once per enable cycle.</summary>
    internal sealed class PlayModeConfigurationWarningGate
    {
        private bool _issued;

        /// <summary>Resets the warning state for a newly enabled component.</summary>
        public void Reset() => _issued = false;

        /// <summary>Returns true only for the first warning-worthy validation in a cycle.</summary>
        public bool TryIssue(bool condition)
        {
            if (!condition || _issued)
                return false;

            _issued = true;
            return true;
        }
    }
}
