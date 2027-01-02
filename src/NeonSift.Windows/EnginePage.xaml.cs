using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NeonSift.Client;
using NeonSift.Contracts;
using NeonSift.Presentation;
using NeonSift.WindowsApp.Services;

namespace NeonSift.WindowsApp;

/// <summary>
/// The engine: its details, with the backend in use and why a better one is not; the search
/// model, downloaded only when asked for here; and the Snapdragon NPU, whose license is read
/// and accepted here before anything is asked of Windows. What is said is
/// <see cref="EngineText"/> and what is followed, and when the engine starts again, is
/// <see cref="SetupWatch{T}"/>; both are tested. A download or an installation is followed
/// while Settings is hidden behind the photos too; the details are asked for again on the way back.
/// </summary>
public sealed partial class EnginePage : UserControl
{
    private static readonly TimeSpan s_every = TimeSpan.FromSeconds(1);

    private readonly Backend _backend;
    private readonly Latest _details = new();
    private SetupWatch<ModelSetup>? _model;
    private SetupWatch<NpuSetup>? _npu;
    private bool? _npuInUse;
    private SetupCardView? _bring;

    internal EnginePage(Backend backend)
    {
        _backend = backend;
        InitializeComponent();
        About.Text = EngineText.About;
        Note.Text = "Loading…";
        Model.Asked += OnModel;
        Npu.Asked += OnNpu;

        Loaded += (_, _) => Begin();
        Unloaded += (_, _) => End();
    }

    /// <summary>Which card someone sent here from the offer over the photos is taken to.</summary>
    internal void Bring(bool npu)
    {
        _bring = npu ? Npu : Model;
        Arrive();
    }

    // The cards are below the details and are filled after them, so going there waits for the card.
    private void Arrive()
    {
        if (_bring is { Visibility: Visibility.Visible } card)
        {
            _bring = null;
            card.StartBringIntoView();
            card.TakeKeyboard();
        }
    }

    /// <summary>Settings is on the screen again after the photos: the details may have changed meanwhile.</summary>
    internal void Shown() => _ = ListAsync();

    private void Begin()
    {
        End();

        // One engine for both cards: what one of them has ready waits for what the other is
        // still fetching or installing, and the engine then starts again once for both.
        var together = new SharedRestart(_backend.RestartEngine, TimeProvider.System, s_every);
        Func<CancellationToken, Task<string?>>? restart = _backend.CanRestartEngine ? together.WhenFreeAsync : null;

        var model = _model = new SetupWatch<ModelSetup>(
            _backend.Client.GetModelSetupAsync,
            setup => setup.State == ModelSetupState.Downloading,
            setup => setup.State == ModelSetupState.RestartNeeded,
            restart,
            ex => Explain("The search model's setup could not be asked about or changed", ex),
            TimeProvider.System,
            s_every);
        model.Changed += () => Show(model);

        var npu = _npu = new SetupWatch<NpuSetup>(
            LookAtNpuAsync,
            setup => setup.State == NpuSetupState.Installing,
            setup => setup.State == NpuSetupState.RestartNeeded,
            restart,
            ex => Explain("The NPU's setup could not be asked about or changed", ex),
            TimeProvider.System,
            s_every);
        npu.Changed += () => Show(npu);
        together.Protect(() => model.IsWorking);
        together.Protect(() => npu.IsWorking);

        _ = ListAsync();
        _ = model.LookAsync();
        _ = npu.LookAsync();
    }

    private void End()
    {
        _details.End();
        _model?.Dispose();
        _npu?.Dispose();
        _model = null;
        _npu = null;
    }

    // An NPU that was accepted may still not be what the engine runs on: the details say which it is.
    private async Task<NpuSetup> LookAtNpuAsync(CancellationToken ct)
    {
        var setup = await _backend.Client.GetNpuSetupAsync(ct);
        if (setup.State == NpuSetupState.Accepted)
        {
            _npuInUse = EngineText.IsNpuInUse(await _backend.Client.GetSystemInfoAsync(ct));
        }

        return setup;
    }

