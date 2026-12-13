using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;

namespace Vitals
{
    public enum HealthLevel { Unknown, Good, Attention, Risk }

    public sealed class HealthFinding
    {
        public HealthLevel Level;
        public string Title;   // "3 setores com defeito"
        public string Detail;  // explicação simples
    }

    public sealed class DiskHealthInfo
    {
        public string Number, Name;
        public HealthLevel Level = HealthLevel.Unknown;
        public int? LifeLeft;          // % de vida útil restante (SSD)
        public long? PowerOnHours;
        public long? Reallocated, Pending, Uncorrectable;
        public List<HealthFinding> Findings = new List<HealthFinding>();

        public string LevelText => Level switch
        {
            HealthLevel.Good => "Saudável",
            HealthLevel.Attention => "Atenção",
            HealthLevel.Risk => "Risco de falha",
            _ => "Sem informações",
        };

        public string Advice => Level switch
        {
            HealthLevel.Good => "Nenhum sinal de problema. O Vitals confere sozinho e avisa se algo mudar.",
            HealthLevel.Attention => "O disco ainda funciona, mas mostrou sinais de desgaste. Mantenha uma cópia dos arquivos importantes em outro lugar (outro disco, pendrive ou nuvem).",
            HealthLevel.Risk => "Faça backup dos seus arquivos importantes agora. O disco está dando sinais de que pode parar de funcionar, e planeje trocá-lo.",
            _ => "Este disco não informa os dados de saúde ao Windows.",
        };
    }

    /// <summary>
    /// Saúde dos discos (só leitura), com o que o próprio disco informa:
    ///  • Windows (Armazenamento): estado geral (Saudável/Aviso/Não íntegro) e contadores de
    ///    confiabilidade (desgaste, erros de leitura/escrita sem correção, horas ligado).
    ///  • SMART dos discos SATA (root\wmi): setores realocados (5), pendentes (197),
    ///    sem correção (198 e 187), erros de cabo (199) e o alerta de falha do próprio disco.
    ///  • NVMe (pelos sensores do LibreHardwareMonitor): reserva disponível e porcentagem usada.
    /// </summary>
    public static class DiskHealth
    {
        static readonly object _lock = new object();
        static Dictionary<string, DiskHealthInfo> _cache = new Dictionary<string, DiskHealthInfo>();
        static DateTime _readAt = DateTime.MinValue;

        /// <summary>Saúde do disco (cache de 10 minutos; a leitura do Windows é lenta).</summary>
        public static DiskHealthInfo Get(DiskMetric d, bool force = false)
        {
            if (d == null) return null;
            Dictionary<string, DiskHealthInfo> map;
            lock (_lock)
            {
                if (force || (DateTime.Now - _readAt).TotalMinutes > 10 || !_cache.ContainsKey(d.Number ?? ""))
                {
                    try { _cache = ReadWindows(); } catch (Exception ex) { Log.Write("saúde do disco: " + ex.Message); }
                    _readAt = DateTime.Now;
                }
                map = _cache;
            }
            map.TryGetValue(d.Number ?? "", out var w);
            return Evaluate(d, w);
        }

        sealed class Raw
        {
            public int HealthStatus = -1;   // 0 saudável, 1 aviso, 2 não íntegro
            public int? Wear;
            public long? ReadUncorrected, WriteUncorrected, PowerOnHours;
            public bool PredictFailure;
            public Dictionary<int, long> Smart = new Dictionary<int, long>();
            public Dictionary<int, int> SmartCurrent = new Dictionary<int, int>();
        }

