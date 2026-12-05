using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace OffWorkWidget.WinUI;

public sealed record CachedReleaseInfo(
    string Version,
    string Tag,
    string ReleaseNotes,
    string InstallerName,
    string InstallerUrl,
    long InstallerSize,
    string Sha256Name,
    string Sha256Url,
    string PublishedUtc);

public enum UpdatePhase
{
    Idle,
    Checking,
    Downloading,
    Verifying,
    PreparingInstall,
    Error
}

public sealed record UpdateUiSnapshot(
    string CurrentVersion,
    CachedReleaseInfo? AvailableUpdate,
    UpdatePhase Phase,
    double DownloadProgress,
    string StatusMessage,
    string? ErrorMessage,
    string? FailureLogPath,
    bool CanStartUpdate)
{
    public bool StoreUpdateAvailable { get; init; }
    public string StoreUpdateVersion { get; init; } = "";
    public bool CanIgnoreUpdate { get; init; }
}

public sealed class AppUpdateService : IDisposable
{
    public const string ReleaseRepositoryUrl = "https://github.com/chguidong/PetTools_Installer_Release.git";
    public const string ReleaseRepositoryOwner = "chguidong";
    public const string ReleaseRepositoryName = "PetTools_Installer_Release";
    public const string LatestReleaseApiUrl = "https://api.github.com/repos/chguidong/PetTools_Installer_Release/releases/latest";
    // Optional Cloudflare Worker proxy base URL (e.g. "https://update.yourdomain.com").
    // When configured, the client tries the proxy first for China connectivity and automatically falls back to direct GitHub.
    public const string UpdateProxyBaseUrl = "https://update.youpan.dpdns.org";
    public const string StoreVersionManifestUrl = "https://raw.githubusercontent.com/cguidong/PetTools_allUser/透明与玻璃/store-release.json";

    public static readonly TimeSpan DefaultInitialDelay = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan DefaultCheckInterval = TimeSpan.FromHours(12);

    readonly string dataFolder;
    OffWorkWidget.Settings settings;
    readonly Action persistSettings;
    readonly Action prepareAndExitForInstall;
    readonly Func<DateTimeOffset> utcNow;
    readonly HttpClient http;
    readonly HttpClient? directHttp;
    readonly HttpMessageHandler? customHandler;
    readonly bool ownsHttpClient;
    readonly SemaphoreSlim checkGate = new(1, 1);
    readonly object stateLock = new();
    readonly CancellationTokenSource lifetimeCts = new();
    CancellationTokenSource? downloadCts;
    readonly Version currentVersion;
    readonly string currentVersionText;

    readonly Func<CancellationToken, Task<bool>>? storeUpdateQuery;
    bool storeUpdateAvailable;
    readonly SemaphoreSlim scheduleChanged = new(0, 1);
    int scheduleStarted;
    CachedReleaseInfo? availableUpdate;
    UpdatePhase phase = UpdatePhase.Idle;
    double downloadProgress;
    string statusMessage = "";
    string? errorMessage;
    string? failureLogPath;
    int updateRunning;
    volatile bool disposed;

    public event Action<UpdateUiSnapshot>? StateChanged;

    public void UpdateSettingsReference(OffWorkWidget.Settings next)
    {
        if (next == null) return;
        lock (stateLock) settings = next;
    }

    public AppUpdateService(
        string dataFolder,
        OffWorkWidget.Settings settings,
        Action persistSettings,
        Action prepareAndExitForInstall,
        Func<DateTimeOffset>? utcNow = null,
        HttpMessageHandler? httpMessageHandler = null,
        Version? currentVersionOverride = null,
        Func<CancellationToken, Task<bool>>? storeUpdateQuery = null)
    {
        this.storeUpdateQuery = storeUpdateQuery;
        this.dataFolder = dataFolder;
        this.settings = settings;
        this.persistSettings = persistSettings;
        this.prepareAndExitForInstall = prepareAndExitForInstall;
        this.utcNow = utcNow ?? DefaultUtcNow;

        currentVersion = currentVersionOverride ?? ResolveCurrentVersion();
        currentVersionText = FormatVersion(currentVersion);

        customHandler = httpMessageHandler;
        if (httpMessageHandler != null)
        {
            http = new HttpClient(httpMessageHandler, disposeHandler: false);
            ownsHttpClient = true;
        }
        else
        {
            http = new HttpClient(CreateResilientHandler(useProxy: true), disposeHandler: true);
            directHttp = new HttpClient(CreateResilientHandler(useProxy: false), disposeHandler: true);
            ownsHttpClient = true;
        }
        ConfigureApiClient(http, currentVersionText);
        if (directHttp != null) ConfigureApiClient(directHttp, currentVersionText);

        if (storeUpdateQuery == null)
        {
            LoadCachedStateFromSettings();
            LoadLastInstallFailure();
        }
        else
        {
            storeUpdateAvailable = settings.StoreUpdateAvailableForVersion == currentVersionText;
            if (!storeUpdateAvailable && !string.IsNullOrEmpty(settings.StoreUpdateAvailableForVersion))
            {
                settings.StoreUpdateAvailableForVersion = "";
                settings.CachedStoreUpdateVersion = "";
                settings.IgnoredStoreUpdateVersion = "";
                settings.StoreUpdateLastAttemptUtc = "";
                settings.StoreUpdateCheckFailureCount = 0;
                SafePersistSettings();
            }
        }
    }

    public string CurrentVersionDisplay => "v" + currentVersionText;

    public UpdateUiSnapshot GetSnapshot()
    {
        lock (stateLock)
        {
            bool busy = phase is UpdatePhase.Checking or UpdatePhase.Downloading or UpdatePhase.Verifying or UpdatePhase.PreparingInstall;
            bool installing = phase is UpdatePhase.Downloading or UpdatePhase.Verifying or UpdatePhase.PreparingInstall;
            bool ignored = availableUpdate != null &&
                settings.IgnoredUpdateVersion == availableUpdate.Version && !installing;
            bool storeIgnored = storeUpdateAvailable && !string.IsNullOrEmpty(settings.CachedStoreUpdateVersion) &&
                settings.IgnoredStoreUpdateVersion == settings.CachedStoreUpdateVersion;
            bool visibleStoreUpdate = storeUpdateAvailable && !storeIgnored;
            return new UpdateUiSnapshot(
                CurrentVersionDisplay,
                ignored ? null : availableUpdate,
                phase,
                downloadProgress,
                (ignored || storeIgnored) && string.IsNullOrWhiteSpace(errorMessage)
                    ? "已忽略此版本，后台继续检查；点击“检查更新”可重新查看。" : statusMessage,
                errorMessage,
                failureLogPath,
                ((availableUpdate != null && !ignored) || visibleStoreUpdate) && !busy)
            {
                StoreUpdateAvailable = visibleStoreUpdate,
                StoreUpdateVersion = settings.CachedStoreUpdateVersion,
                CanIgnoreUpdate = !busy && (storeUpdateQuery == null
                    ? availableUpdate != null && !ignored
                    : visibleStoreUpdate && !string.IsNullOrEmpty(settings.CachedStoreUpdateVersion))
            };
        }
    }

