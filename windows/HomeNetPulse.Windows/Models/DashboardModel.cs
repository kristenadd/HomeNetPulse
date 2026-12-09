using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace HomeNetPulse
{
    public enum VerificationKind { Checking, NotConfigured, Verified, Mismatch }

    public sealed class NetworkVerification
    {
        public VerificationKind Kind;
        public string Detail;
        public NetworkVerification(VerificationKind kind, string detail = null) { Kind = kind; Detail = detail; }
    }

    public sealed class DevicePing
    {
        public string Label, Host;
        public PingResult Result;
        public string RawOutput, Error;
        public bool Running;
        public string Id => Label + Host;
    }

    public enum RouteKind { Devices, Internet, Gateway, Station }

    /// Which details page is showing.
    public sealed class Route : IEquatable<Route>
    {
        public RouteKind Kind;
        public string StationId;
        public static Route Devices => new Route { Kind = RouteKind.Devices };
        public static Route Internet => new Route { Kind = RouteKind.Internet };
        public static Route Gateway => new Route { Kind = RouteKind.Gateway };
        public static Route Station(string id) => new Route { Kind = RouteKind.Station, StationId = id };
        public bool Equals(Route o) => o != null && o.Kind == Kind && o.StationId == StationId;
        public override bool Equals(object o) => Equals(o as Route);
        public override int GetHashCode() => (Kind, StationId).GetHashCode();
    }

    public enum DeviceRoleKind { ThisDevice, MainRouter, BaseStation }

    public sealed class DeviceRole
    {
        public DeviceRoleKind Kind;
        public string StationName;
    }

    /// Everything the app knows about the network. Lives on the UI thread; awaits resume there.
    public sealed class DashboardModel
    {
        public readonly AppSettings Settings;
        readonly AirPortBrowser _browser = new AirPortBrowser();
        readonly LocalNetworkMonitor _pathMonitor = new LocalNetworkMonitor();
        /// null until known; false with no Wi-Fi or Ethernet ("Connect to Wi-Fi").
        public bool? OnLocalNetwork;

        public List<BaseStation> BaseStations = new List<BaseStation>();
        public string DiscoveryError;
        public Dictionary<string, PingResult> InternetPings = new Dictionary<string, PingResult>();
        /// DNS check: each server × each hostname.
        public List<DNSServerResult> DnsResults = new List<DNSServerResult>();
        /// This device's configured DNS servers.
        public List<string> SystemDNS = new List<string>();
        public bool DnsChecking;
        public bool? RouterReachable;
        public double? RouterLatencyMs;
        public PingResult RouterPing;
        public BroadbandSummary Broadband;
        /// Optical module health (cgi-bin/fiberstat.ha).
        public FiberStatus Fiber;
        /// Model, firmware and uptime (cgi-bin/sysinfo.ha).
        public GatewaySystemInfo GatewayInfo;
        /// NAT session count (cgi-bin/nattable.ha); read every few minutes and whenever the gateway looks unwell.
        public NATTableSummary NatTable;
        public string NatTableError;
        /// Each AirPort's status read over its admin port (5009), keyed by base station ID; needs the base
        /// station password (one password for all of them, as AirPort Utility usually sets up).
        public Dictionary<string, AirPortStatus> AirPortStatuses = new Dictionary<string, AirPortStatus>();
        public Dictionary<string, string> AirPortStatusErrors = new Dictionary<string, string>();
        readonly Dictionary<string, DateTime> _airPortStatusRead = new Dictionary<string, DateTime>();

        /// The main AirPort's status (DHCP leases, uptime, problems, Wi-Fi clients, log).
        public AirPortStatus AirPortStatus => MainRouter != null && AirPortStatuses.TryGetValue(MainRouter.Id, out var a) ? a : null;
        public string AirPortStatusError => MainRouter != null && AirPortStatusErrors.TryGetValue(MainRouter.Id, out var e) ? e : null;
        public string RouterError;
        public List<DevicePing> DevicePings = new List<DevicePing>();
        public bool IsRefreshing;
        public string DefaultGateway;
        public DateTime? LastRefresh;
        public string RebootStatus;
        public bool Rebooting;
        /// Devices found by sweeping the LAN.
        public List<LANDevice> LanDevices = new List<LANDevice>();
        public LocalInterface LanInterface;
        public bool LanScanning;
        public double LanProgress;
        public DateTime? LastLANScan;

        /// Gateway speed test (cgi-bin/speed.ha).
        public List<SpeedTestEntry> SpeedHistory = new List<SpeedTestEntry>();
        public bool SpeedTestRunning;
        public string SpeedTestError;
        DateTime? _lastSpeedHistoryFetch;
        public List<SpeedTestRun> SpeedRuns => SpeedTestParser.Runs(SpeedHistory);
        public SpeedTestRun LatestSpeedRun => SpeedRuns.FirstOrDefault();

        /// This PC's Wi-Fi connection and the base station it is associated with.
        public WiFiStatus WiFi;
        public string ConnectedStationID;
        public ConnectionMatch? ConnectionMatch;

        /// Set by the tray popup to ask the main window to show an item's details.
        public Route RequestedRoute;

        /// Moments when a card changed health, each with the network report at the time.
        public readonly EventHistory History = new EventHistory();
        /// Ping times to the gateway and the main AirPort on every refresh, to spot the gateway slowing down.
        public readonly GatewayLatencyLog Latency = new GatewayLatencyLog();

        /// Raised (on the UI thread) whenever anything above changes.
        public event Action Changed;
        public void NotifyChanged() => Changed?.Invoke();

        CancellationTokenSource _running;

        public DashboardModel(AppSettings settings)
        {
            Settings = settings;
            _browser.OnChange = stations => { BaseStations = stations; NotifyChanged(); };
            _browser.OnError = msg => { DiscoveryError = msg; NotifyChanged(); };
            History.Changed += NotifyChanged;
            Settings.Changed += NotifyChanged;
        }

        /// Idempotent.
        public void Start()
        {
            if (_running != null) return;
            _running = new CancellationTokenSource();
            var token = _running.Token;
            _pathMonitor.OnChange = local =>
            {
                bool wasOff = OnLocalNetwork == false;
                OnLocalNetwork = local;
                NotifyChanged();
                if (local && wasOff)
                {
                    // Back on the network: start fresh rather than showing the old network's state.
                    LastLANScan = null;
                    History.ResetBaseline();
                    _ = Refresh();
                }
            };
            _pathMonitor.Start();
            _ = Loop(token, TimeSpan.Zero, () => TimeSpan.FromSeconds(30), async () => { if (OnLocalNetwork != false) await _browser.Browse(); });
            // Wi-Fi association changes faster than the full refresh; poll it cheaply.
            _ = Loop(token, TimeSpan.FromSeconds(1), () => TimeSpan.FromSeconds(5), RefreshWiFi);
            // Let Bonjour populate first.
            _ = Loop(token, TimeSpan.FromSeconds(3.5), () => TimeSpan.FromSeconds(Settings.RefreshInterval), Refresh);
        }

        static async Task Loop(CancellationToken token, TimeSpan first, Func<TimeSpan> every, Func<Task> work)
        {
            try
            {
                await Task.Delay(first, token);
                while (!token.IsCancellationRequested)
                {
                    try { await work(); } catch (Exception e) { System.Diagnostics.Debug.WriteLine(e); }
                    await Task.Delay(every(), token);
                }
            }
            catch (TaskCanceledException) { }
        }

        public void Stop()
        {
            _running?.Cancel();
            _running = null;
        }

        // MARK: - Derived health

        /// Connectivity only (pings), used for the reboot suggestion.
        public Health PingHealth
        {
            get
            {
                var results = Settings.PingTargets.Where(InternetPings.ContainsKey).Select(t => InternetPings[t]).ToList();
                if (results.Count == 0) return Health.Unknown;
                if (results.All(r => r.Health == Health.Down)) return Health.Down;
                return results.Select(r => r.Health).MaxOf();
            }
        }

        /// The DNS server that matters most: this device's own, else the router, else the ISP's.
        public DNSServerResult PrimaryDNSResult =>
            DnsResults.FirstOrDefault(r => r.Server.Label.StartsWith("This device"))
            ?? DnsResults.FirstOrDefault(r => r.Server.Label == "Router")
            ?? DnsResults.FirstOrDefault(r => r.Server.Label.StartsWith("ISP"))
            ?? DnsResults.FirstOrDefault();

        public Health DnsHealth => PrimaryDNSResult?.Health ?? Health.Unknown;

        /// Internet health includes DNS: pings can succeed while names don't resolve.
        public Health InternetHealth
        {
            get
            {
                var p = PingHealth; var d = DnsHealth;
                if (p == Health.Unknown) return d == Health.Down ? Health.Down : Health.Unknown;
                return p.Max(d);
            }
        }

        public bool InternetDown => PingHealth == Health.Down;

        public Health GatewayHealth
        {
            get
            {
                if (RouterReachable == null) return Health.Unknown;
                if (RouterReachable == false) return (RouterPing?.Received ?? 0) > 0 ? Health.Degraded : Health.Down;
                if (Broadband?.LineState?.ToLowerInvariant().Contains("down") == true) return Health.Down;
                // Optics outside their warning/alarm limits need attention even while the link is up.
                var optics = (Fiber?.Status ?? OpticalStatus.Ok) == OpticalStatus.Ok ? Health.Good : Health.Degraded;
                return (RouterPing?.Health ?? Health.Good).Max(RouterError == null ? Health.Good : Health.Degraded).Max(optics);
            }
        }

        /// The base station acting as the main router: user choice, else the default gateway, else best guess.
        public BaseStation MainRouter
        {
            get
            {
                if (Settings.MainRouterMAC != null && BaseStations.FirstOrDefault(s => s.EthernetMAC == Settings.MainRouterMAC) is BaseStation chosen) return chosen;
                if (DefaultGateway != null && BaseStations.FirstOrDefault(s => s.IPAddress == DefaultGateway) is BaseStation gw) return gw;
                if (BaseStations.FirstOrDefault(s => s.IPAddress?.EndsWith(".1") == true) is BaseStation dot1) return dot1;
                if (BaseStations.FirstOrDefault(s => s.Txt.TryGetValue("raNA", out var v) && v == "1") is BaseStation nat) return nat;
                return BaseStations.FirstOrDefault();
            }
        }

        public List<BaseStation> Extenders
        {
            get
            {
                var main = MainRouter?.Id;
                return BaseStations.Where(s => s.Id != main).ToList();
            }
        }

        public Health ExtendersHealth => Extenders.Count == 0 ? Health.Unknown : Extenders.Select(s => s.Health).MaxOf();

        /// Worst health across the chain, for the tray icon.
        public Health OverallHealth
        {
            get
            {
                var parts = new List<Health> { InternetHealth, GatewayHealth };
                if (MainRouter is BaseStation r) parts.Add(r.Health);
                parts.AddRange(Extenders.Select(s => s.Health));
                return parts.Where(h => h != Health.Unknown).MaxOf();
            }
        }

        /// One-line explanation of the worst problem, for the tray tooltip and popup header.
        public string OverallSummary
        {
            get
            {
                if (OnLocalNetwork == false) return "Connect to Wi-Fi to check your network";
                if (PingHealth == Health.Down) return "Internet is unreachable";
                if (DnsHealth == Health.Down) return "DNS isn't resolving names";
                if (GatewayHealth == Health.Down) return "Fiber gateway is not responding";
                if (MainRouter is BaseStation r && r.Health == Health.Down) return $"{r.Name} is not responding";
                if (Extenders.FirstOrDefault(e => e.Health == Health.Down) is BaseStation e2) return $"{e2.Name} is not responding";
                if (OverallHealth == Health.Degraded) return "Some links are degraded";
                if (OverallHealth == Health.Good) return "Everything looks healthy";
                return "Checking your network…";
            }
        }

        /// Average latency across internet targets, shown in the tray.
        public double? InternetLatencyMs
        {
            get
            {
                var avgs = Settings.PingTargets.Where(InternetPings.ContainsKey).Select(t => InternetPings[t].AvgMs).Where(a => a != null).Select(a => a.Value).ToList();
                return avgs.Count == 0 ? (double?)null : avgs.Average();
            }
        }

        public async Task ScanLAN()
        {
            if (LanScanning || OnLocalNetwork == false) return;
            var iface = NetInfo.LocalInterface();
            if (iface == null) return;
            LanScanning = true;
            LanProgress = 0;
            LanInterface = iface;
            NotifyChanged();
            try
            {
                var ui = SynchronizationContext.Current;
                var devices = await LANScanner.Scan(iface, p => ui?.Post(_ => { LanProgress = p; NotifyChanged(); }, null));
                LanDevices = devices;
                LastLANScan = DateTime.Now;
            }
            finally
            {
                LanScanning = false;
                LanProgress = 1;
                NotifyChanged();
            }
        }

        public DeviceRole Role(LANDevice device)
        {
            if (device.IP == LanInterface?.IP) return new DeviceRole { Kind = DeviceRoleKind.ThisDevice };
            if (MainRouter is BaseStation r && r.IPAddress == device.IP) return new DeviceRole { Kind = DeviceRoleKind.MainRouter };
            if (BaseStations.FirstOrDefault(s => s.IPAddress == device.IP) is BaseStation s2) return new DeviceRole { Kind = DeviceRoleKind.BaseStation, StationName = s2.Name };
            return null;
        }

        /// Name to show: Bonjour/DNS name, else what we know about the role.
        public string DisplayName(LANDevice device)
        {
            if (device.HostName != null) return device.HostName;
            var role = Role(device);
            switch (role?.Kind)
            {
                case DeviceRoleKind.ThisDevice: return "This PC";
                case DeviceRoleKind.MainRouter: return MainRouter?.Name ?? "Router";
                case DeviceRoleKind.BaseStation: return role.StationName;
                default: return device.Manufacturer != null ? device.Manufacturer + " device" : "Unknown device";
            }
        }

        public async Task RefreshWiFi()
        {
            if (OnLocalNetwork == false) { WiFi = null; ConnectedStationID = null; NotifyChanged(); return; }
            var status = await WiFiReader.Current();
            // Without the exact-match option, use only the channel (like a Mac without Location access).
            if (status != null && !Settings.UseLocationForWiFi) status.BSSID = null;
            WiFi = status;
            var match = status == null ? null : ConnectionMatcher.Match(status, BaseStations);
            ConnectedStationID = match?.Item1.Id;
            ConnectionMatch = match?.Item2;
            NotifyChanged();
        }

        public bool IsConnected(BaseStation station) => ConnectedStationID == station.Id;

        public void SetMainRouter(BaseStation station)
        {
            Settings.MainRouterMAC = station?.EthernetMAC;
            Settings.Save();
        }

        public NetworkVerification Verification
        {
            get
            {
                var found = new HashSet<string>(BaseStations.Select(s => s.EthernetMAC).Where(m => m != null));
                var trusted = Settings.TrustedBaseStationMACs;
                if (trusted.Count == 0 && Settings.TrustedRouterMAC == null)
                    return new NetworkVerification(BaseStations.Count == 0 && LastRefresh == null ? VerificationKind.Checking : VerificationKind.NotConfigured);
                var matched = found.Intersect(trusted).ToList();
                bool routerMatches = Settings.TrustedRouterMAC != null && Broadband?.WanMAC == Settings.TrustedRouterMAC;
                if (matched.Count > 0 || routerMatches)
                {
                    var parts = new List<string>();
                    if (matched.Count > 0) parts.Add($"{matched.Count} of {trusted.Count} trusted base station{(trusted.Count == 1 ? "" : "s")}");
                    if (routerMatches) parts.Add("fiber gateway MAC matches");
                    return new NetworkVerification(VerificationKind.Verified, string.Join(", ", parts));
                }
                if (LastRefresh == null) return new NetworkVerification(VerificationKind.Checking);
                return new NetworkVerification(VerificationKind.Mismatch, found.Count == 0
                    ? "No trusted base stations found on this network" : "Base stations found don't match your trusted network");
            }
        }

        public void TrustCurrentNetwork()
        {
            Settings.TrustedBaseStationMACs = new HashSet<string>(BaseStations.Select(s => s.EthernetMAC).Where(m => m != null));
            if (Broadband?.WanMAC is string mac) Settings.TrustedRouterMAC = mac;
            Settings.Save();
        }

        public void ForgetTrustedNetwork()
        {
            Settings.TrustedBaseStationMACs = new HashSet<string>();
            Settings.TrustedRouterMAC = null;
            Settings.Save();
        }

        // MARK: - Refresh

        /// One client (one HttpClient + login cookie) reused across refreshes; rebuilt when the
        /// URL or access code changes, so the gateway isn't logged into again every minute.
        (string Key, RouterClient Client)? _cachedClient;
        RouterClient Client
        {
            get
            {
                var b = Settings.RouterBaseURL;
                if (b == null) return null;
                var key = b.AbsoluteUri + "\u0001" + Settings.RouterPassword;
                if (_cachedClient is var c && c?.Key == key) return c.Value.Client;
                var client = new RouterClient(b, Settings.RouterPassword);
                _cachedClient = (key, client);
                return client;
            }
        }

        public async Task Refresh()
        {
            if (IsRefreshing || OnLocalNetwork == false) return;
            IsRefreshing = true;
            NotifyChanged();
            try
            {
                LanInterface = NetInfo.LocalInterface() ?? LanInterface;
                DefaultGateway = LanInterface?.Gateway;
                if (LastLANScan == null || (DateTime.Now - LastLANScan.Value).TotalMinutes > 10)
                    _ = ScanLAN();   // runs alongside; ~10-20 s
                await Task.WhenAll(ProbeAirPorts(), RefreshInternet(), RefreshRouter());
                // DNS last: it needs the router's address and the ISP's DNS servers found above.
                await RefreshDNS();
                await RefreshWiFi();
                await RefreshAirPortStatus();
            }
            finally
            {
                IsRefreshing = false;
                LastRefresh = DateTime.Now;
                RecordHealthChanges();
                RecordLatency();
                CheckNightlyRestart();
                NotifyChanged();
            }
        }

        /// Saves this refresh's gateway and AirPort ping times with the gateway's uptime.
        void RecordLatency()
        {
            if (Rebooting || RouterPing == null || Verification.Kind == VerificationKind.Mismatch) return;
            var gatewayMs = RouterPing.Received > 0 ? RouterPing.MinMs : null;
            var a = MainRouter?.Ping;
            var airportMs = a != null && a.Received > 0 ? a.MinMs : null;
            if (gatewayMs == null && airportMs == null) return;   // this PC is offline, not the gateway
            Latency.Record(new LatencySample
            {
                Date = DateTime.Now, GatewayMs = gatewayMs, AirPortMs = airportMs,
                Uptime = GatewayUptimeNow, Firmware = GatewayInfo?.Firmware,
            });
        }

        /// The gateway's uptime now, from the last System Information read (if recent).
        public double? GatewayUptimeNow =>
            GatewayInfo?.Uptime is double up && (DateTime.Now - GatewayInfo.ReadAt).TotalMinutes < 10
                ? up + (DateTime.Now - GatewayInfo.ReadAt).TotalSeconds : (double?)null;

        /// When the nightly restart will next run, if it's turned on.
        public DateTime? NextNightlyRestart => Settings.NightlyRestartEnabled
            ? NightlyRestart.Next(DateTime.Now, Settings.NightlyRestartMinutes, Settings.LastNightlyRestart) : (DateTime?)null;

        /// Restarts the gateway at the time set in Settings, once a night, while the app is running.
        void CheckNightlyRestart()
        {
            if (!Settings.NightlyRestartEnabled || string.IsNullOrEmpty(Settings.RouterPassword) || Rebooting
                || RouterReachable != true || Verification.Kind == VerificationKind.Mismatch) return;
            var now = DateTime.Now;
            if (NightlyRestart.Due(now, Settings.NightlyRestartMinutes, Settings.LastNightlyRestart, GatewayUptimeNow) == null) return;
            Settings.LastNightlyRestart = now;
            Settings.Save();
            _ = RebootRouter("Nightly gateway restart");
        }

        async Task ProbeAirPorts()
        {
            if (BaseStations.Count == 0) await _browser.Browse();
            await _browser.ProbeAll();
        }

        /// Reads every AirPort's status every five minutes, and right away when something looks unwell.
        public async Task RefreshAirPortStatus(bool force = false)
        {
            var password = Settings.AirPortPassword ?? "";
            if (password.Length == 0)
            {
                AirPortStatuses.Clear(); AirPortStatusErrors.Clear(); _airPortStatusRead.Clear();
                return;
            }
            bool unwell = OverallHealth >= Health.Degraded;
            var due = BaseStations.Where(s => s.IPAddress != null && (force || unwell
                || !_airPortStatusRead.TryGetValue(s.Id, out var read) || (DateTime.Now - read).TotalMinutes > 5)).ToList();
            if (due.Count == 0) return;
            var tasks = due.Select(async s =>
            {
                try { return (s.Id, Status: await AirPortAdmin.Status(s.IPAddress, password), Error: (string)null); }
                catch (Exception e) { return (s.Id, Status: (AirPortStatus)null, Error: e.Message); }
            }).ToList();
            foreach (var (id, status, error) in await Task.WhenAll(tasks))
            {
                if (status != null) { AirPortStatuses[id] = status; AirPortStatusErrors.Remove(id); }
                else { AirPortStatuses.Remove(id); AirPortStatusErrors[id] = error; }
                _airPortStatusRead[id] = DateTime.Now;
            }
            var present = new HashSet<string>(BaseStations.Select(s => s.Id));
            foreach (var gone in AirPortStatuses.Keys.Where(k => !present.Contains(k)).ToList()) AirPortStatuses.Remove(gone);
            foreach (var gone in AirPortStatusErrors.Keys.Where(k => !present.Contains(k)).ToList()) AirPortStatusErrors.Remove(gone);
            NotifyChanged();
        }

        /// How an extender connects. Confirmed from the other AirPorts' Wi-Fi client lists when they could
        /// all be read; otherwise inferred from channels.
        public BaseStation.Backhaul BackhaulOf(BaseStation station)
        {
            var main = MainRouter;
            if (main == null || main.Id == station.Id) return null;
            var others = BaseStations.Where(s => s.Id != station.Id).ToList();
            foreach (var other in others)
            {
                if (!AirPortStatuses.TryGetValue(other.Id, out var status)) continue;
                foreach (var radio in status.Radios)
                    if (radio.Clients.FirstOrDefault(c => station.IsClient(c.MAC)) is AirPortStatus.WirelessClient c)
                        return BaseStation.Backhaul.Wireless(other.Name, radio.Band, c.Rssi, c.TxRateMbps);
            }
            if (others.Count > 0 && others.All(o => AirPortStatuses.ContainsKey(o.Id)))
                return BaseStation.Backhaul.ConfirmedEthernet(others.Select(o => o.Name).ToList());
            return station.BackhaulTo(main);
        }

        /// Nil when it can't be told: no AirPort status read, the device's hardware address is unknown, or it's
        /// a base station (see its backhaul). "Wired" needs every AirPort's list and a reply to the scan.
        public DeviceConnection ConnectionOf(LANDevice device)
        {
            if (AirPortStatuses.Count == 0) return null;
            if (BaseStations.Any(s => s.IPAddress == device.IP)) return null;
            var mac = (device.MAC ?? AirPortStatus?.Leases.FirstOrDefault(l => l.IP == device.IP)?.MAC)?.ToLowerInvariant();
            if (mac == null) return null;
            foreach (var station in BaseStations)
            {
                if (!AirPortStatuses.TryGetValue(station.Id, out var status)) continue;
                foreach (var radio in status.Radios)
                    if (radio.Clients.FirstOrDefault(c => c.MAC == mac) is AirPortStatus.WirelessClient c)
                        return DeviceConnection.WiFi(station.Name, radio.Band, c.Rssi, c.TxRateMbps);
            }
            bool allRead = BaseStations.All(s => s.IPAddress == null || AirPortStatuses.ContainsKey(s.Id));
            return allRead && device.LatencyMs != null ? DeviceConnection.Wired : null;
        }

        /// A base station's Wi-Fi clients as network devices (from the scan when it found them, else from the
        /// DHCP lease), 5 GHz first, strongest signal first.
        public List<LANDevice> WiFiDevices(BaseStation station)
        {
            if (!AirPortStatuses.TryGetValue(station.Id, out var status)) return new List<LANDevice>();
            var leases = AirPortStatus?.Leases ?? new List<AirPortStatus.Lease>();
            return status.Radios.SelectMany(r => r.Clients.Select(c => (Band: r.Band ?? "", Client: c)))
                .OrderByDescending(x => x.Band, StringComparer.Ordinal).ThenByDescending(x => x.Client.Rssi ?? -200)
                .Select(x =>
                {
                    var mac = x.Client.MAC.ToLowerInvariant();
                    if (LanDevices.FirstOrDefault(d => d.MAC != null && d.MAC.ToLowerInvariant() == mac) is LANDevice found) return found;
                    var lease = leases.FirstOrDefault(l => l.MAC == mac);
                    if (lease?.IP != null && LanDevices.FirstOrDefault(d => d.IP == lease.IP) is LANDevice byIP) return byIP;
                    return new LANDevice(lease?.IP ?? "—") { MAC = mac, HostName = lease?.Hostname };
                })
                .ToList();
        }

        /// A Wi-Fi client's name: the main AirPort's DHCP hostname, else the LAN scan's name, else its MAC.
        public string ClientName(string mac)
        {
            if (AirPortStatus?.Hostname(mac) is string h) return h;
            if (LanDevices.FirstOrDefault(d => d.MAC != null && d.MAC.EqualsCI(mac)) is LANDevice dev) return DisplayName(dev);
            return mac;
        }

        /// Adds a history event when any card's health differs from the last refresh.
        void RecordHealthChanges()
        {
            // Another network (or a mismatch) would show up as everything changing; start over instead.
            if (Verification.Kind == VerificationKind.Mismatch) { History.ResetBaseline(); return; }
            // A restart we started takes everything down for a few minutes; that's not an outage.
            if (Rebooting) { History.ResetBaseline(); return; }
            var parts = new List<(string, string, Health)>
            {
                ("internet", "Internet", InternetHealth),
                ("gateway", "Fiber Gateway", GatewayHealth),
            };
            foreach (var s in BaseStations) parts.Add(("station:" + s.Id, s.Name, s.Health));
            History.Observe(parts, changes => NetworkReport.Event(changes, this));
        }

        /// Servers to test: this device's configured DNS, the router, the ISP's and two public resolvers.
        /// When this device's server is one of the others, the rows merge ("This device · Router").
        public List<DNSServer> DnsServers
        {
            get
            {
                var list = new List<DNSServer>();
                if ((MainRouter?.IPAddress ?? DefaultGateway) is string ip) list.Add(new DNSServer("Router", ip));
                if (Broadband?.PrimaryDNS is string p) list.Add(new DNSServer("ISP primary", p));
                if (Broadband?.SecondaryDNS is string s) list.Add(new DNSServer("ISP secondary", s));
                list.Add(new DNSServer("Cloudflare", "1.1.1.1"));
                list.Add(new DNSServer("Google", "8.8.8.8"));
                var seen = new HashSet<string>();
                list = list.Where(d => seen.Add(d.IP)).ToList();
                // This device's own servers go first.
                var device = new List<DNSServer>();
                for (int i = 0; i < SystemDNS.Count; i++)
                {
                    var dip = SystemDNS[i];
                    var baseLabel = SystemDNS.Count > 1 ? $"This device {i + 1}" : "This device";
                    int match = list.FindIndex(d => d.IP == dip);
                    if (match >= 0)
                    {
                        device.Add(new DNSServer($"{baseLabel} · {list[match].Label}", dip));
                        list.RemoveAt(match);
                    }
                    else device.Add(new DNSServer(baseLabel, dip));
                }
                return device.Concat(list).ToList();
            }
        }

        public async Task RefreshDNS()
        {
            var hosts = Settings.DnsHostnames.ToList();
            if (hosts.Count == 0 || DnsChecking) return;
            DnsChecking = true;
            NotifyChanged();
            try
            {
                SystemDNS = NetInfo.SystemDNS();
                var servers = DnsServers;
                var results = await Task.WhenAll(servers.Select(s => DNSQuery.Check(hosts, s)));
                DnsResults = results.ToList();   // WhenAll keeps the servers' order
            }
            finally
            {
                DnsChecking = false;
                NotifyChanged();
            }
        }

        public async Task RefreshInternet()
        {
            var targets = Settings.PingTargets.ToList();
            var results = await Task.WhenAll(targets.Select(t => Pinger.Ping(t, 5)));
            foreach (var r in results) InternetPings[r.Host] = r;
            InternetPings = InternetPings.Where(kv => targets.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);
            NotifyChanged();
        }

        public async Task RefreshRouter()
        {
            var client = Client;
            var host = Settings.RouterHost;
            if (client == null || host == null)
            {
                RouterError = new RouterException(RouterErrorKind.InvalidURL).Message;
                NotifyChanged();
                return;
            }
            var icmp = Pinger.Ping(host, 5);
            // broadbandstatistics.ha renders quickly (<1 s) and doubles as the web-UI reachability check.
            var start = DateTime.Now;
            try
            {
                // Retry a couple of times before declaring the web UI unreachable: on Wi-Fi a single
                // request to the gateway occasionally fails even though it's fine.
                int attempt = 0;
                while (true)
                {
                    try
                    {
                        start = DateTime.Now;
                        Broadband = await client.Broadband();
                        break;
                    }
                    catch (RouterException e) when (e.Kind == RouterErrorKind.Unreachable)
                    {
                        attempt++;
                        if (attempt >= 3) throw;
                        await Task.Delay(TimeSpan.FromSeconds(attempt == 1 ? 3 : 8));
                    }
                }
                RouterReachable = true;
                RouterLatencyMs = (DateTime.Now - start).TotalMilliseconds;
                RouterError = null;
            }
            catch (RouterException e) when (e.Kind == RouterErrorKind.Unreachable)
            {
                RouterReachable = false;
                RouterLatencyMs = null;
                RouterError = $"Gateway web interface is not responding ({e.Detail}).";
            }
            catch (Exception e)
            {
                RouterReachable = true;
                RouterLatencyMs = (DateTime.Now - start).TotalMilliseconds;
                RouterError = e.Message;
            }
            RouterPing = await icmp;
            NotifyChanged();
            if (RouterReachable == true)
            {
                try
                {
                    var f = await client.FiberStatus();
                    if (f.Metrics.Count > 0) Fiber = f;
                }
                catch { }
                try
                {
                    var info = await client.SystemInfo();
                    if (info.Uptime != null || info.Model != null) GatewayInfo = info;
                }
                catch { }
                // The NAT table can be a big page, so don't ask a busy gateway for it every minute: every
                // five minutes, or right away when the gateway looks unwell (that's when it matters).
                if (Settings.RouterPassword.Length > 0
                    && (GatewayHealth != Health.Good || NatTable == null || (DateTime.Now - NatTable.ReadAt).TotalMinutes > 5))
                {
                    try
                    {
                        NatTable = await client.NatTable();
                        NatTableError = NatTable == null ? "No session table on the NAT Table page" : null;
                    }
                    catch (Exception e) { NatTableError = e.Message; }
                }
            }
            // Speed history needs a login, so only re-read it occasionally.
            if (RouterReachable == true && Settings.RouterPassword.Length > 0
                && (_lastSpeedHistoryFetch == null || (DateTime.Now - _lastSpeedHistoryFetch.Value).TotalMinutes > 15))
                await LoadSpeedHistory();
            RebuildDevicePingList();
            NotifyChanged();
        }

        void RebuildDevicePingList()
        {
            var list = new List<(string, string)>();
            if (Broadband?.GatewayIPv4 is string gw) list.Add(("ISP Gateway", gw));
            if (Broadband?.PrimaryDNS is string d1) list.Add(("ISP Primary DNS", d1));
            if (Broadband?.SecondaryDNS is string d2) list.Add(("ISP Secondary DNS", d2));
            foreach (var t in Settings.PingTargets) list.Add(("Internet", t));
            var existing = new Dictionary<string, DevicePing>();
            foreach (var p in DevicePings) if (!existing.ContainsKey(p.Id)) existing[p.Id] = p;
            DevicePings = list.Select(x => existing.TryGetValue(x.Item1 + x.Item2, out var e) ? e : new DevicePing { Label = x.Item1, Host = x.Item2 }).ToList();
        }

        /// Ping from the gateway itself (cgi-bin/diag.ha). Runs sequentially: the gateway handles one test at a time.
        public async Task RunDevicePings()
        {
            if (DevicePings.Count == 0) RebuildDevicePingList();
            var client = Client;
            if (client == null) return;
            foreach (var p in DevicePings.ToList())
            {
                p.Running = true;
                NotifyChanged();
                try
                {
                    var (result, raw) = await client.DevicePing(p.Host);
                    p.Result = result;
                    p.RawOutput = raw;
                    p.Error = null;
                }
                catch (Exception e) { p.Error = e.Message; }
                p.Running = false;
                NotifyChanged();
            }
        }

        public async Task LoadSpeedHistory()
        {
            var client = Client;
            if (client == null) return;
            if (Settings.RouterPassword.Length == 0)
            {
                SpeedTestError = new RouterException(RouterErrorKind.MissingPassword).Message;
                NotifyChanged();
                return;
            }
            try
            {
                SpeedHistory = await client.SpeedTestHistory();
                _lastSpeedHistoryFetch = DateTime.Now;
                SpeedTestError = null;
            }
            catch (Exception e) { SpeedTestError = e.Message; }
            NotifyChanged();
        }

        public async Task RunSpeedTest()
        {
            var client = Client;
            if (client == null || SpeedTestRunning) return;
            if (Settings.RouterPassword.Length == 0)
            {
                SpeedTestError = new RouterException(RouterErrorKind.MissingPassword).Message;
                NotifyChanged();
                return;
            }
            SpeedTestRunning = true;
            SpeedTestError = null;
            NotifyChanged();
            try
            {
                SpeedHistory = await client.RunSpeedTest();
                _lastSpeedHistoryFetch = DateTime.Now;
            }
            catch (Exception e) { SpeedTestError = e.Message; }
            finally
            {
                SpeedTestRunning = false;
                NotifyChanged();
            }
        }

        public async Task RebootRouter(string note = "Gateway restarted from HomeNet Pulse")
        {
            var client = Client;
            if (client == null || Rebooting) return;
            Rebooting = true;
            NotifyChanged();
            try
            {
                var report = NetworkReport.Network(this);
                try { await client.Restart(); }
                catch (Exception e)
                {
                    RebootStatus = "Reboot failed: " + e.Message;
                    History.AddNote(note + " failed", $"{note} failed: {e.Message}\n\n" + report);
                    return;
                }
                History.AddNote(note, report);
                // Watch the gateway go down and come back (a BGW restart usually takes 3–5 minutes).
                var started = DateTime.Now;
                RebootStatus = "Restart requested. Waiting for the gateway to go offline…";
                NotifyChanged();
                bool wentDown = false;
                while ((DateTime.Now - started).TotalMinutes < 15)
                {
                    await Task.Delay(TimeSpan.FromSeconds(10));
                    var probe = new RouterClient(client.BaseURL, "");
                    bool up;
                    try { await probe.Broadband(); up = true; }
                    catch (RouterException e) { up = e.Kind != RouterErrorKind.Unreachable && e.Kind != RouterErrorKind.Http; }
                    var elapsed = (int)(DateTime.Now - started).TotalSeconds;
                    var clock = $"{elapsed / 60}:{elapsed % 60:00}";
                    if (!up)
                    {
                        wentDown = true;
                        RouterReachable = false;
                        RebootStatus = $"Gateway is restarting… ({clock})";
                        NotifyChanged();
                    }
                    else if (wentDown)
                    {
                        RebootStatus = $"Gateway is back online after {clock}.";
                        NotifyChanged();
                        _ = Refresh();
                        return;
                    }
                    else if (elapsed > 120)
                    {
                        RebootStatus = "The gateway never went offline. The restart may not have started.";
                        return;
                    }
                }
                RebootStatus = "The gateway hasn't come back after 15 minutes. Check its lights and power.";
            }
            finally
            {
                Rebooting = false;
                History.ResetBaseline();
                NotifyChanged();
            }
        }
    }

    /// How a device on the network is connected, from the AirPorts' Wi-Fi client lists.
    public sealed class DeviceConnection : IEquatable<DeviceConnection>
    {
        public bool IsWired;
        public string Station, Band;
        public int? Rssi, RateMbps;

        /// Answered the network scan but isn't a Wi-Fi client of any AirPort.
        public static DeviceConnection Wired => new DeviceConnection { IsWired = true };
        public static DeviceConnection WiFi(string station, string band, int? rssi, int? rate) =>
            new DeviceConnection { Station = station, Band = band, Rssi = rssi, RateMbps = rate };

        public string Label => IsWired ? "Ethernet"
            : "Wi-Fi · " + Station + string.Concat(new[] { Band, Rssi is int r ? r.Inv() + " dBm" : null, RateMbps is int m ? m.Inv() + " Mbps" : null }
                .Where(x => x != null).Select(x => " · " + x));
        public bool IsWeak => !IsWired && Rssi is int r && r <= AirPortStatus.WeakSignal;
        /// For sorting: Wi-Fi by station, then wired.
        public string SortKey => IsWired ? "1" : $"0 {Station} {Band}";

        public bool Equals(DeviceConnection o) => o != null && o.IsWired == IsWired && o.Station == Station && o.Band == Band && o.Rssi == Rssi && o.RateMbps == RateMbps;
        public override bool Equals(object o) => Equals(o as DeviceConnection);
        public override int GetHashCode() => (IsWired, Station, Band, Rssi).GetHashCode();
        public override string ToString() => Label;
    }
}
