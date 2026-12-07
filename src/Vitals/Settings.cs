using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace Vitals
{
    // Guarda as preferências em %APPDATA%\Vitals\settings.json
    public sealed class Settings
    {
        public List<string> Order { get; set; } = new List<string>();
        public bool AutoUpdate { get; set; } = true;      // procura e baixa versões novas sozinho
        public string LastRunVersion { get; set; }        // para avisar "Vitals atualizado"
        public bool ShowNetSpeed { get; set; } = true;    // velocidade da internet na barra de tarefas
        public bool TempAlerts { get; set; } = true;      // avisa quando a CPU ou a GPU passam do limite
        public int? CpuTempLimit { get; set; }            // null = automático
        public int? GpuTempLimit { get; set; }            // null = automático
        public bool WatchStartup { get; set; } = true;    // avisa quando um programa novo abre com o Windows
        public List<string> KnownStartup { get; set; }    // programas de inicialização já conhecidos

        static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Vitals");
        static string FilePath => Path.Combine(Dir, "settings.json");

        static Settings _current;
        public static Settings Current => _current ??= Load();
        public static bool Existed { get; private set; }

        static Settings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    Existed = true;
                    return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
                }
            }
            catch { }
            return new Settings();
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch { }
        }

        public static List<string> LoadOrder() => new List<string>(Current.Order ?? new List<string>());

        public static void SaveOrder(List<string> order)
        {
            Current.Order = order;
            Current.Save();
        }
    }
}
