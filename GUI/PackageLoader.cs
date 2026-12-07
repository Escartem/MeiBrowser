using System.Collections.Generic;
using System.Threading.Tasks;
using Core;

namespace GUI
{
    /// Turns a <see cref="PackageSelection"/> back into the list of assets it stands for.
    /// Shared by the file tree and by download sessions restored from a previous run
    public static class PackageLoader
    {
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
