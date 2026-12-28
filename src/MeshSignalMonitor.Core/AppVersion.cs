using System.Reflection;

namespace MeshSignalMonitor;

public static class AppVersion
{
    /// <summary>"v1.2.3" for a released build, "dev" for one built from source.</summary>
    public static string Text { get; } = Describe(typeof(AppVersion).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);

    public static string Describe(string? version)
    {
        version = version?.Split('+')[0]; // drop any build details
        return string.IsNullOrEmpty(version) || version.EndsWith("-dev", StringComparison.Ordinal) ? "dev" : "v" + version;
    }
}
