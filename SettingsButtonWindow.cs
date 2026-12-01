using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace WhaleLyrics
{
    // Small transparent settings button at the lower-right corner of the overlay.
    // It lives in its own window because the main overlay is click-through.
    public sealed class SettingsButtonWindow : Window
    {
        private readonly OverlayWindow _overlay;
        private bool _hover;

        public SettingsButtonWindow(OverlayWindow overlay)
        {
            _overlay = overlay;
            Width = 34;
            Height = 34;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.Manual;
            ToolTip = "打开鲸词设置";
            MouseEnter += (s, e) => { _hover = true; InvalidateVisual(); };
            MouseLeave += (s, e) => { _hover = false; InvalidateVisual(); };
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            e.Handled = true;
            _overlay.OpenSettings();
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            double w = ActualWidth;
            double h = ActualHeight;
            if (w <= 0 || h <= 0) return;

            dc.DrawEllipse(
                new SolidColorBrush(Color.FromArgb(_hover ? (byte)130 : (byte)72, 8, 14, 12)),
                new Pen(new SolidColorBrush(Color.FromArgb(_hover ? (byte)210 : (byte)130, 255, 255, 255)), 1.0),
                new Point(w / 2, h / 2), w / 2 - 1, h / 2 - 1);

            var pen = new Pen(new SolidColorBrush(Color.FromArgb(_hover ? (byte)255 : (byte)205, 255, 255, 255)), 1.25);
            double left = 9;
            double right = w - 9;
            double[] ys = { 11.5, 17, 22.5 };
            double[] knobs = { 13, 21, 15 };
            for (int i = 0; i < ys.Length; i++)
            {
                dc.DrawLine(pen, new Point(left, ys[i]), new Point(right, ys[i]));
                dc.DrawEllipse(Brushes.White, null, new Point(knobs[i], ys[i]), 2.0, 2.0);
            }
        }
    }
}
