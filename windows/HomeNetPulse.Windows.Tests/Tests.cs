using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using HomeNetPulse;

/// The Mac app's ParserTests and EventHistoryTests, ported. A plain console runner: no test
/// framework, so the build needs no packages. Exit code 0 means every test passed.
static class Tests
{
    static int _failures, _checks;
    static string _current;

    static void Eq<T>(T expected, T actual, string what = "")
    {
        _checks++;
        if (EqualityComparer<T>.Default.Equals(expected, actual)) return;
        _failures++;
        Console.WriteLine($"  FAIL {_current} {what}: expected <{expected}>, got <{actual}>");
    }

    static void Seq<T>(IEnumerable<T> expected, IEnumerable<T> actual, string what = "") =>
        Eq(string.Join("|", expected), actual == null ? "<null>" : string.Join("|", actual), what);

    static void True(bool cond, string what) { _checks++; if (!cond) { _failures++; Console.WriteLine($"  FAIL {_current} {what}"); } }
    static void Near(double expected, double? actual, string what) => True(actual != null && Math.Abs(expected - actual.Value) < 0.001, $"{what}: expected {expected}, got {actual}");

    static int Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        var tests = new (string, Action)[]
        {
            ("BroadbandSummary", BroadbandSummaryTest),
            ("ConnectionMatching", ConnectionMatching),
            ("SpeedTestParsing", SpeedTestParsing),
            ("PrivateMAC", PrivateMAC),
            ("ManufacturerLookup", ManufacturerLookup),
            ("DNSPacket", DNSPacket),
            ("FiberStatus", FiberStatusTest),
            ("PONState", PONState),
            ("DiagPing", DiagPing),
            ("AirPortTXT", AirPortTXT),
            ("RestartForm", RestartFormTest),
            ("SubmitButtons", SubmitButtons),
            ("PingerLocalhost", PingerLocalhost),
            ("BackhaulFromChannels", BackhaulFromChannels),
            ("EventHistory", EventHistoryTest),
            ("MdnsRecords", MdnsRecords),
            ("FormEncoding", FormEncoding),
            ("UpdaterVersions", UpdaterVersions),
            ("UpdateSignature", UpdateSignature),
            ("UpdateUrls", UpdateUrls),
            ("GatewaySystemInfo", GatewaySystemInfoTest),
            ("NATTable", NATTableTest),
            ("AirPortHeader", AirPortHeader),
            ("AirPortStatus", AirPortStatusTest),
            ("AirPortProblemsRadiosLog", AirPortProblemsRadiosLog),
            ("ConfirmedBackhaul", ConfirmedBackhaul),
            ("DeviceConnection", DeviceConnectionTest),
            ("GatewayLatency", GatewayLatencyTest),
            ("NightlyRestartDue", NightlyRestartDue),
        };
        foreach (var (name, test) in tests)
        {
            _current = name;
            int before = _failures;
            try { test(); }
            catch (Exception e) { _failures++; Console.WriteLine($"  FAIL {name} threw {e}"); }
            Console.WriteLine($"{(_failures == before ? "pass" : "FAIL")}  {name}");
        }
        Console.WriteLine($"\n{tests.Length} tests, {_checks} checks, {_failures} failure{(_failures == 1 ? "" : "s")}");
        return _failures == 0 ? 0 : 1;
    }

    const string BroadbandHTML = @"
<form method=""post"" action=""/cgi-bin/broadbandstatistics.ha"">
<input type=""hidden"" name=""nonce"" value=""abc123"" />
<div class=""section-header""><h2>Primary Broadband</h2></div>
<table><tr><th scope=""row"">Broadband Connection</th><td class=""col2""><img src=""x.png"" /> Up</td></tr>
<tr><th scope=""row"">Broadband IPv4 Address</th>
    <td class=""col2"">172.5.97.208</td></tr>
