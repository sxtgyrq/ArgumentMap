using ArgumentMap.Contracts;

namespace ArgumentMap.Export;

public sealed record ExportSnapshot(int SchemaVersion, DateTimeOffset CapturedAtUtc,
    ExportLine[] Lines, ExportCross[] Crosses, ExportLogicalNode[] LogicalNodes, ExportPosition[] Positions);

public sealed record ExportLine(string RoadCode, string Owner, bool IsLocked, int IsChanged,
    long Version, LineProperties Properties, ExportLineNode[] Nodes);

public sealed record ExportLineNode(int Order, int X, int Y, int IsChanged);

public sealed record ExportCross(string RoadCode1, string RoadCode2, int X, int Y,
    int RoadOrder1, int RoadOrder2, decimal Percent1, decimal Percent2,
    long RoadVersion1, long RoadVersion2, CrossState CrossState, long Version, int IsChanged);

public sealed record ExportLogicalNode(string LogicPositionID, string Owner, long Version,
    decimal X, decimal Y, int SideLength, LogicalNodeProperties Properties);

public sealed record ExportPosition(string LogicPositionID, string RoadCode, int RoadOrder,
    decimal RoadPercent, decimal X, decimal Y, long RoadVersion, int IsChanged);
