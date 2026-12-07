using System.Net;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Core;

public partial class Dispatch
{
    private const string GlobalCatalog = "https://raw.githubusercontent.com/umaichanuwu/meta/refs/heads/master/hoyodata.json";
    private static readonly HttpClient catalogClient = new(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All });
    private static readonly Dictionary<string, string> BilibiliLaunchers = new()
    {
        ["hk4e"] = "https://sdk-static.mihoyo.com/hk4e_cn/mdk/launcher/api/resource?key=KAtdSsoQ&launcher_id=17&channel_id=14",
        ["hkrpg"] = "https://api-launcher-static.mihoyo.com/hkrpg_cn/mdk/launcher/api/resource?channel_id=14&key=fSPJNRwFHRipkprW&launcher_id=28&sub_channel_id=0"
    };
    private static readonly Dictionary<string, string> Languages = new()
    {
        ["zh-cn"] = "Chinese", ["en-us"] = "English", ["ja-jp"] = "Japanese", ["ko-kr"] = "Korean"
    };

    private readonly Dictionary<Version, List<LegacyPackage>> releases = new();
    private readonly Dictionary<Version, Version> releaseAliases = new();
    private string[] channelOrder = [];

    public static async Task<JObject> GetDispatchData() =>
        JObject.Parse(await catalogClient.GetStringAsync(GlobalCatalog));

    public IEnumerable<string> Versions => releases.Keys.Union(launcherArchives.Keys.Select(k => k.Version))
        .OrderDescending().Select(v => v.ToString());

    public static async Task<Dispatch> GetCatalogAsync(string game, CancellationToken ct = default)
    {
        var sources = new Dictionary<string, Task<JObject?>>
        {
            ["historyOS"] = ReadCatalog(GlobalCatalog, ct),
            ["historyCN"] = ReadCatalog($"https://raw.githubusercontent.com/orilights/pkg_version/main/{game}_versions.json", ct)
        };
        if (game is "hk4e" or "hkrpg")
            sources["launcherArchive"] = ReadCatalog($"https://data.jsdelivr.com/v1/package/gh/{LauncherHistory}@master/flat", ct);
        if (game == "hk4e")
            sources["earlyGlobal"] = ReadCatalog($"https://data.jsdelivr.com/v1/package/gh/{GenshinHistory}@main/flat", ct);
        if (BilibiliLaunchers.TryGetValue(game, out var oldLauncher))
            sources["historyBilibili"] = ReadCatalog(oldLauncher, ct);
        var result = new Dispatch { channelOrder = Utils.GetSophonServers(game).ToArray() };
        foreach (var channel in result.channelOrder)
        {
            var (launcher, id) = Utils.GetSophonIds(game, channel);
            var endpoint = new Uri(new Uri(Utils.GetSophonData(channel)["apiBase"]), "getGamePackages");
            sources[channel] = ReadCatalog($"{endpoint}?launcher_id={launcher}&game_ids[]={id}", ct);
        }
        var responses = await Task.WhenAll(sources.Values);
        // The OS catalog abbreviates the original Star Rail 1.0.5 PC build as 1.0.
        if (game == "hkrpg") result.releaseAliases[new Version(1, 0, 0)] = new Version(1, 0, 5);
        foreach (var channel in result.channelOrder)
        {
            var (_, id) = Utils.GetSophonIds(game, channel);
            var products = (await sources[channel])?["data"]?["game_packages"];
            var product = products?.FirstOrDefault(p => (string?)p["game"]?["id"] == id);
            if (product?["main"] is JObject main) result.AddLauncher(channel, main);
        }
        var cn = await sources["historyCN"];
        if (cn != null)
            foreach (var release in cn.Properties()) result.AddChineseRelease(game, release.Name, release.Value);
        if ((await sources["historyOS"])?[game] is JObject os) result.AddGlobalReleases(game, os, cn);
        if (sources.TryGetValue("historyBilibili", out var old) && (await old)?["data"] is JObject data &&
            (string?)data["sdk"]?["channel_id"] == "14" && (string?)data["sdk"]?["sub_channel_id"] == "0")
            result.AddLegacyLauncher("Bilibili", data);
        if (sources.TryGetValue("launcherArchive", out var archive)) result.AddLauncherArchiveIndex(game, await archive);
        if (sources.TryGetValue("earlyGlobal", out var history)) result.AddGenshinArchiveIndex(await history);
        if (game == "hkrpg") result.AddStarRailPackages();
        if (result.releases.Count == 0 && responses.All(response => response == null))
            throw new IOException("The legacy package catalogs could not be reached.");
        return result;
    }

    private void AddStarRailPackages()
    {
        // The Bilibili 1.4 launcher used channel 14/0 with SDK 3.5.0.
        const string buildRoot = "https://autopatchcn.bhsr.com/client/cn/20230926141222_ZKWHBONxYlx8PGYQ/";
        AddIndex("1.4.0", "Bilibili", buildRoot + "unzip");
        AddFullArchive("1.4.0", "Bilibili", new LegacyFile(buildRoot + "StarRail_1.4.0.zip",
            18_289_024_858, "4d4073654720207497268308c2fba4f7"));
        const string patchRoot = "https://autopatchcn.bhsr.com/client/hkrpg_cn/28/";
        AddUpdate("1.4.0", "Bilibili", "1.3.0", new LegacyFile(patchRoot + "game_1.3.0_1.4.0_hdiff_cf0TAR8x7V6kC3Kt.zip",
            10_123_366_289, "DB6866CD6D4F428AC62313BD276F74E9"));
        AddUpdate("1.4.0", "Bilibili", "1.2.0", new LegacyFile(patchRoot + "game_1.2.0_1.4.0_hdiff_x4fjngaYvkbW7itI.zip",
            12_545_343_211, "2CCD6350ADC7A7D68390DB7D1B66F2C6"));
        Add("1.4.0", "Bilibili", "sdk", "Channel SDK", new LegacyFile(
            "https://webstatic.mihoyo.com/upload/operation_location/2022/09/28/caa06ec075419baf78c499da7507cbfd_7515300895901663126.zip",
            2_408_482, "caa06ec075419baf78c499da7507cbfd"));

        // The 2.6 OS launcher published the full voice packs under a separate build directory.
        const string voiceRoot = "https://autopatchos.starrails.com/client/download/20241010190408_dBpHKR9R4M5ENpDG/PC/";
        foreach (var (language, checksum) in new[]
        {
            ("zh-cn", "6fa94ddffb28e5a61ad068fd3dc22646"), ("en-us", "ff592214749c7b10352cd8dd607921b8"),
            ("ja-jp", "e7cce8f8a4f76cc9cb1ef4272573adb7"), ("ko-kr", "dc1441ccea9ba1bfabb6cea126ad81ab")
        })
            AddVoice("2.6.0", "OS", language, new LegacyFile(voiceRoot + Languages[language] + ".7z", Md5: checksum));

        // HoYoverse Help Center article 52306165052313 lists the standalone Epic build.
        AddFullArchive("3.0.0", "Epic",
            new LegacyFile("https://autopatchos.starrails.com/client/client/20250116222353_8F7qLy0G97T1junt/StarRail_3.0.0_epic.7z"));
    }

    private static async Task<string?> ReadText(string url, CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            return await catalogClient.GetStringAsync(url, timeout.Token);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested &&
            ex is HttpRequestException or OperationCanceledException)
        {
            Console.WriteLine($"Could not read {url}: {ex.Message}");
            return null;
        }
    }

    private static async Task<JObject?> ReadCatalog(string url, CancellationToken ct)
    {
        if (await ReadText(url, ct) is not { } json) return null;
        try { return JObject.Parse(json); }
        catch (JsonException ex) { Console.WriteLine($"Invalid catalog {url}: {ex.Message}"); return null; }
    }

    private static Version? ParseTag(string? tag) =>
        Version.TryParse(tag, out var v) ? (v.Build < 0 ? new Version(v.Major, v.Minor, 0) : v) : null;

    private Version? ResolveTag(string? tag) =>
        ParseTag(tag) is { } version ? releaseAliases.GetValueOrDefault(version, version) : null;

    private void Add(string? tag, string channel, string id, string name, params LegacyFile?[] files)
    {
        if (ParseTag(tag) is not { } version || files.Length == 0 ||
            files.Any(f => f == null || !Uri.TryCreate(f.Url, UriKind.Absolute, out var uri) || uri.Scheme != "https")) return;
        if (!releases.TryGetValue(version, out var packages)) releases[version] = packages = new();
        packages.Add(new(channel, id, name, files.Select(f => f!).ToArray()));
    }

    private void AddIndex(string? tag, string channel, string? root, string name = "pkg_version", bool inferred = false)
    {
        if (!string.IsNullOrWhiteSpace(root))
            Add(tag, channel, "files", "Files", new LegacyFile($"{root.TrimEnd('/')}/{name}") { Inferred = inferred });
    }

    private void AddFullArchive(string? tag, string channel, params LegacyFile?[] files)
    {
        bool multipart = files.Length > 1 || files is [{ VolumePattern: not null }];
        Add(tag, channel, multipart ? LegacyPackage.MultipartArchive : LegacyPackage.SingleArchive,
            multipart ? "Full archive (multipart)" : "Full archive (single file)", files);
    }

    private static LegacyFile? FileFrom(JToken? entry, string url = "url", string size = "size", string md5 = "md5")
    {
        if (entry?[url]?.Value<string>() is not { Length: > 0 } path) return null;
        long.TryParse((string?)entry[size], out var bytes);
        return new(path, bytes, (string?)entry[md5] ?? "");
    }

    private void AddVoice(string? tag, string channel, string? language, LegacyFile? file, Version? from = null)
    {
        if (language == null || file == null) return;
        // Full Mandarin archives are shared. Deltas for the two locales can have distinct filenames and checksums.
        if (from == null && language == "zh-tw") language = "zh-cn";
        string? label = language == "zh-tw" ? "Chinese (zh-TW)" : Languages.GetValueOrDefault(language);
        if (label == null) return;
        if (from == null)
            Add(tag, channel, $"voice-{language}", $"Voice ({label})", file);
        else
            Add(tag, channel, $"voice-update-{language}-{from}", $"Voice update ({label}, from {from})", file);
    }

    private void AddLauncher(string channel, JObject main)
    {
        var major = main["major"];
        var tag = (string?)major?["version"];
        if (ParseTag(tag) == null) return;
        AddIndex(tag, channel, (string?)major!["res_list_url"]);
        if (major["game_pkgs"] is JArray parts)
            AddFullArchive(tag, channel, parts.Select(p => FileFrom(p)).ToArray());
        if (major["audio_pkgs"] is JArray voices)
            foreach (var voice in voices) AddVoice(tag, channel, (string?)voice["language"], FileFrom(voice));
        if (main["patches"] is JArray patches)
            foreach (var patch in patches)
            {
                if (ParseTag((string?)patch["version"]) is not { } from) continue;
                if (patch["game_pkgs"] is JArray files)
                    AddUpdate(tag, channel, from.ToString(), files.Select(p => FileFrom(p)).ToArray());
                if (patch["audio_pkgs"] is JArray audio)
                    foreach (var voice in audio) AddVoice(tag, channel, (string?)voice["language"], FileFrom(voice), from);
            }
    }

    private void AddUpdate(string? tag, string channel, string? from, params LegacyFile?[] files)
    {
        if (ParseTag(from) is { } version) Add(tag, channel, $"update-{version}", $"Update (from {version})", files);
    }

    private void AddChineseRelease(string game, string tag, JToken release)
    {
        string? scatter = (string?)release["decompressed_path"];
        var full = FileFrom(release["game"]?["full"], md5: "checksum");
        if (game == "hkrpg" && full != null && Uri.TryCreate(full.Url, UriKind.Absolute, out var archive))
        {
            scatter ??= new Uri(archive, "unzip").AbsoluteUri;
            if (release["voice"] is not JObject { Count: > 0 })
                foreach (var (language, label) in Languages)
                    AddVoice(tag, "CN", language, new LegacyFile(new Uri(archive, label + ".zip").AbsoluteUri) { Inferred = true });
        }
        AddIndex(tag, "CN", scatter, inferred: string.IsNullOrWhiteSpace((string?)release["decompressed_path"]));
        AddFullArchive(tag, "CN", full);
        if (release["game"]?["segments"] is JArray parts)
            AddFullArchive(tag, "CN", parts.Select(p => FileFrom(p, md5: "checksum")).ToArray());
        if (release["voice"] is JObject voices)
            foreach (var voice in voices.Properties()) AddVoice(tag, "CN", voice.Name, FileFrom(voice.Value, md5: "checksum"));
        if (release["update"] is JObject patches)
            foreach (var patch in patches.Properties())
            {
                if (ParseTag(patch.Name) is not { } from) continue;
                AddUpdate(tag, "CN", patch.Name, FileFrom(patch.Value["game"], md5: "checksum"));
                if (patch.Value["voice"] is JObject audio)
                    foreach (var v in audio.Properties()) AddVoice(tag, "CN", v.Name, FileFrom(v.Value, md5: "checksum"), from);
            }
    }

    private void AddLegacyLauncher(string channel, JObject data)
    {
        if (data["game"]?["latest"] is not JObject latest) return;
        string? tag = (string?)latest["version"];
        AddIndex(tag, channel, (string?)latest["decompressed_path"]);
        AddFullArchive(tag, channel, FileFrom(latest, "path", "package_size"));
        if (latest["segments"] is JArray parts)
            AddFullArchive(tag, channel, parts.Select(p => FileFrom(p, "path", "package_size")).ToArray());
        if (latest["voice_packs"] is JArray voices)
            foreach (var voice in voices) AddVoice(tag, channel, (string?)voice["language"], FileFrom(voice, "path", "package_size"));
        if (data["game"]?["diffs"] is JArray diffs)
            foreach (var patch in diffs)
            {
                if (ParseTag((string?)patch["version"]) is not { } from) continue;
                AddUpdate(tag, channel, from.ToString(), FileFrom(patch, "path", "package_size"));
                if (patch["voice_packs"] is JArray audio)
                    foreach (var v in audio) AddVoice(tag, channel, (string?)v["language"], FileFrom(v, "path", "package_size"), from);
            }
        if (channel == "Bilibili") Add(tag, channel, "sdk", "Channel SDK", FileFrom(data["sdk"], "path", "package_size"));
    }

    private static string? Template(JToken? table, Version version) => (table as JObject)?.Properties()
        .Where(p => ParseTag(p.Name) is { } v && v <= version)
        .OrderByDescending(p => ParseTag(p.Name)).Select(p => (string?)p.Value).FirstOrDefault();

    private void AddGlobalReleases(string game, JObject os, JObject? cn)
    {
        var builds = (os["hashes"] as JObject)?.Properties()
            .Select(p => (Version: ResolveTag(p.Name), Hash: (string?)p.Value)) ?? [];
        // These separately released PC hotfixes are absent from the OS hash table.
        if (game == "hk4e")
            builds = builds.Concat(new[]
            {
                ("1.0.1", "20201013_3b7397f5d6363f9c"), ("1.3.2", "20210210_b0516858014fc457"),
                ("1.5.1", "20210430_27ad367085356fd4"), ("1.6.1", "20210609_eea40505c6337fd1"),
                ("4.0.1", "20230821151229_NAlBxGiyKlVXWZQJ")
            }.Select(p => (ParseTag(p.Item1), (string?)p.Item2)));
        if (game == "nap")
        {
            // The V2 volumes contain the 1.0.1 client, even though their physical filenames still say 1.0.0.
            AddFullArchive("1.0.1", "OS", new LegacyFile("https://autopatchos.zenlesszonezero.com/package_download/op/client_app/os/download/20240705172854_AtlPxrNABnzrUyln/volumezip/ZenlessZoneZero_1.0.0_V_v2.zip.$4"));
            AddUpdate("1.0.1", "OS", "1.0.0", new LegacyFile("https://autopatchos.zenlesszonezero.com/pclauncher/nap_global/game_1.0.0_1.0.1_diff_YzQyHCCajeQGxVEl.zip", 393_541_286));
        }
        foreach (var (version, hash) in builds)
            if (version != null && !string.IsNullOrWhiteSpace(hash))
                AddGlobalBuild(game, os, cn, version, hash);

        var updates = (os["updatesHashes"] as JObject)?.Properties()
            .OrderBy(p => ResolveTag(p.Name)).ToArray() ?? [];
        Version? previous = null;
        foreach (var update in updates)
        {
            if (ResolveTag(update.Name) is not { } version) continue;
            var from = ResolveTag((string?)os["updatesHashesSpecial"]?[update.Name]) ?? previous;
            string? hash = (string?)update.Value;
            // Only correct the specific mislabelled records, so a future upstream replacement is used as published.
            if (game == "hk4e" && version == new Version(4, 1, 0) && hash == "QSwRBvbj1gaAs7zG") from = new(4, 0, 1);
            if (game == "nap" && version == new Version(2, 6, 0) && hash == "QHOqULqfyPFBKahs") from = new(2, 4, 0);
            if (game == "hkrpg" && version == new Version(3, 0, 0) && hash == "IcczPVrnPTaCKPnOg") hash = "IccPVrnPTaCKPnOg";
            if (from != null && !string.IsNullOrWhiteSpace(hash)) AddGlobalUpdate(game, os, version, from.ToString(), hash);
            previous = version;
        }
        if (game == "hk4e")
            foreach (var (from, to, hash) in new[]
            {
                ("1.2.0", "1.3.2", "sHu9eOFd"), ("1.3.0", "1.3.2", "ryqTKPYO"),
                ("1.4.0", "1.5.1", "oqrQ8WNB"), ("1.5.0", "1.5.1", "MF8HJNzT"),
                ("1.5.0", "1.6.1", "jRaDqCViH5ZwBeMU"), ("1.5.1", "1.6.1", "qTZ0thJzedLnAHsc"),
                ("1.6.0", "1.6.1", "nUOVRNMH4fb1tJsC"), ("4.0.0", "4.0.1", "JNhULRDxB2ntig48")
            })
                AddGlobalUpdate(game, os, Version.Parse(to), from, hash);
    }

    private void AddGlobalUpdate(string game, JObject os, Version version, string from, string hash)
    {
        if (Template(os["urls"]?["update"], version) is not { } patch) return;
        if (game == "hk4e" && version == new Version(1, 1, 0)) patch = patch.Replace("/update/hk4e_global/", "/pc_diff/");
        var tag = version.ToString();
        AddUpdate(tag, "OS", from, new LegacyFile(patch.Replace("$0", hash).Replace("$2", from).Replace("$3", tag)));
    }

    private void AddGlobalBuild(string game, JObject os, JObject? cn, Version version, string hash)
    {
        var tag = version.ToString();
        var full = Template(os["urls"]?["full"], version)?.Replace("$0", hash).Replace("$1", tag);
        if (string.IsNullOrEmpty(full)) return;
        if (game == "hk4e" && version.Major == 4 && version.Minor == 0 && !full.EndsWith("$4")) full += ".$4";
        if (game == "nap" && tag == "1.3.0") full = full.Replace("_AS.zip", "_AS_DLL.zip");
        var scatter = ((string?)os["scatterURL"])?.Replace("$0", hash);
        if (game == "hkrpg" && version < new Version(1, 5, 0))
        {
            full = full.Replace("/PC/", "/");
            scatter = scatter?.Replace("/PC/", "/");
        }
        AddIndex(tag, "OS", scatter, (string?)os["filesIndexOptions"]?["index"] ?? "pkg_version",
            inferred: version < ParseTag((string?)os["minVersion"]));
        AddFullArchive(tag, "OS", new LegacyFile(full));
        var folder = new Uri(new Uri(full), ".");
        if (game == "hkrpg" && cn?[tag]?["game"]?["segments"] is JArray { Count: > 0 })
        {
            var split = full.EndsWith("$4") ? full : full + ".$4";
            if (split != full) AddFullArchive(tag, "OS", new LegacyFile(split) { Inferred = true });
            if (folder.AbsolutePath.EndsWith("/PC/"))
                AddFullArchive(tag, "OS", new LegacyFile(split.Replace("/PC/", "/PC/download/")) { Inferred = true });
        }
        if (game == "nap" || (game == "hkrpg" && folder.AbsolutePath.EndsWith("/PC/download/")))
            folder = new Uri(folder, "../");
        foreach (var (language, label) in Languages)
        {
            var name = (string?)cn?[tag]?["voice"]?[language]?["name"];
            // Build directories differ across regions. Reuse only the archive filename, then verify the OS URL.
            if (string.IsNullOrEmpty(name))
                name = game switch
                {
                    "hkrpg" => label + (version < new Version(2, 5, 0) ? ".zip" : ".7z"),
                    "hk4e" when version >= new Version(1, 5, 0) =>
                        $"Audio_{(language == "en-us" ? "English(US)" : label)}_{tag}.zip",
                    "nap" when version >= new Version(1, 1, 0) => language switch
                    {
                        "zh-cn" => "audio_zip_Cn.zip", "en-us" => "audio_zip_En.zip",
                        "ja-jp" => "audio_zip_Jp.zip", "ko-kr" => "audio_zip_Kr.zip", _ => null
                    },
                    _ => null
                };
            if (!string.IsNullOrEmpty(name))
            {
                var voice = new LegacyFile(new Uri(folder, Uri.EscapeDataString(name)).AbsoluteUri)
                {
                    Inferred = game == "hkrpg" && version < new Version(1, 5, 0) && cn?[tag]?["voice"]?[language] == null
                };
                AddVoice(tag, "OS", language, voice);
                // The official 3.0 Epic and OS clients have identical game files apart from config.ini and the Epic SDK.
                if (game == "hkrpg" && tag == "3.0.0") AddVoice(tag, "Epic", language, voice);
            }
        }
    }

    private List<LegacyPackage> PackagesFor(string version) =>
        ResolveTag(version) is { } tag && releases.TryGetValue(tag, out var packages) ? packages : [];

    public IEnumerable<string> GetChannels(string version)
    {
        var tag = ResolveTag(version);
        var recorded = PackagesFor(version).Select(p => p.Channel)
            .Concat(launcherArchives.Keys.Where(k => k.Version == tag).Select(k => k.Channel)).ToHashSet();
        return channelOrder.Where(recorded.Contains).Union(recorded);
    }

    private async Task<IEnumerable<LegacyPackage>> GetCandidatesAsync(string version, string? channel, string? id, CancellationToken ct)
    {
        var tag = ResolveTag(version);
        var archives = launcherArchives.Where(a => a.Key.Version == tag &&
            (channel == null || channel == a.Key.Channel));
        var snapshots = await Task.WhenAll(archives.SelectMany(a =>
            a.Value.Select(url => ReadArchivedPackages(a.Key.Version, a.Key.Channel, url, ct))));
        return snapshots.SelectMany(p => p).Concat(PackagesFor(version)).Where(p => (channel == null || p.Channel == channel) &&
            (id == null || p.Id.Equals(id, StringComparison.OrdinalIgnoreCase) ||
             p.IsFullArchive && (id.Equals("zip", StringComparison.OrdinalIgnoreCase) ||
                                 id.Equals("Full archive", StringComparison.OrdinalIgnoreCase)) ||
             id.Equals("update", StringComparison.OrdinalIgnoreCase) && p.Id.StartsWith("update-") ||
             p.Name.Equals(id, StringComparison.OrdinalIgnoreCase)));
    }

    public async Task<List<LegacyPackageOption>> GetPackageOptionsAsync(string version, CancellationToken ct = default,
        string? channel = null, string? id = null)
    {
        var check = new LegacyAvailability(ct);
        var candidates = await GetCandidatesAsync(version, channel, id, ct);
        var groups = candidates.GroupBy(p => (p.Channel, p.Id));
        var found = await Task.WhenAll(groups.Select(check.CheckOptions));
        return found.OfType<LegacyPackageOption>().OrderBy(o => o.Package.Id switch
        {
            "files" => 0, LegacyPackage.SingleArchive => 1, LegacyPackage.MultipartArchive => 2,
            var key when key.StartsWith("voice-") && !key.StartsWith("voice-update-") => 3, "sdk" => 5, _ => 4
        }).ThenByDescending(o => ParseTag(o.Package.Id[(o.Package.Id.LastIndexOf('-') + 1)..]))
          .ThenBy(o => o.Package.Id.StartsWith("voice-update-")).ToList();
    }

    public async Task<List<LegacyPackage>> GetAvailableAsync(string version, CancellationToken ct = default,
        string? channel = null, string? id = null) =>
        (await GetPackageOptionsAsync(version, ct, channel, id)).Where(o => o.IsAvailable).Select(o => o.Package).ToList();

    public static async Task<List<string>> GetDispatchVersions(string game) =>
        (await GetCatalogAsync(game)).Versions.ToList();

    public static async Task<List<string>> GetPackages(string game, string version) =>
        (await (await GetCatalogAsync(game)).GetPackageOptionsAsync(version, channel: "OS")).Select(o => o.Package)
            .Select(p => p.Id.StartsWith("update-") ? "Update" : p.IsFullArchive ? "ZIP" : p.Name).Distinct().ToList();

    // Before channel selection, tasks saved the OS download URL and filenames but no package descriptor.
    private static LegacyPackage? OriginalPackage(string id, string savedUrl, IReadOnlySet<string> names)
    {
        if (!Uri.TryCreate(savedUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return null;
        var directory = new UriBuilder(uri) { Path = uri.AbsolutePath.TrimEnd('/') + "/" }.Uri;
        if (id == "files") return new("OS", id, id, [new LegacyFile(new Uri(directory, "pkg_version").AbsoluteUri)]);
        var direct = new LegacyFile(savedUrl);
        if (names.Count == 1 && names.Contains(direct.FileName)) return new("OS", id, id, [direct]);
        if (names.Any(n => n.Length == 0 || n is "." or ".." || n.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)) return null;
        return new("OS", id, id, names.Order(StringComparer.Ordinal)
            .Select(n => new LegacyFile(new Uri(directory, Uri.EscapeDataString(n)).AbsoluteUri)).ToArray());
    }

    public static async Task<(SophonManifestProto, string)> RestoreFilesAsync(string game, string version, string id,
        LegacyPackage? savedPackage, string savedUrl, IReadOnlySet<string> names, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (names.Count == 0) throw new IOException("The task has no saved filenames.");
        var check = new LegacyAvailability(ct);
        var original = savedPackage ?? OriginalPackage(id.ToLowerInvariant(), savedUrl, names);
        if (original != null && await check.TryRestore(original, names, useSavedMetadata: savedPackage != null) is { } restored)
            return restored;

        var catalog = await GetCatalogAsync(game, ct);
        string channel = savedPackage?.Channel ?? "OS";
        foreach (var candidate in await catalog.GetCandidatesAsync(version, channel, savedPackage?.Id ?? id, ct))
            if (await check.TryRestore(candidate, names) is { } match) return match;
        throw new IOException($"The original set of saved files could not be restored for {game} {version} ({channel}).");
    }

    public static async Task<(SophonManifestProto, string)> GetFiles(string game, string version, string mode)
    {
        var catalog = await GetCatalogAsync(game);
        var package = (await catalog.GetAvailableAsync(version, channel: "OS", id: mode)).FirstOrDefault();
        return package == null ? throw new IOException($"No available {mode} download for {game} {version} (OS).")
            : await package.LoadAsync();
    }

    public static Task<(SophonManifestProto, string)> GetZIPFiles(string game, string version) => GetFiles(game, version, "zip");
    public static Task<(SophonManifestProto, string)> GetUpdateFiles(string game, string version) => GetFiles(game, version, "update");
}
