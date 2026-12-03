using System.Net.NetworkInformation;
using System.Text.Json;
using DZA.Core.Configuration;
using DZA.Core.IO;
using DZA.Core.Logging;
using DZA.Core.Update;
using Velopack;
using Velopack.Sources;
using SemanticVersion = DZA.Core.Update.SemanticVersion;

namespace DZA.Updater;

/// <summary>
/// Automatic updates. The pipeline is: signed manifest (ECDSA) -> channel/downgrade checks -> Velopack feed whose
/// package hash must equal the signed manifest's hash -> Velopack download (its own SHA-256 check) -> graceful
/// suspend of the environment -> apply and restart. A failure at any step leaves the running version untouched.
/// This class only ever updates THIS application.
/// </summary>
public sealed class UpdateService : IDisposable
{
    private readonly UpdateServiceOptions _options;
    private readonly IDiagnosticLog _log;
    private readonly IManifestSource _manifests;
    private readonly SemanticVersion _current;
    private readonly SemaphoreSlim _checkGate = new(1, 1);
    private readonly CancellationTokenSource _cts = new();
    private readonly Random _random = new();
    private TaskCompletionSource _poke = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _consecutiveFailures;
    private DateTimeOffset? _rateLimitReset;
    private UpdateManager? _manager;
    private UpdateInfo? _pending;
    private UpdateManifest? _pendingManifest;
    private Task? _loop;
    private Timer? _networkDebounce;

    public UpdateService(UpdateServiceOptions options, IDiagnosticLog log)
    {
        _options = options;
        _log = log;
        _current = SemanticVersion.TryParse(options.CurrentVersion, out var v) ? v : SemanticVersion.Parse("0.0.0");
        _manifests = options.LocalFeedDirectory is { Length: > 0 } feed
            ? new DirectoryManifestSource(feed)
            : new GitHubManifestClient(options.GitHubOwner, options.GitHubRepo, options.TokenProvider);
        Status = new UpdateStatus(UpdatePhase.Idle, options.CurrentVersion);
    }

    public UpdateStatus Status { get; private set; }

    public event Action<UpdateStatus>? StatusChanged;

    /// <summary>True when an update is downloaded and waiting for the user's (or policy's) go-ahead to install.</summary>
    public bool IsReadyToInstall => Status.Phase == UpdatePhase.ReadyToInstall && _pending is not null;

    /// <summary>Starts the background loop: check now, then every interval, with backoff, and on connectivity restore.</summary>
    public void Start()
    {
        if (_loop is not null)
        {
            return;
        }
        NetworkChange.NetworkAvailabilityChanged += OnNetworkChanged;
        _loop = Task.Run(() => RunLoopAsync(_cts.Token));
    }

    /// <summary>User pressed "Check for Updates".</summary>
    public Task CheckNowAsync(CancellationToken ct = default) => CheckAsync(userInitiated: true, ct);

    private async Task RunLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var cfg = _options.Config();
            if (cfg.CheckAutomatically)
            {
                await CheckAsync(userInitiated: false, ct).ConfigureAwait(false);
            }

