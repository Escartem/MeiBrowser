using System.Collections.Generic;
using Core;

namespace GUI
{
    public sealed record PackageSelection(
        string Game,
        string Region,
        string Version,
        string CategoryId,
        string Mode,
        string? PreviousVersion,
        string StokenData)
    {
        public LegacyPackage? LegacyPackage { get; init; }

        public string Title
        {
            get
            {
                // Private builds carry their own manifest, the fields below are empty
                if (!string.IsNullOrEmpty(StokenData))
                    return "Private build";

                string game = Game switch
                {
                    "hk4e" => "Genshin",
                    "hkrpg" => "Star Rail",
                    "nap" => "ZZZ",
                    "hyg" => "Petit Planet",
                    "bh3" => "Honkai 3rd",
                    "custom" => "Custom",
                    _ => Game
                };

                if (LegacyPackage != null)
                    return $"{game} {Version} · {LegacyPackage.Channel} · {LegacyPackage.Name}";

                string version = Version.EndsWith(".0") ? Version[..^2] : Version;
                string diff = PreviousVersion == null ? "" : $" Δ{PreviousVersion}";
                return $"{game} {version}{diff}";
            }
        }
    }

    public sealed record DownloadRequest(
        IReadOnlyList<SophonManifestAssetProperty> Assets,
        long TotalSize,
        string DownloadUrl,
        string SourceTitle,
        PackageSelection Selection);
}