    public void StartBackgroundSchedule()
    {
        if (disposed || Interlocked.Exchange(ref scheduleStarted, 1) != 0) return;
        _ = RunScheduledLoopAsync(lifetimeCts.Token);
    }

    TimeSpan GetNextCheckDelay(TimeSpan minimum)
    {
        DateTimeOffset now = utcNow();
        lock (stateLock)
        {
            int failures = storeUpdateQuery == null ? settings.UpdateCheckFailureCount : settings.StoreUpdateCheckFailureCount;
            TimeSpan interval = failures switch
            {
                <= 0 => GetCheckInterval(),
                1 => TimeSpan.FromMinutes(15),
                2 => TimeSpan.FromHours(1),
                _ => TimeSpan.FromHours(3)
            };
            if (!TryGetLastAttemptUtc(out var lastAttempt)) return minimum;
            // Recheck after a backwards clock adjustment instead of waiting on a future timestamp.
            if (lastAttempt > now) return minimum;
            TimeSpan remaining = interval - (now - lastAttempt);
            return remaining > minimum ? remaining : minimum;
        }
    }

    async Task RunScheduledLoopAsync(CancellationToken ct)
    {
        try
        {
            TimeSpan wait = GetNextCheckDelay(GetInitialDelay());
            while (!ct.IsCancellationRequested)
            {
                // A manual check also reschedules this wait, including when it fails.
                bool changed = await scheduleChanged.WaitAsync(wait, ct).ConfigureAwait(false);
                if (!changed) await TryCheckForUpdatesAsync(ct).ConfigureAwait(false);
                wait = GetNextCheckDelay(TimeSpan.FromSeconds(1));
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            App.RecordEvent("update-schedule-error " + ex.GetType().Name);
        }
    }

    public Task<bool> TryCheckForUpdatesAsync(CancellationToken ct = default)
        => CheckForUpdatesAsync(manual: false, ct);

    public async Task CheckForUpdatesManuallyAsync(CancellationToken ct = default)
        => await CheckForUpdatesAsync(manual: true, ct).ConfigureAwait(false);

    async Task<bool> CheckForUpdatesAsync(bool manual, CancellationToken ct)
    {
        if (disposed || Volatile.Read(ref updateRunning) != 0) return false;
        bool ownsGate = false, attempted = false, succeeded = false;
        try
        {
            ownsGate = await checkGate.WaitAsync(0, ct).ConfigureAwait(false);
            if (!ownsGate || disposed) return false;
            if (!manual && GetNextCheckDelay(TimeSpan.Zero) > TimeSpan.Zero) return false;

            if (manual)
            {
                lock (stateLock)
                {
                    if (storeUpdateQuery == null) settings.IgnoredUpdateVersion = "";
                    else settings.IgnoredStoreUpdateVersion = "";
                }
                SafePersistSettings();
            }
            RecordUpdateAttempt(utcNow());
            attempted = true;
            SetPhase(UpdatePhase.Checking, 0, "正在检查更新…", null, null);

            if (storeUpdateQuery != null)
            {
                bool found = await CheckStoreUpdatesAsync(ct).ConfigureAwait(false);
                succeeded = true;
                return found;
            }

            var (json, allowCustomHost, httpError) = await FetchLatestReleaseJsonAsync(ct).ConfigureAwait(false);
            if (json == null) throw new HttpRequestException(httpError ?? "Update request failed.");
            if (!TryParseLatestRelease(json, allowCustomHost, out CachedReleaseInfo? parsed))
                throw new InvalidDataException("Update metadata is incomplete.");
            if (!TryParseVersion(parsed!.Version, out Version? releaseVersion))
                throw new InvalidDataException("Update version is invalid.");

            bool hasUpdate = releaseVersion! > currentVersion;
            if (hasUpdate) SetCachedUpdate(parsed);
            else ClearCachedUpdate(notify: false);
            SetPhase(UpdatePhase.Idle, 0, hasUpdate ? "" : "当前已是最新版本（刚刚检查）", null, null);
            succeeded = true;
            return hasUpdate;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested || disposed)
        {
            if (!disposed) SetPhase(UpdatePhase.Idle, 0, "", null, null);
            return false;
        }
        catch (Exception ex)
        {
            App.RecordEvent("update-check-failed " + ex.GetType().Name);
            if (!disposed)
                SetPhase(UpdatePhase.Error, 0, "", storeUpdateQuery != null
                    ? "暂时无法检查商城更新，将自动重试，也可手动检查。"
                    : "检查更新失败，将自动重试，也可手动检查。", null);
            return false;
        }
        finally
        {
            if (attempted) RecordCheckOutcome(succeeded);
            if (ownsGate) checkGate.Release();
        }
    }
    public void IgnoreAvailableUpdate()
    {
        lock (stateLock)
        {
            if (disposed || phase is not (UpdatePhase.Idle or UpdatePhase.Error) ||
                Volatile.Read(ref updateRunning) != 0) return;
            if (storeUpdateQuery == null)
            {
                if (availableUpdate == null) return;
                settings.IgnoredUpdateVersion = availableUpdate.Version;
            }
            else
            {
                if (!storeUpdateAvailable || string.IsNullOrEmpty(settings.CachedStoreUpdateVersion)) return;
                settings.IgnoredStoreUpdateVersion = settings.CachedStoreUpdateVersion;
            }
            phase = UpdatePhase.Idle;
            statusMessage = "";
            errorMessage = null;
            failureLogPath = null;
        }
        SafePersistSettings();
        NotifyStateChanged();
    }

    public void CancelUpdate()
    {
        try { downloadCts?.Cancel(); } catch { }
    }

    async Task<bool> CheckStoreUpdatesAsync(CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetimeCts.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        bool found = await storeUpdateQuery!(timeout.Token).WaitAsync(timeout.Token).ConfigureAwait(false);
        string? publishedVersion = found ? await FetchStorePublishedVersionAsync(timeout.Token).ConfigureAwait(false) : null;
        if (disposed) throw new OperationCanceledException();
        lock (stateLock)
        {
            storeUpdateAvailable = found;
            settings.StoreUpdateAvailableForVersion = found ? currentVersionText : "";
            if (!found) settings.CachedStoreUpdateVersion = "";
            else if (publishedVersion != null) settings.CachedStoreUpdateVersion = publishedVersion;
        }
        SafePersistSettings();
        SetPhase(UpdatePhase.Idle, 0, found ? "Microsoft Store 有可用更新" : "Microsoft Store 暂无可用更新", null, null);
        return found;
    }
    async Task<string?> FetchStorePublishedVersionAsync(CancellationToken ct)
    {
        try
        {
            using var response = await http.GetAsync(StoreVersionManifestUrl, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            var root = json.RootElement;
            if (root.GetProperty("channel").GetString() != "microsoft-store" ||
                !root.GetProperty("published").GetBoolean() ||
                !Version.TryParse(root.GetProperty("version").GetString(), out var version) || version.Revision < 0)
                return null;
            var installed = new Version(currentVersion.Major, currentVersion.Minor,
                Math.Max(0, currentVersion.Build), Math.Max(0, currentVersion.Revision));
            return version > installed ? version.ToString(4) : null;
        }
        catch (Exception ex)
        {
            // Missing release metadata must not hide an update confirmed by Microsoft Store.
            App.RecordEvent("store-version-metadata-unavailable " + ex.GetType().Name);
            return null;
        }
    }

    public async Task StartUpdateAsync()
    {
        if (disposed) return;
        lock (stateLock)
            if (phase == UpdatePhase.Checking) return;
        if (storeUpdateQuery != null)
        {
            try
            {
                if (!await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-windows-store://updates")))
                    SetPhase(UpdatePhase.Error, 0, "", "无法打开 Microsoft Store，请从开始菜单打开商城更新。", null);
            }
            catch (Exception ex)
            {
                SetPhase(UpdatePhase.Error, 0, "", "无法打开 Microsoft Store，请从开始菜单打开商城更新。", null);
                App.RecordEvent("store-update-launch-failed " + ex.GetType().Name);
            }
            return;
        }
        CachedReleaseInfo? target;
        lock (stateLock)
        {
            target = availableUpdate;
        }
        if (target == null) return;
        if (Interlocked.CompareExchange(ref updateRunning, 1, 0) != 0) return;

        string updatesRoot = Path.Combine(dataFolder, "updates");
        string versionDir = Path.Combine(updatesRoot, SanitizePathSegment(target.Version));
        string installerPath = Path.Combine(versionDir, Path.GetFileName(target.InstallerName));
        string partPath = installerPath + ".part";
        string shaPath = Path.Combine(versionDir, Path.GetFileName(target.Sha256Name));

        CancellationTokenSource? linkedCts = null;
        lock (stateLock)
        {
            if (disposed) return;
            try { linkedCts = CancellationTokenSource.CreateLinkedTokenSource(lifetimeCts.Token); }
            catch (ObjectDisposedException) { return; }
            downloadCts = linkedCts;
        }
        using var ownedLinkedCts = linkedCts;
        CancellationToken dlToken = linkedCts.Token;
        try
        {
            Directory.CreateDirectory(versionDir);
            ClearLastInstallFailureFile();
            SetPhase(UpdatePhase.Downloading, 0, "正在连接下载服务器…", null, null);

            bool allowNonHttps = !string.Equals(GetReleaseApiUrl(), LatestReleaseApiUrl, StringComparison.OrdinalIgnoreCase);
            if (!IsAllowedDownloadUrl(target.InstallerUrl, allowNonHttps) || !IsAllowedDownloadUrl(target.Sha256Url, allowNonHttps))
                throw new InvalidOperationException("更新链接无效，必须使用 HTTPS 协议。");

            // 1. Download .exe.sha256 first (proxy -> direct GitHub automatic fallback)
            string shaContent = await DownloadSmallTextWithFallbackAsync(target.Tag, target.Sha256Name, target.Sha256Url, dlToken).ConfigureAwait(false);
            await File.WriteAllTextAsync(shaPath, shaContent, new UTF8Encoding(false), dlToken).ConfigureAwait(false);
            if (!TryParseSha256File(shaContent, out string expectedHash))
                throw new InvalidDataException("校验文件格式无效，无法解析 SHA-256。");

            // 2. Download installer .exe with progress reporting (proxy -> direct GitHub automatic fallback)
            await DownloadFileWithFallbackAsync(target.Tag, target.InstallerName, target.InstallerUrl, partPath, target.InstallerSize, dlToken).ConfigureAwait(false);
            if (File.Exists(installerPath)) File.Delete(installerPath);
            File.Move(partPath, installerPath);

            // 3. Verify SHA-256 strictly before allowing execution
            SetPhase(UpdatePhase.Verifying, 1.0, "正在校验安装包 SHA-256…", null, null);
            string actualHash = await ComputeFileSha256Async(installerPath, dlToken).ConfigureAwait(false);
            if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
            {
                SafeDeleteFile(installerPath);
                throw new InvalidDataException("安装包 SHA-256 校验不一致，已取消安装。请重试或稍后再试。");
            }

            // 4. Write independent updater script and hand off before exiting
            SetPhase(UpdatePhase.PreparingInstall, 1.0, "校验完成，正在静默更新并自动重启（约 3~5 秒）…", null, null);
            string installDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string appExePath = Path.Combine(installDir, "OffWorkWidget.WinUI.exe");
            string logsDir = Path.Combine(updatesRoot, "logs");
            Directory.CreateDirectory(logsDir);
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            string setupLogPath = Path.Combine(logsDir, $"install-{SanitizePathSegment(target.Version)}-{stamp}.log");
            string errorStatePath = GetInstallErrorPath();
            string scriptPath = Path.Combine(updatesRoot, "apply-update.ps1");

            WriteUpdaterScript(scriptPath, Environment.ProcessId, target.Version, installerPath, installDir, appExePath, setupLogPath, errorStatePath);

            // Persist latest settings & flush coins cleanly right before launching updater + exiting
            SafePersistSettings();

            var psi = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe"),
                Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = updatesRoot
            };

            using var updaterProcess = Process.Start(psi);
            if (updaterProcess == null)
                throw new InvalidOperationException("无法启动独立更新进程。");

            try { File.WriteAllText(Path.Combine(updatesRoot, "just-updated.txt"), target.Version ?? "", new UTF8Encoding(false)); } catch { }
            App.RecordEvent($"update-handoff version={target.Version} log={setupLogPath}");
            await Task.Delay(550).ConfigureAwait(false);
            prepareAndExitForInstall();
        }
        catch (OperationCanceledException) when (dlToken.IsCancellationRequested)
        {
            SafeDeleteFile(partPath);
            SetPhase(UpdatePhase.Idle, 0, "已取消下载", null, null);
        }
        catch (Exception ex)
        {
            SafeDeleteFile(partPath);
            string reason = FormatDownloadError(ex);
            App.RecordEvent("update-apply-failed " + ex.GetType().Name + " " + reason);
            SetPhase(UpdatePhase.Error, 0, "", reason, null);
        }
        finally
        {
            downloadCts = null;
            Interlocked.Exchange(ref updateRunning, 0);
        }
    }

    async Task<(string? Json, bool AllowCustomHost, string? ErrorSummary)> FetchLatestReleaseJsonAsync(CancellationToken ct)
    {
        string? customApi = Environment.GetEnvironmentVariable("OFFWORKWIDGET_UPDATE_API_URL");
        bool allowCustomHost = !string.IsNullOrWhiteSpace(customApi);
        var urls = new System.Collections.Generic.List<string>(2);
        if (allowCustomHost)
        {
            urls.Add(customApi!.Trim());
        }
        else
        {
            string? proxyBase = GetProxyBaseUrl();
            if (!string.IsNullOrEmpty(proxyBase))
                urls.Add(proxyBase + "/api/latest");
            urls.Add(LatestReleaseApiUrl);
        }

        string? lastError = null;
        string? proxyBaseUrl = GetProxyBaseUrl();
        foreach (string url in urls)
        {
            bool isCfProxy = !string.IsNullOrEmpty(proxyBaseUrl) && url.StartsWith(proxyBaseUrl, StringComparison.OrdinalIgnoreCase);
            var clients = directHttp != null && isCfProxy
                ? new[] { directHttp, http }
                : directHttp != null
                    ? new[] { http, directHttp }
                    : new[] { http };
            foreach (var client in clients)
            {
                try
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, url);
                    using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode)
                    {
                        lastError = $"HTTP {(int)response.StatusCode}";
                        break;
                    }
                    string json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                    return (json, allowCustomHost, null);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    App.RecordEvent($"update-fetch-attempt-error url={url} ex={ex.GetType().Name} inner={ex.InnerException?.GetType().Name}");
                    lastError = ex is TaskCanceledException ? "连接超时" : "网络连接异常";
                }
            }
        }
        if (!allowCustomHost)
        {
            string? fallbackJson = await TryFetchLatestReleaseViaWebRedirectAsync(ct).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(fallbackJson))
            {
                App.RecordEvent("update-check-web-redirect-fallback");
                return (fallbackJson, allowCustomHost, null);
            }
        }
        return (null, allowCustomHost, lastError);
    }

    async Task<string?> TryFetchLatestReleaseViaWebRedirectAsync(CancellationToken ct)
    {
        if (customHandler != null) return null;
        string webLatestUrl = $"https://github.com/{ReleaseRepositoryOwner}/{ReleaseRepositoryName}/releases/latest";
        foreach (bool useProxy in new[] { false, true })
        {
            try
            {
                var handler = CreateResilientHandler(useProxy);
                handler.AllowAutoRedirect = false;
                using var webClient = new HttpClient(handler, disposeHandler: true) { Timeout = TimeSpan.FromSeconds(15) };
                webClient.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("YouPan", currentVersionText));

                using var req = new HttpRequestMessage(HttpMethod.Head, webLatestUrl);
                using var resp = await webClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                Uri? location = resp.Headers.Location ?? resp.RequestMessage?.RequestUri;
                if (location == null) continue;

                string path = location.IsAbsoluteUri ? location.AbsolutePath : location.OriginalString;
                const string marker = "/releases/tag/";
                int idx = path.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
                if (idx < 0) continue;

                string tag = Uri.UnescapeDataString(path[(idx + marker.Length)..].Trim('/'));
                if (!TryParseVersion(tag, out Version? parsedVersion)) continue;

                string ver = FormatVersion(parsedVersion!);
                string exeName = $"YouPan-Setup-{ver}-x64.exe";
                string shaName = exeName + ".sha256";
                string baseDownload = $"https://github.com/{ReleaseRepositoryOwner}/{ReleaseRepositoryName}/releases/download/{Uri.EscapeDataString(tag)}";
                var (atomBody, atomPublishedAt) = await TryFetchReleaseNotesFromAtomAsync(webClient, tag, ct).ConfigureAwait(false);

                return JsonSerializer.Serialize(new
                {
                    tag_name = tag,
                    draft = false,
                    prerelease = false,
                    body = atomBody,
                    published_at = atomPublishedAt,
                    assets = new[]
                    {
                        new { name = exeName, browser_download_url = $"{baseDownload}/{exeName}", size = 0L },
                        new { name = shaName, browser_download_url = $"{baseDownload}/{shaName}", size = 0L }
                    }
                });
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
            }
        }
        return null;
    }

    static async Task<(string Body, string PublishedAt)> TryFetchReleaseNotesFromAtomAsync(HttpClient webClient, string tag, CancellationToken ct)
    {
        try
        {
            string atomUrl = $"https://github.com/{ReleaseRepositoryOwner}/{ReleaseRepositoryName}/releases.atom";
            using var req = new HttpRequestMessage(HttpMethod.Get, atomUrl);
            req.Headers.Accept.ParseAdd("application/atom+xml");
            using var resp = await webClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return ("", "");
            string xml = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(xml)) return ("", "");

            var doc = System.Xml.Linq.XDocument.Parse(xml);
            System.Xml.Linq.XNamespace atom = "http://www.w3.org/2005/Atom";
            string encodedTag = Uri.EscapeDataString(tag);
            foreach (var entry in doc.Descendants(atom + "entry"))
            {
                string linkHref = entry.Element(atom + "link")?.Attribute("href")?.Value ?? "";
                string entryId = entry.Element(atom + "id")?.Value ?? "";
                if (!linkHref.Contains($"/releases/tag/{encodedTag}", StringComparison.OrdinalIgnoreCase) &&
                    !linkHref.Contains($"/releases/tag/{tag}", StringComparison.OrdinalIgnoreCase) &&
                    !entryId.EndsWith($"/{tag}", StringComparison.OrdinalIgnoreCase))
                    continue;

                string rawHtml = entry.Element(atom + "content")?.Value ?? "";
                string publishedAt = (entry.Element(atom + "updated")?.Value ?? "").Trim();
                string decoded = System.Net.WebUtility.HtmlDecode(rawHtml);
                string plain = System.Text.RegularExpressions.Regex.Replace(decoded, @"<li[^>]*>", "\n- ", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                plain = System.Text.RegularExpressions.Regex.Replace(plain, @"<(?:br|/p|/div|/li|/h[1-6])\s*/?>", "\n", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                plain = System.Text.RegularExpressions.Regex.Replace(plain, @"<[^>]+>", "");
                plain = plain.Replace("\r", "");
                plain = System.Text.RegularExpressions.Regex.Replace(plain, @"[ \t]+\n", "\n");
                plain = System.Text.RegularExpressions.Regex.Replace(plain, @"\n{3,}", "\n\n").Trim();
                return (plain, publishedAt);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
        }
        return ("", "");
    }

    static string? GetProxyBaseUrl()
    {
        string? envProxy = Environment.GetEnvironmentVariable("OFFWORKWIDGET_UPDATE_PROXY_URL");
        string raw = !string.IsNullOrWhiteSpace(envProxy) ? envProxy.Trim() : UpdateProxyBaseUrl.Trim();
        if (string.IsNullOrEmpty(raw)) return null;
        return raw.TrimEnd('/');
    }

    static System.Collections.Generic.List<string> BuildDownloadCandidates(string tag, string fileName, string directUrl)
    {
        var list = new System.Collections.Generic.List<string>(2);
        string? proxyBase = GetProxyBaseUrl();
        if (!string.IsNullOrEmpty(proxyBase) && !string.IsNullOrWhiteSpace(tag) && !string.IsNullOrWhiteSpace(fileName))
        {
            string proxyUrl = $"{proxyBase}/download/{Uri.EscapeDataString(tag)}/{Uri.EscapeDataString(fileName)}";
            list.Add(proxyUrl);
        }
        if (!list.Contains(directUrl))
            list.Add(directUrl);
        return list;
    }

    async Task<string> DownloadSmallTextWithFallbackAsync(string tag, string fileName, string directUrl, CancellationToken ct)
    {
        Exception? lastEx = null;
        foreach (string candidate in BuildDownloadCandidates(tag, fileName, directUrl))
        {
            try
            {
                return await DownloadSmallTextAsync(candidate, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { lastEx = ex; }
        }
        throw lastEx ?? new HttpRequestException("无法下载校验文件。");
    }

    async Task DownloadFileWithFallbackAsync(string tag, string fileName, string directUrl, string destinationPath, long expectedSize, CancellationToken ct)
    {
        var candidates = BuildDownloadCandidates(tag, fileName, directUrl);
        Exception? lastEx = null;
        for (int i = 0; i < candidates.Count; i++)
        {
            try
            {
                if (i > 0) SetPhase(UpdatePhase.Downloading, 0, "正在切换备用线路下载…", null, null);
                await DownloadFileWithProgressAsync(candidates[i], destinationPath, expectedSize, ct).ConfigureAwait(false);
                return;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                lastEx = ex;
                SafeDeleteFile(destinationPath);
            }
        }
        throw lastEx ?? new HttpRequestException("无法下载安装包。");
    }

    async Task<string> DownloadSmallTextAsync(string url, CancellationToken ct)
    {
        bool preferDirect = IsProxyUrl(url);
        using var dlClient = CreateDownloadClient(TimeSpan.FromSeconds(20), useProxy: !preferDirect);
        using var response = await dlClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    }

    async Task DownloadFileWithProgressAsync(string url, string destinationPath, long expectedSize, CancellationToken ct)
    {
        bool preferDirect = IsProxyUrl(url);
        using var dlClient = CreateDownloadClient(TimeSpan.FromMinutes(15), useProxy: !preferDirect);
        using var response = await dlClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        long totalBytes = response.Content.Headers.ContentLength ?? expectedSize;
        await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var target = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true);

        byte[] buffer = new byte[65536];
        long downloaded = 0;
        long lastReportedBytes = -1;
        var sw = Stopwatch.StartNew();

        int read;
        while ((read = await source.ReadAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false)) > 0)
        {
            await target.WriteAsync(buffer, 0, read, ct).ConfigureAwait(false);
            downloaded += read;

            if (sw.ElapsedMilliseconds >= 120 || downloaded == totalBytes || lastReportedBytes < 0)
            {
                sw.Restart();
                lastReportedBytes = downloaded;
                double ratio = totalBytes > 0 ? Math.Clamp((double)downloaded / totalBytes, 0, 1) : 0;
                string msg = totalBytes > 0
                    ? $"下载中 {(int)Math.Round(ratio * 100)}% ({downloaded / 1048576.0:0.0}/{totalBytes / 1048576.0:0.0} MB)"
                    : $"下载中 {downloaded / 1048576.0:0.0} MB";
                SetPhase(UpdatePhase.Downloading, ratio, msg, null, null);
            }
        }
        await target.FlushAsync(ct).ConfigureAwait(false);
    }

    bool IsProxyUrl(string url)
    {
        string? proxyBase = GetProxyBaseUrl();
        return !string.IsNullOrEmpty(proxyBase) && url.StartsWith(proxyBase, StringComparison.OrdinalIgnoreCase);
    }

    static void ConfigureApiClient(HttpClient client, string versionText)
    {
        client.Timeout = TimeSpan.FromSeconds(20);
        client.DefaultRequestHeaders.UserAgent.Clear();
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("YouPan", versionText));
        client.DefaultRequestHeaders.Accept.Clear();
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
    }

    static SocketsHttpHandler CreateResilientHandler(bool useProxy)
    {
        return new SocketsHttpHandler
        {
            UseProxy = useProxy,
            ConnectTimeout = TimeSpan.FromSeconds(8),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectCallback = ConnectIpv4PreferredAsync
        };
    }

    static async ValueTask<Stream> ConnectIpv4PreferredAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var addresses = await System.Net.Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct).ConfigureAwait(false);
        Array.Sort(addresses, static (a, b) =>
        {
            int ra = a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 0 : 1;
            int rb = b.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 0 : 1;
            return ra.CompareTo(rb);
        });
        Exception? lastError = null;
        foreach (var ip in addresses)
        {
            var socket = new System.Net.Sockets.Socket(ip.AddressFamily, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp)
            {
                NoDelay = true
            };
            try
            {
                using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                attemptCts.CancelAfter(TimeSpan.FromSeconds(5));
                await socket.ConnectAsync(ip, context.DnsEndPoint.Port, attemptCts.Token).ConfigureAwait(false);
                return new System.Net.Sockets.NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception ex)
            {
                socket.Dispose();
                if (ct.IsCancellationRequested) throw;
                lastError = ex;
            }
        }
        throw lastError ?? new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.HostNotFound);
    }

    HttpClient CreateDownloadClient(TimeSpan timeout, bool useProxy = true)
    {
        var client = customHandler != null
            ? new HttpClient(customHandler, disposeHandler: false) { Timeout = timeout }
            : new HttpClient(CreateResilientHandler(useProxy), disposeHandler: true) { Timeout = timeout };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("YouPan", currentVersionText));
        return client;
    }

    static async Task<string> ComputeFileSha256Async(string filePath, CancellationToken ct)
    {
        await using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true);
        using var sha = SHA256.Create();
        byte[] hash = await sha.ComputeHashAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash);
    }

    static void WriteUpdaterScript(
        string scriptPath,
        int targetPid,
        string version,
        string installerPath,
        string installDir,
        string appExePath,
        string setupLogPath,
        string errorStatePath)
    {
        static string PsQuote(string s) => "'" + s.Replace("'", "''") + "'";
        string script = $@"$ErrorActionPreference = 'Stop'
$targetPid = {targetPid}
$version = {PsQuote(version)}
$installer = {PsQuote(installerPath)}
$installDir = {PsQuote(installDir)}
$appExe = {PsQuote(appExePath)}
$setupLog = {PsQuote(setupLogPath)}
$errorState = {PsQuote(errorStatePath)}

function Write-Failure([int]$code, [string]$reason) {{
    $payload = @{{
        version = $version
        exitCode = $code
        reason = $reason
        logPath = $setupLog
        timestampUtc = [DateTime]::UtcNow.ToString('O')
    }} | ConvertTo-Json -Compress
    [System.IO.File]::WriteAllText($errorState, $payload, [System.Text.UTF8Encoding]::new($false))
}}

try {{
    # Wait for the running app process to save and exit cleanly.
    $deadline = [DateTime]::UtcNow.AddSeconds(20)
    while ([DateTime]::UtcNow -lt $deadline) {{
        $p = Get-Process -Id $targetPid -ErrorAction SilentlyContinue
        if ($null -eq $p) {{ break }}
        Start-Sleep -Milliseconds 200
    }}
    Start-Sleep -Milliseconds 500

    $args = @(
        '/VERYSILENT',
        '/SUPPRESSMSGBOXES',
        '/NORESTART',
        '/CLOSEAPPLICATIONS',
        ('/DIR=""' + $installDir + '""'),
        ('/LOG=""' + $setupLog + '""')
    )
    $proc = Start-Process -FilePath $installer -ArgumentList $args -Wait -PassThru -WindowStyle Hidden
    $exitCode = if ($null -ne $proc) {{ $proc.ExitCode }} else {{ -1 }}

    if ($exitCode -eq 0) {{
        if (Test-Path -LiteralPath $errorState) {{ Remove-Item -LiteralPath $errorState -Force -ErrorAction SilentlyContinue }}
        # Clean up downloaded installer and sha256 to avoid accumulating C: drive space (keep small log file).
        Remove-Item -LiteralPath $installer -Force -ErrorAction SilentlyContinue
        Remove-Item -LiteralPath ($installer + '.sha256') -Force -ErrorAction SilentlyContinue
        Start-Sleep -Milliseconds 300
        if (Test-Path -LiteralPath $appExe) {{
            Start-Process -FilePath (Join-Path $env:WINDIR 'explorer.exe') -ArgumentList ('""' + $appExe + '""')
        }}
    }} else {{
        Write-Failure $exitCode (""安装程序返回错误码 "" + $exitCode + ""，已保留日志。"")
        if (Test-Path -LiteralPath $appExe) {{
            Start-Process -FilePath (Join-Path $env:WINDIR 'explorer.exe') -ArgumentList ('""' + $appExe + '""')
        }}
    }}
}} catch {{
    Write-Failure -1 (""静默升级过程异常："" + $_.Exception.Message)
    if (Test-Path -LiteralPath $appExe) {{
        Start-Process -FilePath (Join-Path $env:WINDIR 'explorer.exe') -ArgumentList ('""' + $appExe + '""')
    }}
}}
";
        // UTF-8 with BOM ensures Windows PowerShell 5.1 parses Chinese paths and messages properly.
        File.WriteAllText(scriptPath, script, new UTF8Encoding(true));
    }

    internal static bool TryParseLatestRelease(string json, bool allowNonHttps, out CachedReleaseInfo? release)
    {
        release = null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;

            if (root.TryGetProperty("draft", out var draftProp) && draftProp.ValueKind == JsonValueKind.True)
                return false;
            if (root.TryGetProperty("prerelease", out var preProp) && preProp.ValueKind == JsonValueKind.True)
                return false;

            string tag = root.TryGetProperty("tag_name", out var tagProp) ? (tagProp.GetString() ?? "").Trim() : "";
            if (!TryParseVersion(tag, out Version? parsedVersion))
                return false;

            if (!root.TryGetProperty("assets", out var assetsProp) || assetsProp.ValueKind != JsonValueKind.Array)
                return false;

            string? exeName = null;
            string? exeUrl = null;
            long exeSize = 0;

            foreach (var asset in assetsProp.EnumerateArray())
            {
                string name = asset.TryGetProperty("name", out var n) ? (n.GetString() ?? "").Trim() : "";
                string url = asset.TryGetProperty("browser_download_url", out var u) ? (u.GetString() ?? "").Trim() : "";
                long size = asset.TryGetProperty("size", out var s) && s.TryGetInt64(out long sv) ? sv : 0;

                if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                if (!name.Contains("x64", StringComparison.OrdinalIgnoreCase)) continue;
                if (!IsAllowedDownloadUrl(url, allowNonHttps)) continue;

                exeName = name;
                exeUrl = url;
                exeSize = size;
                break;
            }

            if (string.IsNullOrEmpty(exeName) || string.IsNullOrEmpty(exeUrl))
                return false;

            string expectedShaName = exeName + ".sha256";
            string? shaName = null;
            string? shaUrl = null;
            foreach (var asset in assetsProp.EnumerateArray())
            {
                string name = asset.TryGetProperty("name", out var n) ? (n.GetString() ?? "").Trim() : "";
                string url = asset.TryGetProperty("browser_download_url", out var u) ? (u.GetString() ?? "").Trim() : "";
                if (!string.Equals(name, expectedShaName, StringComparison.OrdinalIgnoreCase)) continue;
                if (!IsAllowedDownloadUrl(url, allowNonHttps)) continue;
                shaName = name;
                shaUrl = url;
                break;
            }

            if (string.IsNullOrEmpty(shaName) || string.IsNullOrEmpty(shaUrl))
                return false;

            string body = root.TryGetProperty("body", out var bodyProp) ? (bodyProp.GetString() ?? "").Trim() : "";
            string published = root.TryGetProperty("published_at", out var pubProp) ? (pubProp.GetString() ?? "").Trim() : "";

            release = new CachedReleaseInfo(
                FormatVersion(parsedVersion!),
                tag,
                body,
                exeName,
                exeUrl,
                exeSize,
                shaName,
                shaUrl,
                published);
            return true;
        }
        catch
        {
            return false;
        }
    }

    internal static bool TryParseSha256File(string content, out string hashHex)
    {
        hashHex = "";
        if (string.IsNullOrWhiteSpace(content)) return false;
        string cleaned = content.Trim().TrimStart('\uFEFF');
        var lines = cleaned.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length == 0) return false;
        var tokens = lines[0].Split(new[] { ' ', '\t', '*' }, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0) return false;
        string token = tokens[0];
        if (token.Length != 64) return false;
        for (int i = 0; i < token.Length; i++)
        {
            char c = token[i];
            bool hex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
            if (!hex) return false;
        }
        hashHex = token.ToUpperInvariant();
        return true;
    }

    internal static bool TryParseVersion(string? raw, out Version? version)
    {
        version = null;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        string s = raw.Trim();
        if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase)) s = s.Substring(1);
        // Reject pre-release tags such as 1.1.24-beta.1
        if (s.Contains('-')) return false;
        string[] parts = s.Split('.');
        if (parts.Length < 2 || parts.Length > 4) return false;
        int[] nums = new int[4];
        for (int i = 0; i < parts.Length; i++)
        {
            if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out nums[i]) || nums[i] < 0)
                return false;
        }
        version = new Version(nums[0], nums[1], nums[2], nums[3]);
        return true;
    }

    static Version ResolveCurrentVersion()
    {
        var asm = Assembly.GetExecutingAssembly();
        string? info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(info))
        {
            string core = info.Split('+')[0];
            if (TryParseVersion(core, out Version? parsed) && parsed != null)
                return parsed;
        }
        var asmVer = asm.GetName().Version;
        if (asmVer != null)
            return new Version(Math.Max(0, asmVer.Major), Math.Max(0, asmVer.Minor), Math.Max(0, asmVer.Build), Math.Max(0, asmVer.Revision));
        return new Version(1, 1, 23, 0);
    }

    static string FormatVersion(Version v)
    {
        return v.Revision > 0
            ? $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}"
            : $"{v.Major}.{v.Minor}.{v.Build}";
    }

    void LoadCachedStateFromSettings()
    {
        if (TryParseVersion(settings.CachedUpdateVersion, out Version? cachedVer)
            && cachedVer! > currentVersion
            && !string.IsNullOrWhiteSpace(settings.CachedUpdateInstallerName)
            && !string.IsNullOrWhiteSpace(settings.CachedUpdateInstallerUrl)
            && !string.IsNullOrWhiteSpace(settings.CachedUpdateSha256Name)
            && !string.IsNullOrWhiteSpace(settings.CachedUpdateSha256Url))
        {
            availableUpdate = new CachedReleaseInfo(
                FormatVersion(cachedVer!),
                string.IsNullOrWhiteSpace(settings.CachedUpdateTag) ? "v" + FormatVersion(cachedVer!) : settings.CachedUpdateTag,
                settings.CachedUpdateNotes ?? "",
                settings.CachedUpdateInstallerName,
                settings.CachedUpdateInstallerUrl,
                settings.CachedUpdateInstallerSize,
                settings.CachedUpdateSha256Name,
                settings.CachedUpdateSha256Url,
                settings.CachedUpdatePublishedUtc ?? "");
        }
        else if (!string.IsNullOrWhiteSpace(settings.CachedUpdateVersion))
        {
            ClearCachedUpdate(notify: false);
        }
    }

    void SetCachedUpdate(CachedReleaseInfo info)
    {
        lock (stateLock)
        {
            availableUpdate = info;
            if (phase == UpdatePhase.Idle)
            {
                statusMessage = "";
            }
            settings.CachedUpdateVersion = info.Version;
            settings.CachedUpdateTag = info.Tag;
            settings.CachedUpdateNotes = info.ReleaseNotes;
            settings.CachedUpdateInstallerName = info.InstallerName;
            settings.CachedUpdateInstallerUrl = info.InstallerUrl;
            settings.CachedUpdateInstallerSize = info.InstallerSize;
            settings.CachedUpdateSha256Name = info.Sha256Name;
            settings.CachedUpdateSha256Url = info.Sha256Url;
            settings.CachedUpdatePublishedUtc = info.PublishedUtc;
        }
        SafePersistSettings();
        NotifyStateChanged();
    }

    void ClearCachedUpdate(bool notify = true)
    {
        bool hadCache;
        lock (stateLock)
        {
            hadCache = availableUpdate != null;
            availableUpdate = null;
            settings.CachedUpdateVersion = "";
            settings.CachedUpdateTag = "";
            settings.CachedUpdateNotes = "";
            settings.CachedUpdateInstallerName = "";
            settings.CachedUpdateInstallerUrl = "";
            settings.CachedUpdateInstallerSize = 0;
            settings.CachedUpdateSha256Name = "";
            settings.CachedUpdateSha256Url = "";
            settings.CachedUpdatePublishedUtc = "";
        }
        SafePersistSettings();
        if (notify && hadCache) NotifyStateChanged();
    }

    void LoadLastInstallFailure()
    {
        try
        {
            string path = GetInstallErrorPath();
            if (!File.Exists(path)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
            var root = doc.RootElement;
            string ver = root.TryGetProperty("version", out var v) ? (v.GetString() ?? "") : "";
            string reason = root.TryGetProperty("reason", out var r) ? (r.GetString() ?? "安装失败") : "安装失败";
            string logPath = root.TryGetProperty("logPath", out var l) ? (l.GetString() ?? "") : "";

            if (TryParseVersion(ver, out Version? failedVer) && failedVer! <= currentVersion)
            {
                ClearLastInstallFailureFile();
                return;
            }
            lock (stateLock)
            {
                phase = UpdatePhase.Error;
                errorMessage = $"上次安装 v{ver} 失败：{reason}";
                failureLogPath = logPath;
            }
        }
        catch { }
    }

    void ClearLastInstallFailureFile()
    {
        SafeDeleteFile(GetInstallErrorPath());
    }

    string GetInstallErrorPath() => Path.Combine(dataFolder, "updates", "last-update-error.json");

    void RecordUpdateAttempt(DateTimeOffset now)
    {
        lock (stateLock)
        {
            string timestamp = now.ToString("O", CultureInfo.InvariantCulture);
            if (storeUpdateQuery == null) settings.UpdateLastAttemptUtc = timestamp;
            else settings.StoreUpdateLastAttemptUtc = timestamp;
        }
        SafePersistSettings();
    }

    void RecordCheckOutcome(bool succeeded)
    {
        lock (stateLock)
        {
            if (storeUpdateQuery == null)
                settings.UpdateCheckFailureCount = succeeded ? 0 : Math.Clamp(settings.UpdateCheckFailureCount, 0, 2) + 1;
            else
                settings.StoreUpdateCheckFailureCount = succeeded ? 0 : Math.Clamp(settings.StoreUpdateCheckFailureCount, 0, 2) + 1;
        }
        SafePersistSettings();
        try { scheduleChanged.Release(); } catch (SemaphoreFullException) { }
    }

    bool TryGetLastAttemptUtc(out DateTimeOffset lastAttempt)
    {
        lock (stateLock)
        {
            return DateTimeOffset.TryParse(
                storeUpdateQuery == null ? settings.UpdateLastAttemptUtc : settings.StoreUpdateLastAttemptUtc,
                CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out lastAttempt);
        }
    }
    void SetPhase(UpdatePhase nextPhase, double progress, string status, string? error, string? logPath)
    {
        lock (stateLock)
        {
            phase = nextPhase;
            downloadProgress = progress;
            statusMessage = status;
            errorMessage = error;
            failureLogPath = logPath;
        }
        NotifyStateChanged();
    }

    void NotifyStateChanged()
    {
        var handler = StateChanged;
        if (handler != null)
            handler(GetSnapshot());
    }

    void SafePersistSettings()
    {
        try { persistSettings(); } catch { }
    }

    static bool IsAllowedDownloadUrl(string url, bool allowNonHttps)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)) return false;
        if (uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)) return true;
        return allowNonHttps && uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase);
    }

    static string GetReleaseApiUrl()
    {
        string? custom = Environment.GetEnvironmentVariable("OFFWORKWIDGET_UPDATE_API_URL");
        return !string.IsNullOrWhiteSpace(custom) ? custom.Trim() : LatestReleaseApiUrl;
    }

    static TimeSpan GetInitialDelay()
    {
        string? raw = Environment.GetEnvironmentVariable("OFFWORKWIDGET_UPDATE_FIRST_DELAY_SECONDS");
        if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double sec) && sec >= 0)
            return TimeSpan.FromSeconds(sec);
        return DefaultInitialDelay;
    }

    static TimeSpan GetCheckInterval()
    {
        string? raw = Environment.GetEnvironmentVariable("OFFWORKWIDGET_UPDATE_INTERVAL_HOURS");
        if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double hrs) && hrs > 0)
            return TimeSpan.FromHours(hrs);
        return DefaultCheckInterval;
    }

    static DateTimeOffset DefaultUtcNow()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        string? raw = Environment.GetEnvironmentVariable("OFFWORKWIDGET_UPDATE_CLOCK_OFFSET_HOURS");
        if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double offsetHours))
            return now.AddHours(offsetHours);
        return now;
    }

    static string SanitizePathSegment(string input)
    {
        var sb = new StringBuilder(input.Length);
        foreach (char c in input)
            sb.Append(char.IsLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_');
        return sb.Length > 0 ? sb.ToString() : "latest";
    }

    static string FormatDownloadError(Exception ex)
    {
        if (ex is InvalidDataException or InvalidOperationException) return ex.Message;
        if (ex is HttpRequestException) return "下载失败：网络连接异常，当前版本未受影响。";
        if (ex is TaskCanceledException or OperationCanceledException) return "下载超时，当前版本未受影响，请稍后重试。";
        if (ex is IOException io && (io.InnerException is System.Net.Sockets.SocketException
            || io.Message.Contains("transport", StringComparison.OrdinalIgnoreCase)
            || io.Message.Contains("response ended prematurely", StringComparison.OrdinalIgnoreCase)))
            return "下载中途网络连接断开，当前版本未受影响，请重试。";
        if (ex is IOException or UnauthorizedAccessException) return "写入更新文件失败，请检查磁盘空间或目录权限。";
        return "更新准备失败：" + ex.Message;
    }

    static void SafeDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    public string? ConsumeJustUpdatedVersion()
    {
        try
        {
            string marker = Path.Combine(dataFolder, "updates", "just-updated.txt");
            if (!File.Exists(marker)) return null;
            string ver = (File.ReadAllText(marker, Encoding.UTF8) ?? "").Trim();
            SafeDeleteFile(marker);
            if (string.IsNullOrEmpty(ver)) return null;
            string cur = currentVersionText ?? "";
            if (!string.Equals(ver.TrimStart('v', 'V'), cur.TrimStart('v', 'V'), StringComparison.OrdinalIgnoreCase))
                return null;
            return ver.TrimStart('v', 'V');
        }
        catch { return null; }
    }

    public static void CopyUpdateState(OffWorkWidget.Settings from, OffWorkWidget.Settings to)
    {
        to.UpdateLastAttemptUtc = from.UpdateLastAttemptUtc;
        to.UpdateCheckFailureCount = from.UpdateCheckFailureCount;
        to.StoreUpdateLastAttemptUtc = from.StoreUpdateLastAttemptUtc;
        to.StoreUpdateCheckFailureCount = from.StoreUpdateCheckFailureCount;
        to.StoreUpdateAvailableForVersion = from.StoreUpdateAvailableForVersion;
        to.IgnoredUpdateVersion = from.IgnoredUpdateVersion;
        to.CachedStoreUpdateVersion = from.CachedStoreUpdateVersion;
        to.IgnoredStoreUpdateVersion = from.IgnoredStoreUpdateVersion;
        to.CachedUpdateVersion = from.CachedUpdateVersion;
        to.CachedUpdateTag = from.CachedUpdateTag;
        to.CachedUpdateNotes = from.CachedUpdateNotes;
        to.CachedUpdateInstallerName = from.CachedUpdateInstallerName;
        to.CachedUpdateInstallerUrl = from.CachedUpdateInstallerUrl;
        to.CachedUpdateInstallerSize = from.CachedUpdateInstallerSize;
        to.CachedUpdateSha256Name = from.CachedUpdateSha256Name;
        to.CachedUpdateSha256Url = from.CachedUpdateSha256Url;
        to.CachedUpdatePublishedUtc = from.CachedUpdatePublishedUtc;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        try { lifetimeCts.Cancel(); } catch { }
        lifetimeCts.Dispose();
        // An in-flight check still owns this gate and releases it in finally.
        // SemaphoreSlim owns no kernel handle here; let it be collected after
        // those operations complete instead of racing their Release calls.
        if (ownsHttpClient)
        {
            http.Dispose();
            directHttp?.Dispose();
        }
    }
}