<tr><th scope=""row"">Gateway IPv4 Address</th><td class=""col2"">172.5.96.1</td></tr>
<tr><th scope=""row"">MAC Address</th><td class=""col2"">10:c4:ca:49:75:80</td></tr>
<tr><th scope=""row"">Primary DNS</th><td class=""col2"">68.94.156.9</td></tr>
<tr><th scope=""row"">Secondary DNS</th><td class=""col2"">68.94.157.9</td></tr></table>
<div class=""section-header""><h2>IPv6</h2></div>
<table><tr><th scope=""row"">Primary DNS</th><td class=""col2""></td></tr></table>
<div class=""section-header""><h2>IPv4 Statistics</h2></div>
<table><tr><th>Receive Errors</th><td>0</td></tr><tr><th>Receive Drops</th><td>10</td></tr></table>
</form>";

    static void BroadbandSummaryTest()
    {
        var s = new BroadbandSummary(BroadbandParser.Parse(BroadbandHTML));
        Seq(new[] { "Primary Broadband", "IPv6", "IPv4 Statistics" }, s.Sections.Select(x => x.Title), "sections");
        Eq("172.5.96.1", s.GatewayIPv4, "gateway");
        Eq("68.94.156.9", s.PrimaryDNS, "primary DNS");
        Eq("68.94.157.9", s.SecondaryDNS, "secondary DNS");
        Eq("10:c4:ca:49:75:80", s.WanMAC, "WAN MAC");
        Eq("Up", s.LineState, "line");
        Eq("10", s.ReceiveDrops, "drops");
        Eq("abc123", HTML.Nonce(BroadbandHTML), "nonce");
    }

    static void ConnectionMatching()
    {
        var main = new BaseStation("Main", AirPortBrowser.ParseCSV("raMA=88-1F-A1-30-57-6F,raM2=88-1F-A1-30-57-6E,raCh=149,rCh2=6"));
        var tc = new BaseStation("TC", AirPortBrowser.ParseCSV("raMA=4C-32-75-C6-80-0D,raM2=4C-32-75-C6-80-0C,raCh=112,rCh2=1"));
        var w = new WiFiStatus { Channel = 112, Band = WiFiBand.Ghz5, RSSI = -37 };
        Eq("TC", ConnectionMatcher.Match(w, new[] { main, tc })?.Item1.Name, "channel match");
        Eq(ConnectionMatch.Channel, ConnectionMatcher.Match(w, new[] { main, tc })?.Item2, "match kind");
        Eq(5560, w.FrequencyMHz, "frequency");
        Eq("5 GHz · 5560 MHz", w.FrequencyText, "frequency text");
        w = new WiFiStatus { Channel = 6, Band = WiFiBand.Ghz24 };
        Eq("Main", ConnectionMatcher.Match(w, new[] { main, tc })?.Item1.Name, "2.4 GHz match");
        Eq(2437, w.FrequencyMHz, "2.4 frequency");
        w = new WiFiStatus { BSSID = "88:1f:a1:30:57:70", Channel = 112, Band = WiFiBand.Ghz5 };
        Eq("Main", ConnectionMatcher.Match(w, new[] { main, tc })?.Item1.Name, "BSSID wins");
        Eq(ConnectionMatch.BSSID, ConnectionMatcher.Match(w, new[] { main, tc })?.Item2, "BSSID kind");
        var other = new BaseStation("Other", AirPortBrowser.ParseCSV("raCh=112"));
        True(ConnectionMatcher.Match(new WiFiStatus { Channel = 112, Band = WiFiBand.Ghz5 }, new[] { tc, other }) == null, "ambiguous channel → no match");
    }

    static void SpeedTestParsing()
    {
        const string html = @"
<form method=""post"" action=""/cgi-bin/speed.ha""><input type=""hidden"" name=""hidden"" value="""" />
<table class=""grid table100"" summary=""Table of Speed Test Result History""><thead><tr><th>Test Completion Time</th></tr></thead>
<tbody>
<tr class=""b""><td scope=""row"" class=""heading"" width=""47%"">
    11/24/2026 20:16:28</td><td>downstream</td><td> 1295.540000</td><td> 28</td><td> 26.000000</td><td> Success</td></tr>
<tr class=""a""><td scope=""row"" class=""heading"" width=""47%"">
    11/24/2026 20:16:15</td><td>upstream</td><td> 1290.290000</td><td> 28</td><td> 16.000000</td><td> Success</td></tr>
<tr class=""b""><td scope=""row"" class=""heading"" width=""47%"">
    11/19/2026 10:46:43</td><td>upstream</td><td> 1271.690000</td><td> 28</td><td> 19.000000</td><td> Success</td></tr>
<tr class=""a""><td scope=""row"" class=""heading"" width=""47%"">
    11/19/2026 10:46:35</td><td>downstream</td><td> 1295.520000</td><td> 28</td><td> 26.000000</td><td> Success</td></tr>
</tbody></table></form>";
        var entries = SpeedTestParser.Parse(html);
        Eq(4, entries.Count, "count");
        Eq(1295.54, entries[0].Mbps, "mbps");
        True(entries[0].IsDownload, "first is download");
        Eq(16.0, entries[1].LatencyMs, "latency");
        var runs = SpeedTestParser.Runs(entries);
        Eq(2, runs.Count, "runs");
        Eq(1295.54, runs[0].Download?.Mbps, "run download");
        Eq(1290.29, runs[0].Upload?.Mbps, "run upload");
        Eq(21.0, runs[0].LatencyMs, "run latency");
        Eq("↓1296 ↑1290 Mbps", runs[0].Summary, "summary");
    }

    static void PrivateMAC()
    {
        True(new LANDevice("1") { MAC = "da:a1:19:00:00:01" }.IsPrivateMAC, "private");
        True(!new LANDevice("1") { MAC = "88:1f:a1:28:58:6b" }.IsPrivateMAC, "not private");
    }

    static void ManufacturerLookup()
    {
        Eq("Apple", Manufacturers.Name("88:1f:a1:28:58:6b"), "Apple");
        Eq("Belkin International", Manufacturers.Name("e8:9f:80:37:78:90"), "Belkin");
        Eq("Converging Systems", Manufacturers.Name("00:1b:c5:00:00:05"), "/36 block");
        Eq(null, Manufacturers.Name("da:a1:19:00:00:01"), "private address");
        Eq(null, Manufacturers.Name(null), "nil");
    }

    static void DNSPacket()
    {
        var q = DNSQuery.MakeQuery(0x1234, "apple.com");
        Seq(new byte[] { 0x12, 0x34, 0x01, 0x00 }, q.Take(4), "header");
        var name = new List<byte> { 5 }; name.AddRange(Encoding.ASCII.GetBytes("apple")); name.Add(3); name.AddRange(Encoding.ASCII.GetBytes("com")); name.AddRange(new byte[] { 0, 0, 1, 0, 1 });
        Seq(name, q.Skip(12), "question");
        var r = new List<byte> { 0x12, 0x34, 0x81, 0x80, 0, 1, 0, 1, 0, 0, 0, 0 };
        r.AddRange(q.Skip(12));
        r.AddRange(new byte[] { 0xC0, 0x0C, 0, 1, 0, 1, 0, 0, 0, 60, 0, 4, 17, 253, 144, 10 });
        var parsed = DNSQuery.ParseResponse(r.ToArray(), 0x1234);
        Eq(0, parsed?.Rcode, "rcode");
        Seq(new[] { "17.253.144.10" }, parsed?.Addresses, "addresses");
        True(DNSQuery.ParseResponse(r.ToArray(), 0x9999) == null, "wrong id rejected");
    }

    static void FiberStatusTest()
    {
        const string html = @"
<table><tbody>
<tr><th scope=""row"" width=""47%"">Optical WAN Operational Status</th>
         <td class=""col2"">Up                 </td></tr>
<tr><th scope=""row"">Link State</th>
         <td class=""col2"">Up                 </td></tr>
<tr><th scope=""row"">Wave Length</th><td class=""col2"">1270 nm</td></tr>
<tr><th scope=""row"">Vendor Name</th><td class=""col2"">NOKIA</td></tr>
</tbody></table>
<div><h1>Temperature&nbsp;&nbsp;Currently 42</h1>
<table class=""grid table100"" summary=""Temperature table""><thead><tr><th>&nbsp;</th><th>Low</th><th>High</th></tr></thead>
<tbody>
<tr class=""a""><td class=""heading"" scope=""row"">Alarm</td>
         <td>0                 (Threshold -50)</td>
         <td>0                 (Threshold 95)</td>
         </tr>
<tr class=""b""><td class=""heading"" scope=""row"">Warning</td>
         <td>0                 (Threshold -45)</td>
         <td>0                 (Threshold 90)</td>
         </tr>
</tbody></table></div>
<div><h1>Rx Power&nbsp;&nbsp;Currently -226</h1>
<table><tbody>
<tr class=""a""><td class=""heading"" scope=""row"">Alarm</td><td>0 (Threshold -292)</td><td>0 (Threshold -90)</td></tr>
<tr class=""b""><td class=""heading"" scope=""row"">Warning</td><td>0 (Threshold -279)</td><td>0 (Threshold -100)</td></tr>
</tbody></table></div>";
        var f = FiberStatusParser.Parse(html);
        Eq(true, f.LinkUp, "link up");
        Eq("1270 nm", f.Wavelength, "wavelength");
        Seq(new[] { "Temperature", "Rx Power" }, f.Metrics.Select(m => m.Name), "metrics");
        var rx = f.Metric("Rx Power");
        Near(-22.6, rx.Value, "rx value");
        Near(-27.9, rx.WarnLow, "warn low");
        Eq(OpticalStatus.Ok, rx.Status, "rx status");
        Eq("−22.6 dBm", rx.ValueText, "rx text");
        Eq("5.3 dB above the low limit", rx.MarginText, "margin");
        Eq("42 °C", f.Metric("Temperature")?.ValueText, "temperature");
        Eq("OK · Rx −22.6 dBm · 42 °C", f.Summary, "summary");
        var weak = rx.Clone(); weak.Value = -28.5;
        Eq(OpticalStatus.Warning, weak.Status, "weak → warning");
        weak.AlarmLowFlag = true;
        Eq(OpticalStatus.Alarm, weak.Status, "flag → alarm");
    }

    static void PONState()
    {
        var s = new BroadbandSummary(new List<StatSection> { new StatSection("GPON Status", new List<StatRow> { new StatRow("PON Link Status", "OPERATION (O5)") }) });
        Eq("Connected (O5)", s.PonFriendly, "O5");
        Eq(true, s.PonHealthy, "O5 healthy");
        s.PonStatus = "INTERMITTENT LODS (O6)";
        Eq("Signal lost (O6)", s.PonFriendly, "O6");
        Eq(false, s.PonHealthy, "O6 unhealthy");
    }

    static void DiagPing()
    {
        const string output = "PING 1.1.1.1 (1.1.1.1): 56 data bytes\n64 bytes from 1.1.1.1: seq=0 ttl=55 time=13.683 ms\n64 bytes from 1.1.1.1: seq=1 ttl=55 time=12.809 ms\n\n--- 1.1.1.1 ping statistics ---\n5 packets transmitted, 4 packets received, 20% packet loss\nround-trip min/avg/max = 11.705/12.410/13.683 ms\ntest done";
        var r = DiagPingParser.Parse(output, "1.1.1.1");
        Eq(5, r.Sent, "sent");
        Eq(4, r.Received, "received");
        Seq(new[] { 13.683, 12.809 }, r.RttsMs, "rtts");
        Eq("1.1.1.1", r.ResolvedAddress, "resolved");
    }

    static void AirPortTXT()
    {
        var s = new BaseStation("Test", AirPortBrowser.ParseCSV("waMA=88-1F-A1-28-58-6B,raNm=Home-5Ghz,syAP=120,syVs=7.9.1"));
        Eq("88:1f:a1:28:58:6b", s.EthernetMAC, "ethernet MAC");
        Eq("AirPort Extreme (802.11ac)", s.ModelName, "model");
        Eq("7.9.1", s.Firmware, "firmware");
    }

    static void RestartFormTest()
    {
        const string html = @"
<form method=""post"" action=""/cgi-bin/restart.ha"">
<input type=""hidden"" name=""nonce"" value=""abc123"" />
<input type=""submit"" name=""Restart"" class=""cssbtn"" value=""Restart"" />
<input type=""submit"" name=""Cancel"" class=""cssbtn"" value=""Cancel"" />
</form>";
        var form = RestartForm.From(html);
        Eq("abc123", form?.Nonce, "nonce");
        Eq("Restart", form?.Button, "button");
        Seq(new[] { "nonce=abc123", "Restart=Restart" }, form?.Fields.Select(f => $"{f.Item1}={f.Item2}"), "fields");
        True(RestartForm.From(@"<input type=""hidden"" name=""nonce"" value=""x"" /><input type=""submit"" name=""Cancel"" value=""Cancel Restart"" />") == null, "Cancel never restarts");
    }

    static void SubmitButtons()
    {
        const string html = @"<input type=""submit"" name=""Restart"" class=""x"" value=""Restart"" /><input type=""hidden"" name=""a"" value=""b"">";
        Seq(new[] { "Restart" }, HTML.SubmitButtons(html).Select(b => b.Name), "buttons");
    }

    static void PingerLocalhost()
    {
        var r = Pinger.Ping("127.0.0.1", 2, 1).GetAwaiter().GetResult();
        Eq(2, r.Received, "received " + (r.Error ?? ""));
    }

    static void BackhaulFromChannels()
    {
        BaseStation Station(string name, string ch5, string ch24)
        {
            var txt = new Dictionary<string, string>();
            if (ch5 != null) txt["raCh"] = ch5;
            if (ch24 != null) txt["rCh2"] = ch24;
            return new BaseStation(name, txt);
        }
        var main = Station("Main", "149", "6");
        True(main.BackhaulTo(main) == null, "self");
        Eq(BaseStation.Backhaul.Ethernet, Station("TC", "112", "1").BackhaulTo(main), "ethernet");
        Eq(BaseStation.Backhaul.PossiblyWireless("5 GHz"), Station("TC", "149", "1").BackhaulTo(main), "5 GHz");
        Eq(BaseStation.Backhaul.PossiblyWireless("2.4 GHz"), Station("TC", "36", "6").BackhaulTo(main), "2.4 GHz");
        True(Station("TC", null, null).BackhaulTo(main) == null, "no channels");
    }

    static void EventHistoryTest()
    {
        var path = Path.Combine(Path.GetTempPath(), $"history-{Guid.NewGuid()}.json");
        try
        {
            var h = new EventHistory(path);
            Func<List<HealthChange>, string> report = c => "report: " + string.Join(", ", c.Select(x => x.Title));
            (string, string, Health) P(string id, string name, Health health) => (id, name, health);

            True(h.Observe(new[] { P("gw", "Fiber Gateway", Health.Good), P("net", "Internet", Health.Good) }, report) == null, "baseline");
            True(h.Observe(new[] { P("gw", "Fiber Gateway", Health.Unknown), P("net", "Internet", Health.Good) }, report) == null, "unknown ignored");
            var down = h.Observe(new[] { P("gw", "Fiber Gateway", Health.Down), P("net", "Internet", Health.Down) }, report);
            Eq("Fiber Gateway Down, Internet Down", down?.Title, "down title");
            Eq(Health.Down, down?.Health, "down health");
            Eq("report: Fiber Gateway Down, Internet Down", down?.Report, "report");
            True(h.Observe(new[] { P("gw", "Fiber Gateway", Health.Down), P("net", "Internet", Health.Down) }, report) == null, "no change");
            var up = h.Observe(new[] { P("gw", "Fiber Gateway", Health.Good), P("net", "Internet", Health.Down) }, report);
            Eq("Fiber Gateway Healthy", up?.Title, "up title");
            Eq(Health.Good, up?.Health, "up health");
            Seq(new[] { "Fiber Gateway Healthy", "Fiber Gateway Down, Internet Down" }, h.Events.Select(e => e.Title), "events");

            var reloaded = new EventHistory(path);
            Seq(h.Events.Select(e => e.Title), reloaded.Events.Select(e => e.Title), "reloaded");
            Seq(up.Changes, reloaded.Events.First().Changes, "reloaded changes");
            True(Math.Abs((reloaded.Events.First().Date - up.Date).TotalSeconds) < 1, "date round-trips");

            h.ResetBaseline();
            True(h.Observe(new[] { P("gw", "Fiber Gateway", Health.Degraded) }, report) == null, "after reset");
        }
        finally { File.Delete(path); }
    }

    static void MdnsRecords()
    {
        // A legacy-unicast style reply: PTR answer plus SRV, TXT and A in the additional section.
        var m = new List<byte> { 0x12, 0x34, 0x84, 0x00, 0, 0, 0, 1, 0, 0, 0, 3 };
        void Name(string n) => DnsWire.AppendName(m, n);
        void U16(int v) { m.Add((byte)(v >> 8)); m.Add((byte)v); }
        void Rec(string owner, int type, byte[] rdata) { Name(owner); U16(type); U16(0x8001); m.AddRange(new byte[] { 0, 0, 0x11, 0x94 }); U16(rdata.Length); m.AddRange(rdata); }
        byte[] NameBytes(string n) { var l = new List<byte>(); DnsWire.AppendName(l, n); return l.ToArray(); }
        Rec("_airport._tcp.local", 12, NameBytes("Living Room._airport._tcp.local"));
        Rec("Living Room._airport._tcp.local", 33, new byte[] { 0, 0, 0, 0, 0x13, 0x91 }.Concat(NameBytes("Living-Room.local")).ToArray());
        var txt = Encoding.ASCII.GetBytes("waMA=88-1F-A1-28-58-6B,raNm=Home");
        Rec("Living Room._airport._tcp.local", 16, new[] { (byte)txt.Length }.Concat(txt).ToArray());
        Rec("Living-Room.local", 1, new byte[] { 192, 168, 1, 2 });
        var records = DnsWire.Records(m.ToArray());
        Eq(4, records?.Count, "record count");
        Eq("Living Room._airport._tcp.local", DnsWire.PtrTarget(records[0]), "PTR");
        Eq(5009, DnsWire.Srv(records[1])?.Port, "SRV port");
        Eq("Living-Room.local", DnsWire.Srv(records[1])?.Target, "SRV target");
        Seq(new[] { "waMA=88-1F-A1-28-58-6B,raNm=Home" }, DnsWire.Txt(records[2]), "TXT");
        Eq("192.168.1.2", DnsWire.IPv4(records[3]), "A");
        Seq(new[] { ("_airport._tcp.local", "Living Room._airport._tcp.local") }, UnicastMDNS.ParsePTRs(m.ToArray()), "PTRs");
    }

    static void FormEncoding()
    {
        Eq("****", RouterClient.Encode("****"), "asterisks stay");
        Eq("a%2Bb%20c%3D", RouterClient.Encode("a+b c="), "escapes");
    }

    static void UpdaterVersions()
    {
        True(Updater.IsNewer("1.2.0", "1.1.9"), "minor");
        True(!Updater.IsNewer("1.0.0", "1.0.0"), "same");
        True(Updater.IsNewer("2.0", "1.9.9"), "major");
        True(!Updater.IsNewer("1.0.1", "1.0.2"), "older");
        True(HomeNetPulse.Update.UpdatePackage.IsNewer("1.0.8", "1.0.7 (11)"), "file version with build");
        True(!HomeNetPulse.Update.UpdatePackage.IsNewer("1.0.7", "1.0.7.11"), "four-part version");
    }

    /// The updater installs only what the release key signed.
    static void UpdateSignature()
    {
        var data = Encoding.UTF8.GetBytes("HomeNetPulse-1.2.3-windows.zip contents");
        using (var rsa = new System.Security.Cryptography.RSACng(3072))
        {
            var key = rsa.ExportParameters(false);
            var sig = rsa.SignData(data, System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.RSASignaturePadding.Pkcs1);
            True(HomeNetPulse.Update.UpdatePackage.Verify(data, sig, key), "valid signature");
            var tampered = (byte[])data.Clone(); tampered[0] ^= 1;
            True(!HomeNetPulse.Update.UpdatePackage.Verify(tampered, sig, key), "changed data");
            var badSig = (byte[])sig.Clone(); badSig[10] ^= 1;
            True(!HomeNetPulse.Update.UpdatePackage.Verify(data, badSig, key), "changed signature");
            True(!HomeNetPulse.Update.UpdatePackage.Verify(data, sig), "other key (the release key)");
        }
        True(!HomeNetPulse.Update.UpdatePackage.Verify(data, null), "no signature");
        True(!HomeNetPulse.Update.UpdatePackage.Verify(data, new byte[384]), "zero signature");
        Eq(384, HomeNetPulse.Update.UpdatePackage.PublicKey.Modulus.Length, "release key is RSA-3072");
    }

    /// Downloads come only from the repo's GitHub releases.
    static void UpdateUrls()
    {
        Eq("https://github.com/kristenadd/HomeNetPulse/releases/download/v1.2.3/HomeNetPulse-1.2.3-windows.zip",
            HomeNetPulse.Update.UpdatePackage.ZipUrl("1.2.3").ToString(), "zip URL");
        Eq("https://github.com/kristenadd/HomeNetPulse/releases/download/v1.2.3/HomeNetPulse-1.2.3-windows.zip.sig",
            HomeNetPulse.Update.UpdatePackage.SignatureUrl("1.2.3").ToString(), "signature URL");
        foreach (var bad in new[] { "1.2", "1.2.3.4", "v1.2.3", "1.2.3/../x", "1.2.3?x", "", null })
            True(!HomeNetPulse.Update.UpdatePackage.IsValidVersion(bad), "rejects version " + (bad ?? "null"));
        True(HomeNetPulse.Update.UpdatePackage.IsAllowedHost(new Uri("https://github.com/x")), "github.com");
        True(HomeNetPulse.Update.UpdatePackage.IsAllowedHost(new Uri("https://release-assets.githubusercontent.com/x")), "GitHub download host");
        True(HomeNetPulse.Update.UpdatePackage.IsAllowedHost(new Uri("https://objects.githubusercontent.com/x")), "GitHub objects host");
        True(!HomeNetPulse.Update.UpdatePackage.IsAllowedHost(new Uri("http://github.com/x")), "plain http");
        True(!HomeNetPulse.Update.UpdatePackage.IsAllowedHost(new Uri("https://github.com.evil.example/x")), "look-alike host");
        True(!HomeNetPulse.Update.UpdatePackage.IsAllowedHost(new Uri("https://evilgithubusercontent.com/x")), "suffix without dot");
        True(!HomeNetPulse.Update.UpdatePackage.IsAllowedHost(new Uri("https://github.com:8443/x")), "other port");
    }

    static void GatewaySystemInfoTest()
    {
        const string html = @"<table class=""table60"">
  <tr><th scope=""row"">Manufacturer</th>
      <td width=""50%"">HUMAX</td></tr>
  <tr><th scope=""row"">Model Number</th><td class=""col2"">BGW320-500</td></tr>
  <tr><th scope=""row"">Software Version</th><td class=""col2"">6.40.4</td></tr>
  <tr><th scope=""row"">Time Since Last Reboot</th><td class=""col2"">01:04:19:05</td></tr>
  <tr><th scope=""row"">Hardware Version</th><td class=""col2"">02001F00460050</td></tr>
</table>";
        var read = new DateTime(2026, 12, 9, 12, 0, 0);
        var i = GatewaySystemInfoParser.Parse(html, read);
        Eq("HUMAX", i.Manufacturer, "manufacturer");
        Eq("BGW320-500", i.Model, "model");
        Eq("6.40.4", i.Firmware, "firmware");
        Eq((double?)101945, i.Uptime, "uptime");
        Eq((DateTime?)read.AddSeconds(-101945), i.LastRestart, "last restart");
        Eq("1 day, 4 hours", i.UptimeText, "uptime text");
        Eq((double?)null, GatewaySystemInfoParser.Uptime("4 hours"), "bad uptime");
    }

    static void NATTableTest()
    {
        // Trimmed from a BGW320-500's cgi-bin/nattable.ha.
        const string html = @"<table class=""table60"" summary=""This table displays a summary of session information."">
<tr><th scope=""row"" nowrap=""nowrap"">Total sessions available</th>
<td class=""col2"">32767</td></tr>
<tr><th scope=""row"">Total sessions in use</th><td class=""col2"">583</td></tr>
</table>
<table class=""grid table100"" summary=""Summary of nattable connections"">
<thead><tr><th scope=""col"">IP Family</th><th scope=""col"">Protocol</th><th scope=""col"">Source Address</th>
<th scope=""col"">Source Port</th><th scope=""col"">Destination Address</th><th scope=""col"">NAT Source Address</th></tr></thead>
<tr><td>ipv4</td><td>tcp</td><td>172.5.97.208</td><td>37248</td><td>52.112.87.21</td><td>172.5.97.208</td></tr>
<tr><td>ipv4</td><td>udp</td><td>172.5.97.208</td><td>1627</td><td>1.1.1.1</td><td>172.5.97.208</td></tr>
<tr><td>ipv4</td><td>udp</td><td>192.168.254.254</td><td>50506</td><td>68.94.157.2</td><td>172.5.97.208</td></tr>
</table>";
        var n = NATTableParser.Parse(html);
        True(n != null, "parsed");
        if (n == null) return;
        Eq(583, n.Sessions, "sessions");
        Eq((int?)32767, n.Limit, "limit");
        Seq(new[] { "172.5.97.208", "192.168.254.254" }, n.TopHosts.Select(h => h.IP), "top hosts");
        Seq(new[] { 2, 1 }, n.TopHosts.Select(h => h.Count), "counts");
        Eq("583 of 32767 sessions", n.Summary, "summary");
        True(NATTableParser.Parse("<html>no table</html>") == null, "no table");
    }

    static void AirPortHeader()
    {
        var body = AirPortAdmin.GetPropBody(new[] { "syUT" });
        Seq(Encoding.ASCII.GetBytes("syUT").Concat(new byte[] { 0, 0, 0, 0, 0, 0, 0, 4, 0, 0, 0, 0 }), body, "body");
        var h = AirPortAdmin.Header(0x14, 4, body, "");
        Eq(128, h.Length, "size");
        Eq("acpp", Encoding.ASCII.GetString(h, 0, 4), "magic");
        Eq(0x00030001u, AirPortAdmin.ReadBE(h, 4), "version");
        Eq(AirPortAdmin.Adler32(body), AirPortAdmin.ReadBE(h, 12), "body checksum");
        Eq(16u, AirPortAdmin.ReadBE(h, 16), "body size");
        Eq(0x14u, AirPortAdmin.ReadBE(h, 28), "command");
        var zeroed = (byte[])h.Clone();
        for (int i = 8; i < 12; i++) zeroed[i] = 0;
        Eq(AirPortAdmin.Adler32(zeroed), AirPortAdmin.ReadBE(h, 8), "header checksum");
        Seq(new byte[] { 0x0e, 0x39, 0xf8, 0x05 }, h.Skip(48).Take(4), "keystream");
        Eq(0x11E60398u, AirPortAdmin.Adler32(Encoding.ASCII.GetBytes("Wikipedia")), "adler32");
        Eq(0, AirPortAdmin.ReplyError(h), "reply error");
    }

    static byte[] CfbString(string s) => new byte[] { 0x70 }.Concat(Encoding.UTF8.GetBytes(s)).Concat(new byte[] { 0 }).ToArray();
    static byte[] CfbU64(long v) => new byte[] { 0x13 }.Concat(AirPortAdmin.BE((uint)((ulong)v >> 32))).Concat(AirPortAdmin.BE((uint)v)).ToArray();
    static byte[] Cat(params byte[][] parts) => parts.SelectMany(p => p).ToArray();
    static byte[] Elem(string name, byte[] data, uint flags = 0) => Cat(Encoding.ASCII.GetBytes(name), AirPortAdmin.BE(flags), AirPortAdmin.BE((uint)data.Length), data);

    static void AirPortStatusTest()
    {
        byte[] Lease(string ip, string pool, uint ends) => Cat(new byte[] { 0xD0 },
            CfbString("ipAddress"), CfbString(ip), CfbString("pool"), CfbString(pool),
            CfbString("macAddress"), CfbString("AA:BB:CC:DD:EE:FF"),
            CfbString("leaseEndsTime"), new byte[] { 0x12 }, AirPortAdmin.BE(ends), new byte[] { 0x00 });
        var now = DateTimeOffset.FromUnixTimeSeconds(1796900000).LocalDateTime;
        uint future = 1796950000, past = 1796800000;
        var dhSL = Cat(Encoding.ASCII.GetBytes("CFB0"), new byte[] { 0xD0 }, CfbString("leases"), new byte[] { 0xA0 },
            Lease("192.168.1.20", "active", future), Lease("192.168.1.21", "active", past), Lease("192.168.1.210", "fixed", future),
            new byte[] { 0x00, 0x00 }, Encoding.ASCII.GetBytes("END!"));
        var reply = Cat(Elem("syVs", Encoding.ASCII.GetBytes("7.9.1")), Elem("syUT", AirPortAdmin.BE(850657)), Elem("dhSL", dhSL),
            Elem("dhBg", AirPortAdmin.BE(0xC0A8010A)), Elem("dhEn", AirPortAdmin.BE(0xC0A801C7)), Elem("dhLe", AirPortAdmin.BE(86400)),
            Elem("DRes", AirPortAdmin.BE(0xFFFFFFF6), flags: 1), new byte[16]);
        var props = AirPortAdmin.ParseElements(reply, reply.Length);
        True(props != null && !props.ContainsKey("DRes"), "errored property left out");
        var a = AirPortStatus.FromProperties(props, now);
        Eq("7.9.1", a.Firmware, "firmware");
        Eq((double?)850657, a.Uptime, "uptime");
        Eq("192.168.1.10", a.RangeStart, "range start");
        Eq("192.168.1.199", a.RangeEnd, "range end");
        Eq((int?)190, a.PoolSize, "pool size");
        Eq(3, a.Leases.Count, "leases");
        Eq(1, a.PoolLeases, "pool leases");
        Eq("1 of 190 addresses in use", a.PoolSummary, "summary");
        True(!a.PoolNearlyFull, "not full");
        Eq((double?)86400, a.LeaseTime, "lease time");
        True(AirPortAdmin.ParseElements(reply, reply.Length - 16) == null, "incomplete reply");
    }

    static void AirPortProblemsRadiosLog()
    {
        byte[] Client(string mac, long rssi, string mode) => Cat(new byte[] { 0xD0 }, CfbString("macAddress"), CfbString(mac),
            CfbString("rssi"), CfbU64(rssi), CfbString("txrate"), CfbU64(72), CfbString("phy_mode"), CfbString(mode), new byte[] { 0x00 });
        var cfb0 = Encoding.ASCII.GetBytes("CFB0");
        var end = Encoding.ASCII.GetBytes("END!");
        var raSL = Cat(cfb0, new byte[] { 0xD0 }, CfbString("wlan0"), new byte[] { 0xA0 }, Client("AA:AA:AA:AA:AA:01", -52, "802.11a/n/ac"), new byte[] { 0x00 },
            CfbString("wlan1"), new byte[] { 0xA0 }, Client("AA:AA:AA:AA:AA:02", -81, "802.11b/g/n"), Client("AA:AA:AA:AA:AA:03", -60, "802.11b/g/n"),
            new byte[] { 0x00, 0x00 }, end);
        var sySt = Cat(cfb0, new byte[] { 0xD0 }, CfbString("problems"), new byte[] { 0xA0, 0xD0 }, CfbString("problem"), CfbString("Double NAT"),
            new byte[] { 0x00, 0x00, 0x00 }, end);
        var logm = Encoding.UTF8.GetBytes("<133>Dec  9 14:26:01 ap 80211: Deauthenticating\0<133>Dec  9 14:26:24 ap update-network: environment[] = : PWD=/\0<133>Dec  9 14:26:24 ap dhcpc: Internet configuration leased\0");
        var a = AirPortStatus.FromProperties(new Dictionary<string, byte[]> { ["raSL"] = raSL, ["sySt"] = sySt, ["logm"] = logm });
        Seq(new[] { "Double NAT" }, a.Problems, "problems");
        Seq(new[] { "5 GHz", "2.4 GHz" }, a.Radios.Select(r => r.Band), "bands");
        Eq(3, a.WirelessClientCount, "clients");
        Eq("5 GHz: 1 · 2.4 GHz: 2", a.WirelessSummary, "summary");
        Seq(new[] { "aa:aa:aa:aa:aa:02" }, a.WeakClients.Select(c => c.MAC), "weak");
        Eq((int?)-81, a.WeakClients.FirstOrDefault()?.Rssi, "weak rssi");
        Eq(3, a.Log.Count, "log");
        Eq(2, a.MeaningfulLog.Count, "meaningful log");
    }

    static void ConfirmedBackhaul()
    {
        var main = new BaseStation("Main", new Dictionary<string, string> { ["waMA"] = "88-1F-A1-28-58-6B", ["raMA"] = "88-1F-A1-30-57-6F", ["raCh"] = "149" })
            { IPAddress = "192.168.1.1" };
        var tc = new BaseStation("TC", new Dictionary<string, string> { ["waMA"] = "4C-32-75-C3-95-B6", ["raMA"] = "4C-32-75-C6-80-0D", ["raM2"] = "4C-32-75-C6-80-0C", ["raCh"] = "149" })
            { IPAddress = "192.168.1.191" };
        True(tc.IsClient("4C:32:75:C6:80:0D"), "own radio");
        True(tc.IsClient("4c:32:75:c6:80:0f"), "same radio, other interface");
        True(!tc.IsClient("4c:32:75:c6:81:0d"), "different radio");
        True(!tc.IsClient("88:1f:a1:30:57:6f"), "main's radio");

        // The model reads settings and Credential Manager, which only exist on Windows.
        if (!System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows)) return;
        var model = new DashboardModel(new AppSettings());
        model.BaseStations = new List<BaseStation> { main, tc };
        if (model.MainRouter?.Id != main.Id) return;   // a saved main-router choice on this PC wins
        Eq(BaseStation.Backhaul.PossiblyWireless("5 GHz"), model.BackhaulOf(tc), "inferred");
        True(model.BackhaulOf(main) == null, "main has none");
        var status = new AirPortStatus();
        status.Radios.Add(new AirPortStatus.Radio { Name = "wlan0", Clients = { new AirPortStatus.WirelessClient { MAC = "aa:bb:cc:dd:ee:ff", Rssi = -50, TxRateMbps = 866, PhyMode = "802.11a/n/ac" } } });
        model.AirPortStatuses[main.Id] = status;
        Eq(BaseStation.Backhaul.ConfirmedEthernet(new List<string> { "Main" }), model.BackhaulOf(tc), "confirmed wired");
        Eq("Ethernet", model.BackhaulOf(tc)?.Label, "wired label");
        status.Radios[0].Clients.Add(new AirPortStatus.WirelessClient { MAC = "4c:32:75:c6:80:0e", Rssi = -78, TxRateMbps = 351, PhyMode = "802.11a/n/ac" });
        Eq(BaseStation.Backhaul.Wireless("Main", "5 GHz", -78, 351), model.BackhaulOf(tc), "confirmed wireless");
        Eq("Wireless (5 GHz, -78 dBm, 351 Mbps)", model.BackhaulOf(tc)?.Label, "wireless label");
        True(model.BackhaulOf(tc)?.Explanation.Contains("weak") == true, "weak note");
    }

    static void DeviceConnectionTest()
    {
        Eq("Ethernet", DeviceConnection.Wired.Label, "wired label");
        var wifi = DeviceConnection.WiFi("Main", "2.4 GHz", -80, 72);
        Eq("Wi-Fi · Main · 2.4 GHz · -80 dBm · 72 Mbps", wifi.Label, "wifi label");
        True(wifi.IsWeak, "weak");
        True(string.CompareOrdinal(wifi.SortKey, DeviceConnection.Wired.SortKey) < 0, "Wi-Fi sorts before wired");
        // The model reads settings and Credential Manager, which only exist on Windows.
        if (!System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows)) return;
        var main = new BaseStation("Main", new Dictionary<string, string> { ["waMA"] = "88-1F-A1-28-58-6B" }) { IPAddress = "192.168.1.1" };
        var tc = new BaseStation("TC", new Dictionary<string, string> { ["waMA"] = "4C-32-75-C3-95-B6" }) { IPAddress = "192.168.1.191" };
        var model = new DashboardModel(new AppSettings());
        model.BaseStations = new List<BaseStation> { main, tc };
        if (model.MainRouter?.Id != main.Id) return;
        var phone = new LANDevice("192.168.1.20") { MAC = "aa:bb:cc:00:00:01", LatencyMs = 12 };
        var tv = new LANDevice("192.168.1.30") { MAC = "aa:bb:cc:00:00:02", LatencyMs = 3 };
        var asleep = new LANDevice("192.168.1.40") { MAC = "aa:bb:cc:00:00:03" };
        var noMac = new LANDevice("192.168.1.50");
        True(model.ConnectionOf(phone) == null, "nothing read yet");
        var mainStatus = new AirPortStatus();
        mainStatus.Radios.Add(new AirPortStatus.Radio { Name = "wlan0", Clients = { new AirPortStatus.WirelessClient { MAC = "aa:bb:cc:00:00:01", Rssi = -80, TxRateMbps = 72, PhyMode = "802.11b/g/n" } } });
        mainStatus.Leases.Add(new AirPortStatus.Lease { IP = "192.168.1.50", MAC = "aa:bb:cc:00:00:04" });
        var tcStatus = new AirPortStatus();
        tcStatus.Radios.Add(new AirPortStatus.Radio { Name = "wlan0", Clients = { new AirPortStatus.WirelessClient { MAC = "aa:bb:cc:00:00:04", Rssi = -55, TxRateMbps = 866, PhyMode = "802.11a/n/ac" } } });
        model.AirPortStatuses[main.Id] = mainStatus;
        Eq(wifi, model.ConnectionOf(phone), "phone on main");
        True(model.ConnectionOf(tv) == null, "TC not read yet");
        model.AirPortStatuses[tc.Id] = tcStatus;
        Eq(DeviceConnection.Wired, model.ConnectionOf(tv), "tv wired");
        True(model.ConnectionOf(asleep) == null, "no reply to the scan");
        Eq("Wi-Fi · TC · 5 GHz · -55 dBm · 866 Mbps", model.ConnectionOf(noMac)?.Label, "MAC from the DHCP lease");
        model.LanDevices = new List<LANDevice> { phone, tv, noMac };
        Seq(new[] { "192.168.1.20" }, model.WiFiDevices(main).Select(d => d.IP), "main's Wi-Fi devices");
        Seq(new[] { "192.168.1.50" }, model.WiFiDevices(tc).Select(d => d.IP), "TC's Wi-Fi devices (by lease)");
    }

    static List<LatencySample> LatencySamples(DateTime restart, double fromHours, double toHours, Func<double, double?> extra)
    {
        var list = new List<LatencySample>();
        for (double minute = fromHours * 60; minute < toHours * 60; minute++)
        {
            var e = extra(minute / 60);
            list.Add(new LatencySample { Date = restart.AddMinutes(minute), GatewayMs = e.HasValue ? 4 + e.Value : (double?)null, AirPortMs = 4, Uptime = minute * 60, Firmware = "6.40.4" });
        }
        return list;
    }

    static void GatewayLatencyTest()
    {
        var restart = new DateTime(2027, 1, 15, 8, 0, 0, DateTimeKind.Local);
        var s = new LatencySample { Date = restart, GatewayMs = 5.2, AirPortMs = 4.0, Uptime = 60 };
        Near(1.2, s.ExtraMs, "extra");
        True(!s.IsSpike, "not a spike");
        True(new LatencySample { Date = restart, AirPortMs = 4 }.IsSpike, "missed ping is a spike");
        True(new LatencySample { Date = restart, GatewayMs = 250, AirPortMs = 4 }.IsSpike, "slow ping is a spike");
        True(!new LatencySample { Date = restart }.IsSpike, "this device offline isn't a spike");

        var all = LatencySamples(restart, 0, 40, h => 0.3 + h * 0.05);
        var t = new LatencyTrend(all, all[all.Count - 1].Date);
        Eq(restart, t.LastRestart, "last restart");
        True(Math.Abs(t.BaselineMs.Value - 0.35) < 0.05, "baseline");
        True(Math.Abs(t.RecentMs.Value - 2.27) < 0.05, "recent");
        True(t.BuildingUp, "building up");
        Eq("Gateway adds 2.3 ms (0.3 ms after its last restart)", t.Summary, "summary");

        var steady = LatencySamples(restart, 0, 10, _ => 0.5);
        steady[300].GatewayMs = null;
        steady[400].GatewayMs = 900;
        var st = new LatencyTrend(steady, steady[steady.Count - 1].Date);
        True(!st.BuildingUp, "steady");
        Eq(2, st.Spikes24h, "spikes");

        var second = restart.AddHours(30);
        var two = LatencySamples(restart, 0, 30, _ => 0.5);
        two[10].Uptime += 1.4;
        two.AddRange(LatencySamples(second, 0, 3, _ => 0.4));
        var tt = new LatencyTrend(two, two[two.Count - 1].Date);
        Seq(new[] { restart, second }, tt.Restarts, "restarts grouped");
        Near(0.4, tt.BaselineMs, "baseline after the second restart");

        // Same file format as the Mac: seconds since 1970, nulls left out.
        var json = Json.Stringify(new List<LatencySample> { new LatencySample { Date = restart, AirPortMs = 4, Uptime = 60 } });
        True(json.Contains("\"date\":") && !json.Contains("gatewayMs"), "json shape: " + json);
        var back = Json.Parse<List<LatencySample>>(json);
        Eq(restart, back[0].Date, "json round trip");

        var log = new GatewayLatencyLog(null);
        log.Record(new LatencySample { Date = restart, GatewayMs = 1, AirPortMs = 1 });
        log.Record(new LatencySample { Date = restart + GatewayLatencyLog.MaxAge + TimeSpan.FromMinutes(1), GatewayMs = 1, AirPortMs = 1 });
        Eq(1, log.Samples.Count, "keeps two weeks");
    }

    static void NightlyRestartDue()
    {
        var day = new DateTime(2026, 12, 10);
        DateTime At(int h, int m) => day.AddMinutes(h * 60 + m);
        const int four = 4 * 60;
        const double up = 30 * 3600;
        Eq(null, NightlyRestart.Due(At(3, 59), four, null, up), "before");
        Eq(At(4, 0), NightlyRestart.Due(At(4, 0), four, null, up), "on time");
        Eq(At(4, 0), NightlyRestart.Due(At(4, 40), four, null, up), "woke at 4:40");
        Eq(null, NightlyRestart.Due(At(5, 1), four, null, up), "too late");
        Eq(null, NightlyRestart.Due(At(4, 10), four, At(4, 0), up), "already ran");
        True(NightlyRestart.Due(At(4, 10), four, At(4, 0).AddDays(-1), up) != null, "ran last night");
        Eq(null, NightlyRestart.Due(At(4, 10), four, null, 600), "restarted recently");
        Eq(At(4, 0), NightlyRestart.Next(At(1, 0), four, null), "next tonight");
        Eq(At(4, 0).AddDays(1), NightlyRestart.Next(At(4, 30), four, At(4, 0)), "next tomorrow after running");
        Eq(At(4, 0).AddDays(1), NightlyRestart.Next(At(12, 0), four, null), "next tomorrow after the window");
    }
}
