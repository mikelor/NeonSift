using System.Reflection;

namespace NeonSift.UI;

/// <summary>Lets hosts (web, MAUI) register this library's routable pages.</summary>
public static class UiAssembly
{
    public static Assembly Assembly => typeof(UiAssembly).Assembly;
}
