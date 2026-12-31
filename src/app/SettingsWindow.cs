// The Settings window: shared MCP servers, safety limits, Claude / GPT CLI options, paths and updates.
using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;

namespace AIHub
{
    public class SettingsWindow : Window
    {
        public Settings Result;
        readonly ListBox servers = new ListBox();
        readonly Dictionary<ServerConfig, TextBlock> serverLabels = new Dictionary<ServerConfig, TextBlock>();
        readonly TextBox sName = new TextBox(), sCommand = new TextBox(), sArgs = new TextBox(), sUrl = new TextBox(), sEnv = new TextBox();
        readonly ComboBox sType = new ComboBox();
        readonly CheckBox sSingle = new CheckBox(), sEnabled = new CheckBox(), cUpdates = new CheckBox();
        readonly StackPanel serverForm = new StackPanel();
        readonly TextBox nConc = new TextBox(), nDepth = new TextBox(), nAgents = new TextBox(), nPair = new TextBox();
        readonly CheckBox cPairTotal = new CheckBox();
        readonly TextBox nCompClaude = new TextBox(), nCompGpt = new TextBox(), nToolOut = new TextBox();
        readonly ComboBox cPerm = new ComboBox(), cSandbox = new ComboBox();
        readonly TextBox tRoot = new TextBox(), tClaude = new TextBox(), tCodex = new TextBox(), tClaudeModel = new TextBox(), tCodexModel = new TextBox(), tClaudeExtra = new TextBox(), tCodexExtra = new TextBox();
        bool loading;

        public SettingsWindow(Settings s)
        {
            Result = s;
            Title = "Settings";
            Width = 980; Height = 760; MinWidth = 820; MinHeight = 600;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            Icon = V.AppIcon();
            V.DarkChrome(this, 0x140F0E);

            var root = new DockPanel();
            var footer = new DockPanel { Margin = new Thickness(28, 12, 28, 18) };
            var save = V.Btn("Save", "primary"); save.MinWidth = 96;
            var cancel = V.Btn("Cancel", "outline"); cancel.Margin = new Thickness(0, 0, 10, 0); cancel.MinWidth = 90;
            DockPanel.SetDock(save, Dock.Right); DockPanel.SetDock(cancel, Dock.Right);
            footer.Children.Add(save); footer.Children.Add(cancel);
            var where = V.T("Saved to " + Settings.FilePath, 11, "FaintBrush"); where.VerticalAlignment = VerticalAlignment.Center;
            footer.Children.Add(where);
            DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);

            var page = new StackPanel { Margin = new Thickness(28, 22, 28, 8), MaxWidth = 900 };
            page.Children.Add(new TextBlock { Text = "Settings", FontFamily = V.F("DisplayFont"), FontSize = 24, FontWeight = FontWeight.SemiBold });
            page.Children.Add(Sub("AI Hub drives the claude and codex CLIs you are already logged in to. No API keys are used or stored."));

