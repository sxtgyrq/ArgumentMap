using System.Globalization;
using System.Windows;

namespace WpfArgumentMap;

internal sealed record MapLocationRequest(string? LogicalNodeCode, Point? Coordinates)
{
    internal static bool TryParseCode(string? text, out MapLocationRequest? request, out string error)
    {
        request = null;
        var code = text?.Trim().ToUpperInvariant();
        if (string.IsNullOrEmpty(code))
        {
            error = "请输入完整的 LN 编码。";
            return false;
        }

        request = new(code, null);
        error = "";
        return true;
    }

    internal static bool TryParseCoordinates(string? x, string? y, out MapLocationRequest? request, out string error)
    {
        request = null;
        if (!TryCoordinate(x, out var parsedX) || !TryCoordinate(y, out var parsedY))
        {
            error = "X 和 Y 都需要填写数字；小数请使用小数点，例如 18001.5。";
            return false;
        }

        if (parsedX < 0 || parsedX > 500_000 || parsedY < 0 || parsedY > 500_000)
        {
            error = "X 和 Y 的范围都是 0–500000，请检查坐标。";
            return false;
        }

        request = new(null, new Point((double)parsedX, (double)parsedY));
        error = "";
        return true;
    }

    private static bool TryCoordinate(string? text, out decimal value) => decimal.TryParse(
        text?.Trim(), NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
        CultureInfo.InvariantCulture, out value);
}
