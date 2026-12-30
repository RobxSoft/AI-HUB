// The chat's "Messages only" switch and the notifications of messages for the user: a bell listing the messages
// agents addressed to the user in every chat (unread first marked), a short pop-up when one arrives, and a jump to
// the message in its chat when either is clicked.
using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace AIHub
{
    public partial class MainWindow
    {
        Button bellBtn, msgOnlyBtn;
        Border bellBadge;
        TextBlock bellCount;
        Flyout bellFlyout;

        // ------------------------------------------------------------ what counts (shared with the phone: core/Notes.cs)
        bool ForUser(ChatItem it) { return Notes.ForUser(hub, it); }
        static bool HiddenInMessagesOnly(ChatItem it) { return Notes.HiddenInMessagesOnly(it); }
        bool IsUnread(string chat, ChatItem it) { return Notes.IsUnread(hub.Cfg, chat, it); }
        List<KeyValuePair<string, ChatItem>> NotesList() { return Notes.List(hub); }
        void SaveCfgQuiet() { try { hub.Cfg.Save(); } catch { } }
        void MarkRead(string chat, ChatItem it) { Notes.MarkRead(hub, chat, it); UpdateBell(); }
        void MarkAllRead() { Notes.MarkAllRead(hub); UpdateBell(); }

        // ------------------------------------------------------------ header controls
        Control BuildHeaderTools()
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };

            msgOnlyBtn = V.Btn("Messages only", "ghost", "chat");
            msgOnlyBtn.Margin = new Thickness(0, 0, 6, 0); msgOnlyBtn.VerticalAlignment = VerticalAlignment.Center;
            ToolTip.SetTip(msgOnlyBtn, "Show only the messages: hide tool steps, status lines and helper starts");
            msgOnlyBtn.Click += (s, e) => { hub.Cfg.messagesOnly = !hub.Cfg.messagesOnly; SaveCfgQuiet(); StyleMsgOnly(); RebuildTimeline(); };
            StyleMsgOnly();
            sp.Children.Add(msgOnlyBtn);

            bellBtn = V.IconBtn("bell", "Messages for you", 15);
            bellBtn.Width = 34; bellBtn.Height = 34;
            bellCount = new TextBlock { FontSize = 10, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            bellBadge = new Border { Background = V.B("AccentStrongBrush"), CornerRadius = new CornerRadius(8), MinWidth = 16, Height = 16, Padding = new Thickness(4, 0),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -3, -5, 0), Child = bellCount, IsVisible = false, IsHitTestVisible = false };
            var bellWrap = new Grid { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) };
            bellWrap.Children.Add(bellBtn); bellWrap.Children.Add(bellBadge);
            bellFlyout = new Flyout { Placement = PlacementMode.BottomEdgeAlignedRight, ShowMode = FlyoutShowMode.Standard };
            bellBtn.Click += (s, e) => { bellFlyout.Content = NotesPanel(); bellFlyout.ShowAt(bellBtn); };
            sp.Children.Add(bellWrap);
            UpdateBell();
            Notes.Changed += () => Dispatcher.UIThread.Post(UpdateBell);
            return sp;
        }

        void StyleMsgOnly()
        {
            if (msgOnlyBtn == null) return;
            bool on = hub.Cfg.messagesOnly;
            V.SetStyle(msgOnlyBtn, on ? "primary" : "ghost");
            Avalonia.Automation.AutomationProperties.SetName(msgOnlyBtn, "Messages only");
        }

        void UpdateBell()
        {
            if (bellBadge == null) return;
            int n = NotesList().Count(x => IsUnread(x.Key, x.Value));
            bellBadge.IsVisible = n > 0;
            bellCount.Text = n > 99 ? "99+" : n.ToString();
            ToolTip.SetTip(bellBtn, n > 0 ? n + " new message" + (n == 1 ? "" : "s") + " for you" : "Messages for you");
        }

        // ------------------------------------------------------------ the list
        Control NotesPanel()
        {
            var notes = NotesList();
            var root = new StackPanel { Width = 400 };
            var head = new DockPanel { Margin = new Thickness(4, 2, 4, 8) };
            var all = V.Btn("Mark all read", "ghost");
            all.Click += (s, e) => { MarkAllRead(); bellFlyout.Content = NotesPanel(); };
            all.IsVisible = notes.Any(x => IsUnread(x.Key, x.Value));
            DockPanel.SetDock(all, Dock.Right); head.Children.Add(all);
            head.Children.Add(new TextBlock { Text = "Messages for you", FontSize = 14, FontWeight = FontWeight.SemiBold, Foreground = V.B("TextBrush"), VerticalAlignment = VerticalAlignment.Center });
            root.Children.Add(head);
            if (notes.Count == 0)
            {
                root.Children.Add(new TextBlock { Text = "No message for you yet. Agents' answers to you show here.", FontSize = 12.5, Foreground = V.B("FaintBrush"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 4, 4, 12) });
                return root;
            }
            var list = new StackPanel();
            foreach (var n in notes) list.Children.Add(NoteRow(n.Key, n.Value, IsUnread(n.Key, n.Value)));
            root.Children.Add(new ScrollViewer { MaxHeight = 520, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = list });
            return root;
        }

        Control NoteRow(string chat, ChatItem it, bool unread)
        {
            var c = hub.Store.Chat(chat);
            var g = new Grid { Margin = new Thickness(0) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            if (unread) g.Children.Add(new Avalonia.Controls.Shapes.Ellipse { Width = 7, Height = 7, Fill = V.B("AccentBrush"), VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(2, 6, 0, 0) });
            var body = new StackPanel(); Grid.SetColumn(body, 1);
            var top = new DockPanel();
            var when = new TextBlock { Text = V.Ago(it.When), FontSize = 11, Foreground = V.B("FaintBrush"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
            DockPanel.SetDock(when, Dock.Right); top.Children.Add(when);
            var who = new StackPanel { Orientation = Orientation.Horizontal };
            who.Children.Add(new TextBlock { Text = it.agent ?? "hub", FontSize = 12.5, FontWeight = FontWeight.SemiBold, Foreground = V.KindBrush(KindOf(it.agent)) });
            who.Children.Add(new TextBlock { Text = "  ·  " + (c != null ? c.name : "?"), FontSize = 12, Foreground = V.B("FaintBrush"), TextTrimming = TextTrimming.CharacterEllipsis });
            top.Children.Add(who);
            body.Children.Add(top);
            body.Children.Add(new TextBlock { Text = Snippet(it), FontSize = 12.5, Foreground = unread ? V.B("TextBrush") : V.B("SubBrush"), TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) });
            g.Children.Add(body);
            var b = new Button { Content = g, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(8, 8, 8, 8), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Cursor = V.Hand, CornerRadius = new CornerRadius(8) };
            Avalonia.Automation.AutomationProperties.SetName(b, (it.agent ?? "hub") + " in " + (c != null ? c.name : "") + ": " + Snippet(it));
            b.Click += (s, e) => { bellFlyout.Hide(); JumpTo(chat, it); };
            return b;
        }

        static string Snippet(ChatItem it)
        {
            var t = (it.text ?? "").Replace("\r", "");
            t = System.Text.RegularExpressions.Regex.Replace(t, @"[#*`>|_]+", "");
            t = System.Text.RegularExpressions.Regex.Replace(t, @"\s+", " ").Trim();
            if (t.Length == 0 && it.files != null && it.files.Count > 0) t = System.IO.Path.GetFileName(it.files[0]);
            return t.Length > 220 ? t.Substring(0, 220) + "…" : t;
        }

        // ------------------------------------------------------------ jump to a message
        void JumpTo(string chat, ChatItem it)
        {
            MarkRead(chat, it);
            if (chat != chatId || focusAgent != null) OpenChat(chat);
            if (hub.Cfg.messagesOnly && HiddenInMessagesOnly(it)) { hub.Cfg.messagesOnly = false; SaveCfgQuiet(); StyleMsgOnly(); RebuildTimeline(); }
            Activate();
            int idx = -1;
            for (int i = 0; i < timeline.Rows.Count; i++) if (((TimelineRow)timeline.Rows[i]).Item.id == it.id) { idx = i; break; }
            if (idx < 0) return;
            timeline.ScrollToRowLater(idx, c => Flash(c));
        }

        static void Flash(Control c)
        {
            // an accent ring and tint around the message (cards paint their own background, so a fill alone hides)
            var cp = c as ContentPresenter;
            if (cp == null) return;
            var accent = ((ISolidColorBrush)V.B("AccentStrongBrush")).Color;
            cp.CornerRadius = new CornerRadius(12);
            cp.Background = V.B("AccentSoftBrush");
            int step = 0;
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
            t.Tick += (s, e) =>
            {
                step++;
                double k = step < 30 ? 1 : Math.Max(0, 1 - (step - 30) / 20.0);   // hold 1.2 s, fade 0.8 s
                cp.BoxShadow = new BoxShadows(new BoxShadow { Spread = 2, Color = Color.FromArgb((byte)(255 * k), accent.R, accent.G, accent.B) });
                cp.Opacity = 1;
                if (k <= 0) { t.Stop(); cp.BoxShadow = default(BoxShadows); cp.Background = null; }
                else if (step >= 30) cp.Background = new SolidColorBrush(((ISolidColorBrush)V.B("AccentSoftBrush")).Color, k);
            };
            t.Start();
        }

        // ------------------------------------------------------------ pop-up when a message for the user arrives
        void OnNoteArrived(string chat, ChatItem it)
        {
            UpdateBell();
            if (Seen(chat) && timeline.AtBottom()) { MarkRead(chat, it); return; }   // already on screen
            ShowToast(chat, it);
        }

        void ShowToast(string chat, ChatItem it)
        {
            var c = hub.Store.Chat(chat);
            var sp = new StackPanel();
            var top = new StackPanel { Orientation = Orientation.Horizontal };
            var ic = V.Icon("bell", 12, "AccentBrush"); ic.Margin = new Thickness(0, 0, 8, 0); top.Children.Add(ic);
            top.Children.Add(new TextBlock { Text = it.agent ?? "hub", FontSize = 12.5, FontWeight = FontWeight.SemiBold, Foreground = V.KindBrush(KindOf(it.agent)) });
            top.Children.Add(new TextBlock { Text = "  ·  " + (c != null ? c.name : ""), FontSize = 12, Foreground = V.B("FaintBrush") });
            sp.Children.Add(top);
            sp.Children.Add(new TextBlock { Text = Snippet(it), FontSize = 12.5, Foreground = V.B("TextBrush"), TextWrapping = TextWrapping.Wrap, MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 4, 0, 0) });
            var card = new Border
            {
                Child = sp, Width = 340, Background = V.B("RaisedBrush"), BorderBrush = V.B("LineStrongBrush"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12),
                Padding = new Thickness(14, 11), Margin = new Thickness(0, 8, 0, 0), Cursor = V.Hand,
                BoxShadow = new BoxShadows(new BoxShadow { OffsetY = 6, Blur = 24, Color = Color.FromArgb(0x70, 0, 0, 0) })
            };
            ToolTip.SetTip(card, "Open this message");
            DispatcherTimer timer = null;
            Action close = () => { if (timer != null) timer.Stop(); toastStack.Children.Remove(card); };
            card.PointerPressed += (s, e) => { close(); JumpTo(chat, it); e.Handled = true; };
            toastStack.Children.Add(card);
            while (toastStack.Children.Count > 3) toastStack.Children.RemoveAt(0);
            V.FadeIn(card);
            timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
            timer.Tick += (s, e) => { if (card.IsPointerOver) return; close(); };
            timer.Start();
        }

        readonly StackPanel toastStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 24, 44) };
    }
}
