using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace Vitals
{
    /// <summary>
    /// Tema claro e escuro. O desenho do Vitals foi feito no escuro; no claro, cada cor é
    /// convertida para a equivalente do Windows 11 claro (texto escuro, cards brancos, azul mais
    /// forte). As cores do XAML viram recursos "C_RRGGBB" que trocam na hora.
    /// </summary>
    public static class Theme
    {
        /// <summary>"auto" (segue o Windows), "light" ou "dark".</summary>
        public static string Mode => Settings.Current.Theme ?? "auto";
        public static bool IsLight { get; private set; }
        public static event Action Changed;

        public static bool WindowsUsesLight()
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                return Convert.ToInt32(k?.GetValue("AppsUseLightTheme") ?? 0) == 1;
            }
            catch { return false; }
        }

        /// <summary>Aplica o tema (na abertura, quando muda na engrenagem ou quando o Windows muda).</summary>
        public static void Apply()
        {
            bool light = Mode == "light" || (Mode == "auto" && WindowsUsesLight());
            bool changed = light != IsLight || !_applied;
            IsLight = light;
            _applied = true;
            var res = Application.Current.Resources;
            foreach (var key in _keys)
            {
                var dark = ParseKey(key);
                var b = new SolidColorBrush(Map(dark));
                b.Freeze();
                res[key] = b;
            }
            if (changed) Changed?.Invoke();
        }
        static bool _applied;

        // Todas as cores usadas no XAML (a chave é a cor do tema escuro).
        static readonly string[] _keys =
        {
            "C_F2F2F2", "C_FFFFFF", "C_A8A8A8", "C_C8C8C8", "C_D6D6D6", "C_D0D0D0", "C_5A5A5A", "C_CFCFCF", "C_9C9C9C", "C_9A9A9A",
            "C_000000", "C_4CC2FF", "C_62CBFF", "C_FFB04C", "C_C9A0FF",
            "C_17FFFFFF", "C_24FFFFFF", "C_1AFFFFFF", "C_14FFFFFF", "C_1FFFFFFF", "C_0AFFFFFF", "C_0FFFFFFF", "C_08FFFFFF",
            "C_30FFFFFF", "C_80FFFFFF", "C_A0FFFFFF", "C_26000000", "C_2C2C2C", "C_D9AE4F",
        };

        static Color ParseKey(string key)
        {
            var hex = key.Substring(2);
            if (hex.Length == 6) hex = "FF" + hex;
            uint v = Convert.ToUInt32(hex, 16);
            return Color.FromArgb((byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v);
        }

        // Cores fortes do tema escuro e a versão para fundo claro.
        static readonly Dictionary<uint, uint> Palette = new Dictionary<uint, uint>
        {
            [0x4CC2FF] = 0x0067C0, // azul de destaque
            [0x62CBFF] = 0x1975C5,
            [0xFFB04C] = 0xB35900, // laranja (atenção)
            [0xFF6B6B] = 0xC42B1C, // vermelho
            [0xFF5C5C] = 0xC42B1C,
            [0xFF8A65] = 0xC4501C,
            [0x6CCB5F] = 0x0F7B0F, // verde
            [0xC9A0FF] = 0x7A3FC4, // roxo
            [0xFF8FB1] = 0xC2185B, // rosa
            [0x5FD4C8] = 0x00796B, // verde-água
            [0x9FB8FF] = 0x3557C4, // azul claro
            [0xFFC857] = 0x9D6B00, // amarelo
            [0xD9AE4F] = 0x9A6F00, // mostarda (alerta de internet)
            [0xF2C94C] = 0x9D6B00,
        };

        // Branco transparente (preenchimentos e bordas do escuro) no claro.
        static readonly Dictionary<byte, uint> WhiteAlpha = new Dictionary<byte, uint>
        {
            [0x08] = 0x66FFFFFF, // apertado
            [0x0A] = 0x0A000000, // fundo de botão apertado / caixa sutil
            [0x0F] = 0xB3FFFFFF, // card
            [0x14] = 0x0F000000, // passar o mouse em ícone / linha divisória
            [0x17] = 0x17000000, // borda do card
            [0x1A] = 0xE6FFFFFF, // card com o mouse em cima / botão
            [0x1F] = 0x1F000000, // borda do botão
            [0x24] = 0xF7FFFFFF, // botão com o mouse em cima
            [0x30] = 0x22000000, // trilho da barra
            [0x38] = 0x26000000, // barra do gráfico
            [0x40] = 0x40000000, // tracejado
            [0x80] = 0x72000000, // barra de rolagem
            [0xA0] = 0x8C000000,
        };

        /// <summary>Converte uma cor do tema escuro para o tema atual.</summary>
        public static Color Map(Color c)
        {
            if (!IsLight) return c;
            uint rgb = (uint)(c.R << 16 | c.G << 8 | c.B);
            if (c.A == 255)
            {
                if (Palette.TryGetValue(rgb, out var p)) return FromRgb(p);
                if (c.R == c.G && c.G == c.B)
                {
                    if (c.R == 0) return Colors.White;                         // texto preto em cima do azul
                    if (c.R <= 0x40) return Color.FromRgb((byte)(0xFF - c.R / 4), (byte)(0xFF - c.R / 4), (byte)(0xFF - c.R / 4)); // fundos escuros viram claros
                    int v = Math.Max(0x10, 0xFF - c.R + 0x10);                 // texto claro vira texto escuro
                    return Color.FromRgb((byte)v, (byte)v, (byte)v);
                }
                return c;
            }
            if (c.R == 0xFF && c.G == 0xFF && c.B == 0xFF)
            {
                if (c.A == 0) return Color.FromArgb(0, 0, 0, 0);
                if (WhiteAlpha.TryGetValue(c.A, out var w)) return FromArgb(w);
                return Color.FromArgb(c.A, 0, 0, 0);
            }
            if (c.R == 0 && c.G == 0 && c.B == 0) return Color.FromArgb((byte)Math.Max(6, c.A / 3), 0, 0, 0); // sombra escura fica bem leve
            if (Palette.TryGetValue(rgb, out var pa)) { var x = FromRgb(pa); return Color.FromArgb(c.A, x.R, x.G, x.B); }
            return c;
        }

        static Color FromRgb(uint v) => Color.FromRgb((byte)(v >> 16), (byte)(v >> 8), (byte)v);
        static Color FromArgb(uint v) => Color.FromArgb((byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v);

        // atalhos para o código: as cores continuam escritas como no escuro
        public static Color Rgb(byte r, byte g, byte b) => Map(Color.FromRgb(r, g, b));
        public static Color Argb(byte a, byte r, byte g, byte b) => Map(Color.FromArgb(a, r, g, b));
        public static SolidColorBrush Brush(Color darkColor) => new SolidColorBrush(Map(darkColor));
        public static Brush Text => Brush(Color.FromRgb(0xF2, 0xF2, 0xF2));
        public static Brush OnAccent => IsLight ? Brushes.White : Brushes.Black;
    }
}
