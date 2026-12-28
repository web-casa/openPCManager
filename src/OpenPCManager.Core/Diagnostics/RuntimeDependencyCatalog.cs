namespace OpenPCManager.Core.Diagnostics;

/// <summary>
/// Safe remediation recommendation for a missing or mismatched DLL dependency.
/// Official runtimes point strictly to Microsoft <c>winget</c> package IDs and HTTPS Microsoft URLs;
/// unrecognized/private DLLs advise reinstalling the owning application (never loose DLL downloads).
/// </summary>
public sealed record RuntimeRecommendation(
    string Id,
    string DisplayName,
    string? WingetPackageId,
    string? OfficialDownloadUrl,
    string Guidance,
    bool IsPrivateAppDll);

/// <summary>
/// Offline catalog mapping well-known Windows runtime DLLs strictly to official Microsoft redistributables.
/// </summary>
public static class RuntimeDependencyCatalog
{
    public const string VcRedist2015To2022X64Id = "vcredist-2015-2022-x64";
    public const string VcRedist2015To2022X86Id = "vcredist-2015-2022-x86";
    public const string VcRedist2015To2022Arm64Id = "vcredist-2015-2022-arm64";
    public const string VcRedist2013X64Id = "vcredist-2013-x64";
    public const string VcRedist2013X86Id = "vcredist-2013-x86";
    public const string VcRedist2010X64Id = "vcredist-2010-x64";
    public const string VcRedist2010X86Id = "vcredist-2010-x86";
    public const string DirectXJune2010Id = "directx-june-2010";
    public const string EdgeWebView2Id = "webview2-runtime";
    public const string DotNetDesktopRuntimeX64Id = "dotnet-desktop-runtime-x64";
    public const string DotNetDesktopRuntimeX86Id = "dotnet-desktop-runtime-x86";
    public const string DotNetDesktopRuntimeArm64Id = "dotnet-desktop-runtime-arm64";
    public const string PrivateAppDllId = "private-app-dll";

    private const string VcRedistOfficialUrl = "https://learn.microsoft.com/en-us/cpp/windows/latest-supported-vc-redist";
    private const string DirectXOfficialUrl = "https://www.microsoft.com/en-us/download/details.aspx?id=35";
    private const string WebView2OfficialUrl = "https://developer.microsoft.com/en-us/microsoft-edge/webview2/";
    private const string DotNetOfficialUrl = "https://dotnet.microsoft.com/en-us/download/dotnet";

    private static readonly RuntimeRecommendation Vc2015To2022X64 = new(
        VcRedist2015To2022X64Id,
        "Microsoft Visual C++ 2015–2022 Redistributable (x64)",
        "Microsoft.VCRedist.2015+.x64",
        VcRedistOfficialUrl,
        "Install the official x64 Visual C++ 2015–2022 Redistributable via winget or Microsoft Learn. Never download loose DLL files.",
        IsPrivateAppDll: false);

    private static readonly RuntimeRecommendation Vc2015To2022X86 = new(
        VcRedist2015To2022X86Id,
        "Microsoft Visual C++ 2015–2022 Redistributable (x86)",
        "Microsoft.VCRedist.2015+.x86",
        VcRedistOfficialUrl,
        "Install the official x86 Visual C++ 2015–2022 Redistributable via winget or Microsoft Learn. Never download loose DLL files.",
        IsPrivateAppDll: false);

    private static readonly RuntimeRecommendation Vc2015To2022Arm64 = new(
        VcRedist2015To2022Arm64Id,
        "Microsoft Visual C++ 2015–2022 Redistributable (ARM64)",
        "Microsoft.VCRedist.2015+.arm64",
        VcRedistOfficialUrl,
        "Install the official ARM64 Visual C++ 2015–2022 Redistributable via winget or Microsoft Learn. Never download loose DLL files.",
        IsPrivateAppDll: false);

    private static readonly RuntimeRecommendation Vc2013X64 = new(
        VcRedist2013X64Id,
        "Microsoft Visual C++ 2013 Redistributable (x64)",
        "Microsoft.VCRedist.2013.x64",
        VcRedistOfficialUrl,
        "Install the official x64 Visual C++ 2013 Redistributable via winget or Microsoft Learn. Never download loose DLL files.",
        IsPrivateAppDll: false);

    private static readonly RuntimeRecommendation Vc2013X86 = new(
        VcRedist2013X86Id,
        "Microsoft Visual C++ 2013 Redistributable (x86)",
        "Microsoft.VCRedist.2013.x86",
        VcRedistOfficialUrl,
        "Install the official x86 Visual C++ 2013 Redistributable via winget or Microsoft Learn. Never download loose DLL files.",
        IsPrivateAppDll: false);

    private static readonly RuntimeRecommendation Vc2010X64 = new(
        VcRedist2010X64Id,
        "Microsoft Visual C++ 2010 Redistributable (x64)",
        "Microsoft.VCRedist.2010.x64",
        VcRedistOfficialUrl,
        "Install the official x64 Visual C++ 2010 Redistributable via winget or Microsoft Learn. Never download loose DLL files.",
        IsPrivateAppDll: false);

    private static readonly RuntimeRecommendation Vc2010X86 = new(
        VcRedist2010X86Id,
        "Microsoft Visual C++ 2010 Redistributable (x86)",
        "Microsoft.VCRedist.2010.x86",
        VcRedistOfficialUrl,
        "Install the official x86 Visual C++ 2010 Redistributable via winget or Microsoft Learn. Never download loose DLL files.",
        IsPrivateAppDll: false);

