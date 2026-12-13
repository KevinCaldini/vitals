using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Vitals
{
    /// <summary>
    /// Limpa as pastas onde o Windows e os programas deixam lixo: %TEMP%, C:\Windows\Temp e
    /// C:\Windows\Prefetch. O que está em uso ou bloqueado é pulado em silêncio, sem perguntar nada.
    /// </summary>
    public static class TempCleaner
    {
        public sealed class Result { public long Freed; public int Deleted; public int Skipped; }

        public static List<(string Name, string Path)> Folders()
        {
            var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            var list = new List<(string, string)>
            {
                ("Temporários dos programas (%TEMP%)", Path.GetTempPath()),
                ("Temporários do Windows (Temp)", Path.Combine(win, "Temp")),
                ("Prefetch", Path.Combine(win, "Prefetch")),
            };
            return list.Where(f => Directory.Exists(f.Item2))
                       .GroupBy(f => Path.GetFullPath(f.Item2).TrimEnd('\\').ToLowerInvariant()).Select(g => g.First()).ToList();
        }

        static readonly EnumerationOptions Walk = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint, // não segue atalhos de pasta (junctions)
        };

        /// <summary>Quanto dá para liberar (tamanho atual das pastas).</summary>
        public static long Measure()
        {
            long total = 0;
            foreach (var (_, path) in Folders())
            {
                try
                {
                    foreach (var f in new DirectoryInfo(path).EnumerateFiles("*", Walk))
                        try { if (!Skip(f.FullName)) total += f.Length; } catch { }
                }
                catch { }
            }
            return total;
        }

        // A atualização do Vitals que está sendo baixada fica no %TEMP%: não mexe nela.
        static bool Skip(string path) => path.IndexOf("Vitals-atualizacao", StringComparison.OrdinalIgnoreCase) >= 0;

        public static Result Clean()
        {
            var r = new Result();
            foreach (var (_, path) in Folders())
            {
                DirectoryInfo root;
                try { root = new DirectoryInfo(path); } catch { continue; }

                // arquivos (de todas as subpastas)
                IEnumerable<FileInfo> files;
                try { files = root.EnumerateFiles("*", Walk).ToList(); } catch { continue; }
                foreach (var f in files)
                {
                    if (Skip(f.FullName)) continue;
                    try
                    {
                        long len = f.Length;
                        if ((f.Attributes & FileAttributes.ReadOnly) != 0) f.Attributes &= ~FileAttributes.ReadOnly;
                        f.Delete();
                        r.Freed += len;
                        r.Deleted++;
                    }
                    catch { r.Skipped++; } // em uso ou sem permissão: fica para depois
                }

                // subpastas que ficaram vazias (da mais funda para a mais rasa)
                List<DirectoryInfo> dirs;
                try { dirs = root.EnumerateDirectories("*", Walk).OrderByDescending(d => d.FullName.Length).ToList(); } catch { continue; }
                foreach (var d in dirs)
                {
                    if (Skip(d.FullName)) continue;
                    try { if (!d.EnumerateFileSystemInfos().Any()) d.Delete(false); } catch { }
                }
            }
            return r;
        }
    }
}
