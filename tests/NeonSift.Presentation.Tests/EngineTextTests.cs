using System.Globalization;
using NeonSift.Contracts;
using NeonSift.Presentation;

namespace NeonSift.Presentation.Tests;

public sealed class EngineTextTests : IDisposable
{
    private readonly CultureInfo _before = CultureInfo.CurrentCulture;

    public EngineTextTests() => CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");

    public void Dispose() => CultureInfo.CurrentCulture = _before;

    private static SystemInfo Info(string backend = "cpu", string? backendNote = null, string? modelProblem = null, string? searchProblem = null, string? modelNote = null) =>
        new("0.2.0", "Windows 11", "Arm64", ".NET 11", true, backend, ["jpeg", "png", "raw:cr3", "raw:nef"], DateTimeOffset.UnixEpoch, "siglip2", modelProblem, searchProblem, backendNote, modelNote);

    [Fact]
    public void The_details_name_the_backend_for_people_and_say_why_a_better_one_is_not_in_use()
    {
        var facts = EngineText.Facts(Info(backendNote: "qnn-htp: no NPU was found"));

        var backend = Assert.Single(facts, fact => fact.Name == "Inference backend");
        Assert.Equal("CPU (cpu)", backend.Value);
        Assert.Equal("Not in use: qnn-htp: no NPU was found", backend.Note);
        Assert.Equal(".NET 11 (Native AOT)", Assert.Single(facts, fact => fact.Name == "Runtime").Value);
        Assert.Equal("jpeg, png, RAW (2)", Assert.Single(facts, fact => fact.Name == "Image formats").Value);
        Assert.Null(Assert.Single(facts, fact => fact.Name == "Inference backend" && fact.Problem is null).Problem);
    }

    [Fact]
    public void With_the_first_choice_running_nothing_is_said_about_others()
    {
        var backend = Assert.Single(EngineText.Facts(Info("qnn-htp")), fact => fact.Name == "Inference backend");
        Assert.Equal("Snapdragon NPU (qnn-htp)", backend.Value);
        Assert.Null(backend.Note);
        Assert.True(EngineText.IsNpuInUse(Info("qnn-htp")));
        Assert.False(EngineText.IsNpuInUse(Info()));

        // In the first moments after a start nobody knows yet, and the screen asks again.
        var starting = Info(SystemInfo.BackendStarting);
        Assert.Null(EngineText.IsNpuInUse(starting));
        Assert.True(EngineText.IsStarting(starting));
        Assert.False(EngineText.IsStarting(Info("qnn-htp")));
        Assert.Equal("starting…", EngineText.BackendName(starting.Backend));
    }

    [Fact]
    public void A_model_that_is_missing_is_a_problem_with_where_to_add_it()
    {
        var missing = Assert.Single(EngineText.Facts(Info(modelProblem: "It is not installed.")), fact => fact.Name == "Search model");
        Assert.Equal("Photos are not being made searchable. It is not installed.", missing.Problem);
        Assert.Contains("added once, below", missing.Note, StringComparison.Ordinal);
        Assert.Equal(new SetupLink("How to add the search model", EngineText.ModelGuide), missing.Link);     // the guide says how by hand

        var half = Assert.Single(EngineText.Facts(Info(searchProblem: "The text half is missing.")), fact => fact.Name == "Search model");
        Assert.StartsWith("Photos are being made searchable, but search itself will not work.", half.Problem, StringComparison.Ordinal);

        var fine = Assert.Single(EngineText.Facts(Info(modelNote: "The model changed.")), fact => fact.Name == "Search model");
        Assert.Null(fine.Problem);
        Assert.Null(fine.Link);
        Assert.Equal("The model changed.", fine.Note);
    }

    [Fact]
    public void No_formats_is_said_as_none() => Assert.Equal("none", EngineText.Formats([]));

    [Theory]
    [InlineData(ModelSetupState.Installed)]
    [InlineData(ModelSetupState.Unavailable)]
    public void A_model_in_place_or_one_this_engine_does_not_download_has_no_card(string state) =>
        Assert.Null(EngineText.Model(new ModelSetup(state), null, restarting: false, canRestart: true));

