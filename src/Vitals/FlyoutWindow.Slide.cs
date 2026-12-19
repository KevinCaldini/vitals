using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace Vitals
{
    // Troca de tela deslizando para o lado (como no app Configurações do Windows 11):
    //  • indo para uma tela de dentro (um card, a engrenagem...), a tela atual sai pela esquerda
    //    e a nova entra pela direita;
    //  • voltando (seta), é o contrário.
    // A tela que sai vira uma foto (rápido de mover); a que entra é a de verdade, já funcionando.
    // Tudo fica recortado dentro do painel, e a altura da janela não muda no meio da animação.
    public partial class FlyoutWindow
    {
        const double SlideMs = 260;
        readonly TranslateTransform _stageMove = new TranslateTransform();
        readonly TranslateTransform _ghostMove = new TranslateTransform();
        int _slideGen;

        void InitPageSlide()
        {
            Stage.RenderTransform = _stageMove;
            Ghost.RenderTransform = _ghostMove;
            VM.PageChanging += OnPageChanging;
        }

        // profundidade de cada tela: decide se a troca é "para frente" ou "para trás"
        int Depth(string page) => page switch
        {
            "main" => 0,
            "notes" => 2,
            "startup" => _startupFromSettings ? 2 : 1,
            _ => 1,
        };

        void OnPageChanging(string from, string to)
        {
            StopPageSlide();
            // painel fechado, abrindo ou fechando: troca direto, sem animação
            if (!IsVisible || _closing || _animating) return;
            double w = StageClip.ActualWidth, h = StageClip.ActualHeight;
            if (w < 1 || h < 1) return;

            double sx = 1, sy = 1;
            try { var dpi = VisualTreeHelper.GetDpi(this); sx = dpi.DpiScaleX; sy = dpi.DpiScaleY; } catch { }
            BitmapSource shot;
            try
            {
                var rtb = new RenderTargetBitmap((int)Math.Ceiling(w * sx), (int)Math.Ceiling(h * sy), 96 * sx, 96 * sy, PixelFormats.Pbgra32);
                rtb.Render(Stage);
                rtb.Freeze();
                shot = rtb;
            }
            catch (Exception ex) { Log.Write("transição: " + ex.Message); return; }

            int dir = Depth(to) >= Depth(from) ? 1 : -1;   // 1: nova entra pela direita
            int gen = ++_slideGen;
            Ghost.Source = shot;
            Ghost.Opacity = 1;
            Ghost.Visibility = Visibility.Visible;

            // a tela nova vira imagem na placa de vídeo enquanto anda (fica liso, sem redesenhar texto)
            Stage.CacheMode = new BitmapCache(sx) { SnapsToDevicePixels = true };

            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var dur = TimeSpan.FromMilliseconds(SlideMs);
            var inMove = new DoubleAnimation(dir * w, 0, dur) { EasingFunction = ease };
            inMove.Completed += (s, e) => { if (gen == _slideGen) StopPageSlide(); };
            _stageMove.BeginAnimation(TranslateTransform.XProperty, inMove);
            Stage.BeginAnimation(OpacityProperty, new DoubleAnimation(0.4, 1, dur) { EasingFunction = ease });
            _ghostMove.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, -dir * w, dur) { EasingFunction = ease });
            Ghost.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0.2, dur) { EasingFunction = ease });
        }

        /// <summary>Termina (ou cancela) a transição: tudo volta para o lugar, sem foto e sem deslocamento.</summary>
        void StopPageSlide()
        {
            _slideGen++;
            _stageMove.BeginAnimation(TranslateTransform.XProperty, null);
            _stageMove.X = 0;
            Stage.BeginAnimation(OpacityProperty, null);
            Stage.Opacity = 1;
            Stage.CacheMode = null;
            _ghostMove.BeginAnimation(TranslateTransform.XProperty, null);
            _ghostMove.X = 0;
            Ghost.BeginAnimation(OpacityProperty, null);
            Ghost.Visibility = Visibility.Collapsed;
            Ghost.Source = null;
        }

        // ---------------- sombra da janela ----------------
        // A sombra é do próprio Windows (DWM). Quando a altura do painel muda (trocar de tela),
        // o Windows podia ficar com a moldura/sombra do tamanho antigo e desenhar uma faixa escura
        // embaixo. Depois de cada mudança de tamanho, a moldura é refeita, para a sombra ficar
        // igual à de quando o painel abre.
        void RefreshFrame()
        {
            var h = new WindowInteropHelper(this).Handle;
            if (h == IntPtr.Zero) return;
            try
            {
                if (_backdropOk)
                {
                    var m = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
                    DwmExtendFrameIntoClientArea(h, ref m);
                }
                SetWindowPos(h, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
            }
            catch (Exception ex) { Log.Write("moldura: " + ex.Message); }
        }

        /// <summary>Altura em pixels inteiros da tela (meio pixel sobrando virava uma linha sem fundo embaixo).</summary>
        double SnapHeight(double dip)
        {
            double sy = 1;
            try { sy = VisualTreeHelper.GetDpi(this).DpiScaleY; } catch { }
            return Math.Round(dip * sy) / sy;
        }

        const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010, SWP_FRAMECHANGED = 0x0020;
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    }
}
