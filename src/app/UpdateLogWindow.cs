// "What's new": the update log, one block per update with its new things, changes and fixes.
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace AIHub
{
    public class UpdateLogWindow : Window
    {
        /// <param name="entries">updates to list, newest first</param>
        /// <param name="newAbove">updates above this version get a "New" mark (0 = none)</param>
        public UpdateLogWindow(List<LogEntry> entries, string heading, int newAbove)
        {
            Title = "What's new in AI Hub"; Width = 620; Height = 640; MinWidth = 420; MinHeight = 300;
            WindowStartupLocation = WindowStartupLocation.CenterOwner; ShowInTaskbar = false;
            Background = V.B("SurfaceBrush"); Icon = V.AppIcon();
            V.DarkChrome(this, 0x1F1916);

            var root = new DockPanel { Margin = new Thickness(24, 20, 24, 18) };
            var head = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
            head.Children.Add(new TextBlock { Text = heading, FontFamily = V.F("DisplayFont"), FontSize = 20, FontWeight = FontWeight.SemiBold, Foreground = V.B("TextBrush") });
            head.Children.Add(V.T("New things and fixes of every update, newest first", 12, "FaintBrush"));
            DockPanel.SetDock(head, Dock.Top); root.Children.Add(head);

            var close = V.Btn("Close", "primary"); close.MinWidth = 90; close.HorizontalAlignment = HorizontalAlignment.Right; close.Margin = new Thickness(0, 12, 0, 0);
            close.IsDefault = true; close.IsCancel = true; close.Click += (s, e) => Close();
            DockPanel.SetDock(close, Dock.Bottom); root.Children.Add(close);

            var list = new StackPanel();
            if (entries.Count == 0) list.Children.Add(V.T("No update log in this build.", 13, "SubBrush"));
            foreach (var en in entries)
            {
                var block = new StackPanel { Margin = new Thickness(0, 6, 0, 18) };
                var title = new StackPanel { Orientation = Orientation.Horizontal };
                title.Children.Add(new TextBlock { Text = en.Title, FontSize = 15, FontWeight = FontWeight.SemiBold, Foreground = V.B("TextBrush"), VerticalAlignment = VerticalAlignment.Center });
                if (newAbove > 0 && en.Version > newAbove)
                    title.Children.Add(new Border { Background = V.B("AccentSoftBrush"), CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 1, 6, 1), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Child = V.T("New", 11, "AccentBrush", true) });
                block.Children.Add(title);
                block.Children.Add(V.T("Update " + en.Version + " · " + en.Date, 11, "FaintBrush"));
                foreach (var sec in en.Sections)
                {
                    if (sec.Value.Count == 0) continue;
                    var brush = sec.Key.StartsWith("Fix") ? "GreenBrush" : sec.Key.StartsWith("New") ? "AccentBrush" : "YellowBrush";
                    var st = V.T(sec.Key.ToUpperInvariant(), 11, brush, true); st.Margin = new Thickness(0, 10, 0, 4);
                    block.Children.Add(st);
                    foreach (var line in sec.Value)
                    {
                        var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
                        var dot = V.T("•", 13, brush); dot.Margin = new Thickness(2, 0, 8, 0); dot.VerticalAlignment = VerticalAlignment.Top;
                        DockPanel.SetDock(dot, Dock.Left); row.Children.Add(dot);
                        row.Children.Add(new TextBlock { Text = line.Replace("`", ""), FontSize = 13, Foreground = V.B("SubBrush"), TextWrapping = TextWrapping.Wrap });
                        block.Children.Add(row);
                    }
                }
                list.Children.Add(block);
            }
            root.Children.Add(new ScrollViewer { Content = list, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled });
            Content = root;
        }
    }
}