            // ---- MCP servers
            page.Children.Add(Section("Shared MCP servers", "The hub keeps one connection to each server and forwards every agent's tool calls to it, so all Claude and GPT agents share the same tools. Turn on \"single writer\" for servers that must only see one call at a time (Roblox Studio, Blender...)."));
            var srv = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            srv.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
            srv.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
            srv.ColumnDefinitions.Add(new ColumnDefinition());
            var left = new DockPanel { VerticalAlignment = VerticalAlignment.Top };
            var lb = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
            var add = V.Btn("Add server", "outline", "plus"); var del = V.Btn("Remove", "ghost", "trash"); del.Margin = new Thickness(6, 0, 0, 0);
            lb.Children.Add(add); lb.Children.Add(del);
            DockPanel.SetDock(lb, Dock.Bottom); left.Children.Add(lb);
            servers.Height = 300;
            servers.ItemTemplate = new FuncDataTemplate<ServerConfig>((sv, ns) =>
            {
                var t = new TextBlock { Text = sv == null ? "" : sv.ToString(), TextTrimming = TextTrimming.CharacterEllipsis };
                if (sv != null) serverLabels[sv] = t;
                return t;
            }, false);
            left.Children.Add(new Border { Background = V.B("CardBrush"), CornerRadius = new CornerRadius(10), Padding = new Thickness(4), Child = servers, BorderBrush = V.B("LineBrush"), BorderThickness = new Thickness(1) });
            srv.Children.Add(left);
            sType.ItemsSource = new[] { "stdio", "http" };
            sType.HorizontalAlignment = HorizontalAlignment.Stretch; cPerm.HorizontalAlignment = HorizontalAlignment.Stretch; cSandbox.HorizontalAlignment = HorizontalAlignment.Stretch;
            sArgs.AcceptsReturn = true; sArgs.Height = 70; sArgs.TextWrapping = TextWrapping.NoWrap;
            sEnv.AcceptsReturn = true; sEnv.Height = 54;
            sSingle.Content = "Single writer (one call at a time from all agents)";
            sEnabled.Content = "Enabled";
            serverForm.Children.Add(Field("Name", sName, null));
            serverForm.Children.Add(Field("Type", sType, "stdio = the hub starts a program; http = connect to a URL"));
            serverForm.Children.Add(Field("Command", sCommand, "Program to start, e.g. node, npx, uvx, or a full path to a program or .js file"));
            serverForm.Children.Add(Field("Arguments", sArgs, "One argument per line"));
            serverForm.Children.Add(Field("URL", sUrl, "For http servers, e.g. http://127.0.0.1:3000/mcp"));
            serverForm.Children.Add(Field("Environment", sEnv, "KEY=VALUE per line (for http servers: header:Authorization=...)"));
            var toggles = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
            sEnabled.Margin = new Thickness(0, 0, 24, 0);
            toggles.Children.Add(sEnabled); toggles.Children.Add(sSingle);
            serverForm.Children.Add(toggles);
            Grid.SetColumn(serverForm, 2); srv.Children.Add(serverForm);
            page.Children.Add(srv);

            // ---- limits
            page.Children.Add(Section("Agents and safety limits", "Limits stop runaway spawning and endless back-and-forth between AIs."));
            var lim = Grid4();
            Put(lim, 0, "Max agents running at once", nConc, "Max spawn depth (helpers of helpers)", nDepth);
            Put(lim, 1, "Max agents per chat (per session)", nAgents, "Max messages between two agents (per prompt)", nPair);
            page.Children.Add(lim);
            cPairTotal.Content = "Count messages between two agents over the whole session instead of per prompt"; cPairTotal.Margin = new Thickness(0, 0, 0, 8);
            ToolTip.SetTip(cPairTotal, "Off: the count starts again each time you send a message. On: it adds up until AI Hub restarts.");
            page.Children.Add(cPairTotal);
            var tok = new Grid { ColumnDefinitions = new ColumnDefinitions("*,16,*"), Margin = new Thickness(0, 4, 0, 0) };
            Put(tok, 0, "Claude: compact its memory at (k tokens)", nCompClaude, "GPT: compact its memory at (k tokens)", nCompGpt);
            page.Children.Add(tok);
            var tok2 = new Grid { ColumnDefinitions = new ColumnDefinitions("*,16,*") };
            tok2.Children.Add(Field("Longest command output an agent keeps (characters)", nToolOut, null));
            page.Children.Add(tok2);
            var tokHint = V.Wrap("Every step of an agent sends its whole conversation again, so a smaller memory and shorter outputs cost fewer tokens. Leave empty to use the CLI's own default.", 11.5, "FaintBrush");
            tokHint.Margin = new Thickness(0, 0, 0, 8); page.Children.Add(tokHint);

            // ---- CLIs
            page.Children.Add(Section("Claude and GPT", "Permissions decide what agents may do on your computer without asking."));
            cPerm.ItemsSource = new[] { "dontAsk", "acceptEdits", "auto", "bypassPermissions" };
            cSandbox.ItemsSource = new[] { "read-only", "workspace-write", "danger-full-access" };
            var cli = Grid4();
            Put(cli, 0, "Claude permission mode", cPerm, "GPT (Codex) sandbox", cSandbox);
            Put(cli, 1, "Claude model (empty = default)", tClaudeModel, "GPT model (empty = default)", tCodexModel);
            Put(cli, 2, "Extra claude arguments", tClaudeExtra, "Extra codex arguments", tCodexExtra);
            page.Children.Add(cli);
            page.Children.Add(Field("Folder for new projects", tRoot, null));
            page.Children.Add(Field("claude executable", tClaude, null));
            page.Children.Add(Field(Util.IsWindows ? "codex executable (codex.js, .cmd or .exe)" : "codex executable", tCodex, null));

