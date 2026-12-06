using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

namespace Vitals
{
    /// <summary>Lê o CHANGELOG.md que vai dentro do Vitals.</summary>
    public static class ReleaseNotes
    {
        public sealed class Entry { public string Version; public List<string> Items = new(); }

        public static List<Entry> All()
        {
            var list = new List<Entry>();
            try
            {
                using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("CHANGELOG.md");
                if (s == null) return list;
                using var r = new StreamReader(s);
                Entry cur = null;
                string line;
                while ((line = r.ReadLine()) != null)
                {
                    line = line.TrimEnd();
                    if (line.StartsWith("## ")) { cur = new Entry { Version = line.Substring(3).Trim() }; list.Add(cur); }
                    else if (cur != null && line.StartsWith("- ")) cur.Items.Add(line.Substring(2));
                    else if (cur != null && line.StartsWith("  ") && cur.Items.Count > 0) cur.Items[^1] += " " + line.Trim();
                }
            }
            catch { }
            return list;
        }

        /// <summary>Texto de uma versão (usado nas notas do GitHub).</summary>
        public static string For(string version)
        {
            foreach (var e in All()) if (e.Version == version) return "- " + string.Join(Environment.NewLine + "- ", e.Items);
            return "";
        }
    }
}
