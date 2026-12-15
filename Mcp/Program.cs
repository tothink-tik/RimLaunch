using System.Text;
using RimworldLauncher.Core;
using RimworldLauncher.Mcp;

// stdout belongs exclusively to JSON-RPC. This executable never creates a UI.
Console.InputEncoding = new UTF8Encoding(false); Console.OutputEncoding = new UTF8Encoding(false);
var storage = Path.Combine(AppContext.BaseDirectory, "launcher-data");
if (args.Length == 2 && args[0] == "--storage") storage = Path.GetFullPath(args[1]);
else if (args.Length != 0) { Console.Error.WriteLine("Usage: RimLaunch.Mcp.exe [--storage <launcher-data directory>]"); return 2; }
try { await new McpServer(new LauncherService(storage)).RunAsync(Console.In, Console.Out); return 0; }
catch (Exception) { Console.Error.WriteLine("MCP transport closed or could not start."); return 1; }
