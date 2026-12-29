using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Path = System.IO.Path;

namespace AIHub
{
    public class MainWindow : Window
    {
        readonly Hub hub;
        string chatId;              // current chat
        string focusAgent;          // agent selected in the chat header (filters timeline, shown in right panel)
        string target = "new:claude";  // composer target: new:claude | new:gpt | agent name
        readonly List<string> attachments = new List<string>();
        readonly HashSet<string> collapsed = new HashSet<string>();

        // sidebar
        readonly StackPanel projectsPanel = new StackPanel();
        readonly TextBlock hubLine = new TextBlock();
        // center
        readonly TextBlock chatTitle = new TextBlock(), chatSub = new TextBlock();
        readonly WrapPanel chips = new WrapPanel();
        // the chat: a virtualized list of TimelineRow, so only the messages on screen are built and laid out
        readonly LazyList timeline = new LazyList(new Thickness(28, 18, 28, 8), 880);
        ScrollViewer timelineScroll { get { return timeline.Scroller; } }
        class TimelineRow { public ChatItem Item; public bool Grouped; public bool Fresh; }
        readonly HashSet<int> expandedItems = new HashSet<int>();   // long messages the user opened in full
        readonly StackPanel workingRow = new StackPanel { Orientation = Orientation.Horizontal };
        readonly Border emptyState = new Border();
        // composer
        readonly TextBox input = new TextBox();
        readonly TextBlock placeholder = new TextBlock();
        readonly WrapPanel attachPanel = new WrapPanel();
        readonly Button targetBtn = new Button();
        readonly TextBox nameBox = new TextBox();
        readonly Button modelBtn = new Button();
        readonly Popup mentionPopup = new Popup();
        readonly StackPanel mentionList = new StackPanel();
        List<Agent> mentionItems = new List<Agent>();
        int mentionSel;
        int mentionStart = -1;
        string lastMentionQuery;
        TextBlock composerHint;
        readonly Popup modelPopup = new Popup();
        // The model picked for new agents of each kind ("" = default); kept while the app runs
        static readonly Dictionary<string, string> chosenModel = new Dictionary<string, string> { { "claude", "" }, { "gpt", "" } };
        static readonly Dictionary<string, string> chosenEffort = new Dictionary<string, string> { { "claude", "" }, { "gpt", "high" } };
        readonly Popup targetPopup = new Popup();
        // right panel
        readonly ColumnDefinition rightCol = new ColumnDefinition { Width = new GridLength(430), MinWidth = 0 };
        readonly RadioButton tabAgent = new RadioButton(), tabFiles = new RadioButton();
        readonly Grid agentPane = new Grid(), filesPane = new Grid();
        readonly StackPanel agentHeader = new StackPanel();
        readonly StackPanel rawPanel = new StackPanel();
        readonly ScrollViewer rawScroll = new ScrollViewer();
        readonly ListBox fileList = new ListBox();
        readonly ContentControl preview = new ContentControl();
        readonly TextBlock previewTitle = new TextBlock(), liveBadge = new TextBlock(), filesHeader = new TextBlock();
        string previewPath;
        FileSystemWatcher watcher;
        readonly DispatcherTimer fsDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        readonly HashSet<string> changedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, List<Action>> liveImages = new Dictionary<string, List<Action>>(StringComparer.OrdinalIgnoreCase);
        // bookkeeping for grouping consecutive agent items
        string lastAgentInTimeline; DateTime lastAgentTime;
        readonly Dictionary<string, TextBlock> chatBadges = new Dictionary<string, TextBlock>();