            // ---- updates
            page.Children.Add(Section("Updates", "AI Hub pulls new versions from its git remote (" + System.IO.Path.GetFileName(Updater.Script) + " in " + Updater.Root + ")."));
            cUpdates.Content = "Check for updates when AI Hub starts"; cUpdates.Margin = new Thickness(0, 0, 0, 8);
            page.Children.Add(cUpdates);

            root.Children.Add(new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            Content = root;

            // ---- data
            foreach (var sv in Result.servers) servers.Items.Add(sv);
            nConc.Text = s.maxConcurrent.ToString(); nDepth.Text = s.maxDepth.ToString(); nAgents.Text = s.maxAgents.ToString(); nPair.Text = s.maxMessagesPerPair.ToString();
            cPerm.SelectedItem = s.claudePermissionMode; if (cPerm.SelectedIndex < 0) cPerm.SelectedIndex = 2;
            cSandbox.SelectedItem = s.codexSandbox; if (cSandbox.SelectedIndex < 0) cSandbox.SelectedIndex = 1;
            tRoot.Text = s.workDir; tClaude.Text = s.claudePath; tCodex.Text = s.codexPath; tClaudeModel.Text = s.claudeModel; tCodexModel.Text = s.codexModel;
            tClaudeExtra.Text = s.claudeExtraArgs; tCodexExtra.Text = s.codexExtraArgs;
            cUpdates.IsChecked = !s.skipUpdateCheck;
            cPairTotal.IsChecked = s.pairLimitTotal;
            nCompClaude.Text = s.claudeCompactAt > 0 ? (s.claudeCompactAt / 1000).ToString() : ""; nCompGpt.Text = s.codexCompactAt > 0 ? (s.codexCompactAt / 1000).ToString() : ""; nToolOut.Text = s.toolOutputChars > 0 ? s.toolOutputChars.ToString() : "";

            servers.SelectionChanged += (o, e) => LoadServer();
            foreach (var t in new[] { sName, sCommand, sArgs, sUrl, sEnv }) t.TextChanged += (o, e) => SaveServer();
            sType.SelectionChanged += (o, e) => SaveServer();
            sSingle.IsCheckedChanged += (o, e) => SaveServer(); sEnabled.IsCheckedChanged += (o, e) => SaveServer();
            add.Click += (o, e) =>
            {
                var sv = new ServerConfig { name = "server" + (servers.Items.Count + 1), command = "node" };
                Result.servers.Add(sv); servers.Items.Add(sv); servers.SelectedItem = sv; sName.Focus(); sName.SelectAll();
            };
            del.Click += (o, e) => { var sv = servers.SelectedItem as ServerConfig; if (sv == null) return; Result.servers.Remove(sv); servers.Items.Remove(sv); LoadServer(); };
            cancel.Click += (o, e) => Close(false);
            save.Click += async (o, e) =>
            {
                var names = Result.servers.Select(x => (x.name ?? "").Trim().ToLowerInvariant()).ToList();
                if (names.Any(n => n.Length == 0) || names.Distinct().Count() != names.Count) { await Dialogs.Info(this, "Every MCP server needs a unique name.", "Settings"); return; }
                int a, b, c, d;
                if (!int.TryParse(nConc.Text, out a) || !int.TryParse(nDepth.Text, out b) || !int.TryParse(nAgents.Text, out c) || !int.TryParse(nPair.Text, out d)) { await Dialogs.Info(this, "Limits must be whole numbers.", "Settings"); return; }
                Result.maxConcurrent = a; Result.maxDepth = b; Result.maxAgents = c; Result.maxMessagesPerPair = d;
                Result.claudePermissionMode = (string)cPerm.SelectedItem; Result.codexSandbox = (string)cSandbox.SelectedItem;
                Result.workDir = Tx(tRoot); Result.claudePath = Tx(tClaude); Result.codexPath = Tx(tCodex);
                Result.claudeModel = Tx(tClaudeModel); Result.codexModel = Tx(tCodexModel);
                Result.claudeExtraArgs = Tx(tClaudeExtra); Result.codexExtraArgs = Tx(tCodexExtra);
                Result.skipUpdateCheck = cUpdates.IsChecked != true;
                Result.pairLimitTotal = cPairTotal.IsChecked == true;
                Func<string, int, int, int> num = (t, mul, min) => { int v; return int.TryParse((t ?? "").Trim(), out v) && v > 0 ? Math.Max(min, v * mul) : -1; };
                Result.claudeCompactAt = num(nCompClaude.Text, 1000, 40000); Result.codexCompactAt = num(nCompGpt.Text, 1000, 40000); Result.toolOutputChars = num(nToolOut.Text, 1, 2000);
                Result.Fill();
                Close(true);
            };
            if (servers.Items.Count > 0) servers.SelectedIndex = 0; else LoadServer();
        }

