using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Vitals
{
    /// <summary>
    /// Bateria de mouses, teclados e fones com receptor USB sem fio (não Bluetooth).
    /// Cada fabricante tem seu jeito; aqui estão os protocolos documentados pela comunidade.
    /// Só perguntamos a bateria (ou só escutamos): nenhuma configuração do aparelho é alterada.
    ///
    ///  • Logitech (Unifying, Bolt, Lightspeed): HID++ 2.0, recursos 0x1004/0x1000/0x1001/0x1F20, e
    ///    registradores 0x0D/0x07 do HID++ 1.0 (aparelhos antigos). Referência: projeto Solaar.
    ///  • Razer (HyperSpeed e outros): relatório de recurso de 90 bytes, classe 07 comando 80
    ///    (nível 0..255) e 84 (carregando). Referência: projeto OpenRazer.
    ///  • SteelSeries (Arctis, Aerox, Prime, Rival): comandos por modelo. Referências: HeadsetControl, rivalcfg.
    ///  • HyperX (Cloud, Pulsefire): comandos por modelo. Referências: HeadsetControl, ngenuity-linux-cli e outros.
    ///  • Receptores "Xenta" (1D57: Delux M900 Pro, Attack Shark, Inphic…): o receptor manda sozinho
    ///    [03][modelo][40/41][estado][nível] a cada ~2 s; só escutamos.
    ///  • Qualquer outro aparelho que informe a bateria do jeito padrão do HID
    ///    (página 06 "Battery Strength" ou página 85 "carga").
    /// As respostas lidas aqui vêm sem o byte 0 "sem número de relatório" (ver HidChannel.Read).
    /// </summary>
    public static class WirelessReceivers
    {
        public static List<PeripheralInfo> Read()
        {
            var result = new List<PeripheralInfo>();
            List<HidColl> all;
            try { all = Hid.Enumerate(); }
            catch (Exception ex) { Log.Write("receptor: " + ex.Message); return result; }

            void Run(string name, Func<List<HidColl>, List<PeripheralInfo>> f)
            {
                try { result.AddRange(f(all)); } catch (Exception ex) { Log.Write($"receptor {name}: {ex.Message}"); }
            }
            Run("xenta", Xenta);
            Run("logitech", Logitech);
            Run("razer", Razer);
            Run("steelseries", SteelSeries);
            Run("hyperx", HyperX);
            Run("mchose", Mchose);
            Run("padrão", Standard);
            return result;
        }

        static readonly ushort[] HandledVids = { 0x1D57, 0x046D, 0x1532, 0x1038, 0x03F0, 0x0951, 0x291D };

        static PeripheralInfo Info(string key, string name, PeripheralKind kind, int pct, bool charging = false) =>
            new PeripheralInfo { Address = key, Name = name, Kind = kind, Percent = Math.Max(0, Math.Min(100, pct)), Charging = charging };

        static string Clean(string product, string fallback)
        {
            var n = (product ?? "").Trim();
            foreach (var s in new[] { " HyperSpeed Dongle", " Wireless Receiver", " Receiver", " Dongle", " (Wired)", " (Wireless)" })
                if (n.EndsWith(s, StringComparison.OrdinalIgnoreCase)) n = n.Substring(0, n.Length - s.Length);
            return n.Length == 0 ? fallback : n;
        }

        static PeripheralKind KindFromCollections(IEnumerable<HidColl> device, string product)
        {
            var n = (product ?? "").ToLowerInvariant();
            if (n.Contains("headset") || n.Contains("headphone") || n.Contains("fone") || n.Contains("earbud") || n.Contains("buds")) return PeripheralKind.Headphone;
            if (n.Contains("keyboard") || n.Contains("teclado")) return PeripheralKind.Keyboard;
            if (n.Contains("mouse")) return PeripheralKind.Mouse;
            int mice = device.Count(c => c.UsagePage == 0x01 && c.Usage == 0x02);
            int kbs = device.Count(c => c.UsagePage == 0x01 && c.Usage == 0x06);
            bool pad = device.Any(c => c.UsagePage == 0x01 && (c.Usage == 0x04 || c.Usage == 0x05));
            if (pad) return PeripheralKind.Gamepad;
            if (mice > 0 && kbs <= 1) return PeripheralKind.Mouse;
            if (kbs > 0) return PeripheralKind.Keyboard;
            return PeripheralKind.Headphone;
        }

        static byte[] Q(HidColl c, byte[] req, int timeoutMs, Func<byte[], bool> match)
        {
            using var ch = HidChannel.Open(c);
            if (ch == null || !ch.CanWrite) return null;
            ch.Flush();
            return ch.Query(req, timeoutMs, match);
        }

        static int Map(int v, int lo, int hi) => v <= lo ? 0 : v >= hi ? 100 : (int)Math.Round((v - lo) * 100.0 / (hi - lo));

        // =====================================================================================
        // Xenta (1D57): só escuta
        // =====================================================================================

        static readonly ushort[] XentaPids = { 0xFA60, 0xFA61, 0xFA65 };

        sealed class Listener
        {
            public string Path;
            public SafeFileHandle Handle;
            public byte[] Last, Prev;
            public DateTime LastAt, StartedAt = DateTime.Now;
            public volatile bool Dead;
        }

        static readonly Dictionary<string, Listener> _listeners = new Dictionary<string, Listener>(StringComparer.OrdinalIgnoreCase);
        static readonly object _lock = new object();

        static bool IsXentaStatus(HidColl c)
        {
            if (c.Vid != 0x1D57 || !XentaPids.Contains(c.Pid)) return false;
            if (c.UsagePage == 0x000A) return c.InLen >= 5;
            return c.Pid == 0xFA65 && c.UsagePage == 0xFF00 && c.Usage == 0x0001 && c.InLen == 5 && c.OutLen == 0;
        }

        static List<PeripheralInfo> Xenta(List<HidColl> all)
        {
            var result = new List<PeripheralInfo>();
            var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var started = new List<Listener>();
            foreach (var c in all.Where(IsXentaStatus))
            {
                present.Add(c.Path);
                lock (_lock)
                {
                    // Escuta que parou de receber (o mouse foi para o cabo e voltou, o receptor reiniciou...):
                    // fecha e abre de novo, em vez de ficar presa num canal que não recebe mais nada.
                    // O receptor fica quieto quando o mouse está parado, então só reabre depois de bastante tempo,
                    // e a nova escuta herda a última leitura (o mini card não some por causa disso).
                    if (_listeners.TryGetValue(c.Path, out var old0) && !old0.Dead &&
                        (DateTime.Now - (old0.LastAt > old0.StartedAt ? old0.LastAt : old0.StartedAt)).TotalMinutes > 3)
                    {
                        Log.Write($"receptor: sem notícias há um tempo, reabrindo {c.Vid:X4}:{c.Pid:X4}");
                        Stop(old0);
                    }
                    if (!_listeners.TryGetValue(c.Path, out var l) || l.Dead)
                    {
                        var prevL = l;
                        l = StartListener(c);
                        if (l != null)
                        {
                            if (prevL?.Last != null) { l.Last = prevL.Last; l.Prev = prevL.Prev; l.LastAt = prevL.LastAt; }
                            else started.Add(l);
                            _listeners[c.Path] = l;
                        }
                    }
                }
            }
            // receptor recém-aberto: espera até dois quadros (chegam a cada ~2 s)
            var until = DateTime.Now.AddSeconds(5);
            while (started.Exists(x => x.Prev == null && !x.Dead) && DateTime.Now < until) Thread.Sleep(100);

            lock (_lock)
            {
                foreach (var key in new List<string>(_listeners.Keys))
                    if (!present.Contains(key)) { Stop(_listeners[key]); _listeners.Remove(key); }

                foreach (var l in _listeners.Values)
                {
                    byte[] last = l.Last, prev = l.Prev;
                    // sem quadro novo há um tempo = mouse parado ou dormindo: a bateria não muda tão rápido,
                    // então continua mostrando a última leitura (até 10 min; depois disso deve estar desligado)
                    if (last == null || (DateTime.Now - l.LastAt).TotalMinutes > 10) continue;
                    byte model = last[1], state = last[3], level = last[4];
                    bool agreed = prev != null && prev[1] == last[1] && prev[3] == last[3] && prev[4] == last[4];
                    int pct = -1; bool charging = false;
                    if (state == 2) pct = 100;
                    else if (state == 3) { charging = true; if (level <= 100) pct = level; }
                    else if (state == 1 && agreed)
                    {
                        bool tens = model == 0x10 || model == 0xB3; // modelos que mandam de 0 a 10
                        if (tens && level >= 1 && level <= 10) pct = level * 10;
                        else if (!tens && level >= 1 && level <= 100) pct = level;
                    }
                    if (pct < 0) continue;
                    // modelo conhecido: é um mouse com nome certo. Desconhecido: o tipo vem das coleções HID
                    // do receptor (teclado, mouse...) e o nome do próprio receptor, nunca "mouse" por padrão.
                    string name = XentaName(model);
                    var kind = PeripheralKind.Mouse;
                    if (name == null)
                    {
                        var me = all.FirstOrDefault(x => string.Equals(x.Path, l.Path, StringComparison.OrdinalIgnoreCase));
                        var siblings = me == null ? new List<HidColl>() : all.Where(x => x.DeviceKey == me.DeviceKey).ToList();
                        string product = siblings.Select(x => x.Product).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));
                        kind = siblings.Count > 0 ? KindFromCollections(siblings, product) : PeripheralKind.Unknown;
                        if (kind == PeripheralKind.Headphone) kind = PeripheralKind.Unknown; // este receptor não é de fone
                        var pl = (product ?? "").ToLowerInvariant();
                        if (pl.Contains("2.4g") || pl.Contains("usb") || pl.Contains("receiver") || pl.Contains("dongle") || pl.Length < 4) product = null;
                        name = Clean(product, kind == PeripheralKind.Keyboard ? "Teclado sem fio" : kind == PeripheralKind.Mouse ? "Mouse sem fio" : "Aparelho sem fio");
                    }
                    result.Add(Info("xenta:" + l.Path, name, kind, pct, charging));
                }
            }
            return result;
        }

        static void Stop(Listener l)
        {
            l.Dead = true;
            try { CancelIoEx(l.Handle, IntPtr.Zero); } catch { }   // solta a leitura que está esperando
            try { l.Handle.Dispose(); } catch { }
        }

        [DllImport("kernel32.dll")] static extern bool CancelIoEx(SafeFileHandle h, IntPtr overlapped);

        static string XentaName(byte model) => model switch
        {
            0x30 or 0x50 or 0x3D => "Delux M900 Pro",
            0x55 => "Attack Shark X11",
            0x07 => "Attack Shark X11 SE",
            0xBE => "Attack Shark X11 Pro",
            0x02 => "Attack Shark X8 SE",
            0x06 => "Attack Shark X8 Plus",
            0x08 => "Attack Shark X8 Pro",
            0x4E => "Attack Shark X3 Max",
            0xE5 => "Attack Shark V3 Pro",
            0x24 => "Attack Shark V6",
            0x10 => "Attack Shark X6",
            0x47 => "IO Nova SE",
            0x73 or 0x74 => "Inphic IN10 MAX",
            _ => null,
        };

        static Listener StartListener(HidColl c)
        {
            // só leitura, dividindo com o programa do fabricante se ele estiver aberto
            var h = Hid.CreateFileW(c.Path, Hid.GENERIC_READ, Hid.FILE_SHARE_READ | Hid.FILE_SHARE_WRITE, IntPtr.Zero, Hid.OPEN_EXISTING, 0, IntPtr.Zero);
            if (h.IsInvalid) { Log.Write($"receptor: não abriu {c.Path} ({Marshal.GetLastWin32Error()})"); return null; }
            var l = new Listener { Path = c.Path, Handle = h };
            new Thread(() => Listen(l)) { IsBackground = true, Name = "Vitals receptor" }.Start();
            Log.Write($"receptor: escutando {c.Vid:X4}:{c.Pid:X4}");
            return l;
        }

        static void Listen(Listener l)
        {
            var buf = new byte[64];
            try
            {
                while (true)
                {
                    if (!ReadFileSync(l.Handle, buf, buf.Length, out int n, IntPtr.Zero) || n == 0) break;
                    if (n < 5 || buf[0] != 0x03 || (buf[2] != 0x40 && buf[2] != 0x41)) continue;
                    var frame = new byte[5];
                    Array.Copy(buf, frame, 5);
                    l.Prev = l.Last;
                    l.Last = frame;
                    l.LastAt = DateTime.Now;
                }
            }
            catch { }
            l.Dead = true;
        }

        [DllImport("kernel32.dll", EntryPoint = "ReadFile", SetLastError = true)]
        static extern bool ReadFileSync(SafeFileHandle h, byte[] buf, int size, out int read, IntPtr overlapped);

        // =====================================================================================
        // Logitech HID++
        // =====================================================================================

        const byte SwId = 0x0A; // nosso "id de programa"; as respostas para o G HUB/Options+ levam o deles

        sealed class Hidpp : IDisposable
        {
            public HidChannel Short, Long;
            public void Dispose() { Short?.Dispose(); Long?.Dispose(); }

            /// <summary>1 = resposta, 0 = erro, -1 = sem resposta.</summary>
            public int Request(byte idx, byte b2, byte b3, byte[] prm, out byte[] reply, int timeoutMs = 400)
            {
                reply = null;
                bool useLong = Long != null && (Short == null || prm.Length > 3);
                var ch = useLong ? Long : Short;
                if (ch == null) return -1;
                var msg = new byte[useLong ? 20 : 7];
                msg[0] = (byte)(useLong ? 0x11 : 0x10); msg[1] = idx; msg[2] = b2; msg[3] = b3;
                Array.Copy(prm, 0, msg, 4, Math.Min(prm.Length, msg.Length - 4));
                Short?.Flush(); Long?.Flush();
                if (!ch.Write(msg)) return -1;
                long end = Environment.TickCount64 + timeoutMs;
                while (Environment.TickCount64 < end)
                {
                    foreach (var c in new[] { Long, Short })
                    {
                        if (c == null) continue;
                        var r = c.Read(15);
                        if (r == null || r.Length < 7 || (r[0] != 0x10 && r[0] != 0x11) || r[1] != idx) continue;
                        if (r[2] == b2 && r[3] == b3) { reply = r.Skip(4).ToArray(); return 1; }
                        if ((r[2] == 0xFF || r[2] == 0x8F) && r[3] == b2 && r[4] == b3) return 0;
                    }
                }
                return -1;
            }

            public byte[] Call(byte idx, byte feature, int fn, params byte[] prm) =>
                Request(idx, feature, (byte)((fn << 4) | SwId), prm, out var r) == 1 ? r : null;

            public byte FeatureIndex(byte idx, ushort featureId)
            {
                var r = Call(idx, 0x00, 0, (byte)(featureId >> 8), (byte)featureId);
                return r != null && r.Length > 0 ? r[0] : (byte)0;
            }
        }

        static int LiIonPercent(int mv) =>
            Interp(mv, new[] { 4186, 4067, 3989, 3922, 3859, 3811, 3778, 3751, 3717, 3671, 3646, 3579, 3500 },
                       new[] { 100, 90, 80, 70, 60, 50, 40, 30, 20, 10, 5, 2, 0 });

        static int HeadsetPercent(int mv) =>
            Interp(mv, new[] { 4100, 3850, 3780, 3730, 3650, 3300 }, new[] { 100, 50, 30, 20, 5, 0 });

        static int Interp(int x, int[] v, int[] p)
        {
            if (x >= v[0]) return p[0];
            for (int i = 1; i < v.Length; i++)
                if (x >= v[i]) return p[i] + (int)Math.Round((double)(x - v[i]) * (p[i - 1] - p[i]) / (v[i - 1] - v[i]));
            return p[p.Length - 1];
        }

        static List<PeripheralInfo> Logitech(List<HidColl> all)
        {
            var result = new List<PeripheralInfo>();
            foreach (var g in all.Where(c => c.Vid == 0x046D && c.UsagePage == 0xFF00 && (c.Usage == 0x0001 || c.Usage == 0x0002)).GroupBy(c => c.DeviceKey))
            {
                var sc = g.FirstOrDefault(c => c.Usage == 0x0001 && c.OutLen >= 7);
                var lc = g.FirstOrDefault(c => c.Usage == 0x0002 && c.OutLen >= 20);
                using var h = new Hidpp { Short = sc != null ? HidChannel.Open(sc) : null, Long = lc != null ? HidChannel.Open(lc) : null };
                if (h.Short == null && h.Long == null) continue;
                bool any = false;
                for (byte idx = 1; idx <= 6; idx++)
                {
                    var info = LogitechDevice(h, idx, g.First());
                    if (info != null) { result.Add(info); any = true; }
                }
                if (!any)
                {
                    var info = LogitechDevice(h, 0xFF, g.First());
                    if (info != null) result.Add(info);
                }
            }
            return result;
        }

        static PeripheralInfo LogitechDevice(Hidpp h, byte idx, HidColl c)
        {
            // HID++ 2.0: o recurso de bateria que o aparelho tiver
            int pct = -1; bool charging = false; bool headsetAdc = false;
            byte f;
            if ((f = h.FeatureIndex(idx, 0x1004)) != 0)
            {
                var p = h.Call(idx, f, 1);
                if (p != null && p.Length >= 3)
                {
                    int soc = p[0], level = p[1], st = p[2];
                    if (soc > 0 && soc <= 100) pct = soc;
                    else if (level != 0) pct = (level & 8) != 0 ? 100 : (level & 4) != 0 ? 60 : (level & 2) != 0 ? 20 : 5;
                    charging = st >= 1 && st <= 3;
                }
            }
            else if ((f = h.FeatureIndex(idx, 0x1000)) != 0)
            {
                var p = h.Call(idx, f, 0);
                if (p != null && p.Length >= 3)
                {
                    int st = p[2];
                    charging = st >= 1 && st <= 4;
                    if (p[0] <= 100) pct = p[0];
                    if (pct == 0 && st == 3) pct = 100;
                }
            }
            else if ((f = h.FeatureIndex(idx, 0x1001)) != 0)
            {
                var p = h.Call(idx, f, 0);
                if (p != null && p.Length >= 3)
                {
                    int mv = (p[0] << 8) | p[1];
                    charging = (p[2] & 0x80) != 0;
                    if (mv > 0) pct = LiIonPercent(mv);
                }
            }
            else if ((f = h.FeatureIndex(idx, 0x1F20)) != 0)
            {
                var p = h.Call(idx, f, 0);
                if (p != null && p.Length >= 3)
                {
                    int mv = (p[0] << 8) | p[1];
                    charging = p[2] == 0x03;
                    if (mv > 0) pct = HeadsetPercent(mv);
                    headsetAdc = true;
                }
            }

            string name = null;
            PeripheralKind? kind = headsetAdc ? PeripheralKind.Headphone : (PeripheralKind?)null;
            if (pct >= 0)
            {
                if ((f = h.FeatureIndex(idx, 0x0005)) != 0)
                {
                    var p = h.Call(idx, f, 0);
                    if (p != null && p.Length > 0)
                    {
                        int len = p[0];
                        var sb = new System.Text.StringBuilder();
                        while (sb.Length < len)
                        {
                            var q = h.Call(idx, f, 1, (byte)sb.Length);
                            if (q == null || q.Length == 0) break;
                            int before = sb.Length;
                            foreach (var ch in q) { if (sb.Length >= len || ch == 0) break; sb.Append((char)ch); }
                            if (sb.Length == before) break;
                        }
                        name = sb.ToString().Trim();
                    }
                    var t = h.Call(idx, f, 2);
                    if (t != null && t.Length > 0)
                        kind = t[0] switch
                        {
                            0x00 or 0x02 => PeripheralKind.Keyboard,
                            0x03 or 0x04 or 0x05 => PeripheralKind.Mouse,
                            0x08 => PeripheralKind.Headphone,
                            0x0B or 0x0C => PeripheralKind.Gamepad,
                            _ => kind,
                        };
                }
            }
            else
            {
                // HID++ 1.0 (aparelhos antigos): registrador 0x0D (porcentagem) ou 0x07 (nível 1..7)
                if (h.Request(idx, 0x81, 0x0D, new byte[0], out var r) == 1 && r.Length >= 3 && r[0] > 0 && r[0] <= 100)
                {
                    pct = r[0];
                    charging = r[2] >= 0x21 && r[2] <= 0x26;
                }
                else if (h.Request(idx, 0x81, 0x07, new byte[0], out r) == 1 && r.Length >= 2 && r[0] > 0)
                {
                    int[] table = { 0, 5, 10, 20, 35, 50, 75, 100 };
                    pct = table[Math.Min(7, (int)r[0])];
                    charging = r[1] >= 0x21 && r[1] <= 0x26;
                }
            }
            if (pct < 0) return null;
            if (string.IsNullOrEmpty(name)) name = "Logitech";
            else if (!name.StartsWith("Logitech", StringComparison.OrdinalIgnoreCase) && !name.StartsWith("G ") && !name.StartsWith("MX")) name = "Logitech " + name;
            return Info($"logitech:{c.DeviceKey}:{idx}", name, kind ?? PeripheralKind.Mouse, pct, charging);
        }

        // =====================================================================================
        // Razer
        // =====================================================================================

        static List<PeripheralInfo> Razer(List<HidColl> all)
        {
            var result = new List<PeripheralInfo>();
            var done = new HashSet<ushort>();
            foreach (var c in all.Where(c => c.Vid == 0x1532 && c.FeatLen == 91))
            {
                if (done.Contains(c.Pid)) continue;
                // mouses têm PID abaixo de 0x0100; teclados entre 0x0100 e 0x02FF
                bool keyboard = c.Pid >= 0x0100 && c.Pid < 0x0300;
                byte[] tids = keyboard ? new byte[] { 0x9F, 0x1F, 0x3F } : new byte[] { 0x1F, 0x3F, 0xFF };
                foreach (var tid in tids)
                {
                    var st = RazerCommand(c, tid, 0x07, 0x80, out var args);
                    if (st == RazerStatus.Unsupported || st == RazerStatus.NoReply) continue;
                    done.Add(c.Pid);
                    if (st != RazerStatus.Ok) break; // desligado/dormindo
                    int pct = (int)Math.Round(args[1] * 100.0 / 255);
                    bool charging = RazerCommand(c, tid, 0x07, 0x84, out var a2) == RazerStatus.Ok && a2[1] == 1;
                    var kind = KindFromCollections(all.Where(x => x.Vid == c.Vid && x.Pid == c.Pid), c.Product);
                    if (kind == PeripheralKind.Headphone) kind = keyboard ? PeripheralKind.Keyboard : PeripheralKind.Mouse;
                    result.Add(Info($"razer:{c.Pid:X4}", Clean(c.Product, "Razer"), kind, pct, charging));
                    break;
                }
            }
            return result;
        }

        enum RazerStatus { Ok, Offline, Unsupported, NoReply }

        static RazerStatus RazerCommand(HidColl c, byte tid, byte cls, byte id, out byte[] args)
        {
            // rep[0] = número do relatório (0); o relatório de 90 bytes começa em rep[1]:
            // [0] estado [1] transação [2..3] pacotes [4] protocolo [5] tamanho [6] classe [7] comando [8..87] dados [88] verificação
            args = null;
            var rep = new byte[91];
            rep[2] = tid; rep[6] = 0x02; rep[7] = cls; rep[8] = id;
            byte crc = 0;
            for (int i = 3; i < 89; i++) crc ^= rep[i];
            rep[89] = crc;
            bool send = true;
            var res = RazerStatus.NoReply;
            for (int attempt = 0; attempt < 6; attempt++)
            {
                if (send && !Hid.SetFeature(c, rep)) return RazerStatus.NoReply;
                Thread.Sleep(attempt == 0 ? 20 : 50);
                send = true;
                var resp = new byte[91];
                if (!Hid.GetFeature(c, resp)) continue;
                if (resp[2] != tid || resp[7] != cls || resp[8] != id) continue;
                byte s = resp[1];
                if (s == 0x01) { send = false; continue; }            // ocupado: espera esta mesma
                if (s == 0x02) { args = resp.Skip(9).Take(80).ToArray(); return RazerStatus.Ok; }
                if (s == 0x04) { res = RazerStatus.Offline; continue; }
                if (s == 0x03 || s == 0x05) return RazerStatus.Unsupported;
            }
            return res;
        }

        // =====================================================================================
        // SteelSeries
        // =====================================================================================

        static readonly Dictionary<ushort, (string name, bool wired, bool pctLayout)> Aerox = new Dictionary<ushort, (string, bool, bool)>
        {
            [0x1838] = ("SteelSeries Aerox 3 Wireless", false, false), [0x183A] = ("SteelSeries Aerox 3 Wireless", true, false),
            [0x1878] = ("SteelSeries Aerox 3 Wireless", false, false), [0x187A] = ("SteelSeries Aerox 3 Wireless", true, false),
            [0x1890] = ("SteelSeries Aerox 3 Wireless Gen 2", false, true), [0x1892] = ("SteelSeries Aerox 3 Wireless Gen 2", true, true),
            [0x1852] = ("SteelSeries Aerox 5 Wireless", false, false), [0x1854] = ("SteelSeries Aerox 5 Wireless", true, false),
            [0x185C] = ("SteelSeries Aerox 5 Wireless", false, false), [0x185E] = ("SteelSeries Aerox 5 Wireless", true, false),
            [0x1860] = ("SteelSeries Aerox 5 Wireless", false, false),
            [0x1858] = ("SteelSeries Aerox 9 Wireless", false, false), [0x185A] = ("SteelSeries Aerox 9 Wireless", true, false),
            [0x1840] = ("SteelSeries Prime Wireless", false, false), [0x1842] = ("SteelSeries Prime Wireless", true, false),
            [0x1848] = ("SteelSeries Prime Mini Wireless", false, false), [0x184A] = ("SteelSeries Prime Mini Wireless", true, false),
        };

        static readonly ushort[] NovaPids = { 0x220E, 0x2212, 0x2216, 0x2236, 0x2269, 0x226D, 0x2232, 0x2253, 0x2202, 0x22A1, 0x227E, 0x2206,
            0x2258, 0x229E, 0x22AD, 0x223A, 0x22A9, 0x227A, 0x22A4, 0x22A5, 0x220A, 0x22A7 };

        static List<PeripheralInfo> SteelSeries(List<HidColl> all)
        {
            var result = new List<PeripheralInfo>();
            var done = new HashSet<string>();
            foreach (var c in all.Where(c => c.Vid == 0x1038))
            {
                PeripheralInfo info = null;
                ushort pid = c.Pid;
                string key = "steelseries:" + pid.ToString("X4");
                if (done.Contains(key)) continue;

                if ((pid == 0x12B3 || pid == 0x12B6 || pid == 0x12D7) && c.UsagePage == 0xFF43 && c.Usage == 0x0202)
                {   // Arctis 1
                    var r = Q(c, new byte[] { 0x06, 0x12 }, 1000, x => x.Length >= 4);
                    if (r != null) { done.Add(key); if (r[2] != 0x01) info = Info(key, "SteelSeries Arctis 1 Wireless", PeripheralKind.Headphone, r[3]); }
                }
                else if ((pid == 0x1260 || pid == 0x12AD || pid == 0x1252) && c.UsagePage == 0xFF43 && c.Usage == 0x0202)
                {   // Arctis 7 / Pro
                    var r = Q(c, new byte[] { 0x06, 0x18 }, 1000, x => x.Length >= 3);
                    if (r != null) { done.Add(key); if (r[2] != 0) info = Info(key, pid == 0x1252 ? "SteelSeries Arctis Pro" : "SteelSeries Arctis 7", PeripheralKind.Headphone, r[2]); }
                }
                else if (pid == 0x12C2 && c.Interface == 0 && c.OutLen > 0)
                {   // Arctis 9
                    var r = Q(c, new byte[] { 0x00, 0x20 }, 1000, x => x.Length >= 5);
                    if (r != null) { done.Add(key); info = Info(key, "SteelSeries Arctis 9", PeripheralKind.Headphone, Map(r[3], 0x64, 0x9A), r[4] == 1); }
                }
                else if ((pid == 0x12E0 || pid == 0x12E5 || pid == 0x225D) && c.Interface == 4 && c.OutLen > 0)
                {   // Arctis Nova Pro Wireless
                    var r = Q(c, new byte[] { 0x06, 0xB0 }, 1000, x => x.Length >= 16);
                    if (r != null) { done.Add(key); if (r[15] != 0x01) info = Info(key, "SteelSeries Arctis Nova Pro Wireless", PeripheralKind.Headphone, Map(r[6], 0, 8), r[15] == 0x02); }
                }
                else if (NovaPids.Contains(pid) && c.UsagePage == 0xFFC0 && c.Usage == 0x0001)
                {   // família Nova / Arctis 7+
                    var r = Q(c, new byte[] { 0x00, 0xB0 }, 1000, x => x.Length >= 7);
                    if (r != null)
                    {
                        done.Add(key);
                        if (pid == 0x220E || pid == 0x2212 || pid == 0x2216 || pid == 0x2236)
                        { if (r[1] != 0x01) info = Info(key, "SteelSeries Arctis 7+", PeripheralKind.Headphone, Map(r[2], 0, 4), r[3] == 0x01); }
                        else if (pid == 0x2269 || pid == 0x226D || pid == 0x2232 || pid == 0x2253)
                        { if (r[1] != 0x02) info = Info(key, pid == 0x2232 || pid == 0x2253 ? "SteelSeries Arctis Nova 5" : "SteelSeries Arctis Nova 3P", PeripheralKind.Headphone, r[3], r[4] == 0x01); }
                        else
                        {
                            bool discrete = pid == 0x2202 || pid == 0x2206 || pid == 0x220A || pid == 0x223A || pid == 0x227A || pid == 0x22A4;
                            if (r[3] != 0x00) info = Info(key, "SteelSeries Arctis Nova 7", PeripheralKind.Headphone, discrete ? Map(r[2], 0, 4) : r[2], r[3] == 0x01 || r[3] == 0x02);
                        }
                    }
                }
                else if (Aerox.TryGetValue(pid, out var m) && c.Interface == 3 && c.OutLen > 0)
                {   // Aerox / Prime: 92 no cabo, D2 pelo receptor; repete até a resposta
                    byte cmd = (byte)(m.wired ? 0x92 : 0xD2);
                    byte[] r = null;
                    using (var ch = HidChannel.Open(c))
                    {
                        if (ch != null)
                        {
                            ch.Flush();
                            long end = Environment.TickCount64 + 1000;
                            while (r == null && Environment.TickCount64 < end)
                            {
                                ch.Write(0x00, cmd);
                                var x = ch.WaitFor(100, y => y.Length >= 3 && (y[0] == cmd || (y[0] == 0x40 && y[1] == 0xFF)));
                                if (x != null) { if (x[0] == 0x40) break; r = x; }
                            }
                        }
                    }
                    string k = "steelseries:" + m.name;
                    if (r != null && !done.Contains(k))
                    {
                        done.Add(k); done.Add(key);
                        if (m.pctLayout)
                        {
                            bool off = !m.wired && r[1] == 0 && r[2] == 0;
                            if (!off && r[1] <= 2 && r[2] <= 100) info = Info(k, m.name, PeripheralKind.Mouse, r[2], r[1] != 0);
                        }
                        else if ((r[1] & 0x7F) != 0 && (r[1] & 0x7F) <= 21)
                            info = Info(k, m.name, PeripheralKind.Mouse, ((r[1] & 0x7F) - 1) * 5, (r[1] & 0x80) != 0);
                    }
                }
                else if ((((pid == 0x1830 || pid == 0x1872) && c.Interface == 3) || ((pid == 0x172B || pid == 0x1726) && c.Interface == 0)) && c.OutLen > 0)
                {   // Rival 3 Wireless / Rival 650
                    var r = Q(c, new byte[] { 0x00, 0xAA, 0x01 }, 300, x => x.Length >= 3);
                    if (r != null && r[0] <= 100)
                    {
                        done.Add(key);
                        bool r650 = pid == 0x172B || pid == 0x1726;
                        info = Info(r650 ? "steelseries:rival650" : key, r650 ? "SteelSeries Rival 650 Wireless" : "SteelSeries Rival 3 Wireless", PeripheralKind.Mouse, r[0], r[2] != 0);
                    }
                }
                if (info != null && !result.Any(p => p.Address == info.Address)) result.Add(info);
            }
            return result;
        }

        // =====================================================================================
        // HyperX
        // =====================================================================================

        static List<PeripheralInfo> HyperX(List<HidColl> all)
        {
            var result = new List<PeripheralInfo>();
            var done = new HashSet<string>();
            foreach (var c in all.Where(c => c.Vid == 0x03F0 || c.Vid == 0x0951))
            {
                ushort pid = c.Pid;
                string key = $"hyperx:{c.Vid:X4}:{pid:X4}";
                if (done.Contains(key)) continue;
                PeripheralInfo info = null;
                bool hp = c.Vid == 0x03F0;

                if (hp && (((pid == 0x0FCC || pid == 0x05B7 || pid == 0x0C9D) && c.OutLen == 62 && c.InLen == 62)
                        || ((pid == 0x069F || pid == 0x0995 || pid == 0x0795) && c.UsagePage >= 0xFF00 && c.OutLen >= 62 && c.InLen >= 62)))
                {   // Cloud III Wireless / Cloud II Core: 66 <cmd>
                    using var ch = HidChannel.Open(c);
                    if (ch == null) continue;
                    byte[] q(byte cmd) => ch.Query(new byte[] { 0x66, cmd }, 800, r => r.Length >= 5 && r[0] == 0x66 && r[1] == cmd);
                    var link = q(0x82);
                    if (link == null) continue;
                    done.Add(key);
                    if (link[2] != 0)
                    {
                        var chg = q(0x8A);
                        var bat = q(0x89);
                        bool core = pid == 0x069F || pid == 0x0995 || pid == 0x0795;
                        if (bat != null && bat[4] <= 100) info = Info(key, core ? "HyperX Cloud II Core Wireless" : "HyperX Cloud III Wireless", PeripheralKind.Headphone, bat[4], chg != null && chg[2] == 1);
                    }
                }
                else if (hp && (pid == 0x0696 || pid == 0x018B || pid == 0x0C8C) && c.UsagePage == 0xFF90 && c.Usage == 0x0303)
                {   // Cloud II Wireless (HP): 06 FF BB <cmd>
                    using var ch = HidChannel.Open(c);
                    if (ch == null) continue;
                    byte[] q(byte cmd) => ch.Query(new byte[] { 0x06, 0xFF, 0xBB, cmd }, 1000, r => r.Length >= 8 && r[0] == 0x06 && r[1] == 0xFF && r[2] == 0xBB && r[3] == cmd);
                    var bat = q(0x02);
                    if (bat == null || bat[7] > 100) continue;
                    done.Add(key);
                    var chg = q(0x03);
                    info = Info(key, "HyperX Cloud II Wireless", PeripheralKind.Headphone, bat[7], chg != null && chg[4] == 1);
                }
                else if (hp && pid == 0x098D && c.UsagePage >= 0xFF00 && c.OutLen >= 3)
                {   // Cloud Alpha Wireless: 21 BB <cmd>
                    using var ch = HidChannel.Open(c);
                    if (ch == null) continue;
                    byte[] q(byte cmd) => ch.Query(new byte[] { 0x21, 0xBB, cmd }, 1000, r => r.Length >= 4 && r[0] == 0x21 && r[2] == cmd);
                    var link = q(0x03);
                    if (link == null) continue;
                    done.Add(key);
                    if (link[3] != 0x01)
                    {
                        var chg = q(0x0C);
                        var bat = q(0x0B);
                        if (bat != null && bat[3] <= 100) info = Info(key, "HyperX Cloud Alpha Wireless", PeripheralKind.Headphone, bat[3], chg != null && chg[3] == 1);
                    }
                }
                else if (hp && ((pid == 0x08BE && c.UsagePage == 0xFF13 && c.Usage == 0xFF00)
                             || ((pid == 0x0AB5 || pid == 0x0D97 || pid == 0x0F98 || pid == 0x0DA0 || pid == 0x06BF) && c.UsagePage >= 0xFF00 && c.OutLen >= 2 && c.InLen >= 8)))
                {   // Cloud Alpha 2 Wireless e Pulsefire Haste 2 / Saga Pro: 52 01 (ligado) e 50 02 (bateria)
                    using var ch = HidChannel.Open(c);
                    if (ch == null) continue;
                    var link = ch.Query(new byte[] { 0x52, 0x01 }, 1000, r => r.Length >= 8 && r[0] == 0x53 && r[1] == 0x01);
                    bool wired = pid == 0x0D97;
                    bool linked = wired || link == null || link[2] != 0;
                    byte[] bat = null;
                    if (linked)
                        for (int i = 0; i < 4 && bat == null; i++)
                        {
                            bool waking = false;
                            var r = ch.Query(new byte[] { 0x50, 0x02 }, 1000, x =>
                            {
                                if (x.Length > 0 && x[0] == 0xFF) return waking = true; // mouse acordando: pergunta de novo
                                return x.Length >= 8 && x[0] == 0x51 && x[1] == 0x02;
                            });
                            if (r == null) break;
                            if (!waking && r[2] <= 100) bat = r;
                            else Thread.Sleep(30);
                        }
                    if (link == null && bat == null) continue;
                    done.Add(key);
                    if (bat != null)
                    {
                        if (pid == 0x08BE)
                            info = Info(key, "HyperX Cloud Alpha 2 Wireless", PeripheralKind.Headphone, bat[2], bat[3] == 1);
                        else
                        {
                            string name = pid == 0x0AB5 ? "HyperX Pulsefire Haste 2 Core" : pid == 0x0DA0 ? "HyperX Pulsefire Haste 2 Mini"
                                : pid == 0x06BF ? "HyperX Pulsefire Saga Pro" : "HyperX Pulsefire Haste 2";
                            // no cabo (0D97) e no receptor (0F98) é o mesmo mouse
                            string k = pid == 0x0D97 || pid == 0x0F98 ? "hyperx:haste2" : key;
                            info = Info(k, name, PeripheralKind.Mouse, bat[2], bat[3] == 1 || bat[3] == 2);
                        }
                    }
                }
                else if (hp && (pid == 0x028E || pid == 0x048E) && c.UsagePage == 0xFF00 && c.Usage == 0x0001 && c.InLen >= 65 && c.OutLen >= 65)
                {   // Pulsefire Haste (a primeira): 51 → [4] nível, [5] estado
                    var r = Q(c, new byte[] { 0x00, 0x51 }, 800, x => x.Length >= 6 && x[0] == 0x51);
                    if (r == null) continue;
                    done.Add(key);
                    if (r[4] >= 1 && r[4] <= 100) info = Info("hyperx:haste", "HyperX Pulsefire Haste Wireless", PeripheralKind.Mouse, r[4], r[5] == 1 || r[5] == 2);
                }
                else if (!hp && pid == 0x16E1 && c.UsagePage == 0xFF00 && c.OutLen >= 2 && c.InLen >= 6)
                {   // Pulsefire Dart: 51 → 51 00 00 03 <nível> <carregando>
                    var r = Q(c, new byte[] { 0x00, 0x51 }, 800, x => x.Length >= 6 && x[0] == 0x51);
                    if (r == null) continue;
                    done.Add(key);
                    if (r[1] == 0 && r[2] == 0 && r[3] == 0x03 && r[4] <= 100) info = Info(key, "HyperX Pulsefire Dart", PeripheralKind.Mouse, r[4], r[5] == 1);
                }
                if (info != null && !result.Any(p => p.Address == info.Address)) result.Add(info);
            }
            return result;
        }

        // =====================================================================================
        // MCHOSE (fones V9 / V9 PRO / S9 PRO / G9 PRO / X9 no receptor 291D:385D)
        // Pergunta [55][65][01]; resposta [55][65][nível][estado]: 2 na bateria, 3 carregando,
        // 4 cheia, 1A desligado. Protocolo do próprio M HUB (driver web) da MCHOSE.
        // =====================================================================================

        static List<PeripheralInfo> Mchose(List<HidColl> all)
        {
            var result = new List<PeripheralInfo>();
            var c = all.FirstOrDefault(x => x.Vid == 0x291D && x.Pid == 0x385D && x.UsagePage == 0xFF90 && x.Usage == 0x0001 && x.OutLen > 0);
            if (c == null) return result;
            using var ch = HidChannel.Open(c);
            if (ch == null) return result;
            ch.Flush();
            byte[] r = null;
            for (int i = 0; i < 2 && r == null; i++)
                r = ch.Query(new byte[] { 0x55, 0x65, 0x01 }, 800, x => x.Length >= 4 && x[0] == 0x55 && (x[1] == 0x65 || x[1] == 0x0A));
            if (r == null || r[1] != 0x65) return result; // 55 0A = fone desligado
            byte level = r[2], state = r[3];
            if (state == 0x1A || level > 100) return result;
            string name = Clean(c.Product, "MCHOSE V9 PRO");
            result.Add(Info("mchose:385D", name, PeripheralKind.Headphone, state == 4 ? 100 : level, state == 3));
            return result;
        }

        // =====================================================================================
        // Padrão do HID (qualquer fabricante)
        // =====================================================================================

        static List<PeripheralInfo> Standard(List<HidColl> all)
        {
            var result = new List<PeripheralInfo>();
            foreach (var dev in all.Where(c => !HandledVids.Contains(c.Vid)).GroupBy(c => (c.Vid, c.Pid)))
            {
                foreach (var c in dev)
                {
                    if (c.UsagePage == 0x84 || c.UsagePage == 0x85) continue; // nobreaks e baterias de notebook
                    int pct = Hid.ReadStandardBattery(c);
                    if (pct < 0) continue;
                    string product = dev.Select(x => x.Product).FirstOrDefault(p => !string.IsNullOrEmpty(p));
                    var kind = KindFromCollections(dev, product);
                    result.Add(Info($"hid:{c.Vid:X4}:{c.Pid:X4}", Clean(product, "Aparelho sem fio"), kind, pct));
                    break;
                }
            }
            return result;
        }
    }
}
