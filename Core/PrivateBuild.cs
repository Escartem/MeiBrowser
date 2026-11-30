using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace Core
{
    /// What the setup form collects for a beta / private build lookup
    public sealed record PrivateBuildCredentials(
        string Mid,
        string SToken,
        string Stuid,
        string LauncherId,
        string DeviceId,
        string PlatApp);

    public static class PrivateBuild
    {
        private const string BranchesUrl = "https://sg-hyp-api-beta.hoyoverse.com/hyp/hyp-connect/api/getGameBranches";
        private const string BuildUrl = "https://sg-beta-api.hoyoverse.com/downloader/sophon_chunk/api/getBuildWithStokenLogin";

        // Cookies are sent by hand, so the handler must not manage its own
        private static readonly HttpClient client = new(new HttpClientHandler { UseCookies = false });

        /// Returns the raw getBuildWithStokenLogin json, same as what the build file holds
        public static async Task<string> GetBuildAsync(
            PrivateBuildCredentials credentials, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(credentials);

            var branches = Expect(await client.GetStringAsync(
                $"{BranchesUrl}?launcher_id={Uri.EscapeDataString(credentials.LauncherId)}", cancellationToken), "getGameBranches");
            var main = branches["data"]?["game_branches"]?[0]?["main"]
                       ?? throw new InvalidOperationException("No main branch found for this launcher_id.");

            string query =
                $"branch=main" +
                $"&package_id={Uri.EscapeDataString(main["package_id"]?.ToString() ?? "")}" +
                $"&password={Uri.EscapeDataString(main["password"]?.ToString() ?? "")}" +
                $"&plat_app={Uri.EscapeDataString(credentials.PlatApp)}";

            using var request = new HttpRequestMessage(HttpMethod.Post, $"{BuildUrl}?{query}");
            request.Content = new ByteArrayContent(Array.Empty<byte>());
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            request.Headers.TryAddWithoutValidation("x-rpc-device_id", credentials.DeviceId);
            request.Headers.TryAddWithoutValidation("accept-language", "*");
            request.Headers.TryAddWithoutValidation("user-agent", "*");
            request.Headers.TryAddWithoutValidation("cookie",
                $"mid={credentials.Mid}; stoken={credentials.SToken}; stuid={credentials.Stuid}");

            using var response = await client.SendAsync(request, cancellationToken);
            string json = await response.Content.ReadAsStringAsync(cancellationToken);
            Expect(json, "getBuildWithStokenLogin");

            return json;
        }

        /// Parses an api response and throws with its message unless it says OK
        private static JObject Expect(string json, string what)
        {
            JObject parsed;
            try
            {
                parsed = JObject.Parse(json);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"{what} did not return json.", ex);
            }

            string message = parsed["message"]?.ToString() ?? "";
            if (message != "OK")
                throw new InvalidOperationException($"{what} failed: {(message == "" ? "no message" : message)}");

            return parsed;
        }
    }
}
