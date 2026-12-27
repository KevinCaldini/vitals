using System.Collections.Generic;

namespace Vitals
{
    // Dados "crus" de um item do painel, montados na thread de leitura do hardware.
    public sealed class ItemData
    {
        public string Key;
        public string Icon;
        public string Title;
        public string Model;
        public string BarLabel;
        public string BarValue;
        public double? BarPercent;
        public List<StatData> Stats = new List<StatData>();
        public List<char> Drives;   // discos: letras das unidades (para "o que ocupa espaço")
        public bool HasDetail;      // tem a setinha que abre mais dados e ajustes
    }

    public sealed class StatData
    {
        public string Label;
        public string Value;
        public int Level; // 0 normal, 1 quente, 2 muito quente
        public StatData(string label, string value, int level = 0) { Label = label; Value = value; Level = level; }
    }

    public sealed class Snapshot
    {
        public List<ItemData> Items = new List<ItemData>();
        public string Notice;
        public string Tooltip;

        // números "crus" para o diagnóstico "Por que o PC está lento?"
        public double? CpuLoad, CpuTemp, GpuLoad, GpuTemp, RamPct;
        public double RamTotalGb;
        public double? BatteryHealth;
        public double NetDown, NetUp;   // bytes por segundo chegando / saindo agora
        public double CpuLimitAuto = 95, GpuLimitAuto = 88;   // limite de temperatura sugerido para cada peça
        public string CpuLimitSource, GpuLimitSource;          // de onde veio o limite (explicação simples)
        public List<DiskMetric> Disks = new List<DiskMetric>();
        public double? CpuPowerW, GpuPowerW;
        public double? CpuClockMhz, GpuClockMhz, RamUsedGb;   // para o overlay
        public double? RamLiveClockMhz, RamRunningMts;   // clock ao vivo (só se um sensor der) e a velocidade em que a memória está rodando (WMI, fixa)   // clock da RAM ao vivo, só se algum sensor informar (quase nunca)
    }

    public sealed class DiskMetric
    {
        public string Name, Number;
        public bool IsHdd, IsNvme;
        public double? Activity;
        // sensores de saúde (LibreHardwareMonitor): NVMe e alguns SSDs SATA
        public double? Spare, SpareThreshold, PercentUsed, RemainingLife;
        public List<char> Letters = new List<char>();
    }
}