    private static readonly RuntimeRecommendation DirectXJune2010 = new(
        DirectXJune2010Id,
        "DirectX End-User Runtime (June 2010)",
        "Microsoft.DirectX",
        DirectXOfficialUrl,
        "Install the official DirectX End-User Runtime (June 2010) from Microsoft Download Center or via winget. Never download loose DLL files.",
        IsPrivateAppDll: false);

    private static readonly RuntimeRecommendation EdgeWebView2 = new(
        EdgeWebView2Id,
        "Microsoft Edge WebView2 Runtime",
        "Microsoft.EdgeWebView2Runtime",
        WebView2OfficialUrl,
        "Install the official Microsoft Edge WebView2 Runtime via winget or Microsoft Developer portal. Never download loose DLL files.",
        IsPrivateAppDll: false);

    private static readonly RuntimeRecommendation DotNetX64 = new(
        DotNetDesktopRuntimeX64Id,
        ".NET Desktop Runtime (x64)",
        "Microsoft.DotNet.DesktopRuntime.8",
        DotNetOfficialUrl,
        "Install the matching major version of the official x64 .NET Desktop Runtime from Microsoft. Never download loose DLL files.",
        IsPrivateAppDll: false);

    private static readonly RuntimeRecommendation DotNetX86 = new(
        DotNetDesktopRuntimeX86Id,
        ".NET Desktop Runtime (x86)",
        "Microsoft.DotNet.DesktopRuntime.8",
        DotNetOfficialUrl,
        "Install the matching major version of the official x86 .NET Desktop Runtime from Microsoft. Never download loose DLL files.",
        IsPrivateAppDll: false);

    private static readonly RuntimeRecommendation DotNetArm64 = new(
        DotNetDesktopRuntimeArm64Id,
        ".NET Desktop Runtime (ARM64)",
        "Microsoft.DotNet.DesktopRuntime.8",
        DotNetOfficialUrl,
        "Install the matching major version of the official ARM64 .NET Desktop Runtime from Microsoft. Never download loose DLL files.",
        IsPrivateAppDll: false);

    private static readonly RuntimeRecommendation[] AllKnown =
    [
        Vc2015To2022X64,
        Vc2015To2022X86,
        Vc2015To2022Arm64,
        Vc2013X64,
        Vc2013X86,
        Vc2010X64,
        Vc2010X86,
        DirectXJune2010,
        EdgeWebView2,
        DotNetX64,
        DotNetX86,
        DotNetArm64,
    ];

    /// <summary>Returns all official Microsoft runtime recommendations in the catalog.</summary>
    public static IReadOnlyList<RuntimeRecommendation> GetAllKnownRuntimes() => AllKnown;

    /// <summary>Returns the runtime hint identifier if <paramref name="dllName"/> matches a known Microsoft runtime DLL.</summary>
    public static string? FindHintId(string dllName, PeArchitecture architecture = PeArchitecture.X64) =>
        TryResolveKnownRuntime(dllName, architecture)?.Id;

    /// <summary>
    /// Resolves a DLL name to either an official Microsoft runtime recommendation or a private-application DLL
    /// recommendation advising the user to reinstall the owning application.
    /// </summary>
    public static RuntimeRecommendation Resolve(string dllName, PeArchitecture architecture = PeArchitecture.X64)
    {
        var known = TryResolveKnownRuntime(dllName, architecture);
        if (known is not null)
        {
            return known;
        }

        var safeName = string.IsNullOrWhiteSpace(dllName) ? "this DLL" : dllName.Trim();
        return new RuntimeRecommendation(
            PrivateAppDllId,
            "Private Application DLL",
            WingetPackageId: null,
            OfficialDownloadUrl: null,
            Guidance: $"'{safeName}' is not a known shared Microsoft runtime component. Reinstall the owning application or run its repair option; do not download loose DLL files from third-party websites.",
            IsPrivateAppDll: true);
    }

    /// <summary>Attempts to match <paramref name="dllName"/> against known shared Microsoft runtime DLL families.</summary>
    public static RuntimeRecommendation? TryResolveKnownRuntime(string dllName, PeArchitecture architecture = PeArchitecture.X64)
    {
        if (string.IsNullOrWhiteSpace(dllName))
        {
            return null;
        }

        var name = dllName.Trim().ToLowerInvariant();

        if (StartsWithAny(name, "vcruntime140", "msvcp140", "concrt140", "vccorlib140"))
        {
            return architecture switch
            {
                PeArchitecture.X86 => Vc2015To2022X86,
                PeArchitecture.Arm64 => Vc2015To2022Arm64,
                _ => Vc2015To2022X64,
            };
        }

        if (StartsWithAny(name, "msvcr120", "msvcp120", "vcomp120"))
        {
            return architecture == PeArchitecture.X86 ? Vc2013X86 : Vc2013X64;
        }

        if (StartsWithAny(name, "msvcr100", "msvcp100"))
        {
            return architecture == PeArchitecture.X86 ? Vc2010X86 : Vc2010X64;
        }

        if (StartsWithAny(name, "d3dx9_", "xinput1_3", "xaudio2_7", "d3dcompiler_43"))
        {
            return DirectXJune2010;
        }

        if (name.StartsWith("webview2loader", StringComparison.Ordinal))
        {
            return EdgeWebView2;
        }

        if (name is "hostfxr.dll" or "hostpolicy.dll" or "coreclr.dll")
        {
            return architecture switch
            {
                PeArchitecture.X86 => DotNetX86,
                PeArchitecture.Arm64 => DotNetArm64,
                _ => DotNetX64,
            };
        }

        return null;
    }

    private static bool StartsWithAny(string value, params ReadOnlySpan<string> prefixes)
    {
        foreach (var prefix in prefixes)
        {
            if (value.StartsWith(prefix, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
