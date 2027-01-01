using System.Diagnostics;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace STLauncher.Core;

public sealed class UpdateCheckResult
{
    public bool HasUpdate { get; set; }
    public string CurrentVersion { get; set; } = UpdateChecker.AppVersion;
    public string LatestVersion { get; set; } = string.Empty;
    public string TagName { get; set; } = string.Empty;
    public string ReleaseNotes { get; set; } = string.Empty;
    public string HtmlUrl { get; set; } = string.Empty;
    public string? AssetDownloadUrl { get; set; }
    public string? AssetName { get; set; }
    public long AssetSize { get; set; }
    public string? Error { get; set; }
}

public static class UpdateChecker
{
    public const string AppVersion = "1.1.0";
    public const string RepoOwner = "Richardoooo";
    public const string RepoName = "ST-Launcher";
    public const string LatestReleaseApiUrl = $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";
    public const string ReleasesPageUrl = $"https://github.com/{RepoOwner}/{RepoName}/releases";

    public static int CompareVersions(string? a, string? b)
    {
        var pa = ParseNumericSegments(a);
        var pb = ParseNumericSegments(b);
        var max = Math.Max(pa.Length, pb.Length);
        for (var i = 0; i < max; i++)
        {
            var va = i < pa.Length ? pa[i] : 0;
            var vb = i < pb.Length ? pb[i] : 0;
            if (va != vb) return va.CompareTo(vb);
        }
        return 0;
    }

    private static int[] ParseNumericSegments(string? version)
    {
        if (string.IsNullOrWhiteSpace(version)) return [0];
        var cleaned = version.Trim();
        if (cleaned.StartsWith('v') || cleaned.StartsWith('V'))
            cleaned = cleaned[1..];
        var dashIdx = cleaned.IndexOfAny(['-', '+', ' ']);
        if (dashIdx >= 0) cleaned = cleaned[..dashIdx];
        var parts = cleaned.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return [0];
        var nums = new int[parts.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            nums[i] = int.TryParse(parts[i], out var n) ? n : 0;
        }
        return nums;
    }

    public static async Task<UpdateCheckResult> CheckLatestReleaseAsync(string currentVersion = AppVersion, CancellationToken ct = default)
    {
        var result = new UpdateCheckResult { CurrentVersion = currentVersion };
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("ST-Launcher", currentVersion));
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

            using var resp = await client.GetAsync(LatestReleaseApiUrl, ct);
            if (!resp.IsSuccessStatusCode)
            {
                result.Error = $"HTTP {(int)resp.StatusCode}";
                return result;
            }

            var json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var tag = root.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() ?? string.Empty : string.Empty;
            result.TagName = tag;
            result.LatestVersion = tag.TrimStart('v', 'V');
            result.ReleaseNotes = root.TryGetProperty("body", out var bodyEl) ? bodyEl.GetString() ?? string.Empty : string.Empty;
            result.HtmlUrl = root.TryGetProperty("html_url", out var urlEl) ? urlEl.GetString() ?? ReleasesPageUrl : ReleasesPageUrl;

            if (root.TryGetProperty("assets", out var assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
            {
                JsonElement? picked = null;
                foreach (var asset in assetsEl.EnumerateArray())
                {
                    var name = asset.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? string.Empty : string.Empty;
                    if (name.Equals("ST-Launcher.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        picked = asset;
                        break;
                    }
                    if (picked is null && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                        picked = asset;
                }
                if (picked.HasValue)
                {
                    result.AssetName = picked.Value.TryGetProperty("name", out var pn) ? pn.GetString() : null;
                    result.AssetDownloadUrl = picked.Value.TryGetProperty("browser_download_url", out var pu) ? pu.GetString() : null;
                    result.AssetSize = picked.Value.TryGetProperty("size", out var ps) ? ps.GetInt64() : 0;
                }
            }

            result.HasUpdate = !string.IsNullOrWhiteSpace(result.LatestVersion)
                               && CompareVersions(result.LatestVersion, currentVersion) > 0;
            return result;
        }
        catch (Exception ex)
        {
            result.Error = ex.Message;
            return result;
        }
    }

    public static async Task DownloadAndScheduleReplaceAsync(UpdateCheckResult update, Action<int>? onProgress = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(update.AssetDownloadUrl))
            throw new InvalidOperationException("该版本未提供可直接下载的 .exe 文件。");

        if (!update.AssetDownloadUrl.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase)
            && !update.AssetDownloadUrl.StartsWith("https://objects.githubusercontent.com/", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("拒绝从非官方来源下载更新。");

        var currentExe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(currentExe) || !currentExe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            || Path.GetFileName(currentExe).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("当前运行环境不是独立 ST-Launcher.exe，请打开发布页手动更新。");

        var safeVer = new string(update.LatestVersion.Where(c => char.IsLetterOrDigit(c) || c == '.' || c == '-').ToArray());
        var tempExe = Path.Combine(Path.GetTempPath(), $"ST-Launcher-update-{safeVer}-{Guid.NewGuid():N}.exe");

        using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("ST-Launcher", AppVersion));
        using var resp = await client.GetAsync(update.AssetDownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();

        var totalBytes = resp.Content.Headers.ContentLength ?? update.AssetSize;
        await using (var src = await resp.Content.ReadAsStreamAsync(ct))
        await using (var dst = new FileStream(tempExe, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            var buffer = new byte[64 * 1024];
            long readTotal = 0;
            int lastPct = -1;
            int read;
            while ((read = await src.ReadAsync(buffer, ct)) > 0)
            {
                await dst.WriteAsync(buffer.AsMemory(0, read), ct);
                readTotal += read;
                if (totalBytes > 0)
                {
                    var pct = (int)Math.Clamp(readTotal * 100 / totalBytes, 0, 100);
                    if (pct != lastPct) { lastPct = pct; onProgress?.Invoke(pct); }
                }
            }
        }

        var downloadedSize = new FileInfo(tempExe).Length;
        if (downloadedSize < 100 * 1024 || (update.AssetSize > 0 && downloadedSize != update.AssetSize))
        {
            try { File.Delete(tempExe); } catch { }
            throw new InvalidOperationException("下载文件校验失败，请重试或前往发布页手动下载。");
        }

        var pid = Environment.ProcessId;
        var scriptPath = Path.Combine(Path.GetTempPath(), $"st-launcher-update-{Guid.NewGuid():N}.cmd");
        var script = string.Join("\r\n", [
            "@echo off",
            "chcp 65001 >nul",
            ":waitloop",
            $"tasklist /FI \"PID eq {pid}\" 2>nul | find \"{pid}\" >nul",
            "if not errorlevel 1 (",
            "  ping 127.0.0.1 -n 2 >nul",
            "  goto waitloop",
            ")",
            "set RETRIES=0",
            ":copyloop",
            $"copy /y \"{tempExe}\" \"{currentExe}\" >nul",
            "if errorlevel 1 (",
            "  set /a RETRIES+=1",
            "  if %RETRIES% LSS 10 (",
            "    ping 127.0.0.1 -n 2 >nul",
            "    goto copyloop",
            "  )",
            "  goto cleanup",
            ")",
            $"start \"\" \"{currentExe}\"",
            ":cleanup",
            $"del /q \"{tempExe}\" >nul 2>&1",
            "del /q \"%~f0\" >nul 2>&1",
        ]);
        File.WriteAllText(scriptPath, script, new UTF8Encoding(false));

        Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"{scriptPath}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
        });
    }
}
