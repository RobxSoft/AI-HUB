// View helpers for the code-built UI: brushes, text, vector icons, buttons, avatars, motion, images, and a small
// Markdown renderer. Everything here works the same on Windows, macOS and Linux (no system icon fonts).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Shapes;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Transformation;
using Avalonia.Threading;
using Path = System.IO.Path;

namespace AIHub
{
    public static class V
    {
        public static IBrush B(string key) { object v; return Application.Current.Resources.TryGetResource(key, null, out v) ? (IBrush)v : Brushes.Magenta; }
        public static FontFamily F(string key) { object v; return Application.Current.Resources.TryGetResource(key, null, out v) ? (FontFamily)v : FontFamily.Default; }
        public static readonly Cursor Hand = new Cursor(StandardCursorType.Hand);

        public static TextBlock T(string text, double size = 13, string brush = "TextBrush", bool semibold = false)
        {
            return new TextBlock { Text = text ?? "", FontSize = size, Foreground = B(brush), FontWeight = semibold ? FontWeight.SemiBold : FontWeight.Normal, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis };
        }

        public static TextBlock Wrap(string text, double size = 13.5, string brush = "TextBrush")
        {
            return new TextBlock { Text = text ?? "", FontSize = size, Foreground = B(brush), TextWrapping = TextWrapping.Wrap, LineHeight = size * 1.5 };
        }

        // ------------------------------------------------------------ icons (24 x 24 stroke paths)
        static readonly Dictionary<string, string> IconData = new Dictionary<string, string>
        {
            { "plus", "M12 5v14M5 12h14" },
            { "chevron-right", "M9 6l6 6-6 6" },
            { "chevron-down", "M6 9l6 6 6-6" },
            { "chevron-up", "M6 15l6-6 6 6" },
            { "chat", "M20 12a8 8 0 0 1-11.6 7.1L4 20l1.1-4.6A8 8 0 1 1 20 12z" },
            { "settings", "M12 9a3 3 0 1 0 0 6a3 3 0 1 0 0-6zM12 2v3M12 19v3M4.9 4.9l2.1 2.1M17 17l2.1 2.1M2 12h3M19 12h3M4.9 19.1L7 17M17 7l2.1-2.1" },
            { "stop", "M6 6h12v12H6z" },
            { "pause", "M8 5v14M16 5v14" },
            { "minus", "M5 12h14" },
            { "music", "M9 18V5l11-2v13M9 18a3 3 0 1 1-6 0a3 3 0 1 1 6 0zM20 16a3 3 0 1 1-6 0a3 3 0 1 1 6 0z" },
            { "volume", "M11 5L6 9H3v6h3l5 4zM15.5 8.5a5 5 0 0 1 0 7M18.5 5.5a9 9 0 0 1 0 13" },
            { "filter", "M4 5h16M7 12h10M10 19h4" },
            { "play", "M7 4.5v15l12-7.5z" },
            { "folder", "M3 7a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z" },
            { "update", "M20 11A8 8 0 0 0 5.3 6.7L3 9M3 4v5h5M4 13a8 8 0 0 0 14.7 4.3L21 15M21 20v-5h-5" },
            { "bell", "M6 8a6 6 0 0 1 12 0c0 7 3 9 3 9H3s3-2 3-9M10.3 21a1.9 1.9 0 0 0 3.4 0" },
            { "phone", "M7 2h10a2 2 0 0 1 2 2v16a2 2 0 0 1-2 2H7a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2zM11 18h2" },
            { "refresh", "M20 11A8 8 0 0 0 5.3 6.7L3 9M3 4v5h5M4 13a8 8 0 0 0 14.7 4.3L21 15M21 20v-5h-5" },
            { "send", "M4 12L20 4l-6 16-2.5-6.5zM11.5 13.5L20 4" },
            { "attach", "M20 11.5l-8.2 8.2a5 5 0 0 1-7.1-7.1l8.5-8.5a3.3 3.3 0 0 1 4.7 4.7l-8.5 8.5a1.7 1.7 0 0 1-2.4-2.4l7.8-7.8" },
            { "close", "M6 6l12 12M18 6L6 18" },
            { "check", "M5 12.5l4.5 4.5L19 7" },
            { "panel", "M3 5h18v14H3zM15 5v14" },
            { "arrow-right", "M5 12h14M13 6l6 6-6 6" },
            { "tool", "M4 17l6-5-6-5M12 19h8" },
            { "clock", "M12 3a9 9 0 1 0 0 18a9 9 0 1 0 0-18zM12 7v5l3 2" },
            { "spawn", "M6 3v12M18 3a3 3 0 1 0 0 6a3 3 0 1 0 0-6zM6 15a3 3 0 1 0 0 6a3 3 0 1 0 0-6zM18 9a9 9 0 0 1-9 9" },
            { "copy", "M9 9h11v11H9zM5 15H4V4h11v1" },
            { "image", "M3 5h18v14H3zM3 16l5-5 4 4 3-3 6 6M15 8.5a1 1 0 1 0 0 2a1 1 0 1 0 0-2z" },
            { "globe", "M12 3a9 9 0 1 0 0 18a9 9 0 1 0 0-18zM3 12h18M12 3c3 3.5 3 14.5 0 18M12 3c-3 3.5-3 14.5 0 18" },
            { "doc", "M6 3h8l4 4v14H6zM14 3v4h4M9 12h6M9 16h6" },
            { "zip", "M6 3h12v18H6zM12 3v2M12 7v2M12 11v2M10 15h4v3h-4z" },
            { "file", "M6 3h8l4 4v14H6zM14 3v4h4" },
            { "warning", "M12 3l10 18H2zM12 10v5M12 18v.01" },
            { "open", "M14 4h6v6M20 4l-9 9M18 14v6H4V6h6" },
            { "eye", "M2 12s4-7 10-7 10 7 10 7-4 7-10 7S2 12 2 12zM12 9a3 3 0 1 0 0 6a3 3 0 1 0 0-6z" },
            { "trash", "M4 7h16M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3" },
        };
        static readonly Dictionary<string, Geometry> IconGeo = new Dictionary<string, Geometry>();