        static string Tx(TextBox t) { return (t.Text ?? "").Trim(); }

        static TextBlock Sub(string t) { var x = V.Wrap(t, 12.5, "SubBrush"); x.Margin = new Thickness(0, 4, 0, 0); return x; }

        static Control Section(string title, string sub)
        {
            var sp = new StackPanel { Margin = new Thickness(0, 28, 0, 0) };
            sp.Children.Add(new Border { Height = 1, Background = V.B("LineBrush"), Margin = new Thickness(0, 0, 0, 20) });
            sp.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeight.SemiBold, FontFamily = V.F("DisplayFont") });
            if (sub != null) sp.Children.Add(Sub(sub));
            return sp;
        }

        static Control Field(string label, Control c, string hint)
        {
            var sp = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
            sp.Children.Add(new TextBlock { Text = label, FontSize = 12, Foreground = V.B("SubBrush"), Margin = new Thickness(0, 0, 0, 5) });
            sp.Children.Add(c);
            if (hint != null) { var h = V.T(hint, 11, "FaintBrush"); h.Margin = new Thickness(0, 4, 0, 0); sp.Children.Add(h); }
            return sp;
        }

        static Grid Grid4()
        {
            var g = new Grid { Margin = new Thickness(0, 4, 0, 0) };
            g.ColumnDefinitions.Add(new ColumnDefinition()); g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) }); g.ColumnDefinitions.Add(new ColumnDefinition());
            return g;
        }

        static void Put(Grid g, int row, string l1, Control c1, string l2, Control c2)
        {
            while (g.RowDefinitions.Count <= row) g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var a = Field(l1, c1, null); Grid.SetRow(a, row); g.Children.Add(a);
            var b = Field(l2, c2, null); Grid.SetRow(b, row); Grid.SetColumn(b, 2); g.Children.Add(b);
        }

        void LoadServer()
        {
            loading = true;
            var sv = servers.SelectedItem as ServerConfig;
            serverForm.IsEnabled = sv != null; serverForm.Opacity = sv != null ? 1 : 0.45;
            sName.Text = sv != null ? sv.name : ""; sType.SelectedItem = sv != null ? sv.type : "stdio";
            sCommand.Text = sv != null ? sv.command : ""; sArgs.Text = sv != null ? string.Join("\n", sv.args) : "";
            sUrl.Text = sv != null ? sv.url : ""; sEnv.Text = sv != null ? string.Join("\n", sv.env.Select(kv => kv.Key + "=" + kv.Value)) : "";
            sSingle.IsChecked = sv != null && sv.singleWriter; sEnabled.IsChecked = sv == null || sv.enabled;
            loading = false;
        }

        void SaveServer()
        {
            if (loading) return;
            var sv = servers.SelectedItem as ServerConfig; if (sv == null) return;
            sv.name = Tx(sName); sv.type = (string)sType.SelectedItem ?? "stdio"; sv.command = Tx(sCommand);
            sv.args = (sArgs.Text ?? "").Split(new[] { "\r\n", "\n" }, StringSplitOptions.None).Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
            sv.url = Tx(sUrl);
            sv.env = new Dictionary<string, string>();
            foreach (var line in (sEnv.Text ?? "").Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries))
            { int i = line.IndexOf('='); if (i > 0) sv.env[line.Substring(0, i).Trim()] = line.Substring(i + 1).Trim(); }
            sv.singleWriter = sSingle.IsChecked == true; sv.enabled = sEnabled.IsChecked == true;
            TextBlock lbl; if (serverLabels.TryGetValue(sv, out lbl)) lbl.Text = sv.ToString();
        }
    }
}
