using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace WhaleLyrics
{
    public sealed class SettingsWindow : Window
    {
        private readonly OverlayWindow _overlay;
        private readonly TextBlock _fontValue;

        public SettingsWindow(OverlayWindow overlay)
        {
            _overlay = overlay;
            Title = "鲸词设置";
            Width = 336;
            Height = 900;
            Topmost = true;
            ShowInTaskbar = false;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Background = new SolidColorBrush(Color.FromRgb(247, 241, 232));

            Rect area = SystemParameters.WorkArea;
            Left = area.Right - Width - 24;
            Top = area.Top + 72;

            var panel = new StackPanel { Margin = new Thickness(20, 16, 20, 20) };
            var scroll = new ScrollViewer
            {
                Content = panel,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            Content = scroll;

            panel.Children.Add(Text("鲸词设置", 22, Color.FromRgb(31, 42, 36), true));
            panel.Children.Add(Text("调完立即生效 · 歌词层鼠标穿透", 11, Color.FromRgb(118, 107, 92), false));

            var fontTitle = Text("字号", 14, Color.FromRgb(31, 42, 36), true);
            fontTitle.Margin = new Thickness(0, 22, 0, 4);
            panel.Children.Add(fontTitle);

            _fontValue = Text(_overlay.LyricFontSize + " px", 12, Color.FromRgb(118, 107, 92), false);
            panel.Children.Add(_fontValue);

            var slider = new Slider
            {
                Minimum = 22,
                Maximum = 64,
                Value = _overlay.LyricFontSize,
                TickFrequency = 1,
                IsSnapToTickEnabled = true,
                Margin = new Thickness(0, 4, 0, 0)
            };
            slider.ValueChanged += (s, e) =>
            {
                int size = (int)Math.Round(e.NewValue);
                _fontValue.Text = size + " px";
                _overlay.SetFontSize(size);
            };
            panel.Children.Add(slider);

            AddSection(panel, "字体");
            AddFontChoices(panel, new[]
            {
                "微软雅黑", "黑体", "楷体", "等线", "华文行楷",
                "华文隶书", "华文新魏", "华文琥珀", "华文彩云", "方正舒体", "幼圆"
            }, _overlay.LyricFontFamily, _overlay.SetFontFamily);

            AddSection(panel, "位置");
            AddChoices(panel, new[] { "居中", "三处随机", "轮换" },
                _overlay.PositionMode, _overlay.SetPositionMode);

            AddSection(panel, "底色");
            AddChoices(panel, new[] { "黑透", "暖纸", "冷灰", "无底" },
                _overlay.PanelMode, _overlay.SetPanelMode);

            AddSection(panel, "翻译");
            AddChoices(panel, new[] { "关闭", "原文+译文", "只译文" },
                _overlay.TranslationMode, _overlay.SetTranslationMode);

            AddSection(panel, "逐字高亮");
            AddChoices(panel, new[] { "开", "关" },
                _overlay.KaraokeEnabled ? 0 : 1,
                value => _overlay.SetKaraoke(value == 0));

            AddSection(panel, "时间轴");
            var nowPlayingButton = new Button
            {
                Content = "检测 Now Playing 服务",
                Padding = new Thickness(10, 6, 10, 6),
                HorizontalAlignment = HorizontalAlignment.Left
            };
            nowPlayingButton.Click += (s, e) => _overlay.CheckNowPlaying();
            panel.Children.Add(nowPlayingButton);

            var realignButton = new Button
            {
                Content = "重新对齐时间轴",
                Margin = new Thickness(0, 6, 0, 0),
                Padding = new Thickness(10, 6, 10, 6),
                HorizontalAlignment = HorizontalAlignment.Left
            };
            realignButton.Click += (s, e) => _overlay.ReAlignTimelineNow();
            panel.Children.Add(realignButton);

            AddSection(panel, "移动");
            var dragButton = new Button
            {
                Content = _overlay.EditMode ? "关闭移动模式" : "开启移动模式",
                Padding = new Thickness(10, 6, 10, 6),
                HorizontalAlignment = HorizontalAlignment.Left
            };
            dragButton.Click += (s, e) =>
            {
                bool next = !_overlay.EditMode;
                _overlay.SetEditMode(next);
                dragButton.Content = next ? "关闭移动模式" : "开启移动模式";
            };
            panel.Children.Add(dragButton);

            var mainScreen = new Button
            {
                Content = "移到笔记本屏（自动识别）",
                Margin = new Thickness(0, 6, 0, 0),
                Padding = new Thickness(10, 6, 10, 6),
                HorizontalAlignment = HorizontalAlignment.Left
            };
            mainScreen.Click += (s, e) => _overlay.MoveToMainScreen();
            panel.Children.Add(mainScreen);

            var mainDisplay = new Button
            {
                Content = "移到主显示屏",
                Margin = new Thickness(0, 6, 0, 0),
                Padding = new Thickness(10, 6, 10, 6),
                HorizontalAlignment = HorizontalAlignment.Left
            };
            mainDisplay.Click += (s, e) => _overlay.MoveToMainDisplayScreen();
            panel.Children.Add(mainDisplay);

            var defaultPosition = new Button
            {
                Content = "默认位置（底部居中）",
                Margin = new Thickness(0, 6, 0, 0),
                Padding = new Thickness(10, 6, 10, 6),
                HorizontalAlignment = HorizontalAlignment.Left
            };
            defaultPosition.Click += (s, e) => _overlay.MoveToDefaultScreen();
            panel.Children.Add(defaultPosition);

            var showLyrics = new Button
            {
                Content = "显示歌词",
                Margin = new Thickness(0, 6, 0, 0),
                Padding = new Thickness(10, 6, 10, 6),
                HorizontalAlignment = HorizontalAlignment.Left
            };
            showLyrics.Click += (s, e) => _overlay.ShowOverlay();
            panel.Children.Add(showLyrics);

            AddSection(panel, "粒子");
            AddChoices(panel, new[] { "星尘", "碎片", "涟漪" },
                _overlay.ParticleMode, _overlay.SetParticleMode);

            AddSection(panel, "字色");
            AddChoices(panel, new[] { "暖白", "冷白", "樱粉", "薄荷", "葡萄", "落日", "极光" },
                _overlay.ThemeMode, _overlay.SetTheme);

            AddSection(panel, "出字速度");
            AddChoices(panel, new[] { "快", "慢", "更慢" },
                _overlay.SpeedMode, _overlay.SetSpeed);

            AddSection(panel, "特效量");
            AddChoices(panel, new[] { "少", "中", "多" },
                _overlay.DensityMode, _overlay.SetDensity);

            var close = new Button
            {
                Content = "收起设置面板",
                Margin = new Thickness(0, 24, 0, 0),
                Padding = new Thickness(12, 8, 12, 8),
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            close.Click += (s, e) => Hide();
            panel.Children.Add(close);

            var tip = Text("提示：右键托盘图标也能打开设置；歌词位置只有“三处随机”会逐句换位。", 10,
                Color.FromRgb(118, 107, 92), false);
            tip.TextWrapping = TextWrapping.Wrap;
            tip.Margin = new Thickness(0, 14, 0, 0);
            panel.Children.Add(tip);

            Closing += (s, e) =>
            {
                e.Cancel = true;
                Hide();
            };
        }

        private TextBlock Text(string value, double size, Color color, bool bold)
        {
            return new TextBlock
            {
                Text = value,
                FontFamily = new FontFamily("Microsoft YaHei UI"),
                FontSize = size,
                Foreground = new SolidColorBrush(color),
                FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
                TextWrapping = TextWrapping.Wrap
            };
        }

        private void AddSection(StackPanel panel, string title)
        {
            TextBlock block = Text(title, 14, Color.FromRgb(31, 42, 36), true);
            block.Margin = new Thickness(0, 20, 0, 6);
            panel.Children.Add(block);
        }

        private void AddChoices(StackPanel panel, string[] labels, int selected, Action<int> apply)
        {
            var row = new WrapPanel();
            var buttons = new Button[labels.Length];
            for (int i = 0; i < labels.Length; i++)
            {
                int value = i;
                var button = new Button
                {
                    Content = labels[i],
                    Tag = value,
                    Margin = new Thickness(0, 0, 6, 6),
                    Padding = new Thickness(10, 5, 10, 5),
                    FontSize = 11
                };
                button.Click += (s, e) =>
                {
                    apply(value);
                    for (int j = 0; j < buttons.Length; j++)
                        buttons[j].FontWeight = j == value ? FontWeights.Bold : FontWeights.Normal;
                };
                buttons[i] = button;
                row.Children.Add(button);
            }
            if (selected >= 0 && selected < buttons.Length)
                buttons[selected].FontWeight = FontWeights.Bold;
            panel.Children.Add(row);
        }

        private void AddFontChoices(StackPanel panel, string[] fonts, string selected, Action<string> apply)
        {
            var row = new WrapPanel();
            var buttons = new Button[fonts.Length];
            for (int i = 0; i < fonts.Length; i++)
            {
                string font = fonts[i];
                var button = new Button
                {
                    Content = font,
                    Margin = new Thickness(0, 0, 6, 6),
                    Padding = new Thickness(10, 5, 10, 5),
                    FontSize = 11
                };
                button.Click += (s, e) =>
                {
                    apply(font);
                    for (int j = 0; j < buttons.Length; j++)
                        buttons[j].FontWeight = j == i ? FontWeights.Bold : FontWeights.Normal;
                };
                buttons[i] = button;
                row.Children.Add(button);
            }
            for (int i = 0; i < fonts.Length; i++)
            {
                if (fonts[i] == selected) buttons[i].FontWeight = FontWeights.Bold;
            }
            panel.Children.Add(row);
        }
    }
}
