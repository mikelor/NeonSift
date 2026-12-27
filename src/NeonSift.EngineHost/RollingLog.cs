using System.Globalization;
using System.Text;

namespace NeonSift.EngineHost;

/// <summary>
/// The engine's output, kept in a file because an installed app has no dashboard to read it
/// in. One file that is set aside as <c>.previous</c> when it is full, so the two together
/// never take more than twice the limit. It stays on this machine, in the app's data folder.
/// </summary>
public sealed class RollingLog(string path, long limitBytes = 4 * 1024 * 1024) : IDisposable
{
    private readonly Lock _gate = new();
    private StreamWriter? _writer;
    private long _written = -1;
    private bool _failed;

    public string Path { get; } = path;

    /// <summary>Adds one line, stamped with the time. A log that cannot be written is given up on, never a reason to stop the engine.</summary>
    public void Write(string line)
    {
        lock (_gate)
        {
            if (_failed)
            {
                return;
            }

            try
            {
                if (_written < 0)
                {
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
                    _written = File.Exists(Path) ? new FileInfo(Path).Length : 0;
                }

                if (_written >= limitBytes)
                {
                    _writer?.Dispose();
                    _writer = null;
                    File.Move(Path, Path + ".previous", overwrite: true);
                    _written = 0;
                }

                _writer ??= new StreamWriter(new FileStream(Path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete), new UTF8Encoding(false))
                {
                    AutoFlush = true,
                };

                var stamped = string.Create(CultureInfo.InvariantCulture, $"{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss.fff}Z {line}");
                _writer.WriteLine(stamped);
                _written += Encoding.UTF8.GetByteCount(stamped) + 2;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _failed = true;
                _writer?.Dispose();
                _writer = null;
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _failed = true;
            _writer?.Dispose();
            _writer = null;
        }
    }
}
