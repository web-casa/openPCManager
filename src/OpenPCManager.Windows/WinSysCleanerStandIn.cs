namespace FluentCleaner.Services;

/// <summary>
/// FluentCleaner's detection asks its Windows disk-cleanup component whether a handler works.
/// That component deletes, and is not part of this build: no such entry counts as installed.
/// </summary>
internal static class WinSysCleaner
{
    public static bool Works(string handler) => false;
}
