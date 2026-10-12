using System.Reflection;

namespace DTranslate.Util;

internal static class AppVersion
{
    /// <summary>The version from Directory.Build.props, e.g. "0.5.0".</summary>
    public static string Current { get; } =
        typeof(AppVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            .Split('+')[0] ?? "?";
}
