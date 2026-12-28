namespace OpenPCManager.Core.Scan;

/// <summary>Localization keys explaining why a rule is cleanable, how recovery works, and what stays untouched.</summary>
public sealed record RuleExplanation(
    string WhyCleanableKey,
    string RecoveryKey,
    IReadOnlyList<string> ProtectedKeys);

/// <summary>Maps cleanup rules to truthful, plain-language explanation keys without overclaiming recovery.</summary>
public static class RuleExplanationCatalog
{
    public static RuleExplanation Resolve(string ruleId, Risk risk, CleanAction action, bool needsNetwork)
    {
        var recoveryKey = action == CleanAction.Quarantine
            ? "Explain_Recovery_Quarantine"
            : needsNetwork
                ? "Explain_Recovery_Redownload"
                : "Explain_Recovery_Regenerate";

        var id = (ruleId ?? string.Empty).Trim().ToLowerInvariant();

        if (id.StartsWith("browser.", StringComparison.Ordinal))
        {
            return new(
                "Explain_Why_BrowserCache",
                recoveryKey,
                ["Explain_Prot_Bookmarks", "Explain_Prot_Passwords", "Explain_Prot_History", "Explain_Prot_SignIns"]);
        }

        if (id == "windows.temp")
        {
            return new(
                "Explain_Why_WindowsTemp",
                recoveryKey,
                ["Explain_Prot_PersonalFiles", "Explain_Prot_InstalledApps", "Explain_Prot_SystemSettings"]);
        }

        if (id == "windows.thumbnails")
        {
            return new(
                "Explain_Why_Thumbnails",
                recoveryKey,
                ["Explain_Prot_Originals", "Explain_Prot_PersonalFiles", "Explain_Prot_SystemSettings"]);
        }

        if (id == "windows.crashdumps" || id.StartsWith("app.windows.wer.", StringComparison.Ordinal))
        {
            return new(
                "Explain_Why_CrashReports",
                recoveryKey,
                ["Explain_Prot_PersonalFiles", "Explain_Prot_InstalledApps", "Explain_Prot_SystemSettings"]);
        }

        if (id.StartsWith("dev.", StringComparison.Ordinal))
        {
            return new(
                needsNetwork ? "Explain_Why_DevPackageCache" : "Explain_Why_DevToolCache",
                recoveryKey,
                ["Explain_Prot_SourceCode", "Explain_Prot_GitRepos", "Explain_Prot_AppSettings"]);
        }

        if (id.StartsWith("app.", StringComparison.Ordinal) && id.EndsWith(".logs", StringComparison.Ordinal))
        {
            return new(
                "Explain_Why_AppLogs",
                recoveryKey,
                ["Explain_Prot_ChatHistory", "Explain_Prot_SignIns", "Explain_Prot_PersonalFiles"]);
        }

        if (id.StartsWith("app.", StringComparison.Ordinal))
        {
            return new(
                "Explain_Why_AppCache",
                recoveryKey,
                ["Explain_Prot_UserData", "Explain_Prot_SignIns", "Explain_Prot_AppSettings"]);
        }

        return new(
            "Explain_Why_GenericCache",
            recoveryKey,
            ["Explain_Prot_PersonalFiles", "Explain_Prot_SignIns", "Explain_Prot_InstalledApps"]);
    }
}
