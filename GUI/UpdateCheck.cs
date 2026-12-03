using System;
using System.Net.Http;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia.Controls;
using Newtonsoft.Json.Linq;

namespace GUI
{
    /// Asks GitHub for the latest release on startup and offers to open its page when it is newer
    public static class UpdateCheck
    {
        private const string LatestReleaseApi = "https://api.github.com/repos/Escartem/MeiBrowser/releases/latest";

        public static async Task RunAsync(Window owner)
        {
            try
            {
                using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
                client.DefaultRequestHeaders.UserAgent.ParseAdd("MeiBrowser"); // GitHub's api refuses requests without one
                client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");

                var release = JObject.Parse(await client.GetStringAsync(LatestReleaseApi));
                var tag = (string?)release["tag_name"];
                var url = (string?)release["html_url"];

                if (tag == null || url == null
                    || !Version.TryParse(tag.TrimStart('v', 'V'), out var latest)
                    || Assembly.GetExecutingAssembly().GetName().Version is not { } current)
                    return;

                // compare only the parts both sides have, so 2.2 and 2.2.0.0 count as the same
                if (Normalize(latest) <= Normalize(current))
                {
                    Console.WriteLine($"MeiBrowser is up to date (latest release {tag})");
                    return;
                }

                Console.WriteLine($"Update available: {tag}");
                var answer = await ThemedDialog.Show(
                    $"A new version of MeiBrowser is available ({tag}).\nOpen the release page?",
                    "Update available", DialogButtons.YesNo, DialogIcon.Information, owner);

                if (answer == DialogResult.Yes)
                    await owner.Launcher.LaunchUriAsync(new Uri(url));
            }
            catch (Exception ex)
            {
                // offline, rate limited, no release yet: never worth bothering the user about
                Console.WriteLine($"Update check failed: {ex.Message}");
            }
        }

        private static Version Normalize(Version v) =>
            new(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));
    }
}
