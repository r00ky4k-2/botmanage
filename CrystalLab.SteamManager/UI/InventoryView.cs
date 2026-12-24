using System;
using System.Collections.Generic;
using System.Linq;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace CrystalLab.SteamManager.UI;

/// <summary>Presentation-only settings. The source collection and its view are never modified.</summary>
public static class InventoryView
{
    public static readonly DependencyProperty SearchTextProperty = DependencyProperty.RegisterAttached(
        "SearchText", typeof(string), typeof(InventoryView), new FrameworkPropertyMetadata("", Changed));
    public static readonly DependencyProperty SortModeProperty = DependencyProperty.RegisterAttached(
        "SortMode", typeof(string), typeof(InventoryView), new FrameworkPropertyMetadata("Original", Changed));
    public static readonly DependencyProperty HideMedalsProperty = DependencyProperty.RegisterAttached(
        "HideMedals", typeof(bool), typeof(InventoryView), new FrameworkPropertyMetadata(true, Changed));
    private static readonly DependencyPropertyKey ViewStatusKey = DependencyProperty.RegisterAttachedReadOnly(
        "ViewStatus", typeof(string), typeof(InventoryView), new FrameworkPropertyMetadata(""));
    public static readonly DependencyProperty ViewStatusProperty = ViewStatusKey.DependencyProperty;

    public static string GetSearchText(DependencyObject obj) => (string)obj.GetValue(SearchTextProperty);
    public static void SetSearchText(DependencyObject obj, string value) => obj.SetValue(SearchTextProperty, value);
    public static string GetSortMode(DependencyObject obj) => (string)obj.GetValue(SortModeProperty);
    public static void SetSortMode(DependencyObject obj, string value) => obj.SetValue(SortModeProperty, value);
    public static bool GetHideMedals(DependencyObject obj) => (bool)obj.GetValue(HideMedalsProperty);
    public static void SetHideMedals(DependencyObject obj, bool value) => obj.SetValue(HideMedalsProperty, value);
    public static string GetViewStatus(DependencyObject obj) => (string)obj.GetValue(ViewStatusProperty);
    internal static void SetViewStatus(DependencyObject obj, string value)
    {
        if (GetViewStatus(obj) != value) obj.SetValue(ViewStatusKey, value);
    }

    private static void Changed(DependencyObject obj, DependencyPropertyChangedEventArgs args)
    {
        if (obj is not ItemsControl owner) return;
        owner.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => FindPanel(owner)?.InvalidateMeasure()));
    }

    private static InventoryPanel? FindPanel(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is InventoryPanel panel) return panel;
            var nested = FindPanel(child);
            if (nested is not null) return nested;
        }
        return null;
    }
}

/// <summary>Wraps and orders visual containers without filtering ItemsSource or changing selection.</summary>
public sealed class InventoryPanel : Panel
{
    private sealed record Card(UIElement Element, object? Item, int Index, string Name, string Quality,
        string Exterior, string Asset, decimal? Market, decimal? Site, bool Selected, bool Medal);

    private readonly Dictionary<UIElement, Size> sizes = new();
    private readonly HashSet<INotifyPropertyChanged> observed = new(ReferenceEqualityComparer.Instance);
    private List<Card> visible = [];
    private bool pending;
    private Window? host;

