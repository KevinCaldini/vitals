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
    }
}
