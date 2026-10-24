using ArgumentMap.CudaObj;

namespace WpfArgumentMap;

// Owned by the main window, so closing a path dialog does not discard loaded results.
internal sealed class PathDisplaySession
{
    internal string MapDirectory { get; set; } = @"E:\DB\DBPublish";
    internal string ResultDirectory { get; set; } = @"E:\DB\DBPublish";
    internal CalculatedPaths? Paths { get; set; }
    internal int SourceRow { get; set; } = -1;
    internal int TargetRow { get; set; } = -1;
}
