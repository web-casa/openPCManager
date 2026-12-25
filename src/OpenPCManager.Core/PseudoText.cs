using System.Text;

namespace OpenPCManager.Core;

/// <summary>Lengthens UI text by about 40% to expose layouts that cannot take German.</summary>
public static class PseudoText
{
    public const string Code = "pseudo";

    public static string Expand(string text)
    {
        var padding = new StringBuilder();
        for (var i = 0; i < (int)Math.Ceiling(text.Length * 0.4); i++)
        {
            padding.Append(i % 5 == 4 ? ' ' : '~');
        }

        return $"[{text} {padding.ToString().TrimEnd()}]";
    }
}