            var delay = UpdateSchedule.NextDelay(
                TimeSpan.FromMinutes(Math.Max(5, cfg.CheckIntervalMinutes)), _consecutiveFailures,
                _random.NextDouble(), DateTimeOffset.UtcNow, _rateLimitReset);
            try
            {
                var poke = _poke.Task;
                await Task.WhenAny(Task.Delay(delay, ct), poke).ConfigureAwait(false);
                if (poke.IsCompleted)
                {
                    _poke = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private void OnNetworkChanged(object? sender, NetworkAvailabilityEventArgs e)
    {
        if (!e.IsAvailable)
        {
            return;
        }
        // Debounce: networks flap while reconnecting.
        _networkDebounce?.Dispose();
        _networkDebounce = new Timer(_ => _poke.TrySetResult(), null, TimeSpan.FromSeconds(10), Timeout.InfiniteTimeSpan);
    }

    private async Task CheckAsync(bool userInitiated, CancellationToken ct)
    {
        if (!await _checkGate.WaitAsync(0, ct).ConfigureAwait(false))
        {
            return; // a check is already running
        }
        try
        {
            if (_options.TrustedKeys.Count == 0)
            {
                Publish(UpdatePhase.Unsupported, "Automatic updates are not configured in this build (no trusted signing key).");
                return;
            }

            var cfg = _options.Config();
            var channel = cfg.Channel.ToString().ToLowerInvariant();
            Publish(UpdatePhase.Checking, null);

            var blob = await _manifests.FetchLatestAsync(channel, ct).ConfigureAwait(false);
            _consecutiveFailures = 0;
            _rateLimitReset = null;

            if (blob is null)
            {
                Publish(UpdatePhase.UpToDate, "No release is published on this channel yet.", checkedNow: true);
                return;
            }

            var revoked = new RevokedKeyStore(_options.RevokedKeysFile);
            var verified = ManifestVerifier.Verify(blob.ManifestBytes, blob.SignatureBytes,
                new ManifestExpectations(channel, _current, _options.TrustedKeys, revoked.Load()));
            if (!verified.IsValid)
            {
                // Possible tampering or a misconfigured release: never act on it.
                _log.Warn("update", $"Update metadata rejected: {verified.Error}");
                Publish(UpdatePhase.Error, $"Update metadata failed verification and was ignored ({verified.Error}).", checkedNow: true);
                return;
            }

            var manifest = verified.Manifest!;
            if (verified.NewlyRevokedKeyIds is { Count: > 0 } toRevoke)
            {
                // Emergency revocation delivered by a Production-signed manifest: remember it permanently.
                revoked.Add(toRevoke);
                _log.Warn("update", $"Signing key(s) revoked by the publisher: {string.Join(", ", toRevoke)}.");
            }
            if (!ManifestVerifier.IsUpgrade(manifest, _current))
            {
                Publish(UpdatePhase.UpToDate, null, checkedNow: true);
                return;
            }
            if (_options.IsKnownBadVersion(manifest.Version))
            {
                Publish(UpdatePhase.UpToDate,
                    $"Version {manifest.Version} previously failed on this PC and was rolled back; waiting for a newer release.", checkedNow: true);
                return;
            }

            _manager ??= CreateManager(cfg);
            if (!_manager.IsInstalled)
            {
                Publish(UpdatePhase.Unsupported,
                    $"Version {manifest.Version} is available, but this is a portable/development build, so it cannot be updated in place. Install the Setup package to receive automatic updates.",
                    manifest.Version, checkedNow: true, notes: manifest.ReleaseNotes);
                return;
            }

            var info = await _manager.CheckForUpdatesAsync().ConfigureAwait(false);
            if (info is null)
            {
                Publish(UpdatePhase.UpToDate, "A release was announced but its package feed is not available yet; ignoring it.", checkedNow: true);
                return;
            }

            // Tie the unsigned Velopack feed to the signed manifest.
            var target = info.TargetFullRelease;
            if (!SemanticVersion.TryParse(target.Version.ToString(), out var offered) ||
                !SemanticVersion.TryParse(manifest.Version, out var vouched) || offered != vouched ||
                !ManifestVerifier.OfferMatchesManifest(manifest, target.FileName, target.SHA256, "full"))
            {
                _log.Warn("update", "The package feed does not match the signed manifest; refusing to download.");
                Publish(UpdatePhase.Error, "The update package did not match its signed description and was refused.", checkedNow: true);
                return;
            }

            if (info.DeltasToTarget.Length > 0 &&
                !info.DeltasToTarget.All(d => ManifestVerifier.OfferMatchesManifest(manifest, d.FileName, d.SHA256, "delta")))
            {
                _log.Info("update", "Delta packages are not all vouched for by the manifest; using the full package.");
                info = new UpdateInfo(target, false, null, []);
            }

            _pending = info;
            _pendingManifest = manifest;
            Publish(UpdatePhase.Available, null, manifest.Version, checkedNow: true, notes: manifest.ReleaseNotes);

            if (cfg.Behavior != UpdateBehavior.NotifyOnly)
            {
                await DownloadPendingAsync(ct).ConfigureAwait(false);
            }
        }
        catch (RateLimitedException rl)
        {
            _rateLimitReset = rl.ResetUtc;
            _consecutiveFailures++;
            Publish(UpdatePhase.Error, $"GitHub rate limit reached; will retry after {rl.ResetUtc:t}.");
        }
        catch (OperationCanceledException)
        {
            // shutting down
        }
        catch (Exception ex)
        {
            // GitHub unreachable etc.: never affects the desktop environment; retried with backoff.
            _consecutiveFailures++;
            _log.Warn("update", "Update check failed.", ex);
            Publish(UpdatePhase.Error, userInitiated ? $"Could not check for updates: {ex.Message}" : "Could not reach the update server; will retry.");
        }
        finally
        {
            _checkGate.Release();
        }
    }

    /// <summary>Downloads the pending update (also used for "Install Update" when behavior is NotifyOnly).</summary>
    public async Task DownloadPendingAsync(CancellationToken ct = default)
    {
        if (_pending is null || _manager is null)
        {
            return;
        }
        if (_options.IsUserBusy())
        {
            Publish(UpdatePhase.Available, "A full-screen app is active; the download will wait.", _pendingManifest?.Version);
            return;
        }

        var needed = Math.Max(_pending.TargetFullRelease.Size, 1) * 3;
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(_options.DataDirectory));
            if (root is not null && new DriveInfo(root).AvailableFreeSpace < needed)
            {
                Publish(UpdatePhase.Error, "There is not enough free disk space to download the update safely.", _pendingManifest?.Version);
                return;
            }
        }
        catch (Exception ex)
        {
            _log.Warn("update", "Could not read free disk space; continuing.", ex);
        }

        try
        {
            Publish(UpdatePhase.Downloading, null, _pendingManifest?.Version, progress: 0);
            await _manager.DownloadUpdatesAsync(_pending, p => Publish(UpdatePhase.Downloading, null, _pendingManifest?.Version, progress: p), ct)
                .ConfigureAwait(false);
            Publish(UpdatePhase.ReadyToInstall, null, _pendingManifest?.Version, progress: 100, notes: _pendingManifest?.ReleaseNotes);
            AppendHistory("downloaded", _pendingManifest?.Version);

            if (_options.Config().Behavior == UpdateBehavior.AutoDownloadAndInstall)
            {
                AutoInstallRequested?.Invoke();
            }
        }
        catch (OperationCanceledException)
        {
            Publish(UpdatePhase.Available, "Download cancelled; it will resume next time.", _pendingManifest?.Version);
        }
        catch (Exception ex)
        {
            _consecutiveFailures++;
            _log.Warn("update", "Download failed.", ex);
            Publish(UpdatePhase.Error, "The download failed or was incomplete and was discarded; it will be retried.", _pendingManifest?.Version);
        }
    }

