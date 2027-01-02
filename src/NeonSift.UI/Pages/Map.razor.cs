using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging;

namespace NeonSift.UI.Pages;

/// <summary>What the Map screen writes to the log. Never where the map is, or which photo: only what was tried.</summary>
public partial class Map
{
    [Inject]
    private ILogger<Map> Logger { get; set; } = default!;

    private void Report(string what, Exception ex) => LogFailed(Logger, what, ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{What}")]
    private static partial void LogFailed(ILogger logger, string what, Exception ex);
}
