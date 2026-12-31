// The main window: projects and chats on the left, the chat timeline and composer in the middle, the agent
// activity and the live file preview on the right, and the hub status line at the bottom.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Path = System.IO.Path;

namespace AIHub
{
    public partial class MainWindow : Window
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
        Button pauseBtn; Border pausedPill;
        readonly Panel mediaLayer = new Panel();
        MediaViewer viewer;
        readonly WrapPanel chips = new WrapPanel();
        // the chat: a virtualized list of TimelineRow, so only the messages on screen are built and laid out
        readonly LazyList timeline = new LazyList(new Thickness(28, 18, 28, 8), 880);
        class TimelineRow { public ChatItem Item; public bool Grouped; public bool Fresh; }
        readonly HashSet<int> expandedItems = new HashSet<int>();   // long messages the user opened in full
        readonly StackPanel workingRow = new StackPanel { Orientation = Orientation.Horizontal };
        readonly Border emptyState = new Border();
        // composer
        readonly TextBox input = new TextBox();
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
        readonly Flyout modelFlyout = new Flyout { Placement = PlacementMode.TopEdgeAlignedLeft };
        readonly Flyout targetFlyout = new Flyout { Placement = PlacementMode.TopEdgeAlignedLeft };
        // The model picked for new agents of each kind ("" = default); kept while the app runs
        static readonly Dictionary<string, string> chosenModel = new Dictionary<string, string> { { "claude", "" }, { "gpt", "" } };
        static readonly Dictionary<string, string> chosenEffort = new Dictionary<string, string> { { "claude", "" }, { "gpt", "high" } };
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
        // what each chat in the sidebar shows: working (pulsing), a new message for you, or done (cleared when you look)
        readonly HashSet<string> chatUnread = new HashSet<string>(), chatDone = new HashSet<string>(), chatWorking = new HashSet<string>();
        bool closeConfirmed;

