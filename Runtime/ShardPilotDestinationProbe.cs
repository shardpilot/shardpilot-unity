using System;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ShardPilot
{
    /// <summary>Local observation for a development player. Does not navigate or send data.</summary>
    public static class ShardPilotDestinationProbe
    {
        /// <summary>Call on the main thread after the game has settled. Reports the application
        /// identifier, build GUID and loaded active scene asset path synchronously, in that order.
        /// Returns false without calling the observer when no sample is available.</summary>
        public static bool Capture(Action<string, string, string> observe)
        {
            if (observe == null || !Debug.isDebugBuild || !Application.isPlaying) return false;
            var scene = SceneManager.GetActiveScene();
            if (!scene.IsValid() || !scene.isLoaded || string.IsNullOrEmpty(scene.path)
                || string.IsNullOrEmpty(Application.identifier)
                || !Guid.TryParse(Application.buildGUID, out var build) || build == Guid.Empty) return false;
            observe(Application.identifier, build.ToString("N"), scene.path);
            return true;
        }
    }
}
