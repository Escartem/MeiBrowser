using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Newtonsoft.Json.Linq;

namespace Core;

public sealed record LegacyFile(string Url, long Size = 0, string Md5 = "")
{
    // A filename guessed for a build with no published record is offered only if the CDN confirms it.
    internal bool Inferred { get; init; }
}

public sealed record LegacyPackageOption(LegacyPackage Package, bool IsAvailable);

public sealed record LegacyPackage(string Channel, string Id, string Name, LegacyFile[] Files)
{
    internal static readonly HttpClient Client = new();

    public async Task<(SophonManifestProto, string)> LoadAsync()
    {
        var manifest = new SophonManifestProto();
        if (Id == "files")
        {
            var index = new Uri(Files.Single().Url);
            using var stream = await Client.GetStreamAsync(index);
            using var reader = new StreamReader(stream);
            while (await reader.ReadLineAsync() is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                var entry = JObject.Parse(line);
                manifest.Assets.Add(new SophonManifestAssetProperty
                {
                    AssetName = entry.Value<string>("remoteName")!,
                    AssetHashMd5 = entry.Value<string>("md5") ?? "",
                    AssetSize = entry.Value<long>("fileSize")
                });
            }
            return (manifest, new Uri(index, ".").AbsoluteUri);
        }

        foreach (var file in Files)
        {
            manifest.Assets.Add(new SophonManifestAssetProperty
            {
                AssetName = Uri.UnescapeDataString(new Uri(file.Url).Segments.Last()),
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
            if (reply.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone) return null;
            reply.EnsureSuccessStatusCode();
            if (reply.Content.Headers.ContentType?.MediaType is "text/html" or "application/xml") return null;
            if (reply.StatusCode == HttpStatusCode.PartialContent && reply.Content.Headers.ContentRange?.From != 0) return null;
            long size = reply.StatusCode == HttpStatusCode.PartialContent
                ? reply.Content.Headers.ContentRange?.Length ?? 0 : reply.Content.Headers.ContentLength ?? 0;
            if (size is > 0 and <= 3) return null; // Some expired Star Rail packages serve ">.<" with HTTP 200.
            using var stream = await reply.Content.ReadAsStreamAsync(timeout.Token);
            var bytes = new byte[512];
            int count = await stream.ReadAtLeastAsync(bytes, bytes.Length, false, timeout.Token);
            if (count <= 3 || (count < 32 && Encoding.ASCII.GetString(bytes, 0, count).Trim() == ">.<")) return null;
            return new(size, bytes[..count]);
        }
        finally { slots.Release(); }
    }

    private static ReadOnlySpan<byte> SevenZip => [0x37, 0x7a, 0xbc, 0xaf, 0x27, 0x1c];

    private static bool IsArchive(byte[] prefix) =>
        prefix.AsSpan().StartsWith("PK\u0003\u0004"u8) ||
        (prefix.Length >= 22 && prefix.AsSpan().StartsWith("PK\u0005\u0006"u8)) ||
        prefix.AsSpan().StartsWith(SevenZip);

    private async Task<LegacyFile?> CheckFile(LegacyFile file, string id, bool first)
    {
        var probe = await Check(file.Url);
        if (probe == null) return null;
        if (id == "files")
        {
            var text = Encoding.UTF8.GetString(probe.Prefix).TrimStart('\uFEFF', ' ', '\r', '\n');
            if (!text.StartsWith('{') || !text.Contains("\"remoteName\"")) return null;
        }
        else
        {
            if (first && !IsArchive(probe.Prefix)) return null;
            if (file.Size > 0 && probe.Size > 0 && probe.Size != file.Size && !id.StartsWith("voice-")) return null;
        }
        // Some launcher records report another language's size. Keep the published MD5 for the actual download.
        return file with { Size = probe.Size > 0 ? probe.Size : file.Size };
    }

    private async Task<bool> EndsZip(LegacyFile last)
    {
        // A missing middle volume must not turn the preceding volumes into a selectable full archive.
        if (last.Size < 22) return false;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        // Most archives end in a 22-byte record. Only fetch the larger range if there may be a ZIP comment.
        foreach (int length in new[] { 22, 65557 })
        {
            long start = Math.Max(0, last.Size - length);
            using var request = new HttpRequestMessage(HttpMethod.Get, last.Url);
            request.Headers.Range = new RangeHeaderValue(null, last.Size - start);
            using var reply = await LegacyPackage.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (reply.StatusCode != HttpStatusCode.PartialContent || reply.Content.Headers.ContentRange?.From != start) return false;
            var tail = new byte[(int)(last.Size - start)];
            using var stream = await reply.Content.ReadAsStreamAsync(timeout.Token);
            await stream.ReadExactlyAsync(tail, timeout.Token);
            for (var i = tail.Length - 22; i >= 0; i--)
                if (tail.AsSpan(i).StartsWith("PK\u0005\u0006"u8) &&
                    i + 22 + BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(i + 20)) == tail.Length) return true;
            if (start == 0) break;
        }
        return false;
    }

    private async Task<LegacyFile[]> FindVolumes(string template)
    {
        var parts = new List<LegacyFile>();
        long total = 0;
        ulong sevenZipSize = 0;
        string VolumeUrl(int number) => template.Replace("$4", number.ToString("D3"));
        for (int i = 1; i <= 999; i++)
        {
            string url = VolumeUrl(i);
            var probe = await Check(url);
            if (probe == null) break;
            if (probe.Size <= 0 || (i == 1 && !IsArchive(probe.Prefix))) return [];
            if (i == 1 && probe.Prefix.Length >= 32 && probe.Prefix.AsSpan().StartsWith(SevenZip))
            {
                sevenZipSize = 32 + BinaryPrimitives.ReadUInt64LittleEndian(probe.Prefix.AsSpan(12)) +
                    BinaryPrimitives.ReadUInt64LittleEndian(probe.Prefix.AsSpan(20));
            }
            parts.Add(new LegacyFile(url, probe.Size));
            total += probe.Size;
            if (sevenZipSize != 0 && (ulong)total >= sevenZipSize)
                return (ulong)total == sevenZipSize ? parts.ToArray() : [];
        }
        return sevenZipSize == 0 && parts.Count > 0 && await EndsZip(parts[^1]) ? parts.ToArray() : [];
    }

    public async Task<LegacyPackageOption?> CheckOptions(IEnumerable<LegacyPackage> candidates)
    {
        foreach (var package in candidates)
        {
            try
            {
                if (package.Files is [var template] && template.Url.EndsWith("$4", StringComparison.Ordinal))
                {
                    var parts = await FindVolumes(template.Url);
                    if (parts.Length > 0) return new(package with { Files = parts }, true);
                }
                else
                {
                    var files = await Task.WhenAll(package.Files.Select((f, i) => CheckFile(f, package.Id, i == 0)));
                    if (files.All(f => f != null)) return new(package with { Files = files.Select(f => f!).ToArray() }, true);
                }
            }
            catch (HttpRequestException ex) { Console.WriteLine($"Could not check {package.Name}: {ex.Message}"); }
            catch (IOException ex) { Console.WriteLine($"Could not read {package.Name}: {ex.Message}"); }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }
        }
        var recorded = candidates.FirstOrDefault(p => p.Files.All(f => !f.Inferred));
        return recorded == null ? null : new(recorded, false);
    }
}
