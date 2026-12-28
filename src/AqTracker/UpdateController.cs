using System.Diagnostics;
using System.IO;
using AqTracker.Core;

namespace AqTracker;

/// <summary>Checks GitHub for a newer release and drives the transparent download + silent install flow.</summary>
public sealed class UpdateController : IDisposable
{
    private const string InstallerPrefix = "AqTracker-Update-";
    private readonly GithubUpdateClient _client;
    private readonly string _directory;
    private readonly DateTime _createdUtc = DateTime.UtcNow;

    public UpdateController(GithubUpdateClient? client = null, string? directory = null)
    {
        _client = client ?? new GithubUpdateClient();
        _directory = directory ?? Path.Combine(Path.GetTempPath(), "AqTracker", "updates");
    }

    public async Task<UpdateAvailability> CheckAsync(string currentVersion, CancellationToken cancellationToken)
    {
        var release = await _client.FetchLatestReleaseAsync(cancellationToken);
        return UpdateEvaluator.Evaluate(currentVersion, release);
    }

    /// <summary>Downloads the installer and checks it against the release's digest; dispose the result after starting it.</summary>
    public async Task<VerifiedInstaller> DownloadAsync(string url, string? digest, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        _ = VerifiedInstaller.ParseDigest(digest);
        Directory.CreateDirectory(_directory);
        var destination = Path.Combine(_directory, $"{InstallerPrefix}{Guid.NewGuid():N}.exe");
        try
        {
            await _client.DownloadAsync(url, destination, progress, cancellationToken);
            if (!File.Exists(destination) || new FileInfo(destination).Length <= 0)
                throw new InvalidOperationException("Downloaded update installer is empty.");
            return await Task.Run(() => VerifiedInstaller.Open(destination, digest), cancellationToken);
        }
        catch
        {
            TryDelete(destination);
            throw;
        }
    }

    // /update=1 is a custom Inno Setup parameter (see installer/AqTracker.iss) that forces the
    // installer to relaunch the app after a silent install; [Run]'s skipifsilent flag would otherwise
    // suppress that for every unattended install, including this in-app update flow.
    public void StartSilentInstall(VerifiedInstaller installer)
    {
        var logDirectory = Path.GetDirectoryName(SanitizedLogger.LogPath)!;
        Directory.CreateDirectory(logDirectory);
        var logPath = Path.Combine(logDirectory, "update-install.log");
        var arguments = $"/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG=\"{logPath}\" /update=1";
        var process = Process.Start(new ProcessStartInfo(installer.Path, arguments) { UseShellExecute = true });
        if (process is null) throw new InvalidOperationException("Failed to start the update installer.");
    }

    /// <summary>Deletes installers this app downloaded before it started; one still running is left for the next start.</summary>
    public void DeleteOldInstallers()
    {
        try
        {
            if (!Directory.Exists(_directory)) return;
            foreach (var file in Directory.GetFiles(_directory, InstallerPrefix + "*.exe"))
                if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(file).Substring(InstallerPrefix.Length), "N", out _) &&
                    File.GetLastWriteTimeUtc(file) < _createdUtc) TryDelete(file);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            SanitizedLogger.Write("Old update installers not removed: " + error.GetType().Name);
        }
    }

    private static void TryDelete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch { } }

    public void Dispose() => _client.Dispose();
}
