using System.Globalization;
using System.Resources;
using System.Windows.Markup;
using OpenPCManager.Core;

namespace OpenPCManager.App;

public static class Loc
{
    private static readonly ResourceManager Resources =
        new("OpenPCManager.App.Resources.Strings", typeof(Loc).Assembly);

    private static readonly CultureInfo SystemCulture = CultureInfo.CurrentUICulture;
    private static bool _pseudo;

    public static void Apply(string? language)
    {
        _pseudo = language == PseudoText.Code;
        var culture = language is null ? SystemCulture
            : CultureInfo.GetCultureInfo(_pseudo ? "en" : language);
        CultureInfo.CurrentUICulture = CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.CurrentCulture = CultureInfo.DefaultThreadCurrentCulture = culture;
    }

    public static string Get(string key)
    {
        var text = Resources.GetString(key, CultureInfo.CurrentUICulture) ?? key;
        return _pseudo ? PseudoText.Expand(text) : text;
    }

    public static string Format(string key, params object[] args) =>
        string.Format(CultureInfo.CurrentCulture, Get(key), args);
}

/// <summary>XAML: {l:T Nav_Home}. Windows are rebuilt on language change, so no live binding.</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class TExtension(string key) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider serviceProvider) => Loc.Get(key);
}