    /// <summary>
    /// Raised when policy says "install automatically". The host decides whether it is a good moment
    /// (not gaming/presenting) and then calls <see cref="InstallAndRestartAsync"/>.
    /// </summary>
    public event Action? AutoInstallRequested;

    /// <summary>
    /// Suspends the desktop environment (via <paramref name="prepareForInstall"/>, which must restore all Windows
    /// state), then applies the downloaded update and restarts only THIS app.
    /// </summary>
    public async Task InstallAndRestartAsync(Func<Task> prepareForInstall)
    {
        if (!IsReadyToInstall || _manager is null || _pending is null)
        {
            return;
        }
        if (_options.IsUserBusy())
        {
            Publish(UpdatePhase.ReadyToInstall, "A full-screen app is active; the install will wait.", _pendingManifest?.Version);
            return;
        }

        // 1. A verified way back must exist BEFORE anything is replaced.
        var txStore = new UpdateTransactionStore(_options.TransactionFile);
        var open = txStore.Load();
        if (open is { State: UpdateTxState.Applying or UpdateTxState.RollingBack })
        {
            // The previous update has not proven itself yet: this version is not a verified-good fallback.
            Publish(UpdatePhase.ReadyToInstall, "Waiting for the previous update to prove stable before installing the next one.", _pendingManifest?.Version);
            return;
        }

        var known = new KnownGoodStore(_options.KnownGoodDirectory);
        var good = known.TryGet();
        if (good is null || !string.Equals(good.Version, _options.CurrentVersion, StringComparison.OrdinalIgnoreCase))
        {
            good = _options.SnapshotRunningVersion?.Invoke(known);
            if (good is null)
            {
                var package = RollbackService.FindInstalledPackage(_options.CurrentVersion);
                good = package is null ? null : known.Preserve(package, _options.CurrentVersion);
            }
        }
        if (good is null)
        {
            _log.Warn("update", "No rollback copy of the running version is available; not installing automatically.");
            Publish(UpdatePhase.Error, "The update was not installed because a safe rollback copy of this version could not be made. Reinstall from the Setup package to enable safe updates.", _pendingManifest?.Version);
            return;
        }

        // 2. Keep the user's settings recoverable, then record the transaction BEFORE applying.
        ConfigSnapshots.Take(_options.ConfigFile, _options.ConfigBackupDirectory, _options.CurrentVersion);
        var store = txStore;
        var tx = store.Save(new UpdateTransaction
        {
            FromVersion = _options.CurrentVersion,
            ToVersion = _pendingManifest?.Version ?? _pending.TargetFullRelease.Version.ToString(),
            State = UpdateTxState.Applying,
            KnownGoodFile = Path.GetFileName(good.FilePath),
            KnownGoodSha256 = good.Sha256,
            UpdateExePath = RollbackService.UpdateExePath() ?? string.Empty,
        });

        Publish(UpdatePhase.Installing, null, _pendingManifest?.Version);
        AppendHistory("installing", _pendingManifest?.Version);
        try
        {
            await prepareForInstall().ConfigureAwait(false);
            _options.OnBeforeApply?.Invoke(tx);
            _manager.ApplyUpdatesAndRestart(_pending.TargetFullRelease, _options.RestartArguments);
        }
        catch (Exception ex)
        {
            // The installer never started: nothing changed, so there is nothing to roll back.
            _log.Error("update", "Could not start the installer.", ex);
            store.Clear();
            Publish(UpdatePhase.Error, "The update could not be started; the current version is unchanged.", _pendingManifest?.Version);
        }
    }