        static Dictionary<string, DiskHealthInfo> ReadWindows()
        {
            var raws = new Dictionary<string, Raw>();
            Raw R(string n) { if (!raws.TryGetValue(n, out var r)) raws[n] = r = new Raw(); return r; }
            var scope = new ManagementScope(@"\\.\root\Microsoft\Windows\Storage");

            Try(() =>
            {
                using var s = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT DeviceId, HealthStatus FROM MSFT_PhysicalDisk"));
                foreach (ManagementObject o in s.Get()) using (o)
                {
                    var n = o["DeviceId"]?.ToString(); if (n == null) continue;
                    if (o["HealthStatus"] != null) R(n).HealthStatus = Convert.ToInt32(o["HealthStatus"]);
                }
            });
            Try(() =>
            {
                using var s = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT * FROM MSFT_StorageReliabilityCounter"));
                foreach (ManagementObject o in s.Get()) using (o)
                {
                    var n = o["DeviceId"]?.ToString(); if (n == null) continue;
                    var r = R(n);
                    r.Wear = ToInt(o["Wear"]);
                    r.ReadUncorrected = ToLong(o["ReadErrorsUncorrected"]);
                    r.WriteUncorrected = ToLong(o["WriteErrorsUncorrected"]);
                    r.PowerOnHours = ToLong(o["PowerOnHours"]);
                }
            });

            // SMART dos discos SATA: liga a instância (PNPDeviceID) ao número do disco
            var pnp = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Try(() =>
            {
                using var s = new ManagementObjectSearcher("SELECT Index, PNPDeviceID FROM Win32_DiskDrive");
                foreach (ManagementObject o in s.Get()) using (o)
                    if (o["PNPDeviceID"] != null && o["Index"] != null) pnp[o["PNPDeviceID"].ToString()] = o["Index"].ToString();
            });
            string DiskOf(string instance)
            {
                if (instance == null) return null;
                foreach (var kv in pnp) if (instance.StartsWith(kv.Key, StringComparison.OrdinalIgnoreCase)) return kv.Value;
                return null;
            }
            var wmi = new ManagementScope(@"\\.\root\wmi");
            Try(() =>
            {
                using var s = new ManagementObjectSearcher(wmi, new ObjectQuery("SELECT InstanceName, PredictFailure FROM MSStorageDriver_FailurePredictStatus"));
                foreach (ManagementObject o in s.Get()) using (o)
                {
                    var n = DiskOf(o["InstanceName"]?.ToString()); if (n == null) continue;
                    if (o["PredictFailure"] is bool b && b) R(n).PredictFailure = true;
                }
            });
            Try(() =>
            {
                using var s = new ManagementObjectSearcher(wmi, new ObjectQuery("SELECT InstanceName, VendorSpecific FROM MSStorageDriver_ATAPISmartData"));
                foreach (ManagementObject o in s.Get()) using (o)
                {
                    var n = DiskOf(o["InstanceName"]?.ToString()); if (n == null) continue;
                    if (o["VendorSpecific"] is not byte[] v || v.Length < 362) continue;
                    var r = R(n);
                    for (int i = 0; i < 30; i++)
                    {
                        int off = 2 + i * 12;
                        int id = v[off];
                        if (id == 0) continue;
                        long raw = 0;
                        for (int k = 5; k >= 0; k--) raw = (raw << 8) | v[off + 5 + k];
                        r.Smart[id] = raw;
                        r.SmartCurrent[id] = v[off + 3];
                    }
                }
            });

            return raws.ToDictionary(kv => kv.Key, kv => Build(kv.Key, kv.Value));
        }

        static DiskHealthInfo Build(string number, Raw r)
        {
            var h = new DiskHealthInfo { Number = number };
            if (r.PowerOnHours > 0) h.PowerOnHours = r.PowerOnHours;
            if (r.Wear.HasValue && r.Wear >= 0 && r.Wear <= 100) h.LifeLeft = 100 - r.Wear.Value;

            void Add(HealthLevel l, string t, string d) => h.Findings.Add(new HealthFinding { Level = l, Title = t, Detail = d });

            if (r.HealthStatus == 2) Add(HealthLevel.Risk, "O Windows marcou o disco como com defeito", "O próprio disco avisou ao Windows que não está íntegro.");
            else if (r.HealthStatus == 1) Add(HealthLevel.Attention, "O Windows deu um aviso sobre o disco", "O disco relatou um problema ao Windows.");
            if (r.PredictFailure) Add(HealthLevel.Risk, "O disco prevê uma falha", "O sistema de autoavaliação do disco (SMART) indica que ele pode falhar em breve.");

            long S(int id) => r.Smart.TryGetValue(id, out var v) ? v & 0xFFFFFFFF : 0;
            if (r.Smart.Count > 0)
            {
                h.Reallocated = S(5); h.Pending = S(197); h.Uncorrectable = S(198);
                long realloc = S(5), pending = S(197), offline = S(198), reported = S(187), crc = S(199);
                if (pending > 0) Add(HealthLevel.Risk, $"{pending} {Pl(pending, "setor instável", "setores instáveis")}", "Partes do disco que não conseguem ser lidas direito. É um dos sinais mais claros de que o disco está falhando.");
                if (offline > 0) Add(HealthLevel.Risk, $"{offline} {Pl(offline, "setor ilegível", "setores ilegíveis")}", "Partes do disco que o próprio disco não conseguiu ler nem corrigir.");
                if (realloc > 0)
                    Add(realloc >= 50 ? HealthLevel.Risk : HealthLevel.Attention, $"{realloc} {Pl(realloc, "setor com defeito trocado", "setores com defeito trocados")}",
                        "O disco encontrou partes com defeito e passou a usar partes reservas. Se esse número continuar subindo, o disco está se desgastando.");
                if (reported > 0) Add(HealthLevel.Attention, $"{reported} {Pl(reported, "erro de leitura", "erros de leitura")} sem correção", "O disco já não conseguiu entregar alguns dados.");
                if (crc > 0) Add(HealthLevel.Attention, $"{crc} {Pl(crc, "erro de comunicação", "erros de comunicação")}", "Normalmente é o cabo SATA ou a conexão, não o disco. Vale trocar ou reencaixar o cabo.");
                // vida útil informada pelo próprio SSD (atributos 231 e 202/169/177, valor normalizado)
                if (!h.LifeLeft.HasValue)
                    foreach (var id in new[] { 231, 169, 202, 177 })
                        if (r.SmartCurrent.TryGetValue(id, out var cur) && cur > 0 && cur <= 100) { h.LifeLeft = cur; break; }
            }
            if ((r.ReadUncorrected ?? 0) + (r.WriteUncorrected ?? 0) > 0 && !h.Findings.Any(f => f.Title.Contains("leitura")))
            {
                long n = (r.ReadUncorrected ?? 0) + (r.WriteUncorrected ?? 0);
                Add(HealthLevel.Attention, $"{n} {Pl(n, "erro", "erros")} de leitura ou escrita sem correção", "O disco já não conseguiu ler ou gravar alguns dados.");
            }
            return h;
        }

