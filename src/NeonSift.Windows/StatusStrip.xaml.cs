using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using NeonSift.Presentation;
using NeonSift.WindowsApp.Services;

namespace NeonSift.WindowsApp;

public sealed partial class StatusStrip : UserControl
{
    private Backend? _backend;
    private StatusTone _said = StatusTone.Unknown;

    public StatusStrip() => InitializeComponent();

    /// <summary>Starts following the library. Once is enough: the live view finds the next engine by itself.</summary>
    internal void Follow(Backend backend)
    {
        if (_backend is not null)
        {
            return;
        }

        _backend = backend;
        backend.Library.StatusChanged += () => DispatcherQueue.TryEnqueue(Show);
        backend.Library.Start();
        Show();
    }

    private void Show()
    {
        if (_backend is not { } backend || backend.Closing.IsCancellationRequested)
        {
            return;
        }

        var text = StatusText.For(backend.Library.Status, backend.Library.IsConnected);
        Headline.Text = text.Headline;
        Detail.Text = text.Detail;
        ToolTipService.SetToolTip(Detail, text.Detail.Length == 0 ? null : text.Detail);
        Stop.Visibility = text.CanStop ? Visibility.Visible : Visibility.Collapsed;
        VisualStateManager.GoToState(this, text.Tone switch
        {
            StatusTone.Ready => "Ready",
            StatusTone.Busy => "Busy",
            StatusTone.Attention => "Attention",
            _ => "Unknown",
        }, useTransitions: false);

        // A screen reader is told when the state changes, not at every photo a scan gets through.
        if (_said != text.Tone)
        {
            _said = text.Tone;
            FrameworkElementAutomationPeer.FromElement(Headline)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
    }

    private async void OnStop(object sender, RoutedEventArgs e)
    {
        try
        {
            await _backend!.Client.CancelScanAsync(_backend.Closing);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            // The strip already says that the engine cannot be reached, or the app is closing.
        }
    }
}