    public InventoryPanel()
    {
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Local);
        AddHandler(Keyboard.LostKeyboardFocusEvent, new KeyboardFocusChangedEventHandler((_, e) =>
        {
            if (e.OriginalSource is TextBox) Schedule();
        }), true);
        Loaded += (_, _) =>
        {
            host = Window.GetWindow(this);
            host?.AddHandler(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, new RoutedEventHandler(HostClick), true);
            Schedule();
        };
        Unloaded += (_, _) =>
        {
            host?.RemoveHandler(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, new RoutedEventHandler(HostClick));
            host = null;
            foreach (var item in observed) item.PropertyChanged -= ItemChanged;
            observed.Clear();
        };
    }

    private void HostClick(object sender, RoutedEventArgs e) => Schedule();

    private void ItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FrameworkElement.Name)) { Schedule(); return; }
        // Avoid reordering a card while its price field is being edited.
        if (e.PropertyName == "PriceCrystalsText" && Keyboard.FocusedElement is TextBox) return;
        Schedule();
    }

    private void Schedule()
    {
        if (pending) return;
        pending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => { pending = false; InvalidateMeasure(); }));
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var owner = ItemsControl.GetItemsOwner(this);
        if (owner is null) return new Size();
        var cards = new List<Card>();
        var nextObserved = new HashSet<INotifyPropertyChanged>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < InternalChildren.Count; i++)
        {
            var child = InternalChildren[i];
            var item = owner.ItemContainerGenerator.ItemFromContainer(child);
            if (item == DependencyProperty.UnsetValue && child is ContentPresenter presenter) item = presenter.Content;
            if (item == DependencyProperty.UnsetValue) item = null;
            if (item is INotifyPropertyChanged notify) nextObserved.Add(notify);
            cards.Add(new Card(child, item, i, Text(item, "Name"), Text(item, "Quality"), Text(item, "Exterior"),
                Text(item, "AssetId"), Price(Value(item, "MarketPriceRub")), Price(Value(item, "PriceCrystalsText")),
                Value(item, "IsSelected") is true, IsMedal(item)));
        }
        foreach (var item in observed.Except(nextObserved).ToArray()) { item.PropertyChanged -= ItemChanged; observed.Remove(item); }
        foreach (var item in nextObserved) if (observed.Add(item)) item.PropertyChanged += ItemChanged;

        var search = (InventoryView.GetSearchText(owner) ?? "").Trim();
        bool hideMedals = InventoryView.GetHideMedals(owner);
        int hiddenMedals = 0;
        visible = [];
        foreach (var card in cards)
        {
            bool hiddenMedal = hideMedals && card.Medal && !card.Selected;
            bool matches = search.Length == 0 || card.Selected || new[] { card.Name, card.Quality, card.Exterior, card.Asset }
                .Any(s => s.Contains(search, StringComparison.CurrentCultureIgnoreCase));
            if (hiddenMedal) hiddenMedals++;
            bool show = !hiddenMedal && matches;
            var visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (card.Element.Visibility != visibility) card.Element.SetCurrentValue(VisibilityProperty, visibility);
            if (show) visible.Add(card);
        }
        string mode = InventoryView.GetSortMode(owner) ?? "Original";
        var comparer = StringComparer.CurrentCultureIgnoreCase;
        IOrderedEnumerable<Card>? ordered = mode switch
        {
            "Name" => visible.OrderBy(c => c.Name, comparer),
            "Quality" => visible.OrderBy(c => c.Quality, comparer),
            "MarketPrice" => visible.OrderBy(c => c.Market is null).ThenBy(c => c.Market),
            "MarketPriceDesc" => visible.OrderBy(c => c.Market is null).ThenByDescending(c => c.Market),
            "SitePrice" => visible.OrderBy(c => c.Site is null).ThenBy(c => c.Site),
            "SitePriceDesc" => visible.OrderBy(c => c.Site is null).ThenByDescending(c => c.Site),
            _ => null
        };
        if (ordered is not null) visible = ordered.ThenBy(c => c.Index).ToList();
        InventoryView.SetViewStatus(owner, $"Показано: {visible.Count} из {cards.Count} · Скрыто медалей: {hiddenMedals}");

        sizes.Clear();
        for (int i = 0; i < visible.Count; i++)
        {
            var child = visible[i].Element;
            KeyboardNavigation.SetTabIndex(child, i);
            KeyboardNavigation.SetTabNavigation(child, KeyboardNavigationMode.Local);
            child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            sizes[child] = child.DesiredSize;
        }
        return ArrangeCards(availableSize.Width, false);
    }

    protected override Size ArrangeOverride(Size finalSize) => ArrangeCards(finalSize.Width, true);

    private Size ArrangeCards(double width, bool arrange)
    {
        double x = 0, y = 0, rowHeight = 0, maxWidth = 0;
        foreach (var card in visible)
        {
            if (!sizes.TryGetValue(card.Element, out var size)) continue;
            if (x > 0 && x + size.Width > width) { y += rowHeight; x = 0; rowHeight = 0; }
            if (arrange) card.Element.Arrange(new Rect(x, y, size.Width, size.Height));
            x += size.Width; maxWidth = Math.Max(maxWidth, x); rowHeight = Math.Max(rowHeight, size.Height);
        }
        return new Size(double.IsInfinity(width) ? maxWidth : Math.Min(width, maxWidth), y + rowHeight);
    }

    private static object? Value(object? item, string name)
    {
        if (item is null) return null;
        try { return TypeDescriptor.GetProperties(item)[name]?.GetValue(item); }
        catch (Exception ex) when (ex is System.Reflection.TargetInvocationException or ArgumentException or NotSupportedException)
        { return null; }
    }

    private static string Text(object? item, string name) =>
        Convert.ToString(Value(item, name), CultureInfo.CurrentCulture) ?? "";

    private static decimal? Price(object? value)
    {
        if (value is null) return null;
        if (value is decimal number) return number;
        string text = Convert.ToString(value, CultureInfo.CurrentCulture) ?? "";
        var clean = new string(text.Where(c => char.IsDigit(c) || c is ',' or '.' or '-').ToArray());
        if (decimal.TryParse(clean, NumberStyles.Number, CultureInfo.CurrentCulture, out var result)) return result;
        if (decimal.TryParse(clean, NumberStyles.Number, CultureInfo.InvariantCulture, out result)) return result;
        return null;
    }

    private static bool IsMedal(object? item)
    {
        if (Value(item, "IsMedal") is true) return true;
        // Exact explicit category labels only. Names and descriptions are never inferred.
        foreach (var field in new[] { "Category", "ItemType", "Type" })
        {
            var text = Text(item, field).Trim();
            if (new[] { "Medal", "Medals", "Service Medal", "Tournament Medal", "Медаль", "Медали" }
                .Contains(text, StringComparer.OrdinalIgnoreCase)) return true;
        }
        return false;
    }
}