        /// <summary>Junta o que veio do Windows com os sensores do NVMe e decide o estado.</summary>
        static DiskHealthInfo Evaluate(DiskMetric d, DiskHealthInfo w)
        {
            var h = new DiskHealthInfo { Number = d.Number, Name = d.Name };
            bool any = false;
            if (w != null)
            {
                h.LifeLeft = w.LifeLeft; h.PowerOnHours = w.PowerOnHours;
                h.Reallocated = w.Reallocated; h.Pending = w.Pending; h.Uncorrectable = w.Uncorrectable;
                h.Findings.AddRange(w.Findings);
                any = w.LifeLeft.HasValue || w.PowerOnHours.HasValue || w.Reallocated.HasValue || w.Findings.Count > 0;
            }
            // NVMe: porcentagem usada e reserva (sensores do LibreHardwareMonitor)
            if (d.PercentUsed.HasValue) { h.LifeLeft = Math.Max(0, 100 - (int)Math.Round(d.PercentUsed.Value)); any = true; }
            else if (d.RemainingLife.HasValue && !h.LifeLeft.HasValue) { h.LifeLeft = (int)Math.Round(d.RemainingLife.Value); any = true; }
            if (d.IsHdd) h.LifeLeft = null; // vida útil por gravações é coisa de SSD
            if (d.Spare.HasValue)
            {
                any = true;
                double thr = d.SpareThreshold ?? 10;
                if (d.Spare.Value <= thr) h.Findings.Add(new HealthFinding { Level = HealthLevel.Risk, Title = $"Reserva do SSD em {d.Spare:0}%", Detail = "O SSD gastou quase toda a área reserva que usa para substituir partes gastas." });
                else if (d.Spare.Value < 50) h.Findings.Add(new HealthFinding { Level = HealthLevel.Attention, Title = $"Reserva do SSD em {d.Spare:0}%", Detail = "O SSD já usou boa parte da área reserva que substitui partes gastas." });
            }
            if (h.LifeLeft.HasValue)
            {
                if (h.LifeLeft <= 5) h.Findings.Add(new HealthFinding { Level = HealthLevel.Risk, Title = $"Vida útil em {h.LifeLeft}%", Detail = "O SSD chegou ao fim da quantidade de gravações prevista pelo fabricante." });
                else if (h.LifeLeft <= 20) h.Findings.Add(new HealthFinding { Level = HealthLevel.Attention, Title = $"Vida útil em {h.LifeLeft}%", Detail = "O SSD está perto do fim da quantidade de gravações prevista pelo fabricante." });
            }
            if (h.Findings.Count > 0) h.Level = h.Findings.Max(f => f.Level);
            else h.Level = any || (w != null) ? HealthLevel.Good : HealthLevel.Unknown;
            h.Findings = h.Findings.OrderByDescending(f => f.Level).ToList();
            return h;
        }

        static string Pl(long n, string one, string many) => n == 1 ? one : many;
        static void Try(Action a) { try { a(); } catch (Exception ex) { Log.Write("saúde do disco: " + ex.Message); } }
        static int? ToInt(object o) { try { return o == null ? null : Convert.ToInt32(o); } catch { return null; } }
        static long? ToLong(object o) { try { return o == null ? null : Convert.ToInt64(o); } catch { return null; } }

        // ---------- aviso com antecedência ----------

        static readonly string AlertFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Vitals", "avisos-disco.txt");

        /// <summary>
        /// Confere todos os discos e devolve os que pioraram desde o último aviso (para avisar uma vez só,
        /// e de novo só se piorar mais).
        /// </summary>
        public static List<DiskHealthInfo> CheckForAlerts(IEnumerable<DiskMetric> disks)
        {
            var worse = new List<DiskHealthInfo>();
            var known = new Dictionary<string, int>();
            try
            {
                if (File.Exists(AlertFile))
                    foreach (var line in File.ReadAllLines(AlertFile))
                    {
                        var p = line.Split('\t');
                        if (p.Length == 2 && int.TryParse(p[1], out int lv)) known[p[0]] = lv;
                    }
            }
            catch { }
            bool changed = false;
            foreach (var d in disks)
            {
                var h = Get(d, true);
                if (h == null) continue;
                string key = d.Number + "|" + d.Name;
                known.TryGetValue(key, out int before);
                int now = h.Level >= HealthLevel.Attention ? (int)h.Level : 0;
                if (now > before) worse.Add(h);
                if (now != before) { known[key] = now; changed = true; }
            }
            if (changed)
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(AlertFile));
                    File.WriteAllLines(AlertFile, known.Select(kv => kv.Key + "\t" + kv.Value));
                }
                catch { }
            return worse;
        }
    }
}
