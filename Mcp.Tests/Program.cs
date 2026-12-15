using System.Diagnostics;
using System.Text;
using System.Text.Json;
using RimworldLauncher.Core;
using RimworldLauncher.Mcp;

var root = Path.Combine(AppContext.BaseDirectory, "fixtures", Guid.NewGuid().ToString("N"));
var service = new LauncherService(Path.Combine(root, "launcher-data"));
var passed = 0;
void Check(bool ok, string text) { if (!ok) throw new Exception("FAIL " + text); Console.WriteLine("PASS " + text); passed++; }
void Reject(Action action, string text) { bool rejected = false; try { action(); } catch (Exception e) when (e is InvalidOperationException or InvalidDataException or IOException) { rejected = true; } Check(rejected, text); }
ModInfo Mod(string id, string[]? deps = null) => new(id, id, "author", "PRIVATE_DESCRIPTION_DO_NOT_EXPORT", "C:\\PRIVATE_PATH", "本地", ["1.7"], deps ?? [], id == "ludeon.rimworld");
var mods = new[] { Mod("ludeon.rimworld"), Mod("test.base", ["ludeon.rimworld"]), Mod("test.patch", ["test.base"]), Mod("test.other") };
var initialOrder = new[] { "ludeon.rimworld", "test.patch", "test.base", "test.other" };
var validOrder = new[] { "ludeon.rimworld", "test.base", "test.patch", "test.other" };
var snapshot = McpSorting.CreateSnapshot("PRIVATE_PATH/profile", "Fixture", "1.7.4985", mods, initialOrder);
Check(!service.ReadMcpState().Enabled, "MCP starts disabled without creating state");
Reject(() => service.RequireMcpSnapshot(), "disabled connection rejects data access");
var serialized = JsonSerializer.Serialize(snapshot, McpSorting.Json);
Check(!serialized.Contains("PRIVATE_PATH") && !serialized.Contains("PRIVATE_DESCRIPTION"), "shared DTO excludes local paths and descriptions");
Check(McpSorting.CreateSnapshot("PRIVATE_PATH/profile", "Fixture", "1.7.4985", mods, initialOrder).Revision == snapshot.Revision, "same current list has stable revision across export times");
Check(McpSorting.CreateSnapshot("other-profile", "Fixture", "1.7.4985", mods, initialOrder).Revision != snapshot.Revision, "profile identity participates in revision");
service.PublishMcpState(true, snapshot);
Check(service.RequireMcpSnapshot().Revision == snapshot.Revision, "enabled snapshot round-trips atomically");
var good = McpSorting.CheckOrder(service, snapshot, snapshot.Revision, validOrder);
Check(good.CanAdopt && good.MovedCount == 2, "valid permutation reports actual moved positions");
Check(!McpSorting.CheckOrder(service, snapshot, snapshot.Revision, initialOrder).CanAdopt, "dependency order violation is blocked");
Check(!McpSorting.CheckOrder(service, snapshot, "outdated", validOrder).CanAdopt, "stale revision is rejected");
foreach (var invalid in new[] { validOrder.Skip(1).ToArray(), new[] { "ludeon.rimworld", "test.base", "test.base", "test.other" }, new[] { "ludeon.rimworld", "invented", "test.patch", "test.other" } })
    Check(!McpSorting.CheckOrder(service, snapshot, snapshot.Revision, invalid).CanAdopt, "omission, duplicate or invented package cannot pass validation");
var harmony = Mod("test.framework") with { LoadBefore = ["ludeon.rimworld"] };
var beforeCore = McpSorting.CreateSnapshot("harmony", "Framework", "1.7", [mods[0], harmony], ["test.framework", "ludeon.rimworld"]);
Check(McpSorting.CheckOrder(service, beforeCore, beforeCore.Revision, beforeCore.ActiveOrder).CanAdopt, "declared framework before Core remains valid");
var cycle = McpSorting.CreateSnapshot("cycle", "Cycle", "1.7", [mods[0], Mod("a", ["b"]), Mod("b", ["a"])], ["ludeon.rimworld", "a", "b"]);
Check(!McpSorting.CheckOrder(service, cycle, cycle.Revision, cycle.ActiveOrder).CanAdopt, "dependency cycle cannot become an adoptable order");
var conflicts = McpSorting.CreateSnapshot("conflict", "Conflict", "1.7", [mods[0], Mod("a") with { IncompatibleWith = ["b"] }, Mod("b")], ["ludeon.rimworld", "a", "b"]);
Check(!McpSorting.CheckOrder(service, conflicts, conflicts.Revision, conflicts.ActiveOrder).CanAdopt, "declared incompatibility is not claimed to be solved by sorting");
var config = Path.Combine(root, "game-data", "Config", "ModsConfig.xml"); Directory.CreateDirectory(Path.GetDirectoryName(config)!); File.WriteAllText(config, "PRIVATE GAME CONFIG"); var before = File.ReadAllBytes(config);
var proposal = service.SubmitMcpProposal(snapshot.Revision, validOrder, "Dependency fix", "Place base before patch because patch declares base as a dependency.");
Check(service.ListMcpProposals().Count == 1 && service.ReadMcpProposal(proposal.Id).Order.SequenceEqual(validOrder), "proposal persists for player review");
Check(before.SequenceEqual(File.ReadAllBytes(config)), "MCP proposal does not write any game configuration");
Reject(() => service.ReadMcpProposal("../state"), "proposal path traversal is rejected");
service.ResolveMcpProposal(proposal.Id, "dismissed");
Check(service.ListMcpProposals().Count == 0 && File.Exists(Path.Combine(service.StorageDirectory, "mcp", "history", proposal.Id + ".json")), "resolved proposal is archived without changing order");
service.PublishMcpState(false, null);
Reject(() => service.SubmitMcpProposal(snapshot.Revision, validOrder, "disabled", "must not save"), "disabling MCP blocks new proposals immediately");
service.PublishMcpState(true, null);
Reject(() => service.RequireMcpSnapshot(), "refresh or closed launcher invalidates exported data");
service.PublishMcpState(true, snapshot);

