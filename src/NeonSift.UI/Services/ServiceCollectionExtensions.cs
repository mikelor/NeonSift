using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NeonSift.Presentation;

namespace NeonSift.UI.Services;

/// <summary>Registration for hosts (web, MAUI).</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>Adds what the shared screens need beyond an <c>INeonSiftClient</c>.</summary>
    public static IServiceCollection AddNeonSiftUi(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<LibraryWatcher>();
        services.AddScoped<MapAnswer>();
        return services;
    }
}
