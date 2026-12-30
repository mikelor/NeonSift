using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using NeonSift.Presentation;

namespace NeonSift.WindowsApp;

/// <summary>Draws an <see cref="EngineFact"/>. A screen reader hears the name with the value, as one thing.</summary>
public sealed partial class FactRow : UserControl
{
    public FactRow() => InitializeComponent();

    internal void Show(EngineFact fact)
    {
        Called.Text = fact.Name;
        Value.Text = fact.Value;
        AutomationProperties.SetName(Value, $"{fact.Name}: {fact.Value}");
        Note.Text = fact.Note ?? "";
        Note.Visibility = fact.Note is null ? Visibility.Collapsed : Visibility.Visible;
        More.Content = fact.Link?.Label ?? "";      // opens in the person's browser, and only when they choose it
        More.NavigateUri = fact.Link?.Address;
        More.Visibility = fact.Link is null ? Visibility.Collapsed : Visibility.Visible;
        Problem.Text = fact.Problem ?? "";
        Problem.Visibility = fact.Problem is null ? Visibility.Collapsed : Visibility.Visible;
    }
}
