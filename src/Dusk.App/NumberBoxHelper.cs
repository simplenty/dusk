using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Dusk.App;

/// <summary>
/// Removes the TextBox clear button that NumberBox shows while it has focus.
/// The button is not exposed as a NumberBox property, so the template part is
/// collapsed once the control is loaded.
/// </summary>
public static class NumberBoxHelper
{
    public static readonly DependencyProperty HideClearButtonProperty =
        DependencyProperty.RegisterAttached(
            "HideClearButton",
            typeof(bool),
            typeof(NumberBoxHelper),
            new PropertyMetadata(false, OnHideClearButtonChanged));

    public static void SetHideClearButton(DependencyObject element, bool value) =>
        element.SetValue(HideClearButtonProperty, value);

    public static bool GetHideClearButton(DependencyObject element) =>
        (bool)element.GetValue(HideClearButtonProperty);

    private static void OnHideClearButtonChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not NumberBox numberBox) return;

        if ((bool)e.NewValue)
        {
            numberBox.Loaded += OnNumberBoxLoaded;
            if (numberBox.IsLoaded) HideClearButton(numberBox);
        }
        else
        {
            numberBox.Loaded -= OnNumberBoxLoaded;
        }
    }

    private static void OnNumberBoxLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is NumberBox numberBox) HideClearButton(numberBox);
    }

    private static void HideClearButton(NumberBox numberBox)
    {
        var input = FindDescendant<TextBox>(numberBox);
        if (input is null) return;

        var deleteButton = FindDescendant<Button>(input, "DeleteButton");
        if (deleteButton is null) return;

        // Collapse it and remove its minimum width. The TextBox visual states
        // may set Visibility back to Visible, so Width/MinWidth must also be 0.
        deleteButton.Visibility = Visibility.Collapsed;
        deleteButton.Width = 0;
        deleteButton.MinWidth = 0;
        deleteButton.Margin = new Thickness(0);
        deleteButton.Padding = new Thickness(0);
        deleteButton.Opacity = 0;
        deleteButton.IsHitTestVisible = false;
    }

    private static T? FindDescendant<T>(DependencyObject root, string? name = null)
        where T : FrameworkElement
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T element && (name is null || element.Name == name))
                return element;

            if (FindDescendant<T>(child, name) is { } nested)
                return nested;
        }

        return null;
    }
}
