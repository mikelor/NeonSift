using System.Diagnostics;
using System.Runtime.Versioning;
using NeonSift.Contracts;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.JobObjects;

namespace NeonSift.EngineHost;

/// <summary>
/// Starts <c>NeonSift.Engine.exe</c> as a hidden child process: on loopback, on a port the
/// system chooses, with this launch's token in its environment (never on its command line,
/// which any process can list). The engine is told to stop when its input closes, which
/// happens when the app asks it to and also when the app dies; a job object ends it at once
/// in that second case should it not go by itself, so a crashed app never leaves one behind.
/// </summary>
/// <param name="enginePath">Full path of the engine's executable.</param>
/// <param name="dataDirectory">Where the engine keeps its catalog; null for its own default.</param>
/// <param name="log">Receives everything the engine prints.</param>
/// <param name="settings">Further engine settings, as configuration keys (<c>Engine:ModelsDirectory</c>).</param>
/// <param name="settingsNow">Settings read afresh at every start, for those the person can change while the app runs. They win over <paramref name="settings"/>.</param>
[SupportedOSPlatform("windows5.1.2600")]
public sealed class EngineProcessLauncher(
    string enginePath,
    string? dataDirectory,
    RollingLog log,
    IReadOnlyDictionary<string, string>? settings = null,
    Func<IReadOnlyDictionary<string, string>>? settingsNow = null) : IEngineLauncher
{
    /// <summary>The engine setting that makes it stop when its standard input closes.</summary>
    public const string StopWhenInputClosesKey = "Engine:StopWhenInputCloses";

    private static readonly Lock s_jobGate = new();
    private static HANDLE s_job;

    public string? Problem => File.Exists(enginePath)
        ? null
        : $"The engine ({Path.GetFileName(enginePath)}) is not where the app expects it: {Path.GetDirectoryName(enginePath)}. Reinstalling NeonSift puts it back.";

    public IEngineProcess Start(EngineLaunch launch)
    {
        ArgumentNullException.ThrowIfNull(launch);

        var start = new ProcessStartInfo(enginePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(enginePath)!,
        };

        // Port 0: the system picks a free one, and the engine says which (TokenGate.ListeningMark).
        start.Environment["ASPNETCORE_URLS"] = "http://127.0.0.1:0";
        start.Environment[Key(EngineToken.ConfigurationKey)] = launch.Token;
        start.Environment[Key(StopWhenInputClosesKey)] = "true";
        if (dataDirectory is not null)
        {
            start.Environment[Key("Engine:DataDirectory")] = dataDirectory;
        }

        foreach (var (key, value) in settings ?? new Dictionary<string, string>())
        {
            start.Environment[Key(key)] = value;
        }

        foreach (var (key, value) in settingsNow?.Invoke() ?? new Dictionary<string, string>())
        {
            start.Environment[Key(key)] = value;
        }

        Process process;
        try
        {
            process = Process.Start(start) ?? throw new EngineStartException("Windows did not start the engine.");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            throw new EngineStartException($"The engine could not be started: {ex.Message}", ex);
        }

        TieToThisProcess(process);
        log.Write($"--- engine started, process {process.Id}");
        return new Running(process, log);

        static string Key(string configurationKey) => configurationKey.Replace(":", "__", StringComparison.Ordinal);
    }

    /// <summary>
    /// One job for the life of the app, set to end its processes when its last handle
    /// closes. The handle is never closed here: Windows closes it when this process ends,
    /// however it ends, and that is the point.
    /// </summary>
    private unsafe void TieToThisProcess(Process process)
    {
        try
        {
            lock (s_jobGate)
            {
                if (s_job.IsNull)
                {
                    var job = PInvoke.CreateJobObject(null, default(PCWSTR));
                    if (job.IsNull)
                    {
                        log.Write("--- no job object could be made; the engine is not tied to the app");
                        return;
                    }

                    var limits = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
                    limits.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT.JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
                    if (!PInvoke.SetInformationJobObject(
                            job, JOBOBJECTINFOCLASS.JobObjectExtendedLimitInformation, &limits, (uint)sizeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION)))
                    {
                        PInvoke.CloseHandle(job);
                        log.Write("--- the job object could not be set up; the engine is not tied to the app");
                        return;
                    }

                    s_job = job;
                }
            }

            if (!PInvoke.AssignProcessToJobObject(s_job, (HANDLE)process.Handle))
            {
                log.Write("--- the engine could not be put in the app's job; it is not tied to the app");
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // The engine went before it could be tied. The supervisor sees the exit.
            log.Write($"--- the engine could not be tied to the app: {ex.Message}");
        }
    }

    private sealed class Running : IEngineProcess
    {
        private const string ListeningMark = "NEONSIFT-LISTENING ";     // TokenGate.ListeningMark in the engine
        private const int WordsKept = 6;

        private readonly Process _process;
        private readonly RollingLog _log;
        private readonly TaskCompletionSource<Uri> _listening = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<int> _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Queue<string> _lastErrors = new();
        private readonly Lock _gate = new();

        public Running(Process process, RollingLog log)
        {
            _process = process;
            _log = log;

            // Faulted when the engine goes without ever listening; nobody may be waiting by then.
            _listening.Task.ContinueWith(static task => _ = task.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);

            process.OutputDataReceived += (_, e) => Received(e.Data, error: false);
            process.ErrorDataReceived += (_, e) => Received(e.Data, error: true);
            process.EnableRaisingEvents = true;
            process.Exited += (_, _) => _ = Task.Run(HasExited);
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            if (process.HasExited)
            {
                _ = Task.Run(HasExited);
            }
        }

        public Task<Uri> Listening => _listening.Task;

        public Task<int> Exited => _exited.Task;

        public string LastWords
        {
            get
            {
                lock (_gate)
                {
                    return string.Join(' ', _lastErrors);
                }
            }
        }

        private void Received(string? line, bool error)
        {
            if (line is null)
            {
                return;
            }

            if (!error && line.StartsWith(ListeningMark, StringComparison.Ordinal))
            {
                if (Uri.TryCreate(line[ListeningMark.Length..].Trim(), UriKind.Absolute, out var address) && address.IsLoopback)
                {
                    _listening.TrySetResult(address);
                }

                return;
            }

            _log.Write(line);
            if (error)
            {
                lock (_gate)
                {
                    _lastErrors.Enqueue(line.Trim());
                    while (_lastErrors.Count > WordsKept)
                    {
                        _lastErrors.Dequeue();
                    }
                }
            }
        }

        private void HasExited()
        {
            int code;
            try
            {
                _process.WaitForExit();     // also waits for the last of its output to be read
                code = _process.ExitCode;
            }
            catch (InvalidOperationException)
            {
                code = -1;
            }

            _log.Write($"--- engine exited with code {code}");
            _listening.TrySetException(new EngineStartException("The engine exited before it was listening."));
            _exited.TrySetResult(code);
        }

        public void RequestStop()
        {
            try
            {
                _process.StandardInput.Close();
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
            {
                // Already gone, or its input already closed.
            }
        }

        public void Kill()
        {
            try
            {
                _process.Kill(entireProcessTree: true);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
            {
                // Already gone.
            }
        }

        public ValueTask DisposeAsync()
        {
            _process.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
