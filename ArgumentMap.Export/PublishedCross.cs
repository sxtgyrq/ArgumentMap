namespace ArgumentMap.Export;

/// <summary>
/// Exact JSON member contract of the old ServerInfoModel.OssModel.DictCross.
/// The legacy coordinate names carry ArgumentMap grid X/Y, not geographic coordinates.
/// Percentages remain JSON numbers readable as the old double fields, without discarding stored decimal digits.
/// </summary>
public sealed record PublishedCross(
    string RoadCode1,
    string RoadCode2,
    double BDLongitude,
    double BDLatitude,
    int IsChanged,
    int CrossState,
    int RoadOrder1,
    int RoadOrder2,
    decimal Percent1,
    decimal Percent2)
{
    public static PublishedCross FromSource(ExportCross source) => new(
        source.RoadCode1, source.RoadCode2, source.X, source.Y,
        source.IsChanged, (int)source.CrossState, source.RoadOrder1, source.RoadOrder2,
        source.Percent1, source.Percent2);
}