var server = new McpServer(service);
JsonElement Wire(string text) => JsonSerializer.SerializeToElement(server.Handle(text), McpSorting.Json);
Check(Wire("{").GetProperty("error").GetProperty("code").GetInt32() == -32700, "malformed JSON yields JSON-RPC parse error");
Check(Wire("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""").GetProperty("error").GetProperty("code").GetInt32() == -32002, "tool access before initialize is refused");
var init = Wire("""{"jsonrpc":"2.0","id":"init","method":"initialize","params":{"protocolVersion":"2025-11-25","clientInfo":{"name":"test","version":"1"},"capabilities":{}}}""");
Check(init.GetProperty("id").GetString() == "init" && init.GetProperty("result").GetProperty("protocolVersion").GetString() == "2025-11-25", "initialize negotiates protocol and retains string request id");
Check(server.Handle("""{"jsonrpc":"2.0","method":"notifications/initialized"}""") is null, "initialized notification generates no stdout response");
var tools = Wire("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""").GetProperty("result").GetProperty("tools");
Check(tools.GetArrayLength() == 12 && tools.EnumerateArray().Count(t => t.GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean()) == 9, "twelve tools expose accurate read/write annotations");
object Call(string name, object arguments) => new { jsonrpc = "2.0", id = 3, method = "tools/call", @params = new { name, arguments } };
JsonElement Tool(string name, object arguments) => Wire(JsonSerializer.Serialize(Call(name, arguments))).GetProperty("result");
var page = Tool("rimlaunch_list_mods", new { revision = snapshot.Revision, offset = 0, limit = 2 }).GetProperty("structuredContent");
Check(page.GetProperty("mods").GetArrayLength() == 2 && page.GetProperty("nextOffset").GetInt32() == 2, "metadata pagination provides next offset");
Check(Tool("rimlaunch_list_mods", new { revision = "old" }).GetProperty("isError").GetBoolean(), "pagination rejects mixing different revisions");
Check(Tool("rimlaunch_get_state", new { path = config }).GetProperty("isError").GetBoolean(), "tools cannot be redirected to arbitrary file paths");
Check(!Tool("rimlaunch_validate_order", new { revision = snapshot.Revision, order = validOrder }).GetProperty("isError").GetBoolean(), "validation returns structured MCP tool output");
var rev=snapshot.Revision;
Check(Tool("rimlaunch_get_logs",new {revision=rev}).GetProperty("isError").GetBoolean(),"basic sharing does not grant logs");
Check(!Tool("rimlaunch_get_dependencies",new {revision=rev,packageId="test.base"}).GetProperty("isError").GetBoolean(),"dependency graph query is available");
var clean=LauncherService.ScrubDiagnostic("ERROR C:\\Users\\Alice\\Desktop\\file.log\nAuthorization: Bearer secret\nuser@test.net 76561198099999999");
Check(!clean.Contains("Alice")&&!clean.Contains("secret")&&!clean.Contains("76561")&&!clean.Contains("@"),"excerpt redacts paths, credentials, long identifiers and emails");
service.SharePreview(rev,"logs",[clean,"example"]);
Check(Tool("rimlaunch_get_logs",new {revision=rev,offset=0,limit=1}).GetProperty("structuredContent").GetProperty("nextOffset").GetInt32()==1,"consented excerpts are paginated");
Check(Tool("rimlaunch_get_logs",new {revision=rev,path=config}).GetProperty("isError").GetBoolean(),"cannot request a log path");
Check(Tool("rimlaunch_get_save_mods",new {revision=rev}).GetProperty("isError").GetBoolean(),"save manifest permission stays separate");
foreach(var (type,tool) in new[]{("conflicts","scan_conflicts"),("save","get_save_mods"),("workshop","get_workshop_info"),("preset","compare_presets")})
{
    service.SharePreview(rev,type,validOrder);
    Check(!Tool("rimlaunch_"+tool,new {revision=rev}).GetProperty("isError").GetBoolean(),"preview data exposed only after consent: "+type);
}
Check(LauncherService.ActiveGrants(new(true,snapshot,[new("logs",rev,DateTimeOffset.UtcNow.AddMinutes(-1),["expired"])])).Length==0,"expired consent is ignored");
service.RefreshGrants(true);
Check(Tool("rimlaunch_get_logs",new{revision=rev}).GetProperty("isError").GetBoolean(),"preview access revoked on existing connection");
var change=new {revision=rev,order=new[]{"ludeon.rimworld"},title="test",explanation="change proposal"};
Check(Tool("rimlaunch_propose_order",change).GetProperty("isError").GetBoolean(),"sorting API cannot alter members");
foreach(var (name,kind) in new[]{("propose_mod_changes","changes"),("create_preset","preset")})
{
    var response=Tool("rimlaunch_"+name,change).GetProperty("structuredContent");
    var id=response.GetProperty("proposalId").GetString()!;
    Check(service.ReadMcpProposal(id).Kind==kind && before.SequenceEqual(File.ReadAllBytes(config)),"separate proposal leaves configuration untouched: "+kind);
    service.ResolveMcpProposal(id,"dismissed");
}
Check(Tool("rimlaunch_create_preset",new{revision=rev,order=new[]{"ludeon.rimworld","made.up"},title="a",explanation="b"}).GetProperty("isError").GetBoolean(),"cannot inject unknown package via new preset");
var submitted = Tool("rimlaunch_propose_order", new { revision = snapshot.Revision, order = validOrder, title = "MCP proposal", explanation = "Declared dependency order." });
Check(submitted.GetProperty("structuredContent").GetProperty("status").GetString() == "pending_player_review", "MCP submission reports pending review rather than applied");
service.PublishMcpState(false, null);
Check(Tool("rimlaunch_get_state", new { }).GetProperty("isError").GetBoolean(), "existing MCP session observes sharing revoked");
service.PublishMcpState(true, snapshot);