        static readonly StringComparison PathCmp = Util.IsWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        public MainWindow(Hub h)
        {
            hub = h;
            Title = "AI Hub";
            Width = 1440; Height = 900; MinWidth = 980; MinHeight = 620;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            V.DarkChrome(this);
            Icon = V.AppIcon();

            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition());
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(28) });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(264) });
            root.ColumnDefinitions.Add(new ColumnDefinition { MinWidth = 480 });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            root.ColumnDefinitions.Add(rightCol);

            var side = BuildSidebar(); root.Children.Add(side);
            var center = BuildCenter(); Grid.SetColumn(center, 1); root.Children.Add(center);
            var split = new GridSplitter { Width = 5, Background = Brushes.Transparent, ResizeDirection = GridResizeDirection.Columns, ResizeBehavior = GridResizeBehavior.PreviousAndNext };
            Grid.SetColumn(split, 2); root.Children.Add(split);
            var right = BuildRight(); Grid.SetColumn(right, 3); root.Children.Add(right);
            var status = BuildStatus(); Grid.SetRow(status, 1); Grid.SetColumnSpan(status, 4); root.Children.Add(status);
            // layers over the whole window: the drop target while files are dragged in, and the media viewer
            var shell = new Panel();
            shell.Children.Add(root);
            shell.Children.Add(BuildDropOverlay());
            shell.Children.Add(toastStack);
            shell.Children.Add(mediaLayer);
            Content = shell;
            viewer = new MediaViewer(mediaLayer, this);
            Activated += (s, e) => { if (chatId != null && (chatUnread.Remove(chatId) | chatDone.Remove(chatId))) UpdateBadges(); };
            AddHandler(KeyDownEvent, (s, e) => { if (viewer.HandleKey(e)) e.Handled = true; }, RoutingStrategies.Tunnel, true);

            // files dropped anywhere on the window are attached to the next message
            DragDrop.SetAllowDrop(this, true);
            EventHandler<DragEventArgs> over = (s, e) =>
            {
                if (!e.Data.Contains(DataFormats.Files)) return;
                e.DragEffects = DragDropEffects.Copy; e.Handled = true;
                if (!dropOverlay.IsVisible || e.RoutedEvent == DragDrop.DragEnterEvent) ShowDropOverlay(e.Data.GetFiles());
            };
            AddHandler(DragDrop.DragEnterEvent, over, RoutingStrategies.Bubble, true);
            AddHandler(DragDrop.DragOverEvent, over, RoutingStrategies.Bubble, true);
            // DragLeave also fires when the pointer moves from one control to another: only leaving the window counts
            AddHandler(DragDrop.DragLeaveEvent, (s, e) =>
            {
                var p = e.GetPosition(this);
                if (p.X <= 1 || p.Y <= 1 || p.X >= Bounds.Width - 1 || p.Y >= Bounds.Height - 1) HideDropOverlay();
            }, RoutingStrategies.Bubble, true);
            AddHandler(DragDrop.DropEvent, (s, e) =>
            {
                HideDropOverlay();
                var files = e.Data.GetFiles();
                if (files == null) return;
                e.Handled = true;
                foreach (var f in files) { var p = f.TryGetLocalPath(); if (p != null) AddAttachment(p); }
                input.Focus();
            }, RoutingStrategies.Bubble, true);

            hub.ChatItemAdded += (c, it) => Ui(() => OnItem(c, it));
            hub.ChatItemChanged += (c, it) => Ui(() => { if (c == chatId) RefreshItemRow(it); });
            hub.MessagesRead += ids => Ui(() => RefreshMessages(ids));
            hub.AgentChanged += a => Ui(() => OnAgentChanged(a));
            WireTasks();
            hub.AgentOutput += (a, l) => Ui(() => { if (a.Name == focusAgent && tabAgent.IsChecked == true) AppendRaw(l, true); });
            hub.HubLog += s => Ui(UpdateStatus);
            hub.UiCommand += (op, arg) => Ui(() =>
            {
                if (op == "focus") { var a = hub.Find(arg); focusAgent = a != null ? a.Name : null; if (a != null && a.ChatId != chatId) OpenChat(a.ChatId); focusAgent = a != null ? a.Name : null; RebuildChips(); RebuildTimeline(); ShowAgentPane(); tabAgent.IsChecked = true; }
                else if (op == "preview") { tabFiles.IsChecked = true; ShowPreview(arg); }
                else if (op == "tasks") tabTasks.IsChecked = true;
                else if (op == "agents") { focusAgent = null; tabAgent.IsChecked = true; RebuildChips(); ShowAgentPane(); }
                else if (op == "bell") { bellFlyout.Content = NotesPanel(); bellFlyout.ShowAt(bellBtn); }
                else if (op == "files") { tabFiles.IsChecked = true; }
                else if (op == "settings") { OpenSettings(); }
                else if (op == "target") { SetTarget(arg); }
                else if (op == "compose") { input.Focus(); input.Text = arg ?? ""; input.CaretIndex = input.Text.Length; }
                else if (op == "submit") { Submit(); }
                else if (op == "models") { BuildModelPopup(); modelFlyout.ShowAt(modelBtn); }
                else if (op == "chat") { focusAgent = null; OpenChat(arg); }
                else if (op == "scroll") { double y; if (arg == "end") timeline.ScrollToEndLater(); else if (double.TryParse(arg, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out y)) timeline.ScrollToFraction(y); }
                else if (op == "update-check") { _ = CheckForUpdates(arg != "loud"); }
                else if (op == "refresh") { RebuildSidebar(); RefreshHeader(); }
                else if (op == "media") { if (arg != null) viewer.Open(arg, ChatMedia()); }
                else if (op == "media-key") { Key k; if (Enum.TryParse(arg, out k)) viewer.HandleKey(new KeyEventArgs { Key = k }); }
                else if (op == "restart") { RestartKeepingAgents(); }
            });
            fsDebounce.Tick += (s, e) => { fsDebounce.Stop(); OnFilesChanged(); };
            var tick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) }; tick.Tick += (s, e) => UpdateStatus(); tick.Start();

            Opened += (s, e) =>
            {
                RebuildSidebar();
                var first = hub.Store.Projects.SelectMany(p => p.chats).FirstOrDefault();
                if (first != null) OpenChat(first.id);
                UpdateStatus();
                input.Focus();
                if (!hub.Cfg.skipUpdateCheck) _ = CheckForUpdates(true);
                if (hub.Cfg.seenLog < UpdateLog.LocalVersion) DispatcherTimer.RunOnce(() => ShowUpdateLog(true), TimeSpan.FromMilliseconds(900));
                if (Program.Restarted)
                {
                    // started by the previous AI Hub, which had the focus: Windows may open it minimized or behind
                    if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
                    Activate();
                    DispatcherTimer.RunOnce(() => { if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal; Activate(); }, TimeSpan.FromMilliseconds(600));
                }
            };
            Closing += async (s, e) =>
            {
                if (updating || closeConfirmed || !hub.Agents.Any(a => a.Active)) return;
                e.Cancel = true;
                // pausing keeps their work for the next launch (turning the computer off); stopping ends it
                int pick = await Dialogs.Choose(this, "Agents are still working. Pause them so they continue when you open AI Hub again, or stop them?", "Cancel", "Stop and quit", "Pause and quit");
                if (pick <= 0) return;
                if (pick == 2) foreach (var p in hub.Store.Projects.ToList()) if (p.chats.Any(c => hub.AgentsOf(c.id).Any(a => a.Active))) hub.PauseProject(p.id);
                closeConfirmed = true; Close();
            };
        }

        static void Ui(Action a) { Dispatcher.UIThread.Post(a); }
        void Info(string text) { _ = Dialogs.Info(this, text); }

        // A click on a row that landed on one of its buttons belongs to the button.
        static bool OnButton(RoutedEventArgs e) { var v = e.Source as Visual; return v != null && v.FindAncestorOfType<Button>(true) != null; }

        // Restart without stopping the agents: let go of their runs, start a new AI Hub that waits for this one to close,
        // then close. The new one takes the same port and token and reads the runs on.
        void RestartKeepingAgents()
        {
            if (updating) return;
            updating = true;
            hub.DetachForRestart();
            try { Program.Relaunch(); } catch (Exception ex) { hub.Log("Could not restart: " + ex.Message); }
            Close();
        }

        // =================================================================== drop target
        // While files are dragged over the window: the whole window dims and says what will happen on release.
        readonly Border dropOverlay = new Border { IsVisible = false, IsHitTestVisible = false, Opacity = 0 };
        readonly TextBlock dropTitle = new TextBlock(), dropSub = new TextBlock(), dropNames = new TextBlock();
        DispatcherTimer dropHide;

        Control BuildDropOverlay()
        {
            dropOverlay.Background = new SolidColorBrush(Color.FromArgb(0xD8, 0x0D, 0x0F, 0x14));
            dropOverlay.Transitions = new Avalonia.Animation.Transitions { new Avalonia.Animation.DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(140) } };
            var frame = new Grid { Margin = new Thickness(18) };
            frame.Children.Add(new Avalonia.Controls.Shapes.Rectangle
            {
                Stroke = V.B("AccentBrush"), StrokeThickness = 2, StrokeDashArray = new Avalonia.Collections.AvaloniaList<double> { 6, 4 },
                RadiusX = 18, RadiusY = 18, Opacity = 0.8
            });
            var mid = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var ic = new Border { Width = 72, Height = 72, CornerRadius = new CornerRadius(36), Background = V.B("AccentSoftBrush"), HorizontalAlignment = HorizontalAlignment.Center, Child = V.Icon("attach", 30, "AccentBrush") };
            ic.Child.HorizontalAlignment = HorizontalAlignment.Center; ic.Child.VerticalAlignment = VerticalAlignment.Center;
            mid.Children.Add(ic);
            dropTitle.FontFamily = V.F("DisplayFont"); dropTitle.FontSize = 24; dropTitle.FontWeight = FontWeight.SemiBold; dropTitle.Foreground = V.B("TextBrush");
            dropTitle.HorizontalAlignment = HorizontalAlignment.Center; dropTitle.Margin = new Thickness(0, 18, 0, 4);
            dropSub.FontSize = 13; dropSub.Foreground = V.B("SubBrush"); dropSub.HorizontalAlignment = HorizontalAlignment.Center;
            dropNames.FontSize = 12; dropNames.Foreground = V.B("FaintBrush"); dropNames.HorizontalAlignment = HorizontalAlignment.Center; dropNames.TextAlignment = TextAlignment.Center; dropNames.Margin = new Thickness(0, 12, 0, 0);
            mid.Children.Add(dropTitle); mid.Children.Add(dropSub); mid.Children.Add(dropNames);
            frame.Children.Add(mid);
            dropOverlay.Child = frame;
            // a drag that ends outside the window sends no event at all: hide when the drag goes quiet
            dropHide = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            dropHide.Tick += (s, e) => HideDropOverlay();
            return dropOverlay;
        }

        void ShowDropOverlay(IEnumerable<IStorageItem> items)
        {
            dropHide.Stop(); dropHide.Start();
            if (dropOverlay.IsVisible && dropOverlay.Opacity > 0) return;
            var names = (items ?? Enumerable.Empty<IStorageItem>()).Select(f => f.Name).ToList();
            dropTitle.Text = names.Count == 1 ? "Drop to attach" : "Drop to attach " + names.Count + " files";
            string to = target.StartsWith("new:") ? (target == "new:gpt" ? "a new GPT agent" : "a new Claude agent") : target;
            dropSub.Text = "Sent with your next message to " + to;
            dropNames.Text = string.Join("\n", names.Take(4)) + (names.Count > 4 ? "\n+" + (names.Count - 4) + " more" : "");
            dropOverlay.IsVisible = true;
            dropOverlay.Opacity = 1;
        }

        void HideDropOverlay()
        {
            dropHide.Stop();
            if (!dropOverlay.IsVisible) return;
            dropOverlay.Opacity = 0;
            DispatcherTimer.RunOnce(() => { if (dropOverlay.Opacity == 0) dropOverlay.IsVisible = false; }, TimeSpan.FromMilliseconds(160));
        }

        // =================================================================== updates
        readonly Border updateBar = new Border { IsVisible = false, CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 0, 0, 8) };
        bool updating;

        async Task CheckForUpdates(bool quiet)
        {
            var info = await Updater.CheckAsync();
            if (info.Error != null) { hub.Log("Update check skipped: " + info.Error); if (!quiet) Info("Could not check for updates: " + info.Error); return; }
            hub.Log(info.Behind > 0 ? "Update available: " + info.Behind + " change(s) on " + info.Upstream : "AI Hub is up to date with " + info.Upstream);
            if (info.Behind == 0) { updateBar.IsVisible = false; if (!quiet) Info("AI Hub is up to date" + (info.Upstream != "" ? " with " + info.Upstream : "") + "."); return; }
            var sp = new StackPanel();
            sp.Children.Add(V.T("Update available", 13, "AccentBrush", true));
            sp.Children.Add(new TextBlock { Text = info.Behind + (info.Behind == 1 ? " new change" : " new changes") + " on " + info.Upstream, FontSize = 11, Foreground = V.B("FaintBrush"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 8) });
            var go = V.Btn("Update and restart", "primary", "update"); go.HorizontalAlignment = HorizontalAlignment.Left;
            ToolTip.SetTip(go, string.Join("\n", info.Changes.Select(c => "• " + c)));
            go.Click += (s, e) => ApplyUpdate();
            var coming = info.Log.Where(x => x.Version > UpdateLog.LocalVersion).ToList();
            if (coming.Count > 0)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                var what = V.Btn("What's new", "ghost"); what.Margin = new Thickness(6, 0, 0, 0);
                what.Click += (s, e) => { _ = new UpdateLogWindow(coming, "In the next update", 0).ShowDialog(this); };
                row.Children.Add(go); row.Children.Add(what);
                sp.Children.Add(row);
            }
            else sp.Children.Add(go);
            updateBar.Background = V.B("AccentSoftBrush");
            updateBar.Child = sp;
            updateBar.IsVisible = true;
        }

        // The update log. After an update (auto): the updates not seen yet; else every update, the unseen ones marked New.
        void ShowUpdateLog(bool auto)
        {
            var all = UpdateLog.Local;
            int seen = hub.Cfg.seenLog;
            var list = auto ? all.Where(x => x.Version > seen).ToList() : all;
            if (auto && seen == 0) list = all.Take(1).ToList();
            hub.Cfg.seenLog = UpdateLog.LocalVersion; try { hub.Cfg.Save(); } catch { }
            if (list.Count == 0) return;
            _ = new UpdateLogWindow(list, auto ? "AI Hub was updated" : "What's new", auto ? 0 : seen).ShowDialog(this);
        }

        // "Update and restart": a progress window while AI Hub pulls, builds and installs the new version itself, then it
        // lets go of the running agents (they keep working), starts the new AI Hub and closes; the new one reads on.
        async void ApplyUpdate()
        {
            if (updating) return;
            var running = hub.Agents.Count(a => a.Status == "running");
            var q = "Download and build the new version, then restart AI Hub?" + (running > 0 ? " The " + running + " running agent" + (running == 1 ? "" : "s") + " keep working during the restart." : "");
            if (!await Dialogs.Confirm(this, q, "AI Hub update", "Update", "Cancel")) return;
            updating = true;
            var up = new SelfUpdate();
            var w = new Window
            {
                Title = "Updating AI Hub", Width = 480, SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner,
                CanResize = false, ShowInTaskbar = false, Background = V.B("SurfaceBrush"), Icon = V.AppIcon()
            };
            V.DarkChrome(w, 0x1F1916);
            var sp = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };
            var step = V.T("Starting…", 14, "TextBrush", true);
            var pct = V.T("0 %", 12, "FaintBrush");
            var head = new DockPanel(); DockPanel.SetDock(pct, Dock.Right); head.Children.Add(pct); head.Children.Add(step);
            sp.Children.Add(head);
            var bar = new ProgressBar { Minimum = 0, Maximum = 1, Value = 0, Height = 6, MinHeight = 6, Margin = new Thickness(0, 12, 0, 8), Foreground = V.B("AccentBrush"), Background = V.B("LineBrush"), CornerRadius = new CornerRadius(3) };
            sp.Children.Add(bar);
            var detail = new TextBlock { FontSize = 11, Foreground = V.B("FaintBrush"), TextTrimming = TextTrimming.CharacterEllipsis, Text = running > 0 ? "Agents keep working while AI Hub updates." : " " };
            sp.Children.Add(detail);
            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
            var cancel = V.Btn("Cancel", "outline");
            btnRow.Children.Add(cancel);
            sp.Children.Add(btnRow);
            w.Content = sp;
            bool done = false, failed = false;
            cancel.Click += (s, e) => { if (failed) { w.Close(); return; } cancel.IsEnabled = false; step.Text = "Cancelling…"; up.Cancel(); };
            w.Closing += (s, e) => { if (!done && !failed) { e.Cancel = true; } };   // only Cancel or the end closes it
            double shown = 0;
            up.Progress = (f, st, d) => Dispatcher.UIThread.Post(() =>
            {
                if (f < shown) f = shown; shown = f;
                bar.Value = f; pct.Text = Math.Round(f * 100) + " %"; step.Text = st;
                if (!string.IsNullOrEmpty(d)) detail.Text = d;
                if (f >= 0.93) cancel.IsEnabled = false;   // installing: too late to stop
            });
            _ = w.ShowDialog(this);
            hub.Log("Update: downloading and building (log: " + Path.Combine(Util.AppDataDir, "update.log") + ")");
            var err = await up.Run();
            if (err != null)
            {
                failed = true; updating = false;
                step.Text = err == "Cancelled." ? "Update cancelled" : "The update could not be installed";
                step.Foreground = V.B(err == "Cancelled." ? "TextBrush" : "RedBrush");
                detail.Text = err == "Cancelled." ? "Nothing was changed." : err + "\n\nNothing was changed. Log: " + Path.Combine(Util.AppDataDir, "update.log");
                detail.TextWrapping = TextWrapping.Wrap; detail.TextTrimming = TextTrimming.None;
                bar.Value = 0; pct.Text = "";
                cancel.Content = V.T("Close", 13); cancel.IsEnabled = true;
                hub.Log("Update failed: " + err);
                return;
            }
            bar.Value = 1; pct.Text = "100 %"; step.Text = "Restarting AI Hub…";
            await Task.Delay(400);
            try { hub.DetachForRestart(); up.Launch(); }
            catch (Exception ex)
            {
                failed = true; updating = false;
                step.Text = "Installed, but AI Hub could not restart itself"; detail.TextWrapping = TextWrapping.Wrap; detail.TextTrimming = TextTrimming.None;
                detail.Text = ex.Message + "\n\nOpen AI Hub again to use the new version.";
                cancel.Content = V.T("Close", 13); cancel.IsEnabled = true;
                return;
            }
            hub.Log("Update installed: AI Hub restarts now");
            done = true; w.Close();
            Close();
        }

        // =================================================================== sidebar
        Control BuildSidebar()
        {
            var dock = new DockPanel { Background = V.B("SidebarBrush") };
            var brand = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(18, 18, 18, 18) };
            var logo = new Grid { Width = 30, Height = 22, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
            logo.Children.Add(new Avalonia.Controls.Shapes.Ellipse { Width = 18, Height = 18, Fill = V.B("ClaudeBrush"), HorizontalAlignment = HorizontalAlignment.Left });
            logo.Children.Add(new Avalonia.Controls.Shapes.Ellipse { Width = 18, Height = 18, Fill = V.B("GptBrush"), HorizontalAlignment = HorizontalAlignment.Right, Opacity = 0.9 });
            brand.Children.Add(logo);
            var bt = new StackPanel();
            bt.Children.Add(new TextBlock { Text = "AI Hub", FontFamily = V.F("DisplayFont"), FontSize = 17, FontWeight = FontWeight.SemiBold });
            bt.Children.Add(V.T("Claude and GPT, working together", 11, "FaintBrush"));
            brand.Children.Add(bt);
            DockPanel.SetDock(brand, Dock.Top); dock.Children.Add(brand);

            var secHead = new DockPanel { Margin = new Thickness(18, 4, 10, 6) };
            var addProj = V.IconBtn("plus", "New project", 12); addProj.Width = 26; addProj.Height = 26;
            addProj.Click += (s, e) => NewProject();
            DockPanel.SetDock(addProj, Dock.Right); secHead.Children.Add(addProj);
            secHead.Children.Add(new TextBlock { Text = "PROJECTS", FontSize = 11, FontWeight = FontWeight.SemiBold, Foreground = V.B("FaintBrush"), VerticalAlignment = VerticalAlignment.Center });
            DockPanel.SetDock(secHead, Dock.Top); dock.Children.Add(secHead);

            var foot = new StackPanel { Margin = new Thickness(10, 8, 10, 12) };
            var bSettings = V.Btn("Settings and MCP servers", "ghost", "settings");
            bSettings.Click += (s, e) => OpenSettings();
            var bStop = V.Btn("Stop all agents", "ghost", "stop");
            bStop.Click += async (s, e) => { if (await Dialogs.Confirm(this, "Stop every agent started by AI Hub?")) hub.StopAll(); };
            var bUpdate = V.Btn("Check for updates", "ghost", "update");
            ToolTip.SetTip(bUpdate, "Look for a new version of AI Hub on its git remote now");
            bUpdate.Click += async (s, e) =>
            {
                var label = ((StackPanel)bUpdate.Content).Children.OfType<TextBlock>().First();
                bUpdate.IsEnabled = false; label.Text = "Checking for updates…";
                try { await CheckForUpdates(false); }
                finally { bUpdate.IsEnabled = true; label.Text = "Check for updates"; }
            };
            var bNews = V.Btn("What's new", "ghost", "doc");
            ToolTip.SetTip(bNews, "The update log: new things and fixes of every update");
            bNews.Click += (s, e) => ShowUpdateLog(false);
            var bPhone = V.Btn("Phone", "ghost", "phone");
            ToolTip.SetTip(bPhone, "Follow and answer your chats from your phone through a relay server");
            bPhone.Click += async (s, e) => { if (hub.Companion != null) await new PhoneWindow(hub).ShowDialog(this); };
            Action phoneLabel = () =>
            {
                var c = hub.Companion; var label = ((StackPanel)bPhone.Content).Children.OfType<TextBlock>().First();
                label.Text = c == null || c.Status == "off" ? "Phone" : c.Status == "online" ? "Phone · connected" + (c.Devices.Count > 0 ? " (" + c.Devices.Count + ")" : "") : c.Status == "error" ? "Phone · problem" : "Phone · connecting…";
            };
            if (hub.Companion != null) hub.Companion.Changed += () => Ui(phoneLabel);
            phoneLabel();
            var bLogs = V.Btn("Open logs folder", "ghost", "folder");
            bLogs.Click += (s, e) => V.OpenPath(hub.LogDir);
            foot.Children.Add(updateBar);
            foreach (var b in new[] { bSettings, bPhone, bUpdate, bNews, bStop, bLogs }) { b.HorizontalAlignment = HorizontalAlignment.Stretch; b.HorizontalContentAlignment = HorizontalAlignment.Left; foot.Children.Add(b); }
            DockPanel.SetDock(foot, Dock.Bottom); dock.Children.Add(foot);
            var sep = new Border { Height = 1, Background = V.B("LineBrush"), Margin = new Thickness(14, 0, 14, 0) };
            DockPanel.SetDock(sep, Dock.Bottom); dock.Children.Add(sep);

            var sv = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = projectsPanel, Padding = new Thickness(8, 0, 8, 8) };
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
                var row = SideRow(isCollapsed ? "chevron-right" : "chevron-down", proj.name, true, false);
                var plus = V.IconBtn("plus", "New chat in this project", 11); plus.Width = 24; plus.Height = 24; plus.Opacity = 0;
                plus.Click += (s, e) => { var c = hub.Store.CreateChat(proj.id, "Chat " + (proj.chats.Count + 1)); collapsed.Remove(proj.id); RebuildSidebar(); OpenChat(c.id); e.Handled = true; };
                ((DockPanel)row.Child).Children.Insert(0, plus); DockPanel.SetDock(plus, Dock.Right);
                row.PointerEntered += (s, e) => plus.Opacity = 1; row.PointerExited += (s, e) => plus.Opacity = 0;
                row.Tapped += (s, e) => { if (OnButton(e)) return; if (collapsed.Contains(proj.id)) collapsed.Remove(proj.id); else collapsed.Add(proj.id); RebuildSidebar(); };
                if (proj.paused)
                {
                    var tag = new TextBlock { Text = "paused", FontSize = 11, Foreground = V.B("YellowBrush"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 4, 0) };
                    ((DockPanel)row.Child).Children.Insert(0, tag); DockPanel.SetDock(tag, Dock.Right);
                }
                row.ContextMenu = V.Menu(proj.paused ? "Resume all agents" : "Pause all agents", (Action)(() => TogglePause(proj)),
                    "New chat", (Action)(() => { var c = hub.Store.CreateChat(proj.id, "Chat " + (proj.chats.Count + 1)); RebuildSidebar(); OpenChat(c.id); }),
                    "Rename project", (Action)(async () => { var n = await Dialogs.Ask(this, "Rename project", "Name", proj.name); if (n != null) { hub.Store.Rename(proj.id, n); RebuildSidebar(); RefreshHeader(); } }),
                    "Open project folder", (Action)(() => V.OpenPath(proj.folder)),
                    "Delete project", (Action)(() => DeleteProject(proj)));
                projectsPanel.Children.Add(row);
                if (isCollapsed) continue;
                foreach (var c in proj.chats.ToList())
                {
                    var chat = c;
                    var cr = SideRow("chat", chat.name, false, chat.id == chatId);
                    var badge = new TextBlock { FontSize = 11, Foreground = V.B("AccentBrush"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 4, 0) };
                    ((DockPanel)cr.Child).Children.Insert(0, badge); DockPanel.SetDock(badge, Dock.Right);
                    chatBadges[chat.id] = badge;
                    cr.Tapped += (s, e) => OpenChat(chat.id);
                    cr.ContextMenu = V.Menu("Rename chat", (Action)(async () => { var n = await Dialogs.Ask(this, "Rename chat", "Name", chat.name); if (n != null) { hub.Store.Rename(chat.id, n); RebuildSidebar(); RefreshHeader(); } }),
                        "Delete chat", (Action)(() => DeleteChat(chat.id)));
                    projectsPanel.Children.Add(cr);
                }
            }
            UpdateBadges();
        }

        Border SideRow(string icon, string text, bool project, bool selected)
        {
            var dp = new DockPanel { LastChildFill = true };
            var ic = V.Icon(icon, project ? 11 : 13, selected ? "AccentBrush" : "FaintBrush");
            var icw = new Border { Width = 18, Margin = new Thickness(0, 0, 8, 0), Child = ic };
            DockPanel.SetDock(icw, Dock.Left);
            dp.Children.Add(icw);
            var t = V.T(text, 13, selected ? "TextBrush" : project ? "TextBrush" : "SubBrush", project || selected);
            t.VerticalAlignment = VerticalAlignment.Center;
            dp.Children.Add(t);
            var b = new Border
            {
                Child = dp, Padding = new Thickness(project ? 10 : 30, 7, 6, 7), CornerRadius = new CornerRadius(8), Cursor = V.Hand,
                Background = selected ? V.B("AccentSoftBrush") : Brushes.Transparent, Margin = new Thickness(0, project ? 6 : 1, 0, 0)
            };
            if (!selected)
            {
                b.PointerEntered += (s, e) => b.Background = V.B("CardBrush");
                b.PointerExited += (s, e) => b.Background = Brushes.Transparent;
            }
            return b;
        }

        void UpdateBadges()
        {
            foreach (var p in hub.Store.Projects) foreach (var c in p.chats)
            {
                int n = hub.AgentsOf(c.id).Count(a => a.Status == "running" || a.Status == "queued");
                if (n > 0) { chatWorking.Add(c.id); chatDone.Remove(c.id); }
                else if (chatWorking.Remove(c.id) && !Seen(c.id)) chatDone.Add(c.id);
                TextBlock b;
                if (!chatBadges.TryGetValue(c.id, out b)) continue;
                string text, brush, tip;
                if (n > 0) { text = "● working" + (n > 1 ? " " + n : ""); brush = "AccentBrush"; tip = n + " agent" + (n == 1 ? " is" : "s are") + " working"; }
                else if (chatUnread.Contains(c.id)) { bool d = chatDone.Contains(c.id); text = d ? "● new · done" : "● new"; brush = "YellowBrush"; tip = "An agent sent you a message" + (d ? "; the agents finished working" : ""); }
                else if (chatDone.Contains(c.id)) { text = "✓ done"; brush = "GreenBrush"; tip = "Finished working"; }
                else { text = ""; brush = "FaintBrush"; tip = null; }
                if (n > 0 && chatUnread.Contains(c.id)) { text += " · new"; tip += "; an agent sent you a message"; }
                if (b.Text != text) { b.Text = text; V.FadeTo(b, 0, 1, 220); }
                b.Foreground = V.B(brush);
                ToolTip.SetTip(b, tip);
                // a slow pulse while working
                if (n > 0) { if (!(b.Tag is string)) { b.Tag = "pulse"; StartPulse(b); } }
                else { b.Tag = null; b.Opacity = 1; }
            }
        }

        // the chat is on screen and the window has focus
        bool Seen(string id) { return id == chatId && IsActive; }

        void StartPulse(TextBlock b)
        {
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
            double ph = 0;
            t.Tick += (s, e) =>
            {
                if (!(b.Tag is string) || b.GetVisualRoot() == null) { t.Stop(); b.Opacity = 1; return; }
                ph += 0.05 * Math.PI * 2 / 1.6 / 1;   // ~1.6 s per cycle
                b.Opacity = 0.55 + 0.45 * (0.5 + 0.5 * Math.Cos(ph));
            };
            t.Start();
        }

        // Something for the user arrived in a chat they are not looking at
        void NoteForUser(string c, ChatItem it)
        {
            bool forUser = it.to == "user"
                || (it.type == "agent" && hub.Find(it.agent) != null && hub.Find(it.agent).Parent == "user")
                || (it.type == "file" && it.to == "user");
            if (!forUser || Seen(c)) return;
            chatUnread.Add(c);
        }

        // Pause: every agent of the project stops where it is and nothing of it starts until Resume (kept across a
        // restart of AI Hub, for turning the computer off). Resume restarts the agents that were working.
        async void TogglePause(Project p)
        {
            if (p == null) return;
            if (p.paused) { hub.ResumeProject(p.id); }
            else
            {
                int working = p.chats.Sum(c => hub.AgentsOf(c.id).Count(a => a.Active));
                if (working > 0 && !await Dialogs.Confirm(this, working + " agent" + (working == 1 ? " is" : "s are") + " working in \"" + p.name + "\". Pause them now? Their runs stop where they are and continue when you press Resume, even after restarting the computer.", "AI Hub", "Pause", "Cancel")) return;
                hub.PauseProject(p.id);
            }
            RebuildSidebar(); RefreshHeader();
        }

        async void NewProject()
        {
            var r = await Dialogs.NewProject(this, hub.Cfg.workDir);
            if (r == null) return;
            var p = hub.Store.CreateProject(r.Item1, r.Item2);
            var c = hub.Store.CreateChat(p.id, "Chat 1");
            RebuildSidebar(); OpenChat(c.id);
        }

        async void DeleteChat(string id)
        {
            if (hub.AgentsOf(id).Any(a => a.Active)) { Info("Stop the running agents in this chat first."); return; }
            if (!await Dialogs.Confirm(this, "Delete this chat and its history? Files in the project folder are kept.")) return;
            hub.Store.DeleteChat(id);
            if (chatId == id) { chatId = null; var f = hub.Store.Projects.SelectMany(p => p.chats).FirstOrDefault(); if (f != null) OpenChat(f.id); else ClearChat(); }
            RebuildSidebar();
        }

        async void DeleteProject(Project p)
        {
            if (p.chats.Any(c => hub.AgentsOf(c.id).Any(a => a.Active))) { Info("Stop the running agents in this project first."); return; }
            if (!await Dialogs.Confirm(this, "Remove project \"" + p.name + "\" and its chats from AI Hub? The folder on disk is NOT deleted.")) return;
            bool cur = p.chats.Any(c => c.id == chatId);
            hub.Store.DeleteProject(p.id);
            if (cur) { chatId = null; var f = hub.Store.Projects.SelectMany(x => x.chats).FirstOrDefault(); if (f != null) OpenChat(f.id); else ClearChat(); }
            RebuildSidebar();
        }

        // =================================================================== center
        Control BuildCenter()
        {
            var g = new Grid { Background = V.B("BgBrush") };
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition());
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // header
            var head = new DockPanel { Margin = new Thickness(28, 16, 18, 10) };
            var pane = V.IconBtn("panel", "Show or hide the side panel");
            pane.Click += (s, e) => rightCol.Width = rightCol.Width.Value < 10 ? new GridLength(430) : new GridLength(0);
            DockPanel.SetDock(pane, Dock.Right); head.Children.Add(pane);
            pauseBtn = V.Btn("Pause project", "ghost", "pause");
            pauseBtn.Margin = new Thickness(0, 0, 8, 0); pauseBtn.VerticalAlignment = VerticalAlignment.Center;
            ToolTip.SetTip(pauseBtn, "Pause every agent of this project (for example before turning the computer off). Resume continues their work.");
            pauseBtn.Click += (s, e) => TogglePause(hub.Store.ProjectOfChat(chatId));
            DockPanel.SetDock(pauseBtn, Dock.Right); head.Children.Add(pauseBtn);
            var tools = BuildHeaderTools(); DockPanel.SetDock(tools, Dock.Right); head.Children.Add(tools);
            var titles = new StackPanel();
            chatTitle.FontFamily = V.F("DisplayFont"); chatTitle.FontSize = 20; chatTitle.FontWeight = FontWeight.SemiBold;
            chatSub.FontSize = 12; chatSub.Foreground = V.B("FaintBrush"); chatSub.TextTrimming = TextTrimming.CharacterEllipsis; chatTitle.TextTrimming = TextTrimming.CharacterEllipsis; chatSub.Cursor = V.Hand; chatSub.Margin = new Thickness(0, 2, 0, 0);
            chatSub.Tapped += (s, e) => { var p = hub.Store.ProjectOfChat(chatId); if (p != null) V.OpenPath(p.folder); };
            ToolTip.SetTip(chatSub, "Open the project folder");
            pausedPill = V.Pill("Paused · nothing runs until you resume", "YellowBrush", "RaisedBrush", 11);
            pausedPill.HorizontalAlignment = HorizontalAlignment.Left; pausedPill.Margin = new Thickness(0, 6, 0, 0); pausedPill.IsVisible = false;
            titles.Children.Add(chatTitle); titles.Children.Add(chatSub); titles.Children.Add(pausedPill);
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
            eg.Children.Add(new Avalonia.Controls.Shapes.Ellipse { Width = 36, Height = 36, Fill = V.B("ClaudeBrush"), HorizontalAlignment = HorizontalAlignment.Left, Opacity = 0.85 });
            eg.Children.Add(new Avalonia.Controls.Shapes.Ellipse { Width = 36, Height = 36, Fill = V.B("GptBrush"), HorizontalAlignment = HorizontalAlignment.Right, Opacity = 0.75 });
            es.Children.Add(eg);
            es.Children.Add(new TextBlock { Text = "Start a conversation", FontFamily = V.F("DisplayFont"), FontSize = 22, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center });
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

        Control BuildComposer()
        {
            var card = new Border
            {
                Background = V.B("CardBrush"), BorderBrush = V.B("LineStrongBrush"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14),
                Padding = new Thickness(14, 10, 10, 10), MaxWidth = 880, Margin = new Thickness(28, 6, 28, 18),
                BoxShadow = BoxShadows.Parse("0 4 24 0 #59000000")
            };
            var sp = new StackPanel();
            attachPanel.Margin = new Thickness(0, 0, 0, 4);
            sp.Children.Add(attachPanel);

            var inputGrid = new Grid();
            input.Classes.Add("bare"); AutomationProperties.SetName(input, "Message"); input.AcceptsReturn = true; input.TextWrapping = TextWrapping.Wrap; input.MinHeight = 46; input.MaxHeight = 220;
            ScrollViewer.SetVerticalScrollBarVisibility(input, ScrollBarVisibility.Auto);
            input.AddHandler(KeyDownEvent, OnInputKey, RoutingStrategies.Tunnel);
            input.TextChanged += (s, e) => UpdateMentions();
            input.PropertyChanged += (s, e) => { if (e.Property == TextBox.CaretIndexProperty) UpdateMentions(); };
            input.LostFocus += (s, e) => { if (!(mentionPopup.Child != null && mentionPopup.Child.IsPointerOver)) mentionPopup.IsOpen = false; };
            mentionPopup.PlacementTarget = input; mentionPopup.Placement = PlacementMode.TopEdgeAlignedLeft; mentionPopup.IsLightDismissEnabled = false;
            mentionPopup.VerticalOffset = -8;
            mentionPopup.Child = new Border
            {
                Background = V.B("RaisedBrush"), BorderBrush = V.B("LineStrongBrush"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(6),
                Child = new ScrollViewer { MaxHeight = 320, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = mentionList }
            };
            inputGrid.Children.Add(input); inputGrid.Children.Add(mentionPopup);
            sp.Children.Add(inputGrid);

            var bar = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
            var send = V.Btn("Send", "primary", "send");
            send.Click += (s, e) => Submit();
            DockPanel.SetDock(send, Dock.Right); bar.Children.Add(send);
            var hint = composerHint = V.T("Enter to send  ·  Shift+Enter for a new line", 11, "FaintBrush");
            hint.Margin = new Thickness(0, 0, 12, 0); hint.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(hint, Dock.Right); bar.Children.Add(hint);

            targetBtn.Classes.Add("outline"); AutomationProperties.SetName(targetBtn, "Send to"); targetBtn.Padding = new Thickness(10, 5, 10, 5);
            targetBtn.Click += (s, e) => { BuildTargetPopup(); targetFlyout.ShowAt(targetBtn); };
            DockPanel.SetDock(targetBtn, Dock.Left); bar.Children.Add(targetBtn);
            nameBox.Width = 150; nameBox.Margin = new Thickness(8, 0, 0, 0); nameBox.Padding = new Thickness(8, 5, 8, 5);
            nameBox.Watermark = "name (optional)";
            ToolTip.SetTip(nameBox, "Agent name (optional)");
            DockPanel.SetDock(nameBox, Dock.Left); bar.Children.Add(nameBox);
            modelBtn.Classes.Add("outline"); AutomationProperties.SetName(modelBtn, "Model"); modelBtn.Padding = new Thickness(10, 5, 10, 5); modelBtn.Margin = new Thickness(8, 0, 0, 0);
            ToolTip.SetTip(modelBtn, "Model for the new agent");
            modelBtn.Click += (s, e) => { BuildModelPopup(); modelFlyout.ShowAt(modelBtn); };
            DockPanel.SetDock(modelBtn, Dock.Left); bar.Children.Add(modelBtn);
            var attach = V.IconBtn("attach", "Attach images or files"); attach.Margin = new Thickness(6, 0, 0, 0);
            attach.Click += async (s, e) =>
            {
                var picked = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { AllowMultiple = true, Title = "Attach files" });
                foreach (var f in picked) { var p = f.TryGetLocalPath(); if (p != null) AddAttachment(p); }
            };
            DockPanel.SetDock(attach, Dock.Left); bar.Children.Add(attach);
            bar.Children.Add(new Border());
            sp.Children.Add(bar);
            card.Child = sp;
            card.PointerPressed += (s, e) => { if (!OnButton(e) && !(e.Source is Visual v && v.FindAncestorOfType<TextBox>(true) != null)) input.Focus(); };
            SetTarget("new:claude");
            return card;
        }

        static Control Popup(Control content, double maxH)
        {
            return new ScrollViewer { MaxHeight = maxH, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = content };
        }

        Button ChoiceRow(string kind, string title, string sub, double minWidth, bool tick = false)
        {
            var row = new DockPanel();
            var av = V.Avatar(kind, 24); av.Margin = new Thickness(0, 0, 10, 0);
            DockPanel.SetDock(av, Dock.Left); row.Children.Add(av);
            if (tick) { var t = V.Icon("check", 13, "TextBrush"); t.Margin = new Thickness(12, 0, 0, 0); DockPanel.SetDock(t, Dock.Right); row.Children.Add(t); }
            var tx = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            tx.Children.Add(V.T(title, 13, "TextBrush", true));
            if (sub != null) tx.Children.Add(V.T(sub, 11, "FaintBrush"));
            row.Children.Add(tx);
            var b = new Button { Content = row, HorizontalContentAlignment = HorizontalAlignment.Stretch, HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(8, 6, 12, 6), MinWidth = minWidth };
            b.Classes.Add("ghost");
            AutomationProperties.SetName(b, title);
            return b;
        }

        void BuildTargetPopup()
        {
            var list = new StackPanel();
            Action<string, string, string, string> add = (key, kind, title, sub) =>
            {
                var b = ChoiceRow(kind, title, sub, 260);
                b.Click += (s, e) => { SetTarget(key); targetFlyout.Hide(); input.Focus(); };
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
            targetFlyout.Content = Popup(list, 420);
        }

        static TextBlock Label(string t) { return new TextBlock { Text = t, FontSize = 10.5, FontWeight = FontWeight.SemiBold, Foreground = V.B("FaintBrush"), Margin = new Thickness(10, 8, 0, 4), TextWrapping = TextWrapping.Wrap }; }

        static StackPanel ButtonFace(string kind, string text)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            var mark = V.Logo(kind, 14); mark.Margin = new Thickness(0, 0, 8, 0); mark.VerticalAlignment = VerticalAlignment.Center; sp.Children.Add(mark);
            sp.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
            var chev = V.Icon("chevron-up", 10, "FaintBrush"); chev.Margin = new Thickness(8, 1, 0, 0); sp.Children.Add(chev);
            return sp;
        }

        void RefreshModelBtn(string kind)
        {
            modelBtn.Content = ButtonFace(kind, Models.Label(kind, chosenModel[kind]) + "  ·  " + (chosenEffort[kind] != "" ? chosenEffort[kind] : "default effort"));
        }

        // A row of effort buttons; "" = the CLI's own default (Claude only)
        WrapPanel EffortRow(List<string> levels, string current, bool withDefault, Action<string> pick)
        {
            var row = new WrapPanel { Margin = new Thickness(6, 0, 6, 6) };
            var all = new List<string>(); if (withDefault) all.Add(""); all.AddRange(levels);
            foreach (var lv in all)
            {
                var level = lv;
                var pb = V.Btn(level == "" ? "default" : level, level == current ? "primary" : "outline");
                pb.Padding = new Thickness(11, 3, 11, 3); pb.Margin = new Thickness(0, 0, 6, 4); pb.FontSize = 12;
                pb.Click += (s, e) => pick(level);
                row.Children.Add(pb);
            }
            return row;
        }

        void BuildModelPopup()
        {
            string kind = target != null && target.StartsWith("new:") ? target.Substring(4) : "claude";
            var list = new StackPanel { MaxWidth = 520 };
            list.Children.Add(Label(kind == "claude" ? "CLAUDE MODEL" : "GPT MODEL"));
            foreach (var m in Models.For(kind))
            {
                var choice = m;
                var b = ChoiceRow(kind, choice.Label, choice.Id == "" ? choice.Note : choice.Id + "  ·  " + choice.Note, 300, chosenModel[kind] == choice.Id);
                b.Click += (s, e) => { chosenModel[kind] = choice.Id; RefreshModelBtn(kind); modelFlyout.Hide(); input.Focus(); };
                list.Children.Add(b);
            }
            list.Children.Add(Label("REASONING EFFORT  ·  higher = slower, more careful (xhigh / max for modelling and art)"));
            list.Children.Add(EffortRow(kind == "gpt" ? Models.EffortsOf(chosenModel["gpt"]) : Models.Efforts.ToList(), chosenEffort[kind], kind == "claude",
                lv => { chosenEffort[kind] = lv; RefreshModelBtn(kind); BuildModelPopup(); }));
            modelFlyout.Content = Popup(list, 460);
        }

        void SetTarget(string key)
        {
            target = key;
            bool isNew = key.StartsWith("new:");
            string kind = isNew ? key.Substring(4) : (hub.Find(key) != null ? hub.Find(key).Kind : "claude");
            targetBtn.Content = ButtonFace(kind, isNew ? (kind == "claude" ? "New Claude agent" : "New GPT agent") : "To " + key);
            nameBox.IsVisible = isNew;
            modelBtn.IsVisible = isNew;
            // (the bar is too narrow for the hint next to the name and model of a new agent)
            if (composerHint != null) composerHint.IsVisible = !isNew;
            if (isNew) RefreshModelBtn(kind);
            input.Watermark = isNew ? "Describe a task for a new " + (kind == "claude" ? "Claude" : "GPT") + " agent..." : "Message " + key + "...  Type @ to send to other agents or point one out";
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
            if (e.Key == Key.Enter && (e.KeyModifiers & KeyModifiers.Shift) == 0) { e.Handled = true; Submit(); return; }
            var cmd = Util.IsMac ? KeyModifiers.Meta : KeyModifiers.Control;
            if (e.Key == Key.V && (e.KeyModifiers & cmd) != 0) { e.Handled = true; Paste(); }
        }

        // Paste: files and pictures become attachments, anything else is pasted as text.
        async void Paste()
        {
            try
            {
                var cb = Clipboard;
                if (cb != null)
                {
                    var formats = await cb.GetFormatsAsync() ?? new string[0];
                    if (formats.Contains(DataFormats.Files))
                    {
                        var files = await cb.GetDataAsync(DataFormats.Files) as IEnumerable<IStorageItem>;
                        int n = 0;
                        if (files != null) foreach (var f in files) { var p = f.TryGetLocalPath(); if (p != null && File.Exists(p)) { AddAttachment(p); n++; } }
                        if (n > 0) return;
                    }
                    foreach (var fmt in formats.Where(f => f.IndexOf("png", StringComparison.OrdinalIgnoreCase) >= 0))
                    {
                        var bytes = await cb.GetDataAsync(fmt) as byte[];
                        if (bytes != null && bytes.Length > 8 && SavePasted(bytes)) return;
                    }
                    if (Util.IsWindows && !formats.Any(f => f == DataFormats.Text))
                    {
                        var dib = WinClipboard.GetDibAsBmp();
                        if (dib != null && SavePasted(dib)) return;
                    }
                }
                input.Paste();
            }
            catch (Exception ex) { hub.Log("Paste failed: " + ex.Message); }
        }

        bool SavePasted(byte[] imageBytes)
        {
            var dir = AttachDir(); if (dir == null) return false;
            try
            {
                using (var ms = new MemoryStream(imageBytes))
                {
                    var bmp = new Bitmap(ms);
                    var path = Path.Combine(dir, "pasted-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".png");
                    bmp.Save(path);
                    attachments.Add(path); RefreshAttachments();
                    return true;
                }
            }
            catch { return false; }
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
                if (!src.StartsWith(dir, PathCmp))
                {
                    dest = Path.Combine(dir, DateTime.Now.ToString("HHmmss") + "-" + Path.GetFileName(src));
                    File.Copy(src, dest, true);
                }
                attachments.Add(dest); RefreshAttachments();
            }
            catch (Exception ex) { Info("Could not attach: " + ex.Message); }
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
                else { var ic = V.Icon(V.FileIcon(f), 14, "SubBrush"); ic.Margin = new Thickness(2, 0, 8, 0); sp.Children.Add(ic); }
                var nm = V.T(Path.GetFileName(f), 12, "TextBrush"); nm.MaxWidth = 180; nm.VerticalAlignment = VerticalAlignment.Center; sp.Children.Add(nm);
                var x = V.IconBtn("close", "Remove", 9); x.Width = 22; x.Height = 22; x.Margin = new Thickness(4, 0, 0, 0);
                x.Click += (s, e) => { attachments.Remove(file); RefreshAttachments(); };
                sp.Children.Add(x);
                attachPanel.Children.Add(new Border { Background = V.B("RaisedBrush"), CornerRadius = new CornerRadius(8), Padding = new Thickness(6, 4, 4, 4), Margin = new Thickness(0, 0, 6, 6), Child = sp });
            }
        }

        void Submit()
        {
            var text = (input.Text ?? "").Trim();
            if (text.Length == 0 && attachments.Count == 0) return;
            if (chatId == null) { Info("Create a project and a chat first."); return; }
            if (text.Length == 0) text = "(see attached files)";
            string err;
            var files = attachments.ToList();
            List<Agent> recipients, refs;
            if (!hub.ParseMentions(text, chatId, out recipients, out refs)) { Info("No agent is working in this chat. @all only goes to the active agents."); return; }
            if (recipients.Count > 0)
            {
                // the message opens with @names: those agents get it, whatever the To button says
                hub.SendFromUserTo(recipients, text, files, chatId, refs, out err);
                if (err != null) Info(err);
                if (recipients.Count == 1 && recipients[0].ChatId == chatId) SetTarget(recipients[0].Name);
            }
            else if (target.StartsWith("new:"))
            {
                var kindNew = target.Substring(4);
                var a = hub.StartAgent(chatId, kindNew, nameBox.Text ?? "", text + hub.RefsNote(refs, null, chatId), "user", 0, files, chosenModel[kindNew], out err, chosenEffort[kindNew]);
                if (err != null) { Info(err); return; }
                nameBox.Text = "";
                SetTarget(a.Name);
            }
            else
            {
                var t = hub.Find(target);
                if (t == null) { Info("No agent named " + target); return; }
                hub.SendFromUserTo(new List<Agent> { t }, text, files, chatId, refs, out err);
                if (err != null) { Info(err); return; }
            }
            input.Text = ""; attachments.Clear(); RefreshAttachments(); mentionPopup.IsOpen = false;
        }

        // ------------------------------------------------------------ @mentions
        static readonly System.Text.RegularExpressions.Regex MentionRx = new System.Text.RegularExpressions.Regex(@"(?:^|[\s(,])@([\w.-]*)$", System.Text.RegularExpressions.RegexOptions.Compiled);

        void UpdateMentions()
        {
            var text = input.Text ?? "";
            int caret = Math.Min(input.CaretIndex, text.Length);
            string before = text.Substring(0, caret);
            var m = MentionRx.Match(before);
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
                Control av = a == null ? new Border { Width = 24, Height = 24, CornerRadius = new CornerRadius(12), Background = V.B("UserSoftBrush"), Child = new TextBlock { Text = "@", Foreground = V.B("AccentBrush"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.Bold } } : V.Avatar(a.Kind, 24);
                av.Margin = new Thickness(0, 0, 10, 0); DockPanel.SetDock(av, Dock.Left); row.Children.Add(av);
                var tx = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                tx.Children.Add(V.T(a == null ? "all" : a.Name, 13, "TextBrush", true));
                tx.Children.Add(V.T(a == null ? "the active agents of this chat (" + hub.AgentsOf(chatId).Count(Hub.ActiveForAll) + ")" : a.KindLabel + "  ·  " + a.Status, 11, "FaintBrush"));
                row.Children.Add(tx);
                var pick = a;
                var b = new Button { Content = row, HorizontalContentAlignment = HorizontalAlignment.Left, HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(8, 5, 12, 5), MinWidth = 300, Focusable = false };
                b.Classes.Add("ghost");
                AutomationProperties.SetName(b, "@" + (a == null ? "all" : a.Name));
                if (i == mentionSel) b.Background = V.B("AccentSoftBrush");
                b.Click += (s, e) => PickMention(pick);
                mentionList.Children.Add(b);
            }
        }

        void PickMention(Agent a)
        {
            if (mentionStart < 0) return;
            var name = a == null ? "all" : a.Name;
            var t = input.Text ?? "";
            int caret = Math.Min(input.CaretIndex, t.Length);
            var after = t.Substring(caret);
            int start = mentionStart;
            mentionPopup.IsOpen = false; mentionStart = -1;
            input.Text = t.Substring(0, start) + "@" + name + " " + after.TrimStart();
            input.CaretIndex = start + name.Length + 2;
            input.Focus();
        }

        // ------------------------------------------------------------ chat open / header
        void ClearChat()
        {
            timeline.Clear(); chips.Children.Clear(); chatTitle.Text = "No chat"; chatSub.Text = "";
            emptyState.IsVisible = true;
        }

        void OpenChat(string id)
        {
            chatId = id; focusAgent = null;
            chatUnread.Remove(id); chatDone.Remove(id);
            var ag = hub.AgentsOf(id);
            var top = ag.Where(a => a.Parent == "user").ToList();
            SetTarget(top.Count > 0 ? top[top.Count - 1].Name : "new:claude");
            RebuildSidebar();
            RefreshHeader();
            RebuildTimeline();
            WatchProject();
            ShowAgentPane();
            RefreshFiles();
            subParent = 0; RefreshTasks();
        }

        void RefreshHeader()
        {
            var c = hub.Store.Chat(chatId); var p = hub.Store.ProjectOfChat(chatId);
            chatTitle.Text = c != null ? c.name : "";
            chatSub.Text = p != null ? p.name + "   ·   " + p.folder : "";
            bool paused = p != null && p.paused;
            if (pausedPill != null) pausedPill.IsVisible = paused;
            if (pauseBtn != null)
            {
                pauseBtn.IsVisible = p != null;
                var look = V.Btn(paused ? "Resume project" : "Pause project", paused ? "primary" : "ghost", paused ? "play" : "pause"); var inner = look.Content; look.Content = null; pauseBtn.Content = inner;
                V.SetStyle(pauseBtn, paused ? "primary" : "ghost");
                AutomationProperties.SetName(pauseBtn, paused ? "Resume project" : "Pause project");
            }
            RebuildChips();
        }

        // A chat can hold dozens of agents: by default only the ones working (or paused, or the one you look at) get a
        // chip; the switch at the start shows all of them or hides the row.
        string ChipMode { get { var m = hub.Cfg.agentChips; return m == "all" || m == "hidden" ? m : "working"; } }

        void RebuildChips()
        {
            chips.Children.Clear();
            if (chatId == null) return;
            var ag = hub.AgentsOf(chatId);
            chips.IsVisible = ag.Count > 0;
            if (ag.Count == 0) return;
            var mode = ChipMode;
            var working = ag.Where(a => a.Active || a.Status == "paused").ToList();
            chips.Children.Add(ChipSwitch(mode, working.Count, ag.Count));
            if (mode == "hidden") return;
            chips.Children.Add(Chip(null, "All agents", null, null));
            var shown = mode == "all" ? ag : ag.Where(a => working.Contains(a) || a.Name == focusAgent).ToList();
            foreach (var a in shown) chips.Children.Add(Chip(a.Name, a.Name, a.Kind, a.Status));
            if (mode == "working" && shown.Count == 0)
            {
                var none = new TextBlock { Text = "No agent is working", FontSize = 12, Foreground = V.B("FaintBrush"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 5, 0, 0) };
                chips.Children.Add(none);
            }
        }

        Control ChipSwitch(string mode, int working, int all)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 10, 6), VerticalAlignment = VerticalAlignment.Center };
            var ic = V.Icon("filter", 12, "FaintBrush"); ic.Margin = new Thickness(2, 0, 6, 0); ic.VerticalAlignment = VerticalAlignment.Center; sp.Children.Add(ic);
            Action<string, string> opt = (key, label) =>
            {
                bool on = mode == key;
                var t = new TextBlock { Text = label, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(6, 5, 6, 5),
                    Foreground = on ? V.B("TextBrush") : V.B("FaintBrush"), FontWeight = on ? FontWeight.SemiBold : FontWeight.Normal, Cursor = V.Hand, Background = Brushes.Transparent };
                if (!on)
                {
                    t.PointerEntered += (s, e) => t.Foreground = V.B("SubBrush");
                    t.PointerExited += (s, e) => t.Foreground = V.B("FaintBrush");
                }
                t.Tapped += (s, e) => { hub.Cfg.agentChips = key; try { hub.Cfg.Save(); } catch { } RebuildChips(); };
                ToolTip.SetTip(t, key == "working" ? "Show only the agents that are working" : key == "all" ? "Show every agent of this chat" : "Hide the agents row");
                sp.Children.Add(t);
            };
            opt("working", "Working " + working);
            opt("all", "All " + all);
            opt("hidden", "Hide");
            var line = new Border { Width = 1, Height = 16, Background = V.B("LineStrongBrush"), Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(line);
            return sp;
        }

        Control Chip(string agent, string text, string kind, string status)
        {
            bool sel = focusAgent == agent;
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            if (status != null) { var d = V.Dot(status, 7); d.Margin = new Thickness(0, 0, 7, 0); sp.Children.Add(d); }
            sp.Children.Add(new TextBlock { Text = text, FontSize = 12, Foreground = sel ? V.B("TextBrush") : V.B("SubBrush"), VerticalAlignment = VerticalAlignment.Center, FontWeight = sel ? FontWeight.SemiBold : FontWeight.Normal });
            if (kind != null)
            {
                var mk = V.Logo(kind, 12); mk.Margin = new Thickness(7, 0, 4, 0); mk.VerticalAlignment = VerticalAlignment.Center; sp.Children.Add(mk);
                var ag = agent != null ? hub.Find(agent) : null;
                sp.Children.Add(new TextBlock { Text = ag != null ? ag.ModelLabel : (kind == "claude" ? "Claude" : "GPT"), FontSize = 10.5, Foreground = V.KindBrush(kind), VerticalAlignment = VerticalAlignment.Center });
            }
            var b = new Border
            {
                Child = sp, CornerRadius = new CornerRadius(14), Padding = new Thickness(11, 4, 11, 5), Margin = new Thickness(0, 0, 6, 6), Cursor = V.Hand,
                Background = sel ? V.B("RaisedBrush") : Brushes.Transparent, BorderBrush = sel ? V.B("FaintBrush") : V.B("LineStrongBrush"), BorderThickness = new Thickness(1)
            };
            b.Tapped += (s, e) =>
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
            Dispatcher.UIThread.Post(() => { if (sw.ElapsedMilliseconds >= 120 || PerfLog) hub.Log("UI " + what + ": " + build + " ms to build, " + sw.ElapsedMilliseconds + " ms until idle"); }, DispatcherPriority.Background);
        }
        static readonly bool PerfLog = Environment.GetEnvironmentVariable("AIHUB_PERF") == "1";

        void RebuildTimeline() { Timed("timeline", RebuildTimelineNow); }
        void RebuildTimelineNow()
        {
            timeline.Clear(); liveImages.Clear(); expandedItems.Clear();
            lastAgentInTimeline = null;
            if (chatId == null) { emptyState.IsVisible = true; return; }
            var items = hub.Store.ItemsOf(chatId);
            if (focusAgent != null) items = items.Where(i => i.agent == focusAgent || i.to == focusAgent).ToList();
            if (hub.Cfg.messagesOnly) items = items.Where(i => !HiddenInMessagesOnly(i)).ToList();
            // every item of the chat: the list only builds what is on screen, so there is no need to cut old ones
            var rows = new List<object>();
            foreach (var it in items) { var r = MakeRow(it, false); if (r != null) rows.Add(r); }
            foreach (var r in rows) timeline.Rows.Add(r);
            emptyState.IsVisible = items.Count == 0 && focusAgent == null;
            UpdateWorking();
            timeline.ScrollToEndLater();
        }

        void OnItem(string c, ChatItem it)
        {
            NoteForUser(c, it);
            if (ForUser(it)) OnNoteArrived(c, it);
            if (c != chatId) { UpdateBadges(); return; }
            if (chatUnread.Contains(c)) UpdateBadges();
            if (focusAgent != null && it.agent != focusAgent && it.to != focusAgent) return;
            if (hub.Cfg.messagesOnly && HiddenInMessagesOnly(it)) return;
            bool atBottom = timeline.AtBottom();
            emptyState.IsVisible = false;
            var row = MakeRow(it, true);
            if (row != null) timeline.Rows.Add(row);
            if (it.type == "file" && it.files.Count > 0) { tabFiles.IsChecked = true; ShowPreview(it.files[0]); }
            if (atBottom) timeline.ScrollToEndLater();
        }

        static readonly HashSet<string> ItemTypes = new HashSet<string> { "user", "agent", "tool", "msg", "spawn", "file", "status", "error" };

        // Makes a row (cheap: no view yet). The grouping with the previous row is decided here, in order.
        TimelineRow MakeRow(ChatItem it, bool animate)
        {
            if (!ItemTypes.Contains(it.type ?? "")) return null;
            bool grouped = (it.type == "agent" || it.type == "tool") && lastAgentInTimeline == it.agent && (it.When - lastAgentTime).TotalMinutes < 3;
            if (it.type == "agent" || it.type == "tool") { lastAgentInTimeline = it.agent; lastAgentTime = it.When; } else lastAgentInTimeline = null;
            return new TimelineRow { Item = it, Grouped = grouped, Fresh = animate };
        }

        // Builds the view of a row when it scrolls into range (and again after it was dropped off screen).
        Control BuildRow(TimelineRow row)
        {
            var it = row.Item;
            Control v = null;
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
            if (it.type != "status") v.ContextMenu = V.Menu("Copy text", (Action)(() => V.Copy(copyText ?? "")));
            if (row.Fresh) { row.Fresh = false; V.FadeIn(v); }
            return v;
        }

        // A long message shows its start and a button to open the rest (rendering 100 KB of Markdown at once stalls the UI).
        const int LongText = 6000, LongTextShown = 3000;
        Control MessageText(ChatItem it, double size)
        {
            var text = it.text ?? "";
            if (text.Length <= LongText || expandedItems.Contains(it.id)) return Markdown.Render(text, size);
            int cut = text.LastIndexOf('\n', LongTextShown); if (cut < LongTextShown / 2) cut = LongTextShown;
            var head = text.Substring(0, cut);
            if (System.Text.RegularExpressions.Regex.Matches(head, "```").Count % 2 == 1) head += "\n```";   // close a code block cut in half
            var sp = new StackPanel();
            sp.Children.Add(Markdown.Render(head, size));
            var lines = text.Count(ch => ch == '\n') + 1;
            var more = V.Btn("Show the whole message (" + V.FormatSize(text.Length) + ", " + lines + " lines)", "ghost", "chevron-down");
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

        Control Header(string agent, DateTime t, string extra = null)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            var kind = KindOf(agent);
            sp.Children.Add(new TextBlock { Text = agent, FontWeight = FontWeight.SemiBold, Foreground = V.KindBrush(kind), FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
            var tag = V.Pill(kind == "claude" ? "Claude" : "GPT", kind == "claude" ? "ClaudeBrush" : "GptBrush", kind == "claude" ? "ClaudeSoftBrush" : "GptSoftBrush", 10);
            tag.Margin = new Thickness(8, 0, 0, 0); sp.Children.Add(tag);
            if (extra != null) { var ex = V.T(extra, 12, "FaintBrush"); ex.Margin = new Thickness(8, 0, 0, 0); ex.VerticalAlignment = VerticalAlignment.Center; sp.Children.Add(ex); }
            var tm = V.T(t.ToString("HH:mm"), 11, "FaintBrush"); tm.Margin = new Thickness(10, 0, 0, 0); tm.VerticalAlignment = VerticalAlignment.Center;
            sp.Children.Add(tm);
            return sp;
        }

        Control WithAvatar(string agent, Control body, bool grouped, double topMargin = 14)
        {
            var g = new Grid { Margin = new Thickness(0, grouped ? 2 : topMargin, 0, 0) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            if (!grouped) g.Children.Add(V.Avatar(KindOf(agent), 30));
            Grid.SetColumn(body, 1); g.Children.Add(body);
            return g;
        }

        Control AgentBlock(ChatItem it, bool grouped)
        {
            var sp = new StackPanel();
            if (!grouped) sp.Children.Add(Header(it.agent, it.When));
            sp.Children.Add(MessageText(it, 13.5));
            return WithAvatar(it.agent, sp, grouped);
        }

        Control ToolRow(ChatItem it, bool grouped)
        {
            var sp = new StackPanel();
            if (!grouped) sp.Children.Add(Header(it.agent, it.When));
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 1, 0, 3) };
            var ic = V.Icon("tool", 11, "FaintBrush"); ic.Margin = new Thickness(0, 0, 8, 0); row.Children.Add(ic);
            row.Children.Add(new TextBlock { Text = it.text, FontFamily = V.F("MonoFont"), FontSize = 11.5, Foreground = V.B("FaintBrush"), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 760 });
            sp.Children.Add(row);
            return WithAvatar(it.agent, sp, grouped);
        }

        Control UserBubble(ChatItem it)
        {
            var sp = new StackPanel();
            var head = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 4, 5) };
            head.Children.Add(V.T("You", 12, "AccentBrush", true));
            var arrow = V.Icon("arrow-right", 10, "FaintBrush"); arrow.Margin = new Thickness(6, 1, 6, 0); head.Children.Add(arrow);
            var names = (it.to ?? it.agent ?? "").Split(new[] { ", " }, StringSplitOptions.RemoveEmptyEntries);
            for (int ni = 0; ni < names.Length; ni++)
            {
                if (ni > 0) head.Children.Add(V.T(",  ", 12, "FaintBrush"));
                head.Children.Add(new TextBlock { Text = names[ni], FontSize = 12, Foreground = V.KindBrush(KindOf(names[ni])), FontWeight = FontWeight.SemiBold });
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
        Control DeliveryFoot(ChatItem it, Border bubble)
        {
            var names = (it.to ?? it.agent ?? "").Split(new[] { ", " }, StringSplitOptions.RemoveEmptyEntries);
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 4, 4, 0) };
            var cancelledFor = it.cancelledFor ?? new List<string>();
            if (cancelledFor.Count > 0)
            {
                bool all = names.All(n => cancelledFor.Contains(n, StringComparer.OrdinalIgnoreCase));
                if (all) bubble.Opacity = 0.45;
                var ic = V.Icon("close", 10, "FaintBrush"); ic.Margin = new Thickness(0, 1, 6, 0); row.Children.Add(ic);
                row.Children.Add(V.T(all ? "Cancelled before it was read" : "Cancelled for " + string.Join(", ", cancelledFor), 11.5, "FaintBrush"));
                return row;
            }
            var unread = hub.UnreadBy(it);
            if (unread.Count == 0) return null;
            var wait = V.Icon("clock", 10, "FaintBrush"); wait.Margin = new Thickness(0, 1, 6, 0); row.Children.Add(wait);
            var lbl = V.T(names.Length > 1 ? "Not read yet by " + string.Join(", ", unread) : "Not read yet", 11.5, "FaintBrush"); lbl.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(lbl);
            var cancel = V.Btn("Cancel", "ghost", "close");
            cancel.Padding = new Thickness(8, 2, 8, 2); cancel.Margin = new Thickness(8, -3, 0, -3); cancel.FontSize = 11.5;
            ToolTip.SetTip(cancel, "Take this message back: " + string.Join(", ", unread) + (unread.Count > 1 ? " have" : " has") + " not read it yet");
            cancel.Click += (s, e) =>
            {
                string err; hub.CancelItem(it, out err);
                if (err != null) { cancel.IsEnabled = false; ToolTip.SetTip(cancel, err); RefreshItemRow(it); }
            };
            row.Children.Add(cancel);
            // Send now: only when one of them is busy (an idle agent reads it at once anyway)
            var busy = unread.Where(n => { var ag = hub.Find(n); return ag != null && (ag.Status == "running" || ag.Status == "queued"); }).ToList();
            if (busy.Count > 0)
            {
                var now = V.Btn("Send now", "ghost", "send");
                now.Padding = new Thickness(8, 2, 8, 2); now.Margin = new Thickness(4, -3, 0, -3); now.FontSize = 11.5;
                ToolTip.SetTip(now, "Stop " + string.Join(", ", busy) + "'s current run and give " + (busy.Count == 1 ? "it" : "them") + " this message right away (" + (busy.Count == 1 ? "it continues" : "they continue") + " the task after)");
                now.Click += (s, e) =>
                {
                    string err; var n = hub.SendNow(it, out err);
                    now.IsEnabled = false;
                    if (err != null) ToolTip.SetTip(now, err);
                    if (n.Count > 0) { now.Content = "Sending…"; }
                };
                row.Children.Add(now);
            }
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

        Control MessageCard(ChatItem it, bool spawn)
        {
            var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            head.Children.Add(V.Icon(spawn ? "spawn" : "chat", 12, spawn ? "YellowBrush" : "AccentBrush"));
            var fromK = KindOf(it.agent);
            head.Children.Add(new TextBlock { Text = it.agent, FontWeight = FontWeight.SemiBold, FontSize = 12.5, Foreground = V.KindBrush(fromK), Margin = new Thickness(8, 0, 0, 0) });
            head.Children.Add(new TextBlock { Text = spawn ? "  started a new agent  " : "  messaged  ", FontSize = 12.5, Foreground = V.B("SubBrush") });
            var toKind = it.to == "user" ? "user" : KindOf(it.to);
            head.Children.Add(new TextBlock { Text = it.to == "user" ? "you" : it.to, FontWeight = FontWeight.SemiBold, FontSize = 12.5, Foreground = it.to == "user" ? V.B("AccentBrush") : V.KindBrush(toKind) });
            var tm = V.T(it.When.ToString("HH:mm"), 11, "FaintBrush"); tm.Margin = new Thickness(10, 1, 0, 0); head.Children.Add(tm);
            var body = new StackPanel();
            body.Children.Add(head);
            var text = it.text ?? "";
            if (spawn) body.Children.Add(V.T("Task", 11, "FaintBrush"));
            body.Children.Add(Markdown.Render(text.Length > 1400 ? text.Substring(0, 1400) + " ..." : text, 13));
            if (it.files.Count > 0) body.Children.Add(Attachments(it.files, 300));
            return new Border
            {
                Background = V.B("SurfaceBrush"), BorderBrush = V.B("LineStrongBrush"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12),
                Padding = new Thickness(14, 10, 14, 12), Margin = new Thickness(44, 14, 40, 0), Child = body
            };
        }

        Control Attachments(List<string> files, double maxW)
        {
            var wp = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            foreach (var f in files) wp.Children.Add(FileTile(f, maxW, 220));
            return wp;
        }

        Control FileTile(string path, double maxW, double maxH)
        {
            var holder = new Border { Margin = new Thickness(0, 6, 8, 8), Cursor = V.Hand, HorizontalAlignment = HorizontalAlignment.Left, Background = Brushes.Transparent };
            ToolTip.SetTip(holder, path);
            Action render = () =>
            {
                if (Hub.IsImage(path))
                {
                    var bmp = V.LoadImage(path, (int)Math.Min(1200, maxW * 2));
                    if (bmp != null) { holder.Child = V.RoundedImage(bmp, maxW, maxH); return; }
                }
                var sp = new StackPanel { Orientation = Orientation.Horizontal };
                var ic = new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(8), Background = V.B("RaisedBrush"), Child = V.Icon(V.FileIcon(path), 15, "SubBrush") };
                ic.Child.HorizontalAlignment = HorizontalAlignment.Center;
                sp.Children.Add(ic);
                var tx = new StackPanel { Margin = new Thickness(10, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
                tx.Children.Add(V.T(Path.GetFileName(path), 12.5, "TextBrush", true));
                long len = 0; try { len = new FileInfo(path).Length; } catch { }
                bool av = MediaViewer.IsVideo(path) || MediaViewer.IsAudio(path);
                if (av) ic.Child = V.Icon(MediaViewer.IsAudio(path) ? "music" : "play", 15, "AccentBrush");
                tx.Children.Add(V.T(File.Exists(path) ? V.FormatSize(len) + (av ? "  ·  click to play" : "  ·  click to preview") : "file missing", 11, "FaintBrush"));
                sp.Children.Add(tx);
                holder.Child = new Border { Background = V.B("CardBrush"), BorderBrush = V.B("LineStrongBrush"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(8), Child = sp, MaxWidth = 340 };
            };
            render();
            holder.Tapped += (s, e) => OpenFile(path);
            holder.AttachedToVisualTree += (s, e) => { List<Action> l; if (!liveImages.TryGetValue(path, out l)) liveImages[path] = l = new List<Action>(); if (!l.Contains(render)) l.Add(render); };
            holder.DetachedFromVisualTree += (s, e) => { List<Action> l; if (liveImages.TryGetValue(path, out l)) l.Remove(render); };
            return holder;
        }

        // pictures, videos and sounds open in the full-window viewer (Left / Right go through the chat's media); the
        // rest goes to the preview panel
        void OpenFile(string path)
        {
            if (MediaViewer.IsMedia(path) && File.Exists(path)) { viewer.Open(path, ChatMedia()); return; }
            tabFiles.IsChecked = true; ShowPreview(path);
        }

        List<string> ChatMedia()
        {
            if (chatId == null) return new List<string>();
            return hub.Store.ItemsOf(chatId).Where(i => i.files != null).SelectMany(i => i.files).Where(f => MediaViewer.IsMedia(f) && File.Exists(f)).ToList();
        }

        Control FileCard(ChatItem it)
        {
            var sp = new StackPanel();
            sp.Children.Add(Header(it.agent, it.When, "shared a file"));
            if (!string.IsNullOrEmpty(it.text)) { var cap = V.Wrap(it.text, 13, "SubBrush"); cap.Margin = new Thickness(0, 0, 0, 2); sp.Children.Add(cap); }
            foreach (var f in it.files)
            {
                sp.Children.Add(FileTile(f, 520, 360));
                var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, -2, 0, 0) };
                var file = f;
                var pv = V.Btn("Preview", "ghost", "eye"); pv.Padding = new Thickness(8, 4, 8, 4); pv.Click += (s, e) => { tabFiles.IsChecked = true; ShowPreview(file); };
                var op = V.Btn("Open", "ghost", "open"); op.Padding = new Thickness(8, 4, 8, 4); op.Click += (s, e) => V.OpenPath(file);
                var fo = V.Btn(Util.IsMac ? "Show in Finder" : "Show in folder", "ghost", "folder"); fo.Padding = new Thickness(8, 4, 8, 4); fo.Click += (s, e) => V.Reveal(file);
                actions.Children.Add(pv); actions.Children.Add(op); actions.Children.Add(fo);
                sp.Children.Add(actions);
            }
            return WithAvatar(it.agent, sp, false);
        }

        Control StatusRow(ChatItem it)
        {
            var g = new Grid { Margin = new Thickness(44, 10, 0, 2) };
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(new Avalonia.Controls.Shapes.Ellipse { Width = 5, Height = 5, Fill = V.B(it.text == "stopped" ? "FaintBrush" : "GreenBrush"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
            sp.Children.Add(new TextBlock { Text = it.agent + " " + it.text, FontSize = 11.5, Foreground = V.B("FaintBrush") });
            sp.Children.Add(new TextBlock { Text = "  " + it.When.ToString("HH:mm"), FontSize = 11, Foreground = V.B("FaintBrush"), Opacity = 0.7 });
            g.Children.Add(sp);
            return g;
        }

        Control ErrorCard(ChatItem it)
        {
            var sp = new StackPanel();
            var h = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
            h.Children.Add(V.Icon("warning", 13, "RedBrush"));
            h.Children.Add(new TextBlock { Text = "  " + it.agent + " hit a problem", Foreground = V.B("RedBrush"), FontWeight = FontWeight.SemiBold, FontSize = 12.5 });
            sp.Children.Add(h);
            var tx = new SelectableTextBlock { Text = it.text, FontSize = 12.5, Foreground = V.B("SubBrush"), TextWrapping = TextWrapping.Wrap };
            sp.Children.Add(tx);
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
                var e = new Avalonia.Controls.Shapes.Ellipse { Width = 5, Height = 5, Fill = V.B("AccentBrush"), Margin = new Thickness(0, 0, 4, 0) };
                e.Classes.Add("blink" + i);
                dots.Children.Add(e);
            }
            workingRow.Children.Add(dots);
            workingRow.Children.Add(new TextBlock
            {
                Text = WorkingText(running),
                FontSize = 12, Foreground = V.B("SubBrush"), VerticalAlignment = VerticalAlignment.Center
            });
        }

        // "Pip is working · Nib is waiting for a free slot (4 of 4 agents run, Send now starts it anyway)"
        string WorkingText(List<Agent> list)
        {
            var run = list.Where(a => a.Status != "queued").Select(a => a.Name).ToList();
            var wait = list.Where(a => a.Status == "queued").Select(a => a.Name).ToList();
            var parts = new List<string>();
            if (run.Count > 0) parts.Add(string.Join(", ", run) + (run.Count == 1 ? " is working" : " are working"));
            if (wait.Count > 0)
            {
                int busy = hub.Agents.Count(a => a.Status == "running");
                parts.Add(string.Join(", ", wait) + (wait.Count == 1 ? " is" : " are") + " waiting for a free slot" +
                    (busy >= hub.Cfg.maxConcurrent ? " (" + busy + " of " + hub.Cfg.maxConcurrent + " run) · Send now starts it" : ""));
            }
            return string.Join("  ·  ", parts);
        }

        void OnAgentChanged(Agent a)
        {
            UpdateBadges();
            UpdateStatus();
            if (a.ChatId != chatId) return;
            if (tabTasks.IsChecked == true) UpdateTaskHint();
            RebuildChips();
            UpdateWorking();
            if (a.Name == focusAgent || focusAgent == null) ShowAgentHeader();
        }

        // =================================================================== right panel
        Control BuildRight()
        {
            var dock = new DockPanel { Background = V.B("SidebarBrush") };
            var tabs = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(14, 14, 14, 10) };
            tabAgent.Classes.Add("tab"); tabAgent.Content = "Agent"; tabAgent.GroupName = "rt"; tabAgent.IsChecked = true;
            tabFiles.Classes.Add("tab"); tabFiles.Content = "Files and live preview"; tabFiles.GroupName = "rt";
            tabTasks.Classes.Add("tab"); tabTasks.Content = "Tasks"; tabTasks.GroupName = "rt";
            tabAgent.IsCheckedChanged += (s, e) => { if (tabAgent.IsChecked != true) return; agentPane.IsVisible = true; filesPane.IsVisible = false; tasksPane.IsVisible = false; ShowAgentPane(); };
            tabTasks.IsCheckedChanged += (s, e) => { if (tabTasks.IsChecked != true) return; agentPane.IsVisible = false; filesPane.IsVisible = false; tasksPane.IsVisible = true; RefreshTasks(); };
            tabFiles.IsCheckedChanged += (s, e) => { if (tabFiles.IsChecked != true) return; agentPane.IsVisible = false; filesPane.IsVisible = true; tasksPane.IsVisible = false; RefreshFiles(); };
            tabs.Children.Add(tabAgent); tabs.Children.Add(tabTasks); tabs.Children.Add(tabFiles);
            DockPanel.SetDock(tabs, Dock.Top); dock.Children.Add(tabs);
            var body = new Grid();
            BuildAgentPane(); BuildFilesPane(); BuildTasksPane();
            filesPane.IsVisible = false; tasksPane.IsVisible = false;
            body.Children.Add(agentPane); body.Children.Add(filesPane); body.Children.Add(tasksPane);
            dock.Children.Add(body);
            return new Border { Child = dock, BorderBrush = V.B("LineBrush"), BorderThickness = new Thickness(1, 0, 0, 0) };
        }

        void BuildAgentPane()
        {
            agentPane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            agentPane.RowDefinitions.Add(new RowDefinition());
            agentHeader.Margin = new Thickness(16, 0, 16, 10);
            agentPane.Children.Add(agentHeader);
            rawScroll.Content = rawPanel; rawScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto; rawScroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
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
            Dispatcher.UIThread.Post(() => rawScroll.ScrollToEnd(), DispatcherPriority.Background);
        }

        void ShowAgentHeader()
        {
            agentHeader.Children.Clear();
            var a = hub.Find(focusAgent);
            if (a == null)
            {
                var ag = chatId == null ? new List<Agent>() : hub.AgentsOf(chatId);
                var head = new DockPanel();
                var tot = Tokens.OfChat(hub, chatId);
                if (tot.Total > 0)
                {
                    var tt = V.T(Tokens.Short(tot.Total) + " tokens", 12, "SubBrush", true); tt.VerticalAlignment = VerticalAlignment.Center;
                    ToolTip.SetTip(tt, "This chat, every agent and helper:\n" + Tokens.Breakdown(tot));
                    AutomationProperties.SetName(tt, "Chat tokens " + Tokens.Short(tot.Total));
                    DockPanel.SetDock(tt, Dock.Right); head.Children.Add(tt);
                }
                head.Children.Add(V.T("Agents in this chat", 14, "TextBrush", true));
                agentHeader.Children.Add(head);
                if (ag.Count == 0) { var n = V.Wrap("None yet.", 12.5, "FaintBrush"); n.Margin = new Thickness(0, 6, 0, 0); agentHeader.Children.Add(n); }
                foreach (var x in ag)
                {
                    var agent = x;
                    var row = new DockPanel { Margin = new Thickness(0, 8, 0, 0), Cursor = V.Hand, Background = Brushes.Transparent };
                    var av = V.Avatar(x.Kind, 26); av.Margin = new Thickness(0, 0, 10, 0); DockPanel.SetDock(av, Dock.Left); row.Children.Add(av);
                    var st = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center }; DockPanel.SetDock(st, Dock.Right);
                    st.Children.Add(V.Dot(x.Status, 7)); var stt = V.T(x.Status, 11.5, "SubBrush"); stt.Margin = new Thickness(6, 0, 0, 0); st.Children.Add(stt);
                    var xt = Tokens.Of(x);
                    var tk = V.T(xt.Total > 0 ? Tokens.Short(xt.Total) : "–", 11.5, "FaintBrush"); tk.Margin = new Thickness(12, 0, 0, 0); tk.MinWidth = 44; tk.TextAlignment = TextAlignment.Right;
                    ToolTip.SetTip(tk, x.Name + ": " + (xt.Total > 0 ? Tokens.Breakdown(xt) : "no tokens counted yet") + (x.Context > 0 ? "\nMemory now: " + Tokens.Short(x.Context) + " tokens sent with each step" : ""));
                    st.Children.Add(tk);
                    row.Children.Add(st);
                    var tx = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                    tx.Children.Add(V.T(x.Name, 13, "TextBrush", true));
                    tx.Children.Add(V.T(x.KindLabel + (x.Parent != "user" ? "  ·  started by " + x.Parent : ""), 11, "FaintBrush"));
                    row.Children.Add(tx);
                    row.Tapped += (s, e) => { focusAgent = agent.Name; SetTarget(agent.Name); RebuildChips(); RebuildTimeline(); ShowAgentPane(); };
                    agentHeader.Children.Add(row);
                }
                return;
            }
            var top = new DockPanel();
            var avt = V.Avatar(a.Kind, 36); avt.Margin = new Thickness(0, 0, 12, 0); DockPanel.SetDock(avt, Dock.Left); top.Children.Add(avt);
            var stop = V.Btn("Stop", "outline", "stop"); stop.Foreground = V.B("RedBrush"); stop.Padding = new Thickness(10, 4, 10, 4); stop.VerticalAlignment = VerticalAlignment.Center;
            stop.IsEnabled = a.Active; stop.Click += (s, e) => hub.Stop(a.Name);
            DockPanel.SetDock(stop, Dock.Right); top.Children.Add(stop);
            var names = new StackPanel();
            var nl = new StackPanel { Orientation = Orientation.Horizontal };
            nl.Children.Add(new TextBlock { Text = a.Name, FontSize = 15, FontWeight = FontWeight.SemiBold, FontFamily = V.F("DisplayFont") });
            var pill = V.Pill(a.Status, V.StatusKey(a.Status), "RaisedBrush", 10.5); pill.Margin = new Thickness(10, 0, 0, 0); nl.Children.Add(pill);
            names.Children.Add(nl);
            names.Children.Add(V.T(a.KindLabel + "  ·  " + a.Runs + (a.Runs == 1 ? " run" : " runs") + (a.Pid > 0 ? "  ·  pid " + a.Pid : "") + (a.Parent != "user" ? "  ·  started by " + a.Parent : ""), 11.5, "FaintBrush"));
            var at = Tokens.Of(a);
            if (at.Total > 0) { var bl = Tokens.Breakdown(at).Split('\n'); var tl = V.T(bl[0] + (a.Context > 0 ? "  ·  memory " + Tokens.Short(a.Context) : "") + "  ·  " + bl[1], 11.5, "FaintBrush"); tl.TextWrapping = TextWrapping.Wrap; ToolTip.SetTip(tl, Tokens.Breakdown(at)); names.Children.Add(tl); }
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
            bool atEnd = rawScroll.Offset.Y >= rawScroll.Extent.Height - rawScroll.Viewport.Height - 60;
            var g = new Grid { Margin = new Thickness(0, 0, 0, 5) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(58) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.Children.Add(new TextBlock { Text = l.Time.ToString("HH:mm:ss"), FontFamily = V.F("MonoFont"), FontSize = 10.5, Foreground = V.B("FaintBrush"), Margin = new Thickness(0, 1, 0, 0) });
            var t = new SelectableTextBlock { Text = Util.Trunc(l.Text, 3000), FontFamily = V.F("MonoFont"), FontSize = 11.5, Foreground = V.B(brush), TextWrapping = TextWrapping.Wrap };
            Grid.SetColumn(t, 1); g.Children.Add(t);
            rawPanel.Children.Add(g);
            if (rawPanel.Children.Count > 1200) rawPanel.Children.RemoveRange(0, 200);
            if (scroll && atEnd) Dispatcher.UIThread.Post(() => rawScroll.ScrollToEnd(), DispatcherPriority.Background);
        }

        // ------------------------------------------------------------ files + live preview
        void BuildFilesPane()
        {
            filesPane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            filesPane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 80 });
            filesPane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            filesPane.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Star), MinHeight = 120 });

            var bar = new DockPanel { Margin = new Thickness(16, 0, 10, 6) };
            var refresh = V.IconBtn("refresh", "Refresh", 12); refresh.Click += (s, e) => RefreshFiles();
            var openF = V.IconBtn("folder", "Open project folder", 12); openF.Click += (s, e) => { var p = hub.Store.ProjectOfChat(chatId); if (p != null) V.OpenPath(p.folder); };
            DockPanel.SetDock(refresh, Dock.Right); DockPanel.SetDock(openF, Dock.Right);
            bar.Children.Add(refresh); bar.Children.Add(openF);
            filesHeader.FontSize = 12; filesHeader.Foreground = V.B("SubBrush"); filesHeader.VerticalAlignment = VerticalAlignment.Center; filesHeader.TextTrimming = TextTrimming.CharacterEllipsis;
            bar.Children.Add(filesHeader);
            filesPane.Children.Add(bar);

            fileList.Margin = new Thickness(8, 0, 8, 6);
            fileList.SelectionChanged += (s, e) => { var p = (fileList.SelectedItem as Control)?.Tag as string; if (p != null) ShowPreview(p); };
            Grid.SetRow(fileList, 1); filesPane.Children.Add(fileList);

            var gs = new GridSplitter { Height = 5, Background = Brushes.Transparent, ResizeDirection = GridResizeDirection.Rows };
            var line = new Border { Height = 1, Background = V.B("LineBrush"), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
            Grid.SetRow(line, 2); filesPane.Children.Add(line);
            Grid.SetRow(gs, 2); filesPane.Children.Add(gs);

            var pv = new DockPanel { Background = V.B("BgBrush") };
            var ph = new DockPanel { Margin = new Thickness(16, 10, 10, 8) };
            var openBtn = V.Btn("Open", "ghost", "open"); openBtn.Padding = new Thickness(8, 4, 8, 4);
            openBtn.Click += (s, e) => { if (previewPath != null) V.OpenPath(previewPath); };
            DockPanel.SetDock(openBtn, Dock.Right); ph.Children.Add(openBtn);
            liveBadge.Text = "● LIVE"; liveBadge.FontSize = 10.5; liveBadge.FontWeight = FontWeight.SemiBold; liveBadge.Foreground = V.B("GreenBrush"); liveBadge.VerticalAlignment = VerticalAlignment.Center; liveBadge.Margin = new Thickness(8, 0, 8, 0); liveBadge.Opacity = 0.5;
            ToolTip.SetTip(liveBadge, "The preview reloads by itself when the file changes");
            DockPanel.SetDock(liveBadge, Dock.Right); ph.Children.Add(liveBadge);
            previewTitle.FontSize = 13; previewTitle.FontWeight = FontWeight.SemiBold; previewTitle.VerticalAlignment = VerticalAlignment.Center; previewTitle.TextTrimming = TextTrimming.CharacterEllipsis;
            ph.Children.Add(previewTitle);
            DockPanel.SetDock(ph, Dock.Top); pv.Children.Add(ph);
            preview.Margin = new Thickness(16, 0, 12, 12);
            pv.Children.Add(preview);
            Grid.SetRow(pv, 3); filesPane.Children.Add(pv);
            SetPreviewEmpty();
        }

        void SetPreviewEmpty()
        {
            previewPath = null; previewTitle.Text = "Preview"; liveBadge.IsVisible = false;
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
            if (filesPane.IsVisible) RefreshFiles();
            foreach (var c in changed)
            {
                List<Action> l;
                if (liveImages.TryGetValue(c, out l)) foreach (var a in l.ToList()) a();
                if (previewPath != null && string.Equals(c, previewPath, PathCmp))
                {
                    ShowPreview(previewPath, true);
                    V.FadeTo(liveBadge, 1, 0.5, 1200);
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
                var ic = V.Icon(V.FileIcon(f.FullName), 13, Hub.IsImage(f.FullName) ? "AccentBrush" : "SubBrush");
                var icw = new Border { Width = 22, Child = ic }; DockPanel.SetDock(icw, Dock.Left); row.Children.Add(icw);
                var when = V.T(V.Ago(f.LastWriteTime), 11, "FaintBrush"); DockPanel.SetDock(when, Dock.Right); when.VerticalAlignment = VerticalAlignment.Center; row.Children.Add(when);
                var tx = new StackPanel { Margin = new Thickness(6, 0, 8, 0) };
                tx.Children.Add(V.T(f.Name, 12.5, "TextBrush"));
                var rel = f.DirectoryName.Length > p.folder.Length ? f.DirectoryName.Substring(p.folder.Length).TrimStart('\\', '/') : "";
                if (rel.Length > 0) tx.Children.Add(V.T(rel, 10.5, "FaintBrush"));
                row.Children.Add(tx);
                fileList.Items.Add(row);
                if (previewPath != null && string.Equals(f.FullName, previewPath, PathCmp)) fileList.SelectedItem = row;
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
            if (c is ScrollViewer) return ((ScrollViewer)c).Offset.Y;
            if (c is LazyList) return ((LazyList)c).Scroller.Offset.Y;
            return 0;
        }

        void ShowPreviewNow(string path, bool live)
        {
            if (rightCol.Width.Value < 10) rightCol.Width = new GridLength(430);
            previewPath = path;
            previewTitle.Text = Path.GetFileName(path);
            ToolTip.SetTip(previewTitle, path);
            liveBadge.IsVisible = true;
            if (!File.Exists(path)) { preview.Content = V.Wrap("The file no longer exists.", 12.5, "FaintBrush"); return; }
            var ext = (Path.GetExtension(path) ?? "").ToLowerInvariant();
            try
            {
                if (Hub.IsImage(path))
                {
                    var bmp = V.LoadImage(path);
                    if (bmp == null) { if (!live) preview.Content = V.Wrap("Could not load the image (it may still be being written).", 12.5, "FaintBrush"); return; }
                    var img = new Image { Source = bmp, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Center, Cursor = V.Hand };
                    ToolTip.SetTip(img, "Click to open full size (zoom and move)");
                    img.Tapped += (s, e) => viewer.Open(path, ChatMedia());
                    RenderOptions.SetBitmapInterpolationMode(img, BitmapInterpolationMode.HighQuality);
                    var info = V.T(bmp.PixelSize.Width + " x " + bmp.PixelSize.Height + "  ·  " + V.FormatSize(new FileInfo(path).Length), 11, "FaintBrush"); info.Margin = new Thickness(0, 8, 0, 0);
                    var dp = new DockPanel(); DockPanel.SetDock(info, Dock.Bottom); dp.Children.Add(info); dp.Children.Add(img);
                    preview.Content = dp;
                    return;
                }
                if (MediaViewer.IsVideo(path) || MediaViewer.IsAudio(path))
                {
                    var card = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 40, 0, 0) };
                    var play = new Button { Classes = { "icon" }, Width = 84, Height = 84, CornerRadius = new CornerRadius(42), Background = V.B("AccentSoftBrush"), HorizontalAlignment = HorizontalAlignment.Center, Content = V.Icon("play", 34, "AccentBrush") };
                    AutomationProperties.SetName(play, "Play");
                    play.Click += (s, e) => viewer.Open(path, ChatMedia());
                    card.Children.Add(play);
                    var cap = V.T((MediaViewer.IsAudio(path) ? "Sound" : "Video") + "  ·  " + V.FormatSize(new FileInfo(path).Length), 12, "FaintBrush"); cap.HorizontalAlignment = HorizontalAlignment.Center; cap.Margin = new Thickness(0, 12, 0, 0);
                    card.Children.Add(cap);
                    preview.Content = card;
                    return;
                }
                var fi = new FileInfo(path);
                if (fi.Length > 2 * 1024 * 1024) { preview.Content = V.Wrap("Large file (" + V.FormatSize(fi.Length) + "). Use Open to view it.", 12.5, "FaintBrush"); return; }
                string text;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var sr = new StreamReader(fs, true)) text = sr.ReadToEnd();
                if (text.IndexOf('\0') >= 0) { preview.Content = V.Wrap("Binary file (" + V.FormatSize(fi.Length) + "). Use Open to view it.", 12.5, "FaintBrush"); return; }
                double keepOffset = live ? PreviewOffset() : 0;
                Action<double> restore;
                if (ext == ".md" || ext == ".markdown")
                {
                    if (text.Length <= 20000)
                    {
                        var sv = new ScrollViewer { Content = Markdown.Render(text, 13), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
                        preview.Content = sv; restore = y => sv.Offset = new Vector(0, y);
                    }
                    else
                    {
                        // long Markdown: rendered in pieces, only the pieces on screen are built
                        var list = new LazyList(new Thickness(0, 0, 6, 0)) { Build = o => Markdown.Render((string)o, 13) };
                        foreach (var c in Markdown.Chunks(text)) list.Rows.Add(c);
                        preview.Content = list; restore = list.ScrollTo;
                    }
                }
                else
                {
                    // text in pieces of 200 lines in a virtualized list: one text block for a long file lays out all of it
                    var lines = text.Replace("\r\n", "\n").Split('\n');
                    var list = new LazyList(new Thickness(0, 0, 6, 0), double.PositiveInfinity, true)
                    {
                        Build = o => new SelectableTextBlock { Text = (string)o, FontFamily = V.F("MonoFont"), FontSize = 12, TextWrapping = TextWrapping.NoWrap, Foreground = V.B("TextBrush") }
                    };
                    for (int i = 0; i < lines.Length; i += 200) list.Rows.Add(string.Join("\n", lines, i, Math.Min(200, lines.Length - i)));
                    preview.Content = list; restore = list.ScrollTo;
                }
                if (keepOffset > 0) Dispatcher.UIThread.Post(() => restore(keepOffset), DispatcherPriority.Background);
            }
            catch (IOException) { if (!live) preview.Content = V.Wrap("The file is busy; it will refresh when it is written.", 12.5, "FaintBrush"); }
            catch (Exception ex) { preview.Content = V.Wrap("Cannot preview: " + ex.Message, 12.5, "FaintBrush"); }
        }

        // =================================================================== status bar, settings
        Control BuildStatus()
        {
            hubLine.FontSize = 11.5; hubLine.Foreground = V.B("FaintBrush"); hubLine.VerticalAlignment = VerticalAlignment.Center; hubLine.Margin = new Thickness(16, 0, 16, 0); hubLine.TextTrimming = TextTrimming.CharacterEllipsis;
            var line = new DockPanel();
            DockPanel.SetDock(usageBar, Dock.Right); line.Children.Add(usageBar); line.Children.Add(hubLine);
            return new Border { Background = V.B("SidebarBrush"), BorderBrush = V.B("LineBrush"), BorderThickness = new Thickness(0, 1, 0, 0), Child = line };
        }

        void UpdateStatus()
        {
            var ag = hub.Agents;
            var ds = hub.Downstreams;
            hubLine.Text = "Hub MCP server on 127.0.0.1:" + hub.Port + "     " + ag.Count(a => a.Status == "running") + " running / max " + hub.Cfg.maxConcurrent +
                "     " + ag.Count(a => a.Status == "queued") + " queued     Shared MCP servers: " +
                (ds.Count == 0 ? "none (add them in Settings)" : string.Join(", ", ds.Select(d => d.Cfg.name + (d.Status.StartsWith("connected") ? " (" + d.Tools.Count + " tools)" : " (" + Util.Trunc(d.Status, 40) + ")"))));
        }

        async void OpenSettings()
        {
            var w = new SettingsWindow(hub.Cfg.Clone());
            if (await w.ShowDialog<bool>(this))
            {
                // the phone link is not edited in Settings and may have changed while the window was open
                w.Result.companionRelay = hub.Cfg.companionRelay; w.Result.companionOn = hub.Cfg.companionOn;
                w.Result.companionLinks = new Dictionary<string, string>(hub.Cfg.companionLinks ?? new Dictionary<string, string>());
                w.Result.messagesOnly = hub.Cfg.messagesOnly; w.Result.notifSeen = hub.Cfg.notifSeen; w.Result.notifRead = hub.Cfg.notifRead.ToList(); w.Result.usageCache = hub.Cfg.usageCache;
                try { w.Result.Save(); } catch (Exception ex) { Info("Could not save settings: " + ex.Message); }
                hub.ApplySettings(w.Result);
                UpdateStatus();
            }
        }
    }

    /// <summary>Windows only: reads a CF_DIB picture from the clipboard as the bytes of a .bmp file.</summary>
    static class WinClipboard
    {
        [DllImport("user32.dll")] static extern bool OpenClipboard(IntPtr h);
        [DllImport("user32.dll")] static extern bool CloseClipboard();
        [DllImport("user32.dll")] static extern IntPtr GetClipboardData(uint fmt);
        [DllImport("user32.dll")] static extern bool IsClipboardFormatAvailable(uint fmt);
        [DllImport("kernel32.dll")] static extern IntPtr GlobalLock(IntPtr h);
        [DllImport("kernel32.dll")] static extern bool GlobalUnlock(IntPtr h);
        [DllImport("kernel32.dll")] static extern UIntPtr GlobalSize(IntPtr h);
        const uint CF_DIB = 8;

        public static byte[] GetDibAsBmp()
        {
            if (!OperatingSystem.IsWindows() || !IsClipboardFormatAvailable(CF_DIB)) return null;
            if (!OpenClipboard(IntPtr.Zero)) return null;
            try
            {
                var h = GetClipboardData(CF_DIB); if (h == IntPtr.Zero) return null;
                var p = GlobalLock(h); if (p == IntPtr.Zero) return null;
                try
                {
                    int size = (int)GlobalSize(h).ToUInt64();
                    var dib = new byte[size]; Marshal.Copy(p, dib, 0, size);
                    int hdr = BitConverter.ToInt32(dib, 0), bits = BitConverter.ToInt16(dib, 14), comp = BitConverter.ToInt32(dib, 16), used = BitConverter.ToInt32(dib, 32);
                    int palette = used > 0 ? used * 4 : bits <= 8 ? (1 << bits) * 4 : 0;
                    if (comp == 3 && hdr == 40) palette += 12;   // BI_BITFIELDS masks after the header
                    var bmp = new byte[14 + size];
                    bmp[0] = (byte)'B'; bmp[1] = (byte)'M';
                    BitConverter.GetBytes(14 + size).CopyTo(bmp, 2);
                    BitConverter.GetBytes(14 + hdr + palette).CopyTo(bmp, 10);
                    Buffer.BlockCopy(dib, 0, bmp, 14, size);
                    return bmp;
                }
                finally { GlobalUnlock(h); }
            }
            finally { CloseClipboard(); }
        }
    }
}
