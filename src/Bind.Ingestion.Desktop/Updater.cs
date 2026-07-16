using Velopack;
using Velopack.Sources;

namespace Bind.Ingestion.Desktop;

/// <summary>
/// Thin wrapper over Velopack for in-app updates. Releases are published to the project's GitHub
/// Releases; an installed build checks that feed, downloads the newest release (delta when possible)
/// and relaunches. All calls are safe no-ops in a dev run (where <see cref="UpdateManager.IsInstalled"/>
/// is false), so nothing here affects <c>dotnet run</c>.
/// </summary>
public static class Updater
{
    // The GitHub repository that hosts the packaged releases (see .github/workflows/release.yml).
    private const string RepoUrl = "https://github.com/hoangphuc10x/Rag-Desktop";

    private static UpdateManager Create() => new(new GithubSource(RepoUrl, accessToken: null, prerelease: false));

    /// <summary>Current build version, whether a newer release exists, and whether this is an installed build.</summary>
    public sealed record UpdateStatus(bool Installed, string? CurrentVersion, string? NewVersion);

    public static async Task<UpdateStatus> CheckAsync(CancellationToken ct = default)
    {
        var mgr = Create();
        var current = mgr.CurrentVersion?.ToString();
        if (!mgr.IsInstalled) return new UpdateStatus(false, current, null);

        var info = await mgr.CheckForUpdatesAsync().WaitAsync(ct);
        return new UpdateStatus(true, current, info?.TargetFullRelease.Version.ToString());
    }

    /// <summary>
    /// Downloads and applies the newest release, then restarts the app. On success the process
    /// relaunches and this method does not return normally.
    /// </summary>
    public static async Task<UpdateStatus> ApplyAsync(CancellationToken ct = default)
    {
        var mgr = Create();
        var current = mgr.CurrentVersion?.ToString();
        if (!mgr.IsInstalled) return new UpdateStatus(false, current, null);

        var info = await mgr.CheckForUpdatesAsync().WaitAsync(ct);
        if (info is null) return new UpdateStatus(true, current, null);

        await mgr.DownloadUpdatesAsync(info).WaitAsync(ct);
        mgr.ApplyUpdatesAndRestart(info); // exits and relaunches into the new version
        return new UpdateStatus(true, current, info.TargetFullRelease.Version.ToString());
    }
}
