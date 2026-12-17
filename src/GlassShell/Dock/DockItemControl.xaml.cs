using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using GlassShell.Models;

namespace GlassShell.Dock;

public partial class DockItemControl : UserControl
{
    public DockItemModel Item { get; }
    private double _baseIconSize = 46;
    private double _baseSpacing = 8;
    private bool _isDarkTheme;

    public DockItemControl(DockItemModel item)
    {
        InitializeComponent();
        Item = item;
        DataContext = item;

        Item.PropertyChanged += Item_PropertyChanged;
        ConfigureVisualKind();
        UpdateActiveDot();
    }

    public void ApplySizing(double iconSize, double spacing, bool isDarkTheme = false)
    {
        _baseIconSize = iconSize;
        _baseSpacing = spacing;
        _isDarkTheme = isDarkTheme;

        if (Item.Kind == DockItemKind.Divider)
        {
            DividerView.Height = Math.Max(22, iconSize * 0.72);
            DividerView.Background = isDarkTheme
                ? new SolidColorBrush(Color.FromArgb(72, 255, 255, 255))
                : new SolidColorBrush(Color.FromArgb(56, 0, 0, 0));
            DividerView.BorderThickness = new Thickness(0);
            Width = Math.Max(13, spacing + 5);
            Height = iconSize + 14;
            return;
        }

        StartBadge.Width = iconSize;
        StartBadge.Height = iconSize;
        StartBadge.CornerRadius = new CornerRadius(Math.Round(iconSize * 0.24));

        AppIconImage.Width = iconSize;
        AppIconImage.Height = iconSize;

        UpdateActiveDot();
        UpdateAnimatedTransform(Item.CurrentScale, Item.BounceOffsetY);
    }

    public void UpdateAnimatedTransform(double scale, double bounceOffsetY)
    {
        if (Item.Kind == DockItemKind.Divider)
            return;

        Item.CurrentScale = scale;
        Item.BounceOffsetY = bounceOffsetY;

        IconScaleTransform.ScaleX = scale;
        IconScaleTransform.ScaleY = scale;

        double liftY = -((scale - 1.0) * (_baseIconSize * 0.16));
        IconTranslateTransform.Y = liftY + bounceOffsetY;

        double extra = Math.Max(0, (scale - 1.0) * _baseIconSize * 0.85);
        Width = _baseIconSize + _baseSpacing + extra;
        Height = _baseIconSize + 14;
    }

    public double GetSlotCenterXRelativeTo(UIElement relativeTo)
    {
        try
        {
            var pt = TranslatePoint(new Point(ActualWidth / 2.0, 0), relativeTo);
            return pt.X;
        }
        catch
        {
            return 0;
        }
    }

    private void ConfigureVisualKind()
    {
        if (Item.Kind == DockItemKind.Divider)
        {
            DividerView.Visibility = Visibility.Visible;
            IconSlotView.Visibility = Visibility.Collapsed;
            RootGrid.Cursor = System.Windows.Input.Cursors.Arrow;
            return;
        }

        DividerView.Visibility = Visibility.Collapsed;
        IconSlotView.Visibility = Visibility.Visible;

        if (Item.Kind == DockItemKind.StartButton)
        {
            StartBadge.Visibility = Visibility.Visible;
            AppIconImage.Visibility = Visibility.Collapsed;
        }
        else
        {
            StartBadge.Visibility = Visibility.Collapsed;
            AppIconImage.Visibility = Visibility.Visible;
            AppIconImage.Source = Item.Icon;
        }
    }

    private void Item_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DockItemModel.Icon))
        {
            AppIconImage.Source = Item.Icon;
        }
        else if (e.PropertyName == nameof(DockItemModel.IsRunning) ||
                 e.PropertyName == nameof(DockItemModel.IsFocused))
        {
            UpdateActiveDot();
        }
    }

    private void UpdateActiveDot()
    {
        // Only show dots for actually open/running windows (no background-only dot)
        if (Item.Kind != DockItemKind.App || !Item.IsRunning)
        {
            ActiveDot.Visibility = Visibility.Collapsed;
            return;
        }

        ActiveDot.Visibility = Visibility.Visible;
        ActiveDot.BorderThickness = new Thickness(0);

        if (_isDarkTheme)
        {
            // Dark Glass mode: crisp white dots (wider bright white pill when active/focused)
            if (Item.IsFocused)
            {
                ActiveDot.Width = 10;
                ActiveDot.Height = 4.5;
                ActiveDot.Background = Brushes.White;
            }
            else
            {
                ActiveDot.Width = 4.5;
                ActiveDot.Height = 4.5;
                ActiveDot.Background = new SolidColorBrush(Color.FromArgb(180, 255, 255, 255));
            }
        }
        else
        {
            // Light Glass mode: crisp dark dots (wider dark pill when active/focused)
            if (Item.IsFocused)
            {
                ActiveDot.Width = 10;
                ActiveDot.Height = 4.5;
                ActiveDot.Background = new SolidColorBrush(Color.FromRgb(24, 26, 32));
            }
            else
            {
                ActiveDot.Width = 4.5;
                ActiveDot.Height = 4.5;
                ActiveDot.Background = new SolidColorBrush(Color.FromArgb(150, 24, 26, 32));
            }
        }
    }
}
