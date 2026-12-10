using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace WhaleLyrics
{
    /// <summary>
    /// 从 NexBox 的本地 Remote Access API 读取它自带播放器的精确状态。
    /// 只读 music.state；不复制 NexBox 的 GPL 代码，也不接触酷狗账号。
    ///
    /// 配置文件（exe 同目录）nexbox.json：
    ///   { "url": "http://127.0.0.1:12345", "pair_code": "123456" }
    /// 首次运行会用 pair_code 配对，成功后写入 token。
    /// </summary>
    public static class NexBoxClient
    {
        private sealed class Config
        {
            public string Url = "";
            public string Token = "";
            public string PairCode = "";
            public string DeviceUid = "";
        }

        private static readonly object Sync = new object();
        private static Config _config;
        private static DateTime _configReadAt = DateTime.MinValue;
        private static DateTime _lastPairAttempt = DateTime.MinValue;
        private static DateTime _disabledUntil = DateTime.MinValue;
        private static bool _pairingLost;
        private static readonly object PresenceLock = new object();
        private static CancellationTokenSource _presenceCts;
        private static Task _presenceTask;

        /// <summary>当前 token 被 NexBox 拒绝（设备被删/撤销）时为 true。</summary>
        public static bool PairingLost { get { return _pairingLost; } }

        private static bool IsUnauthorized(Exception ex)
        {
            var web = ex as WebException;
            if (web == null || web.Response == null) return false;
            var resp = web.Response as HttpWebResponse;
            return resp != null && resp.StatusCode == HttpStatusCode.Unauthorized;
        }

        private static string ConfigPath
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "nexbox.json"); }
        }

        public static string ConfiguredUrl
        {
            get
            {
                try
                {
                    var cfg = LoadConfig();
                    return cfg == null ? "" : (cfg.Url ?? "");
                }
                catch { return ""; }
            }
        }

        public static bool HasToken
        {
            get
            {
                try
                {
                    var cfg = LoadConfig();
                    return cfg != null && !string.IsNullOrWhiteSpace(cfg.Token);
                }
                catch { return false; }
            }
        }

        /// <summary>发现端口变化后更新 URL，保留原 token 和设备身份。</summary>
        public static void UpdateUrl(string url)
        {
            try
            {
                var cfg = LoadConfig();
                if (cfg == null || string.IsNullOrWhiteSpace(url)) return;
                if (string.Equals(cfg.Url, url, StringComparison.OrdinalIgnoreCase)) return;
                cfg.Url = url.TrimEnd('/');
                SaveConfig(cfg);
                _config = cfg;
                _configReadAt = DateTime.Now;
                _disabledUntil = DateTime.MinValue;
            }
            catch { }
        }

        /// <summary>
        /// 保持一个只读 WebSocket 连接，让 NexBox 的已配对设备显示「在线」。
        /// 不消费状态/歌词，播放仍由 music.state HTTP 轮询负责。
        /// </summary>
        public static void StartPresence()
        {
            lock (PresenceLock)
            {
                if (_presenceTask != null && !_presenceTask.IsCompleted) return;
                _presenceCts = new CancellationTokenSource();
                var ct = _presenceCts.Token;
                _presenceTask = Task.Run(() => PresenceLoop(ct));
            }
        }

        public static void StopPresence()
        {
            lock (PresenceLock)
            {
                try { if (_presenceCts != null) _presenceCts.Cancel(); } catch { }
                _presenceCts = null;
                _presenceTask = null;
            }
        }

        private static async Task PresenceLoop(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    var cfg = LoadConfig();
                    if (cfg == null || string.IsNullOrWhiteSpace(cfg.Url) ||
                        string.IsNullOrWhiteSpace(cfg.Token) || !IsAllowedHost(cfg.Url))
                    {
                        await Task.Delay(5000, ct).ConfigureAwait(false);
                        continue;
                    }

                    string wsUrl = cfg.Url.TrimEnd('/')
                        .Replace("https://", "wss://")
                        .Replace("http://", "ws://")
                        + "/api/ws?token=" + Uri.EscapeDataString(cfg.Token);

                    using (var ws = new ClientWebSocket())
                    {
                        ws.Options.Proxy = null;
                        await ws.ConnectAsync(new Uri(wsUrl), ct).ConfigureAwait(false);
                        var buffer = new byte[4096];
                        while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
                        {
                            var result = await ws.ReceiveAsync(
                                new ArraySegment<byte>(buffer), ct).ConfigureAwait(false);
                            if (result.MessageType == WebSocketMessageType.Close) break;
                        }
                    }
                }
                catch
                {
                    // 配对失效/端口变化/NexBox 重启：稍后重连；HTTP 侧会负责提示。
                }

                try { await Task.Delay(4000, ct).ConfigureAwait(false); }
                catch { break; }
            }
        }

        /// <summary>检查现有 token 是否还能用；401 时标记 PairingLost。</summary>
        public static bool CheckPairing(out string error)
        {
            error = "";
            try
            {
                var cfg = LoadConfig();
                if (cfg == null || string.IsNullOrWhiteSpace(cfg.Url) ||
                    string.IsNullOrWhiteSpace(cfg.Token))
                {
                    error = "尚未配对";
                    return false;
                }
                if (!IsAllowedHost(cfg.Url))
                {
                    error = "地址不是本机/局域网";
                    return false;
                }
                var root = PostJson(cfg.Url + "/api/query",
                    new Dictionary<string, object> { { "key", "music.state" } },
                    cfg.Token, 5000);
                bool ok = GetBool(root, "ok");
                if (ok) _pairingLost = false;
                else { _pairingLost = true; error = "NexBox 拒绝了当前设备"; }
                return ok;
            }
            catch (Exception ex)
            {
                if (IsUnauthorized(ex))
                {
                    _pairingLost = true;
                    error = "配对已失效，请重新配对";
                }
                else
                {
                    error = ex.Message;
                }
                return false;
            }
        }

        /// <summary>清掉旧 token，保留 URL/设备身份，供重新配对使用。</summary>
        public static void ClearToken()
        {
            try
            {
                var cfg = LoadConfig();
                if (cfg == null) return;
                cfg.Token = "";
                SaveConfig(cfg);
                _config = cfg;
                _configReadAt = DateTime.Now;
                _pairingLost = false;
                _disabledUntil = DateTime.MinValue;
            }
            catch { }
        }

        /// <summary>
        /// 通过 NexBox 固定的 UDP 45689 发现本机控制端口。
        /// UDP 应答器没起来时，退回按 NexBox 进程的 TCP 监听端口找。
        /// 返回 http://127.0.0.1:端口；发现失败返回空串。
        /// </summary>
        public static string DiscoverUrl()
        {
            string url = DiscoverByUdp();
            if (!string.IsNullOrEmpty(url)) return url;
            return DiscoverByProcess();
        }

        private static string DiscoverByUdp()
        {
            try
            {
                using (var udp = new UdpClient())
                {
                    udp.Client.ReceiveTimeout = 900;
                    udp.EnableBroadcast = true;
                    byte[] probe = Encoding.UTF8.GetBytes("nexbox.discover");
                    var targets = new[]
                    {
                        new IPEndPoint(IPAddress.Loopback, 45689),
                        new IPEndPoint(IPAddress.Broadcast, 45689)
                    };
                    foreach (var target in targets)
                    {
                        try { udp.Send(probe, probe.Length, target); } catch { }
                    }

                    var remote = new IPEndPoint(IPAddress.Any, 0);
                    byte[] data = udp.Receive(ref remote);
                    var ser = new JavaScriptSerializer();
                    var root = ser.Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(data));
                    if (root == null) return "";
                    if (!string.Equals(GetString(root, "service"), "nexbox",
                            StringComparison.OrdinalIgnoreCase)) return "";
                    int port;
                    if (!int.TryParse(GetString(root, "tcpPort"), out port) || port <= 0 || port > 65535)
                        return "";
                    return "http://127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture);
                }
            }
            catch
            {
                return "";
            }
        }

        /// <summary>
        /// 从 netstat -ano 里找 NexBox 进程的 LISTENING 端口，再验证 /api/info。
        /// 只用于 UDP 发现失败时，避免 NexBox 重启换端口后鲸词失联。
        /// </summary>
        private static string DiscoverByProcess()
        {
            try
            {
                var pids = new HashSet<int>();
                foreach (var p in Process.GetProcesses())
                {
                    try
                    {
                        if (p.ProcessName.IndexOf("nexbox", StringComparison.OrdinalIgnoreCase) >= 0)
                            pids.Add(p.Id);
                    }
                    catch { }
                }
                if (pids.Count == 0) return "";

                var psi = new ProcessStartInfo("netstat.exe", "-ano -p tcp")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true
                };
                using (var proc = Process.Start(psi))
                {
                    if (proc == null) return "";
                    string output = proc.StandardOutput.ReadToEnd();
                    proc.WaitForExit(3000);

                    foreach (string raw in output.Replace("\r\n", "\n").Split('\n'))
                    {
                        string line = raw.Trim();
                        if (!line.StartsWith("TCP", StringComparison.OrdinalIgnoreCase)) continue;
                        var m = Regex.Match(line,
                            @"^TCP\s+\S+:(\d+)\s+\S+\s+\S+\s+(\d+)\s*$",
                            RegexOptions.IgnoreCase);
                        if (!m.Success) continue;
                        int pid, port;
                        if (!int.TryParse(m.Groups[2].Value, out pid) || !pids.Contains(pid)) continue;
                        if (!int.TryParse(m.Groups[1].Value, out port) || port <= 0 || port > 65535) continue;

                        string url = "http://127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture);
                        if (IsNexBoxInfo(url)) return url;
                    }
                }
            }
            catch { }
            return "";
        }

        private static bool IsNexBoxInfo(string url)
        {
            try
            {
                var root = GetJson(url + "/api/info", 1200);
                if (!GetBool(root, "ok")) return false;
                var data = GetDict(root, "data");
                return string.Equals(GetString(data, "service"), "nexbox",
                    StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        /// <summary>用 NexBox 的 6 位配对码配对，并保存 token。</summary>
        public static bool Pair(string url, string code, out string error)
        {
            error = "";
            try
            {
                url = (url ?? "").Trim().TrimEnd('/');
                code = (code ?? "").Trim();
                if (code.Length == 0) { error = "配对码为空"; return false; }
                if (!IsAllowedHost(url)) { error = "只允许本机或局域网地址"; return false; }

                var cfg = new Config
                {
                    Url = url,
                    PairCode = code,
                    DeviceUid = Environment.MachineName + "-whale-lyrics"
                };
                var payload = new Dictionary<string, object>
                {
                    { "code", cfg.PairCode },
                    { "device_name", "鲸词桌面歌词" },
                    { "device_uid", cfg.DeviceUid }
                };
                var root = PostJson(cfg.Url + "/api/pair", payload, null, 5000);
                if (!GetBool(root, "ok"))
                {
                    error = "NexBox 拒绝了配对码";
                    return false;
                }
                var data = GetDict(root, "data");
                string token = GetString(data, "token");
                if (token.Length == 0)
                {
                    error = "NexBox 没有返回 token";
                    return false;
                }
                cfg.Token = token;
                SaveConfig(cfg);
                _config = cfg;
                _configReadAt = DateTime.Now;
                _pairingLost = false;
                _disabledUntil = DateTime.MinValue;
                return true;
            }
            catch (Exception ex)
            {
                error = "连接失败：" + ex.Message;
                return false;
            }
        }

        /// <summary>
        /// 免配对码：向 NexBox 发配对请求，用户在 NexBox 弹窗里点「允许」。
        /// 最长等 90 秒；批准后 token 只在同一 IP 轮询时下发。
        /// </summary>
        public static bool PairByRequest(string url, out string error)
        {
            error = "";
            try
            {
                url = (url ?? "").Trim().TrimEnd('/');
                if (!IsAllowedHost(url)) { error = "只允许本机或局域网地址"; return false; }

                var cfg = new Config
                {
                    Url = url,
                    DeviceUid = Environment.MachineName + "-whale-lyrics"
                };
                var request = PostJson(url + "/api/pair/request", new Dictionary<string, object>
                {
                    { "device_name", "鲸词桌面歌词" },
                    { "device_uid", cfg.DeviceUid }
                }, null, 5000);
                if (!GetBool(request, "ok"))
                {
                    error = "NexBox 没有接受配对请求";
                    return false;
                }
                var requestData = GetDict(request, "data");
                string requestId = GetString(requestData, "requestId");
                if (requestId.Length == 0) { error = "NexBox 没有返回请求 ID"; return false; }

                DateTime deadline = DateTime.Now.AddSeconds(90);
                while (DateTime.Now < deadline)
                {
                    System.Threading.Thread.Sleep(800);
                    var statusRoot = GetJson(url + "/api/pair/request/" + Uri.EscapeDataString(requestId), 5000);
                    if (!GetBool(statusRoot, "ok")) { error = "查询配对结果失败"; return false; }
                    var statusData = GetDict(statusRoot, "data");
                    string status = GetString(statusData, "status");
                    if (string.Equals(status, "approved", StringComparison.OrdinalIgnoreCase))
                    {
                        string token = GetString(statusData, "token");
                        if (token.Length == 0) { error = "NexBox 批准了请求但没有返回 token"; return false; }
                        cfg.Token = token;
                        SaveConfig(cfg);
                        _config = cfg;
                        _configReadAt = DateTime.Now;
                        _pairingLost = false;
                        _disabledUntil = DateTime.MinValue;
                        return true;
                    }
                    if (string.Equals(status, "denied", StringComparison.OrdinalIgnoreCase))
                    {
                        error = "你拒绝了配对请求";
                        return false;
                    }
                    if (string.Equals(status, "expired", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(status, "unknown", StringComparison.OrdinalIgnoreCase))
                    {
                        error = "配对请求已过期";
                        return false;
                    }
                }
                error = "等待允许超时（90 秒）";
                return false;
            }
            catch (Exception ex)
            {
                error = "连接失败：" + ex.Message;
                return false;
            }
        }

        /// <summary>
        /// 读 NexBox 当前歌曲歌词（music.lyrics）。返回按时间排序的行；没有就返回 null。
        /// 只取行歌词，不处理逐字/YRC。
        /// </summary>
        public static List<LrcLine> TryGetLyrics(string title, string artist)
        {
            try
            {
                var cfg = LoadConfig();
                if (cfg == null || string.IsNullOrWhiteSpace(cfg.Url) || string.IsNullOrWhiteSpace(cfg.Token))
                    return null;
                if (!IsAllowedHost(cfg.Url)) return null;

                var root = PostJson(cfg.Url + "/api/query",
                    new Dictionary<string, object> { { "key", "music.lyrics" } },
                    cfg.Token, 10000);
                if (!GetBool(root, "ok")) return null;
                var data = GetDict(root, "data");
                if (data == null) return null;

                // 只接受当前这首；避免 NexBox 还停在上一条状态时串歌词。
                string remoteTitle = GetString(data, "title").Trim();
                string remoteArtist = GetString(data, "artist").Trim();
                if (remoteTitle.Length > 0 && !SameText(remoteTitle, title)) return null;
                if (remoteArtist.Length > 0 && artist.Length > 0 && !SameText(remoteArtist, artist)) return null;

                object rawLines;
                if (!data.TryGetValue("lines", out rawLines)) return null;
                var enumerable = rawLines as System.Collections.IEnumerable;
                if (enumerable == null) return null;

                var result = new List<LrcLine>();
                foreach (var item in enumerable)
                {
                    var line = item as Dictionary<string, object>;
                    if (line == null) continue;
                    double timeMs = GetDouble(line, "timeMs");
                    if (timeMs <= 0) timeMs = GetDouble(line, "time_ms");
                    string text = GetString(line, "text").Trim();
                    if (text.Length == 0) continue;
                    result.Add(new LrcLine
                    {
                        Time = Math.Max(0, timeMs / 1000.0),
                        Text = text,
                        Translation = GetString(line, "translation").Trim()
                    });
                }
                result.Sort((a, b) => a.Time.CompareTo(b.Time));
                return result.Count > 0 ? result : null;
            }
            catch (Exception ex)
            {
                if (IsUnauthorized(ex)) _pairingLost = true;
                return null;
            }
        }

        private static bool SameText(string a, string b)
        {
            string na = NormalizeForMatch(a);
            string nb = NormalizeForMatch(b);
            if (na.Length == 0 || nb.Length == 0) return false;
            return na == nb || na.Contains(nb) || nb.Contains(na);
        }

        private static string NormalizeForMatch(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            var sb = new StringBuilder();
            foreach (char c in value.ToLowerInvariant())
                if (char.IsLetterOrDigit(c)) sb.Append(c);
            return sb.ToString();
        }

        public static MediaInfo TryRead()
        {
            try
            {
                if (DateTime.Now < _disabledUntil) return null;
                var cfg = LoadConfig();
                if (cfg == null || string.IsNullOrWhiteSpace(cfg.Url)) return null;
                if (!IsAllowedHost(cfg.Url)) return null;
                if (string.IsNullOrWhiteSpace(cfg.Token))
                {
                    if (!TryPair(cfg)) return null;
                }

                var state = QueryState(cfg);
                if (state == null) return null;

                string source = GetString(state, "source");
                if (!string.Equals(source, "app", StringComparison.OrdinalIgnoreCase)) return null;

                string title = GetString(state, "title").Trim();
                if (title.Length == 0) return null;

                double positionMs = GetDouble(state, "positionMs");
                double durationMs = GetDouble(state, "durationMs");
                _pairingLost = false;
                _disabledUntil = DateTime.MinValue;
                return new MediaInfo
                {
                    HasSession = true,
                    App = "NexBox",
                    Title = title,
                    Artist = GetString(state, "artist"),
                    Playing = GetBool(state, "playing"),
                    HasPosition = positionMs >= 0,
                    Position = Math.Max(0, positionMs / 1000.0),
                    HasDuration = durationMs > 0,
                    Duration = Math.Max(0, durationMs / 1000.0),
                    RepeatMode = ""
                };
            }
            catch (Exception ex)
            {
                if (IsUnauthorized(ex)) _pairingLost = true;
                // NexBox 未开或端口变了：短暂退避，避免每 150ms 卡一次 HTTP 超时。
                _disabledUntil = DateTime.Now.AddSeconds(3);
                return null;
            }
        }

        private static Config LoadConfig()
        {
            lock (Sync)
            {
                if (_config != null && (DateTime.Now - _configReadAt).TotalSeconds < 5)
                    return _config;

                _configReadAt = DateTime.Now;
                _config = null;
                try
                {
                    if (!File.Exists(ConfigPath)) return null;
                    var ser = new JavaScriptSerializer();
                    var root = ser.Deserialize<Dictionary<string, object>>(File.ReadAllText(ConfigPath, Encoding.UTF8));
                    if (root == null) return null;
                    var cfg = new Config
                    {
                        Url = GetString(root, "url").Trim().TrimEnd('/'),
                        Token = GetString(root, "token").Trim(),
                        PairCode = GetString(root, "pair_code").Trim(),
                        DeviceUid = GetString(root, "device_uid").Trim()
                    };
                    if (cfg.DeviceUid.Length == 0)
                        cfg.DeviceUid = Environment.MachineName + "-whale-lyrics";
                    _config = cfg;
                    return cfg;
                }
                catch
                {
                    return null;
                }
            }
        }

        private static bool IsAllowedHost(string url)
        {
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri)) return false;
            if (uri.Scheme != "http") return false;
            if (uri.IsLoopback) return true;
            string host = uri.Host;
            if (host.StartsWith("10.") || host.StartsWith("192.168.") || host.StartsWith("127.")) return true;
            if (host.StartsWith("172."))
            {
                int second;
                var parts = host.Split('.');
                if (parts.Length == 4 && int.TryParse(parts[1], out second) && second >= 16 && second <= 31) return true;
            }
            return false;
        }

        private static bool TryPair(Config cfg)
        {
            lock (Sync)
            {
                if ((DateTime.Now - _lastPairAttempt).TotalSeconds < 10) return false;
                _lastPairAttempt = DateTime.Now;
                try
                {
                    var payload = new Dictionary<string, object>
                    {
                        { "code", cfg.PairCode },
                        { "device_name", "鲸词桌面歌词" },
                        { "device_uid", cfg.DeviceUid }
                    };
                    var root = PostJson(cfg.Url + "/api/pair", payload, null, 5000);
                    if (!GetBool(root, "ok")) return false;
                    var data = GetDict(root, "data");
                    string token = GetString(data, "token");
                    if (token.Length == 0) return false;

                    cfg.Token = token;
                    SaveConfig(cfg);
                    _pairingLost = false;
                    return true;
                }
                catch
                {
                    return false;
                }
            }
        }

        private static Dictionary<string, object> QueryState(Config cfg)
        {
            var payload = new Dictionary<string, object> { { "key", "music.state" } };
            var root = PostJson(cfg.Url + "/api/query", payload, cfg.Token, 700);
            if (!GetBool(root, "ok")) return null;
            return GetDict(root, "data");
        }

        private static void SaveConfig(Config cfg)
        {
            try
            {
                var obj = new Dictionary<string, object>
                {
                    { "url", cfg.Url },
                    { "token", cfg.Token },
                    { "device_uid", cfg.DeviceUid }
                };
                File.WriteAllText(ConfigPath,
                    new JavaScriptSerializer().Serialize(obj), new UTF8Encoding(false));
            }
            catch
            {
            }
        }

        private static Dictionary<string, object> PostJson(
            string url, Dictionary<string, object> payload, string token, int timeoutMs)
        {
            var ser = new JavaScriptSerializer();
            byte[] body = Encoding.UTF8.GetBytes(ser.Serialize(payload));
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "POST";
            req.ContentType = "application/json; charset=utf-8";
            req.Accept = "application/json";
            req.Proxy = null;
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            if (!string.IsNullOrWhiteSpace(token))
                req.Headers["Authorization"] = "Bearer " + token;
            req.ContentLength = body.Length;
            using (var stream = req.GetRequestStream())
                stream.Write(body, 0, body.Length);
            using (var response = (HttpWebResponse)req.GetResponse())
            using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                return ser.Deserialize<Dictionary<string, object>>(reader.ReadToEnd());
        }

        private static Dictionary<string, object> GetJson(string url, int timeoutMs)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "GET";
            req.Accept = "application/json";
            req.Proxy = null;
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            using (var response = (HttpWebResponse)req.GetResponse())
            using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                return new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(reader.ReadToEnd());
        }

        private static Dictionary<string, object> GetDict(Dictionary<string, object> dict, string key)
        {
            object value;
            return dict != null && dict.TryGetValue(key, out value)
                ? value as Dictionary<string, object> : null;
        }

        private static string GetString(Dictionary<string, object> dict, string key)
        {
            object value;
            return dict != null && dict.TryGetValue(key, out value) && value != null
                ? Convert.ToString(value, CultureInfo.InvariantCulture) : "";
        }

        private static double GetDouble(Dictionary<string, object> dict, string key)
        {
            object value;
            double result;
            return dict != null && dict.TryGetValue(key, out value) && value != null
                   && double.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture),
                       NumberStyles.Float, CultureInfo.InvariantCulture, out result)
                ? result : 0;
        }

        private static bool GetBool(Dictionary<string, object> dict, string key)
        {
            object value;
            if (dict == null || !dict.TryGetValue(key, out value) || value == null) return false;
            bool result;
            return bool.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), out result) && result;
        }
    }
}
