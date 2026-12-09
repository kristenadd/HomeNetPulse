using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace HomeNetPulse
{
    public enum RouterErrorKind { InvalidURL, Http, Unreachable, MissingPassword, LoginFailed, UnexpectedPage }

    public sealed class RouterException : Exception
    {
        public RouterErrorKind Kind;
        public RouterException(RouterErrorKind kind, string detail = null) : base(Describe(kind, detail)) { Kind = kind; Detail = detail; }
        public string Detail;

        static string Describe(RouterErrorKind kind, string detail) => kind switch
        {
            RouterErrorKind.InvalidURL => "The router URL is invalid.",
            RouterErrorKind.Http => $"Router returned HTTP {detail}.",
            RouterErrorKind.Unreachable => $"Router unreachable: {detail}",
            RouterErrorKind.MissingPassword => "Enter the router's Device Access Code in Settings.",
            RouterErrorKind.LoginFailed => "Login failed — check the Device Access Code.",
            _ => $"Unexpected router page: {detail}",
        };
    }

    /// Client for AT&T / Arris fiber gateways (BGW210 / BGW320) at e.g. http://192.168.0.254/.
    public sealed class RouterClient
    {
        public readonly Uri BaseURL;
        readonly string _password;
        readonly HttpClient _http;
        readonly SemaphoreSlim _gate = new SemaphoreSlim(2);   // the gateway is slow; at most two requests at once

        public RouterClient(Uri baseURL, string password)
        {
            BaseURL = baseURL;
            _password = password ?? "";
            var handler = new HttpClientHandler
            {
                CookieContainer = new CookieContainer(),
                UseCookies = true,
                AllowAutoRedirect = true,
                UseProxy = false,
            };
            // The gateway is slow: home.ha alone takes ~14 s.
            _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60) };
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0) HomeNetPulse");
        }

        Uri Url(string path) => new Uri(BaseURL, path);

        Task<string> Get(string path) => Send(() => new HttpRequestMessage(HttpMethod.Get, Url(path)));

        Task<string> Post(string path, List<(string, string)> form)
        {
            var body = string.Join("&", form.Select(kv => Encode(kv.Item1) + "=" + Encode(kv.Item2)));
            return Send(() =>
            {
                var req = new HttpRequestMessage(HttpMethod.Post, Url(path))
                {
                    Content = new StringContent(body, Encoding.UTF8, "application/x-www-form-urlencoded"),
                };
                req.Content.Headers.ContentType.CharSet = null;
                req.Headers.Referrer = Url(path);
                return req;
            });
        }

        /// Percent-encodes everything except letters, digits and "-._*" (the password field is asterisks).
        public static string Encode(string s)
        {
            var sb = new StringBuilder();
            foreach (var b in Encoding.UTF8.GetBytes(s))
            {
                char c = (char)b;
                if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || "-._*".IndexOf(c) >= 0) sb.Append(c);
                else sb.Append('%').Append(b.ToString("X2"));
            }
            return sb.ToString();
        }

        async Task<string> Send(Func<HttpRequestMessage> make)
        {
            await _gate.WaitAsync();
            try
            {
                using (var req = make())
                using (var resp = await _http.SendAsync(req))
                {
                    int code = (int)resp.StatusCode;
                    if (code < 200 || code >= 400) throw new RouterException(RouterErrorKind.Http, code.Inv());
                    var bytes = await resp.Content.ReadAsByteArrayAsync();
                    return Encoding.UTF8.GetString(bytes);
                }
            }
            catch (RouterException) { throw; }
            catch (TaskCanceledException) { throw new RouterException(RouterErrorKind.Unreachable, "The request timed out."); }
            catch (HttpRequestException e)
            {
                // Include the underlying error so intermittent failures (timeouts vs refused vs offline) can be told apart.
                var inner = e.InnerException is WebException we ? $"{we.Message} [{we.Status}]" : e.InnerException?.Message ?? e.Message;
                throw new RouterException(RouterErrorKind.Unreachable, inner);
            }
            catch (Exception e) { throw new RouterException(RouterErrorKind.Unreachable, e.Message); }
            finally { _gate.Release(); }
        }

        /// Fetch a page, priming the session cookie first (the gateway rejects cookieless requests).
        async Task<string> Page(string path)
        {
            var html = await Get(path);
            if (HTML.IsLoginPage(html) && HTML.Nonce(html) == null) html = await Get(path);   // first hit only sets SessionID
            return html;
        }

        public async Task<BroadbandSummary> Broadband()
        {
            var html = await Page("cgi-bin/broadbandstatistics.ha");
            if (HTML.IsLoginPage(html))
            {
                await Login(html);
                return new BroadbandSummary(BroadbandParser.Parse(await Page("cgi-bin/broadbandstatistics.ha")));
            }
            return new BroadbandSummary(BroadbandParser.Parse(html));
        }

        /// Ask the gateway itself to ping `host` via cgi-bin/diag.ha and parse the result.
        public async Task<(PingResult, string)> DevicePing(string host, double timeout = 90)
        {
            var html = await Page("cgi-bin/diag.ha");
            if (HTML.IsLoginPage(html))
            {
                await Login(html);
                html = await Page("cgi-bin/diag.ha");
            }
            var nonce = HTML.Nonce(html) ?? throw new RouterException(RouterErrorKind.UnexpectedPage, "diag.ha has no form");
            var output = HTML.Textarea("ProgressWindow", await Post("cgi-bin/diag.ha", new List<(string, string)> {
                ("nonce", nonce), ("WebAddress", host), ("protopref", "IPv4"), ("Ping", "Ping"),
            })) ?? "";
            var deadline = DateTime.Now.AddSeconds(timeout);
            // The gateway streams results into the ProgressWindow; it shows the final output once
            // ("test done") and then clears it, so keep the last non-empty snapshot.
            while (!output.Contains("test done") && DateTime.Now < deadline)
            {
                await Task.Delay(1500);
                var snapshot = (HTML.Textarea("ProgressWindow", await Get("cgi-bin/diag.ha")) ?? "").Trim();
                if (snapshot.Length > 0) output = snapshot;
                else if (output.Trim().Length > 0) break;
            }
            var text = output.Trim();
            return (DiagPingParser.Parse(text, host), text);
        }

        /// Fetch a page that may require the Device Access Code.
        async Task<string> AuthenticatedPage(string path)
        {
            var html = await Page(path);
            if (HTML.IsLoginPage(html))
            {
                await Login(html);
                html = await Page(path);
                if (HTML.IsLoginPage(html)) throw new RouterException(RouterErrorKind.LoginFailed);
            }
            return html;
        }

        /// Model, firmware and time since the last restart (cgi-bin/sysinfo.ha; no login needed).
        public async Task<GatewaySystemInfo> SystemInfo() => GatewaySystemInfoParser.Parse(await Page("cgi-bin/sysinfo.ha"));

        /// The NAT session table (cgi-bin/nattable.ha; needs the access code). Null if the page has no table.
        public async Task<NATTableSummary> NatTable() => NATTableParser.Parse(await AuthenticatedPage("cgi-bin/nattable.ha"));

        /// Optical module readings from cgi-bin/fiberstat.ha (temperature, Tx/Rx power, thresholds).
        public async Task<FiberStatus> FiberStatus() => FiberStatusParser.Parse(await AuthenticatedPage("cgi-bin/fiberstat.ha"));

        /// Speed test history from cgi-bin/speed.ha (newest first).
        public async Task<List<SpeedTestEntry>> SpeedTestHistory() => SpeedTestParser.Parse(await AuthenticatedPage("cgi-bin/speed.ha"));

        /// Run the gateway's own speed test and wait for its results (typically ~30 s).
        public async Task<List<SpeedTestEntry>> RunSpeedTest(double timeout = 180)
        {
            var html = await AuthenticatedPage("cgi-bin/speed.ha");
            var before = SpeedTestParser.Parse(html).FirstOrDefault()?.Id;
            var nonce = HTML.Nonce(html) ?? throw new RouterException(RouterErrorKind.UnexpectedPage, "speed test form missing");
            var buttons = HTML.SubmitButtons(html);
            var button = buttons.FirstOrDefault(b => b.Name == "run" || b.Value.ContainsCI("speed"));
            if (button.Name == null) button = ("run", "Run Speed Test");
            await Post("cgi-bin/speed.ha", new List<(string, string)> { ("nonce", nonce), ("hidden", ""), (button.Name, button.Value) });

            var start = DateTime.Now;
            var deadline = start.AddSeconds(timeout);
            int lastNewCount = 0;
            var lastChange = start;
            while (DateTime.Now < deadline)
            {
                await Task.Delay(4000);
                var entries = SpeedTestParser.Parse(await AuthenticatedPage("cgi-bin/speed.ha"));
                // Rows added since we pressed Run (the gateway does upload first, then download).
                var added = entries.TakeWhile(e => e.Id != before).ToList();
                if (added.Count != lastNewCount) { lastNewCount = added.Count; lastChange = DateTime.Now; }
                if (added.Any(e => e.IsDownload) && added.Any(e => !e.IsDownload)) return entries;
                // One direction finished but the other never showed up.
                if (added.Count > 0 && (DateTime.Now - lastChange).TotalSeconds > 45) return entries;
            }
            throw new RouterException(RouterErrorKind.UnexpectedPage, $"speed test did not finish within {(int)timeout} s");
        }

        /// Log in with the Device Access Code: hashpassword = md5(password + nonce), password masked with '*'.
        async Task Login(string loginPage)
        {
            if (_password.Length == 0) throw new RouterException(RouterErrorKind.MissingPassword);
            var html = loginPage;
            if (HTML.Nonce(html) == null) html = await Page("cgi-bin/login.ha");
            var nonce = HTML.Nonce(html) ?? throw new RouterException(RouterErrorKind.UnexpectedPage, "login form missing");
            string hash;
            using (var md5 = MD5.Create())
                hash = string.Concat(md5.ComputeHash(Encoding.UTF8.GetBytes(_password + nonce)).Select(b => b.ToString("x2")));
            var result = await Post("cgi-bin/login.ha", new List<(string, string)> {
                ("nonce", nonce),
                ("password", new string('*', _password.Length)),
                ("hashpassword", hash),
                ("Continue", "Continue"),
            });
            if (HTML.IsLoginPage(result)) throw new RouterException(RouterErrorKind.LoginFailed);
        }

        /// Restart the gateway via cgi-bin/restart.ha (requires the Device Access Code).
        public async Task<string> Restart()
        {
            var html = await AuthenticatedPage("cgi-bin/restart.ha");
            var form = RestartForm.From(html) ?? throw new RouterException(RouterErrorKind.UnexpectedPage, "restart button not found");
            try
            {
                var result = await Post("cgi-bin/restart.ha", form.Fields);
                return HTML.Title(result) ?? "Restart requested";
            }
            catch (RouterException e) when (e.Kind == RouterErrorKind.Unreachable)
            {
                return "Restart requested — the gateway dropped the connection while rebooting.";
            }
        }
    }

    /// The BGW restart page: a POST form with the page nonce and two submit buttons,
    /// `Restart` (name="Restart" value="Restart") and `Cancel`. There is no JavaScript confirmation.
    public sealed class RestartForm
    {
        public string Nonce, Button, Value;

        public static RestartForm From(string html)
        {
            var nonce = HTML.Nonce(html);
            if (nonce == null) return null;
            var buttons = HTML.SubmitButtons(html);
            // Prefer the exact Restart button; never the Cancel button.
            var b = buttons.FirstOrDefault(x => x.Name == "Restart");
            if (b.Name == null)
                b = buttons.FirstOrDefault(x => !x.Name.ContainsCI("cancel") && (x.Name.ContainsCI("restart") || x.Value.ContainsCI("restart")));
            if (b.Name == null) return null;
            return new RestartForm { Nonce = nonce, Button = b.Name, Value = b.Value };
        }

        public List<(string, string)> Fields => new List<(string, string)> { ("nonce", Nonce), (Button, Value) };
    }
}
