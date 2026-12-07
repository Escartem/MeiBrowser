using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Core;

public sealed record LegacyFile(string Url, long Size = 0, string Md5 = "")
{
    // A filename guessed for a build with no published record is offered only if the CDN confirms it.
    internal bool Inferred { get; init; }

    internal string FileName => Uri.UnescapeDataString(new Uri(Url).Segments[^1]);

    internal string? VolumePattern
    {
        get
        {
            if (!Uri.TryCreate(Url, UriKind.Absolute, out var uri)) return null;
            if (uri.AbsolutePath.EndsWith(".$4", StringComparison.Ordinal)) return Url;
            if (!uri.AbsolutePath.EndsWith(".001", StringComparison.Ordinal)) return null;
            return uri.GetLeftPart(UriPartial.Path)[..^3] + "$4" + uri.Query + uri.Fragment;
        }
    }

    internal LegacyFile Volume(string pattern, int number)
    {
        if (number == 1 && FileName.EndsWith(".001", StringComparison.Ordinal)) return this;
        var uri = new Uri(pattern);
        return new LegacyFile(uri.GetLeftPart(UriPartial.Path)[..^2] +
            number.ToString("D3", CultureInfo.InvariantCulture) + uri.Query + uri.Fragment);
    }
}

public sealed record LegacyPackageOption(LegacyPackage Package, bool IsAvailable);

public sealed record LegacyPackage(string Channel, string Id, string Name, LegacyFile[] Files)
{
    internal const string SingleArchive = "zip-single";
    internal const string MultipartArchive = "zip-multipart";
    internal bool IsFullArchive => Id is SingleArchive or MultipartArchive or "zip";
    internal static readonly HttpClient Client = new();

    // The index is JSON Lines. Field order and the length of the first record vary by build.
    internal static async Task<JObject?> ReadIndexEntry(StreamReader reader, CancellationToken ct)
    {
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var entry = JObject.Parse(line);
            if (entry["remoteName"]?.Type != JTokenType.String || string.IsNullOrWhiteSpace((string?)entry["remoteName"]))
                throw new InvalidDataException("The file index contains an entry without a filename.");
            return entry;
        }
        return null;
    }

    internal async Task<(SophonManifestProto, string)> LoadIndexAsync(CancellationToken ct, IReadOnlySet<string>? names = null)
    {
        var manifest = new SophonManifestProto();
        var index = new Uri(Files.Single().Url);
        var remaining = names?.ToHashSet(StringComparer.Ordinal);
        using var stream = await Client.GetStreamAsync(index, ct);
        using var reader = new StreamReader(stream);
        while (remaining is not { Count: 0 } && await ReadIndexEntry(reader, ct) is { } entry)
        {
            string name = entry.Value<string>("remoteName")!;
            if (remaining != null && !remaining.Remove(name)) continue;
            manifest.Assets.Add(new SophonManifestAssetProperty
            {
                AssetName = name,
                AssetHashMd5 = entry.Value<string>("md5") ?? "",
                AssetSize = entry.Value<long>("fileSize")
            });
        }
        if (remaining is { Count: > 0 }) throw new InvalidDataException($"{remaining.Count} saved files are missing from the index.");
        return (manifest, new Uri(index, ".").AbsoluteUri);
    }

    public async Task<(SophonManifestProto, string)> LoadAsync(CancellationToken ct = default)
    {
        if (Id == "files") return await LoadIndexAsync(ct);
        var manifest = new SophonManifestProto();
        foreach (var file in Files)
        {
            manifest.Assets.Add(new SophonManifestAssetProperty
            {
                AssetName = file.FileName,
                AssetHashMd5 = file.Md5,
                AssetSize = file.Size,
                SourceUrl = file.Url
            });
        }
        return (manifest, new Uri(new Uri(Files[0].Url), ".").AbsoluteUri);
    }
}

public sealed partial class SophonManifestAssetProperty
{
    // An archive can have its own origin or query string, even within a multipart package.
    internal string? SourceUrl { get; init; }
}

// Shared only while checking one version. Re-selecting a version checks the CDN again.
internal sealed class LegacyAvailability(CancellationToken cancellationToken)
{
    private sealed record Probe(long Size, byte[] Prefix);
    private readonly Dictionary<string, Task<Probe?>> probes = new();
    private readonly SemaphoreSlim slots = new(10);

    private Task<Probe?> Check(string url)
    {
        lock (probes)
        {
            if (!probes.TryGetValue(url, out var task))
                probes[url] = task = ReadPrefix(url);
            return task;
        }
    }

