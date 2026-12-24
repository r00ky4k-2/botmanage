using System.Globalization;
using System.Text.RegularExpressions;

namespace BotManage.UpdateVerification;

public static class ReleaseVersion
{
    private static readonly Regex Pattern = new(
        @"\A(0|[1-9][0-9]{0,5})\.(0|[1-9][0-9]{0,5})\.(0|[1-9][0-9]{0,5})\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    public static Version Parse(string? text)
    {
        if (text is null || !Pattern.IsMatch(text)) throw new InvalidDataException("Invalid version.");
        var parts = text.Split('.').Select(x => int.Parse(x, CultureInfo.InvariantCulture)).ToArray();
        return new Version(parts[0], parts[1], parts[2]);
    }
}
