// Small modal dialogs in the app's own style: a message, a yes / no question, a text prompt and the new-project form.
using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Platform.Storage;

namespace AIHub
{
    public static class Dialogs
    {
        static Window Shell(string title, double w = 460)
        {
            var win = new Window
            {
                Title = title, Width = w, SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner,
                CanResize = false, ShowInTaskbar = false, Background = V.B("SurfaceBrush"), Icon = V.AppIcon()
            };
            V.DarkChrome(win, 0x1F1916);
            return win;
        }

        static StackPanel Buttons(Window w, Func<bool> ok, string okText = "OK", string cancelText = "Cancel")
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
            if (cancelText != null)
            {
                var c = V.Btn(cancelText, "outline"); c.Margin = new Thickness(0, 0, 8, 0); c.IsCancel = true; c.Click += (s, e) => w.Close(false);
                sp.Children.Add(c);
            }
            var o = V.Btn(okText, "primary"); o.MinWidth = 80; o.IsDefault = true; o.Click += (s, e) => { if (ok()) w.Close(true); };
            sp.Children.Add(o);
            return sp;
        }

        static async Task<bool> Show(Window owner, Window w)
        {
            owner = owner ?? V.MainWindow;
            if (owner == null || !owner.IsVisible) { var tcs = new TaskCompletionSource<bool>(); bool r = false; w.Closed += (s, e) => tcs.TrySetResult(r); w.Show(); return await tcs.Task; }
            return await w.ShowDialog<bool>(owner);
        }

        public static Task Info(Window owner, string text, string title = "AI Hub")
        {
            var w = Shell(title);
            var sp = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
            sp.Children.Add(V.Wrap(text, 13, "TextBrush"));
            sp.Children.Add(Buttons(w, () => true, "OK", null));
            w.Content = sp;
            return Show(owner, w);
        }

        public static Task<bool> Confirm(Window owner, string text, string title = "AI Hub", string yes = "Yes", string no = "No")
        {
            var w = Shell(title);
            var sp = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
            sp.Children.Add(V.Wrap(text, 13, "TextBrush"));
            sp.Children.Add(Buttons(w, () => true, yes, no));
            w.Content = sp;
            return Show(owner, w);
        }

        /// <summary>A question with several answers: returns the index of the chosen button, or -1 when closed. The last choice is the primary one.</summary>
        public static async Task<int> Choose(Window owner, string text, params string[] choices)
        {
            var w = Shell("AI Hub", 500);
            int picked = -1;
            var sp = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
            sp.Children.Add(V.Wrap(text, 13, "TextBrush"));
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
            for (int i = 0; i < choices.Length; i++)
            {
                int k = i; bool last = i == choices.Length - 1;
                var b = V.Btn(choices[i], last ? "primary" : "outline");
                if (!last) b.Margin = new Thickness(0, 0, 8, 0);
                if (i == 0) b.IsCancel = true;
                if (last) b.IsDefault = true;
                b.Click += (s, e) => { picked = k; w.Close(true); };
                row.Children.Add(b);
            }
            sp.Children.Add(row);
            w.Content = sp;
            await Show(owner, w);
            return picked;
        }

        public static async Task<string> Ask(Window owner, string title, string label, string value)
        {
            var w = Shell(title);
            var sp = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
            sp.Children.Add(new TextBlock { Text = label, Foreground = V.B("SubBrush"), FontSize = 12, Margin = new Thickness(0, 0, 0, 6) });
            var tb = new TextBox { Text = value ?? "" };
            sp.Children.Add(tb);
            sp.Children.Add(Buttons(w, () => (tb.Text ?? "").Trim().Length > 0));
            w.Content = sp;
            w.Opened += (s, e) => { tb.Focus(); tb.SelectAll(); };
            return await Show(owner, w) ? tb.Text.Trim() : null;
        }

        public static async Task<Tuple<string, string>> NewProject(Window owner, string root)
        {
            var w = Shell("New project");
            var sp = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
            sp.Children.Add(new TextBlock { Text = "Project name", Foreground = V.B("SubBrush"), FontSize = 12, Margin = new Thickness(0, 0, 0, 6) });
            var name = new TextBox();
            sp.Children.Add(name);
            sp.Children.Add(new TextBlock { Text = "Folder (agents work and save results here)", Foreground = V.B("SubBrush"), FontSize = 12, Margin = new Thickness(0, 14, 0, 6) });
            var row = new DockPanel();
            var browse = V.Btn("Browse", "outline"); browse.Margin = new Thickness(8, 0, 0, 0);
            DockPanel.SetDock(browse, Dock.Right); row.Children.Add(browse);
            var folder = new TextBox(); row.Children.Add(folder);
            sp.Children.Add(row);
            bool touched = false, auto = false;
            folder.TextChanged += (s, e) => { if (!auto) touched = true; };
            name.TextChanged += (s, e) =>
            {
                if (touched) return;
                var slug = new string((name.Text ?? "").Trim().ToLowerInvariant().Select(ch => char.IsLetterOrDigit(ch) ? ch : '-').ToArray()).Trim('-');
                auto = true; folder.Text = System.IO.Path.Combine(root, slug.Length > 0 ? slug : "project"); auto = false;
            };
            browse.Click += async (s, e) =>
            {
                var picked = await w.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Project folder", AllowMultiple = false });
                var p = picked.Count > 0 ? picked[0].TryGetLocalPath() : null;
                if (p != null) { auto = true; folder.Text = p; auto = false; touched = true; }
            };
            sp.Children.Add(Buttons(w, () => (name.Text ?? "").Trim().Length > 0 && (folder.Text ?? "").Trim().Length > 0));
            w.Content = sp;
            w.Opened += (s, e) => name.Focus();
            return await Show(owner, w) ? Tuple.Create(name.Text.Trim(), folder.Text.Trim()) : null;
        }
    }
}
