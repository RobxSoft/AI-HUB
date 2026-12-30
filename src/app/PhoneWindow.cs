// The Phone window: connect AI Hub to a relay server, show a code to link a phone, list and remove linked phones.
using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace AIHub
{
    public class PhoneWindow : Window
    {
        readonly Hub hub;
        readonly Companion comp;
        readonly TextBox relayBox;
        readonly Button connect, disconnect, linkBtn;
        readonly Avalonia.Controls.Shapes.Ellipse dot;
        readonly TextBlock statusText, codeText, codeHint;
        readonly StackPanel linkedPanel, linkSection, codePanel;
        DispatcherTimer countdown;
        DateTime codeExpires;

        public PhoneWindow(Hub hub)
        {
            this.hub = hub; comp = hub.Companion;
            Title = "Phone"; Width = 520; SizeToContent = SizeToContent.Height; CanResize = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner; ShowInTaskbar = false;
            Background = V.B("SurfaceBrush"); Icon = V.AppIcon();
            V.DarkChrome(this, 0x1F1916);

            var sp = new StackPanel { Margin = new Thickness(24, 20, 24, 20), Spacing = 0 };
            sp.Children.Add(V.T("Your chats on your phone", 17, "TextBrush", true));
            sp.Children.Add(new TextBlock { Text = "Follow and answer your chats from anywhere while this PC is on. AI Hub connects to a relay server (an AI Hub relay on a VPS) and your phone opens the same address.",
                TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Foreground = V.B("SubBrush"), Margin = new Thickness(0, 6, 0, 16) });

            // relay address
            sp.Children.Add(V.T("Relay address", 12, "FaintBrush"));
            var row = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
            connect = V.Btn("Connect", "primary");
            disconnect = V.Btn("Disconnect", "outline");
            var btns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(8, 0, 0, 0) };
            btns.Children.Add(connect); btns.Children.Add(disconnect);
            DockPanel.SetDock(btns, Dock.Right); row.Children.Add(btns);
            relayBox = new TextBox { Watermark = "relay.example.com", Text = string.IsNullOrEmpty(comp.Relay) ? hub.Cfg.companionRelay ?? "" : comp.Relay, VerticalContentAlignment = VerticalAlignment.Center };
            row.Children.Add(relayBox);
            sp.Children.Add(row);

            var st = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(2, 10, 0, 0) };
            dot = new Avalonia.Controls.Shapes.Ellipse { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center };
            statusText = new TextBlock { FontSize = 12.5, Foreground = V.B("SubBrush"), TextWrapping = TextWrapping.Wrap, MaxWidth = 440 };
            st.Children.Add(dot); st.Children.Add(statusText);
            sp.Children.Add(st);

            // link a phone
            linkSection = new StackPanel { Margin = new Thickness(0, 20, 0, 0) };
            linkSection.Children.Add(new Border { Height = 1, Background = V.B("LineBrush"), Margin = new Thickness(0, 0, 0, 16) });
            var lh = new DockPanel();
            linkBtn = V.Btn("Link a phone", "primary", "phone");
            DockPanel.SetDock(linkBtn, Dock.Right); lh.Children.Add(linkBtn);
            lh.Children.Add(new TextBlock { Text = "Linked phones", FontSize = 14, FontWeight = FontWeight.SemiBold, Foreground = V.B("TextBrush"), VerticalAlignment = VerticalAlignment.Center });
            linkSection.Children.Add(lh);

            codePanel = new StackPanel { Margin = new Thickness(0, 14, 0, 4), IsVisible = false };
            codeText = new TextBlock { FontSize = 40, FontWeight = FontWeight.SemiBold, FontFamily = V.F("MonoFont"), Foreground = V.B("TextBrush"), HorizontalAlignment = HorizontalAlignment.Center, LetterSpacing = 6 };
            codeHint = new TextBlock { FontSize = 12.5, Foreground = V.B("SubBrush"), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 8, 0, 0) };
            codePanel.Children.Add(new Border { Background = V.B("CardBrush"), CornerRadius = new CornerRadius(12), Padding = new Thickness(16, 14), Child = new StackPanel { Children = { codeText, codeHint } } });
            linkSection.Children.Add(codePanel);

            linkedPanel = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
            linkSection.Children.Add(linkedPanel);
            sp.Children.Add(linkSection);

            var close = V.Btn("Close", "outline");
            close.Click += (s, e) => Close();
            sp.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0), Children = { close } });
            Content = sp;

            connect.Click += async (s, e) => await DoConnect();
            relayBox.KeyDown += async (s, e) => { if (e.Key == Avalonia.Input.Key.Enter) await DoConnect(); };
            disconnect.Click += (s, e) => { comp.Disconnect(); HideCode(); Refresh(); };
            linkBtn.Click += async (s, e) => await MakeCode();

            Action changed = () => Dispatcher.UIThread.Post(Refresh);
            Action<CompanionDevice> linked = d => Dispatcher.UIThread.Post(() => ShowLinked(d));
            comp.Changed += changed; comp.DeviceLinked += linked;
            Closed += (s, e) => { comp.Changed -= changed; comp.DeviceLinked -= linked; if (countdown != null) countdown.Stop(); };
            Refresh();
            if (comp.Status == "online") _ = comp.RefreshDevices();
        }

        async Task DoConnect()
        {
            connect.IsEnabled = false; relayBox.IsEnabled = false;
            var err = await comp.Connect(relayBox.Text);
            relayBox.IsEnabled = true; connect.IsEnabled = true;
            if (err == null) relayBox.Text = comp.Relay;
            Refresh();
        }

        void Refresh()
        {
            var s = comp.Status;
            dot.Fill = V.B(s == "online" ? "GreenBrush" : s == "connecting" ? "YellowBrush" : s == "error" ? "RedBrush" : "FaintBrush");
            statusText.Text = s == "off" ? "Not connected. Enter the address of your relay and press Connect." : comp.Detail;
            statusText.Foreground = V.B(s == "error" ? "RedBrush" : "SubBrush");
            bool on = s == "online" || s == "connecting";
            disconnect.IsVisible = on || s == "error";
            connect.IsVisible = !on;
            relayBox.IsEnabled = !on;
            linkSection.IsVisible = on;
            linkBtn.IsEnabled = s == "online";
            linkedPanel.Children.Clear();
            if (comp.Devices.Count == 0)
                linkedPanel.Children.Add(new TextBlock { Text = "No phone linked yet.", FontSize = 12.5, Foreground = V.B("FaintBrush") });
            foreach (var d in comp.Devices)
            {
                var dev = d;
                var r = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
                var rm = V.Btn("Remove", "ghost");
                rm.Click += async (o, e) =>
                {
                    if (!await Dialogs.Confirm(this, "Remove " + dev.Name + "? It will need a new code to connect again.", "Phone", "Remove", "Cancel")) return;
                    var err = await comp.Unlink(dev.Id);
                    if (err != null) await Dialogs.Confirm(this, "Could not remove it: " + err, "Phone", "OK", "Close");
                };
                DockPanel.SetDock(rm, Dock.Right); r.Children.Add(rm);
                var icon = V.Icon("phone", 16, "SubBrush"); icon.Margin = new Thickness(0, 0, 10, 0);
                DockPanel.SetDock(icon, Dock.Left); r.Children.Add(icon);
                var t = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                t.Children.Add(V.T(dev.Name ?? "Phone", 13, "TextBrush"));
                DateTime seen;
                t.Children.Add(V.T(DateTime.TryParse(dev.LastSeen, out seen) ? "Last seen " + V.Ago(seen.ToLocalTime()) : "", 11, "FaintBrush"));
                r.Children.Add(t);
                linkedPanel.Children.Add(r);
            }
        }

        async Task MakeCode()
        {
            linkBtn.IsEnabled = false;
            var r = await comp.NewCode();
            linkBtn.IsEnabled = comp.Status == "online";
            codePanel.IsVisible = true;
            if (r[0] == null) { codeText.Text = "—"; codeHint.Text = "Could not get a code: " + r[1]; return; }
            codeText.Text = r[0].Substring(0, 3) + " " + r[0].Substring(3);
            codeText.Foreground = V.B("TextBrush");
            codeExpires = DateTime.Now.AddSeconds(int.Parse(r[1]));
            if (countdown != null) countdown.Stop();
            countdown = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            countdown.Tick += (s, e) => Tick();
            countdown.Start();
            Tick();
        }

        void Tick()
        {
            var left = codeExpires - DateTime.Now;
            var host = new Uri(comp.Relay).Host;
            if (left <= TimeSpan.Zero)
            {
                countdown.Stop();
                codeText.Foreground = V.B("FaintBrush");
                codeHint.Text = "This code expired. Press \"Link a phone\" for a new one.";
                return;
            }
            codeHint.Text = "On your phone, open " + host + " in Safari, tap Share > Add to Home Screen, open AI Hub from the Home Screen and enter this code. Expires in " + (int)left.TotalMinutes + ":" + left.Seconds.ToString("00") + ".";
        }

        void ShowLinked(CompanionDevice d)
        {
            if (countdown != null) countdown.Stop();
            codePanel.IsVisible = true;
            codeText.Text = "Linked";
            codeText.Foreground = V.B("GreenBrush");
            codeHint.Text = (d.Name ?? "Your phone") + " is linked. It shows your chats live whenever AI Hub is open.";
        }

        void HideCode() { if (countdown != null) countdown.Stop(); codePanel.IsVisible = false; }
    }
}
