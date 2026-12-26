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
    private static CultureInfo _applied = SystemCulture;

    public static void Apply(string? language)
    {
        _pseudo = language == PseudoText.Code;
        var culture = language is null ? SystemCulture
            : CultureInfo.GetCultureInfo(_pseudo ? "en" : language);
        _applied = culture;
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.DefaultThreadCurrentCulture = culture;
        Use();
    }

    /// <summary>
    /// Puts the chosen language on the current thread again. .NET carries the culture along with
    /// an await, so what runs after background work would otherwise speak the language that was
    /// chosen when the work started.
    /// </summary>
    public static void Use()
    {
        CultureInfo.CurrentUICulture = _applied;
        CultureInfo.CurrentCulture = _applied;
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