        /// <summary>A vector icon. With brush null its colour follows the Foreground of the button it sits in.</summary>
        public static Control Icon(string name, double size = 14, string brush = "SubBrush")
        {
            Geometry g;
            if (!IconGeo.TryGetValue(name, out g)) { string d; if (!IconData.TryGetValue(name, out d)) d = IconData["file"]; IconGeo[name] = g = Geometry.Parse(d); }
            var p = new Avalonia.Controls.Shapes.Path { Data = g, StrokeThickness = 2, StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round };
            if (brush != null) p.Stroke = B(brush);
            else p.Bind(Shape.StrokeProperty, new Binding("Foreground") { RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor) { AncestorType = typeof(Avalonia.Controls.Primitives.TemplatedControl) } });
            var c = new Canvas { Width = 24, Height = 24 }; c.Children.Add(p);
            return new Viewbox { Width = size, Height = size, Child = c, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        }

        public static Button IconBtn(string icon, string tip, double size = 14)
        {
            var b = new Button { Content = Icon(icon, size, null) };
            b.Classes.Add("icon");
            ToolTip.SetTip(b, tip);
            AutomationProperties.SetName(b, tip);
            return b;
        }

        public static Button Btn(string text, string style = "ghost", string icon = null)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            if (icon != null) { var ic = Icon(icon, 13, null); ic.Margin = new Thickness(0, 0, 8, 0); sp.Children.Add(ic); }
            if (!string.IsNullOrEmpty(text)) sp.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
            var b = new Button { Content = sp };
            b.Classes.Add(style);
            if (!string.IsNullOrEmpty(text)) AutomationProperties.SetName(b, text);
            return b;
        }

        public static void SetStyle(Button b, string style)
        {
            b.Classes.Remove("ghost"); b.Classes.Remove("outline"); b.Classes.Remove("primary"); b.Classes.Remove("icon");
            b.Classes.Add(style);
        }

