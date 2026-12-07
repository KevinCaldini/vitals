using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Enumeration;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace Vitals
{
    public sealed class SpaceCategory
    {
        public string Name;
        public string Hint;
        public List<string> Paths = new List<string>();
        public List<string> Files = new List<string>();   // arquivos soltos (pagefile.sys...)
        public long Bytes;
        public bool Done;
        public string OpenPath => Paths.FirstOrDefault(Directory.Exists);
    }

    /// <summary>"O que está ocupando espaço": mede as pastas mais comuns e separa por tipo.</summary>
    public static class DiskSpace
    {
        public static List<SpaceCategory> Plan(IEnumerable<char> drives)
        {
            var list = new List<SpaceCategory>();
            var roots = drives.Select(d => char.ToUpperInvariant(d) + ":\\").ToList();
            bool OnDrive(string p) => !string.IsNullOrEmpty(p) && roots.Any(r => p.StartsWith(r, StringComparison.OrdinalIgnoreCase)) && Directory.Exists(p);

            void Add(string name, string hint, params string[] paths)
            {
                var ok = paths.Where(OnDrive).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (ok.Count == 0) return;
                var cat = list.FirstOrDefault(c => c.Name == name);
                if (cat == null) list.Add(cat = new SpaceCategory { Name = name, Hint = hint });
                foreach (var p in ok) if (!cat.Paths.Contains(p, StringComparer.OrdinalIgnoreCase)) cat.Paths.Add(p);
            }

            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

            // ---------- jogos ----------
            var games = new List<string>();
            foreach (var lib in SteamLibraries()) games.Add(Path.Combine(lib, "steamapps", "common"));
            foreach (var r in roots)
            {
                games.Add(Path.Combine(r, "XboxGames"));
                games.Add(Path.Combine(r, "Riot Games"));
                games.Add(Path.Combine(r, "Epic Games"));
                games.Add(Path.Combine(r, "GOG Games"));
                games.Add(Path.Combine(r, "Program Files", "Epic Games"));
                games.Add(Path.Combine(r, "Program Files", "EA Games"));
                games.Add(Path.Combine(r, "Program Files", "Electronic Arts"));
                games.Add(Path.Combine(r, "Program Files (x86)", "Ubisoft", "Ubisoft Game Launcher", "games"));
                games.Add(Path.Combine(r, "Program Files (x86)", "GOG Galaxy", "Games"));
                games.Add(Path.Combine(r, "Games"));
            }
            Add("Jogos", "Steam, Epic, Xbox, Riot, EA, Ubisoft e GOG", games.ToArray());

            // ---------- programas ----------
            Add("Aplicativos", "Programas instalados (Arquivos de Programas)", pf, pf86, Path.Combine(local, "Programs"));

            // ---------- pastas do usuário ----------
            Add("Vídeos", "Sua pasta Vídeos", Environment.GetFolderPath(Environment.SpecialFolder.MyVideos));
            Add("Fotos", "Sua pasta Imagens", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures));
            Add("Músicas", "Sua pasta Músicas", Environment.GetFolderPath(Environment.SpecialFolder.MyMusic));
            Add("Documentos", "Sua pasta Documentos", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
            Add("Downloads", "Sua pasta Downloads", DownloadsFolder(profile));
            Add("Área de trabalho", "Arquivos na sua área de trabalho", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));

            // ---------- sistema ----------
            Add("Dados dos programas", "Configurações, caches e dados que os programas guardam (AppData e ProgramData)",
                local, roaming, Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));
            Add("Arquivos temporários", "Dá para apagar com a Limpeza de Disco", Path.GetTempPath().TrimEnd('\\'), Path.Combine(win, "Temp"),
                Path.Combine(win, "SoftwareDistribution", "Download"));
            Add("Windows", "O próprio sistema", win);
            foreach (var r in roots) Add("Lixeira", "Arquivos apagados que ainda estão na lixeira", Path.Combine(r, "$Recycle.Bin"));

            // arquivos de memória virtual e hibernação na raiz
            foreach (var r in roots)
            {
                var sys = new[] { "pagefile.sys", "hiberfil.sys", "swapfile.sys" }.Select(f => Path.Combine(r, f)).ToList();
                var cat = list.FirstOrDefault(c => c.Name == "Memória virtual e hibernação");
                if (cat == null) list.Add(cat = new SpaceCategory { Name = "Memória virtual e hibernação", Hint = "Arquivos que o Windows usa como memória extra e para hibernar" });
                cat.Files.AddRange(sys);
            }

            // outras pastas grandes na raiz do disco que não entraram em nada acima
            var used = list.SelectMany(c => c.Paths).ToList();
            var skip = new[] { "System Volume Information", "$Recycle.Bin", "Recovery", "Config.Msi", "$WinREAgent", "$SysReset", "PerfLogs", "Documents and Settings", "MSOCache" };
            foreach (var r in roots)
            {
                try
                {
                    foreach (var dir in Directory.GetDirectories(r))
                    {
                        var name = Path.GetFileName(dir);
                        if (skip.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
                        if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0) continue;
                        if (used.Any(u => Under(u, dir) || Under(dir, u))) continue;
                        list.Add(new SpaceCategory { Name = "Pasta " + name, Hint = dir, Paths = { dir } });
                    }
                }
                catch { }
            }
            return list;
        }

        /// <summary>Mede cada categoria, chamando "progress" depois de cada uma.</summary>
        public static void Measure(List<SpaceCategory> cats, Action<string> progress, CancellationToken ct)
        {
            var raw = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in cats)
            {
                if (ct.IsCancellationRequested) return;
                progress?.Invoke("Medindo " + c.Name.ToLowerInvariant().Replace("pasta ", "a pasta ") + "...");
                long sum = 0;
                foreach (var p in c.Paths)
                {
                    if (!raw.TryGetValue(p, out var size)) raw[p] = size = FolderSize(p, ct);
                    sum += size;
                }
                foreach (var f in c.Files) sum += RootFileSize(f);
                // tira o que está dentro de outra categoria (ex.: jogos dentro de Arquivos de Programas)
                foreach (var p in c.Paths)
                    foreach (var other in cats.Where(o => o != c))
                        foreach (var q in other.Paths)
                            if (Under(q, p) && !q.Equals(p, StringComparison.OrdinalIgnoreCase))
                            {
                                if (!raw.TryGetValue(q, out var qs)) raw[q] = qs = FolderSize(q, ct);
                                sum -= qs;
                            }
                c.Bytes = Math.Max(0, sum);
                c.Done = true;
            }
        }

        static bool Under(string child, string parent) =>
            child.StartsWith(parent.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase) || child.Equals(parent, StringComparison.OrdinalIgnoreCase);

        public static long FolderSize(string path, CancellationToken ct)
        {
            long total = 0;
            try
            {
                var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0, ReturnSpecialDirectories = false };
                var e = new FileSystemEnumerable<long>(path, (ref FileSystemEntry en) => en.Length, opts)
                {
                    // não conta arquivos que estão só na nuvem (OneDrive) e não entra em atalhos de pasta
                    ShouldIncludePredicate = (ref FileSystemEntry en) => !en.IsDirectory && ((int)en.Attributes & 0x401000) == 0,
                    ShouldRecursePredicate = (ref FileSystemEntry en) => (en.Attributes & FileAttributes.ReparsePoint) == 0,
                };
                foreach (var l in e)
                {
                    total += l;
                    if (ct.IsCancellationRequested) break;
                }
            }
            catch { }
            return total;
        }

        static long RootFileSize(string file)
        {
            try
            {
                var dir = Path.GetDirectoryName(file);
                var name = Path.GetFileName(file);
                // pagefile.sys fica travado; listar a pasta ainda mostra o tamanho
                var opts = new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = true, AttributesToSkip = 0 };
                var e = new FileSystemEnumerable<long>(dir, (ref FileSystemEntry en) => en.Length, opts)
                {
                    ShouldIncludePredicate = (ref FileSystemEntry en) => !en.IsDirectory && en.FileName.Equals(name, StringComparison.OrdinalIgnoreCase),
                };
                return e.Sum();
            }
            catch { return 0; }
        }

        static string DownloadsFolder(string profile)
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders");
                var v = k?.GetValue("{374DE290-123F-4565-9164-39C4925E467B}") as string;
                if (!string.IsNullOrEmpty(v)) return Environment.ExpandEnvironmentVariables(v);
            }
            catch { }
            return Path.Combine(profile, "Downloads");
        }

        static IEnumerable<string> SteamLibraries()
        {
            var libs = new List<string>();
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
                var steam = (k?.GetValue("SteamPath") as string)?.Replace('/', '\\');
                if (string.IsNullOrEmpty(steam)) return libs;
                libs.Add(steam);
                var vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
                if (File.Exists(vdf))
                    foreach (Match m in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\""))
                        libs.Add(m.Groups[1].Value.Replace("\\\\", "\\"));
            }
            catch { }
            return libs.Distinct(StringComparer.OrdinalIgnoreCase);
        }
    }
}
