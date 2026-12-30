// The full-window media viewer: images open over the app and can be zoomed (wheel at the cursor, buttons, double
// click) and moved (drag); videos and sounds play in a player with seek, volume, speed and loop. Left / Right step
// through the other pictures and videos of the chat.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using LibVLCSharp.Shared;

namespace AIHub
{
    public class MediaViewer
    {
        static readonly string[] VideoExt = { ".mp4", ".mov", ".webm", ".mkv", ".avi", ".m4v", ".wmv", ".mpg", ".mpeg", ".gif_video" };
        static readonly string[] AudioExt = { ".mp3", ".wav", ".ogg", ".m4a", ".flac", ".aac", ".opus" };
        public static bool IsVideo(string p) { return VideoExt.Contains((Path.GetExtension(p) ?? "").ToLowerInvariant()); }
        public static bool IsAudio(string p) { return AudioExt.Contains((Path.GetExtension(p) ?? "").ToLowerInvariant()); }
        public static bool IsMedia(string p) { return Hub.IsImage(p) || IsVideo(p) || IsAudio(p); }

        readonly Panel layer;
        readonly Window owner;
        List<string> items = new List<string>();
        int index;
        public bool IsOpen { get { return layer.IsVisible; } }

        // image state
        Border viewport; Image img; Bitmap bmp;
        double s = 1, tx, ty;               // shown transform
        double gs = 1, gtx, gty;            // goal of the tween
        bool tweening;
        Point? dragFrom; Point dragStart; bool dragged;
        TextBlock zoomText, titleText, countText;

        // player state
        static LibVLC vlc; static bool vlcFailed;
        MediaPlayer player;
        Control videoView;
        Slider seek; TextBlock timeText; Button playBtn; bool seeking; bool loop;

        public MediaViewer(Panel layer, Window owner)
        {
            this.layer = layer; this.owner = owner;
            layer.IsVisible = false;
            layer.Background = new SolidColorBrush(Color.FromArgb(0xFF, 0x0B, 0x0C, 0x10));
            layer.Transitions = new Transitions { new DoubleTransition { Property = Visual.OpacityProperty, Duration = TimeSpan.FromMilliseconds(150) } };
        }

