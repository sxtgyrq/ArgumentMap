using ArgumentMap.Contracts;

namespace WpfArgumentMap;

public sealed partial class CoordinateMapView
{
    private IEmptyLineCleanupClient? cleanupClient;
    private bool cleanupBusy;
    public async Task<bool> CleanEmptyLinesAsync()
    {
        if (IsSaving) return false;
        if (LocationBlockedReason is not null)
        {
            ClipboardNotice("请先保存或取消当前绘制、落点、移动或粘贴操作，再清理空线路；当前草稿已保留。");
            return false;
        }
        if (cleanupClient is null) { ClipboardNotice("当前连接不支持清理空线路，请更新 Server。"); return false; }
        StopMapNavigation();
        cleanupBusy = true; ClipboardNotice("正在清理零个或一个节点的空线路…");
        try
        {
            var result = await cleanupClient.CleanEmptyLinesAsync();
            if (!result.Success || result.Data is null) { ClipboardNotice(result.Message); return false; }
            editor.Cancel(); logicalNodes.Leave(); crossEditor.LeaveSelection();
            editor.ReplaceLines(result.Data.Map.Lines);
            crossEditor.ReplaceCrosses(result.Data.Map.Crosses);
            logicalNodes.ReplaceNodes(result.Data.Map.LogicalNodes);
            areaMoveAction = crossAction = flowImportAction = false;
            ClipboardNotice(result.Message); return true;
        }
        finally { cleanupBusy = false; Refresh(); }
    }
}
