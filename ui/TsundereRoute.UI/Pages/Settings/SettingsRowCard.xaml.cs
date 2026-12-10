using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;

namespace TsundereRoute.UI.Pages.Settings;

[ContentProperty(Name = nameof(ActionContent))]
public sealed partial class SettingsRowCard : UserControl
{
    private const double WrapWidthThreshold = 560.0;

    public static readonly DependencyProperty HeaderProperty =
        DependencyProperty.Register(nameof(Header), typeof(string), typeof(SettingsRowCard), new PropertyMetadata(string.Empty, OnTextChanged));

    public static readonly DependencyProperty DescriptionProperty =
        DependencyProperty.Register(nameof(Description), typeof(string), typeof(SettingsRowCard), new PropertyMetadata(string.Empty, OnTextChanged));

    public static readonly DependencyProperty GlyphProperty =
        DependencyProperty.Register(nameof(Glyph), typeof(string), typeof(SettingsRowCard), new PropertyMetadata(string.Empty, OnGlyphChanged));

    public static readonly DependencyProperty ActionContentProperty =
        DependencyProperty.Register(nameof(ActionContent), typeof(object), typeof(SettingsRowCard), new PropertyMetadata(null, OnActionContentChanged));

    public static readonly DependencyProperty IsVerticalProperty =
        DependencyProperty.Register(nameof(IsVertical), typeof(bool), typeof(SettingsRowCard), new PropertyMetadata(false, OnLayoutChanged));

    public SettingsRowCard()
    {
        InitializeComponent();
    }

    public string Header
    {
        get => (string)GetValue(HeaderProperty);
        set => SetValue(HeaderProperty, value);
    }

    public string Description
    {
        get => (string)GetValue(DescriptionProperty);
        set => SetValue(DescriptionProperty, value);
    }

    public string Glyph
    {
        get => (string)GetValue(GlyphProperty);
        set => SetValue(GlyphProperty, value);
    }

    public object? ActionContent
    {
        get => GetValue(ActionContentProperty);
        set => SetValue(ActionContentProperty, value);
    }

    public bool IsVertical
    {
        get => (bool)GetValue(IsVerticalProperty);
        set => SetValue(IsVerticalProperty, value);
    }

    private static void OnTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is SettingsRowCard card)
        {
            card.HeaderText.Text = card.Header ?? string.Empty;
            bool hasDesc = !string.IsNullOrWhiteSpace(card.Description);
            card.DescriptionText.Text = card.Description ?? string.Empty;
            card.DescriptionText.Visibility = hasDesc ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private static void OnGlyphChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is SettingsRowCard card)
        {
            bool hasGlyph = !string.IsNullOrEmpty(card.Glyph);
            card.IconElement.Glyph = card.Glyph ?? string.Empty;
            card.IconElement.Visibility = hasGlyph ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private static void OnActionContentChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is SettingsRowCard card)
        {
            card.ActionPresenter.Content = e.NewValue;
        }
    }

    private static void OnLayoutChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is SettingsRowCard card)
        {
            card.UpdateActionLayout(card.ActualWidth);
        }
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateActionLayout(e.NewSize.Width);
    }

    private void UpdateActionLayout(double width)
    {
        if (IsVertical)
        {
            ActionColumn.Width = new GridLength(0);
            Grid.SetRow(ActionPresenter, 1);
            Grid.SetColumn(ActionPresenter, 0);
            Grid.SetColumnSpan(ActionPresenter, 3);
            ActionPresenter.HorizontalAlignment = HorizontalAlignment.Stretch;
            return;
        }

        if (width > 0 && width < WrapWidthThreshold)
        {
            ActionColumn.Width = new GridLength(0);
            Grid.SetRow(ActionPresenter, 1);
            Grid.SetColumn(ActionPresenter, 1);
            Grid.SetColumnSpan(ActionPresenter, 2);
            ActionPresenter.HorizontalAlignment = HorizontalAlignment.Left;
            return;
        }

        ActionColumn.Width = GridLength.Auto;
        Grid.SetRow(ActionPresenter, 0);
        Grid.SetColumn(ActionPresenter, 2);
        Grid.SetColumnSpan(ActionPresenter, 1);
        ActionPresenter.HorizontalAlignment = HorizontalAlignment.Right;
    }
}
