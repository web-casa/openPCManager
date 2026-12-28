using System.Globalization;
using System.Text.RegularExpressions;

namespace OpenPCManager.Core.Updates;

public enum AppUpdateCheckStatus
{
    DisabledOffline,
    UpToDate,
    UpdateAvailable,
    Failed,
    Cancelled,
}

public sealed record AppReleaseAsset(
    string Name,
    long SizeBytes,
    string? Sha256Digest);

public sealed record AppUpdateCheckResult(
    AppUpdateCheckStatus Status,
    string CurrentVersion,
    string? LatestVersion,
    string? ReleasePageUrl,
    string? ReleaseNotesSummary,
    IReadOnlyList<AppReleaseAsset> Assets,
    string? Error = null);

public interface IAppUpdateChecker
{
    /// <summary>
    /// Checks for a newer official release. When <paramref name="allowOnlineCheck"/> is <see langword="false"/>
    /// (the default), immediately returns <see cref="AppUpdateCheckStatus.DisabledOffline"/> with zero network traffic.
    /// </summary>
    Task<AppUpdateCheckResult> CheckForUpdatesAsync(
        bool allowOnlineCheck = false,
        CancellationToken cancel = default);
}

public static class AppUpdatePolicy
{
    public const string OfficialReleasesApiUrl = "https://api.github.com/repos/web-casa/openPCManager/releases/latest";
    public const string OfficialReleasesHost = "github.com";
    public const string OfficialReleasesPathPrefix = "/web-casa/openPCManager/releases/";
    public const int MaxResponseBytes = 512 * 1024;
    public const int MaxReleaseNotesSummaryLength = 2000;
    public const int MaxAssets = 64;

    /// <summary>
    /// Validates that a release page URL strictly points to HTTPS on github.com under the official
    /// openPCManager releases path, with no userinfo, custom port, or traversal segments.
    /// </summary>
    public static bool IsSafeReleasePageUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return false;
        }

        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (uri.IsLoopback
            || !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrEmpty(uri.UserInfo)
            || (!uri.IsDefaultPort && uri.Port != 443)
            || !string.Equals(uri.Host, OfficialReleasesHost, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var path = uri.AbsolutePath;
        if (!path.StartsWith(OfficialReleasesPathPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var unescapedPath = Uri.UnescapeDataString(path);
        return !unescapedPath.Contains('\\', StringComparison.Ordinal)
            && !unescapedPath.Split('/').Any(seg => seg is "." or "..");
    }
}

public readonly record struct SemVer(
    int Major,
    int Minor,
    int Patch,
    string? PreRelease,
    string? BuildMetadata) : IComparable<SemVer>
{
    public bool IsPreRelease => !string.IsNullOrEmpty(PreRelease);

    public int CompareTo(SemVer other) => SemVerComparer.Compare(this, other);

    public override string ToString()
    {
        var core = string.Create(CultureInfo.InvariantCulture, $"{Major}.{Minor}.{Patch}");
        if (!string.IsNullOrEmpty(PreRelease))
        {
            core += "-" + PreRelease;
        }

        if (!string.IsNullOrEmpty(BuildMetadata))
        {
            core += "+" + BuildMetadata;
        }

        return core;
    }
}

/// <summary>
/// Strict SemVer 2.0.0 parser and precedence comparer (accepting an optional single leading 'v'/'V').
/// Build metadata is parsed and validated, then ignored during precedence comparison.
/// </summary>
public static partial class SemVerComparer
{
    [GeneratedRegex(
        @"^[vV]?(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?$",
        RegexOptions.CultureInvariant)]
    private static partial Regex SemVerRegex();

    [GeneratedRegex(@"^\d+$", RegexOptions.CultureInvariant)]
    private static partial Regex NumericIdentifierRegex();

    public static bool TryParse(string? value, out SemVer version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var match = SemVerRegex().Match(value.Trim());
        if (!match.Success)
        {
            return false;
        }

        if (!int.TryParse(match.Groups[1].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var major)
            || !int.TryParse(match.Groups[2].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var minor)
            || !int.TryParse(match.Groups[3].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var patch))
        {
            return false;
        }

        string? preRelease = match.Groups[4].Success ? match.Groups[4].Value : null;
        if (preRelease is not null)
        {
            foreach (var id in preRelease.Split('.'))
            {
                // SemVer 2.0.0 §9: numeric prerelease identifiers must not include leading zeroes.
                if (id.Length > 1 && id[0] == '0' && NumericIdentifierRegex().IsMatch(id))
                {
                    return false;
                }
            }
        }

        string? buildMetadata = match.Groups[5].Success ? match.Groups[5].Value : null;
        version = new SemVer(major, minor, patch, preRelease, buildMetadata);
        return true;
    }

    public static int Compare(SemVer left, SemVer right)
    {
        var cmp = left.Major.CompareTo(right.Major);
        if (cmp != 0)
        {
            return cmp;
        }

        cmp = left.Minor.CompareTo(right.Minor);
        if (cmp != 0)
        {
            return cmp;
        }

        cmp = left.Patch.CompareTo(right.Patch);
        if (cmp != 0)
        {
            return cmp;
        }

        var leftPre = left.PreRelease;
        var rightPre = right.PreRelease;
        if (string.IsNullOrEmpty(leftPre) && string.IsNullOrEmpty(rightPre))
        {
            return 0;
        }

        // SemVer 2.0.0 §11.3: a pre-release version has lower precedence than a normal version.
        if (string.IsNullOrEmpty(leftPre))
        {
            return 1;
        }

        if (string.IsNullOrEmpty(rightPre))
        {
            return -1;
        }

        var leftParts = leftPre.Split('.');
        var rightParts = rightPre.Split('.');
        var count = Math.Min(leftParts.Length, rightParts.Length);
        for (var i = 0; i < count; i++)
        {
            var lp = leftParts[i];
            var rp = rightParts[i];
            var lNum = NumericIdentifierRegex().IsMatch(lp);
            var rNum = NumericIdentifierRegex().IsMatch(rp);

            if (lNum && rNum)
            {
                // Compare arbitrarily long numeric identifiers without overflow.
                cmp = lp.Length.CompareTo(rp.Length);
                if (cmp == 0)
                {
                    cmp = string.CompareOrdinal(lp, rp);
                }
            }
            else if (lNum != rNum)
            {
                // Numeric identifiers always have lower precedence than non-numeric identifiers.
                cmp = lNum ? -1 : 1;
            }
            else
            {
                cmp = string.CompareOrdinal(lp, rp);
            }

            if (cmp != 0)
            {
                return cmp;
            }
        }

        return leftParts.Length.CompareTo(rightParts.Length);
    }

    public static bool TryCompare(string? left, string? right, out int comparison)
    {
        comparison = 0;
        if (!TryParse(left, out var leftVer) || !TryParse(right, out var rightVer))
        {
            return false;
        }

        comparison = Compare(leftVer, rightVer);
        return true;
    }

    public static int Compare(string left, string right)
    {
        if (!TryParse(left, out var leftVer))
        {
            throw new FormatException($"Invalid semantic version '{left}'.");
        }

        if (!TryParse(right, out var rightVer))
        {
            throw new FormatException($"Invalid semantic version '{right}'.");
        }

        return Compare(leftVer, rightVer);
    }

    public static bool IsNewer(string? candidate, string? current) =>
        TryCompare(candidate, current, out var comparison) && comparison > 0;
}
