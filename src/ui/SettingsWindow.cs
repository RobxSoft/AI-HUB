using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace AIHub
{
    public class SettingsWindow : Window
    {
        public Settings Result;
        readonly ListBox servers = new ListBox();
        readonly TextBox sName = new TextBox(), sCommand = new TextBox(), sArgs = new TextBox(), sUrl = new TextBox(), sEnv = new TextBox();
        readonly ComboBox sType = new ComboBox();
        readonly CheckBox sSingle = new CheckBox(), sEnabled = new CheckBox(), cUpdates = new CheckBox();
        readonly StackPanel serverForm = new StackPanel();
        readonly TextBox nConc = new TextBox(), nDepth = new TextBox(), nAgents = new TextBox(), nPair = new TextBox();
        readonly ComboBox cPerm = new ComboBox(), cSandbox = new ComboBox();
        readonly TextBox tRoot = new TextBox(), tClaude = new TextBox(), tCodex = new TextBox(), tClaudeModel = new TextBox(), tCodexModel = new TextBox(), tClaudeExtra = new TextBox(), tCodexExtra = new TextBox();
        bool loading;

        public SettingsWindow(Settings s)
        {
            Result = s;
            Title = "Settings";
            Width = 980; Height = 760; MinWidth = 820; MinHeight = 600;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = V.B("BgBrush"); Foreground = V.B("TextBrush"); FontFamily = V.F("UiFont"); FontSize = 13;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            V.DarkChrome(this, 0x140F0E);
            ShowInTaskbar = false;

            var root = new DockPanel();
            var footer = new DockPanel { Margin = new Thickness(28, 12, 28, 18) };
            var save = V.Btn("Save", "PrimaryButton"); save.MinWidth = 96;
            var cancel = V.Btn("Cancel", "OutlineButton"); cancel.Margin = new Thickness(0, 0, 10, 0); cancel.MinWidth = 90;
            DockPanel.SetDock(save, Dock.Right); DockPanel.SetDock(cancel, Dock.Right);
            footer.Children.Add(save); footer.Children.Add(cancel);
            var where = V.T("Saved to " + Settings.FilePath, 11, "FaintBrush"); where.VerticalAlignment = VerticalAlignment.Center;
            footer.Children.Add(where);
            DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);

            var page = new StackPanel { Margin = new Thickness(28, 22, 28, 8), MaxWidth = 900 };
            page.Children.Add(new TextBlock { Text = "Settings", FontFamily = V.F("DisplayFont"), FontSize = 24, FontWeight = FontWeights.SemiBold });
            page.Children.Add(Sub("AI Hub drives the claude and codex CLIs you are already logged in to. No API keys are used or stored."));

            // ---- MCP servers
            page.Children.Add(Section("Shared MCP servers", "The hub keeps one connection to each server and forwards every agent's tool calls to it, so all Claude and GPT agents share the same tools. Turn on \"single writer\" for servers that must only see one call at a time (Roblox Studio, Blender...)."));
            var srv = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            srv.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
            srv.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
            srv.ColumnDefinitions.Add(new ColumnDefinition());
            var left = new DockPanel();
            var lb = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
            var add = V.Btn("Add server", "OutlineButton", "\uE710"); var del = V.Btn("Remove", "GhostButton", "\uE74D"); del.Margin = new Thickness(6, 0, 0, 0);
            lb.Children.Add(add); lb.Children.Add(del);
            DockPanel.SetDock(lb, Dock.Bottom); left.Children.Add(lb);
            servers.MinHeight = 200;
            left.Children.Add(new Border { Background = V.B("CardBrush"), CornerRadius = new CornerRadius(10), Padding = new Thickness(4), Child = servers, BorderBrush = V.B("LineBrush"), BorderThickness = new Thickness(1) });
            srv.Children.Add(left);
            sType.Items.Add("stdio"); sType.Items.Add("http");
            sArgs.AcceptsReturn = true; sArgs.Height = 70; sArgs.TextWrapping = TextWrapping.NoWrap; sArgs.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            sEnv.AcceptsReturn = true; sEnv.Height = 54; sEnv.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            sSingle.Content = "Single writer (one call at a time from all agents)";
            sEnabled.Content = "Enabled";
            serverForm.Children.Add(Field("Name", sName, null));
            serverForm.Children.Add(Field("Type", sType, "stdio = the hub starts a program; http = connect to a URL"));
            serverForm.Children.Add(Field("Command", sCommand, "Program to start, e.g. node, npx, uvx, or a full path to an .exe/.cmd/.js"));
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
            Put(lim, 1, "Max agents per chat (per session)", nAgents, "Max messages between two agents", nPair);
            page.Children.Add(lim);

            // ---- CLIs
            page.Children.Add(Section("Claude and GPT", "Permissions decide what agents may do on your PC without asking."));
            foreach (var x in new[] { "dontAsk", "acceptEdits", "auto", "bypassPermissions" }) cPerm.Items.Add(x);
            foreach (var x in new[] { "read-only", "workspace-write", "danger-full-access" }) cSandbox.Items.Add(x);
            var cli = Grid4();
            Put(cli, 0, "Claude permission mode", cPerm, "GPT (Codex) sandbox", cSandbox);
            Put(cli, 1, "Claude model (empty = default)", tClaudeModel, "GPT model (empty = default)", tCodexModel);
            Put(cli, 2, "Extra claude arguments", tClaudeExtra, "Extra codex arguments", tCodexExtra);
            page.Children.Add(cli);
            page.Children.Add(Field("Folder for new projects", tRoot, null));
            page.Children.Add(Field("claude executable", tClaude, null));
            page.Children.Add(Field("codex executable (codex.js, .cmd or .exe)", tCodex, null));

            // ---- updates
            page.Children.Add(Section("Updates", "AI Hub pulls new versions from its git remote (update.ps1 in " + Updater.Root + ")."));
            cUpdates.Content = "Check for updates when AI Hub starts"; cUpdates.Margin = new Thickness(0, 0, 0, 8); cUpdates.Foreground = V.B("TextBrush");
            page.Children.Add(cUpdates);

            root.Children.Add(new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            Content = root;

            // ---- data
            foreach (var sv in Result.servers) servers.Items.Add(sv);
            nConc.Text = s.maxConcurrent.ToString(); nDepth.Text = s.maxDepth.ToString(); nAgents.Text = s.maxAgents.ToString(); nPair.Text = s.maxMessagesPerPair.ToString();
            cPerm.SelectedItem = s.claudePermissionMode; if (cPerm.SelectedIndex < 0) cPerm.SelectedIndex = 1;
            cSandbox.SelectedItem = s.codexSandbox; if (cSandbox.SelectedIndex < 0) cSandbox.SelectedIndex = 1;
            tRoot.Text = s.workDir; tClaude.Text = s.claudePath; tCodex.Text = s.codexPath; tClaudeModel.Text = s.claudeModel; tCodexModel.Text = s.codexModel;
            tClaudeExtra.Text = s.claudeExtraArgs; tCodexExtra.Text = s.codexExtraArgs;
            cUpdates.IsChecked = !s.skipUpdateCheck;

            servers.SelectionChanged += (o, e) => LoadServer();
            foreach (var t in new[] { sName, sCommand, sArgs, sUrl, sEnv }) t.TextChanged += (o, e) => SaveServer();
            sType.SelectionChanged += (o, e) => SaveServer();
            sSingle.Click += (o, e) => SaveServer(); sEnabled.Click += (o, e) => SaveServer();
            add.Click += (o, e) =>
            {
                var sv = new ServerConfig { name = "server" + (servers.Items.Count + 1), command = "node" };
                Result.servers.Add(sv); servers.Items.Add(sv); servers.SelectedItem = sv; sName.Focus(); sName.SelectAll();
            };
            del.Click += (o, e) => { var sv = servers.SelectedItem as ServerConfig; if (sv == null) return; Result.servers.Remove(sv); servers.Items.Remove(sv); LoadServer(); };
            cancel.Click += (o, e) => { DialogResult = false; };
            save.Click += (o, e) =>
            {
                var names = Result.servers.Select(x => (x.name ?? "").Trim().ToLowerInvariant()).ToList();
                if (names.Any(n => n.Length == 0) || names.Distinct().Count() != names.Count) { MessageBox.Show(this, "Every MCP server needs a unique name.", "Settings"); return; }
                int a, b, c, d;
                if (!int.TryParse(nConc.Text, out a) || !int.TryParse(nDepth.Text, out b) || !int.TryParse(nAgents.Text, out c) || !int.TryParse(nPair.Text, out d)) { MessageBox.Show(this, "Limits must be whole numbers.", "Settings"); return; }
                Result.maxConcurrent = a; Result.maxDepth = b; Result.maxAgents = c; Result.maxMessagesPerPair = d;
                Result.claudePermissionMode = (string)cPerm.SelectedItem; Result.codexSandbox = (string)cSandbox.SelectedItem;
                Result.workDir = tRoot.Text.Trim(); Result.claudePath = tClaude.Text.Trim(); Result.codexPath = tCodex.Text.Trim();
                Result.claudeModel = tClaudeModel.Text.Trim(); Result.codexModel = tCodexModel.Text.Trim();
                Result.claudeExtraArgs = tClaudeExtra.Text.Trim(); Result.codexExtraArgs = tCodexExtra.Text.Trim();
                Result.skipUpdateCheck = cUpdates.IsChecked != true;
                Result.Fill();
                DialogResult = true;
            };
            if (servers.Items.Count > 0) servers.SelectedIndex = 0; else LoadServer();
        }

        static TextBlock Sub(string t) { var x = V.Wrap(t, 12.5, "SubBrush"); x.Margin = new Thickness(0, 4, 0, 0); return x; }

        static FrameworkElement Section(string title, string sub)
        {
            var sp = new StackPanel { Margin = new Thickness(0, 28, 0, 0) };
            sp.Children.Add(new Border { Height = 1, Background = V.B("LineBrush"), Margin = new Thickness(0, 0, 0, 20) });
            sp.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold, FontFamily = V.F("DisplayFont") });
            if (sub != null) sp.Children.Add(Sub(sub));
            return sp;
        }

        static FrameworkElement Field(string label, Control c, string hint)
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
            sCommand.Text = sv != null ? sv.command : ""; sArgs.Text = sv != null ? string.Join("\r\n", sv.args) : "";
            sUrl.Text = sv != null ? sv.url : ""; sEnv.Text = sv != null ? string.Join("\r\n", sv.env.Select(kv => kv.Key + "=" + kv.Value)) : "";
            sSingle.IsChecked = sv != null && sv.singleWriter; sEnabled.IsChecked = sv == null || sv.enabled;
            loading = false;
        }

        void SaveServer()
        {
            if (loading) return;
            var sv = servers.SelectedItem as ServerConfig; if (sv == null) return;
            sv.name = sName.Text.Trim(); sv.type = (string)sType.SelectedItem ?? "stdio"; sv.command = sCommand.Text.Trim();
            sv.args = sArgs.Text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None).Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
            sv.url = sUrl.Text.Trim();
            sv.env = new Dictionary<string, string>();
            foreach (var line in sEnv.Text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries))
            { int i = line.IndexOf('='); if (i > 0) sv.env[line.Substring(0, i).Trim()] = line.Substring(i + 1).Trim(); }
            sv.singleWriter = sSingle.IsChecked == true; sv.enabled = sEnabled.IsChecked == true;
            servers.Items.Refresh();
        }
    }

    public static class Dialogs
    {
        static Window Shell(Window owner, string title, double h)
        {
            var w = new Window
            {
                Title = title, Width = 460, Height = h, Owner = owner, WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize,
                Background = V.B("SurfaceBrush"), Foreground = V.B("TextBrush"), FontFamily = V.F("UiFont"), FontSize = 13, ShowInTaskbar = false
            };
            TextOptions.SetTextFormattingMode(w, TextFormattingMode.Display);
            V.DarkChrome(w, 0x1F1916);
            return w;
        }

        static StackPanel Buttons(Window w, Func<bool> ok)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
            var c = V.Btn("Cancel", "OutlineButton"); c.Margin = new Thickness(0, 0, 8, 0); c.Click += (s, e) => w.DialogResult = false;
            var o = V.Btn("OK", "PrimaryButton"); o.MinWidth = 80; o.IsDefault = true; o.Click += (s, e) => { if (ok()) w.DialogResult = true; };
            sp.Children.Add(c); sp.Children.Add(o);
            return sp;
        }

        public static string Ask(Window owner, string title, string label, string value)
        {
            var w = Shell(owner, title, 210);
            var sp = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
            sp.Children.Add(new TextBlock { Text = label, Foreground = V.B("SubBrush"), FontSize = 12, Margin = new Thickness(0, 0, 0, 6) });
            var tb = new TextBox { Text = value ?? "" };
            sp.Children.Add(tb);
            sp.Children.Add(Buttons(w, () => tb.Text.Trim().Length > 0));
            w.Content = sp;
            w.Loaded += (s, e) => { tb.Focus(); tb.SelectAll(); };
            return w.ShowDialog() == true ? tb.Text.Trim() : null;
        }

        public static Tuple<string, string> NewProject(Window owner, string root)
        {
            var w = Shell(owner, "New project", 300);
            var sp = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
            sp.Children.Add(new TextBlock { Text = "Project name", Foreground = V.B("SubBrush"), FontSize = 12, Margin = new Thickness(0, 0, 0, 6) });
            var name = new TextBox();
            sp.Children.Add(name);
            sp.Children.Add(new TextBlock { Text = "Folder (agents work and save results here)", Foreground = V.B("SubBrush"), FontSize = 12, Margin = new Thickness(0, 14, 0, 6) });
            var row = new DockPanel();
            var browse = V.Btn("Browse", "OutlineButton"); browse.Margin = new Thickness(8, 0, 0, 0);
            DockPanel.SetDock(browse, Dock.Right); row.Children.Add(browse);
            var folder = new TextBox(); row.Children.Add(folder);
            sp.Children.Add(row);
            bool touched = false;
            folder.TextChanged += (s, e) => { if (folder.IsKeyboardFocused) touched = true; };
            name.TextChanged += (s, e) =>
            {
                if (touched) return;
                var slug = new string(name.Text.Trim().ToLowerInvariant().Select(ch => char.IsLetterOrDigit(ch) ? ch : '-').ToArray()).Trim('-');
                folder.Text = System.IO.Path.Combine(root, slug.Length > 0 ? slug : "project");
            };
            browse.Click += (s, e) =>
            {
                using (var d = new System.Windows.Forms.FolderBrowserDialog { Description = "Project folder", ShowNewFolderButton = true })
                    if (d.ShowDialog() == System.Windows.Forms.DialogResult.OK) { folder.Text = d.SelectedPath; touched = true; }
            };
            sp.Children.Add(Buttons(w, () => name.Text.Trim().Length > 0 && folder.Text.Trim().Length > 0));
            w.Content = sp;
            w.Loaded += (s, e) => name.Focus();
            return w.ShowDialog() == true ? Tuple.Create(name.Text.Trim(), folder.Text.Trim()) : null;
        }
    }
}
