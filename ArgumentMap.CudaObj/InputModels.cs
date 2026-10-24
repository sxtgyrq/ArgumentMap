using System.Text.Json.Serialization;

namespace ArgumentMap.CudaObj;

public sealed class MapValidationException : Exception
{
    public IReadOnlyList<string> Issues { get; }
    public MapValidationException(string issue) : this(new[] { issue }) { }
    public MapValidationException(IReadOnlyList<string> issues)
        : base("地图文件校验失败：" + string.Join("；", issues)) => Issues = issues;
}

public sealed record PublishedMap(PublishedRoad[] Roads, PublishedPosition[] Positions,
    PublishedCross[] Crosses, string ManifestSha256 = "")
{
    public PublishedUnsegmentedLine[] LinesWithoutSegments { get; init; } = [];
    // null identifies older exports, which do not contain excluded Cross diagnostics.
    public PublishedCross[]? RoadStartCrosses { get; init; }
}

// Export keeps zero/one-node lines in the manifest because they have no road files.
public sealed record PublishedUnsegmentedLine(string RoadCode, int? X, int? Y);

public sealed record PublishedRoad
{
    [JsonRequired] public string RoadCode { get; init; } = "";
    [JsonRequired] public int RoadOrder { get; init; }
    [JsonRequired] public int StartX { get; init; }
    [JsonRequired] public int StartY { get; init; }
    [JsonRequired] public int EndX { get; init; }
    [JsonRequired] public int EndY { get; init; }
    [JsonRequired] public string Owner { get; init; } = "";
    [JsonRequired] public bool IsLocked { get; init; }
    [JsonRequired] public int IsChanged { get; init; }
    [JsonRequired] public long Version { get; init; }
    [JsonRequired] public int StartNodeIsChanged { get; init; }
    [JsonRequired] public int EndNodeIsChanged { get; init; }
    [JsonRequired] public string RoadName { get; init; } = "";
    [JsonRequired] public string RoadDetail { get; init; } = "";
    [JsonRequired] public int Speed { get; init; } = 100;
    [JsonRequired] public int PassInDirection { get; init; } = 1;
    [JsonRequired] public int PassInOpposeDirection { get; init; }
    [JsonRequired] public PublishedCross[] Cross1 { get; init; } = [];
    [JsonRequired] public PublishedCross[] Cross2 { get; init; } = [];
    [JsonRequired] public PublishedPosition[] PassLogicalNodes { get; init; } = [];
}

public sealed record PublishedCross(
    [property: JsonRequired] string RoadCode1,
    [property: JsonRequired] string RoadCode2,
    [property: JsonRequired] decimal BDLongitude,
    [property: JsonRequired] decimal BDLatitude,
    [property: JsonRequired] int IsChanged,
    [property: JsonRequired] int CrossState,
    [property: JsonRequired] int RoadOrder1,
    [property: JsonRequired] int RoadOrder2,
    [property: JsonRequired] decimal Percent1,
    [property: JsonRequired] decimal Percent2);

public sealed record PublishedPosition
{
    [JsonRequired] public string LogicPositionID { get; init; } = "";
    [JsonRequired] public string RoadCode { get; init; } = "";
    [JsonRequired] public int RoadOrder { get; init; }
    [JsonRequired] public decimal RoadPercent { get; init; }
    [JsonRequired] public decimal PositionX { get; init; }
    [JsonRequired] public decimal PositionY { get; init; }
    [JsonRequired] public long RoadVersion { get; init; }
    [JsonRequired] public int IsChanged { get; init; } = 1;
    [JsonRequired] public string Owner { get; init; } = "";
    [JsonRequired] public long Version { get; init; }
    [JsonRequired] public decimal CenterX { get; init; }
    [JsonRequired] public decimal CenterY { get; init; }
    [JsonRequired] public int SideLength { get; init; }
    [JsonRequired] public string Value { get; init; } = "";
    [JsonRequired] public string Info { get; init; } = "";
    [JsonRequired] public string LogicLanguage { get; init; } = "";
    [JsonRequired] public string OperandKind { get; init; } = "Custom";
}
