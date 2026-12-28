using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AqTracker;
using AqTracker.Core;
using AqTracker.Module;
using SwissTechKnife.Sdk;

/// <summary>Token persistence, updater verification, process supervision and history preservation.</summary>
static class ReliabilityTests
{
    private const string HelperModeVariable = "AQ_TRACKER_TEST_HELPER";
    private const string HelperEventVariable = "AQ_TRACKER_TEST_HELPER_EVENT";

    /// <summary>This executable also stands in for <c>codex app-server</c> and for the hosted tracker.</summary>
    public static bool RunAsHelperProcess(string[] args)
    {
        var mode = Environment.GetEnvironmentVariable(HelperModeVariable);
        if (args.Length > 0 && args[0] == "app-server" && mode is not null) { RunFakeAppServer(mode); return true; }
        if (args.Length > 0 && args[0] == "--hosted" && mode is not null) { RunFakeHostedTracker(args); return true; }
        return false;
    }

    public static async Task RunAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "aq-tracker-reliability-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await TokenPersistence(root);
            await UpdateInstaller(root);
            QuotaHistory(root);
            GitMetadata(root);
            InstallerScript();
            await AppServerEndOfStream();
            HostedSupervisor(root);
        }
        finally { Directory.Delete(root, true); }
    }

    private static async Task TokenPersistence(string root)
    {
        var now = new DateTimeOffset(2026, 10, 1, 12, 0, 0, TimeSpan.Zero);
        var expiring = new ClaudeTokens("old-access", "old-refresh", now.AddMinutes(1));
        ClaudeUsageClient Client(IClaudeTokenStore store, HttpMessageHandler handler, Func<DateTimeOffset>? clock = null) =>
            new(store, Path.Combine(root, Guid.NewGuid().ToString("N") + ".json"), "test", handler, clock ?? (() => now));

        var brief = new FlakyTokenStore(expiring) { FailingSaves = 2 };
        using (var client = Client(brief, new TokenServer()))
        {
            await client.RefreshAsync(CancellationToken.None);
            Assert(brief.Stored!.RefreshToken == "refresh-1" && !client.IsStale, "a save that fails briefly is retried within the same refresh");
        }

        var clientNow = now;
        var locked = new FlakyTokenStore(expiring) { FailingSaves = int.MaxValue };
        var server = new TokenServer();
        using (var client = Client(locked, server, () => clientNow))
        {
            await client.RefreshAsync(CancellationToken.None);
            Assert(client.State == ClaudeConnectionState.Connected && !client.IsStale && server.LastAccess == "access-1" && locked.Stored!.RefreshToken == "old-refresh",
                "refreshed tokens are used from memory while the file cannot be written");
            locked.FailingSaves = 0;
            await client.RefreshAsync(CancellationToken.None);
            Assert(locked.Stored!.RefreshToken == "refresh-1" && server.TokenRequests.Count == 1, "a later poll saves the pending tokens without another token request, even before the next usage request is due");
        }

        clientNow = now;
        var rejected = new FlakyTokenStore(expiring) { FailingSaves = int.MaxValue };
        var rejecting = new TokenServer { UsageStatus = HttpStatusCode.Unauthorized };
        using (var client = Client(rejected, rejecting, () => clientNow))
        {
            await client.RefreshAsync(CancellationToken.None);
            Assert(client.State == ClaudeConnectionState.Reconnect && client.NextAttemptAt == now + ClaudeUsageClient.RejectedRetryInterval, "a rejection with unsaved tokens does not fall back to the older file");
            rejecting.UsageStatus = HttpStatusCode.OK;
            clientNow = client.NextAttemptAt.AddHours(1);
            await client.RefreshAsync(CancellationToken.None);
            Assert(client.State == ClaudeConnectionState.Connected && rejecting.TokenRequests.SequenceEqual(["old-refresh", "refresh-1"]), "the retry continues from the newest refresh token, never from the replaced one on disk");
            rejected.FailingSaves = 0;
        }
        Assert(rejected.Stored!.RefreshToken == "refresh-2", "closing the client saves tokens that were still only in memory");

        var disconnected = new FlakyTokenStore(expiring) { FailingSaves = int.MaxValue };
        using (var client = Client(disconnected, new TokenServer()))
        {
            await client.RefreshAsync(CancellationToken.None);
            disconnected.FailingSaves = 0;
            await client.DisconnectAsync();
        }
        Assert(disconnected.Stored is null, "disconnecting discards unsaved tokens: closing does not write them back");

        // Shutdown while the token request is in flight: the answer is awaited (briefly) and saved.
        var closing = new FlakyTokenStore(expiring);
        using (var shutdown = new CancellationTokenSource())
        {
            var slow = new TokenServer { TokenDelay = TimeSpan.FromMilliseconds(700) };
            var client = Client(closing, slow);
            var refresh = client.RefreshAsync(shutdown.Token);
            Assert(slow.TokenRequestStarted.Wait(5000), "token request started");
            shutdown.Cancel();
            client.Dispose();
            Assert(closing.Stored!.RefreshToken == "refresh-1", "shutdown lets a token request already sent finish and saves its answer");
            var cancelled = false;
            try { await refresh; } catch (OperationCanceledException) { cancelled = true; }
            Assert(cancelled && slow.LastAccess is null, "after saving, the interrupted refresh ends without a usage request");
        }
        using (var shutdown = new CancellationTokenSource())
        {
            var hung = new TokenServer { TokenDelay = Timeout.InfiniteTimeSpan };
            var client = Client(new FlakyTokenStore(expiring), hung);
            var refresh = client.RefreshAsync(shutdown.Token);
            Assert(hung.TokenRequestStarted.Wait(5000), "hung token request started");
            var elapsed = Stopwatch.StartNew();
            shutdown.Cancel();
            client.Dispose();
            Assert(elapsed.Elapsed < TimeSpan.FromSeconds(3.5), "a token request that never answers delays shutdown by about 3 s at most");
            try { await refresh; } catch (OperationCanceledException) { }
        }
    }

    private static async Task UpdateInstaller(string root)
    {
        var content = Encoding.ASCII.GetBytes("installer content");
        string digest;
        using (var sha = SHA256.Create()) digest = "sha256:" + Net48Compatibility.ToHexString(sha.ComputeHash(content)).ToLowerInvariant();
        var release = GithubReleaseParser.Parse("{\"tag_name\":\"v2.0.0\",\"assets\":[{\"name\":\"AqTracker-Setup-2.0.0.exe\",\"browser_download_url\":\"https://example.com/setup.exe\",\"digest\":\"" + digest + "\"}]}");
        var availability = UpdateEvaluator.Evaluate("1.0.0", release);
        Assert(availability.IsAvailable && availability.Digest == digest, "an available update carries the digest published with its installer");

        var downloads = 0;
        using var http = new HttpClient(new DelegateHandler((_, _) => { downloads++; return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(content) }); }));
        var updates = Path.Combine(root, "updates");
        using var controller = new UpdateController(new GithubUpdateClient(http), updates);
        foreach (var unusable in new[] { null, "", digest.Substring("sha256:".Length), "sha1:" + digest.Substring("sha256:".Length), digest.Substring(0, digest.Length - 1), digest.Substring(0, digest.Length - 1) + "g" })
            Assert(await Refused(unusable) && downloads == 0, "an update without a usable SHA-256 digest is refused before downloading: " + unusable);
        Assert(await Refused("sha256:" + new string('0', 64)) && downloads == 1 && Directory.GetFiles(updates).Length == 0, "an installer that does not match its digest is refused and removed");

        string installerPath;
        using (var installer = await controller.DownloadAsync("https://example.com/setup.exe", digest, null, CancellationToken.None))
        {
            installerPath = installer.Path;
            Assert(File.ReadAllBytes(installerPath).SequenceEqual(content), "a matching installer is accepted");
            Assert(Throws<IOException>(() => File.WriteAllText(installerPath, "x")) && Throws<IOException>(() => File.Delete(installerPath)) && Throws<IOException>(() => File.Move(installerPath, installerPath + ".old")),
                "the verified installer cannot change or be replaced until it was started");
        }

        var program = Path.Combine(root, "verified-program.exe");
        File.Copy(Path.Combine(Environment.SystemDirectory, "where.exe"), program);
        string programDigest;
        using (var sha = SHA256.Create()) programDigest = "sha256:" + Net48Compatibility.ToHexString(sha.ComputeHash(File.ReadAllBytes(program)));
        using (VerifiedInstaller.Open(program, programDigest))
        using (var started = Process.Start(new ProcessStartInfo(program, "/?") { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden })!)
            Assert(started.WaitForExit(10000) && started.ExitCode == 0, "a verified file starts through the shell while it is held open");

        // Cleanup removes only installers this app downloaded in an earlier run.
        var foreign = Path.Combine(updates, "AqTracker-Update-notes.exe");
        var other = Path.Combine(updates, "something-else.exe");
        var running = Path.Combine(updates, "AqTracker-Update-" + Guid.NewGuid().ToString("N") + ".exe");
        foreach (var file in new[] { foreign, other, running }) File.WriteAllText(file, "x");
        controller.DeleteOldInstallers();
        Assert(File.Exists(installerPath), "an installer downloaded in this run is kept");
        foreach (var file in new[] { installerPath, foreign, other, running }) File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-1));
        using (new FileStream(running, FileMode.Open, FileAccess.Read, FileShare.Read)) controller.DeleteOldInstallers();
        Assert(!File.Exists(installerPath) && File.Exists(running) && File.Exists(foreign) && File.Exists(other), "old installers are removed; one still in use and other files are left alone");

        async Task<bool> Refused(string? value)
        {
            try { using (await controller.DownloadAsync("https://example.com/setup.exe", value, null, CancellationToken.None)) return false; }
            catch (InvalidDataException) { return true; }
        }
    }

    private static void QuotaHistory(string root)
    {
        var path = Path.Combine(root, "quota-history.json");
        var initialPath = Path.ChangeExtension(path, "initial.json");
        var day = new DateTimeOffset(DateTime.Today.AddHours(12));
        var store = new QuotaSnapshotStore(path);
        for (var back = 3; back >= 1; back--)
        {
            _ = store.Append(day.AddDays(-back), 10 * back);
            _ = store.CaptureInitial(day.AddDays(-back), back, day.AddDays(-back));
        }
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Delete))
        using (new FileStream(initialPath, FileMode.Open, FileAccess.Read, FileShare.Delete))
        {
            Assert(store.Append(day, 50).Single().UsedPercent == 50, "a reading is still shown while the history file cannot be read");
            _ = store.CaptureInitial(day, 50, day);
        }
        Assert(store.Read().Count == 3 && store.ReadInitial().Count == 3, "a history that could not be read is never replaced");
        Assert(store.Append(day, 50).Count == 4 && store.CaptureInitial(day, 50, day).Count == 4, "the next reading continues the preserved history");

        foreach (var file in new[] { path, initialPath }) File.WriteAllText(file, "[{\"At\":");
        Assert(store.Append(day, 60).Count == 1 && store.CaptureInitial(day, 60, day).Count == 1 && new QuotaSnapshotStore(path).Read().Single().UsedPercent == 60, "a corrupt history restarts");
        Assert(File.ReadAllText(path + ".corrupt") == "[{\"At\":" && File.ReadAllText(initialPath + ".corrupt") == "[{\"At\":", "the corrupt files are kept aside");
        Assert(!Directory.GetFiles(root, "*.tmp").Any(), "history writes leave no temporary files");
    }

    private static void GitMetadata(string root)
    {
        var main = Path.Combine(root, "main-repo");
        var metadata = Path.Combine(main, ".git", "worktrees", "linked");
        Directory.CreateDirectory(metadata);
        File.WriteAllText(Path.Combine(metadata, "commondir"), "../..");
        string? Resolve(string gitDirectory)
        {
            var worktree = Path.Combine(root, "worktree-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(worktree);
            File.WriteAllText(Path.Combine(worktree, ".git"), "gitdir: " + gitDirectory);
            return new ProjectRootResolver().Resolve(worktree);
        }
        Assert(Resolve(metadata) == main && Resolve(metadata.Replace('\\', '/')) == main && Resolve("../main-repo/.git/worktrees/linked") == main, "local worktree metadata resolves to its main repository");
        foreach (var prefix in new[] { @"\\?\", @"\\.\", "//?/", "//./", @"\/?\" })
            Assert(Resolve(prefix + metadata) is null, "Git metadata naming a device or network path is not followed: " + prefix);
        File.WriteAllText(Path.Combine(metadata, "commondir"), @"\\?\" + Path.Combine(main, ".git"));
        Assert(Resolve(metadata) is null, "the common directory follows the same rule");
    }

    private static void InstallerScript()
    {
        var script = File.ReadAllText(FindRepositoryFile("installer", "AqTracker.iss"));
        Assert(script.Contains("PrivilegesRequired=lowest") && !script.Contains("PrivilegesRequiredOverridesAllowed"), "the installer is per-user only");
        var prepare = script.Substring(script.IndexOf("function PrepareToInstall", StringComparison.Ordinal));
        var guard = prepare.IndexOf("or IsAdmin or IsAdminInstallMode then Exit;", StringComparison.Ordinal);
        Assert(guard >= 0 && guard < prepare.IndexOf("Exec(", StringComparison.Ordinal) && guard < prepare.IndexOf("DelTree(", StringComparison.Ordinal), "an elevated setup skips the legacy folder step");
    }

    private static async Task AppServerEndOfStream()
    {
        var executable = Process.GetCurrentProcess().MainModule!.FileName!;
        foreach (var mode in new[] { "exit", "close-output" })
        {
            Environment.SetEnvironmentVariable(HelperModeVariable, mode);
            try
            {
                var client = new CodexAppServerClient(executable);
                var interrupted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                client.StatusChanged += status => { if (status.StartsWith("Connection interrupted", StringComparison.Ordinal)) interrupted.TrySetResult(true); };
                await client.StartAsync(CancellationToken.None);
                Assert(client.Snapshot is not null, "blank lines are skipped and responses are read");
                var elapsed = Stopwatch.StartNew();
                var pending = client.ReadThreadTitlesAsync(["thread"], CancellationToken.None);
                Assert(await Task.WhenAny(interrupted.Task, Task.Delay(8000)) == interrupted.Task, "the end of the app-server output is reported as an interrupted connection: " + mode);
                Assert(await Task.WhenAny(pending, Task.Delay(8000)) == pending && elapsed.Elapsed < TimeSpan.FromSeconds(15), "a request in flight ends with the output instead of waiting for its timeout: " + mode);
                await client.DisposeAsync();
            }
            finally { Environment.SetEnvironmentVariable(HelperModeVariable, null); }
        }
        Assert(!File.ReadAllText(FindRepositoryFile("src", "AqTracker.Core", "CodexAppServerClient.cs")).Contains("Task.Delay(Timeout.Infinite"), "reading a line never leaves a pending delay behind");
    }

    private static void RunFakeAppServer(string mode)
    {
        while (Console.In.ReadLine() is { } line)
        {
            using var request = JsonDocument.Parse(line.Substring(line.IndexOf('{'))); // Skips the encoding preamble of the first line.
            var method = request.RootElement.GetProperty("method").GetString();
            if (method == "thread/read")
            {
                if (mode == "exit") return;
                // The runtime holds a second handle to the output pipe, so closing the standard one does not end the stream.
                for (var handle = 4; handle < 20000; handle += 4)
                    if (GetFileType((IntPtr)handle) == PipeFileType && (IntPtr)handle != GetStdHandle(StdInputHandle)) CloseHandle((IntPtr)handle);
                Thread.Sleep(30000); // Ended by the client's job object.
                return;
            }
            if (!request.RootElement.TryGetProperty("id", out var id)) continue;
            Console.Out.Write("\n\n{\"id\":" + id.GetInt64() + ",\"result\":{}}\n");
            Console.Out.Flush();
        }
    }

    private static void HostedSupervisor(string root)
    {
        // Never the real per-user name: a tracker may be running on this machine.
        var name = @"Local\AqTracker.Tests." + Guid.NewGuid().ToString("N");
        var data = Path.Combine(root, "hosted");
        Directory.CreateDirectory(data);
        Environment.SetEnvironmentVariable(HelperModeVariable, "hosted");
        Environment.SetEnvironmentVariable(HelperEventVariable, name + ".Hosted.Exit");
        try
        {
            using (var supervisor = new HostedAppSupervisor(Process.GetCurrentProcess().MainModule!.FileName!, data, new TestModuleLog(), name))
            {
                // Holds every overlapping launch at the same point, as slow disk or antivirus would.
                using var together = new Barrier(8);
                var launch = typeof(HostedAppSupervisor).GetMethod("Launch", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                var threads = Enumerable.Range(0, 8).Select(index => new Thread(() =>
                {
                    together.SignalAndWait();
                    launch.Invoke(supervisor, [index == 3 ? TrackerCommand.Settings : TrackerCommand.Refresh, index == 3]);
                })).ToArray();
                foreach (var thread in threads) thread.Start();
                foreach (var thread in threads) thread.Join();
                Assert(WaitUntil(() => Directory.GetFiles(data, "*.started").Length > 0), "the hosted tracker starts");
                Thread.Sleep(1500);
                var started = Directory.GetFiles(data, "*.started");
                Assert(started.Length == 1 && supervisor.State == HostedAppState.Running, "overlapping launches start one tracker; started " + started.Length);
                supervisor.Stop();
                Assert(File.Exists(Path.ChangeExtension(started[0], "exited")) && supervisor.State == HostedAppState.Stopped, "stopping asks the tracker to exit and waits for it");
            }
            using (var untracked = new EventWaitHandle(false, EventResetMode.ManualReset, name + ".Hosted.Exit"))
            using (var supervisor = new HostedAppSupervisor("missing.exe", data, new TestModuleLog(), name))
            {
                supervisor.Stop();
                Assert(untracked.WaitOne(0), "stopping signals the exit event even without a tracked process");
            }
            using (var supervisor = new HostedAppSupervisor(Path.Combine(data, "missing.exe"), data, new TestModuleLog { Fail = true }, name))
            {
                supervisor.Start();
                Thread.Sleep(500);
                Assert(supervisor.State != HostedAppState.Running, "a failing log or launch on a pool thread does not reach the host");
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(HelperModeVariable, null);
            Environment.SetEnvironmentVariable(HelperEventVariable, null);
        }
    }

    private static void RunFakeHostedTracker(string[] args)
    {
        var marker = Path.Combine(args[Array.IndexOf(args, "--data") + 1], Guid.NewGuid().ToString("N"));
        using var exit = new EventWaitHandle(false, EventResetMode.ManualReset, Environment.GetEnvironmentVariable(HelperEventVariable));
        File.WriteAllText(marker + ".started", string.Join(" ", args));
        if (exit.WaitOne(20000)) File.WriteAllText(marker + ".exited", "");
    }

    /// <summary>Runs on the WPF smoke's STA thread, which owns the only Application.</summary>
    public static void HostedWindow(string root, WindowsStartupRegistration startup)
    {
        const System.Reflection.BindingFlags Flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var settingsPath = Path.Combine(root, "hosted", "settings.json");
        var window = new MainWindow(demo: true, settingsStore: new SettingsStore(settingsPath), startMinimized: true, windowsStartup: startup,
            initialSettings: SettingsStore.Normalize(new AppSettings(IsExpanded: true, DeferredUpdateVersion: "98.0.0", UpdateDeferredAtUtc: DateTimeOffset.UtcNow.AddDays(-9))),
            hosted: true, claudeTokensPath: Path.Combine(root, "hosted", "claude-tokens.dat"));
        try
        {
            object? Invoke(string method, params object[] arguments) => typeof(MainWindow).GetMethod(method, Flags)!.Invoke(window, arguments);
            var viewModel = (MainViewModel)window.DataContext;
            Assert(typeof(MainWindow).GetField("_updates", Flags)!.GetValue(window) is null, "the hosted tracker has no updater");
            typeof(MainWindow).GetField("_pendingUpdate", Flags)!.SetValue(window, new UpdateAvailability(true, "99.0.0", "https://example.invalid/setup.exe"));
            Invoke("MaybeShowPendingUpdateDialog");
            Invoke("StartUpdate", window, new System.Windows.RoutedEventArgs());
            Assert(!viewModel.IsUpdateDialogOpen && !viewModel.IsUpdateDownloading, "the hosted tracker never offers or starts a standalone update");
            foreach (var manual in new[] { false, true })
                Assert(((Task)Invoke("RunUpdateCheckAsync", manual)!).IsCompleted && !File.Exists(settingsPath) && string.IsNullOrEmpty(viewModel.UpdateCheckFeedback), "the hosted tracker never checks for standalone updates");

            Invoke("Save");
            var saved = File.ReadAllBytes(settingsPath);
            window.Topmost = !window.Topmost;
            using (new FileStream(settingsPath, FileMode.Open, FileAccess.Read, FileShare.Read)) Invoke("Save");
            Assert(File.ReadAllBytes(settingsPath).SequenceEqual(saved), "a settings file in use does not end the app and keeps its content");
            Invoke("Save");
            Assert(!File.ReadAllBytes(settingsPath).SequenceEqual(saved), "the next save writes the pending settings");
        }
        finally { window.Close(); }
    }

    private static bool WaitUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline) { if (condition()) return true; Thread.Sleep(50); }
        return false;
    }

    private static bool Throws<T>(Action action) where T : Exception
    {
        try { action(); return false; }
        catch (T) { return true; }
    }

    private static string FindRepositoryFile(params string[] segments)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine([directory.FullName, .. segments]);
            if (File.Exists(candidate)) return candidate;
        }
        throw new FileNotFoundException("Repository source file not found.", Path.Combine(segments));
    }

    private static void Assert(bool condition, string message) { if (!condition) throw new InvalidOperationException("Test failed: " + message); }

    private const int StdInputHandle = -10, PipeFileType = 3;
    [DllImport("kernel32.dll")] private static extern int GetFileType(IntPtr handle);
    [DllImport("kernel32.dll")] private static extern IntPtr GetStdHandle(int handle);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);

    private sealed class FlakyTokenStore(ClaudeTokens initial) : IClaudeTokenStore
    {
        public ClaudeTokens? Stored { get; private set; } = initial;
        public int FailingSaves { get; set; }
        public ClaudeTokens? Load() => Stored;
        public void Save(ClaudeTokens tokens)
        {
            if (FailingSaves > 0) { if (FailingSaves != int.MaxValue) FailingSaves--; throw new IOException("in use"); }
            Stored = tokens;
        }
        public void Delete() => Stored = null;
        public bool HasStoredCredentials() => Stored is not null;
    }

    /// <summary>Issues access-N/refresh-N on each token request and answers usage with <see cref="UsageStatus"/>.</summary>
    private sealed class TokenServer : HttpMessageHandler
    {
        public List<string> TokenRequests { get; } = [];
        public string? LastAccess { get; private set; }
        public HttpStatusCode UsageStatus { get; set; } = HttpStatusCode.OK;
        public TimeSpan TokenDelay { get; set; }
        public ManualResetEventSlim TokenRequestStarted { get; } = new();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method != HttpMethod.Post)
            {
                LastAccess = request.Headers.Authorization!.Parameter;
                return Json(UsageStatus, "{}");
            }
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync().ConfigureAwait(false));
            TokenRequests.Add(body.RootElement.GetProperty("refresh_token").GetString()!);
            TokenRequestStarted.Set();
            await Task.Delay(TokenDelay, cancellationToken).ConfigureAwait(false);
            var number = TokenRequests.Count;
            return Json(HttpStatusCode.OK, "{\"access_token\":\"access-" + number + "\",\"refresh_token\":\"refresh-" + number + "\",\"expires_in\":3600}");
        }
        private static HttpResponseMessage Json(HttpStatusCode status, string json) => new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }

    private sealed class DelegateHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => respond(request, cancellationToken);
    }

    private sealed class TestModuleLog : IModuleLog
    {
        public bool Fail { get; set; }
        public void Info(string message) => Write();
        public void Warn(string message) => Write();
        public void Error(string message, Exception? exception = null) => Write();
        private void Write() { if (Fail) throw new InvalidOperationException("log unavailable"); }
    }
}