        public static Border Pill(string text, string fg, string bg, double size = 11)
        {
            return new Border
            {
                Background = B(bg), CornerRadius = new CornerRadius(6), Padding = new Thickness(7, 1, 7, 2), VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = text, FontSize = size, Foreground = B(fg), FontWeight = FontWeight.SemiBold }
            };
        }

        public static IBrush KindBrush(string kind) { return B(kind == "claude" ? "ClaudeBrush" : kind == "gpt" ? "GptBrush" : "AccentBrush"); }
        public static IBrush KindSoft(string kind) { return B(kind == "claude" ? "ClaudeSoftBrush" : kind == "gpt" ? "GptSoftBrush" : "UserSoftBrush"); }
        public static string StatusKey(string s)
        {
            switch (s) { case "running": return "AccentBrush"; case "queued": return "YellowBrush"; case "done": return "GreenBrush"; case "paused": return "YellowBrush"; case "error": return "RedBrush"; default: return "FaintBrush"; }
        }

        // The mark of each AI, drawn in vector so it stays sharp at any size: Claude's radiating spark, and the
        // interlaced six-petal knot for GPT. Anything else gets null.
        public static Control Logo(string kind, double size)
        {
            var c = new Canvas { Width = size, Height = size, IsHitTestVisible = false };
            double mid = size / 2;
            if (kind == "claude")
            {
                var brush = B("ClaudeBrush");
                for (int i = 0; i < 12; i++)
                {
                    double ang = (i * 30 + 8) * Math.PI / 180;
                    double outer = size * (i % 2 == 0 ? 0.47 : 0.36), inner = size * 0.07;
                    c.Children.Add(new Line
                    {
                        StartPoint = new Point(mid + Math.Cos(ang) * inner, mid + Math.Sin(ang) * inner),
                        EndPoint = new Point(mid + Math.Cos(ang) * outer, mid + Math.Sin(ang) * outer),
                        Stroke = brush, StrokeThickness = size * 0.115, StrokeLineCap = PenLineCap.Round
                    });
                }
                return c;
            }
            if (kind == "gpt")
            {
                var brush = B("TextBrush");
                double w = size * 0.30, h = size * 0.56, top = mid - h + size * 0.13;
                for (int i = 0; i < 6; i++)
                {
                    var r = new Rectangle { Width = w, Height = h, RadiusX = w / 2, RadiusY = w / 2, Stroke = brush, StrokeThickness = Math.Max(1, size * 0.075) };
                    Canvas.SetLeft(r, mid - w / 2); Canvas.SetTop(r, top);
                    r.RenderTransformOrigin = new RelativePoint(w / 2, mid - top, RelativeUnit.Absolute);
                    r.RenderTransform = new RotateTransform(i * 60);
                    c.Children.Add(r);
                }
                return c;
            }
            return null;
        }

        public static Control Avatar(string kind, double size = 30)
        {
            var logo = Logo(kind, size * 0.62);
            Control child;
            if (logo != null) { logo.HorizontalAlignment = HorizontalAlignment.Center; logo.VerticalAlignment = VerticalAlignment.Center; child = logo; }
            else
            {
                var letter = kind == "claude" ? "C" : kind == "gpt" ? "G" : "Y";
                child = new TextBlock { Text = letter, Foreground = KindBrush(kind), FontWeight = FontWeight.Bold, FontSize = size * 0.42, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontFamily = F("DisplayFont") };
            }
            return new Border
            {
                Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), Background = KindSoft(kind),
                BorderBrush = KindBrush(kind), BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Top, Child = child
            };
        }

        public static Ellipse Dot(string status, double size = 8)
        {
            var e = new Ellipse { Width = size, Height = size, Fill = B(StatusKey(status)), VerticalAlignment = VerticalAlignment.Center };
            if (status == "running") e.Classes.Add("pulse");
            return e;
        }

        static readonly Easing EaseOut = new CubicEaseOut();
        public static void FadeIn(Control e, double dy = 8)
        {
            e.Opacity = 0;
            e.RenderTransform = TransformOperations.Parse("translateY(" + dy.ToString(System.Globalization.CultureInfo.InvariantCulture) + "px)");
            e.Transitions = new Transitions
            {
                new DoubleTransition { Property = Visual.OpacityProperty, Duration = TimeSpan.FromMilliseconds(220), Easing = EaseOut },
                new TransformOperationsTransition { Property = Visual.RenderTransformProperty, Duration = TimeSpan.FromMilliseconds(260), Easing = EaseOut }
            };
            Dispatcher.UIThread.Post(() => { e.Opacity = 1; e.RenderTransform = TransformOperations.Identity; }, DispatcherPriority.Background);
        }

        /// <summary>Fades from one opacity to another over ms milliseconds.</summary>
        public static void FadeTo(Control e, double from, double to, int ms)
        {
            e.Transitions = null; e.Opacity = from;
            e.Transitions = new Transitions { new DoubleTransition { Property = Visual.OpacityProperty, Duration = TimeSpan.FromMilliseconds(ms), Easing = EaseOut } };
            Dispatcher.UIThread.Post(() => e.Opacity = to, DispatcherPriority.Background);
        }

        public static ContextMenu Menu(params object[] labelAndAction)
        {
            var m = new ContextMenu();
            for (int i = 0; i + 1 < labelAndAction.Length; i += 2)
            {
                var act = (Action)labelAndAction[i + 1];
                var mi = new MenuItem { Header = labelAndAction[i] };
                mi.Click += (s, e) => act();
                m.Items.Add(mi);
            }
            return m;
        }

        public static Window MainWindow { get { var d = Application.Current.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime; return d != null ? d.MainWindow : null; } }

        public static void Copy(string text)
        {
            try { var w = MainWindow; if (w != null && w.Clipboard != null) w.Clipboard.SetTextAsync(text ?? ""); } catch { }
        }

        public static Bitmap LoadImage(string path, int decodeWidth = 0)
        {
            try
            {
                var bytes = File.ReadAllBytes(path);
                using (var ms = new MemoryStream(bytes))
                {
                    if (decodeWidth <= 0) return new Bitmap(ms);
                    var full = new Bitmap(ms);
                    if (full.PixelSize.Width <= decodeWidth) return full;
                    full.Dispose();
                    ms.Position = 0;
                    return Bitmap.DecodeToWidth(ms, decodeWidth, BitmapInterpolationMode.HighQuality);
                }
            }
            catch { return null; }
        }

        /// <summary>An image with rounded corners sized to fit maxW x maxH.</summary>
        public static Border RoundedImage(Bitmap bmp, double maxW, double maxH, double radius = 10)
        {
            double w = bmp.Size.Width, h = bmp.Size.Height;
            if (w <= 0 || h <= 0) { w = maxW; h = maxH; }
            double scale = Math.Min(1.0, Math.Min(maxW / w, maxH / h));
            return new Border
            {
                Width = Math.Max(40, w * scale), Height = Math.Max(40, h * scale), CornerRadius = new CornerRadius(radius), ClipToBounds = true,
                Background = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill }, BorderBrush = B("LineStrongBrush"), BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Left
            };
        }

        public static string FileIcon(string path)
        {
            var ext = (Path.GetExtension(path) ?? "").ToLowerInvariant();
            if (Hub.IsImage(path)) return "image";
            if (ext == ".html" || ext == ".htm") return "globe";
            if (ext == ".md" || ext == ".txt") return "doc";
            if (ext == ".zip" || ext == ".7z") return "zip";
            return "file";
        }

        public static string Ago(DateTime t)
        {
            var d = DateTime.Now - t;
            if (d.TotalSeconds < 60) return "just now";
            if (d.TotalMinutes < 60) return (int)d.TotalMinutes + " min ago";
            if (d.TotalHours < 24) return (int)d.TotalHours + " h ago";
            return t.ToString("d MMM");
        }

        public static string FormatSize(long b) { return b < 1024 ? b + " B" : b < 1048576 ? (b / 1024.0).ToString("0.#") + " KB" : (b / 1048576.0).ToString("0.#") + " MB"; }

        // ------------------------------------------------------------ files and folders in the system's own apps
        public static void OpenPath(string p)
        {
            try
            {
                if (Util.IsWindows) Process.Start(new ProcessStartInfo(p) { UseShellExecute = true });
                else Process.Start(new ProcessStartInfo(Util.IsMac ? "open" : "xdg-open") { ArgumentList = { p }, UseShellExecute = false });
            }
            catch { }
        }

        public static void Reveal(string file)
        {
            try
            {
                if (Util.IsWindows) Process.Start("explorer.exe", "/select,\"" + file + "\"");
                else if (Util.IsMac) Process.Start(new ProcessStartInfo("open") { ArgumentList = { "-R", file }, UseShellExecute = false });
                else OpenPath(Path.GetDirectoryName(file));
            }
            catch { }
        }

        // ------------------------------------------------------------ window chrome (Windows 11 caption colours)
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int val, int size);
        public static void DarkChrome(Window w, int bgr = 0x141210)
        {
            if (!Util.IsWindows) return;
            w.Opened += (s, e) =>
            {
                try
                {
                    var ph = w.TryGetPlatformHandle(); if (ph == null) return;
                    var h = ph.Handle;
                    int one = 1;
                    DwmSetWindowAttribute(h, 20, ref one, 4);
                    int c = bgr; DwmSetWindowAttribute(h, 35, ref c, 4);        // caption colour (Windows 11)
                    int t = 0xEEE9E7; DwmSetWindowAttribute(h, 36, ref t, 4);   // caption text colour
                }
                catch { }
            };
        }

        /// <summary>The app icon: the two overlapping marks of Claude and GPT.</summary>
        public static WindowIcon AppIcon()
        {
            try
            {
                var rtb = new RenderTargetBitmap(new PixelSize(64, 64));
                using (var dc = rtb.CreateDrawingContext())
                {
                    dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(0xE5, 0x93, 0x66)), null, new Point(22, 32), 16, 16);
                    dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(0xE0, 0x56, 0xC6, 0x95)), null, new Point(42, 32), 16, 16);
                }
                return new WindowIcon(rtb);
            }
            catch { return null; }
        }
    }

    /// <summary>Very small Markdown renderer: headings, lists, code fences, quotes, tables, **bold**, `code`, links.</summary>
    public static class Markdown
    {
        // Text blocks between two code blocks go into one SelectableTextBlock, so a selection can run across
        // paragraphs, headings and list items; code blocks and tables get their own box.
        public static Control Render(string md, double size = 13.5)
        {
            var root = new StackPanel();
            SelectableTextBlock cur = null;
            string lastKind = null;
            var source = md ?? "";
            Func<string, SelectableTextBlock> begin = kind =>
            {
                if (cur == null) { cur = NewText(size, source); root.Children.Add(cur); lastKind = null; }
                if (lastKind != null)
                {
                    cur.Inlines.Add(new LineBreak());
                    if (!(lastKind == "list" && kind == "list")) { var gap = new Span { FontSize = size * 0.4 }; gap.Inlines.Add(new Run("\u200B")); gap.Inlines.Add(new LineBreak()); cur.Inlines.Add(gap); }   // a short empty line between blocks
                }
                lastKind = kind;
                return cur;
            };
            var lines = source.Replace("\r\n", "\n").Split('\n');
            var para = new List<string>();
            Action flush = () =>
            {
                if (para.Count == 0) return;
                var tb = begin("p");
                AddInlines(tb.Inlines, string.Join(" ", para), size);
                para.Clear();
            };
            for (int i = 0; i < lines.Length; i++)
            {
                var l = lines[i];
                var t = l.Trim();
                if (t.StartsWith("```"))
                {
                    flush();
                    var code = new List<string>();
                    i++;
                    while (i < lines.Length && !lines[i].Trim().StartsWith("```")) { code.Add(lines[i]); i++; }
                    root.Children.Add(CodeBlock(string.Join("\n", code), t.Length > 3 ? t.Substring(3).Trim() : "", cur != null));
                    cur = null;
                    continue;
                }
                if (t.Length == 0) { flush(); continue; }
                var hm = HeadingRx.Match(t);
                if (hm.Success)
                {
                    flush();
                    int lvl = hm.Groups[1].Value.Length;
                    double hs = lvl == 1 ? size + 5 : lvl == 2 ? size + 3 : size + 1;
                    var tb = begin("h");
                    var span = new Span { FontSize = hs, FontWeight = FontWeight.SemiBold };
                    AddInlines(span.Inlines, hm.Groups[2].Value, hs);
                    tb.Inlines.Add(span);
                    continue;
                }
                var lm = ListRx.Match(l);
                if (lm.Success)
                {
                    flush();
                    int indent = Math.Min(4, lm.Groups[1].Value.Length / 2);
                    var marker = lm.Groups[2].Value;
                    var tb = begin("list");
                    tb.Inlines.Add(new Run(new string('\u2003', indent) + (char.IsDigit(marker[0]) ? marker : "•") + "  ") { Foreground = V.B("SubBrush") });
                    AddInlines(tb.Inlines, lm.Groups[3].Value, size);
                    continue;
                }
                if (t.StartsWith(">"))
                {
                    flush();
                    var tb = begin("q");
                    tb.Inlines.Add(new Run("▍ ") { Foreground = V.B("LineStrongBrush") });
                    var span = new Span { Foreground = V.B("SubBrush") };
                    AddInlines(span.Inlines, t.TrimStart('>').Trim(), size);
                    tb.Inlines.Add(span);
                    continue;
                }
                if (t.StartsWith("|"))
                {
                    flush();
                    var rows = new List<string>();
                    while (i < lines.Length && lines[i].Trim().StartsWith("|")) { rows.Add(lines[i].Trim()); i++; }
                    i--;
                    root.Children.Add(CodeBlock(string.Join("\n", rows), "", cur != null));
                    cur = null;
                    continue;
                }
                para.Add(t);
            }
            flush();
            if (root.Children.Count == 1) { var only = root.Children[0]; root.Children.Clear(); return only; }
            return root;
        }

        static SelectableTextBlock NewText(double size, string source)
        {
            var tb = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, FontSize = size, Foreground = V.B("TextBrush"), LineSpacing = size * 0.45 };
            tb.ContextFlyout = null;
            tb.ContextMenu = V.Menu("Copy", (Action)(() => { if (!string.IsNullOrEmpty(tb.SelectedText)) V.Copy(tb.SelectedText); }),
                                    "Copy whole message", (Action)(() => V.Copy(source.Trim())));
            return tb;
        }

        static readonly Regex HeadingRx = new Regex(@"^(#{1,6})\s+(.*)$", RegexOptions.Compiled);
        static readonly Regex ListRx = new Regex(@"^(\s*)([-*+]|\d+[.)])\s+(.*)$", RegexOptions.Compiled);
        static readonly Regex InlineRx = new Regex(@"(\*\*[^*]+\*\*|`[^`]+`|\[[^\]]+\]\([^)]+\))", RegexOptions.Compiled);
        static readonly Regex LinkRx = new Regex(@"\[([^\]]+)\]\(([^)]+)\)", RegexOptions.Compiled);

        // Cuts a long Markdown text into pieces of about maxLines lines, only at blank lines outside code fences and
        // tables, so each piece renders on its own (a virtualized list then builds only the pieces on screen).
        public static List<string> Chunks(string md, int maxLines = 60)
        {
            var lines = (md ?? "").Replace("\r\n", "\n").Split('\n');
            var res = new List<string>();
            var cur = new List<string>();
            bool fence = false;
            foreach (var l in lines)
            {
                var t = l.Trim();
                if (t.StartsWith("```")) fence = !fence;
                if (!fence && t.Length == 0 && cur.Count >= maxLines) { res.Add(string.Join("\n", cur)); cur.Clear(); continue; }
                cur.Add(l);
            }
            if (cur.Count > 0) res.Add(string.Join("\n", cur));
            return res;
        }

        public static void AddInlines(InlineCollection into, string s, double size)
        {
            int pos = 0;
            foreach (Match m in InlineRx.Matches(s))
            {
                if (m.Index > pos) into.Add(new Run(s.Substring(pos, m.Index - pos)));
                var v = m.Value;
                if (v.StartsWith("**")) into.Add(new Run(v.Substring(2, v.Length - 4)) { FontWeight = FontWeight.SemiBold });
                else if (v.StartsWith("`"))
                    into.Add(new Run(v.Substring(1, v.Length - 2)) { FontFamily = V.F("MonoFont"), FontSize = size - 1.5, Background = V.B("RaisedBrush"), Foreground = V.B("YellowBrush") });
                else
                {
                    var lm = LinkRx.Match(v);
                    into.Add(new Run(lm.Groups[1].Value) { Foreground = V.B("AccentBrush"), TextDecorations = TextDecorations.Underline });
                }
                pos = m.Index + m.Length;
            }
            if (pos < s.Length) into.Add(new Run(s.Substring(pos)));
        }

        public static Control CodeBlock(string code, string lang, bool afterText = false)
        {
            var box = new SelectableTextBlock { Text = code, FontFamily = V.F("MonoFont"), FontSize = 12, TextWrapping = TextWrapping.NoWrap, Foreground = V.B("TextBrush") };
            box.ContextFlyout = null;
            box.ContextMenu = V.Menu("Copy", (Action)(() => { if (!string.IsNullOrEmpty(box.SelectedText)) V.Copy(box.SelectedText); }), "Copy code", (Action)(() => V.Copy(code)));
            var copy = V.IconBtn("copy", "Copy", 12); copy.Width = 26; copy.Height = 26;
            copy.Click += (s, e) => V.Copy(code);
            var header = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            DockPanel.SetDock(copy, Dock.Right);
            header.Children.Add(copy);
            var lt = V.T(lang.Length > 0 ? lang : "code", 11, "FaintBrush"); lt.VerticalAlignment = VerticalAlignment.Center;
            header.Children.Add(lt);
            var sv = new ScrollViewer { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled, Content = box };
            box.Margin = new Thickness(0, 0, 0, 8);   // room for the overlay scroll bar under long lines
            var sp = new StackPanel(); sp.Children.Add(header); sp.Children.Add(sv);
            return new Border { Background = V.B("CodeBgBrush"), BorderBrush = V.B("LineBrush"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 6, 8, 8), Margin = new Thickness(0, afterText ? 10 : 2, 0, 10), Child = sp };
        }
    }
}
