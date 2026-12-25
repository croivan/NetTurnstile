using System.Net;
using System.Text.Json;

namespace NetTurnstile.Core;

/// <summary>Asks GitHub which version is the newest. Nothing is downloaded or installed.</summary>
public static class UpdateCheck
{
    public const string ReleasesPage = "https://github.com/croivan/NetTurnstile/releases/latest";

    static string Address =>
#if DEBUG // lets a test answer in place of GitHub; release builds always ask GitHub
        Environment.GetEnvironmentVariable("NETTURNSTILE_UPDATE_URL") ??
#endif
        "https://api.github.com/repos/croivan/NetTurnstile/releases/latest";

    /// <summary>The newest published version, or null when nothing has been published.</summary>
    public static async Task<Version?> LatestAsync()
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("NetTurnstile");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        using var response = await http.GetAsync(Address);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        using var release = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var tag = release.RootElement.GetProperty("tag_name").GetString() ?? "";
        return Version.TryParse(tag.TrimStart('v'), out var version) ? version : null;
    }
}