    [Theory]
    [InlineData(ModelSetupState.Offered)]
    [InlineData(ModelSetupState.Declined)]
    public void Before_anything_is_downloaded_the_card_says_whose_model_it_is_its_license_and_where_it_comes_from(string state)
    {
        var card = EngineText.Model(new ModelSetup(state, DownloadBytes: 1_400_000_000), null, restarting: false, canRestart: true)!;

        Assert.Contains("1.4 GB", card.Says[0], StringComparison.Ordinal);
        Assert.Contains("Apache License 2.0", card.Says[1], StringComparison.Ordinal);
        Assert.Contains("Your photos and your searches stay here", card.Says[2], StringComparison.Ordinal);
        Assert.Equal(new SetupButton(SetupStep.Download, "Download the search model", Leads: true), card.Main);
        Assert.Null(card.Quiet);
        Assert.Equal([EngineText.GoogleModel, EngineText.ApacheLicense, EngineText.QualcommModel], card.Links!.Select(link => link.Address));
    }

    [Fact]
    public void A_download_shows_how_far_it_is_and_can_be_stopped()
    {
        var card = EngineText.Model(new ModelSetup(ModelSetupState.Downloading, Progress: 0.42, DownloadBytes: 1_400_000_000), null, false, true)!;
        Assert.Equal("Downloading the search model: 42%.", card.Status);
        Assert.Equal(0.42, card.Progress);
        Assert.Equal(SetupStep.StopDownload, card.Quiet!.Step);
        Assert.Null(card.Main);

        var unknown = EngineText.Model(new ModelSetup(ModelSetupState.Downloading), null, false, true)!;
        Assert.Equal("Downloading the search model.", unknown.Status);
        Assert.True(unknown.Progress < 0);
    }

    [Fact]
    public void A_download_that_failed_says_why_and_offers_another_try()
    {
        var card = EngineText.Model(new ModelSetup(ModelSetupState.Failed, "The connection was lost."), null, false, true)!;
        Assert.Equal("The search model was not downloaded. The connection was lost.", card.Problem);
        Assert.Equal(new SetupButton(SetupStep.Download, "Try again"), card.Main);
    }

    [Fact]
    public void A_model_that_arrived_waits_for_the_engine_to_start_again()
    {
        var setup = new ModelSetup(ModelSetupState.RestartNeeded);
        Assert.Equal(SetupStep.Restart, EngineText.Model(setup, null, restarting: false, canRestart: true)!.Main!.Step);
        Assert.Null(EngineText.Model(setup, null, restarting: true, canRestart: true)!.Main);
        Assert.Contains("Starting the engine again", EngineText.Model(setup, null, restarting: true, canRestart: true)!.Status, StringComparison.Ordinal);

        var elsewhere = EngineText.Model(setup, null, restarting: false, canRestart: false)!;
        Assert.Null(elsewhere.Main);
        Assert.Contains("Close NeonSift and open it again", elsewhere.Status, StringComparison.Ordinal);
    }

    [Fact]
    public void An_engine_that_did_not_answer_is_said_with_a_way_to_ask_again()
    {
        Assert.Null(EngineText.Model(null, null, false, true));
        var card = EngineText.Model(null, "The engine is not answering.", false, true)!;
        Assert.Equal("The engine did not say whether it has its search model. The engine is not answering.", card.Problem);
        Assert.Equal(SetupStep.AskAgain, card.Main!.Step);

        Assert.Null(EngineText.Npu(null, null, null, false, true));
        Assert.Equal(SetupStep.AskAgain, EngineText.Npu(null, null, "No answer.", false, true)!.Main!.Step);
    }

    [Fact]
    public void A_computer_that_cannot_have_the_NPU_has_no_card() =>
        Assert.Null(EngineText.Npu(new NpuSetup(NpuSetupState.Unavailable, "No NPU was found."), null, null, false, true));

    [Theory]
    [InlineData(NpuSetupState.Offered)]
    [InlineData(NpuSetupState.Declined)]
    public void Before_anything_is_asked_of_Windows_the_card_says_whose_software_it_is_and_where_its_license_is(string state)
    {
        var card = EngineText.Npu(new NpuSetup(state), null, null, false, true)!;

        Assert.Contains("It is not part of NeonSift and it is not open source.", card.Says[0], StringComparison.Ordinal);
        Assert.Contains("you agree to use it under that license", card.Says[2], StringComparison.Ordinal);
        Assert.Equal(new SetupButton(SetupStep.SetUpNpu, "Set up the NPU", Leads: true), card.Main);
        Assert.Equal([EngineText.QualcommSdk, EngineText.LicenseNotices], card.Links!.Select(link => link.Address));
    }

