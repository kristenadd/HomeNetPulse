using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Threading.Tasks;

namespace HomeNetPulse
{
    /// Checks the GitHub releases for a newer Windows build. Releases carry the Mac DMG and the iOS
    /// app; a Windows build is any asset whose name mentions Windows (e.g. HomeNetPulse-1.2.0-windows.zip).
    /// The Debug app never checks.
    public static class Updater
    {
        public static bool IsAvailable => !AppInfo.IsDebugBuild;

        [DataContract]
        sealed class Release
        {
            [DataMember(Name = "tag_name")] public string Tag;
            [DataMember(Name = "html_url")] public string HtmlUrl;
            [DataMember(Name = "assets")] public List<Asset> Assets;
        }

        [DataContract]
        sealed class Asset
        {
            [DataMember(Name = "name")] public string Name;
            [DataMember(Name = "browser_download_url")] public string Url;
        }

        public sealed class Result
        {
            public bool Newer;
            public string Version;       // "1.2.0"
            public string PageUrl;       // the release page
            public string DownloadUrl;   // the Windows asset, when the release has one
            public bool HasSignedWindowsBuild;   // the zip and its .sig, which HomeNetPulseUpdater installs
            public string Error;
        }

        public static async Task<Result> Check()
        {
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) })
                {
                    http.DefaultRequestHeaders.UserAgent.ParseAdd("HomeNetPulse-Windows-Updater");
                    http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
                    var resp = await http.GetAsync($"https://api.github.com/repos/{AppInfo.Repository}/releases/latest");
                    if (!resp.IsSuccessStatusCode) return new Result { Error = $"GitHub returned HTTP {(int)resp.StatusCode}." };
                    var release = Json.Parse<Release>(await resp.Content.ReadAsStringAsync());
                    if (release?.Tag == null) return new Result { Error = "The release feed couldn't be read." };
                    var version = release.Tag.TrimStart('v', 'V');
                    var asset = release.Assets?.FirstOrDefault(a => !a.Name.EndsWith(".sig", StringComparison.OrdinalIgnoreCase) && a.Name.ContainsCI("windows") || a.Name.ContainsCI("-win")
                        || a.Name.EndsWith(".msi", StringComparison.OrdinalIgnoreCase) || a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
                    return new Result
                    {
                        Newer = IsNewer(version, AppInfo.Version),
                        Version = version,
                        PageUrl = release.HtmlUrl,
                        DownloadUrl = asset?.Url,
                        HasSignedWindowsBuild = HomeNetPulse.Update.UpdatePackage.IsValidVersion(version)
                            && release.Assets?.Any(a => a.Name == HomeNetPulse.Update.UpdatePackage.ZipName(version)) == true
                            && release.Assets?.Any(a => a.Name == HomeNetPulse.Update.UpdatePackage.ZipName(version) + ".sig") == true,
                    };
                }
            }
            catch (Exception e)
            {
                return new Result { Error = e.InnerException?.Message ?? e.Message };
            }
        }

        public static bool IsNewer(string candidate, string current) => HomeNetPulse.Update.UpdatePackage.IsNewer(candidate, current);
    }
}
