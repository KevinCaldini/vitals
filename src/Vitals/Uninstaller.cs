using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace Vitals
{
    /// <summary>
    /// Acha o desinstalador oficial de um jogo ou programa pela pasta dele.
    /// Nunca apaga arquivos: roda o desinstalador do próprio programa (ou da Steam), e quando não dá
    /// para ter certeza de qual é, abre "Aplicativos instalados" do Windows.
    /// </summary>
    public static class Uninstaller
    {
        public sealed class Entry
        {
            public string Name, Location, Command;
        }

        static List<Entry> _cache;
        static DateTime _cacheAt;
        static readonly object _lock = new object();

        /// <summary>Lista do Windows de programas instalados (lida fora da linha da tela; guardada por 5 minutos).</summary>
        static List<Entry> All()
        {
            lock (_lock)
            {
                if (_cache != null && (DateTime.Now - _cacheAt).TotalMinutes < 5) return _cache;
                var list = new List<Entry>();
                foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
                    foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                    {
                        try
                        {
                            using var root = RegistryKey.OpenBaseKey(hive, view);
                            using var k = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall");
                            if (k == null) continue;
                            foreach (var sub in k.GetSubKeyNames())
                            {
                                try
                                {
                                    using var e = k.OpenSubKey(sub);
                                    var cmd = e?.GetValue("UninstallString") as string;
                                    if (string.IsNullOrWhiteSpace(cmd)) continue;
                                    if (e.GetValue("SystemComponent") is int sc && sc == 1) continue;
                                    var loc = (e.GetValue("InstallLocation") as string)?.Trim().Trim('"');
                                    if (string.IsNullOrWhiteSpace(loc))
                                    {
                                        // sem pasta informada: usa a pasta do ícone ou do próprio desinstalador
                                        var icon = (e.GetValue("DisplayIcon") as string)?.Split(',')[0].Trim().Trim('"');
                                        loc = DirOf(icon) ?? DirOf(ExeOf(cmd));
                                    }
                                    if (string.IsNullOrWhiteSpace(loc)) continue;
                                    list.Add(new Entry { Name = e.GetValue("DisplayName") as string ?? sub, Location = loc.TrimEnd('\\'), Command = cmd.Trim() });
                                }
                                catch { }
                            }
                        }
                        catch { }
                    }
                _cache = list;
                _cacheAt = DateTime.Now;
                return list;
            }
        }

        static string DirOf(string file)
        {
            try { return string.IsNullOrWhiteSpace(file) || file.Contains("msiexec", StringComparison.OrdinalIgnoreCase) ? null : Path.GetDirectoryName(file); }
            catch { return null; }
        }

        static string ExeOf(string cmd)
        {
            cmd = cmd.Trim();
            if (cmd.StartsWith("\"")) { int end = cmd.IndexOf('"', 1); return end > 1 ? cmd.Substring(1, end - 1) : null; }
            int exe = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            return exe > 0 ? cmd.Substring(0, exe + 4) : null;
        }

        static bool Under(string child, string parent) =>
            child.Equals(parent, StringComparison.OrdinalIgnoreCase) ||
            child.StartsWith(parent.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// O desinstalador desta pasta, se houver exatamente um que bate. Mais de um programa na mesma pasta
        /// (ou nenhum): devolve null, e a tela abre "Aplicativos instalados".
        /// </summary>
        public static Entry Find(SpaceItem item)
        {
            if (item == null || !item.IsDir) return null;
            if (item.SteamAppId != null)
                return new Entry { Name = item.Name, Location = item.Path, Command = "steam://uninstall/" + item.SteamAppId };
            try
            {
                var hits = All().Where(e => Under(e.Location, item.Path)).ToList();
                // a pasta exata ganha das outras; senão só aceita quando sobra um só
                var exact = hits.Where(e => e.Location.Equals(item.Path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)).ToList();
                if (exact.Count == 1) return exact[0];
                var inside = hits.Where(e => Under(e.Location, item.Path)).GroupBy(e => e.Command, StringComparer.OrdinalIgnoreCase).ToList();
                if (inside.Count == 1) return inside[0].First();
            }
            catch (Exception ex) { Log.Write("desinstalar: " + ex.Message); }
            return null;
        }

        /// <summary>Roda o desinstalador oficial (ele mesmo pergunta e mostra a tela dele). Se falhar, abre o Windows.</summary>
        public static void Run(Entry e)
        {
            try
            {
                if (e == null) { OpenSettings(); return; }
                var cmd = e.Command;
                if (cmd.StartsWith("steam://", StringComparison.OrdinalIgnoreCase))
                {
                    Process.Start(new ProcessStartInfo(cmd) { UseShellExecute = true });
                    return;
                }
                string file, args;
                if (cmd.StartsWith("\""))
                {
                    int end = cmd.IndexOf('"', 1);
                    file = cmd.Substring(1, end - 1);
                    args = cmd.Substring(end + 1).Trim();
                }
                else
                {
                    int exe = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
                    if (exe < 0) { OpenSettings(); return; }
                    file = cmd.Substring(0, exe + 4);
                    args = cmd.Substring(exe + 4).Trim();
                }
                // MSI: "/I" (instalar/alterar) vira "/X" (remover), sempre com a tela do instalador
                if (Path.GetFileName(file).Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase) || file.Equals("MsiExec.exe", StringComparison.OrdinalIgnoreCase))
                    args = System.Text.RegularExpressions.Regex.Replace(args, @"(?i)/I\s*\{", "/X{");
                Log.Write($"desinstalar: {e.Name}");
                Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Log.Write("desinstalar: falhou (" + ex.Message + "), abrindo Aplicativos instalados");
                OpenSettings();
            }
        }

        public static void OpenSettings()
        {
            try { Process.Start(new ProcessStartInfo("ms-settings:appsfeatures") { UseShellExecute = true }); } catch { }
        }
    }
}
