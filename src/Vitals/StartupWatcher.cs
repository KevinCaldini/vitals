using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace Vitals
{
    public sealed class StartupEntry
    {
        public string Id;          // fonte|nome
        public string Source;      // HKCU, HKLM, HKLM32, PastaUsuario, PastaTodos
        public string Name;        // nome do valor no registro ou do arquivo na pasta Inicializar
        public string Command;     // o que o Windows roda
        public string Friendly;    // nome bonito (descrição do .exe)
        public bool Enabled;
        public string Where => Source switch
        {
            "HKCU" => "Registro (só você)",
            "HKLM" or "HKLM32" => "Registro (todos os usuários)",
            "PastaUsuario" => "Pasta Inicializar (só você)",
            _ => "Pasta Inicializar (todos os usuários)",
        };
    }

    /// <summary>
    /// Lista os programas que abrem com o Windows e liga/desliga do mesmo jeito que o Gerenciador de Tarefas
    /// (chave StartupApproved), então dá para desfazer por lá também.
    /// </summary>
    public static class StartupWatcher
    {
        const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string ApprovedPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

        public static List<StartupEntry> ReadAll()
        {
            var list = new List<StartupEntry>();
            ReadRun(list, "HKCU", RegistryHive.CurrentUser, RegistryView.Default);
            ReadRun(list, "HKLM", RegistryHive.LocalMachine, RegistryView.Registry64);
            ReadRun(list, "HKLM32", RegistryHive.LocalMachine, RegistryView.Registry32);
            ReadFolder(list, "PastaUsuario", Environment.GetFolderPath(Environment.SpecialFolder.Startup));
            ReadFolder(list, "PastaTodos", Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup));
            foreach (var e in list) e.Enabled = IsEnabled(e);
            return list.OrderBy(e => e.Friendly, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        static void ReadRun(List<StartupEntry> list, string source, RegistryHive hive, RegistryView view)
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var k = root.OpenSubKey(RunPath);
                if (k == null) return;
                foreach (var name in k.GetValueNames())
                {
                    if (string.IsNullOrEmpty(name)) continue;
                    var cmd = k.GetValue(name)?.ToString() ?? "";
                    list.Add(new StartupEntry { Id = source + "|" + name, Source = source, Name = name, Command = cmd, Friendly = Friendly(name, cmd) });
                }
            }
            catch { }
        }

        static void ReadFolder(List<StartupEntry> list, string source, string dir)
        {
            try
            {
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
                foreach (var f in Directory.GetFiles(dir))
                {
                    var name = Path.GetFileName(f);
                    if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                    list.Add(new StartupEntry { Id = source + "|" + name, Source = source, Name = name, Command = f, Friendly = Path.GetFileNameWithoutExtension(name) });
                }
            }
            catch { }
        }

        static string Friendly(string name, string cmd)
        {
            try
            {
                var exe = ExePath(cmd);
                if (exe != null && File.Exists(exe))
                {
                    var d = FileVersionInfo.GetVersionInfo(exe);
                    var t = !string.IsNullOrWhiteSpace(d.FileDescription) ? d.FileDescription : d.ProductName;
                    if (!string.IsNullOrWhiteSpace(t) && t.Length <= 50) return t.Trim();
                }
            }
            catch { }
            return name;
        }

        static string ExePath(string cmd)
        {
            if (string.IsNullOrWhiteSpace(cmd)) return null;
            cmd = Environment.ExpandEnvironmentVariables(cmd.Trim());
            if (cmd.StartsWith("\""))
            {
                int end = cmd.IndexOf('"', 1);
                return end > 1 ? cmd.Substring(1, end - 1) : null;
            }
            int exe = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            return exe > 0 ? cmd.Substring(0, exe + 4) : cmd.Split(' ')[0];
        }

        // ---------------- ligado / desligado (igual ao Gerenciador de Tarefas) ----------------

        static (RegistryHive hive, string sub, string value) Approved(StartupEntry e) => e.Source switch
        {
            "HKCU" => (RegistryHive.CurrentUser, "Run", e.Name),
            "HKLM" => (RegistryHive.LocalMachine, "Run", e.Name),
            "HKLM32" => (RegistryHive.LocalMachine, "Run32", e.Name),
            "PastaUsuario" => (RegistryHive.CurrentUser, "StartupFolder", e.Name),
            _ => (RegistryHive.LocalMachine, "StartupFolder", e.Name),
        };

        static bool IsEnabled(StartupEntry e)
        {
            try
            {
                var (hive, sub, value) = Approved(e);
                using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
                using var k = root.OpenSubKey(ApprovedPath + sub);
                if (k?.GetValue(value) is byte[] b && b.Length > 0) return (b[0] & 1) == 0;
            }
            catch { }
            return true;
        }

        public static bool SetEnabled(StartupEntry e, bool enabled)
        {
            try
            {
                var (hive, sub, value) = Approved(e);
                using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
                using var k = root.CreateSubKey(ApprovedPath + sub, true);
                var data = new byte[12];
                data[0] = enabled ? (byte)2 : (byte)3;
                if (!enabled) BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(data, 4);
                k.SetValue(value, data, RegistryValueKind.Binary);
                e.Enabled = enabled;
                Log.Write($"inicialização: {e.Id} {(enabled ? "ligado" : "bloqueado")}");
                return true;
            }
            catch (Exception ex)
            {
                Log.Write("inicialização: não consegui mudar " + e.Id + " (" + ex.Message + ")");
                return false;
            }
        }

        // ---------------- vigia ----------------

        /// <summary>Compara com o que já era conhecido e devolve só os programas novos.</summary>
        public static List<StartupEntry> CheckForNew()
        {
            var all = ReadAll();
            var st = Settings.Current;
            if (st.KnownStartup == null)
            {
                // primeira vez: tudo que já existe é considerado conhecido
                st.KnownStartup = all.Select(e => e.Id).ToList();
                st.Save();
                return new List<StartupEntry>();
            }
            var known = new HashSet<string>(st.KnownStartup, StringComparer.OrdinalIgnoreCase);
            var fresh = all.Where(e => !known.Contains(e.Id) && e.Enabled).ToList();
            if (fresh.Count > 0)
            {
                st.KnownStartup.AddRange(fresh.Select(e => e.Id));
                st.Save();
                foreach (var e in fresh) Log.Write("inicialização: programa novo " + e.Id + " -> " + e.Command);
            }
            return fresh;
        }
    }
}
