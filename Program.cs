using System;
using System.Linq;
using System.Windows;

namespace WhaleLyrics
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            bool demo = args != null && args.Any(a => a.Equals("--demo", StringComparison.OrdinalIgnoreCase));
            bool openSettings = args != null && args.Any(a => a.Equals("--settings", StringComparison.OrdinalIgnoreCase));
            var app = new Application();
            app.ShutdownMode = ShutdownMode.OnMainWindowClose;
            var overlay = new OverlayWindow(demo);
            if (openSettings)
            {
                overlay.Loaded += (s, e) => overlay.OpenSettings();
            }
            app.Run(overlay);
        }
    }
}