    private void Show(SetupWatch<ModelSetup> watch)
    {
        if (ReferenceEquals(watch, _model))
        {
            Model.Show(EngineText.Model(watch.Setup, watch.Error, watch.IsRestarting, watch.CanRestart), watch.IsBusy);
            Arrive();
        }
    }

    private void Show(SetupWatch<NpuSetup> watch)
    {
        if (ReferenceEquals(watch, _npu))
        {
            Npu.Show(EngineText.Npu(watch.Setup, _npuInUse, watch.Error, watch.IsRestarting, watch.CanRestart), watch.IsBusy);
            Arrive();
        }
    }

    private void OnModel(SetupStep step)
    {
        if (_model is not { } watch)
        {
            return;
        }

        _ = step switch
        {
            SetupStep.Download => watch.ChangeAsync(_backend.Client.DownloadModelAsync),
            SetupStep.StopDownload => watch.ChangeAsync(_backend.Client.DeclineModelAsync),
            SetupStep.Restart => watch.RestartAsync(),
            _ => watch.LookAsync(),
        };
    }

    private void OnNpu(SetupStep step)
    {
        if (_npu is not { } watch)
        {
            return;
        }

        _ = step switch
        {
            SetupStep.SetUpNpu => watch.ChangeAsync(_backend.Client.AcceptNpuLicenseAsync),

            // Stopped while the NPU is in use: it goes on being used until the engine starts again.
            SetupStep.StopNpu => watch.ChangeAsync(_backend.Client.WithdrawNpuLicenseAsync, setup => setup is { State: NpuSetupState.Declined, Detail: not null }),
            SetupStep.Restart => watch.RestartAsync(),
            _ => watch.LookAsync(),
        };
    }

    /// <summary>What went wrong, for the card, and in the log by how bad it is.</summary>
    private string Explain(string what, Exception ex)
    {
        if (ex is NeonSiftApiException refused)
        {
            return refused.Error.Message;       // the engine answered, and said why not
        }

        if (Retries.IsPassing(ex))
        {
            _backend.Note(what, ex);
            return "The engine is not answering. It may be starting; try again in a moment.";
        }

        _backend.Report(what, ex);
        return Backend.SeeLog;
    }

    private async Task ListAsync()
    {
        if (_backend.Closing.IsCancellationRequested)
        {
            return;
        }

        var turn = _details.Begin(_backend.Closing);
        try
        {
            var info = await _backend.Client.GetSystemInfoAsync(turn.Token);
            if (turn.IsLatest)
            {
                Show(EngineText.Facts(info));
            }

            // The engine answers before it knows whether the NPU can be used. Both the details and the card say which it is.
            if (EngineText.IsStarting(info))
            {
                await Task.Delay(EngineText.AskAgainAfter, turn.Token);
                if (turn.IsLatest)
                {
                    _ = ListAsync();
                    _ = _npu?.LookAsync();
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Asked again meanwhile, the screen was left, or the window is closing.
        }
        catch (Exception ex) when (Retries.IsPassing(ex))
        {
            _backend.Note("The engine's details could not be asked for", ex);
            if (turn.IsLatest)
            {
                Fail("The engine is not answering. It may be starting.");
            }
        }
        catch (Exception ex)
        {
            _backend.Report("The engine's details could not be shown", ex);
            if (turn.IsLatest)
            {
                Fail($"The engine's details could not be shown. {Backend.SeeLog}");
            }
        }
    }

    private void Fail(string why)
    {
        Note.Text = why;
        Note.Visibility = Again.Visibility = Visibility.Visible;
    }

    private void Show(IReadOnlyList<EngineFact> facts)
    {
        Note.Text = "";
        Note.Visibility = Again.Visibility = Visibility.Collapsed;
        Facts.Children.Clear();
        foreach (var fact in facts)
        {
            var row = new FactRow();
            row.Show(fact);
            Facts.Children.Add(row);
        }
    }

    private void OnAgain(object sender, RoutedEventArgs e) => _ = ListAsync();
}
