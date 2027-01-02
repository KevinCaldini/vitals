using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Vitals
{
    public enum NetCause { None, Local, Router, Provider }

    public sealed class NetEvent
    {
        public DateTime Start, End;
        public bool Drop;          // true = caiu; false = oscilou (lenta/perdendo pacotes)
        public NetCause Cause;
        public bool Open => End == DateTime.MinValue;
        public TimeSpan Duration => (Open ? DateTime.Now : End) - Start;
    }

    /// <summary>
    /// Fica de olho na internet o tempo todo (a cada 5 segundos, bem leve):
    ///  • manda um "ping" para dois servidores grandes (Cloudflare e Google) e mede o tempo de resposta;
    ///  • se nenhum responder, pergunta ao roteador e à placa de rede para saber de onde vem o problema:
    ///    sem Wi-Fi/cabo (no PC), roteador sem resposta, ou roteador ok mas sem internet (operadora);
    ///  • guarda quedas e oscilações (resposta muito lenta ou pacotes perdidos) dos últimos 30 dias.
    /// </summary>
    public static class NetMonitor
    {
        public static bool Offline { get; private set; }
        public static NetCause Cause { get; private set; }
        public static double? LatencyMs { get; private set; }
        public static event Action StateChanged;

        static readonly object _lock = new object();
        static readonly List<NetEvent> _events = new List<NetEvent>();
        // por minuto: média de resposta e falhas (últimas 24 h)
        static readonly SortedDictionary<DateTime, (double sum, int ok, int fail)> _minutes = new SortedDictionary<DateTime, (double, int, int)>();
        static Thread _thread;
        static int _failStreak;
        static NetEvent _openDrop, _openWobble;
        static int _wobbleMinutes, _calmMinutes;

        static readonly string FilePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Vitals", "internet.txt");

        public static void Start()
        {
            if (_thread != null) return;
            Load();
            _thread = new Thread(Loop) { IsBackground = true, Name = "Vitals.NetMonitor", Priority = ThreadPriority.BelowNormal };
            _thread.Start();
        }

        public static List<NetEvent> Events(int days = 7)
        {
            lock (_lock) return _events.Where(e => e.Start >= DateTime.Now.AddDays(-days)).OrderByDescending(e => e.Start).ToList();
        }

        /// <summary>Por hora, nas últimas 24 h: média do tempo de resposta e se teve queda/oscilação.</summary>
        public static List<(DateTime Hour, double? AvgMs, int Fails, int Total)> Last24h()
        {
            var now = DateTime.Now;
            var first = new DateTime(now.Year, now.Month, now.Day, now.Hour, 0, 0).AddHours(-23);
            var res = new List<(DateTime, double?, int, int)>();
            lock (_lock)
                for (int i = 0; i < 24; i++)
                {
                    var h = first.AddHours(i);
                    double sum = 0; int ok = 0, fail = 0;
                    foreach (var kv in _minutes)
                        if (kv.Key >= h && kv.Key < h.AddHours(1)) { sum += kv.Value.sum; ok += kv.Value.ok; fail += kv.Value.fail; }
                    res.Add((h, ok > 0 ? sum / ok : (double?)null, fail, ok + fail));
                }
            return res;
        }

        static void Loop()
        {
            using var ping = new Ping();
            while (true)
            {
                try { Check(ping); } catch (Exception ex) { Log.Write("internet: " + ex.Message); }
                Thread.Sleep(5000);
            }
        }

        static readonly IPAddress[] Targets = { IPAddress.Parse("1.1.1.1"), IPAddress.Parse("8.8.8.8") };

        static void Check(Ping ping)
        {
            double? ms = null;
            foreach (var t in Targets)
            {
                try
                {
                    var r = ping.Send(t, 1500);
                    if (r.Status == IPStatus.Success) { ms = r.RoundtripTime; break; }
                }
                catch { }
            }
            // ping bloqueado por algum firewall: confirma por conexão normal antes de dizer que caiu
            if (ms == null) ms = TcpProbe();

            var now = DateTime.Now;
            var minute = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0);
            lock (_lock)
            {
                _minutes.TryGetValue(minute, out var m);
                _minutes[minute] = ms.HasValue ? (m.sum + ms.Value, m.ok + 1, m.fail) : (m.sum, m.ok, m.fail + 1);
                while (_minutes.Count > 0 && _minutes.Keys.First() < now.AddHours(-24)) _minutes.Remove(_minutes.Keys.First());
            }

            if (ms.HasValue)
            {
                LatencyMs = ms;
                _failStreak = 0;
                if (Offline) SetOffline(false, NetCause.None);
            }
            else
            {
                _failStreak++;
                // 2 falhas seguidas (~10 s) para não acusar queda por um pacote perdido
                if (_failStreak >= 2 && !Offline) SetOffline(true, Diagnose(ping));
                else if (Offline && _failStreak % 6 == 0) { var c = Diagnose(ping); if (c != Cause) { Cause = c; if (_openDrop != null) _openDrop.Cause = c; StateChanged?.Invoke(); } }
            }
            WobbleCheck(minute);
        }

        static double? TcpProbe()
        {
            try
            {
                using var c = new TcpClient();
                var sw = Stopwatch.StartNew();
                var t = c.ConnectAsync("1.1.1.1", 443);
                if (t.Wait(2000) && c.Connected) return sw.Elapsed.TotalMilliseconds;
            }
            catch { }
            return null;
        }

        /// <summary>De onde vem o problema: PC (sem Wi-Fi/cabo), roteador ou operadora.</summary>
        static NetCause Diagnose(Ping ping)
        {
            var gw = Gateway();
            if (gw == null) return NetCause.Local;
            try
            {
                for (int i = 0; i < 2; i++)
                    if (ping.Send(gw, 1000).Status == IPStatus.Success) return NetCause.Provider;
            }
            catch { }
            return NetCause.Router;
        }

        public static IPAddress Gateway()
        {
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    var gw = ni.GetIPProperties().GatewayAddresses.Select(g => g.Address)
                        .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any));
                    if (gw != null) return gw;
                }
            }
            catch { }
            return null;
        }

        static void SetOffline(bool off, NetCause cause)
        {
            Offline = off;
            Cause = cause;
            lock (_lock)
            {
                if (off) { _openDrop = new NetEvent { Start = DateTime.Now.AddSeconds(-10), Drop = true, Cause = cause }; _events.Add(_openDrop); }
                else if (_openDrop != null) { _openDrop.End = DateTime.Now; _openDrop = null; }
            }
            Save();
            Log.Write(off ? $"internet: caiu ({cause})" : "internet: voltou");
            StateChanged?.Invoke();
        }

        // Oscilação: num minuto, 2+ falhas ou resposta média 3x pior que o normal (e acima de 150 ms).
        static DateTime _lastWobbleMinute;
        static void WobbleCheck(DateTime minute)
        {
            if (minute == _lastWobbleMinute) return;
            var prev = minute.AddMinutes(-1);
            _lastWobbleMinute = minute;
            (double sum, int ok, int fail) m;
            double baseline;
            lock (_lock)
            {
                if (!_minutes.TryGetValue(prev, out m)) return;
                var avgs = _minutes.Where(kv => kv.Key < prev && kv.Value.ok > 0).Select(kv => kv.Value.sum / kv.Value.ok).OrderBy(x => x).ToList();
                baseline = avgs.Count >= 10 ? avgs[avgs.Count / 2] : 40;
            }
            if (Offline || m.ok + m.fail == 0) return;
            double avg = m.ok > 0 ? m.sum / m.ok : 0;
            bool bad = m.fail >= 2 || (avg > 150 && avg > baseline * 3);
            if (bad)
            {
                _calmMinutes = 0;
                if (_openWobble == null && ++_wobbleMinutes >= 1)
                    lock (_lock) { _openWobble = new NetEvent { Start = prev, Drop = false, Cause = NetCause.None }; _events.Add(_openWobble); }
            }
            else if (_openWobble != null && ++_calmMinutes >= 2)
            {
                lock (_lock) { _openWobble.End = prev; _openWobble = null; }
                _wobbleMinutes = 0;
                Save();
            }
            else if (_openWobble == null) _wobbleMinutes = 0;
        }

        static void Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return;
                foreach (var line in File.ReadAllLines(FilePath))
                {
                    var p = line.Split('\t');
                    if (p.Length < 4) continue;
                    var e = new NetEvent
                    {
                        Start = DateTime.Parse(p[0], CultureInfo.InvariantCulture),
                        End = p[1] == "" ? DateTime.Now : DateTime.Parse(p[1], CultureInfo.InvariantCulture),
                        Drop = p[2] == "1",
                        Cause = Enum.TryParse<NetCause>(p[3], out var c) ? c : NetCause.None,
                    };
                    if (e.Start > DateTime.Now.AddDays(-30)) _events.Add(e);
                }
            }
            catch { }
        }

        static void Save()
        {
            try
            {
                List<string> lines;
                lock (_lock)
                    lines = _events.Where(e => e.Start > DateTime.Now.AddDays(-30))
                        .Select(e => $"{e.Start.ToString("s", CultureInfo.InvariantCulture)}\t{(e.Open ? "" : e.End.ToString("s", CultureInfo.InvariantCulture))}\t{(e.Drop ? 1 : 0)}\t{e.Cause}").ToList();
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.WriteAllLines(FilePath, lines);
            }
            catch { }
        }

        public static string CauseText(NetCause c) => c switch
        {
            NetCause.Local => "O PC está sem Wi-Fi ou sem cabo de rede.",
            NetCause.Router => "O roteador não está respondendo. Tente desligar ele da tomada por 30 segundos.",
            NetCause.Provider => "O roteador está funcionando, mas a internet não chega nele. O problema parece ser da operadora.",
            _ => "",
        };

        public static string CauseShort(NetCause c) => c switch
        {
            NetCause.Local => "Wi-Fi ou cabo",
            NetCause.Router => "Roteador",
            NetCause.Provider => "Operadora",
            _ => "",
        };

        // ================= provedor, conexão e teste de velocidade =================

        static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        static (string isp, string city, DateTime at)? _isp;

        /// <summary>Nome do provedor e cidade, pelo endereço público (cache de 6 horas).</summary>
        public static string PublicIp { get; private set; }   // vem junto com o provedor (ipinfo.io)

        public static async Task<(string Isp, string City)> ProviderAsync()
        {
            if (_isp.HasValue && (DateTime.Now - _isp.Value.at).TotalHours < 6) return (_isp.Value.isp, _isp.Value.city);
            try
            {
                var json = await Http.GetStringAsync("https://ipinfo.io/json");
                using var doc = JsonDocument.Parse(json);
                var r = doc.RootElement;
                string org = r.TryGetProperty("org", out var o) ? o.GetString() : null;
                if (r.TryGetProperty("ip", out var ipv)) PublicIp = ipv.GetString();
                if (org != null) org = Regex.Replace(org, @"^AS\d+\s+", "");
                org = CleanIsp(org);
                string city = r.TryGetProperty("city", out var ci) ? ci.GetString() : null;
                string region = r.TryGetProperty("region", out var re) ? re.GetString() : null;
                string place = city != null && region != null ? $"{city}, {region}" : city;
                _isp = (org, place, DateTime.Now);
                return (org, place);
            }
            catch { return (null, null); }
        }

        static string CleanIsp(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return s;
            var low = s.ToLowerInvariant();
            foreach (var (k, v) in new[] { ("claro", "Claro"), ("telefonica", "Vivo"), ("vivo", "Vivo"), ("tim ", "TIM"), ("tim s", "TIM"), ("oi s", "Oi"), ("telemar", "Oi"),
                ("brisanet", "Brisanet"), ("algar", "Algar Telecom"), ("desktop", "Desktop"), ("sky", "Sky"), ("starlink", "Starlink"), ("space exploration", "Starlink"), ("unifique", "Unifique"), ("ligga", "Ligga"), ("copel", "Ligga") })
                if (low.Contains(k)) return v;
            // tira "Ltda", "S.A." e afins
            s = Regex.Replace(s, @"\b(LTDA|Ltda|S\.?A\.?|EIRELI|ME|EPP)\b\.?", "").Trim(' ', ',', '-', '.');
            return s;
        }

        public sealed class LinkInfo
        {
            public bool Wifi;
            public string Name;       // nome do Wi-Fi
            public int? Signal;       // %
            public double? LinkMbps;  // velocidade da conexão com o roteador
            public string Band;       // 2,4 GHz / 5 GHz / 6 GHz
        }

        /// <summary>Como o PC está ligado ao roteador: Wi-Fi (nome, sinal) ou cabo (velocidade do cabo).</summary>
        public static LinkInfo Link()
        {
            NetworkInterface best = null;
            try
            {
                best = NetworkInterface.GetAllNetworkInterfaces()
                    .Where(ni => ni.OperationalStatus == OperationalStatus.Up && ni.NetworkInterfaceType != NetworkInterfaceType.Loopback
                        && ni.GetIPProperties().GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork))
                    .OrderByDescending(ni => ni.GetIPStatistics().BytesReceived).FirstOrDefault();
            }
            catch { }
            if (best == null) return null;
            var info = new LinkInfo { Wifi = best.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 };
            if (!info.Wifi) { info.LinkMbps = best.Speed > 0 ? best.Speed / 1e6 : (double?)null; return info; }
            try
            {
                var psi = new ProcessStartInfo("netsh", "wlan show interfaces") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
                using var p = Process.Start(psi);
                string outp = p.StandardOutput.ReadToEnd();
                p.WaitForExit(3000);
                foreach (var raw in outp.Split('\n'))
                {
                    var line = raw.Trim();
                    int c = line.IndexOf(':');
                    if (c < 0) continue;
                    string key = line.Substring(0, c).Trim().ToLowerInvariant(), val = line.Substring(c + 1).Trim();
                    if (key == "ssid") info.Name = val;
                    else if (key == "sinal" || key == "signal") { var m = Regex.Match(val, @"\d+"); if (m.Success) info.Signal = int.Parse(m.Value); }
                    else if ((key.Contains("recep") || key.Contains("receive")) && key.Contains("mbps")) { if (double.TryParse(val.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) info.LinkMbps = v; }
                    else if (key == "banda" || key == "band") info.Band = val.Replace(".", ",");
                    else if ((key == "canal" || key == "channel") && info.Band == null && int.TryParse(val, out int ch)) info.Band = ch > 14 ? "5 GHz" : "2,4 GHz";
                }
            }
            catch { }
            if (info.LinkMbps == null && best.Speed > 0) info.LinkMbps = best.Speed / 1e6;
            return info;
        }

        public sealed class SpeedResult { public double DownMbps, UpMbps; public double? PingMs; public DateTime At; }
        public static SpeedResult LastTest { get; private set; }
        public static bool Testing { get; private set; }

        /// <summary>
        /// Teste de velocidade (servidores da Cloudflare): baixa e envia por alguns segundos com
        /// 4 conexões ao mesmo tempo, como os sites de teste fazem. Usa uns 100 a 300 MB.
        /// </summary>
        public static async Task<SpeedResult> SpeedTestAsync(Action<string> progress)
        {
            if (Testing) return null;
            Testing = true;
            try
            {
                var res = new SpeedResult { At = DateTime.Now, PingMs = LatencyMs };
                progress?.Invoke("Medindo o download...");
                res.DownMbps = await Measure(true, TimeSpan.FromSeconds(8));
                progress?.Invoke("Medindo o upload...");
                res.UpMbps = await Measure(false, TimeSpan.FromSeconds(6));
                LastTest = res;
                return res;
            }
            catch (Exception ex) { Log.Write("teste de velocidade: " + ex.Message); return null; }
            finally { Testing = false; }
        }

        static async Task<double> Measure(bool down, TimeSpan duration)
        {
            long total = 0;
            var sw = Stopwatch.StartNew();
            using var cts = new CancellationTokenSource(duration);
            var upload = new byte[2 * 1024 * 1024];
            async Task Worker()
            {
                var buf = new byte[64 * 1024];
                while (!cts.IsCancellationRequested)
                {
                    try
                    {
                        if (down)
                        {
                            using var resp = await Http.GetAsync("https://speed.cloudflare.com/__down?bytes=50000000", HttpCompletionOption.ResponseHeadersRead, cts.Token);
                            using var s = await resp.Content.ReadAsStreamAsync(cts.Token);
                            int n;
                            while ((n = await s.ReadAsync(buf, 0, buf.Length, cts.Token)) > 0) Interlocked.Add(ref total, n);
                        }
                        else
                        {
                            var content = new ProgressContent(upload, n => Interlocked.Add(ref total, n));
                            using var resp = await Http.PostAsync("https://speed.cloudflare.com/__up", content, cts.Token);
                        }
                    }
                    catch { if (!cts.IsCancellationRequested) await Task.Delay(200); }
                }
            }
            // os primeiros instantes (abrindo conexões) ficam de fora da conta
            var workers = Enumerable.Range(0, 4).Select(_ => Task.Run(Worker)).ToArray();
            await Task.Delay(1000);
            long startBytes = Interlocked.Read(ref total);
            double startT = sw.Elapsed.TotalSeconds;
            await Task.WhenAll(workers);
            double secs = sw.Elapsed.TotalSeconds - startT;
            long bytes = Interlocked.Read(ref total) - startBytes;
            return secs > 0 ? bytes * 8 / secs / 1e6 : 0;
        }

        sealed class ProgressContent : HttpContent
        {
            readonly byte[] _data; readonly Action<int> _sent;
            public ProgressContent(byte[] data, Action<int> sent) { _data = data; _sent = sent; Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream"); }
            protected override async Task SerializeToStreamAsync(Stream stream, TransportContext context)
            {
                for (int off = 0; off < _data.Length; off += 64 * 1024)
                {
                    int n = Math.Min(64 * 1024, _data.Length - off);
                    await stream.WriteAsync(_data, off, n);
                    _sent(n);
                }
            }
            protected override bool TryComputeLength(out long length) { length = _data.Length; return true; }
        }
    }
}
