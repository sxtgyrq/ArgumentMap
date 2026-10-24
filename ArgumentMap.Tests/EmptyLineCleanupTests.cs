using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using ArgumentMap.Business;
using ArgumentMap.Contracts;
using ArgumentMap.Server;
using ArgumentMap.Storage;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MySqlConnector;
using WpfArgumentMap;

namespace ArgumentMap.Tests;

[TestClass]
public sealed class EmptyLineCleanupTests
{
    private static void Seed(ILineRepository repo) => repo.Transaction(s =>
    {
        s.Lines.Add("AAAAAAAAAA",new("AAAAAAAAAA","other",true,0,[]));
        s.Lines.Add("BBBBBBBBBB",new("BBBBBBBBBB","other",false,0,[new("BBBBBBBBBB",0,10,10)]));
        s.Lines.Add("CCCCCCCCCC",new("CCCCCCCCCC","other",false,0,[new("CCCCCCCCCC",0,100,100),new("CCCCCCCCCC",1,110,100)]));
        s.DirtyLines.UnionWith(["AAAAAAAAAA","BBBBBBBBBB","CCCCCCCCCC"]);
        s.PendingSegments.Add(("CCCCCCCCCC",0));
        return true;
    });

    [TestMethod, TestCategory("Unit")]
    public void PermissionRequired_ZeroAndOneRemoved_TwoRetained_RepeatIsNoOp()
    {
        var repo=new InMemoryLineRepository(); Seed(repo);var service=new EmptyLineCleanupService(repo);
        var before=LogicalNodeMySqlTests.Snapshot(repo);
        Assert.AreEqual("PermissionDenied",service.Clean("admin").Code);
        Assert.AreEqual(before,LogicalNodeMySqlTests.Snapshot(repo));
        new LoginService(repo).CreateUser(new("admin","test-password"));
        var result=service.Clean("admin");Assert.IsTrue(result.Success,result.Message);
        CollectionAssert.AreEqual(new[]{"AAAAAAAAAA","BBBBBBBBBB"},result.Data!.DeletedCodes);
        Assert.AreEqual("CCCCCCCCCC",result.Data.Map.Lines.Single().Code);
        Assert.IsTrue(repo.Transaction(s=>s.PendingSegments.Contains(("CCCCCCCCCC",0))&&s.DirtyLines.SetEquals(["CCCCCCCCCC"])));
        Assert.AreEqual(0,service.Clean("admin").Data!.DeletedCodes.Length);
    }

    [TestMethod, TestCategory("Http")]
    public async Task HttpAuthenticationPermissions_NoUndo_IncludingOtherOwnerAndLockedEmptyLine()
    {
        var repo=new InMemoryLineRepository();Seed(repo);
        await using var server=await LocalLineServer.StartAsync(repository:repo);
        using var http=new HttpClient{BaseAddress=server.BaseAddress};
        var admin=await TestLogin.ClientAsync(http,server,"admin");var other=await TestLogin.ClientAsync(http,server,"other");
        var before=MapUndoTests.Content(repo);
        using(var response=await http.PostAsJsonAsync("CleanEmptyLines",new SessionRequest("admin","bad")))Assert.AreEqual(HttpStatusCode.Unauthorized,response.StatusCode);
        Assert.AreEqual("PermissionDenied",(await other.CleanEmptyLinesAsync()).Code);
        Assert.AreEqual(before,MapUndoTests.Content(repo));
        Assert.AreEqual(2,(await admin.CleanEmptyLinesAsync()).Data!.DeletedCodes.Length);
        Assert.AreEqual(0,(await admin.CleanEmptyLinesAsync()).Data!.DeletedCodes.Length);
        Assert.AreEqual("NothingToUndo",(await admin.UndoAsync()).Code);
        Assert.AreEqual(1,repo.Transaction(s=>s.Lines.Count));
    }

    [TestMethod, TestCategory("MySql")]
    public Task MySqlFailureRollsBack_CleanupPersistsAfterRestartWithoutUndo()=>LogicalNodeMySqlTests.Isolated(async settings=>
    {
        var repo=new MySqlLineRepository(settings);Seed(repo);
        await using var server=await LocalLineServer.StartAsync(repository:repo);
        using var http=new HttpClient{BaseAddress=server.BaseAddress};var admin=await TestLogin.ClientAsync(http,server,"admin");
        var before=LogicalNodeMySqlTests.Snapshot(repo);var content=MapUndoTests.Content(repo);
        LogicalNodeMySqlTests.Sql(settings,"CREATE TRIGGER FailEmptyCleanup BEFORE DELETE ON `Lines` FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='cleanup fault'");
        Assert.IsFalse((await admin.CleanEmptyLinesAsync()).Success);
        Assert.AreEqual(before,LogicalNodeMySqlTests.Snapshot(repo));
        LogicalNodeMySqlTests.Sql(settings,"DROP TRIGGER FailEmptyCleanup");
        var result=await admin.CleanEmptyLinesAsync();Assert.IsTrue(result.Success,result.Message);Assert.AreEqual(2,result.Data!.DeletedCodes.Length);
        var restarted=new MySqlLineRepository(settings);Assert.AreEqual(1,restarted.Transaction(s=>s.Lines.Count));
        Assert.AreEqual("NothingToUndo",new MapUndoService(restarted).Undo("admin").Code);
        Assert.AreEqual("CCCCCCCCCC",restarted.Transaction(s=>s.Lines.Keys.Single()));
    });

    [STATestMethod, TestCategory("Unit")]
    public async Task WpfProtectsDraftAndPreventsDuplicateCleanup_AndButtonExists()
    {
        var client=new CleanupClient();var view=new CoordinateMapView();view.ConfigureClient(client);
        await view.NewLineAsync();Assert.IsFalse(await view.CleanEmptyLinesAsync());Assert.AreEqual(0,client.Calls);
        view.CancelEditing();
        var first=view.CleanEmptyLinesAsync();Assert.IsTrue(view.IsSaving);
        Assert.IsFalse(await view.CleanEmptyLinesAsync());Assert.AreEqual(1,client.Calls);
        client.Pending.SetResult(ServiceResult<EmptyLineCleanupResult>.Ok(new([],new([],[],[])),"已清理"));
        Assert.IsTrue(await first);Assert.IsFalse(view.IsSaving);
        var window=new MainWindow();Assert.IsNotNull(window.FindName("CleanEmptyLinesButton"));window.Close();
    }
    private sealed class CleanupClient:ILineClient,IEmptyLineCleanupClient
    {
        public int Calls;public TaskCompletionSource<ServiceResult<EmptyLineCleanupResult>> Pending=new();
        public Task<ServiceResult<EmptyLineCleanupResult>> CleanEmptyLinesAsync(){Calls++;return Pending.Task;}
        public Task<ServiceResult<LineSnapshot>> CreateAsync()=>Task.FromResult(ServiceResult<LineSnapshot>.Ok(new("AAAAAAAAAA","admin",false,0,[]),""));
        public Task<ServiceResult<LineSnapshot[]>> GetAllAsync()=>Task.FromResult(ServiceResult<LineSnapshot[]>.Ok([],""));
        public Task<ServiceResult<LineSnapshot>> StartDrawingAsync(string code)=>CreateAsync();
        public Task<ServiceResult<LineSnapshot>> SaveAsync(string code,long version,LineNode[] nodes)=>throw new NotImplementedException();
        public Task<ServiceResult<bool>> DeleteAsync(string code,long version)=>throw new NotImplementedException();
    }
}
