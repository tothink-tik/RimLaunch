param([switch]$Publish)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$projects = @('App\RimworldLauncher.csproj','Mcp\RimworldLauncher.Mcp.csproj')
$config = Join-Path $projectRoot 'NuGet.Config'
$targetDirectory = Join-Path $projectRoot 'artifacts\win-x64'
foreach ($project in $projects) {
    $file = Join-Path $projectRoot $project
    if ($Publish) {
        dotnet publish $file -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:DebugSymbols=false --configfile $config -o $targetDirectory
    } else {
        dotnet build $file -c Release --configfile $config
    }
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
if (!$Publish) { return }

# Resolve notices from the exact restored packages, including runtime packs downloaded by the SDK.
$assets = Get-Content -LiteralPath (Join-Path $projectRoot 'App\obj\project.assets.json') -Raw -Encoding utf8 | ConvertFrom-Json
function Copy-RimLaunchNotice([string]$Package, [string]$Notice, [string]$Target) {
    $version = $null
    foreach ($entry in $assets.libraries.PSObject.Properties.Name) {
        if ($entry -like "$Package/*") { $version = $entry.Split('/')[1] }
    }
    foreach ($framework in $assets.project.frameworks.PSObject.Properties) {
        foreach ($download in $framework.Value.downloadDependencies) {
            if ($download.name -eq $Package) { $version = $download.version.TrimStart('[').Split(',')[0] }
        }
    }
    if (!$version) { throw "Package version missing for $Package" }
    foreach ($folder in $assets.packageFolders.PSObject.Properties.Name) {
        $path = Join-Path $folder "$Package\$version\$Notice"
        if (Test-Path -LiteralPath $path -PathType Leaf) {
            Copy-Item -LiteralPath $path -Destination (Join-Path $targetDirectory $Target)
            return
        }
    }
    throw "Missing $Notice in $Package $version"
}
Copy-RimLaunchNotice 'microsoft.web.webview2' 'LICENSE.txt' 'WebView2-LICENSE.txt'
Copy-RimLaunchNotice 'microsoft.web.webview2' 'NOTICE.txt' 'WebView2-NOTICE.txt'
Copy-RimLaunchNotice 'microsoft.netcore.app.runtime.win-x64' 'LICENSE.TXT' 'DotNet-LICENSE.txt'
Copy-RimLaunchNotice 'microsoft.netcore.app.runtime.win-x64' 'THIRD-PARTY-NOTICES.TXT' 'DotNet-THIRD-PARTY-NOTICES.txt'
Copy-RimLaunchNotice 'microsoft.windowsdesktop.app.runtime.win-x64' 'LICENSE' 'WindowsDesktop-LICENSE.txt'
foreach ($name in @('LICENSE','README.md','THIRD-PARTY.md')) {
    Copy-Item -LiteralPath (Join-Path $projectRoot $name) -Destination (Join-Path $targetDirectory $name)
}
Write-Output "Published RimLaunch to $targetDirectory"
