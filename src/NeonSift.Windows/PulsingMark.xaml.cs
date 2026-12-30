using Microsoft.UI.Xaml.Controls;
using Windows.UI.ViewManagement;

namespace NeonSift.WindowsApp;

public sealed partial class PulsingMark : UserControl
{
    private bool _isPulsing;

    public PulsingMark()
    {
        InitializeComponent();
        Loaded += (_, _) => Move();
        Unloaded += (_, _) => Breathe.Stop();
    }

    /// <summary>Whether it breathes. It never does when Windows is set to show no animations.</summary>
    public bool IsPulsing
    {
        get => _isPulsing;
        set
        {
            _isPulsing = value;
            Move();
        }
    }

    private void Move()
    {
        if (_isPulsing && IsLoaded && new UISettings().AnimationsEnabled)
        {
            Breathe.Begin();
        }
        else
        {
            Breathe.Stop();
        }
    }
}
