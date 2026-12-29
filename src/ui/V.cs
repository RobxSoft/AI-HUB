using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Path = System.IO.Path;

namespace AIHub
{
    /// <summary>Small view helpers so the code-built UI stays readable.</summary>
    public static class V
    {
        public static Brush B(string key) { return (Brush)Application.Current.Resources[key]; }
        public static FontFamily F(string key) { return (FontFamily)Application.Current.Resources[key]; }
        public static Style S(string key) { return (Style)Application.Current.Resources[key]; }

        public static TextBlock T(string text, double size = 13, string brush = "TextBrush", bool semibold = false)
        {
            return new TextBlock { Text = text ?? "", FontSize = size, Foreground = B(brush), FontWeight = semibold ? FontWeights.SemiBold : FontWeights.Normal, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis };
        }

        public static TextBlock Wrap(string text, double size = 13.5, string brush = "TextBrush")
        {
            return new TextBlock { Text = text ?? "", FontSize = size, Foreground = B(brush), TextWrapping = TextWrapping.Wrap, LineHeight = size * 1.5 };
        }

        public static TextBlock Icon(string glyph, double size = 14, string brush = "SubBrush")
        {
            return new TextBlock { Text = glyph, FontFamily = F("IconFont"), FontSize = size, Foreground = B(brush), VerticalAlignment = VerticalAlignment.Center };
        }

        public static Button IconBtn(string glyph, string tip, double size = 14)
        {
            var b = new Button { Style = S("IconButton"), Content = glyph, FontSize = size, ToolTip = tip };
            return b;
        }

        public static Button Btn(string text, string style = "GhostButton", string glyph = null)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            if (glyph != null) sp.Children.Add(new TextBlock { Text = glyph, FontFamily = F("IconFont"), FontSize = 13, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
            if (!string.IsNullOrEmpty(text)) sp.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
            return new Button { Style = S(style), Content = sp };
        }

        public static Border Pill(string text, string fg, string bg, double size = 11)
        {
            return new Border
            {
                Background = B(bg), CornerRadius = new CornerRadius(6), Padding = new Thickness(7, 1, 7, 2), VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = text, FontSize = size, Foreground = B(fg), FontWeight = FontWeights.SemiBold }
            };
        }

        public static Brush KindBrush(string kind) { return B(kind == "claude" ? "ClaudeBrush" : kind == "gpt" ? "GptBrush" : "AccentBrush"); }
        public static Brush KindSoft(string kind) { return B(kind == "claude" ? "ClaudeSoftBrush" : kind == "gpt" ? "GptSoftBrush" : "UserSoftBrush"); }
        public static string StatusKey(string s)
        {
            switch (s) { case "running": return "AccentBrush"; case "queued": return "YellowBrush"; case "done": return "GreenBrush"; case "error": return "RedBrush"; default: return "FaintBrush"; }
        }

        // The mark of each AI, drawn in vector so it stays sharp at any size: Claude's radiating spark, and the
        // interlaced six-petal knot for GPT. Anything else gets null.
        public static FrameworkElement Logo(string kind, double size)
        {
            var c = new Canvas { Width = size, Height = size, IsHitTestVisible = false, SnapsToDevicePixels = false };
            double mid = size / 2;
            if (kind == "claude")
            {
                var brush = B("ClaudeBrush");
                for (int i = 0; i < 12; i++)
                {
                    double ang = (i * 30 + 8) * Math.PI / 180;
                    double outer = size * (i % 2 == 0 ? 0.47 : 0.36) , inner = size * 0.07;
                    c.Children.Add(new Line
                    {
                        X1 = mid + Math.Cos(ang) * inner, Y1 = mid + Math.Sin(ang) * inner,
                        X2 = mid + Math.Cos(ang) * outer, Y2 = mid + Math.Sin(ang) * outer,
                        Stroke = brush, StrokeThickness = size * 0.115, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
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
                    r.RenderTransform = new RotateTransform(i * 60, w / 2, mid - top);
                    c.Children.Add(r);
                }
                return c;
            }
            return null;
        }

        public static FrameworkElement Avatar(string kind, double size = 30)
        {
            var logo = Logo(kind, size * 0.62);
            if (logo != null)
            {
                logo.HorizontalAlignment = HorizontalAlignment.Center; logo.VerticalAlignment = VerticalAlignment.Center;
                return new Border
                {
                    Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), Background = KindSoft(kind),
                    BorderBrush = KindBrush(kind), BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Top, Child = logo
                };
            }
            var letter = kind == "claude" ? "C" : kind == "gpt" ? "G" : "Y";
            return new Border
            {
                Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), Background = KindSoft(kind),
                BorderBrush = KindBrush(kind), BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Top,
                Child = new TextBlock { Text = letter, Foreground = KindBrush(kind), FontWeight = FontWeights.Bold, FontSize = size * 0.42, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontFamily = F("DisplayFont") }
            };
        }

