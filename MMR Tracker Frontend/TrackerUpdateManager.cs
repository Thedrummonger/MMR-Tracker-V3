using System;
using System.Diagnostics;
using Octokit;
using TDMUtils;

namespace MMR_Tracker_Frontend
{
    /// <summary>
    /// Preserves the V3 update-check behavior without coupling the frontend to the
    /// legacy tracker/logic assembly.
    /// </summary>
    internal static class TrackerUpdateManager
    {
        public static Version CurrentVersion { get; } = new(2, 0, 0);

        public static TrackerUpdateResult GetTrackerVersionStatus(TrackerUiOptions options)
        {
            if (!options.CheckForUpdate)
            {
                Debug.WriteLine("Checking for updates not enabled");
                return new TrackerUpdateResult(false, TrackerUpdateStatus.Current, null);
            }

            try
            {
                var client = new GitHubClient(new ProductHeaderValue("MMR-Tracker-V3"));
                var latest = client.Repository.Release.GetLatest("Thedrummonger", "MMR-Tracker-V3").Result;
                var comparison = latest.TagName.AsVersion().CompareTo(CurrentVersion);
                var status = comparison switch
                {
                    < 0 => TrackerUpdateStatus.Development,
                    > 0 => TrackerUpdateStatus.Outdated,
                    _ => TrackerUpdateStatus.Current,
                };
                Debug.WriteLine($"Latest Version: {latest.TagName} Current Version {CurrentVersion}");
                return new TrackerUpdateResult(true, status, latest);
            }
            catch (Exception exception)
            {
                Debug.WriteLine("Could not get GitHub release data");
                Debug.WriteLine(exception);
                return new TrackerUpdateResult(true, TrackerUpdateStatus.Current, null);
            }
        }

        public static void DisableUpdateChecks(TrackerUiOptions options)
        {
            options.ToggleUpdateCheck(false);
            TrackerUiOptionsStore.Write(options);
        }
    }

    internal sealed record TrackerUpdateResult(
        bool CheckEnabled,
        TrackerUpdateStatus Status,
        Release LatestVersion);

    internal enum TrackerUpdateStatus
    {
        Development,
        Outdated,
        Current,
    }
}

