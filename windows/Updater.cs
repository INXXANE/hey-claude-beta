using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace HeyClaude;

/// <summary>
/// Looks for a newer version on the public download page, but only when the user asks for it.
/// A running program can't replace its own file, so the new version is started from a separate
/// folder, puts itself in place of the old one and starts from there.
/// </summary>
static class Updater
{
    /// <param name="News">What has changed since this version, the newest first.</param>
    public sealed record Build(int Number, string Url, long Size, string Sha256, string[] News);

    static string Url => Environment.GetEnvironmentVariable("HEYCLAUDE_TEST_UPDATES")
        ?? "https://api.github.com/repos/INXXANE/hey-claude-beta/releases?per_page=50";
    static string Folder => Path.Combine(Store.Folder, "update");
    public static int Current => Assembly.GetExecutingAssembly().GetName().Version?.Build ?? 0;

    /// <summary>The answer lists releases of both apps; the laptop's are called laptop-1, laptop-2 and so on.</summary>
    public static Build? Newest(string releases, int since)
    {
        using JsonDocument all = JsonDocument.Parse(releases);
        Build? best = null;
        var news = new List<(int Number, string Line)>();
        foreach (JsonElement release in all.RootElement.EnumerateArray())
        {
            string tag = release.GetProperty("tag_name").GetString() ?? "";
            if (!tag.StartsWith("laptop-") || !int.TryParse(tag[7..], out int number)) continue;
            if (number > since && release.TryGetProperty("body", out JsonElement body) && body.GetString() is string text)
                news.AddRange(text.Split('\n').Where(l => l.StartsWith("- ")).Select(l => (number, l[2..].Trim())));
            if (number <= (best?.Number ?? 0)) continue;
            foreach (JsonElement a in release.GetProperty("assets").EnumerateArray())
            {
                string digest = a.TryGetProperty("digest", out JsonElement d) ? d.GetString() ?? "" : "";
                if (a.GetProperty("name").GetString() != "HeyClaude.exe" || !digest.StartsWith("sha256:")) continue;
                best = new Build(number, a.GetProperty("browser_download_url").GetString()!, a.GetProperty("size").GetInt64(), digest[7..], Array.Empty<string>());
            }
        }
        if (best == null) return null;
        return best with { News = news.Where(n => n.Number <= best.Number).OrderByDescending(n => n.Number).Select(n => n.Line).Distinct().Take(12).ToArray() };
    }

    static HttpClient Client()
    {
        var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("HeyClaude");
        return http;
    }

    /// <summary>Only looks. Null when this version is the newest.</summary>
    public static async Task<Build?> Check()
    {
        using HttpClient http = Client();
        using var brief = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        Build? newest = Newest(await http.GetStringAsync(Url, brief.Token), Current);
        if (newest == null || newest.Number <= Current)
        {
            Store.Log($"No newer version (newest is {newest?.Number})");
            return null;
        }
        Store.Log("There is version " + newest.Number);
        return newest;
    }

    /// <summary>Returns the downloaded file.</summary>
    public static async Task<string> Download(Build newest, Action<int> progress)
    {
        using HttpClient http = Client();
        Store.Log("Downloading version " + newest.Number);
        // Say so now rather than after the download.
        string trial = Environment.ProcessPath + ".tmp";
        File.WriteAllText(trial, "");
        File.Delete(trial);

        Directory.CreateDirectory(Folder);
        string file = Path.Combine(Folder, "HeyClaude.exe");
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long done = 0;
        using (HttpResponseMessage answer = await http.GetAsync(newest.Url, HttpCompletionOption.ResponseHeadersRead))
        using (Stream from = await answer.EnsureSuccessStatusCode().Content.ReadAsStreamAsync())
        using (FileStream to = File.Create(file))
        {
            var buffer = new byte[128 * 1024];
            while (true)
            {
                using var stalled = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                int n = await from.ReadAsync(buffer, stalled.Token);
                if (n == 0) break;
                await to.WriteAsync(buffer.AsMemory(0, n));
                hash.AppendData(buffer, 0, n);
                done += n;
                progress((int)(100 * done / Math.Max(newest.Size, 1)));
            }
        }
        if (done != newest.Size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(newest.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The download was damaged.");
        return file;
    }

    /// <summary>Hands over to the new version. This one has to quit right afterwards.</summary>
    public static void Start(string file) =>
        Process.Start(new ProcessStartInfo(file) { ArgumentList = { "--replace", Environment.ProcessId.ToString(), Environment.ProcessPath! } });

    /// <summary>Runs in the new version.</summary>
    public static void Replace(int old, string target)
    {
        try
        {
            using Process p = Process.GetProcessById(old);
            p.WaitForExit(20_000);
        }
        catch (ArgumentException) { /* already gone */ }
        try
        {
            string beside = target + ".tmp";
            File.Copy(Environment.ProcessPath!, beside, true);
            for (int attempt = 1; ; attempt++)
            {
                try { File.Move(beside, target, true); break; }
                // A virus scanner can hold on to the file for a moment.
                catch (Exception e) when (attempt < 20 && e is IOException or UnauthorizedAccessException) { Thread.Sleep(500); }
            }
            Store.Log("Updated to version " + Current);
        }
        catch (Exception e) { Store.Log("Update failed: " + e.Message); }
        Process.Start(target);
    }

    /// <summary>Removes the download once it has done its job.</summary>
    public static void CleanUp() => Task.Run(() =>
    {
        for (int i = 0; i < 10 && Directory.Exists(Folder); i++)
        {
            Thread.Sleep(1_000);
            try { Directory.Delete(Folder, true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* still running */ }
        }
    });
}