        public static Ellipse Dot(string status, double size = 8)
        {
            var e = new Ellipse { Width = size, Height = size, Fill = B(StatusKey(status)), VerticalAlignment = VerticalAlignment.Center };
            if (status == "running") Pulse(e);
            return e;
        }

        public static void Pulse(UIElement e)
        {
            var a = new DoubleAnimation(1, 0.35, TimeSpan.FromMilliseconds(800)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase() };
            e.BeginAnimation(UIElement.OpacityProperty, a);
        }

        public static void FadeIn(FrameworkElement e, double dy = 8)
        {
            var tt = new TranslateTransform(0, dy);
            e.RenderTransform = tt;
            e.Opacity = 0;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            e.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
            tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(dy, 0, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease });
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

        public static BitmapSource LoadImage(string path, int decodeWidth = 0)
        {
            try
            {
                var bytes = File.ReadAllBytes(path);
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.StreamSource = new MemoryStream(bytes);
                if (decodeWidth > 0) bi.DecodePixelWidth = decodeWidth;
                bi.EndInit();
                bi.Freeze();
                return bi;
            }
            catch { return null; }
        }

        /// <summary>An image with rounded corners sized to fit maxW x maxH.</summary>
        public static Border RoundedImage(BitmapSource bmp, double maxW, double maxH, double radius = 10)
        {
            double w = bmp.PixelWidth, h = bmp.PixelHeight;
            if (w <= 0 || h <= 0) { w = maxW; h = maxH; }
            double scale = Math.Min(1.0, Math.Min(maxW / w, maxH / h));
            return new Border
            {
                Width = Math.Max(40, w * scale), Height = Math.Max(40, h * scale), CornerRadius = new CornerRadius(radius),
                Background = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill }, BorderBrush = B("LineStrongBrush"), BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Left
            };
        }

        public static string FileGlyph(string path)
        {
            var ext = (Path.GetExtension(path) ?? "").ToLowerInvariant();
            if (Hub.IsImage(path)) return "\uEB9F";
            if (ext == ".html" || ext == ".htm") return "\uE774";
            if (ext == ".md" || ext == ".txt") return "\uE8A5";
            if (ext == ".zip" || ext == ".7z") return "\uE8B7";
            return "\uE943";
        }

        public static string Ago(DateTime t)
        {
            var d = DateTime.Now - t;
            if (d.TotalSeconds < 60) return "just now";
            if (d.TotalMinutes < 60) return (int)d.TotalMinutes + " min ago";
            if (d.TotalHours < 24) return (int)d.TotalHours + " h ago";
            return t.ToString("d MMM");
        }