    private UpdateManager CreateManager(UpdateConfig cfg)
    {
        var prerelease = cfg.Channel != UpdateChannel.Stable;
        if (_options.LocalFeedDirectory is { Length: > 0 } feedDir)
        {
            return new UpdateManager(feedDir, new UpdateOptions
            {
                ExplicitChannel = cfg.Channel.ToString().ToLowerInvariant(),
                AllowVersionDowngrade = false,
            });
        }
        var source = new GithubSource($"https://github.com/{_options.GitHubOwner}/{_options.GitHubRepo}",
            _options.TokenProvider(), prerelease);
        return new UpdateManager(source, new UpdateOptions
        {
            ExplicitChannel = cfg.Channel.ToString().ToLowerInvariant(),
            AllowVersionDowngrade = false,   // downgrade-attack protection at the framework level too
        });
    }

    private void Publish(
        UpdatePhase phase, string? message, string? available = null, int progress = 0, bool checkedNow = false, string? notes = null)
    {
        Status = Status with
        {
            Phase = phase,
            Message = message,
            AvailableVersion = available ?? (phase is UpdatePhase.UpToDate ? null : Status.AvailableVersion),
            ProgressPercent = progress,
            LastCheckedUtc = checkedNow ? DateTimeOffset.UtcNow : Status.LastCheckedUtc,
            ReleaseNotes = notes ?? Status.ReleaseNotes,
        };
        StatusChanged?.Invoke(Status);
    }

    private void AppendHistory(string action, string? version)
    {
        try
        {
            var path = Path.Combine(_options.DataDirectory, "update-history.json");
            var list = File.Exists(path)
                ? JsonSerializer.Deserialize<List<HistoryEntry>>(File.ReadAllText(path)) ?? []
                : [];
            list.Add(new HistoryEntry(DateTimeOffset.UtcNow, action, version ?? "?", _options.CurrentVersion));
            AtomicFile.WriteAllText(path, JsonSerializer.Serialize(list.TakeLast(50), HistoryJson));
        }
        catch (Exception ex)
        {
            _log.Warn("update", "Could not write update history.", ex);
        }
    }

    public void Dispose()
    {
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkChanged;
        _cts.Cancel();
        _networkDebounce?.Dispose();
        _manifests.Dispose();
        _cts.Dispose();
        _checkGate.Dispose();
    }

    private static readonly JsonSerializerOptions HistoryJson = new() { WriteIndented = true };

    private sealed record HistoryEntry(DateTimeOffset AtUtc, string Action, string Version, string FromVersion);
}
