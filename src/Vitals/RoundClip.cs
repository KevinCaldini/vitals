using System.Windows;
using System.Windows.Media;

namespace Vitals
{
    /// <summary>Recorta um elemento com cantos arredondados (o recorte acompanha o tamanho dele). Não desenha nada.</summary>
    public static class RoundClip
    {
        public static readonly DependencyProperty RadiusProperty = DependencyProperty.RegisterAttached(
            "Radius", typeof(double), typeof(RoundClip), new PropertyMetadata(0.0, OnChanged));

        public static double GetRadius(DependencyObject d) => (double)d.GetValue(RadiusProperty);
        public static void SetRadius(DependencyObject d, double v) => d.SetValue(RadiusProperty, v);

        static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not FrameworkElement fe) return;
            fe.SizeChanged -= OnSize;
            fe.SizeChanged += OnSize;
            Apply(fe);
        }

        static void OnSize(object sender, SizeChangedEventArgs e) => Apply((FrameworkElement)sender);

        static void Apply(FrameworkElement fe)
        {
            double r = GetRadius(fe);
            fe.Clip = r > 0 && fe.ActualWidth > 0 ? new RectangleGeometry(new Rect(0, 0, fe.ActualWidth, fe.ActualHeight), r, r) : null;
        }
    }
}
