using ArgumentMap.Contracts;
using ArgumentMap.Storage;

namespace ArgumentMap.Business;

public sealed class EmptyLineCleanupService(ILineRepository repository)
{
    public ServiceResult<EmptyLineCleanupResult> Clean(string owner) => repository.Transaction(state =>
    {
        if (!state.Accounts.TryGetValue(owner, out var account) || !account.EditAllRoad)
            return ServiceResult<EmptyLineCleanupResult>.Fail("PermissionDenied", "清理空线路需要 EditAllRoad 权限。");
        // Re-evaluate under the map transaction lock; a concurrently completed line must survive.
        var codes = state.Lines.Values.Where(l => l.Nodes.Length < 2).Select(l => l.Code).Order(StringComparer.Ordinal).ToArray();
        var removed = codes.ToHashSet(StringComparer.Ordinal);
        foreach (var code in codes) { state.Lines.Remove(code); state.DirtyLines.Remove(code); }
        state.PendingSegments.RemoveWhere(s => removed.Contains(s.LineCode));
        foreach (var key in state.Crosses.Keys.Where(k => removed.Contains(k.RoadCode1) || removed.Contains(k.RoadCode2)).ToArray()) state.Crosses.Remove(key);
        state.StaleCrosses.RemoveWhere(k => removed.Contains(k.RoadCode1) || removed.Contains(k.RoadCode2));
        state.CrossRecalculationMarks.RemoveWhere(k => removed.Contains(k.RoadCode1) || removed.Contains(k.RoadCode2));
        foreach (var key in state.LogicalNodePositions.Keys.Where(k => removed.Contains(k.RoadCode)).ToArray()) state.LogicalNodePositions.Remove(key);
        state.LogicalNodePositionRecalculationMarks.RemoveWhere(k => removed.Contains(k.RoadCode));
        var map = new MapAreaSnapshot(state.Lines.Values.OrderBy(l => l.Code).Select(l => l with { Nodes = l.Nodes.ToArray() }).ToArray(),
            state.LogicalNodes.Values.OrderBy(n => n.Code).Select(n => LogicalNodePositions.Snapshot(state,n) with { CanEdit=LogicalNodeService.CanEdit(state,n,owner) }).ToArray(), CrossTopology.Visible(state));
        return ServiceResult<EmptyLineCleanupResult>.Ok(new(codes,map), codes.Length == 0 ? "没有需要清理的空线路。" : $"已清理 {codes.Length} 条空线路（零个或一个节点），地图已刷新。");
    });
}