        // ------------------------------------------------------------ window chrome
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int val, int size);
        public static void DarkChrome(Window w, int bgr = 0x191412)
        {
            w.SourceInitialized += (s, e) =>
            {
                var h = new WindowInteropHelper(w).Handle;
                int one = 1;
                try { DwmSetWindowAttribute(h, 20, ref one, 4); } catch { }
                try { int c = bgr; DwmSetWindowAttribute(h, 35, ref c, 4); } catch { }   // caption color (Windows 11)
                try { int c = 0xEEE9E7; DwmSetWindowAttribute(h, 36, ref c, 4); } catch { } // caption text color
            };
        }
    }

    /// <summary>Very small Markdown renderer: headings, lists, code fences, quotes, **bold**, `code`.</summary>
    public static class Markdown
    {
        // Messages render into one read-only RichTextBox, so text can be selected across paragraphs and copied.
        public static FrameworkElement Render(string md, double size = 13.5)
        {
            var doc = new FlowDocument { PagePadding = new Thickness(0), FontSize = size, Foreground = V.B("TextBrush"), LineHeight = size * 1.55, TextAlignment = TextAlignment.Left };
            if (Application.Current != null && Application.Current.MainWindow != null) doc.FontFamily = Application.Current.MainWindow.FontFamily;
            var lines = (md ?? "").Replace("\r\n", "\n").Split('\n');
            var para = new List<string>();
            Action flush = () =>
            {
                if (para.Count == 0) return;
                var p = new Paragraph { Margin = new Thickness(0, 0, 0, 8) };
                AddInlines(p.Inlines, string.Join(" ", para), size);
                doc.Blocks.Add(p); para.Clear();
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
                    doc.Blocks.Add(new BlockUIContainer(CodeBlock(string.Join("\n", code), t.Length > 3 ? t.Substring(3).Trim() : "")));
                    continue;
                }
                if (t.Length == 0) { flush(); continue; }
                var hm = HeadingRx.Match(t);
                if (hm.Success)
                {
                    flush();
                    int lvl = hm.Groups[1].Value.Length;
                    double hs = lvl == 1 ? size + 5 : lvl == 2 ? size + 3 : size + 1;
                    var h = new Paragraph { FontSize = hs, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 6, 0, 6), LineHeight = hs * 1.4 };
                    AddInlines(h.Inlines, hm.Groups[2].Value, hs);
                    doc.Blocks.Add(h); continue;
                }
                var lm = ListRx.Match(l);
                if (lm.Success)
                {
                    flush();
                    int indent = Math.Min(4, lm.Groups[1].Value.Length / 2);
                    var marker = lm.Groups[2].Value;
                    var p = new Paragraph { Margin = new Thickness(indent * 16 + 18, 0, 0, 4), TextIndent = -18 };
                    p.Inlines.Add(new Run((char.IsDigit(marker[0]) ? marker : "•") + "\t") { Foreground = V.B("SubBrush") });
                    AddInlines(p.Inlines, lm.Groups[3].Value, size);
                    doc.Blocks.Add(p); continue;
                }
                if (t.StartsWith(">"))
                {
                    flush();
                    var q = new Paragraph { BorderBrush = V.B("LineStrongBrush"), BorderThickness = new Thickness(3, 0, 0, 0), Padding = new Thickness(10, 2, 0, 2), Margin = new Thickness(0, 0, 0, 8), Foreground = V.B("SubBrush") };
                    AddInlines(q.Inlines, t.TrimStart('>').Trim(), size);
                    doc.Blocks.Add(q); continue;
                }
                if (t.StartsWith("|"))
                {
                    flush();
                    var rows = new List<string>();
                    while (i < lines.Length && lines[i].Trim().StartsWith("|")) { rows.Add(lines[i].Trim()); i++; }
                    i--;
                    doc.Blocks.Add(new BlockUIContainer(CodeBlock(string.Join("\n", rows), "")));
                    continue;
                }
                para.Add(t);
            }
            flush();
            if (doc.Blocks.LastBlock != null) { var m = doc.Blocks.LastBlock.Margin; doc.Blocks.LastBlock.Margin = new Thickness(m.Left, m.Top, m.Right, 0); }
            return Selectable(doc);
        }

        // A read-only, borderless RichTextBox that sizes to its text and lets the mouse wheel scroll the chat behind it
        public static RichTextBox Selectable(FlowDocument doc)
        {
            var rtb = new RichTextBox
            {
                Document = doc, IsReadOnly = true, IsDocumentEnabled = true, IsReadOnlyCaretVisible = false,
                Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0), Margin = new Thickness(-2, 0, 0, 0),
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Foreground = V.B("TextBrush"), SelectionBrush = V.B("AccentBrush"), SelectionOpacity = 0.45, Cursor = Cursors.IBeam,
                FocusVisualStyle = null, AcceptsTab = false
            };
            rtb.Template = SelectableTemplate();
            rtb.PreviewMouseWheel += (s, e) =>
            {
                e.Handled = true;
                var parent = VisualTreeHelper.GetParent(rtb) as UIElement;
                if (parent != null) parent.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = UIElement.MouseWheelEvent, Source = rtb });
            };
            // a click elsewhere drops the selection (otherwise every message keeps its own highlight)
            rtb.LostKeyboardFocus += (s, e) => { if (!rtb.IsKeyboardFocusWithin && !(rtb.ContextMenu != null && rtb.ContextMenu.IsOpen)) rtb.Selection.Select(rtb.Document.ContentStart, rtb.Document.ContentStart); };
            rtb.ContextMenu = V.Menu("Copy", (Action)(() => { if (!rtb.Selection.IsEmpty) rtb.Copy(); }),
                                     "Copy whole message", (Action)(() => { try { Clipboard.SetText(new TextRange(rtb.Document.ContentStart, rtb.Document.ContentEnd).Text.Trim()); } catch { } }));
            return rtb;
        }

        static ControlTemplate selectableTemplate;
        static ControlTemplate SelectableTemplate()
        {
            if (selectableTemplate != null) return selectableTemplate;
            // just the content host: no box, no focus border, no scroll bars
            var host = new FrameworkElementFactory(typeof(ScrollViewer), "PART_ContentHost");
            host.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
            host.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
            host.SetValue(Control.PaddingProperty, new Thickness(0));
            host.SetValue(UIElement.FocusableProperty, false);
            selectableTemplate = new ControlTemplate(typeof(RichTextBox)) { VisualTree = host };
            return selectableTemplate;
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
                if (v.StartsWith("**")) into.Add(new Bold(new Run(v.Substring(2, v.Length - 4))));
                else if (v.StartsWith("`"))
                    into.Add(new Run(v.Substring(1, v.Length - 2)) { FontFamily = V.F("MonoFont"), FontSize = size - 1.5, Background = V.B("RaisedBrush"), Foreground = V.B("YellowBrush") });
                else
                {
                    var lm = LinkRx.Match(v);
                    into.Add(new Run(lm.Groups[1].Value) { Foreground = V.B("AccentBrush"), ToolTip = lm.Groups[2].Value });
                }
                pos = m.Index + m.Length;
            }
            if (pos < s.Length) into.Add(new Run(s.Substring(pos)));
        }

        public static TextBlock Inline(string s, double size, string brush = "TextBrush")
        {
            var tb = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = size, Foreground = V.B(brush), LineHeight = size * 1.55 };
            AddInlines(tb.Inlines, s, size);
            return tb;
        }

        public static FrameworkElement CodeBlock(string code, string lang)
        {
            var box = new TextBox { Style = V.S("CodeBox"), Text = code, TextWrapping = TextWrapping.NoWrap, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, Foreground = V.B("TextBrush") };
            var copy = V.IconBtn("\uE8C8", "Copy", 12); copy.Width = 26; copy.Height = 26;
            copy.Click += (s, e) => { try { Clipboard.SetText(code); } catch { } };
            var header = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            DockPanel.SetDock(copy, Dock.Right);
            header.Children.Add(copy);
            header.Children.Add(V.T(lang.Length > 0 ? lang : "code", 11, "FaintBrush"));
            var sv = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = box };
            var sp = new StackPanel(); sp.Children.Add(header); sp.Children.Add(sv);
            return new Border { Background = new SolidColorBrush(Color.FromRgb(0x0A, 0x0C, 0x10)), BorderBrush = V.B("LineBrush"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 6, 8, 10), Margin = new Thickness(0, 2, 0, 10), Child = sp };
        }
    }
}