    [Fact]
    public void Stopping_the_NPU_while_it_is_in_use_says_that_the_engine_starts_again()
    {
        var declined = new NpuSetup(NpuSetupState.Declined, "The NPU is in use until NeonSift starts again.");
        Assert.Equal("The NPU is in use until NeonSift starts again.", EngineText.Npu(declined, null, null, restarting: false, true)!.Status);
        Assert.Equal("Starting the engine again without the NPU…", EngineText.Npu(declined, null, null, restarting: true, true)!.Status);
    }

    [Fact]
    public void While_Windows_installs_there_is_nothing_to_press()
    {
        var card = EngineText.Npu(new NpuSetup(NpuSetupState.Installing, Progress: 0.5), null, null, false, true)!;
        Assert.Equal(0.5, card.Progress);
        Assert.Null(card.Main);
        Assert.Null(card.Quiet);
    }

    [Fact]
    public void An_installation_that_failed_can_be_tried_again_or_given_up()
    {
        var card = EngineText.Npu(new NpuSetup(NpuSetupState.Failed, "Windows said no."), null, null, false, true)!;
        Assert.Equal("The NPU was not set up. Windows said no.", card.Problem);
        Assert.Equal(SetupStep.SetUpNpu, card.Main!.Step);
        Assert.Equal(SetupStep.StopNpu, card.Quiet!.Step);
    }

    [Fact]
    public void An_NPU_that_is_ready_waits_for_the_engine_to_start_again_and_can_still_be_given_up()
    {
        var setup = new NpuSetup(NpuSetupState.RestartNeeded);
        var here = EngineText.Npu(setup, null, null, false, canRestart: true)!;
        Assert.Equal(new SetupButton(SetupStep.Restart, "Start using the NPU", Leads: true), here.Main);
        Assert.Equal(SetupStep.StopNpu, here.Quiet!.Step);

        var elsewhere = EngineText.Npu(setup, null, null, false, canRestart: false)!;
        Assert.Null(elsewhere.Main);
        Assert.Equal(SetupStep.StopNpu, elsewhere.Quiet!.Step);
    }

    [Fact]
    public void An_accepted_NPU_says_when_and_offers_setting_up_again_only_when_it_is_not_in_use()
    {
        var when = new DateTimeOffset(2026, 3, 9, 12, 0, 0, TimeSpan.Zero);
        var setup = new NpuSetup(NpuSetupState.Accepted, AcceptedAtUtc: when);

        var used = EngineText.Npu(setup, inUse: true, null, false, true)!;
        Assert.Equal($"The NPU is set up. You agreed to use Qualcomm's software under its license on {when.ToLocalTime():d}.", used.Says[0]);
        Assert.Null(used.Main);
        Assert.Equal(SetupStep.StopNpu, used.Quiet!.Step);

        var unused = EngineText.Npu(setup with { AcceptedAtUtc = null }, inUse: false, null, false, true)!;
        Assert.Equal("The NPU is set up but not in use; the details above say why. You agreed to use Qualcomm's software under its license.", unused.Says[0]);
        Assert.Equal(new SetupButton(SetupStep.SetUpNpu, "Set up again"), unused.Main);
    }

    [Fact]
    public void The_app_brings_the_model_and_the_NPU_up_by_itself_only_until_the_person_answers()
    {
        Assert.Contains("1.4 GB", EngineText.ModelOffer(new ModelSetup(ModelSetupState.Offered, DownloadBytes: 1_400_000_000))!.Text, StringComparison.Ordinal);
        Assert.Null(EngineText.ModelOffer(new ModelSetup(ModelSetupState.Declined)));
        Assert.Null(EngineText.ModelOffer(null));
        Assert.Equal("Set it up", EngineText.NpuOffer(new NpuSetup(NpuSetupState.Offered))!.Accept);
        Assert.Null(EngineText.NpuOffer(new NpuSetup(NpuSetupState.Declined)));
        Assert.Null(EngineText.NpuOffer(new NpuSetup(NpuSetupState.Accepted)));
    }
}