var executable = args.Length == 2 && args[0] == "--server" ? Path.GetFullPath(args[1]) : null;
var start = new ProcessStartInfo(executable ?? "dotnet") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
    StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8 };
if (executable is null) start.ArgumentList.Add(typeof(McpServer).Assembly.Location);
start.ArgumentList.Add("--storage"); start.ArgumentList.Add(service.StorageDirectory);
using var process = Process.Start(start) ?? throw new Exception("Could not start MCP server");
try
{
    async Task<JsonElement> Exchange(object request)
    {
        await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(request)); await process.StandardInput.FlushAsync();
        var response = await process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10));
        using var json = JsonDocument.Parse(response ?? throw new Exception("MCP server closed stdout")); return json.RootElement.Clone();
    }
    var reply = await Exchange(new { jsonrpc = "2.0", id = 11, method = "initialize", @params = new { protocolVersion = "2025-06-18", capabilities = new { }, clientInfo = new { name = "process-test", version = "1" } } });
    Check(reply.GetProperty("result").GetProperty("protocolVersion").GetString() == "2025-06-18", "real subprocess handshake supports older clients");
    await process.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
    var state = await Exchange(Call("rimlaunch_get_state", new { }));
    Check(state.GetProperty("result").GetProperty("structuredContent").GetProperty("revision").GetString() == snapshot.Revision, "real stdio response contains shared pending order");
    var processProposal = await Exchange(Call("rimlaunch_propose_order", new { revision = snapshot.Revision, order = validOrder, title = "stdio process", explanation = "Verified across actual MCP transport." }));
    Check(processProposal.GetProperty("result").GetProperty("structuredContent").GetProperty("status").GetString() == "pending_player_review", "actual server process persists reviewable proposal");
    process.StandardInput.Close(); await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
    Check(process.ExitCode == 0 && (await process.StandardOutput.ReadToEndAsync()).Length == 0, "EOF shuts down cleanly and stdout has only protocol messages");
    Check((await process.StandardError.ReadToEndAsync()).Length == 0, "normal operation produces no unexpected diagnostics");
}
finally { if (!process.HasExited) process.Kill(); }
Check(before.SequenceEqual(File.ReadAllBytes(config)), "all protocol checks leave game files intact");
Console.WriteLine($"{passed} MCP checks passed. Isolated fixtures: {root}");
