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
    }
}