        public void Open(string path, IList<string> siblings = null)
        {
            items = (siblings ?? new List<string>()).Where(IsMedia).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            index = items.FindIndex(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
            if (index < 0) { items.Insert(0, path); index = 0; }
            Show();
            layer.Opacity = 0; layer.IsVisible = true; layer.Opacity = 1;
            layer.Focusable = true; layer.Focus();
        }

        public void Close()
        {
            StopPlayer();
            layer.Opacity = 0;
            DispatcherTimer.RunOnce(() => { if (layer.Opacity == 0) { layer.IsVisible = false; layer.Children.Clear(); bmp = null; } }, TimeSpan.FromMilliseconds(160));
        }

        void Step(int d)
        {
            if (items.Count < 2) return;
            index = (index + d + items.Count) % items.Count;
            Show();
        }

        // ------------------------------------------------------------------ layout
        void Show()
        {
            StopPlayer();
            layer.Children.Clear();
            var path = items[index];
            var dock = new DockPanel();

            // top bar: name, position, actions
            var top = new DockPanel { Margin = new Thickness(20, 14, 14, 10) };
            var close = V.IconBtn("close", "Close (Esc)", 15); close.Click += (s, e) => Close();
            DockPanel.SetDock(close, Dock.Right); top.Children.Add(close);
            var reveal = V.IconBtn("folder", "Show in folder", 14); reveal.Click += (s, e) => V.Reveal(path);
            DockPanel.SetDock(reveal, Dock.Right); top.Children.Add(reveal);
            var open = V.IconBtn("open", "Open with the default app", 14); open.Click += (s, e) => V.OpenPath(path);
            DockPanel.SetDock(open, Dock.Right); top.Children.Add(open);
            var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            titleText = V.T(Path.GetFileName(path), 14, "TextBrush", true); titleText.TextTrimming = TextTrimming.CharacterEllipsis;
            countText = V.T((items.Count > 1 ? (index + 1) + " / " + items.Count + "   ·   " : "") + Info(path), 11.5, "FaintBrush");
            names.Children.Add(titleText); names.Children.Add(countText);
            top.Children.Add(names);
            DockPanel.SetDock(top, Dock.Top); dock.Children.Add(top);

            Control body;
            if (Hub.IsImage(path)) body = ImageBody(path, dock);
            else body = PlayerBody(path, dock);

            // previous / next over the sides
            var stage = new Grid();
            stage.Children.Add(body);
            if (items.Count > 1)
            {
                stage.Children.Add(SideArrow("chevron-right", true, () => Step(-1)));
                stage.Children.Add(SideArrow("chevron-right", false, () => Step(1)));
            }
            dock.Children.Add(stage);
            layer.Children.Add(dock);
        }

        Control SideArrow(string icon, bool left, Action go)
        {
            var b = V.IconBtn(icon, left ? "Previous (Left)" : "Next (Right)", 20);
            b.Width = 44; b.Height = 44; b.CornerRadius = new CornerRadius(22);
            b.Background = new SolidColorBrush(Color.FromArgb(0x99, 0x14, 0x17, 0x1E));
            b.HorizontalAlignment = left ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            b.VerticalAlignment = VerticalAlignment.Center;
            b.Margin = new Thickness(16);
            if (left) b.RenderTransform = new ScaleTransform(-1, 1);
            b.Click += (s, e) => go();
            return b;
        }

        static string Info(string path)
        {
            try { return V.FormatSize(new FileInfo(path).Length); } catch { return "file missing"; }
        }

        // ------------------------------------------------------------------ image
        Control ImageBody(string path, DockPanel dock)
        {
            try { using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) bmp = new Bitmap(fs); }
            catch { bmp = null; }
            if (bmp == null) return Center(V.T("Could not open this picture.", 13, "FaintBrush"));
            countText.Text += "   ·   " + bmp.PixelSize.Width + " x " + bmp.PixelSize.Height;

            img = new Image { Source = bmp, Stretch = Stretch.Fill, Width = bmp.Size.Width, Height = bmp.Size.Height,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                RenderTransformOrigin = new RelativePoint(0, 0, RelativeUnit.Absolute) };
            RenderOptions.SetBitmapInterpolationMode(img, BitmapInterpolationMode.HighQuality);
            var canvas = new Canvas();
            canvas.Children.Add(img);
            viewport = new Border { ClipToBounds = true, Background = Brushes.Transparent, Child = canvas, Cursor = new Cursor(StandardCursorType.SizeAll) };
            bool first = true;
            viewport.SizeChanged += (s, e) => { if (first && e.NewSize.Width > 0) { first = false; Fit(false); } };
            viewport.PointerWheelChanged += (s, e) =>
            {
                var p = e.GetPosition(viewport);
                ZoomAt(p, Math.Pow(1.18, e.Delta.Y), false);
                e.Handled = true;
            };
            viewport.PointerPressed += (s, e) =>
            {
                var pt = e.GetCurrentPoint(viewport);
                if (!pt.Properties.IsLeftButtonPressed) return;
                if (e.ClickCount == 2)
                {
                    // double click: fit <-> 100 % at the cursor
                    if (Math.Abs(gs - FitScale()) < 0.01) ZoomAt(pt.Position, 1 / gs, true); else Fit(true);
                    e.Handled = true; return;
                }
                dragFrom = pt.Position; dragStart = pt.Position; dragged = false;
                e.Pointer.Capture(viewport);
            };
            viewport.PointerMoved += (s, e) =>
            {
                if (dragFrom == null) return;
                var p = e.GetPosition(viewport);
                var d = p - dragFrom.Value; dragFrom = p;
                if (Math.Abs(p.X - dragStart.X) + Math.Abs(p.Y - dragStart.Y) > 4) dragged = true;
                gtx += d.X; gty += d.Y; Set(gs, gtx, gty, false);
            };
            viewport.PointerReleased += (s, e) =>
            {
                bool click = dragFrom != null && !dragged;
                dragFrom = null; e.Pointer.Capture(null);
                // a click on the dark around the picture closes the viewer
                if (click && !OnImage(e.GetPosition(viewport))) Close();
            };

            // zoom bar under the picture
            var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 14) };
            var minus = V.IconBtn("minus", "Zoom out (-)", 14); minus.Click += (s, e) => ZoomAt(Middle(), 1 / 1.4, true);
            zoomText = new TextBlock { Width = 56, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontSize = 12, Foreground = V.B("SubBrush") };
            var plus = V.IconBtn("plus", "Zoom in (+)", 14); plus.Click += (s, e) => ZoomAt(Middle(), 1.4, true);
            var fit = V.Btn("Fit", "ghost"); fit.Click += (s, e) => Fit(true); ToolTip.SetTip(fit, "Fit to the window (0)");
            var one = V.Btn("100 %", "ghost"); one.Click += (s, e) => ZoomAt(Middle(), 1 / gs, true); ToolTip.SetTip(one, "Actual size (1)");
            foreach (var c in new Control[] { minus, zoomText, plus, fit, one }) bar.Children.Add(c);
            DockPanel.SetDock(bar, Dock.Bottom); dock.Children.Add(bar);
            return viewport;
        }

        static Control Center(Control c) { c.HorizontalAlignment = HorizontalAlignment.Center; c.VerticalAlignment = VerticalAlignment.Center; return c; }

        Point Middle() { return viewport == null ? new Point() : new Point(viewport.Bounds.Width / 2, viewport.Bounds.Height / 2); }

        bool OnImage(Point p)
        {
            if (bmp == null) return false;
            return p.X >= tx && p.Y >= ty && p.X <= tx + bmp.Size.Width * s && p.Y <= ty + bmp.Size.Height * s;
        }

        double FitScale()
        {
            if (viewport == null || bmp == null) return 1;
            double w = Math.Max(1, viewport.Bounds.Width - 40), h = Math.Max(1, viewport.Bounds.Height - 20);
            return Math.Min(1, Math.Min(w / bmp.Size.Width, h / bmp.Size.Height));
        }

        void Fit(bool animate)
        {
            if (viewport == null || bmp == null) return;
            double f = FitScale();
            Set(f, (viewport.Bounds.Width - bmp.Size.Width * f) / 2, (viewport.Bounds.Height - bmp.Size.Height * f) / 2, animate);
        }

        void ZoomAt(Point p, double factor, bool animate)
        {
            if (bmp == null) return;
            double ns = Math.Max(0.02, Math.Min(32, gs * factor));
            double k = ns / gs;
            Set(ns, p.X - (p.X - gtx) * k, p.Y - (p.Y - gty) * k, animate);
        }

        void Set(double ns, double ntx, double nty, bool animate)
        {
            gs = ns; gtx = ntx; gty = nty;
            if (zoomText != null) zoomText.Text = Math.Round(gs * 100) + " %";
            if (!animate) { s = gs; tx = gtx; ty = gty; Apply(); return; }
            if (tweening) return;
            tweening = true;
            var top = TopLevel.GetTopLevel(owner);
            Action<TimeSpan> frame = null;
            frame = t =>
            {
                // ease toward the goal; stop once close enough
                s += (gs - s) * 0.3; tx += (gtx - tx) * 0.3; ty += (gty - ty) * 0.3;
                bool done = Math.Abs(gs - s) < 0.0005 * gs && Math.Abs(gtx - tx) < 0.3 && Math.Abs(gty - ty) < 0.3;
                if (done) { s = gs; tx = gtx; ty = gty; }
                Apply();
                if (!done && layer.IsVisible) top.RequestAnimationFrame(frame); else tweening = false;
            };
            top.RequestAnimationFrame(frame);
        }

        void Apply()
        {
            if (img == null) return;
            img.RenderTransform = new MatrixTransform(new Matrix(s, 0, 0, s, tx, ty));
        }

        // ------------------------------------------------------------------ video and sound
        static bool EnsureVlc()
        {
            if (vlc != null) return true;
            if (vlcFailed) return false;
            try { Core.Initialize(); vlc = new LibVLC("--no-video-title-show", "--quiet"); return true; }
            catch (Exception) { vlcFailed = true; return false; }
        }

        Control PlayerBody(string path, DockPanel dock)
        {
            if (!EnsureVlc())
            {
                var msg = new StackPanel();
                msg.Children.Add(V.T("The media player could not start" + (Util.IsWindows || Util.IsMac ? "." : ": install VLC (libvlc) to play videos here."), 13, "SubBrush"));
                var b = V.Btn("Open with the default app", "outline", "open"); b.Margin = new Thickness(0, 12, 0, 0); b.Click += (s, e) => V.OpenPath(path);
                msg.Children.Add(b);
                return Center(msg);
            }
            player = new MediaPlayer(vlc);
            bool audio = IsAudio(path);
            Control area;
            if (audio)
            {
                var ic = new Border { Width = 120, Height = 120, CornerRadius = new CornerRadius(60), Background = V.B("AccentSoftBrush"), Child = V.Icon("music", 46, "AccentBrush") };
                ic.Child.HorizontalAlignment = HorizontalAlignment.Center; ic.Child.VerticalAlignment = VerticalAlignment.Center;
                area = Center(ic);
            }
            else
            {
                var vv = new LibVLCSharp.Avalonia.VideoView { MediaPlayer = player, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
                videoView = vv;
                area = new Border { Margin = new Thickness(24, 0, 24, 0), Child = vv };
            }

            // player bar: play, seek, time, volume, speed, loop
            var bar = new DockPanel { Margin = new Thickness(24, 10, 24, 16) };
            playBtn = V.IconBtn("pause", "Play / pause (Space)", 16); playBtn.Click += (s, e) => TogglePlay();
            DockPanel.SetDock(playBtn, Dock.Left); bar.Children.Add(playBtn);
            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            timeText = new TextBlock { FontSize = 12, Foreground = V.B("SubBrush"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 12, 0), MinWidth = 96 };
            right.Children.Add(timeText);
            var mute = V.IconBtn("volume", "Mute (M)", 14);
            mute.Click += (s, e) => { player.Mute = !player.Mute; mute.Opacity = player.Mute ? 0.45 : 1; };
            right.Children.Add(mute);
            var vol = new Slider { Minimum = 0, Maximum = 100, Value = 80, Width = 90, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 12, 0) };
            vol.ValueChanged += (s, e) => { if (player != null) player.Volume = (int)vol.Value; };
            right.Children.Add(vol);
            var speeds = new[] { 0.5, 0.75, 1.0, 1.25, 1.5, 2.0 }; int si = 2;
            var speed = V.Btn("1x", "ghost"); ToolTip.SetTip(speed, "Speed");
            speed.Click += (s, e) => { si = (si + 1) % speeds.Length; player.SetRate((float)speeds[si]); speed.Content = speeds[si] + "x"; };
            right.Children.Add(speed);
            var loopBtn = V.IconBtn("refresh", "Loop", 14); loopBtn.Opacity = 0.45;
            loopBtn.Click += (s, e) => { loop = !loop; loopBtn.Opacity = loop ? 1 : 0.45; };
            right.Children.Add(loopBtn);
            DockPanel.SetDock(right, Dock.Right); bar.Children.Add(right);
            seek = new Slider { Minimum = 0, Maximum = 1000, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
            seek.AddHandler(InputElement.PointerPressedEvent, (s, e) => seeking = true, Avalonia.Interactivity.RoutingStrategies.Tunnel, true);
            seek.AddHandler(InputElement.PointerReleasedEvent, (s, e) => { seeking = false; if (player != null && player.IsSeekable) player.Position = (float)(seek.Value / 1000); }, Avalonia.Interactivity.RoutingStrategies.Tunnel, true);
            bar.Children.Add(seek);
            DockPanel.SetDock(bar, Dock.Bottom); dock.Children.Add(bar);

            var mp = player;
            mp.TimeChanged += (s, e) => Dispatcher.UIThread.Post(() => { if (player != mp) return; UpdateTime(); });
            mp.LengthChanged += (s, e) => Dispatcher.UIThread.Post(() => { if (player != mp) return; UpdateTime(); });
            mp.Playing += (s, e) => Dispatcher.UIThread.Post(() => { if (player == mp) SetPlayIcon(true); });
            mp.Paused += (s, e) => Dispatcher.UIThread.Post(() => { if (player == mp) SetPlayIcon(false); });
            mp.EndReached += (s, e) => Dispatcher.UIThread.Post(() =>
            {
                if (player != mp) return;
                SetPlayIcon(false);
                // libvlc needs a fresh Play after the end, from outside its own event thread
                if (loop) System.Threading.ThreadPool.QueueUserWorkItem(_ => { try { mp.Stop(); mp.Play(); } catch { } });
            });
            mp.Volume = 80;
            var media = new Media(vlc, path, FromType.FromPath);
            mp.Media = media; media.Dispose();
            mp.Play();
            return area;
        }

        void SetPlayIcon(bool playing)
        {
            if (playBtn == null) return;
            playBtn.Content = V.Icon(playing ? "pause" : "play", 16, null);
        }

        static string Clock(long ms)
        {
            if (ms < 0) ms = 0;
            var t = TimeSpan.FromMilliseconds(ms);
            return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
        }

        void UpdateTime()
        {
            if (player == null) return;
            long len = player.Length, now = player.Time;
            timeText.Text = Clock(now) + " / " + Clock(len);
            if (!seeking && len > 0) seek.Value = 1000.0 * now / len;
        }

        void TogglePlay()
        {
            if (player == null) return;
            if (player.IsPlaying) player.Pause();
            else if (player.State == VLCState.Ended || player.State == VLCState.Stopped) System.Threading.ThreadPool.QueueUserWorkItem(_ => { try { player?.Stop(); player?.Play(); } catch { } });
            else player.Play();
        }

        void StopPlayer()
        {
            var mp = player; player = null;
            if (videoView is LibVLCSharp.Avalonia.VideoView vv) vv.MediaPlayer = null;
            videoView = null;
            if (mp == null) return;
            // Stop can block while libvlc tears the video down: never on the UI thread
            System.Threading.ThreadPool.QueueUserWorkItem(_ => { try { mp.Stop(); mp.Dispose(); } catch { } });
        }

        // ------------------------------------------------------------------ keys
        public bool HandleKey(KeyEventArgs e)
        {
            if (!IsOpen) return false;
            switch (e.Key)
            {
                case Key.Escape: Close(); return true;
                case Key.Left: if (player != null && (e.KeyModifiers & KeyModifiers.Shift) != 0) { player.Time = Math.Max(0, player.Time - 5000); return true; } Step(-1); return true;
                case Key.Right: if (player != null && (e.KeyModifiers & KeyModifiers.Shift) != 0) { player.Time = player.Time + 5000; return true; } Step(1); return true;
                case Key.Space: TogglePlay(); return true;
                case Key.M: if (player != null) player.Mute = !player.Mute; return true;
                case Key.OemPlus: case Key.Add: ZoomAt(Middle(), 1.4, true); return true;
                case Key.OemMinus: case Key.Subtract: ZoomAt(Middle(), 1 / 1.4, true); return true;
                case Key.D0: case Key.NumPad0: Fit(true); return true;
                case Key.D1: case Key.NumPad1: ZoomAt(Middle(), 1 / gs, true); return true;
            }
            return false;
        }
    }
}
