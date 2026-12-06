using System;
using System.IO;

namespace Vitals
{
    /// <summary>Registro simples em %APPDATA%\\Vitals\\log.txt (ajuda a descobrir problemas).</summary>
    internal static class Log
    {
        static readonly string FilePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Vitals", "log.txt");
        public static void Write(string msg)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                var fi = new FileInfo(FilePath);
                if (fi.Exists && fi.Length > 512 * 1024) fi.Delete();
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}  {msg}{Environment.NewLine}");
            }
            catch { }
        }
    }
}
