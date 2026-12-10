using System.ComponentModel;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using TsundereRoute.UI.Core.Models;
using TsundereRoute.UI.Helpers;
using TsundereRoute.UI.Services;

namespace TsundereRoute.UI.Pages;

public sealed partial class DashboardPage : Page
{
    private AppServices? _services;

    public DashboardPage()
    {
        InitializeComponent();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        _services = e.Parameter as AppServices ?? App.CurrentApp?.Services;
        if (_services is null)
        {
            return;
        }

        _services.Localizer.LanguageChanged += OnLanguageChanged;
        _services.SummaryStore.PropertyChanged += OnSummaryPropertyChanged;

        RefreshAll();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);

        if (_services is not null)
        {
            _services.Localizer.LanguageChanged -= OnLanguageChanged;
            _services.SummaryStore.PropertyChanged -= OnSummaryPropertyChanged;
        }
    }

    private void OnLanguageChanged(object? sender, EventArgs e) => RefreshAll();

    private void OnSummaryPropertyChanged(object? sender, PropertyChangedEventArgs e) => RefreshAll();

    private void RefreshAll()
    {
        if (_services is null)
        {
            return;
        }

        var loc = _services.Localizer;
        var store = _services.SummaryStore;
        SummarySnapshot? summary = store.Summary;

        PageTitleText.Text = loc["Dashboard.Title"];
        SummaryHeadingText.Text = loc["Dashboard.SummaryHeading"];
        ActiveLinkLabelText.Text = loc["Dashboard.ActiveLink"];
        ModeLabelText.Text = loc["Dashboard.Mode"];
        LatencyLabelText.Text = loc["Dashboard.Latency"];
        LinksHeadingText.Text = loc["Dashboard.LinksHeading"];
        PrimaryRoleLabelText.Text = loc["Dashboard.PrimaryLink"];
        SecondaryRoleLabelText.Text = loc["Dashboard.SecondaryLink"];
        IdleHintText.Text = loc["Dashboard.WaitingIdle"];

        IdleConnectionStateText.Text = store.ConnectionState switch
        {
            ConnectionState.Connected => loc["Connection.Connected"],
            ConnectionState.BackendNotRunning => loc["Connection.BackendNotRunning"],
            ConnectionState.Unauthorized => loc["Connection.Unauthorized"],
            _ => loc["Connection.Connecting"]
        };

        if (summary is null)
        {
            IdleStateCard.Visibility = Visibility.Visible;
            SummaryCard.Visibility = Visibility.Collapsed;
            return;
        }

        IdleStateCard.Visibility = Visibility.Collapsed;
        SummaryCard.Visibility = Visibility.Visible;

        bool isFailover = string.Equals(summary.ActiveLink, ActiveLinkKind.Secondary, StringComparison.OrdinalIgnoreCase);

        string activeName = summary.ActiveLink.ToLowerInvariant() switch
        {
            ActiveLinkKind.Primary => string.IsNullOrWhiteSpace(summary.PrimaryName)
                ? loc["Dashboard.PrimaryLink"]
                : summary.PrimaryName,
            ActiveLinkKind.Secondary => string.IsNullOrWhiteSpace(summary.SecondaryName)
                ? loc["Dashboard.SecondaryLink"]
                : summary.SecondaryName,
            _ => loc["Dashboard.NoActiveLink"]
        };

        string activeState = summary.ActiveLink.ToLowerInvariant() switch
        {
            ActiveLinkKind.Primary => summary.PrimaryState,
            ActiveLinkKind.Secondary => summary.SecondaryState,
            _ => ProbeStateKind.Down
        };

        ActiveLinkValueText.Text = activeName;
        ActiveLinkDot.Fill = StatusVisualHelper.GetStateBrush(activeState, isFailoverActive: isFailover);

        if (!string.IsNullOrWhiteSpace(summary.ActiveSsid))
        {
            ActiveSsidText.Text = summary.ActiveSsid;
            ActiveSsidText.Visibility = Visibility.Visible;
        }
        else
        {
            ActiveSsidText.Text = string.Empty;
            ActiveSsidText.Visibility = Visibility.Collapsed;
        }

        ModeValueText.Text = StatusVisualHelper.GetLocalizedMode(loc, summary.Mode);

        LatencyValueText.Text = summary.LatencyMs > 0
            ? $"{summary.LatencyMs.ToString("0.0", CultureInfo.CurrentCulture)} {loc["Dashboard.LatencyUnit"]}"
            : loc["Dashboard.LatencyUnknown"];

        PrimaryNameText.Text = string.IsNullOrWhiteSpace(summary.PrimaryName)
            ? loc["Dashboard.PrimaryLink"]
            : summary.PrimaryName;
        PrimaryStateText.Text = StatusVisualHelper.GetLocalizedState(loc, summary.PrimaryState);
        PrimaryStateDot.Fill = StatusVisualHelper.GetStateBrush(summary.PrimaryState);

        SecondaryNameText.Text = string.IsNullOrWhiteSpace(summary.SecondaryName)
            ? loc["Dashboard.SecondaryLink"]
            : summary.SecondaryName;
        SecondaryStateText.Text = StatusVisualHelper.GetLocalizedState(loc, summary.SecondaryState);
        SecondaryStateDot.Fill = StatusVisualHelper.GetStateBrush(summary.SecondaryState, isFailoverActive: isFailover);
    }
}