    private async Task<Probe?> ReadPrefix(string url)
    {
        await slots.WaitAsync(cancellationToken);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(12));
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Range = new RangeHeaderValue(0, 511);
            using var reply = await LegacyPackage.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (reply.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone or HttpStatusCode.Forbidden) return null;
            reply.EnsureSuccessStatusCode();
            if (reply.Content.Headers.ContentType?.MediaType is "text/html" or "application/xml") return null;
            if (reply.StatusCode == HttpStatusCode.PartialContent && reply.Content.Headers.ContentRange?.From != 0) return null;
            long size = reply.StatusCode == HttpStatusCode.PartialContent
                ? reply.Content.Headers.ContentRange?.Length ?? 0 : reply.Content.Headers.ContentLength ?? 0;
            using var stream = await reply.Content.ReadAsStreamAsync(timeout.Token);
            var bytes = new byte[512];
            int count = await stream.ReadAtLeastAsync(bytes, bytes.Length, false, timeout.Token);
            if (count == 0 || (count < 32 && Encoding.ASCII.GetString(bytes, 0, count).Trim() == ">.<")) return null;
            return new(size, bytes[..count]);
        }
        finally { slots.Release(); }
    }

    private static ReadOnlySpan<byte> SevenZip => [0x37, 0x7a, 0xbc, 0xaf, 0x27, 0x1c];

    private static bool IsArchive(byte[] prefix) =>
        prefix.AsSpan().StartsWith("PK\u0003\u0004"u8) ||
        prefix.AsSpan().StartsWith("PK\u0007\u0008"u8) ||
        (prefix.Length >= 22 && prefix.AsSpan().StartsWith("PK\u0005\u0006"u8)) ||
        prefix.AsSpan().StartsWith(SevenZip);

    private async Task<LegacyFile?> CheckFile(LegacyFile file, string id, bool first)
    {
        if (id == "files")
        {
            await slots.WaitAsync(cancellationToken);
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(12));
                using var stream = await LegacyPackage.Client.GetStreamAsync(file.Url, timeout.Token);
                using var reader = new StreamReader(stream);
                return await LegacyPackage.ReadIndexEntry(reader, timeout.Token) == null ? null : file;
            }
            finally { slots.Release(); }
        }
        var probe = await Check(file.Url);
        if (probe == null) return null;
        if (first && !IsArchive(probe.Prefix)) return null;
        if (file.Size > 0 && probe.Size > 0 && probe.Size != file.Size && !id.StartsWith("voice-")) return null;
        // Some launcher records report another language's size. Keep the published MD5 for the actual download.
        return file with { Size = probe.Size > 0 ? probe.Size : file.Size };
    }

    private const int MaxZipTail = 22 + ushort.MaxValue;

    private static bool HasZipEnd(ReadOnlySpan<byte> tail)
    {
        for (int i = tail.Length - 22; i >= 0; i--)
            if (tail[i..].StartsWith("PK\u0005\u0006"u8) &&
                i + 22 + BinaryPrimitives.ReadUInt16LittleEndian(tail[(i + 20)..]) == tail.Length) return true;
        return false;
    }

    private async Task<byte[]> ReadZipTail(LegacyFile last, int length)
    {
        if (await Check(last.Url) is { } cached && cached.Prefix.Length == last.Size) return cached.Prefix;
        long start = last.Size - length;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        foreach (var range in new[] { new RangeHeaderValue(null, length), new RangeHeaderValue(start, last.Size - 1) })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, last.Url);
            request.Headers.Range = range;
            using var reply = await LegacyPackage.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (reply.StatusCode == HttpStatusCode.PartialContent && reply.Content.Headers.ContentRange?.From == start)
            {
                var tail = new byte[length];
                using var partial = await reply.Content.ReadAsStreamAsync(timeout.Token);
                await partial.ReadExactlyAsync(tail, timeout.Token);
                return tail;
            }
            if (reply.StatusCode != HttpStatusCode.OK ||
                reply.Content.Headers.ContentLength is long size && size != last.Size) continue;
            // Some CDNs ignore suffix ranges but honor absolute offsets. Try both before streaming the last volume.
            if (range.Ranges.Single().From == null && last.Size > MaxZipTail) continue;
            using var stream = await reply.Content.ReadAsStreamAsync(timeout.Token);
            var end = new byte[(int)Math.Min(MaxZipTail, last.Size)];
            long skip = last.Size - end.Length;
            while (skip > 0)
            {
                int read = await stream.ReadAsync(end.AsMemory(0, (int)Math.Min(end.Length, skip)), timeout.Token);
                if (read == 0) return [];
                skip -= read;
                timeout.CancelAfter(TimeSpan.FromSeconds(12));
            }
            await stream.ReadExactlyAsync(end, timeout.Token);
            return end;
        }
        return [];
    }

    private async Task<bool> EndsZip(List<LegacyFile> parts)
    {
        // A missing middle volume must not turn the preceding volumes into a selectable full archive.
        var last = parts[^1];
        var tail = await ReadZipTail(last, (int)Math.Min(last.Size, 22));
        if (tail.Length == 0) return false;
        if (HasZipEnd(tail)) return true;
        int length = (int)Math.Min(last.Size, MaxZipTail);
        if (tail.Length < length)
        {
            tail = await ReadZipTail(last, length);
            if (tail.Length < length) return false;
            if (HasZipEnd(tail)) return true;
        }
        // With a very small last volume, the end record or its comment can span the cut.
        for (int i = parts.Count - 2; i >= 0 && tail.Length < MaxZipTail; i--)
        {
            int take = (int)Math.Min(parts[i].Size, MaxZipTail - tail.Length);
            var previous = await ReadZipTail(parts[i], take);
            if (previous.Length < take) return false;
            tail = [.. previous.AsSpan(previous.Length - take), .. tail];
            if (HasZipEnd(tail)) return true;
        }
        return false;
    }

    private async Task<LegacyFile[]> FindVolumes(LegacyFile first, string pattern)
    {
        var parts = new List<LegacyFile>();
        long total = 0;
        ulong sevenZipSize = 0;
        for (int i = 1; i <= 999; i++)
        {
            var part = first.Volume(pattern, i);
            var probe = await Check(part.Url);
            if (probe == null) break;
            if (probe.Size <= 0 || (i == 1 && !IsArchive(probe.Prefix))) return [];
            if (i == 1 && probe.Prefix.Length >= 32 && probe.Prefix.AsSpan().StartsWith(SevenZip))
            {
                sevenZipSize = 32 + BinaryPrimitives.ReadUInt64LittleEndian(probe.Prefix.AsSpan(12)) +
                    BinaryPrimitives.ReadUInt64LittleEndian(probe.Prefix.AsSpan(20));
            }
            if (part.Size > 0 && part.Size != probe.Size) return [];
            parts.Add(part with { Size = probe.Size });
            total += probe.Size;
            if (sevenZipSize != 0 && (ulong)total >= sevenZipSize)
                return (ulong)total == sevenZipSize ? parts.ToArray() : [];
        }
        return sevenZipSize == 0 && parts.Count > 0 && await EndsZip(parts) ? parts.ToArray() : [];
    }

    private static int VolumeNumber(string name) =>
        Path.GetExtension(name) is { Length: 4 } ext &&
        int.TryParse(ext.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : 0;

    private static IEnumerable<(LegacyFile File, bool First)> SavedArchives(LegacyPackage package, IReadOnlySet<string> names)
    {
        if (package.IsFullArchive && package.Files is [{ VolumePattern: { } pattern } first])
        {
            foreach (string name in names)
            {
                int number = VolumeNumber(name);
                if (number == 0) continue;
                var file = first.Volume(pattern, number);
                if (file.FileName == name) yield return (file, number == 1);
            }
            yield break;
        }
        for (int i = 0; i < package.Files.Length; i++)
        {
            var file = package.Files[i];
            if (names.Contains(file.FileName))
                yield return (file, i == 0 && !(package.IsFullArchive && VolumeNumber(file.FileName) > 1));
        }
    }

    public async Task<(SophonManifestProto, string)?> TryRestore(LegacyPackage package, IReadOnlySet<string> names,
        bool useSavedMetadata = false)
    {
        try
        {
            if (package.Id == "files")
                return await package.LoadIndexAsync(cancellationToken, names);

            var saved = SavedArchives(package, names).ToArray();
            if (!names.SetEquals(saved.Select(s => s.File.FileName))) return null;
            // A stored descriptor already has download metadata. The downloader can verify completed files offline.
            if (useSavedMetadata && saved.All(s => s.File.Size > 0))
                return await (package with { Files = saved.Select(s => s.File).ToArray() }).LoadAsync(cancellationToken);
            var files = await Task.WhenAll(saved.Select(s => CheckFile(s.File, package.Id, s.First)));
            if (files.All(f => f != null))
                return await (package with { Files = files.Select(f => f!).ToArray() }).LoadAsync(cancellationToken);
        }
        catch (Exception ex) when (IsProbeFailure(ex)) { Console.WriteLine($"Could not restore {package.Name}: {ex.Message}"); }
        return null;
    }

    private bool IsProbeFailure(Exception ex) => !cancellationToken.IsCancellationRequested &&
        ex is HttpRequestException or IOException or InvalidDataException or JsonException or OperationCanceledException;

    public async Task<LegacyPackageOption?> CheckOptions(IEnumerable<LegacyPackage> candidates)
    {
        foreach (var package in candidates)
        {
            try
            {
                if (package.IsFullArchive && package.Files is [{ VolumePattern: { } pattern } first])
                {
                    var parts = await FindVolumes(first, pattern);
                    if (parts.Length > 0) return new(package with { Files = parts }, true);
                }
                else
                {
                    var files = await Task.WhenAll(package.Files.Select((f, i) => CheckFile(f, package.Id, i == 0)));
                    if (files.All(f => f != null)) return new(package with { Files = files.Select(f => f!).ToArray() }, true);
                }
            }
            catch (Exception ex) when (IsProbeFailure(ex)) { Console.WriteLine($"Could not check {package.Name}: {ex.Message}"); }
        }
        var recorded = candidates.FirstOrDefault(p => p.Files.All(f => !f.Inferred));
        return recorded == null ? null : new(recorded, false);
    }
}
