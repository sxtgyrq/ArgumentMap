using System.Globalization;

namespace ArgumentMap.CudaObj;

public static class BatchSizeInput
{
    public const int Default = 40;
    public static int ParseLegacyInput(string? input) =>
        int.TryParse(input, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value > 0 ? value : 10
            : Default;
}
