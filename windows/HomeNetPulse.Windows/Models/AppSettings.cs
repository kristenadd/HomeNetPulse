using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;

namespace HomeNetPulse
{
    /// Non-secret preferences, saved to %APPDATA%\HomeNetPulse\settings.json.
    public sealed class AppSettings
    {
        public static readonly List<string> DefaultTargets = new List<string> { "1.1.1.1", "8.8.8.8" };
        public static readonly List<string> DefaultDNSHostnames = new List<string> { "apple.com", "google.com", "amazon.com" };
        public const string DefaultRouterURL = "http://192.168.0.254/";

        [DataContract]
        sealed class Stored
        {
            [DataMember(Name = "pingTargets")] public List<string> PingTargets;
            [DataMember(Name = "dnsHostnames")] public List<string> DnsHostnames;
            [DataMember(Name = "refreshInterval")] public double RefreshInterval;
            [DataMember(Name = "trustedMACs")] public List<string> TrustedMACs;
            [DataMember(Name = "trustedRouterMAC")] public string TrustedRouterMAC;
            [DataMember(Name = "mainRouterMAC")] public string MainRouterMAC;
            [DataMember(Name = "showMenuBarIcon")] public bool? ShowTrayIcon;
            [DataMember(Name = "useLocationForWiFi")] public bool UseLocationForWiFi;
            [DataMember(Name = "showLatencyInMenuBar")] public bool? ShowLatencyInTray;
            [DataMember(Name = "automaticallyCheckForUpdates")] public bool? AutoCheckUpdates;
            [DataMember(Name = "lastUpdateCheck")] public string LastUpdateCheck;
            [DataMember(Name = "nightlyRestartEnabled")] public bool NightlyRestartEnabled;
            [DataMember(Name = "nightlyRestartMinutes")] public int? NightlyRestartMinutes;
            [DataMember(Name = "lastNightlyRestart")] public string LastNightlyRestart;
        }

        public List<string> PingTargets;
        /// Hostnames resolved against each DNS server to check DNS health.
        public List<string> DnsHostnames;
        public double RefreshInterval;
        /// Ethernet MACs (waMA) of base stations that belong to "my" network.
        public HashSet<string> TrustedBaseStationMACs;
        /// WAN MAC of the fiber gateway, captured when the network was trusted.
        public string TrustedRouterMAC;
        /// User override for which base station is the main (NAT) router; null = auto-detect.
        public string MainRouterMAC;
        public bool ShowTrayIcon;
        /// Use the Wi-Fi access point address (BSSID) for an exact base station match.
        public bool UseLocationForWiFi;
        public bool ShowLatencyInTray;
        public bool AutoCheckUpdates;
        public DateTime? LastUpdateCheck;
        /// Restart the fiber gateway every night while the app is running (needs the Device Access Code).
        public bool NightlyRestartEnabled;
        /// Minutes after midnight, local time (default 4:00 AM).
        public int NightlyRestartMinutes;
        /// When the app last started a nightly restart.
        public DateTime? LastNightlyRestart;

        public string RouterURL;
        public string RouterPassword;
        /// The main AirPort's base station password, for reading its DHCP leases and uptime.
        public string AirPortPassword;

        /// Raised after any change is saved.
        public event Action Changed;

        static string FilePath => Path.Combine(Paths.Roaming, "settings.json");

        public AppSettings()
        {
            var s = Json.Read<Stored>(FilePath) ?? new Stored();
            PingTargets = s.PingTargets ?? new List<string>(DefaultTargets);
            DnsHostnames = s.DnsHostnames ?? new List<string>(DefaultDNSHostnames);
            RefreshInterval = s.RefreshInterval <= 0 ? 60 : s.RefreshInterval;
            TrustedBaseStationMACs = new HashSet<string>(s.TrustedMACs ?? new List<string>());
            TrustedRouterMAC = s.TrustedRouterMAC;
            MainRouterMAC = s.MainRouterMAC;
            ShowTrayIcon = s.ShowTrayIcon ?? true;
            UseLocationForWiFi = s.UseLocationForWiFi;
            ShowLatencyInTray = s.ShowLatencyInTray ?? true;
            AutoCheckUpdates = s.AutoCheckUpdates ?? true;
            LastUpdateCheck = DateTime.TryParse(s.LastUpdateCheck, null, System.Globalization.DateTimeStyles.RoundtripKind, out var d) ? d : (DateTime?)null;
            NightlyRestartEnabled = s.NightlyRestartEnabled;
            NightlyRestartMinutes = s.NightlyRestartMinutes ?? 4 * 60;
            LastNightlyRestart = DateTime.TryParse(s.LastNightlyRestart, null, System.Globalization.DateTimeStyles.RoundtripKind, out var n) ? n.ToLocalTime() : (DateTime?)null;
            var creds = RouterCredentialStore.Load();
            RouterURL = creds?.Url ?? DefaultRouterURL;
            RouterPassword = creds?.Password ?? "";
            AirPortPassword = AirPortPasswordStore.Load() ?? "";
        }

        public void Save()
        {
            try
            {
                Json.Write(FilePath, new Stored
                {
                    PingTargets = PingTargets,
                    DnsHostnames = DnsHostnames,
                    RefreshInterval = RefreshInterval,
                    TrustedMACs = TrustedBaseStationMACs.OrderBy(m => m).ToList(),
                    TrustedRouterMAC = TrustedRouterMAC,
                    MainRouterMAC = MainRouterMAC,
                    ShowTrayIcon = ShowTrayIcon,
                    UseLocationForWiFi = UseLocationForWiFi,
                    ShowLatencyInTray = ShowLatencyInTray,
                    AutoCheckUpdates = AutoCheckUpdates,
                    LastUpdateCheck = LastUpdateCheck?.ToString("o"),
                    NightlyRestartEnabled = NightlyRestartEnabled,
                    NightlyRestartMinutes = NightlyRestartMinutes,
                    LastNightlyRestart = LastNightlyRestart?.ToUniversalTime().ToString("o"),
                });
            }
            catch (Exception e) { System.Diagnostics.Debug.WriteLine("Couldn't save settings: " + e); }
            Changed?.Invoke();
        }

        /// Returns null on success, else the Credential Manager error.
        public string SaveRouterCredentials(string url, string password)
        {
            var trimmed = url.Trim();
            if (!trimmed.ToLowerInvariant().StartsWith("http")) trimmed = "http://" + trimmed;
            RouterURL = trimmed;
            RouterPassword = password;
            var err = RouterCredentialStore.Save(new RouterCredentialStore.Credentials { Url = trimmed, Password = password });
            Changed?.Invoke();
            return err;
        }

        /// Returns null on success, else the Credential Manager error.
        public string SaveAirPortPassword(string password)
        {
            AirPortPassword = password ?? "";
            var err = AirPortPasswordStore.Save(AirPortPassword);
            Changed?.Invoke();
            return err;
        }

        public Uri RouterBaseURL
        {
            get
            {
                if (!Uri.TryCreate(RouterURL, UriKind.Absolute, out var u) || (u.Scheme != "http" && u.Scheme != "https")) return null;
                return new UriBuilder(u.Scheme, u.Host, u.Port, "/").Uri;
            }
        }

        public string RouterHost => RouterBaseURL?.Host;
    }
}
