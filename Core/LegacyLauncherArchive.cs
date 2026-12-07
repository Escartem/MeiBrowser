using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace Core;

public partial class Dispatch
{
    private const string LauncherHistory = "TomyJan/GenshinImpact-Client-Version";
    private const string GenshinHistory = "JRSKelvin/GenshinRepository";
    private readonly Dictionary<(Version Version, string Channel), List<string>> launcherArchives = new();
    private readonly ConcurrentDictionary<string, List<LegacyPackage>> archivedPackages = new();

    private void AddArchive(Version version, string channel, string url)
    {
        if (!launcherArchives.TryGetValue((version, channel), out var urls))
            launcherArchives[(version, channel)] = urls = new();
        urls.Add(url);
    }

    private void AddLauncherArchiveIndex(string game, JObject? index)
    {
        if (index?["files"] is not JArray files) return;
        string folder = game == "hk4e" ? "/GI/Win/Game/" : "/SR/Win/Game/";
        // Prefer the release-only response. A REL+PRE response also contains the complete current release.
        foreach (var path in files.Select(f => (string?)f["name"]).OfType<string>().OrderBy(p => p.Contains("+PRE")))
        {
            if (!path.StartsWith(folder, StringComparison.Ordinal) || !path.EndsWith(".json", StringComparison.Ordinal)) continue;
            var parts = path[folder.Length..^5].Split('/');
            if (parts is not [("CN" or "OS"), var file] || !file.StartsWith("REL", StringComparison.Ordinal)) continue;
            if (ParseTag(file[3..].Split('+')[0]) is not { } version) continue;
            AddArchive(version, parts[0], $"https://raw.githubusercontent.com/{LauncherHistory}/master{path}");
        }
    }

    private void AddGenshinArchiveIndex(JObject? index)
    {
        if (index?["files"] is not JArray files) return;
        foreach (var path in files.Select(f => (string?)f["name"]).OfType<string>())
        {
            if (!path.StartsWith("/Version ", StringComparison.Ordinal) || !path.EndsWith(".md", StringComparison.Ordinal)) continue;
            if (ParseTag(path[9..^3]) is { } version)
                AddArchive(version, "OS", $"https://raw.githubusercontent.com/{GenshinHistory}/main{path}");
        }
    }

    [GeneratedRegex(@"https://autopatchhk\.yuanshen\.com/client_app/[\w/-]+/(?:(?<kind>game|zh-cn|zh-tw|en-us|ja-jp|ko-kr)_)?(?<from>\d+\.\d+\.\d+)_(?<to>\d+\.\d+\.\d+)_h?diff_\w+\.(?:zip|7z)\b")]
    private static partial Regex GenshinPatches();

    private async Task<List<LegacyPackage>> ReadArchivedPackages(Version version, string channel, string url, CancellationToken ct)
    {
        if (archivedPackages.TryGetValue(url, out var recorded)) return recorded;
        var snapshot = new Dispatch();
        if (url.EndsWith(".md", StringComparison.Ordinal))
        {
            // Some link captions swap languages or versions. The official filename identifies the actual patch.
            if (await ReadText(url, ct) is { } text)
                foreach (Match link in GenshinPatches().Matches(text))
                {
                    if (ParseTag(link.Groups["to"].Value) != version || ParseTag(link.Groups["from"].Value) is not { } from) continue;
                    var file = new LegacyFile(link.Value);
                    var kind = link.Groups["kind"].Value;
                    if (kind is "" or "game") snapshot.AddUpdate(version.ToString(), channel, from.ToString(), file);
                    else snapshot.AddVoice(version.ToString(), channel, kind, file, from);
                }
        }
        else if ((await ReadCatalog(url, ct))?["data"] is JObject data)
        {
            if (data["game_packages"] is JArray { Count: 1 } games && games[0]["main"] is JObject main &&
                ParseTag((string?)main["major"]?["version"]) == version)
                snapshot.AddLauncher(channel, main);
            else if (ParseTag((string?)data["game"]?["latest"]?["version"]) == version)
                snapshot.AddLegacyLauncher(channel, data);
        }
        // Keep the records for this catalog, while each selection still checks the actual CDN files again.
        return snapshot.releases.TryGetValue(version, out var packages) ? archivedPackages.GetOrAdd(url, packages) : [];
    }
}
