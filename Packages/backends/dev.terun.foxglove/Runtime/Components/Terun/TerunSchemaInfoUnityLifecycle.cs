// Copyright (c) 2026 Jianbin Liu and Unity2Foxglove contributors.
// SPDX-License-Identifier: Apache-2.0
//
// Module: Runtime/Components/Terun
// Purpose: Unity runtime-load reset hook for TerunSchemaInfoRegistry.

using Terun.Core;

namespace Terun.Core.Unity
{
    /// <summary>Resets generated schema registry state at Unity subsystem registration.</summary>
    internal static class TerunSchemaInfoUnityLifecycle
    {
#if UNITY_5_3_OR_NEWER
        [UnityEngine.RuntimeInitializeOnLoadMethod(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetForRuntimeLoad()
        {
            TerunSchemaInfoRegistry.ResetState();
        }
#endif
    }
}
