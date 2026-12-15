# Third-party components

RimLaunch is an independent project. RimWorld and Steam are names of their respective owners. The source tree does not include a game installation or Workshop content.

| Dependency | Use | Upstream |
| --- | --- | --- |
| .NET Runtime and Windows Desktop Runtime | Windows x64 self-contained application, WPF and local MCP server | [.NET](https://github.com/dotnet/runtime) and [WPF](https://github.com/dotnet/wpf) |
| Microsoft.Web.WebView2 | Embedded Steam pages | [NuGet package](https://www.nuget.org/packages/Microsoft.Web.WebView2/1.0.4314.35) |
| Microsoft.Windows.SDK.NET.Ref | Windows SDK projections for the desktop app | [NuGet package](https://www.nuget.org/packages/Microsoft.Windows.SDK.NET.Ref/) and [Windows SDK license](https://aka.ms/WinSDKLicenseURL) |

The Windows release includes the runtime license, third-party notices, WebView2 SDK license and notice, and the Windows Desktop license alongside the executables. WebView2 Runtime is a separate system dependency.

The optional Workshop panel connects to Steam. The description translation action sends the requested text to [MyMemory](https://mymemory.translated.net/). No credentials or game files are bundled with the launcher.
