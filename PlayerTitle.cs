using System.Text.RegularExpressions;

namespace VideoWall115;

internal static partial class PlayerTitle
{
    internal static string FileName(string title)
    {
        var name = PlatformSuffix().Replace(title.Trim(), "").TrimEnd();
        return name.Length == 0 ? title : name;
    }

    [GeneratedRegex("""[\s_|｜—–-]+115(?:生活|网盘)(?:\s*[(（]\s*曾用名\s*[“"‘']?115网盘[”"’']?\s*[)）])?(?:[\s_|｜—–-]*数字生活平台)?\s*\z""",
        RegexOptions.CultureInvariant)]
    private static partial Regex PlatformSuffix();
}
