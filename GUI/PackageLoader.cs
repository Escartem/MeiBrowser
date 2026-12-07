using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Core;

namespace GUI
{
    /// Turns a <see cref="PackageSelection"/> back into the list of assets it stands for.
    /// Shared by the file tree and by download sessions restored from a previous run
    public static class PackageLoader
    {
        public static async Task<DownloadRequest> RestoreAsync(DownloadSession session, CancellationToken ct)
        {
            var selection = session.Selection!;
            var wanted = session.AssetNames.ToHashSet(StringComparer.Ordinal);
            List<SophonManifestAssetProperty> picked;
            string url;
            if (selection.Mode == "Sophon")
            {
                var loaded = await LoadAsync(selection);
                url = loaded.DownloadUrl;
                picked = loaded.Assets.Where(a => wanted.Contains(a.AssetName)).ToList();
                if (picked.Count == 0)
                    throw new InvalidOperationException("None of the saved files are in this package any more.");
            }
            else
            {
                var (manifest, root) = await Dispatch.RestoreFilesAsync(selection.Game, selection.Version,
                    selection.CategoryId, selection.LegacyPackage, session.DownloadUrl, wanted, ct);
                picked = manifest.Assets.ToList();
                url = root;
            }
            return new DownloadRequest(picked, picked.Sum(a => Math.Max(0, a.AssetSize)), url, session.SourceTitle, selection);
        }

        public static async Task<(List<SophonManifestAssetProperty> Assets, string DownloadUrl)> LoadAsync(
            PackageSelection selection)
        {
            var (manifest, buildDownloadUrl) = selection.Mode == "Sophon"
                ? await Sophon.GetManifest(selection.Game, selection.Version, selection.Region, selection.CategoryId, selection.StokenData)
                : selection.LegacyPackage != null
                    ? await selection.LegacyPackage.LoadAsync()
                    : await Dispatch.GetFiles(selection.Game, selection.Version, selection.CategoryId);

            var assets = new List<SophonManifestAssetProperty>();

            if (selection.PreviousVersion == null)
            {
                assets.AddRange(manifest.Assets);
                return (assets, buildDownloadUrl);
            }

            // TODO: add scattered support for diff version
            var (prevManifest, _) = await Sophon.GetManifest(
                selection.Game, $"{selection.PreviousVersion}.0", selection.Region, selection.CategoryId);

            var prevMap = new Dictionary<string, string>();
            foreach (var asset in prevManifest.Assets)
                prevMap[asset.AssetName] = asset.AssetHashMd5;

            foreach (var asset in manifest.Assets)
            {
                if (!prevMap.TryGetValue(asset.AssetName, out var hash) || hash != asset.AssetHashMd5)
                    assets.Add(asset);
            }

            return (assets, buildDownloadUrl);
        }
    }
}
