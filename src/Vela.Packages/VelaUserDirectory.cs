namespace Vela.Packages;

/// <summary>Locates the per-user files of the toolchain: trust records, package cache, settings and credentials.</summary>
public static class VelaUserDirectory
{
    /// <summary>Environment variable that replaces <c>~/.vela</c>, for example in CI jobs and tests.</summary>
    public const string HomeVariable = "VELA_HOME";

    /// <summary>Gets <c>VELA_HOME</c> when set, otherwise <c>~/.vela</c>.</summary>
    public static string Location => Environment.GetEnvironmentVariable(HomeVariable) is { Length: > 0 } home
        ? Path.GetFullPath(home)
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".vela");
}
