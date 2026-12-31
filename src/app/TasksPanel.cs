// The window side of the chat task lists (Tasks tab of the right panel) and of the plan usage bar (status bar).
using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace AIHub
{
    public partial class MainWindow
    {
        readonly RadioButton tabTasks = new RadioButton();
        readonly Grid tasksPane = new Grid();
        readonly StackPanel tasksList = new StackPanel();
        readonly TextBox taskBox = new TextBox();
        readonly TextBlock taskHint = new TextBlock();
        readonly StackPanel usageBar = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) };
        int subParent;            // "Add sub task" picked on this task (0 = a new task for the chat)
        bool tasksQueued;

        void WireTasks()
        {
            Todos.Changed += chat => Dispatcher.UIThread.Post(() =>
            {
                if (chat != chatId || tasksQueued) return;
                tasksQueued = true;   // a burst of updates from an agent redraws once
                DispatcherTimer.RunOnce(() => { tasksQueued = false; RefreshTasks(); }, TimeSpan.FromMilliseconds(120));
            });
            Usage.Changed += () => Dispatcher.UIThread.Post(UpdateUsage);
            bool tokQueued = false;   // token counts arrive at the end of each run: redraw the agent list at most once a second
            Tokens.Changed += () => Dispatcher.UIThread.Post(() =>
            {
                if (tokQueued) return; tokQueued = true;
                DispatcherTimer.RunOnce(() => { tokQueued = false; if (tabAgent.IsChecked == true) ShowAgentHeader(); }, TimeSpan.FromSeconds(1));
            });
            var minute = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };   // "resets in" texts
            minute.Tick += (s, e) => UpdateUsage();
            minute.Start();
            UpdateUsage();
        }

        // =================================================================== Tasks tab
        void BuildTasksPane()
        {
            tasksPane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            tasksPane.RowDefinitions.Add(new RowDefinition());
            var top = new StackPanel { Margin = new Thickness(16, 0, 16, 10) };
            var head = new DockPanel();
            var clear = V.Btn("Clear finished", "ghost");
            ToolTip.SetTip(clear, "Remove the finished top-level tasks and their sub tasks");
            clear.Click += (s, e) => { if (chatId != null) Todos.ClearFinished(chatId); };
            DockPanel.SetDock(clear, Dock.Right); head.Children.Add(clear);
            head.Children.Add(new TextBlock { Text = "Tasks of this chat", FontSize = 14, FontWeight = FontWeight.SemiBold, Foreground = V.B("TextBrush"), VerticalAlignment = VerticalAlignment.Center });
            top.Children.Add(head);
            var add = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
            var addBtn = V.Btn("Add", "primary");
            addBtn.Margin = new Thickness(8, 0, 0, 0);
            DockPanel.SetDock(addBtn, Dock.Right); add.Children.Add(addBtn);
            taskBox.Watermark = "Give this chat a task…"; taskBox.AcceptsReturn = false;
            AutomationProperties.SetName(taskBox, "New task");
            add.Children.Add(taskBox);
            top.Children.Add(add);
            taskHint.FontSize = 11.5; taskHint.Foreground = V.B("FaintBrush"); taskHint.TextWrapping = TextWrapping.Wrap; taskHint.Margin = new Thickness(0, 6, 0, 0);
            taskHint.Cursor = V.Hand;
            taskHint.Tapped += (s, e) => { if (subParent != 0) { subParent = 0; UpdateTaskHint(); } };
            top.Children.Add(taskHint);
            tasksPane.Children.Add(top);
            Action addTask = () =>
            {
                var text = (taskBox.Text ?? "").Trim();
                if (text.Length == 0 || chatId == null) return;
                string err;
                if (subParent != 0) Todos.Add(chatId, text, subParent, null, "", "user", out err);
                else hub.GiveTask(chatId, text, out err);
                if (err != null) { Info(err); return; }
                taskBox.Text = "";
            };
            addBtn.Click += (s, e) => addTask();
            taskBox.KeyDown += (s, e) => { if (e.Key == Key.Enter) { e.Handled = true; addTask(); } else if (e.Key == Key.Escape && subParent != 0) { subParent = 0; UpdateTaskHint(); } };
            var scroll = new ScrollViewer { Content = tasksList, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            tasksList.Margin = new Thickness(10, 6, 12, 16);
            var frame = new Border { Background = V.B("BgBrush"), BorderBrush = V.B("LineBrush"), BorderThickness = new Thickness(0, 1, 0, 0), Child = scroll };
            Grid.SetRow(frame, 1); tasksPane.Children.Add(frame);
        }

        void UpdateTaskHint()
        {
            if (chatId == null) { taskHint.Text = ""; return; }
            if (subParent != 0)
            {
                var p = Todos.Of(chatId).FirstOrDefault(x => x.id == subParent);
                if (p == null) { subParent = 0; UpdateTaskHint(); return; }
                taskHint.Text = "Adds a sub task of #" + p.id + " " + p.title + "   ·   click here or Esc for a new task instead";
                return;
            }
            var main = hub.MainAgentOf(chatId);
            taskHint.Text = main != null ? "Enter sends it to " + main.Name + " (the chat's main agent), which breaks it into sub tasks and reports progress here."
                                         : "No agent in this chat yet: the task waits here until you start one.";
        }

        void RefreshTasks()
        {
            var open = chatId == null ? 0 : Todos.OpenCount(chatId);
            tabTasks.Content = open > 0 ? "Tasks  " + open : "Tasks";
            if (tabTasks.IsChecked != true) return;
            UpdateTaskHint();
            tasksList.Children.Clear();
            var l = Todos.Of(chatId);
            if (l.Count == 0)
            {
                var none = V.Wrap("No tasks yet. Each task you give this chat (a message to its agent, or the box above) lands here; the agents split it into sub tasks and mark their progress live.", 12.5, "FaintBrush");
                none.Margin = new Thickness(6, 8, 6, 0);
                tasksList.Children.Add(none);
                return;
            }
            foreach (var kv in Todos.Tree(l)) tasksList.Children.Add(TaskRow(l, kv.Key, kv.Value));
        }

        static string TaskGlyph(string status)
        {
            switch (status) { case "doing": return "◐"; case "done": return "✓"; case "blocked": return "!"; case "skipped": return "–"; default: return "○"; }
        }

        static string TaskBrush(string status)
        {
            switch (status) { case "doing": return "AccentBrush"; case "done": return "GreenBrush"; case "blocked": return "RedBrush"; case "skipped": return "FaintBrush"; default: return "SubBrush"; }
        }

        Control TaskRow(List<TodoItem> l, TodoItem t, int depth)
        {
            var chat = chatId; int id = t.id;
            int pct = Todos.Progress(l, t);
            bool kids = l.Any(x => x.parent == t.id);
            var row = new DockPanel { Margin = new Thickness(6 + depth * 18, depth == 0 ? 10 : 4, 0, 0), Background = Brushes.Transparent };

            var glyph = new Button { Content = TaskGlyph(t.status), Width = 22, Height = 22, Padding = new Thickness(0), FontSize = 13, FontWeight = FontWeight.Bold,
                Foreground = V.B(TaskBrush(t.status)), Background = Brushes.Transparent, BorderThickness = new Thickness(0), Cursor = V.Hand,
                HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, VerticalAlignment = VerticalAlignment.Top };
            ToolTip.SetTip(glyph, t.status + " · click: " + (t.status == "todo" ? "start" : t.status == "doing" ? "mark done" : "reopen"));
            AutomationProperties.SetName(glyph, "Task " + t.id + " status " + t.status);
            glyph.Click += (s, e) => { string err; Todos.Update(chat, id, t.status == "todo" ? "doing" : t.status == "doing" ? "done" : "todo", null, null, null, null, out err); };
            DockPanel.SetDock(glyph, Dock.Left); row.Children.Add(glyph);

            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(8, 3, 0, 0) };
            if (t.owner.Length > 0) right.Children.Add(V.T(t.owner, 11, "FaintBrush"));
            if ((pct > 0 || kids) && t.status != "skipped") { var p = V.T(pct + "%", 11, t.status == "done" ? "GreenBrush" : "SubBrush", true); p.Margin = new Thickness(8, 0, 0, 0); right.Children.Add(p); }
            DockPanel.SetDock(right, Dock.Right); row.Children.Add(right);

            var body = new StackPanel { Margin = new Thickness(4, 2, 0, 0) };
            var title = new TextBlock { Text = "#" + t.id + "  " + t.title, FontSize = depth == 0 ? 13 : 12.5, FontWeight = depth == 0 ? FontWeight.SemiBold : FontWeight.Normal, TextWrapping = TextWrapping.Wrap,
                Foreground = V.B(t.status == "done" || t.status == "skipped" ? "SubBrush" : "TextBrush"), TextDecorations = t.status == "skipped" ? TextDecorations.Strikethrough : null };
            body.Children.Add(title);
            if (t.note.Length > 0 && t.note != t.title)
                body.Children.Add(new TextBlock { Text = t.note.Replace("\n", " "), FontSize = 11.5, Foreground = V.B("FaintBrush"), TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) });
            if ((pct > 0 || kids) && t.status != "done" && t.status != "skipped")
            {
                var track = new Grid { Height = 3, Margin = new Thickness(0, 5, 0, 2), ColumnDefinitions = new ColumnDefinitions { new ColumnDefinition(new GridLength(Math.Max(pct, 0.001), GridUnitType.Star)), new ColumnDefinition(new GridLength(Math.Max(100 - pct, 0.001), GridUnitType.Star)) } };
                track.Children.Add(new Border { Background = V.B("LineBrush"), CornerRadius = new CornerRadius(2), [Grid.ColumnSpanProperty] = 2 });
                track.Children.Add(new Border { Background = V.B(t.status == "blocked" ? "RedBrush" : "AccentBrush"), CornerRadius = new CornerRadius(2) });
                body.Children.Add(track);
            }
            row.Children.Add(body);

            Action<string> set = st => { string err; Todos.Update(chat, id, st, null, null, null, null, out err); };
            row.ContextMenu = V.Menu("Mark to do", (Action)(() => set("todo")), "Mark doing", (Action)(() => set("doing")), "Mark done", (Action)(() => set("done")),
                "Mark blocked", (Action)(() => set("blocked")), "Skip", (Action)(() => set("skipped")),
                "Add a sub task…", (Action)(() => { subParent = id; UpdateTaskHint(); taskBox.Focus(); }),
                "Copy", (Action)(() => V.Copy(t.title + (t.note.Length > 0 && t.note != t.title ? "\n" + t.note : ""))),
                "Remove", (Action)(() => { string err; Todos.Remove(chat, id, out err); }));
            return row;
        }

        // =================================================================== usage bar (status bar, right side)
        void UpdateUsage()
        {
            usageBar.Children.Clear();
            var list = Usage.Snapshot();
            string lastProvider = null;
            foreach (var w in list)
            {
                if (w.provider != lastProvider)
                {
                    var name = V.T(w.provider, 11.5, w.provider == "Claude" ? "ClaudeBrush" : "GptBrush", true);
                    name.Margin = new Thickness(lastProvider == null ? 0 : 16, 0, 6, 0); name.VerticalAlignment = VerticalAlignment.Center;
                    usageBar.Children.Add(name);
                    lastProvider = w.provider;
                }
                int pct = (int)Math.Round(w.used * 100);
                var cell = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4, 0, 4, 0), Background = Brushes.Transparent };
                var lab = V.T(w.Label, 11.5, "FaintBrush"); lab.VerticalAlignment = VerticalAlignment.Center; cell.Children.Add(lab);
                var fill = pct >= 95 ? "RedBrush" : pct >= 80 ? "YellowBrush" : "AccentBrush";
                var bar = new Grid { Width = 54, Height = 5, Margin = new Thickness(6, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center,
                    ColumnDefinitions = new ColumnDefinitions { new ColumnDefinition(new GridLength(Math.Max(pct, 0.001), GridUnitType.Star)), new ColumnDefinition(new GridLength(Math.Max(100 - pct, 0.001), GridUnitType.Star)) } };
                bar.Children.Add(new Border { Background = V.B("LineStrongBrush"), CornerRadius = new CornerRadius(3), [Grid.ColumnSpanProperty] = 2 });
                bar.Children.Add(new Border { Background = V.B(fill), CornerRadius = new CornerRadius(3) });
                cell.Children.Add(bar);
                var p = V.T(pct + "%", 11.5, pct >= 80 ? fill : "SubBrush", pct >= 80); p.VerticalAlignment = VerticalAlignment.Center; cell.Children.Add(p);
                DateTime seen; var ago = DateTime.TryParse(w.seen, null, System.Globalization.DateTimeStyles.RoundtripKind, out seen) ? "read " + V.Ago(seen) : "";
                ToolTip.SetTip(cell, w.provider + " " + (w.key == "five_hour" ? "5-hour" : w.Label) + " limit: " + pct + "% used" + (w.ResetText.Length > 0 ? ", " + w.ResetText : "") + (ago.Length > 0 ? "\n" + ago + " (updates when an agent of this kind runs)" : ""));
                AutomationProperties.SetName(cell, w.provider + " " + w.Label + " usage " + pct + " percent");
                usageBar.Children.Add(cell);
            }
            usageBar.IsVisible = list.Count > 0;
        }
    }
}
