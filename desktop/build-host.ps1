param([Parameter(Mandatory = $true)][string] $WorkDirectory)

$ErrorActionPreference = 'Stop'
$buildRoot = [IO.Path]::GetFullPath($WorkDirectory)
$sdk = Join-Path $buildRoot 'webview-sdk'
$hostOutput = Join-Path $buildRoot 'native-host'
New-Item -ItemType Directory -Force -Path $sdk,$hostOutput | Out-Null

$version = '1.0.2903.40'
$package = Join-Path $sdk 'webview.nupkg'
$packageUri = "https://api.nuget.org/v3-flatcontainer/microsoft.web.webview2/$version/microsoft.web.webview2.$version.nupkg"
$expectedHash = 'EF128016DD1E51C59178C827ED5B8AA3322C57AFA8675D930F8109505542AD74'
if (-not (Test-Path -LiteralPath $package -PathType Leaf)) {
    Invoke-WebRequest -UseBasicParsing -Uri $packageUri -OutFile $package
}
if ((Get-FileHash -LiteralPath $package -Algorithm SHA256).Hash -ne $expectedHash) {
    throw 'The WebView2 SDK package does not match its pinned SHA-256.'
}
& tar.exe -xf $package -C $sdk
if ($LASTEXITCODE -ne 0) { throw 'WebView2 package extraction failed.' }

$core = Join-Path $sdk 'lib\net462\Microsoft.Web.WebView2.Core.dll'
$forms = Join-Path $sdk 'lib\net462\Microsoft.Web.WebView2.WinForms.dll'
$loader = Join-Path $sdk 'runtimes\win-x64\native\WebView2Loader.dll'
$source = Join-Path $PSScriptRoot 'DesktopHost.cs'
$quickSources = @('QuickTarget.cs','QuickMenu.cs','QuickDialog.cs','QuickTargetForm.cs','LoginDestination.cs','LoginVision.cs','VisualLoginTarget.cs','TemporaryClipboard.cs','FillPicker.cs','FillShortcut.cs') | ForEach-Object { Join-Path $PSScriptRoot $_ }
$picker = Join-Path $PSScriptRoot 'FillPicker.xaml'
$icon = Join-Path $PSScriptRoot 'LumaVault.ico'
$exe = Join-Path $hostOutput 'LumaVault.Window.exe'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$wpf = Join-Path (Split-Path $compiler) 'WPF'
$metadata = Join-Path $env:WINDIR 'System32/WinMetadata'
$visionRefs = @('Foundation','Media','Graphics','Storage','Globalization') | ForEach-Object { '/reference:' + (Join-Path $metadata ("Windows.$_.winmd")) }
$runtimeFacade = Get-ChildItem -Path "$env:WINDIR/Microsoft.NET/assembly/GAC_MSIL/System.Runtime/*/System.Runtime.dll" | Select-Object -First 1 -ExpandProperty FullName
$visionRefs += '/reference:System.Runtime.WindowsRuntime.dll'
$quickSources += (Join-Path $PSScriptRoot 'LoginChoices.cs')
$quickSources += (Join-Path $PSScriptRoot 'FillBadge.cs')
$quickSources += (Join-Path $PSScriptRoot 'InstantFill.cs')
$quickSources += (Join-Path $PSScriptRoot 'LoginPublisher.cs')
$quickSources += (Join-Path $PSScriptRoot 'LoginGuide.cs')
$quickSources += (Join-Path $PSScriptRoot 'GuidedLogin.cs')
$quickSources += (Join-Path $PSScriptRoot 'LegacyLoginField.cs')
$visionRefs += '/reference:Accessibility.dll'
$quickSources += (Join-Path $PSScriptRoot 'InputRequests.cs')
$quickSources += (Join-Path $PSScriptRoot 'PredictionRequests.cs')
$quickSources += (Join-Path $PSScriptRoot 'PredictionTarget.cs')
$quickSources += (Join-Path $PSScriptRoot 'PredictionAutomation.cs')
$quickSources += (Join-Path $PSScriptRoot 'CandidateMotion.cs')
$quickSources += (Join-Path $PSScriptRoot 'CandidateGlass.cs')
$quickSources += (Join-Path $PSScriptRoot 'CandidateBackdrop.cs')
$visionRefs += @('UI','System') | ForEach-Object { '/reference:' + (Join-Path $metadata ("Windows.$_.winmd")) }
$visionRefs += '/reference:System.Numerics.dll'
$visionRefs += '/reference:System.Numerics.Vectors.dll'
$quickSources += @('AgentFill.cs','AgentFillNotice.cs','AgentFillTarget.cs','AgentFillGuided.cs') | ForEach-Object { Join-Path $PSScriptRoot $_ }
$visionRefs += '/reference:System.Security.dll'
& $compiler /nologo /utf8output /codepage:65001 /platform:x64 /target:winexe /optimize+ "/win32icon:$icon" "/resource:$picker,LumaVault.FillPicker.xaml" /reference:System.Xaml.dll /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Web.Extensions.dll $visionRefs "/reference:$runtimeFacade" "/reference:$wpf\PresentationCore.dll" "/reference:$wpf\PresentationFramework.dll" "/reference:$wpf\WindowsBase.dll" "/reference:$wpf\UIAutomationTypes.dll" "/reference:$wpf\UIAutomationClient.dll" "/reference:$core" "/reference:$forms" "/out:$exe" $source $quickSources
if ($LASTEXITCODE -ne 0) { throw 'Failed to build the Windows desktop window.' }
$bridge = Join-Path $hostOutput 'LumaVault.Browser.exe'
& $compiler /nologo /utf8output /codepage:65001 /platform:x64 /target:winexe /optimize+ "/win32icon:$icon" /reference:System.Web.Extensions.dll "/out:$bridge" (Join-Path $PSScriptRoot 'BrowserBridge.cs')
if ($LASTEXITCODE -ne 0) { throw 'Failed to build the browser notification host.' }
Copy-Item -LiteralPath $core,$forms,$loader -Destination $hostOutput -Force
Copy-Item -LiteralPath (Join-Path $sdk 'LICENSE.txt') -Destination (Join-Path $hostOutput 'WebView2-LICENSE.txt') -Force
Copy-Item -LiteralPath (Join-Path $sdk 'NOTICE.txt') -Destination (Join-Path $hostOutput 'WebView2-NOTICE.txt') -Force