        public MainWindow(Hub h)
        {
            hub = h;
            Title = "AI Hub";
            Width = 1440; Height = 900; MinWidth = 980; MinHeight = 620;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = V.B("BgBrush"); Foreground = V.B("TextBrush");
            FontFamily = V.F("UiFont"); FontSize = 13;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            UseLayoutRounding = true; SnapsToDevicePixels = true;
            V.DarkChrome(this);
            Icon = AppIcon();

            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition());
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(28) });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(264) });
            root.ColumnDefinitions.Add(new ColumnDefinition { MinWidth = 480 });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            root.ColumnDefinitions.Add(rightCol);

            var side = BuildSidebar(); root.Children.Add(side);
            var center = BuildCenter(); Grid.SetColumn(center, 1); root.Children.Add(center);
            var split = new GridSplitter { Width = 1, HorizontalAlignment = HorizontalAlignment.Stretch, ResizeBehavior = GridResizeBehavior.PreviousAndNext, Cursor = Cursors.SizeWE };
            Grid.SetColumn(split, 2); root.Children.Add(split);
            var right = BuildRight(); Grid.SetColumn(right, 3); root.Children.Add(right);
            var status = BuildStatus(); Grid.SetRow(status, 1); Grid.SetColumnSpan(status, 4); root.Children.Add(status);
            Content = root;

            AllowDrop = true;
            // Preview (tunnelling) events: the text boxes would otherwise take the drag first and refuse files.
            DragEventHandler over = (s, e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop)) { e.Effects = DragDropEffects.Copy; e.Handled = true; } };
            PreviewDragEnter += over; PreviewDragOver += over;
            PreviewDrop += (s, e) =>
            {
                var f = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (f == null) return;
                e.Handled = true;
                foreach (var p in f) AddAttachment(p);
                input.Focus();
            };

            hub.ChatItemAdded += (c, it) => Ui(() => OnItem(c, it));
            hub.ChatItemChanged += (c, it) => Ui(() => { if (c == chatId) RefreshItemRow(it); });
            hub.MessagesRead += ids => Ui(() => RefreshMessages(ids));
            hub.AgentChanged += a => Ui(() => OnAgentChanged(a));
            hub.AgentOutput += (a, l) => Ui(() => { if (a.Name == focusAgent && tabAgent.IsChecked == true) AppendRaw(l, true); });
            hub.HubLog += s => Ui(UpdateStatus);
            hub.UiCommand += (op, arg) => Ui(() =>
            {
                if (op == "focus") { var a = hub.Find(arg); focusAgent = a != null ? a.Name : null; if (a != null && a.ChatId != chatId) OpenChat(a.ChatId); focusAgent = a != null ? a.Name : null; RebuildChips(); RebuildTimeline(); ShowAgentPane(); tabAgent.IsChecked = true; }
                else if (op == "preview") { tabFiles.IsChecked = true; ShowPreview(arg); }
                else if (op == "files") { tabFiles.IsChecked = true; }
                else if (op == "settings") { OpenSettings(); }
                else if (op == "target") { SetTarget(arg); }
                else if (op == "compose") { input.Focus(); input.Text = arg ?? ""; input.CaretIndex = input.Text.Length; }
                else if (op == "submit") { Submit(); }
                else if (op == "models") { BuildModelPopup(); modelPopup.IsOpen = true; }
                else if (op == "chat") { focusAgent = null; OpenChat(arg); }
                else if (op == "scroll") { double y; if (arg == "end") timeline.ScrollToEndLater(); else if (double.TryParse(arg, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out y)) timelineScroll.ScrollToVerticalOffset(y * timelineScroll.ScrollableHeight); }
                else if (op == "update-check") { CheckForUpdates(arg != "loud"); }
            });
            fsDebounce.Tick += (s, e) => { fsDebounce.Stop(); OnFilesChanged(); };
            var tick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) }; tick.Tick += (s, e) => UpdateStatus(); tick.Start();

            Loaded += (s, e) =>
            {
                RebuildSidebar();
                var first = hub.Store.Projects.SelectMany(p => p.chats).FirstOrDefault();
                if (first != null) OpenChat(first.id);
                UpdateStatus();
                input.Focus();
                if (!hub.Cfg.skipUpdateCheck) CheckForUpdates(true);
            };
            Closing += (s, e) =>
            {
                if (!updating && hub.Agents.Any(a => a.Active) && MessageBox.Show(this, "Agents are still running. Stop them and quit?", "AI Hub", MessageBoxButton.YesNo) != MessageBoxResult.Yes) { e.Cancel = true; return; }
                hub.Shutdown();
            };
        }

        void Ui(Action a) { Dispatcher.BeginInvoke(a); }

        // =================================================================== updates
        readonly Border updateBar = new Border { Visibility = Visibility.Collapsed, Background = V.B("AccentSoftBrush"), CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 0, 0, 8) };
        bool updating;

        async void CheckForUpdates(bool quiet)
        {
            var info = await Updater.CheckAsync();
            if (info.Error != null) { hub.Log("Update check skipped: " + info.Error); if (!quiet) MessageBox.Show(this, "Could not check for updates: " + info.Error, "AI Hub"); return; }
            hub.Log(info.Behind > 0 ? "Update available: " + info.Behind + " change(s) on " + info.Upstream : "AI Hub is up to date with " + info.Upstream);
            if (info.Behind == 0) { updateBar.Visibility = Visibility.Collapsed; if (!quiet) MessageBox.Show(this, "AI Hub is up to date.", "AI Hub"); return; }
            var sp = new StackPanel();
            sp.Children.Add(V.T("Update available", 13, "AccentBrush", true));
            sp.Children.Add(new TextBlock { Text = info.Behind + (info.Behind == 1 ? " new change" : " new changes") + " on " + info.Upstream, FontSize = 11, Foreground = V.B("FaintBrush"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 8) });
            var go = V.Btn("Update and restart", "PrimaryButton", "\uE895"); go.HorizontalAlignment = HorizontalAlignment.Left;
            go.ToolTip = string.Join("\n", info.Changes.Select(c => "• " + c));
            go.Click += (s, e) => ApplyUpdate();
            sp.Children.Add(go);
            updateBar.Child = sp;
            updateBar.Visibility = Visibility.Visible;
        }

        void ApplyUpdate()
        {
            var running = hub.Agents.Count(a => a.Active);
            var q = running > 0 ? running + " agent(s) are running and will be stopped. Update and restart AI Hub now?" : "Pull the new version, rebuild and restart AI Hub?";
            if (MessageBox.Show(this, q, "AI Hub update", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            try { Updater.StartUpdate(); }
            catch (Exception ex) { MessageBox.Show(this, "Could not start update.ps1: " + ex.Message, "AI Hub"); return; }
            hub.Log("Update started: AI Hub closes, update.ps1 pulls, rebuilds and restarts it (log: %APPDATA%\\AI-Hub\\update.log).");
            updating = true;
            Close();
        }

        static ImageSource AppIcon()
        {
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(0xE5, 0x93, 0x66)), null, new Point(22, 32), 16, 16);
                dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(0xE0, 0x56, 0xC6, 0x95)), null, new Point(42, 32), 16, 16);
            }
            var bmp = new RenderTargetBitmap(64, 64, 96, 96, PixelFormats.Pbgra32); bmp.Render(dv); return bmp;
        }

        // =================================================================== sidebar
        FrameworkElement BuildSidebar()
        {
            var dock = new DockPanel { Background = V.B("SidebarBrush") };
            var brand = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(18, 18, 18, 18) };
            var logo = new Grid { Width = 30, Height = 22, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
            logo.Children.Add(new Ellipse { Width = 18, Height = 18, Fill = V.B("ClaudeBrush"), HorizontalAlignment = HorizontalAlignment.Left });
            logo.Children.Add(new Ellipse { Width = 18, Height = 18, Fill = V.B("GptBrush"), HorizontalAlignment = HorizontalAlignment.Right, Opacity = 0.9 });
            brand.Children.Add(logo);
            var bt = new StackPanel();
            bt.Children.Add(new TextBlock { Text = "AI Hub", FontFamily = V.F("DisplayFont"), FontSize = 17, FontWeight = FontWeights.SemiBold });
            bt.Children.Add(V.T("Claude and GPT, working together", 11, "FaintBrush"));
            brand.Children.Add(bt);
            DockPanel.SetDock(brand, Dock.Top); dock.Children.Add(brand);

            var secHead = new DockPanel { Margin = new Thickness(18, 4, 10, 6) };
            var addProj = V.IconBtn("\uE710", "New project", 12); addProj.Width = 26; addProj.Height = 26;
            addProj.Click += (s, e) => NewProject();
            DockPanel.SetDock(addProj, Dock.Right); secHead.Children.Add(addProj);
            secHead.Children.Add(new TextBlock { Text = "PROJECTS", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = V.B("FaintBrush"), VerticalAlignment = VerticalAlignment.Center });
            DockPanel.SetDock(secHead, Dock.Top); dock.Children.Add(secHead);

            var foot = new StackPanel { Margin = new Thickness(10, 8, 10, 12) };
            var bSettings = V.Btn("Settings and MCP servers", "GhostButton", "\uE713"); bSettings.HorizontalAlignment = HorizontalAlignment.Stretch; bSettings.HorizontalContentAlignment = HorizontalAlignment.Left;
            bSettings.Click += (s, e) => OpenSettings();
            var bStop = V.Btn("Stop all agents", "GhostButton", "\uE71A"); bStop.HorizontalContentAlignment = HorizontalAlignment.Left;
            bStop.Click += (s, e) => { if (MessageBox.Show(this, "Stop every agent started by AI Hub?", "AI Hub", MessageBoxButton.YesNo) == MessageBoxResult.Yes) hub.StopAll(); };
            var bLogs = V.Btn("Open logs folder", "GhostButton", "\uE838"); bLogs.HorizontalContentAlignment = HorizontalAlignment.Left;
            bLogs.Click += (s, e) => OpenPath(hub.LogDir);
            foot.Children.Add(updateBar);
            foreach (var b in new[] { bSettings, bStop, bLogs }) { ((StackPanel)b.Content).HorizontalAlignment = HorizontalAlignment.Left; foot.Children.Add(b); }
            DockPanel.SetDock(foot, Dock.Bottom); dock.Children.Add(foot);
            var sep = new Border { Height = 1, Background = V.B("LineBrush"), Margin = new Thickness(14, 0, 14, 0) };
            DockPanel.SetDock(sep, Dock.Bottom); dock.Children.Add(sep);

            var sv = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = projectsPanel, Padding = new Thickness(8, 0, 8, 8) };
            dock.Children.Add(sv);
            return new Border { BorderBrush = V.B("LineBrush"), BorderThickness = new Thickness(0, 0, 1, 0), Child = dock };
        }

        void RebuildSidebar()
        {
            projectsPanel.Children.Clear();
            chatBadges.Clear();
            foreach (var p in hub.Store.Projects.ToList())
            {
                var proj = p;
                bool isCollapsed = collapsed.Contains(p.id);
                var row = SideRow(isCollapsed ? "\uE76C" : "\uE70D", proj.name, true, false);
                var plus = V.IconBtn("\uE710", "New chat in this project", 11); plus.Width = 24; plus.Height = 24; plus.Opacity = 0;
                plus.Click += (s, e) => { var c = hub.Store.CreateChat(proj.id, "Chat " + (proj.chats.Count + 1)); collapsed.Remove(proj.id); RebuildSidebar(); OpenChat(c.id); e.Handled = true; };
                ((DockPanel)row.Child).Children.Insert(0, plus); DockPanel.SetDock(plus, Dock.Right);
                row.MouseEnter += (s, e) => plus.Opacity = 1; row.MouseLeave += (s, e) => plus.Opacity = 0;
                row.MouseLeftButtonUp += (s, e) => { if (collapsed.Contains(proj.id)) collapsed.Remove(proj.id); else collapsed.Add(proj.id); RebuildSidebar(); };
                row.ContextMenu = V.Menu("New chat", (Action)(() => { var c = hub.Store.CreateChat(proj.id, "Chat " + (proj.chats.Count + 1)); RebuildSidebar(); OpenChat(c.id); }),
                    "Rename project", (Action)(() => { var n = Dialogs.Ask(this, "Rename project", "Name", proj.name); if (n != null) { hub.Store.Rename(proj.id, n); RebuildSidebar(); RefreshHeader(); } }),
                    "Open project folder", (Action)(() => OpenPath(proj.folder)),
                    "Delete project", (Action)(() => DeleteProject(proj)));
                projectsPanel.Children.Add(row);
                if (isCollapsed) continue;
                foreach (var c in proj.chats.ToList())
                {
                    var chat = c;
                    var cr = SideRow("\uE8BD", chat.name, false, chat.id == chatId);
                    var badge = new TextBlock { FontSize = 11, Foreground = V.B("AccentBrush"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 4, 0) };
                    ((DockPanel)cr.Child).Children.Insert(0, badge); DockPanel.SetDock(badge, Dock.Right);
                    chatBadges[chat.id] = badge;
                    cr.MouseLeftButtonUp += (s, e) => OpenChat(chat.id);
                    cr.ContextMenu = V.Menu("Rename chat", (Action)(() => { var n = Dialogs.Ask(this, "Rename chat", "Name", chat.name); if (n != null) { hub.Store.Rename(chat.id, n); RebuildSidebar(); RefreshHeader(); } }),
                        "Delete chat", (Action)(() => DeleteChat(chat.id)));
                    projectsPanel.Children.Add(cr);
                }
            }
            UpdateBadges();
        }

        Border SideRow(string glyph, string text, bool project, bool selected)
        {
            var dp = new DockPanel { LastChildFill = true };
            var ic = V.Icon(glyph, project ? 10 : 13, selected ? "AccentBrush" : "FaintBrush");
            ic.Width = 18; ic.Margin = new Thickness(0, 0, 8, 0);
            DockPanel.SetDock(ic, Dock.Left);
            dp.Children.Add(ic);
            var t = V.T(text, 13, selected ? "TextBrush" : project ? "TextBrush" : "SubBrush", project || selected);
            t.VerticalAlignment = VerticalAlignment.Center;
            dp.Children.Add(t);
            var b = new Border
            {
                Child = dp, Padding = new Thickness(project ? 10 : 30, 7, 6, 7), CornerRadius = new CornerRadius(8), Cursor = Cursors.Hand,
                Background = selected ? V.B("AccentSoftBrush") : Brushes.Transparent, Margin = new Thickness(0, project ? 6 : 1, 0, 0)
            };
            if (!selected)
            {
                b.MouseEnter += (s, e) => b.Background = V.B("CardBrush");
                b.MouseLeave += (s, e) => b.Background = Brushes.Transparent;
            }
            return b;
        }

        void UpdateBadges()
        {
            foreach (var kv in chatBadges)
            {
                int n = hub.AgentsOf(kv.Key).Count(a => a.Status == "running" || a.Status == "queued");
                kv.Value.Text = n > 0 ? "● " + n : "";
            }
        }

        void NewProject()
        {
            var r = Dialogs.NewProject(this, hub.Cfg.workDir);
            if (r == null) return;
            var p = hub.Store.CreateProject(r.Item1, r.Item2);
            var c = hub.Store.CreateChat(p.id, "Chat 1");
            RebuildSidebar(); OpenChat(c.id);
        }

        void DeleteChat(string id)
        {
            if (hub.AgentsOf(id).Any(a => a.Active)) { MessageBox.Show(this, "Stop the running agents in this chat first.", "AI Hub"); return; }
            if (MessageBox.Show(this, "Delete this chat and its history? Files in the project folder are kept.", "AI Hub", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            hub.Store.DeleteChat(id);
            if (chatId == id) { chatId = null; var f = hub.Store.Projects.SelectMany(p => p.chats).FirstOrDefault(); if (f != null) OpenChat(f.id); else ClearChat(); }
            RebuildSidebar();
        }

        void DeleteProject(Project p)
        {
            if (p.chats.Any(c => hub.AgentsOf(c.id).Any(a => a.Active))) { MessageBox.Show(this, "Stop the running agents in this project first.", "AI Hub"); return; }
            if (MessageBox.Show(this, "Remove project \"" + p.name + "\" and its chats from AI Hub? The folder on disk is NOT deleted.", "AI Hub", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            bool cur = p.chats.Any(c => c.id == chatId);
            hub.Store.DeleteProject(p.id);
            if (cur) { chatId = null; var f = hub.Store.Projects.SelectMany(x => x.chats).FirstOrDefault(); if (f != null) OpenChat(f.id); else ClearChat(); }
            RebuildSidebar();
        }

        // =================================================================== center
        FrameworkElement BuildCenter()
        {
            var g = new Grid { Background = V.B("BgBrush") };
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition());
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // header
            var head = new DockPanel { Margin = new Thickness(28, 16, 18, 10) };
            var pane = V.IconBtn("\uE8A0", "Show or hide the side panel");
            pane.Click += (s, e) => rightCol.Width = rightCol.Width.Value < 10 ? new GridLength(430) : new GridLength(0);
            DockPanel.SetDock(pane, Dock.Right); head.Children.Add(pane);
            var titles = new StackPanel();
            chatTitle.FontFamily = V.F("DisplayFont"); chatTitle.FontSize = 20; chatTitle.FontWeight = FontWeights.SemiBold;
            chatSub.FontSize = 12; chatSub.Foreground = V.B("FaintBrush"); chatSub.Cursor = Cursors.Hand; chatSub.Margin = new Thickness(0, 2, 0, 0);
            chatSub.MouseLeftButtonUp += (s, e) => { var p = hub.Store.ProjectOfChat(chatId); if (p != null) OpenPath(p.folder); };
            chatSub.ToolTip = "Open the project folder";
            titles.Children.Add(chatTitle); titles.Children.Add(chatSub);
            head.Children.Add(titles);
            var headWrap = new StackPanel();
            headWrap.Children.Add(head);
            chips.Margin = new Thickness(26, 0, 18, 10);
            headWrap.Children.Add(chips);
            headWrap.Children.Add(new Border { Height = 1, Background = V.B("LineBrush") });
            g.Children.Add(headWrap);

            // timeline
            timeline.Build = row => BuildRow((TimelineRow)row);
            var tlWrap = new DockPanel();
            workingRow.MaxWidth = 880; workingRow.Margin = new Thickness(28, 0, 28, 16); workingRow.HorizontalAlignment = HorizontalAlignment.Stretch;
            DockPanel.SetDock(workingRow, Dock.Bottom); tlWrap.Children.Add(workingRow);
            tlWrap.Children.Add(timeline);
            Grid.SetRow(tlWrap, 1); g.Children.Add(tlWrap);

            // empty state
            var es = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 460 };
            var eg = new Grid { Width = 56, Height = 40, Margin = new Thickness(0, 0, 0, 18) };
            eg.Children.Add(new Ellipse { Width = 36, Height = 36, Fill = V.B("ClaudeBrush"), HorizontalAlignment = HorizontalAlignment.Left, Opacity = 0.85 });
            eg.Children.Add(new Ellipse { Width = 36, Height = 36, Fill = V.B("GptBrush"), HorizontalAlignment = HorizontalAlignment.Right, Opacity = 0.75 });
            es.Children.Add(eg);
            es.Children.Add(new TextBlock { Text = "Start a conversation", FontFamily = V.F("DisplayFont"), FontSize = 22, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center });
            var et = V.Wrap("Pick Claude or GPT below and describe the task. Agents in this chat share the same MCP tools, can message each other, start helpers, and show you the files they make.", 13.5, "SubBrush");
            et.TextAlignment = TextAlignment.Center; et.Margin = new Thickness(0, 8, 0, 0);
            es.Children.Add(et);
            emptyState.Child = es; emptyState.IsHitTestVisible = false;
            Grid.SetRow(emptyState, 1); g.Children.Add(emptyState);

            // composer
            var comp = BuildComposer();
            Grid.SetRow(comp, 2); g.Children.Add(comp);
            return g;
        }

        FrameworkElement BuildComposer()
        {
            var card = new Border
            {
                Background = V.B("CardBrush"), BorderBrush = V.B("LineStrongBrush"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14),
                Padding = new Thickness(14, 10, 10, 10), MaxWidth = 880, Margin = new Thickness(28, 6, 28, 18),
                Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 24, ShadowDepth = 4, Opacity = 0.35, Color = Colors.Black }
            };
            var sp = new StackPanel();
            attachPanel.Margin = new Thickness(0, 0, 0, 4);
            sp.Children.Add(attachPanel);

            var inputGrid = new Grid();
            input.Style = V.S("BareTextBox"); input.AcceptsReturn = true; input.TextWrapping = TextWrapping.Wrap; input.MinHeight = 46; input.MaxHeight = 220;
            input.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            input.PreviewKeyDown += OnInputKey;
            input.TextChanged += (s, e) => UpdateMentions();
            input.SelectionChanged += (s, e) => UpdateMentions();
            input.LostKeyboardFocus += (s, e) => { if (!mentionPopup.IsKeyboardFocusWithin && !mentionPopup.IsMouseOver) mentionPopup.IsOpen = false; };
            mentionPopup.PlacementTarget = input; mentionPopup.Placement = PlacementMode.Top; mentionPopup.StaysOpen = true; mentionPopup.AllowsTransparency = true;
            mentionPopup.Child = new Border
            {
                Background = V.B("RaisedBrush"), BorderBrush = V.B("LineStrongBrush"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(6), Margin = new Thickness(0, 0, 0, 8),
                Child = new ScrollViewer { MaxHeight = 320, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = mentionList }
            };
            input.TextChanged += (s, e) => placeholder.Visibility = input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            placeholder.Text = "Describe a task for a new agent...";
            placeholder.Foreground = V.B("FaintBrush"); placeholder.FontSize = 14; placeholder.Margin = new Thickness(4, 3, 0, 0); placeholder.IsHitTestVisible = false;
            inputGrid.Children.Add(input); inputGrid.Children.Add(placeholder);
            sp.Children.Add(inputGrid);

            var bar = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
            var send = V.Btn("Send", "PrimaryButton", "\uE724");
            send.Click += (s, e) => Submit();
            DockPanel.SetDock(send, Dock.Right); bar.Children.Add(send);
            var hint = composerHint = V.T("Enter to send  ·  Shift+Enter for a new line", 11, "FaintBrush");
            hint.Margin = new Thickness(0, 0, 12, 0); hint.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(hint, Dock.Right); bar.Children.Add(hint);

            targetBtn.Style = V.S("OutlineButton"); targetBtn.Padding = new Thickness(10, 5, 10, 5);
            targetBtn.Click += (s, e) => { BuildTargetPopup(); targetPopup.IsOpen = true; };
            targetPopup.PlacementTarget = targetBtn; targetPopup.Placement = PlacementMode.Top; targetPopup.StaysOpen = false; targetPopup.AllowsTransparency = true; targetPopup.PopupAnimation = PopupAnimation.Fade;
            DockPanel.SetDock(targetBtn, Dock.Left); bar.Children.Add(targetBtn);
            nameBox.Width = 150; nameBox.Margin = new Thickness(8, 0, 0, 0); nameBox.Padding = new Thickness(8, 5, 8, 5);
            nameBox.ToolTip = "Agent name (optional)";
            var nameWrap = new Grid(); nameWrap.Children.Add(nameBox);
            var namePh = new TextBlock { Text = "name (optional)", Foreground = V.B("FaintBrush"), Margin = new Thickness(18, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
            nameBox.TextChanged += (s, e) => namePh.Visibility = nameBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            nameWrap.Children.Add(namePh);
            DockPanel.SetDock(nameWrap, Dock.Left); bar.Children.Add(nameWrap);
            modelBtn.Style = V.S("OutlineButton"); modelBtn.Padding = new Thickness(10, 5, 10, 5); modelBtn.Margin = new Thickness(8, 0, 0, 0);
            modelBtn.ToolTip = "Model for the new agent";
            modelBtn.Click += (s, e) => { BuildModelPopup(); modelPopup.IsOpen = true; };
            modelPopup.PlacementTarget = modelBtn; modelPopup.Placement = PlacementMode.Top; modelPopup.StaysOpen = false; modelPopup.AllowsTransparency = true; modelPopup.PopupAnimation = PopupAnimation.Fade;
            DockPanel.SetDock(modelBtn, Dock.Left); bar.Children.Add(modelBtn);
            var attach = V.IconBtn("\uE723", "Attach images or files"); attach.Margin = new Thickness(6, 0, 0, 0);
            attach.Click += (s, e) =>
            {
                var d = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = "Attach files" };
                if (d.ShowDialog(this) == true) foreach (var f in d.FileNames) AddAttachment(f);
            };
            DockPanel.SetDock(attach, Dock.Left); bar.Children.Add(attach);
            bar.Children.Add(new Border());
            sp.Children.Add(bar);
            card.Child = sp;
            card.MouseLeftButtonDown += (s, e) => input.Focus();
            SetTarget("new:claude");
            return card;
        }

        void BuildTargetPopup()
        {
            var list = new StackPanel();
            Action<string, string, string, string> add = (key, glyphKind, title, sub) =>
            {
                var row = new DockPanel { Margin = new Thickness(0) };
                var av = V.Avatar(glyphKind, 24); ((FrameworkElement)av).Margin = new Thickness(0, 0, 10, 0);
                DockPanel.SetDock(av, Dock.Left); row.Children.Add(av);
                var tx = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                tx.Children.Add(V.T(title, 13, "TextBrush", true));
                if (sub != null) tx.Children.Add(V.T(sub, 11, "FaintBrush"));
                row.Children.Add(tx);
                var b = new Button { Style = V.S("GhostButton"), Content = row, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(8, 6, 12, 6), MinWidth = 260 };
                b.HorizontalContentAlignment = HorizontalAlignment.Left;
                b.Click += (s, e) => { SetTarget(key); targetPopup.IsOpen = false; input.Focus(); };
                list.Children.Add(b);
            };
            list.Children.Add(Label("START A NEW AGENT"));
            add("new:claude", "claude", "New Claude agent", "Claude Code, your Claude login");
            add("new:gpt", "gpt", "New GPT agent", "Codex CLI, your ChatGPT login");
            var ag = chatId == null ? new List<Agent>() : hub.AgentsOf(chatId);
            if (ag.Count > 0)
            {
                list.Children.Add(Label("MESSAGE AN AGENT IN THIS CHAT"));
                foreach (var a in ag) add(a.Name, a.Kind, a.Name, a.KindLabel + "  ·  " + a.Status);
            }
            var others = hub.Agents.Where(a => a.ChatId != chatId).GroupBy(a => a.ChatId).ToList();
            foreach (var g in others)
            {
                list.Children.Add(Label(hub.WhereOf(g.Key).ToUpperInvariant()));
                foreach (var a in g) add(a.Name, a.Kind, a.Name, a.KindLabel + "  ·  " + a.Status);
            }
            targetPopup.Child = new Border
            {
                Background = V.B("RaisedBrush"), BorderBrush = V.B("LineStrongBrush"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(6), Margin = new Thickness(0, 0, 0, 6),
                Child = new ScrollViewer { MaxHeight = 420, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = list }
            };
        }

        static TextBlock Label(string t) { return new TextBlock { Text = t, FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = V.B("FaintBrush"), Margin = new Thickness(10, 8, 0, 4) }; }

        void RefreshModelBtn(string kind)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            var mark = V.Logo(kind, 13); mark.Margin = new Thickness(0, 0, 7, 0); mark.VerticalAlignment = VerticalAlignment.Center; sp.Children.Add(mark);
            sp.Children.Add(new TextBlock { Text = Models.Label(kind, chosenModel[kind]) + "  ·  " + (chosenEffort[kind] != "" ? chosenEffort[kind] : "default effort"), VerticalAlignment = VerticalAlignment.Center });
            sp.Children.Add(new TextBlock { Text = "\uE70E", FontFamily = V.F("IconFont"), FontSize = 9, Margin = new Thickness(8, 1, 0, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = V.B("FaintBrush") });
            modelBtn.Content = sp;
        }

        // A row of effort buttons; "" = the CLI's own default (Claude only)
        WrapPanel EffortRow(List<string> levels, string current, bool withDefault, Action<string> pick)
        {
            var row = new WrapPanel { Margin = new Thickness(6, 0, 6, 6) };
            var all = new List<string>(); if (withDefault) all.Add(""); all.AddRange(levels);
            foreach (var lv in all)
            {
                var level = lv;
                var pb = new Button { Style = V.S(level == current ? "PrimaryButton" : "OutlineButton"), Content = level == "" ? "default" : level, Padding = new Thickness(11, 3, 11, 3), Margin = new Thickness(0, 0, 6, 4), FontSize = 12 };
                pb.Click += (s, e) => pick(level);
                row.Children.Add(pb);
            }
            return row;
        }

        void BuildModelPopup()
        {
            string kind = target != null && target.StartsWith("new:") ? target.Substring(4) : "claude";
            var list = new StackPanel();
            list.Children.Add(Label(kind == "claude" ? "CLAUDE MODEL" : "GPT MODEL"));
            foreach (var m in Models.For(kind))
            {
                var choice = m;
                bool sel = chosenModel[kind] == choice.Id;
                var row = new DockPanel();
                var av = V.Avatar(kind, 24); av.Margin = new Thickness(0, 0, 10, 0); DockPanel.SetDock(av, Dock.Left); row.Children.Add(av);
                if (sel) { var tick = V.Icon("\uE73E", 12, "TextBrush"); tick.Margin = new Thickness(12, 0, 0, 0); tick.VerticalAlignment = VerticalAlignment.Center; DockPanel.SetDock(tick, Dock.Right); row.Children.Add(tick); }
                var tx = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                tx.Children.Add(V.T(choice.Label, 13, "TextBrush", true));
                tx.Children.Add(V.T(choice.Id == "" ? choice.Note : choice.Id + "  ·  " + choice.Note, 11, "FaintBrush"));
                row.Children.Add(tx);
                var b = new Button { Style = V.S("GhostButton"), Content = row, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(8, 6, 12, 6), MinWidth = 300 };
                b.Click += (s, e) => { chosenModel[kind] = choice.Id; RefreshModelBtn(kind); modelPopup.IsOpen = false; input.Focus(); };
                list.Children.Add(b);
            }
            {
                list.Children.Add(Label("REASONING EFFORT  ·  higher = slower, more careful (xhigh / max for modelling and art)"));
                list.Children.Add(EffortRow(kind == "gpt" ? Models.EffortsOf(chosenModel["gpt"]) : Models.Efforts.ToList(), chosenEffort[kind], kind == "claude",
                    lv => { chosenEffort[kind] = lv; RefreshModelBtn(kind); BuildModelPopup(); }));
            }
            modelPopup.Child = new Border
            {
                Background = V.B("RaisedBrush"), BorderBrush = V.B("LineStrongBrush"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(6), Margin = new Thickness(0, 0, 0, 6),
                Child = new ScrollViewer { MaxHeight = 460, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = list }
            };
        }

        void SetTarget(string key)
        {
            target = key;
            bool isNew = key.StartsWith("new:");
            string kind = isNew ? key.Substring(4) : (hub.Find(key) != null ? hub.Find(key).Kind : "claude");
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            var mark = V.Logo(kind, 14); mark.Margin = new Thickness(0, 0, 8, 0); mark.VerticalAlignment = VerticalAlignment.Center; sp.Children.Add(mark);
            sp.Children.Add(new TextBlock { Text = isNew ? (kind == "claude" ? "New Claude agent" : "New GPT agent") : "To " + key, VerticalAlignment = VerticalAlignment.Center });
            sp.Children.Add(new TextBlock { Text = "\uE70E", FontFamily = V.F("IconFont"), FontSize = 9, Margin = new Thickness(8, 1, 0, 0), VerticalAlignment = VerticalAlignment.Center, Foreground = V.B("FaintBrush") });
            targetBtn.Content = sp;
            ((FrameworkElement)nameBox.Parent).Visibility = isNew ? Visibility.Visible : Visibility.Collapsed;
            modelBtn.Visibility = isNew ? Visibility.Visible : Visibility.Collapsed;
            // (the bar is too narrow for the hint next to the name and model of a new agent)
            if (composerHint != null) composerHint.Visibility = isNew ? Visibility.Collapsed : Visibility.Visible;
            if (isNew) RefreshModelBtn(kind);
            placeholder.Text = isNew ? "Describe a task for a new " + (kind == "claude" ? "Claude" : "GPT") + " agent..." : "Message " + key + "...  Type @ to send to other agents or point one out";
        }

        void OnInputKey(object sender, KeyEventArgs e)
        {
            if (mentionPopup.IsOpen && mentionItems.Count > 0)
            {
                if (e.Key == Key.Down) { mentionSel = (mentionSel + 1) % mentionItems.Count; DrawMentions(); e.Handled = true; return; }
                if (e.Key == Key.Up) { mentionSel = (mentionSel + mentionItems.Count - 1) % mentionItems.Count; DrawMentions(); e.Handled = true; return; }
                if (e.Key == Key.Enter || e.Key == Key.Tab) { PickMention(mentionItems[mentionSel]); e.Handled = true; return; }
                if (e.Key == Key.Escape) { mentionPopup.IsOpen = false; e.Handled = true; return; }
            }
            if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0) { e.Handled = true; Submit(); return; }
            if (e.Key == Key.V && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
            {
                try
                {
                    if (Clipboard.ContainsFileDropList()) { foreach (var f in Clipboard.GetFileDropList()) AddAttachment(f); e.Handled = true; }
                    else if (Clipboard.ContainsImage())
                    {
                        var img = Clipboard.GetImage();
                        var dir = AttachDir(); if (dir == null) return;
                        var path = Path.Combine(dir, "pasted-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".png");
                        using (var fs = File.Create(path)) { var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(img)); enc.Save(fs); }
                        attachments.Add(path); RefreshAttachments(); e.Handled = true;
                    }
                }
                catch { }
            }
        }

        string AttachDir()
        {
            var p = hub.Store.ProjectOfChat(chatId); if (p == null) return null;
            var d = Path.Combine(p.folder, ".aihub", "attachments");
            Directory.CreateDirectory(d); return d;
        }

        void AddAttachment(string src)
        {
            try
            {
                if (!File.Exists(src)) return;
                var dir = AttachDir(); if (dir == null) return;
                string dest = src;
                if (!src.StartsWith(dir, StringComparison.OrdinalIgnoreCase))
                {
                    dest = Path.Combine(dir, DateTime.Now.ToString("HHmmss") + "-" + Path.GetFileName(src));
                    File.Copy(src, dest, true);
                }
                attachments.Add(dest); RefreshAttachments();
            }
            catch (Exception ex) { MessageBox.Show(this, "Could not attach: " + ex.Message, "AI Hub"); }
        }

        void RefreshAttachments()
        {
            attachPanel.Children.Clear();
            foreach (var f in attachments.ToList())
            {
                var file = f;
                var sp = new StackPanel { Orientation = Orientation.Horizontal };
                if (Hub.IsImage(f))
                {
                    var bmp = V.LoadImage(f, 120);
                    if (bmp != null) { var ri = V.RoundedImage(bmp, 44, 32, 6); ri.Margin = new Thickness(0, 0, 8, 0); sp.Children.Add(ri); }
                }
                else { var ic = V.Icon(V.FileGlyph(f), 14, "SubBrush"); ic.Margin = new Thickness(2, 0, 8, 0); sp.Children.Add(ic); }
                var nm = V.T(Path.GetFileName(f), 12, "TextBrush"); nm.MaxWidth = 180; nm.VerticalAlignment = VerticalAlignment.Center; sp.Children.Add(nm);
                var x = V.IconBtn("\uE711", "Remove", 9); x.Width = 22; x.Height = 22; x.Margin = new Thickness(4, 0, 0, 0);
                x.Click += (s, e) => { attachments.Remove(file); RefreshAttachments(); };
                sp.Children.Add(x);
                attachPanel.Children.Add(new Border { Background = V.B("RaisedBrush"), CornerRadius = new CornerRadius(8), Padding = new Thickness(6, 4, 4, 4), Margin = new Thickness(0, 0, 6, 6), Child = sp });
            }
        }

        void Submit()
        {
            var text = input.Text.Trim();
            if (text.Length == 0 && attachments.Count == 0) return;
            if (chatId == null) { MessageBox.Show(this, "Create a project and a chat first.", "AI Hub"); return; }
            if (text.Length == 0) text = "(see attached files)";
            string err;
            var files = attachments.ToList();
            List<Agent> recipients, refs;
            hub.ParseMentions(text, chatId, out recipients, out refs);
            if (recipients.Count > 0)
            {
                // the message opens with @names: those agents get it, whatever the To button says
                hub.SendFromUserTo(recipients, text, files, chatId, refs, out err);
                if (err != null) MessageBox.Show(this, err, "AI Hub");
                if (recipients.Count == 1 && recipients[0].ChatId == chatId) SetTarget(recipients[0].Name);
            }
            else if (target.StartsWith("new:"))
            {
                var kindNew = target.Substring(4);
                var a = hub.StartAgent(chatId, kindNew, nameBox.Text, text + hub.RefsNote(refs, null, chatId), "user", 0, files, chosenModel[kindNew], out err, chosenEffort[kindNew]);
                if (err != null) { MessageBox.Show(this, err, "AI Hub"); return; }
                nameBox.Clear();
                SetTarget(a.Name);
            }
            else
            {
                var t = hub.Find(target);
                if (t == null) { MessageBox.Show(this, "No agent named " + target, "AI Hub"); return; }
                hub.SendFromUserTo(new List<Agent> { t }, text, files, chatId, refs, out err);
                if (err != null) { MessageBox.Show(this, err, "AI Hub"); return; }
            }
            input.Clear(); attachments.Clear(); RefreshAttachments(); mentionPopup.IsOpen = false;
        }

        // ------------------------------------------------------------ @mentions
        void UpdateMentions()
        {
            int caret = input.CaretIndex;
            string before = input.Text.Substring(0, Math.Min(caret, input.Text.Length));
            var m = System.Text.RegularExpressions.Regex.Match(before, @"(?:^|[\s(,])@([\w.-]*)$");
            if (!m.Success || chatId == null) { mentionPopup.IsOpen = false; mentionStart = -1; return; }
            var q = m.Groups[1].Value;
            if (mentionPopup.IsOpen && mentionStart == caret - q.Length - 1 && q == lastMentionQuery) return;
            lastMentionQuery = q;
            mentionStart = caret - q.Length - 1;
            var all = hub.Agents;
            var here = all.Where(a => a.ChatId == chatId);
            Func<Agent, bool> hit = a => q.Length == 0 || a.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0;
            mentionItems = here.Where(hit).OrderByDescending(a => a.Name.StartsWith(q, StringComparison.OrdinalIgnoreCase)).ThenByDescending(a => a.Active).ThenBy(a => a.Name)
                .Concat(all.Where(a => a.ChatId != chatId).Where(hit).OrderByDescending(a => a.Active).ThenBy(a => a.Name)).Take(40).ToList();
            if (here.Any() && ("all".StartsWith(q, StringComparison.OrdinalIgnoreCase))) mentionItems.Insert(0, null); // @all
            if (mentionItems.Count == 0) { mentionPopup.IsOpen = false; return; }
            mentionSel = 0;
            DrawMentions();
            mentionPopup.HorizontalOffset = 0;
            mentionPopup.IsOpen = true;
        }

        void DrawMentions()
        {
            mentionList.Children.Clear();
            mentionList.Children.Add(Label("MENTION  ·  at the start = send to them, in the text = point them out"));
            string lastGroup = null;
            for (int i = 0; i < mentionItems.Count; i++)
            {
                var a = mentionItems[i];
                var group = a == null || a.ChatId == chatId ? "THIS CHAT" : hub.WhereOf(a.ChatId).ToUpperInvariant();
                if (group != lastGroup && !(i == 0 && group == "THIS CHAT")) mentionList.Children.Add(Label(group));
                lastGroup = group;
                var row = new DockPanel();
                FrameworkElement av = a == null ? (FrameworkElement)new Border { Width = 24, Height = 24, CornerRadius = new CornerRadius(12), Background = V.B("UserSoftBrush"), Child = new TextBlock { Text = "@", Foreground = V.B("AccentBrush"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.Bold } } : V.Avatar(a.Kind, 24);
                av.Margin = new Thickness(0, 0, 10, 0); DockPanel.SetDock(av, Dock.Left); row.Children.Add(av);
                var tx = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                tx.Children.Add(V.T(a == null ? "all" : a.Name, 13, "TextBrush", true));
                tx.Children.Add(V.T(a == null ? "every agent of this chat" : a.KindLabel + "  ·  " + a.Status, 11, "FaintBrush"));
                row.Children.Add(tx);
                var pick = a;
                var b = new Button { Style = V.S("GhostButton"), Content = row, HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(8, 5, 12, 5), MinWidth = 300, Focusable = false };
                if (i == mentionSel) b.Background = V.B("AccentSoftBrush");
                b.Click += (s, e) => PickMention(pick);
                mentionList.Children.Add(b);
            }
        }

        void PickMention(Agent a)
        {
            if (mentionStart < 0) return;
            var name = a == null ? "all" : a.Name;
            int caret = input.CaretIndex;
            var t = input.Text;
            var after = t.Substring(caret);
            input.Text = t.Substring(0, mentionStart) + "@" + name + " " + after.TrimStart();
            input.CaretIndex = mentionStart + name.Length + 2;
            mentionPopup.IsOpen = false; mentionStart = -1;
            input.Focus();
        }

        // ------------------------------------------------------------ chat open / header
        void ClearChat()
        {
            timeline.Rows.Clear(); chips.Children.Clear(); chatTitle.Text = "No chat"; chatSub.Text = "";
            emptyState.Visibility = Visibility.Visible;
        }

        void OpenChat(string id)
        {
            chatId = id; focusAgent = null;
            var ag = hub.AgentsOf(id);
            var top = ag.Where(a => a.Parent == "user").ToList();
            SetTarget(top.Count > 0 ? top[top.Count - 1].Name : "new:claude");
            RebuildSidebar();
            RefreshHeader();
            RebuildTimeline();
            WatchProject();
            ShowAgentPane();
            RefreshFiles();
        }

        void RefreshHeader()
        {
            var c = hub.Store.Chat(chatId); var p = hub.Store.ProjectOfChat(chatId);
            chatTitle.Text = c != null ? c.name : "";
            chatSub.Text = p != null ? p.name + "   ·   " + p.folder : "";
            RebuildChips();
        }

        void RebuildChips()
        {
            chips.Children.Clear();
            if (chatId == null) return;
            var ag = hub.AgentsOf(chatId);
            chips.Visibility = ag.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            chips.Children.Add(Chip(null, "All agents", null, null));
            foreach (var a in ag) chips.Children.Add(Chip(a.Name, a.Name, a.Kind, a.Status));
        }

        FrameworkElement Chip(string agent, string text, string kind, string status)
        {
            bool sel = focusAgent == agent;
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            if (status != null) { var d = V.Dot(status, 7); d.Margin = new Thickness(0, 0, 7, 0); sp.Children.Add(d); }
            sp.Children.Add(new TextBlock { Text = text, FontSize = 12, Foreground = sel ? V.B("TextBrush") : V.B("SubBrush"), VerticalAlignment = VerticalAlignment.Center, FontWeight = sel ? FontWeights.SemiBold : FontWeights.Normal });
            if (kind != null)
            {
                var mk = V.Logo(kind, 12); mk.Margin = new Thickness(7, 0, 4, 0); mk.VerticalAlignment = VerticalAlignment.Center; sp.Children.Add(mk);
                var ag = agent != null ? hub.Find(agent) : null;
                var kt = new TextBlock { Text = ag != null ? ag.ModelLabel : (kind == "claude" ? "Claude" : "GPT"), FontSize = 10.5, Foreground = V.KindBrush(kind), VerticalAlignment = VerticalAlignment.Center };
                sp.Children.Add(kt);
            }
            var b = new Border
            {
                Child = sp, CornerRadius = new CornerRadius(14), Padding = new Thickness(11, 4, 11, 5), Margin = new Thickness(0, 0, 6, 6), Cursor = Cursors.Hand,
                Background = sel ? V.B("RaisedBrush") : Brushes.Transparent, BorderBrush = sel ? V.B("FaintBrush") : V.B("LineStrongBrush"), BorderThickness = new Thickness(1)
            };
            b.MouseLeftButtonUp += (s, e) =>
            {
                focusAgent = agent;
                if (agent != null) SetTarget(agent);
                RebuildChips(); RebuildTimeline(); ShowAgentPane();
                if (agent != null) tabAgent.IsChecked = true;
            };
            if (agent != null)
            {
                b.ContextMenu = V.Menu("Message " + agent, (Action)(() => { SetTarget(agent); input.Focus(); }),
                    "Stop " + agent, (Action)(() => hub.Stop(agent)));
            }
            return b;
        }

        // ------------------------------------------------------------ timeline
        // Logs how long a UI step took, up to the moment the window has laid it out and is idle again (slow ones only).
        void Timed(string what, Action step)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            step();
            var build = sw.ElapsedMilliseconds;
            Dispatcher.BeginInvoke(new Action(() => { if (sw.ElapsedMilliseconds >= 120 || PerfLog) hub.Log("UI " + what + ": " + build + " ms to build, " + sw.ElapsedMilliseconds + " ms until idle"); }), DispatcherPriority.ContextIdle);
        }
        static readonly bool PerfLog = Environment.GetEnvironmentVariable("AIHUB_PERF") == "1";

        void RebuildTimeline() { Timed("timeline", RebuildTimelineNow); }
        void RebuildTimelineNow()
        {
            timeline.Rows.Clear(); liveImages.Clear(); expandedItems.Clear();
            lastAgentInTimeline = null;
            if (chatId == null) { emptyState.Visibility = Visibility.Visible; return; }
            var items = hub.Store.ItemsOf(chatId);
            if (focusAgent != null) items = items.Where(i => i.agent == focusAgent || i.to == focusAgent).ToList();
            // every item of the chat: the list only builds what is on screen, so there is no need to cut old ones
            foreach (var it in items) AddItemView(it, false);
            emptyState.Visibility = items.Count == 0 && focusAgent == null ? Visibility.Visible : Visibility.Collapsed;
            UpdateWorking();
            timeline.ScrollToEndLater();
        }

        void OnItem(string c, ChatItem it)
        {
            if (c != chatId) { UpdateBadges(); return; }
            if (focusAgent != null && it.agent != focusAgent && it.to != focusAgent) return;
            bool atBottom = timeline.AtBottom();
            emptyState.Visibility = Visibility.Collapsed;
            AddItemView(it, true);
            if (it.type == "file" && it.files.Count > 0) { tabFiles.IsChecked = true; ShowPreview(it.files[0]); }
            if (atBottom) timeline.ScrollToEndLater();
        }

        static readonly HashSet<string> ItemTypes = new HashSet<string> { "user", "agent", "tool", "msg", "spawn", "file", "status", "error" };

        // Adds a row (cheap: no view yet). The grouping with the previous row is decided here, in order.
        void AddItemView(ChatItem it, bool animate)
        {
            if (!ItemTypes.Contains(it.type ?? "")) return;
            bool grouped = (it.type == "agent" || it.type == "tool") && lastAgentInTimeline == it.agent && (it.When - lastAgentTime).TotalMinutes < 3;
            if (it.type == "agent" || it.type == "tool") { lastAgentInTimeline = it.agent; lastAgentTime = it.When; } else lastAgentInTimeline = null;
            timeline.Rows.Add(new TimelineRow { Item = it, Grouped = grouped, Fresh = animate });
        }

        // Builds the view of a row when it scrolls into range (and again after it was dropped off screen).
        FrameworkElement BuildRow(TimelineRow row)
        {
            var it = row.Item;
            FrameworkElement v = null;
            switch (it.type)
            {
                case "user": v = UserBubble(it); break;
                case "agent": v = AgentBlock(it, row.Grouped); break;
                case "tool": v = ToolRow(it, row.Grouped); break;
                case "msg": v = MessageCard(it, false); break;
                case "spawn": v = MessageCard(it, true); break;
                case "file": v = FileCard(it); break;
                case "status": v = StatusRow(it); break;
                case "error": v = ErrorCard(it); break;
            }
            if (v == null) return new Border();
            var copyText = it.text;
            if (it.type != "status") v.ContextMenu = V.Menu("Copy text", (Action)(() => { try { Clipboard.SetText(copyText ?? ""); } catch { } }));
            if (row.Fresh) { row.Fresh = false; V.FadeIn(v); }
            return v;
        }

        // A long message shows its start and a button to open the rest (rendering 100 KB of Markdown at once stalls the UI).
        const int LongText = 6000, LongTextShown = 3000;
        FrameworkElement MessageText(ChatItem it, double size)
        {
            var text = it.text ?? "";
            if (text.Length <= LongText || expandedItems.Contains(it.id)) return Markdown.Render(text, size);
            int cut = text.LastIndexOf('\n', LongTextShown); if (cut < LongTextShown / 2) cut = LongTextShown;
            var head = text.Substring(0, cut);
            if (System.Text.RegularExpressions.Regex.Matches(head, "```").Count % 2 == 1) head += "\n```";   // close a code block cut in half
            var sp = new StackPanel();
            sp.Children.Add(Markdown.Render(head, size));
            var lines = text.Count(ch => ch == '\n') + 1;
            var more = V.Btn("Show the whole message (" + FormatSize(text.Length) + ", " + lines + " lines)", "GhostButton", "\uE70D");
            more.HorizontalAlignment = HorizontalAlignment.Left; more.Margin = new Thickness(-8, 2, 0, 0);
            more.Click += (s, e) =>
            {
                expandedItems.Add(it.id);
                var full = Markdown.Render(text, size);
                var parent = sp.Parent as Panel;
                if (parent != null) { var i = parent.Children.IndexOf(sp); parent.Children.RemoveAt(i); parent.Children.Insert(i, full); }
                else if (sp.Parent is Border) ((Border)sp.Parent).Child = full;
            };
            sp.Children.Add(more);
            return sp;
        }

        string KindOf(string agent) { var a = hub.Find(agent); return a == null ? "claude" : a.Kind; }

        FrameworkElement Header(string agent, DateTime t, string extra = null)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            var kind = KindOf(agent);
            sp.Children.Add(new TextBlock { Text = agent, FontWeight = FontWeights.SemiBold, Foreground = V.KindBrush(kind), FontSize = 13 });
            var tag = V.Pill(kind == "claude" ? "Claude" : "GPT", kind == "claude" ? "ClaudeBrush" : "GptBrush", kind == "claude" ? "ClaudeSoftBrush" : "GptSoftBrush", 10);
            tag.Margin = new Thickness(8, 0, 0, 0); sp.Children.Add(tag);
            if (extra != null) { var ex = V.T(extra, 12, "FaintBrush"); ex.Margin = new Thickness(8, 0, 0, 0); ex.VerticalAlignment = VerticalAlignment.Center; sp.Children.Add(ex); }
            var tm = V.T(t.ToString("HH:mm"), 11, "FaintBrush"); tm.Margin = new Thickness(10, 0, 0, 0); tm.VerticalAlignment = VerticalAlignment.Center;
            sp.Children.Add(tm);
            return sp;
        }

        FrameworkElement WithAvatar(string agent, FrameworkElement body, bool grouped, double topMargin = 14)
        {
            var g = new Grid { Margin = new Thickness(0, grouped ? 2 : topMargin, 0, 0) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            if (!grouped) g.Children.Add(V.Avatar(KindOf(agent), 30));
            Grid.SetColumn(body, 1); g.Children.Add(body);
            return g;
        }

        FrameworkElement AgentBlock(ChatItem it, bool grouped)
        {
            var sp = new StackPanel();
            if (!grouped) sp.Children.Add(Header(it.agent, it.When));
            sp.Children.Add(MessageText(it, 13.5));
            return WithAvatar(it.agent, sp, grouped);
        }

        FrameworkElement ToolRow(ChatItem it, bool grouped)
        {
            var sp = new StackPanel();
            if (!grouped) sp.Children.Add(Header(it.agent, it.When));
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 1, 0, 3) };
            var ic = V.Icon("\uE90F", 11, "FaintBrush"); ic.Margin = new Thickness(0, 0, 8, 0); row.Children.Add(ic);
            var t = new TextBlock { Text = it.text, FontFamily = V.F("MonoFont"), FontSize = 11.5, Foreground = V.B("FaintBrush"), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 760 };
            row.Children.Add(t);
            sp.Children.Add(row);
            return WithAvatar(it.agent, sp, grouped);
        }

        FrameworkElement UserBubble(ChatItem it)
        {
            var sp = new StackPanel();
            var head = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 4, 5) };
            head.Children.Add(V.T("You", 12, "AccentBrush", true));
            var arrow = V.Icon("\uE72A", 10, "FaintBrush"); arrow.Margin = new Thickness(6, 1, 6, 0); head.Children.Add(arrow);
            var names = (it.to ?? it.agent ?? "").Split(new[] { ", " }, StringSplitOptions.RemoveEmptyEntries);
            for (int ni = 0; ni < names.Length; ni++)
            {
                if (ni > 0) head.Children.Add(V.T(",  ", 12, "FaintBrush"));
                head.Children.Add(new TextBlock { Text = names[ni], FontSize = 12, Foreground = V.KindBrush(KindOf(names[ni])), FontWeight = FontWeights.SemiBold });
            }
            var tm = V.T(it.When.ToString("HH:mm"), 11, "FaintBrush"); tm.Margin = new Thickness(10, 0, 0, 0); head.Children.Add(tm);
            sp.Children.Add(head);
            var body = new StackPanel();
            body.Children.Add(MessageText(it, 13.5));
            if (it.files.Count > 0) body.Children.Add(Attachments(it.files, 320));
            var bubble = new Border
            {
                Background = V.B("UserSoftBrush"), CornerRadius = new CornerRadius(14, 14, 4, 14), Padding = new Thickness(14, 10, 14, 11),
                HorizontalAlignment = HorizontalAlignment.Right, MaxWidth = 640, Child = body
            };
            sp.Children.Add(bubble);
            var foot = DeliveryFoot(it, bubble);
            if (foot != null) sp.Children.Add(foot);
            sp.Margin = new Thickness(80, 18, 0, 0);
            return sp;
        }

        // Under a message of the user: "Not read yet · Cancel" while it waits in an inbox, "Cancelled" once taken back.
        FrameworkElement DeliveryFoot(ChatItem it, Border bubble)
        {
            var names = (it.to ?? it.agent ?? "").Split(new[] { ", " }, StringSplitOptions.RemoveEmptyEntries);
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 4, 4, 0) };
            var cancelledFor = it.cancelledFor ?? new List<string>();
            if (cancelledFor.Count > 0)
            {
                bool all = names.All(n => cancelledFor.Contains(n, StringComparer.OrdinalIgnoreCase));
                if (all) bubble.Opacity = 0.45;
                var ic = V.Icon("\uE711", 10, "FaintBrush"); ic.Margin = new Thickness(0, 1, 6, 0); row.Children.Add(ic);
                row.Children.Add(V.T(all ? "Cancelled before it was read" : "Cancelled for " + string.Join(", ", cancelledFor), 11.5, "FaintBrush"));
                return row;
            }
            var unread = hub.UnreadBy(it);
            if (unread.Count == 0) return null;
            var wait = V.Icon("\uE916", 10, "FaintBrush"); wait.Margin = new Thickness(0, 1, 6, 0); row.Children.Add(wait);
            row.Children.Add(V.T(names.Length > 1 ? "Not read yet by " + string.Join(", ", unread) : "Not read yet", 11.5, "FaintBrush"));
            var cancel = V.Btn("Cancel", "GhostButton", "\uE711");
            cancel.Padding = new Thickness(8, 2, 8, 2); cancel.Margin = new Thickness(8, -3, 0, -3); cancel.FontSize = 11.5;
            cancel.ToolTip = "Take this message back: " + string.Join(", ", unread) + (unread.Count > 1 ? " have" : " has") + " not read it yet";
            cancel.Click += (s, e) =>
            {
                string err; hub.CancelItem(it, out err);
                if (err != null) { cancel.IsEnabled = false; cancel.ToolTip = err; RefreshItemRow(it); }
            };
            row.Children.Add(cancel);
            return row;
        }

        // Rebuilds the row of an item in place (its state changed: read, cancelled).
        void RefreshItemRow(ChatItem it)
        {
            for (int i = 0; i < timeline.Rows.Count; i++)
            {
                var r = (TimelineRow)timeline.Rows[i];
                if (r.Item == it || r.Item.id == it.id) { timeline.Rows[i] = new TimelineRow { Item = r.Item, Grouped = r.Grouped }; return; }
            }
        }

        void RefreshMessages(List<int> ids)
        {
            for (int i = 0; i < timeline.Rows.Count; i++)
            {
                var r = (TimelineRow)timeline.Rows[i];
                if (r.Item.msgs != null && r.Item.session == hub.SessionTag && r.Item.msgs.Intersect(ids).Any())
                    timeline.Rows[i] = new TimelineRow { Item = r.Item, Grouped = r.Grouped };
            }
        }

        FrameworkElement MessageCard(ChatItem it, bool spawn)
        {
            var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            head.Children.Add(V.Icon(spawn ? "\uE8F4" : "\uE8BD", 12, spawn ? "YellowBrush" : "AccentBrush"));
            var fromK = KindOf(it.agent);
            var f = new TextBlock { Text = it.agent, FontWeight = FontWeights.SemiBold, FontSize = 12.5, Foreground = V.KindBrush(fromK), Margin = new Thickness(8, 0, 0, 0) };
            head.Children.Add(f);
            head.Children.Add(new TextBlock { Text = spawn ? "  started a new agent  " : "  messaged  ", FontSize = 12.5, Foreground = V.B("SubBrush") });
            var toKind = it.to == "user" ? "user" : KindOf(it.to);
            head.Children.Add(new TextBlock { Text = it.to == "user" ? "you" : it.to, FontWeight = FontWeights.SemiBold, FontSize = 12.5, Foreground = it.to == "user" ? V.B("AccentBrush") : V.KindBrush(toKind) });
            var tm = V.T(it.When.ToString("HH:mm"), 11, "FaintBrush"); tm.Margin = new Thickness(10, 1, 0, 0); head.Children.Add(tm);
            var body = new StackPanel();
            body.Children.Add(head);
            var text = it.text ?? "";
            if (spawn) body.Children.Add(V.T("Task", 11, "FaintBrush"));
            var md = Markdown.Render(text.Length > 1400 ? text.Substring(0, 1400) + " ..." : text, 13);
            body.Children.Add(md);
            if (it.files.Count > 0) body.Children.Add(Attachments(it.files, 300));
            var card = new Border
            {
                Background = V.B("SurfaceBrush"), BorderBrush = V.B("LineStrongBrush"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12),
                Padding = new Thickness(14, 10, 14, 12), Margin = new Thickness(44, 14, 40, 0), Child = body
            };
            return card;
        }

        FrameworkElement Attachments(List<string> files, double maxW)
        {
            var wp = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            foreach (var f in files) wp.Children.Add(FileTile(f, maxW, 220));
            return wp;
        }

        FrameworkElement FileTile(string path, double maxW, double maxH)
        {
            var holder = new Border { Margin = new Thickness(0, 6, 8, 8), Cursor = Cursors.Hand, ToolTip = path, HorizontalAlignment = HorizontalAlignment.Left };
            Action render = () =>
            {
                if (Hub.IsImage(path))
                {
                    var bmp = V.LoadImage(path, (int)Math.Min(1200, maxW * 2));
                    if (bmp != null) { holder.Child = V.RoundedImage(bmp, maxW, maxH); return; }
                }
                var sp = new StackPanel { Orientation = Orientation.Horizontal };
                var ic = new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(8), Background = V.B("RaisedBrush"), Child = V.Icon(V.FileGlyph(path), 15, "SubBrush") };
                ((TextBlock)ic.Child).HorizontalAlignment = HorizontalAlignment.Center;
                sp.Children.Add(ic);
                var tx = new StackPanel { Margin = new Thickness(10, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
                tx.Children.Add(V.T(Path.GetFileName(path), 12.5, "TextBrush", true));
                long len = 0; try { len = new FileInfo(path).Length; } catch { }
                tx.Children.Add(V.T(File.Exists(path) ? FormatSize(len) + "  ·  click to preview" : "file missing", 11, "FaintBrush"));
                sp.Children.Add(tx);
                holder.Child = new Border { Background = V.B("CardBrush"), BorderBrush = V.B("LineStrongBrush"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(8), Child = sp, MaxWidth = 340 };
            };
            render();
            holder.MouseLeftButtonUp += (s, e) => { tabFiles.IsChecked = true; ShowPreview(path); };
            holder.Loaded += (s, e) => { List<Action> l; if (!liveImages.TryGetValue(path, out l)) liveImages[path] = l = new List<Action>(); if (!l.Contains(render)) l.Add(render); };
            holder.Unloaded += (s, e) => { List<Action> l; if (liveImages.TryGetValue(path, out l)) l.Remove(render); };
            return holder;
        }

        static string FormatSize(long b) { return b < 1024 ? b + " B" : b < 1048576 ? (b / 1024.0).ToString("0.#") + " KB" : (b / 1048576.0).ToString("0.#") + " MB"; }

        FrameworkElement FileCard(ChatItem it)
        {
            var sp = new StackPanel();
            sp.Children.Add(Header(it.agent, it.When, "shared a file"));
            if (!string.IsNullOrEmpty(it.text)) { var cap = V.Wrap(it.text, 13, "SubBrush"); cap.Margin = new Thickness(0, 0, 0, 2); sp.Children.Add(cap); }
            foreach (var f in it.files)
            {
                sp.Children.Add(FileTile(f, 520, 360));
                var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, -2, 0, 0) };
                var file = f;
                var pv = V.Btn("Preview", "GhostButton", "\uE8A7"); pv.Padding = new Thickness(8, 4, 8, 4); pv.Click += (s, e) => { tabFiles.IsChecked = true; ShowPreview(file); };
                var op = V.Btn("Open", "GhostButton", "\uE8E5"); op.Padding = new Thickness(8, 4, 8, 4); op.Click += (s, e) => OpenPath(file);
                var fo = V.Btn("Show in folder", "GhostButton", "\uE838"); fo.Padding = new Thickness(8, 4, 8, 4); fo.Click += (s, e) => { try { Process.Start("explorer.exe", "/select,\"" + file + "\""); } catch { } };
                actions.Children.Add(pv); actions.Children.Add(op); actions.Children.Add(fo);
                sp.Children.Add(actions);
            }
            return WithAvatar(it.agent, sp, false);
        }

        FrameworkElement StatusRow(ChatItem it)
        {
            var g = new Grid { Margin = new Thickness(44, 10, 0, 2) };
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(new Ellipse { Width = 5, Height = 5, Fill = V.B(it.text == "stopped" ? "FaintBrush" : "GreenBrush"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
            sp.Children.Add(new TextBlock { Text = it.agent + " " + it.text, FontSize = 11.5, Foreground = V.B("FaintBrush") });
            sp.Children.Add(new TextBlock { Text = "  " + it.When.ToString("HH:mm"), FontSize = 11, Foreground = V.B("FaintBrush"), Opacity = 0.7 });
            g.Children.Add(sp);
            return g;
        }

        FrameworkElement ErrorCard(ChatItem it)
        {
            var sp = new StackPanel();
            var h = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
            h.Children.Add(V.Icon("\uE783", 13, "RedBrush"));
            h.Children.Add(new TextBlock { Text = "  " + it.agent + " hit a problem", Foreground = V.B("RedBrush"), FontWeight = FontWeights.SemiBold, FontSize = 12.5 });
            sp.Children.Add(h);
            sp.Children.Add(V.Wrap(it.text, 12.5, "SubBrush"));
            return new Border { Background = V.B("RedSoftBrush"), CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(44, 12, 40, 0), Child = sp };
        }

        void UpdateWorking()
        {
            workingRow.Children.Clear();
            if (chatId == null) return;
            var running = hub.AgentsOf(chatId).Where(a => a.Status == "running" || a.Status == "queued").ToList();
            if (running.Count == 0) return;
            workingRow.Margin = new Thickness(72, 6, 28, 16);
            var dots = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
            for (int i = 0; i < 3; i++)
            {
                var e = new Ellipse { Width = 5, Height = 5, Fill = V.B("AccentBrush"), Margin = new Thickness(0, 0, 4, 0) };
                var an = new System.Windows.Media.Animation.DoubleAnimation(0.2, 1, TimeSpan.FromMilliseconds(500)) { AutoReverse = true, RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever, BeginTime = TimeSpan.FromMilliseconds(i * 160) };
                e.BeginAnimation(UIElement.OpacityProperty, an);
                dots.Children.Add(e);
            }
            workingRow.Children.Add(dots);
            workingRow.Children.Add(new TextBlock
            {
                Text = string.Join(", ", running.Select(a => a.Name + (a.Status == "queued" ? " (queued)" : ""))) + (running.Count == 1 ? " is working" : " are working"),
                FontSize = 12, Foreground = V.B("SubBrush"), VerticalAlignment = VerticalAlignment.Center
            });
        }

        void OnAgentChanged(Agent a)
        {
            UpdateBadges();
            UpdateStatus();
            if (a.ChatId != chatId) return;
            RebuildChips();
            UpdateWorking();
            if (a.Name == focusAgent || focusAgent == null) ShowAgentHeader();
        }

        // =================================================================== right panel
        FrameworkElement BuildRight()
        {
            var dock = new DockPanel { Background = V.B("SidebarBrush") };
            var tabs = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(14, 14, 14, 10) };
            tabAgent.Style = V.S("TabRadio"); tabAgent.Content = "Agent"; tabAgent.GroupName = "rt"; tabAgent.IsChecked = true;
            tabFiles.Style = V.S("TabRadio"); tabFiles.Content = "Files and live preview"; tabFiles.GroupName = "rt";
            tabAgent.Checked += (s, e) => { agentPane.Visibility = Visibility.Visible; filesPane.Visibility = Visibility.Collapsed; ShowAgentPane(); };
            tabFiles.Checked += (s, e) => { agentPane.Visibility = Visibility.Collapsed; filesPane.Visibility = Visibility.Visible; RefreshFiles(); };
            tabs.Children.Add(tabAgent); tabs.Children.Add(tabFiles);
            DockPanel.SetDock(tabs, Dock.Top); dock.Children.Add(tabs);
            var body = new Grid();
            BuildAgentPane(); BuildFilesPane();
            filesPane.Visibility = Visibility.Collapsed;
            body.Children.Add(agentPane); body.Children.Add(filesPane);
            dock.Children.Add(body);
            return new Border { Child = dock };
        }

        void BuildAgentPane()
        {
            agentPane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            agentPane.RowDefinitions.Add(new RowDefinition());
            agentHeader.Margin = new Thickness(16, 0, 16, 10);
            agentPane.Children.Add(agentHeader);
            rawScroll.Content = rawPanel; rawScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            rawPanel.Margin = new Thickness(16, 4, 12, 16);
            var frame = new Border { Background = V.B("BgBrush"), BorderBrush = V.B("LineBrush"), BorderThickness = new Thickness(0, 1, 0, 0), Child = rawScroll };
            Grid.SetRow(frame, 1); agentPane.Children.Add(frame);
        }

        void ShowAgentPane()
        {
            ShowAgentHeader();
            rawPanel.Children.Clear();
            var a = hub.Find(focusAgent);
            if (a == null)
            {
                rawPanel.Children.Add(V.Wrap("Select an agent chip above the chat to see its live activity: every tool call, result and raw event from its CLI.", 12.5, "FaintBrush"));
                return;
            }
            var lines = hub.OutputOf(a);
            if (lines.Count == 0) rawPanel.Children.Add(V.Wrap("Live activity (tool calls, results, raw CLI events) appears here while " + a.Name + " runs. It is not kept after AI Hub restarts; full logs are in the logs folder.", 12.5, "FaintBrush"));
            foreach (var l in lines.Skip(Math.Max(0, lines.Count - 800))) AppendRaw(l, false);
            Dispatcher.BeginInvoke(new Action(() => rawScroll.ScrollToEnd()), DispatcherPriority.Background);
        }

        void ShowAgentHeader()
        {
            agentHeader.Children.Clear();
            var a = hub.Find(focusAgent);
            if (a == null)
            {
                agentHeader.Children.Add(V.T("Agents in this chat", 14, "TextBrush", true));
                var ag = chatId == null ? new List<Agent>() : hub.AgentsOf(chatId);
                if (ag.Count == 0) { var n = V.Wrap("None yet.", 12.5, "FaintBrush"); n.Margin = new Thickness(0, 6, 0, 0); agentHeader.Children.Add(n); }
                foreach (var x in ag)
                {
                    var agent = x;
                    var row = new DockPanel { Margin = new Thickness(0, 8, 0, 0), Cursor = Cursors.Hand, Background = Brushes.Transparent };
                    var av = V.Avatar(x.Kind, 26); ((FrameworkElement)av).Margin = new Thickness(0, 0, 10, 0); DockPanel.SetDock(av, Dock.Left); row.Children.Add(av);
                    var st = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center }; DockPanel.SetDock(st, Dock.Right);
                    st.Children.Add(V.Dot(x.Status, 7)); var stt = V.T(x.Status, 11.5, "SubBrush"); stt.Margin = new Thickness(6, 0, 0, 0); st.Children.Add(stt);
                    row.Children.Add(st);
                    var tx = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                    tx.Children.Add(V.T(x.Name, 13, "TextBrush", true));
                    tx.Children.Add(V.T(x.KindLabel + (x.Parent != "user" ? "  ·  started by " + x.Parent : ""), 11, "FaintBrush"));
                    row.Children.Add(tx);
                    row.MouseLeftButtonUp += (s, e) => { focusAgent = agent.Name; SetTarget(agent.Name); RebuildChips(); RebuildTimeline(); ShowAgentPane(); };
                    agentHeader.Children.Add(row);
                }
                return;
            }
            var top = new DockPanel();
            var avt = V.Avatar(a.Kind, 36); ((FrameworkElement)avt).Margin = new Thickness(0, 0, 12, 0); DockPanel.SetDock(avt, Dock.Left); top.Children.Add(avt);
            var stop = V.Btn("Stop", "OutlineButton", "\uE71A"); stop.Foreground = V.B("RedBrush"); stop.Padding = new Thickness(10, 4, 10, 4);
            stop.IsEnabled = a.Active; stop.Click += (s, e) => hub.Stop(a.Name);
            DockPanel.SetDock(stop, Dock.Right); top.Children.Add(stop);
            var names = new StackPanel();
            var nl = new StackPanel { Orientation = Orientation.Horizontal };
            nl.Children.Add(new TextBlock { Text = a.Name, FontSize = 15, FontWeight = FontWeights.SemiBold, FontFamily = V.F("DisplayFont") });
            var pill = V.Pill(a.Status, V.StatusKey(a.Status), "RaisedBrush", 10.5); pill.Margin = new Thickness(10, 0, 0, 0); nl.Children.Add(pill);
            names.Children.Add(nl);
            names.Children.Add(V.T(a.KindLabel + "  ·  " + a.Runs + (a.Runs == 1 ? " run" : " runs") + (a.Pid > 0 ? "  ·  pid " + a.Pid : "") + (a.Parent != "user" ? "  ·  started by " + a.Parent : ""), 11.5, "FaintBrush"));
            top.Children.Add(names);
            agentHeader.Children.Add(top);
            if (a.SessionId != null) { var sid = V.T("session " + a.SessionId, 10.5, "FaintBrush"); sid.Margin = new Thickness(48, 4, 0, 0); sid.FontFamily = V.F("MonoFont"); agentHeader.Children.Add(sid); }
            var effLbl = V.T("Effort (from its next run)", 10.5, "FaintBrush"); effLbl.Margin = new Thickness(48, 8, 0, 2); agentHeader.Children.Add(effLbl);
            var agName = a.Name;
            var er = EffortRow(a.Kind == "gpt" ? Models.EffortsOf(a.Model) : Models.Efforts.ToList(), a.Effort == "" && a.Kind == "gpt" ? "high" : a.Effort, a.Kind == "claude",
                lv => { var x = hub.Find(agName); if (x != null) hub.SetEffort(x, lv); });
            er.Margin = new Thickness(42, 0, 0, 0); agentHeader.Children.Add(er);
            var task = V.Wrap(Util.Trunc(a.Task, 400), 12, "SubBrush"); task.Margin = new Thickness(48, 8, 0, 0);
            agentHeader.Children.Add(task);
        }

        void AppendRaw(OutLine l, bool scroll)
        {
            string brush;
            switch (l.Kind)
            {
                case "tool": brush = "AccentBrush"; break;
                case "err": brush = "RedBrush"; break;
                case "msg": brush = "YellowBrush"; break;
                case "user": brush = "ClaudeBrush"; break;
                case "final": brush = "GreenBrush"; break;
                case "text": brush = "TextBrush"; break;
                default: brush = "FaintBrush"; break;
            }
            var g = new Grid { Margin = new Thickness(0, 0, 0, 5) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(58) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.Children.Add(new TextBlock { Text = l.Time.ToString("HH:mm:ss"), FontFamily = V.F("MonoFont"), FontSize = 10.5, Foreground = V.B("FaintBrush"), Margin = new Thickness(0, 1, 0, 0) });
            var t = new TextBlock { Text = Util.Trunc(l.Text, 3000), FontFamily = V.F("MonoFont"), FontSize = 11.5, Foreground = V.B(brush), TextWrapping = TextWrapping.Wrap };
            Grid.SetColumn(t, 1); g.Children.Add(t);
            rawPanel.Children.Add(g);
            if (rawPanel.Children.Count > 1200) rawPanel.Children.RemoveRange(0, 200);
            if (scroll && rawScroll.VerticalOffset >= rawScroll.ScrollableHeight - 60) rawScroll.ScrollToEnd();
        }

        // ------------------------------------------------------------ files + live preview
        void BuildFilesPane()
        {
            filesPane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            filesPane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 80 });
            filesPane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            filesPane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Star), MinHeight = 120 });

            var bar = new DockPanel { Margin = new Thickness(16, 0, 10, 6) };
            var refresh = V.IconBtn("\uE72C", "Refresh", 12); refresh.Click += (s, e) => RefreshFiles();
            var openF = V.IconBtn("\uE838", "Open project folder", 12); openF.Click += (s, e) => { var p = hub.Store.ProjectOfChat(chatId); if (p != null) OpenPath(p.folder); };
            DockPanel.SetDock(refresh, Dock.Right); DockPanel.SetDock(openF, Dock.Right);
            bar.Children.Add(refresh); bar.Children.Add(openF);
            filesHeader.FontSize = 12; filesHeader.Foreground = V.B("SubBrush"); filesHeader.VerticalAlignment = VerticalAlignment.Center; filesHeader.TextTrimming = TextTrimming.CharacterEllipsis;
            bar.Children.Add(filesHeader);
            filesPane.Children.Add(bar);

            fileList.Margin = new Thickness(8, 0, 8, 6);
            fileList.SelectionChanged += (s, e) => { var p = (fileList.SelectedItem as FrameworkElement)?.Tag as string; if (p != null) ShowPreview(p); };
            Grid.SetRow(fileList, 1); filesPane.Children.Add(fileList);

            var gs = new GridSplitter { Height = 5, HorizontalAlignment = HorizontalAlignment.Stretch, Background = Brushes.Transparent, ResizeDirection = GridResizeDirection.Rows };
            var line = new Border { Height = 1, Background = V.B("LineBrush"), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
            var gsWrap = new Grid(); gsWrap.Children.Add(line); gsWrap.Children.Add(gs);
            Grid.SetRow(gsWrap, 2); filesPane.Children.Add(gsWrap);

            var pv = new DockPanel { Background = V.B("BgBrush") };
            var ph = new DockPanel { Margin = new Thickness(16, 10, 10, 8) };
            var openBtn = V.Btn("Open", "GhostButton", "\uE8E5"); openBtn.Padding = new Thickness(8, 4, 8, 4);
            openBtn.Click += (s, e) => { if (previewPath != null) OpenPath(previewPath); };
            DockPanel.SetDock(openBtn, Dock.Right); ph.Children.Add(openBtn);
            liveBadge.Text = "● LIVE"; liveBadge.FontSize = 10.5; liveBadge.FontWeight = FontWeights.SemiBold; liveBadge.Foreground = V.B("GreenBrush"); liveBadge.VerticalAlignment = VerticalAlignment.Center; liveBadge.Margin = new Thickness(8, 0, 8, 0); liveBadge.Opacity = 0.5;
            liveBadge.ToolTip = "The preview reloads by itself when the file changes";
            DockPanel.SetDock(liveBadge, Dock.Right); ph.Children.Add(liveBadge);
            previewTitle.FontSize = 13; previewTitle.FontWeight = FontWeights.SemiBold; previewTitle.VerticalAlignment = VerticalAlignment.Center; previewTitle.TextTrimming = TextTrimming.CharacterEllipsis;
            ph.Children.Add(previewTitle);
            DockPanel.SetDock(ph, Dock.Top); pv.Children.Add(ph);
            preview.Margin = new Thickness(16, 0, 12, 12);
            pv.Children.Add(preview);
            Grid.SetRow(pv, 3); filesPane.Children.Add(pv);
            SetPreviewEmpty();
        }

        void SetPreviewEmpty()
        {
            previewPath = null; previewTitle.Text = "Preview"; liveBadge.Visibility = Visibility.Collapsed;
            preview.Content = V.Wrap("Click a file to preview it. Images, text, code and Markdown render here and refresh live while agents work on them.", 12.5, "FaintBrush");
        }

        void WatchProject()
        {
            if (watcher != null) { watcher.EnableRaisingEvents = false; watcher.Dispose(); watcher = null; }
            var p = hub.Store.ProjectOfChat(chatId);
            if (p == null) return;
            try
            {
                Directory.CreateDirectory(p.folder);
                watcher = new FileSystemWatcher(p.folder) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.DirectoryName };
                FileSystemEventHandler h = (s, e) => Ui(() => { changedPaths.Add(e.FullPath); fsDebounce.Stop(); fsDebounce.Start(); });
                watcher.Changed += h; watcher.Created += h; watcher.Deleted += h;
                watcher.Renamed += (s, e) => Ui(() => { changedPaths.Add(e.FullPath); fsDebounce.Stop(); fsDebounce.Start(); });
                watcher.EnableRaisingEvents = true;
            }
            catch { }
        }

        void OnFilesChanged()
        {
            var changed = changedPaths.ToList(); changedPaths.Clear();
            if (filesPane.Visibility == Visibility.Visible) RefreshFiles();
            foreach (var c in changed)
            {
                List<Action> l;
                if (liveImages.TryGetValue(c, out l)) foreach (var a in l.ToList()) a();
                if (previewPath != null && string.Equals(c, previewPath, StringComparison.OrdinalIgnoreCase))
                {
                    ShowPreview(previewPath, true);
                    liveBadge.Opacity = 1;
                    liveBadge.BeginAnimation(UIElement.OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(1, 0.5, TimeSpan.FromMilliseconds(1200)));
                }
            }
        }

        void RefreshFiles()
        {
            var p = hub.Store.ProjectOfChat(chatId);
            fileList.Items.Clear();
            if (p == null) return;
            filesHeader.Text = p.folder;
            var files = new List<FileInfo>();
            try { Walk(new DirectoryInfo(p.folder), files, 0); } catch { }
            foreach (var f in files.OrderByDescending(x => x.LastWriteTime).Take(300))
            {
                var row = new DockPanel { Tag = f.FullName };
                var ic = V.Icon(V.FileGlyph(f.FullName), 13, Hub.IsImage(f.FullName) ? "AccentBrush" : "SubBrush"); ic.Width = 22; DockPanel.SetDock(ic, Dock.Left); row.Children.Add(ic);
                var when = V.T(V.Ago(f.LastWriteTime), 11, "FaintBrush"); DockPanel.SetDock(when, Dock.Right); when.VerticalAlignment = VerticalAlignment.Center; row.Children.Add(when);
                var tx = new StackPanel { Margin = new Thickness(6, 0, 8, 0) };
                tx.Children.Add(V.T(f.Name, 12.5, "TextBrush"));
                var rel = f.DirectoryName.Length > p.folder.Length ? f.DirectoryName.Substring(p.folder.Length).TrimStart('\\') : "";
                if (rel.Length > 0) tx.Children.Add(V.T(rel, 10.5, "FaintBrush"));
                row.Children.Add(tx);
                fileList.Items.Add(row);
                if (previewPath != null && string.Equals(f.FullName, previewPath, StringComparison.OrdinalIgnoreCase)) fileList.SelectedItem = row;
            }
            if (files.Count == 0) fileList.Items.Add(new TextBlock { Text = "No files yet. Work results that agents save in the project folder appear here.", Foreground = V.B("FaintBrush"), TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(8), IsHitTestVisible = false });
        }

        static readonly HashSet<string> SkipDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".git", "node_modules", "bin", "obj", "__pycache__", ".venv", "dist-cache" };
        static void Walk(DirectoryInfo d, List<FileInfo> acc, int depth)
        {
            if (depth > 6 || acc.Count > 3000) return;
            foreach (var f in d.EnumerateFiles()) acc.Add(f);
            foreach (var s in d.EnumerateDirectories()) if (!SkipDirs.Contains(s.Name)) Walk(s, acc, depth + 1);
        }

        void ShowPreview(string path, bool live = false) { Timed("preview " + Path.GetFileName(path), () => ShowPreviewNow(path, live)); }
        double PreviewOffset()
        {
            var c = preview.Content;
            if (c is ScrollViewer) return ((ScrollViewer)c).VerticalOffset;
            if (c is LazyList) return ((LazyList)c).Scroller.VerticalOffset;
            if (c is TextBox) return ((TextBox)c).VerticalOffset;
            // (a LazyList of text pieces is handled above)
            return 0;
        }

        void ShowPreviewNow(string path, bool live)
        {
            if (rightCol.Width.Value < 10) rightCol.Width = new GridLength(430);
            previewPath = path;
            previewTitle.Text = Path.GetFileName(path);
            previewTitle.ToolTip = path;
            liveBadge.Visibility = Visibility.Visible;
            if (!File.Exists(path)) { preview.Content = V.Wrap("The file no longer exists.", 12.5, "FaintBrush"); return; }
            var ext = (Path.GetExtension(path) ?? "").ToLowerInvariant();
            try
            {
                if (Hub.IsImage(path))
                {
                    var bmp = V.LoadImage(path);
                    if (bmp == null) { if (!live) preview.Content = V.Wrap("Could not load the image (it may still be being written).", 12.5, "FaintBrush"); return; }
                    var img = new Image { Source = bmp, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Center };
                    RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                    var info = V.T(bmp.PixelWidth + " x " + bmp.PixelHeight + "  ·  " + FormatSize(new FileInfo(path).Length), 11, "FaintBrush"); info.Margin = new Thickness(0, 8, 0, 0);
                    var dp = new DockPanel(); DockPanel.SetDock(info, Dock.Bottom); dp.Children.Add(info); dp.Children.Add(img);
                    preview.Content = dp;
                    return;
                }
                var fi = new FileInfo(path);
                if (fi.Length > 2 * 1024 * 1024) { preview.Content = V.Wrap("Large file (" + FormatSize(fi.Length) + "). Use Open to view it.", 12.5, "FaintBrush"); return; }
                string text;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var sr = new StreamReader(fs, true)) text = sr.ReadToEnd();
                if (text.IndexOf('\0') >= 0) { preview.Content = V.Wrap("Binary file (" + FormatSize(fi.Length) + "). Use Open to view it.", 12.5, "FaintBrush"); return; }
                double keepOffset = live ? PreviewOffset() : 0;
                Action<double> restore;
                if (ext == ".md" || ext == ".markdown")
                {
                    if (text.Length <= 20000)
                    {
                        var sv = new ScrollViewer { Content = Markdown.Render(text, 13), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
                        preview.Content = sv; restore = sv.ScrollToVerticalOffset;
                    }
                    else
                    {
                        // long Markdown: rendered in pieces, only the pieces on screen are built
                        var list = new LazyList(new Thickness(0, 0, 6, 0)) { Build = o => Markdown.Render((string)o, 13) };
                        foreach (var c in Markdown.Chunks(text)) list.Rows.Add(c);
                        preview.Content = list; restore = list.Scroller.ScrollToVerticalOffset;
                    }
                }
                else if (text.Length > 256 * 1024)
                {
                    // very long text: pieces of 200 lines in a virtualized list (one text box for all of it takes most of a second)
                    var lines = text.Replace("\r\n", "\n").Split('\n');
                    var list = new LazyList(new Thickness(0, 0, 6, 0), double.PositiveInfinity, true)
                    {
                        Build = o => new TextBox { Style = V.S("CodeBox"), Text = (string)o, TextWrapping = TextWrapping.NoWrap, Foreground = V.B("TextBrush"), IsUndoEnabled = false }
                    };
                    for (int i = 0; i < lines.Length; i += 200) list.Rows.Add(string.Join("\n", lines, i, Math.Min(200, lines.Length - i)));
                    preview.Content = list; restore = list.Scroller.ScrollToVerticalOffset;
                }
                else
                {
                    // the text box scrolls itself, so it lays out only the visible lines (inside a ScrollViewer it would lay out all of them)
                    var tb = new TextBox { Style = V.S("CodeBox"), Text = text, TextWrapping = TextWrapping.NoWrap, Foreground = V.B("TextBrush"),
                        VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, IsUndoEnabled = false };
                    tb.Resources[SystemColors.ControlBrushKey] = Brushes.Transparent;   // no white scroll bar corner
                    preview.Content = tb; restore = tb.ScrollToVerticalOffset;
                }
                if (keepOffset > 0) Dispatcher.BeginInvoke(new Action(() => restore(keepOffset)), DispatcherPriority.Background);
            }
            catch (IOException) { if (!live) preview.Content = V.Wrap("The file is busy; it will refresh when it is written.", 12.5, "FaintBrush"); }
            catch (Exception ex) { preview.Content = V.Wrap("Cannot preview: " + ex.Message, 12.5, "FaintBrush"); }
        }

        // =================================================================== status bar, settings
        FrameworkElement BuildStatus()
        {
            hubLine.FontSize = 11.5; hubLine.Foreground = V.B("FaintBrush"); hubLine.VerticalAlignment = VerticalAlignment.Center; hubLine.Margin = new Thickness(16, 0, 16, 0);
            return new Border { Background = V.B("SidebarBrush"), BorderBrush = V.B("LineBrush"), BorderThickness = new Thickness(0, 1, 0, 0), Child = hubLine };
        }

        void UpdateStatus()
        {
            var ag = hub.Agents;
            var ds = hub.Downstreams;
            hubLine.Text = "Hub MCP server on 127.0.0.1:" + hub.Port + "     " + ag.Count(a => a.Status == "running") + " running / max " + hub.Cfg.maxConcurrent +
                "     " + ag.Count(a => a.Status == "queued") + " queued     Shared MCP servers: " +
                (ds.Count == 0 ? "none (add them in Settings)" : string.Join(", ", ds.Select(d => d.Cfg.name + (d.Status.StartsWith("connected") ? " (" + d.Tools.Count + " tools)" : " (" + Util.Trunc(d.Status, 40) + ")"))));
        }

        void OpenSettings()
        {
            var w = new SettingsWindow(hub.Cfg.Clone()) { Owner = this, Icon = Icon };
            if (w.ShowDialog() == true)
            {
                try { w.Result.Save(); } catch (Exception ex) { MessageBox.Show(this, "Could not save settings: " + ex.Message, "AI Hub"); }
                hub.ApplySettings(w.Result);
                UpdateStatus();
            }
        }

        static void OpenPath(string p)
        {
            try { Process.Start(new ProcessStartInfo(p) { UseShellExecute = true }); } catch { }
        }
    }
}
