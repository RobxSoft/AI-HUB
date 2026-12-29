// A virtualized, pixel-scrolling list: only the rows near the viewport are built and laid out.
// Rows are plain data objects; Build turns one into its view when it scrolls into range and the view is dropped
// when it leaves, so a chat or a document of any length costs about one screen of layout.
using System;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;

namespace AIHub
{
    public class LazyList : ItemsControl
    {
        public readonly ObservableCollection<object> Rows = new ObservableCollection<object>();
        public Func<object, FrameworkElement> Build;
        public ScrollViewer Scroller { get; private set; }

        public LazyList(Thickness padding, double maxWidth = double.PositiveInfinity, bool horizontal = false)
        {
            var sv = new FrameworkElementFactory(typeof(ScrollViewer), "sv");
            sv.SetValue(ScrollViewer.CanContentScrollProperty, true);
            sv.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);
            sv.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, horizontal ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled);
            sv.SetValue(UIElement.FocusableProperty, false);
            var ip = new FrameworkElementFactory(typeof(ItemsPresenter));
            ip.SetValue(FrameworkElement.MarginProperty, padding);
            ip.SetValue(FrameworkElement.MaxWidthProperty, maxWidth);
            sv.AppendChild(ip);
            Template = new ControlTemplate(typeof(ItemsControl)) { VisualTree = sv };
            ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(VirtualizingStackPanel)));
            VirtualizingPanel.SetIsVirtualizing(this, true);
            VirtualizingPanel.SetVirtualizationMode(this, VirtualizationMode.Standard);
            VirtualizingPanel.SetScrollUnit(this, ScrollUnit.Pixel);
            // keep about one screen built above and below, so a wheel turn never shows an empty gap
            VirtualizingPanel.SetCacheLengthUnit(this, VirtualizationCacheLengthUnit.Page);
            VirtualizingPanel.SetCacheLength(this, new VirtualizationCacheLength(1, 1));
            ScrollViewer.SetCanContentScroll(this, true);
            Focusable = false;
            // the corner between the two scroll bars is painted with the system control colour (white): hide it
            Resources[SystemColors.ControlBrushKey] = System.Windows.Media.Brushes.Transparent;
            ItemsSource = Rows;
            ApplyTemplate();
            Scroller = (ScrollViewer)Template.FindName("sv", this);
        }

        public bool AtBottom(double slack = 40) { return Scroller.VerticalOffset >= Scroller.ScrollableHeight - slack; }

        public void ScrollToEndLater()
        {
            // twice: the first pass realizes the last rows with estimated heights, the second lands on the real end
            Dispatcher.BeginInvoke(new Action(() => { Scroller.ScrollToEnd(); Dispatcher.BeginInvoke(new Action(Scroller.ScrollToEnd), System.Windows.Threading.DispatcherPriority.Background); }), System.Windows.Threading.DispatcherPriority.Background);
        }

        protected override bool IsItemItsOwnContainerOverride(object item) { return false; }
        protected override DependencyObject GetContainerForItemOverride() { return new ContentControl { Focusable = false, IsTabStop = false }; }

        protected override void PrepareContainerForItemOverride(DependencyObject element, object item)
        {
            var cc = (ContentControl)element;
            FrameworkElement view = null;
            try { view = Build != null ? Build(item) : null; } catch (Exception ex) { view = V.Wrap("Could not show this item: " + ex.Message, 12, "FaintBrush"); }
            cc.Content = view;
        }

        protected override void ClearContainerForItemOverride(DependencyObject element, object item)
        {
            ((ContentControl)element).Content = null;   // drop the view so a later rebuild can parent a new one
        }
    }
}
