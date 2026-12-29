// A virtualized, pixel-scrolling list: only the rows near the viewport are built and laid out.
// Rows are plain data objects; Build turns one into its view when it scrolls into range and the view is dropped
// when it leaves, so a chat or a document of any length costs about one screen of layout.
using System;
using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Threading;

namespace AIHub
{
    public class LazyList : Border
    {
        public readonly ObservableCollection<object> Rows = new ObservableCollection<object>();
        public Func<object, Control> Build;
        public ScrollViewer Scroller { get; private set; }
        readonly ItemsControl items;

        public LazyList(Thickness padding, double maxWidth = double.PositiveInfinity, bool horizontal = false)
        {
            items = new ItemsControl
            {
                ItemsSource = Rows, Margin = padding, MaxWidth = maxWidth, HorizontalAlignment = horizontal ? HorizontalAlignment.Left : HorizontalAlignment.Stretch,
                ItemsPanel = new FuncTemplate<Panel>(() => new VirtualizingStackPanel()),
                ItemTemplate = new FuncDataTemplate<object>((o, ns) => SafeBuild(o), false)
            };
            Scroller = new ScrollViewer
            {
                Content = items, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = horizontal ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled, Focusable = false
            };
            Child = Scroller;
        }

        Control SafeBuild(object o)
        {
            if (o == null) return new Border();
            try { return (Build != null ? Build(o) : null) ?? new Border(); }
            catch (Exception ex) { return V.Wrap("Could not show this item: " + ex.Message, 12, "FaintBrush"); }
        }

        /// <summary>Empties the list and goes back to the top (a stale offset would leave the next content mis-measured).</summary>
        public void Clear() { Scroller.Offset = new Vector(0, 0); Rows.Clear(); }

        double Scrollable { get { return Math.Max(0, Scroller.Extent.Height - Scroller.Viewport.Height); } }
        public bool AtBottom(double slack = 40) { return Scroller.Offset.Y >= Scrollable - slack; }
        public void ScrollToFraction(double f) { Scroller.Offset = new Vector(Scroller.Offset.X, Math.Max(0, Math.Min(1, f)) * Scrollable); }
        public void ScrollTo(double y) { Scroller.Offset = new Vector(Scroller.Offset.X, y); }

        public void ScrollToEndLater()
        {
            // a few passes: the first realizes the last rows with estimated heights, the next ones land on the real end
            Action step = null; int left = 3;
            step = () =>
            {
                if (Rows.Count > 0) { try { items.ScrollIntoView(Rows.Count - 1); } catch { } }
                Scroller.ScrollToEnd();
                if (--left > 0) Dispatcher.UIThread.Post(step, DispatcherPriority.Background);
            };
            Dispatcher.UIThread.Post(step, DispatcherPriority.Background);
        }
    }
}
