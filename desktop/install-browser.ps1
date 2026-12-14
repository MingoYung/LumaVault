param(
    [Parameter(Mandatory=$true)][string]$ExtensionSource,
    [Parameter(Mandatory=$true)][string]$BridgeSource,
    [Parameter(Mandatory=$true)][string]$ProgramDirectory
)
$ErrorActionPreference='Stop'
$directory=[IO.Path]::GetFullPath($ProgramDirectory)
$extension=Join-Path $directory 'BrowserExtension'
$hostPath=Join-Path $directory 'LumaVault.Browser.exe'
$manifestPath=Join-Path $directory 'com.lumavault.desktop.json'
New-Item -ItemType Directory -Path $extension -Force | Out-Null
$id='lklidejmmachkbocomhfdfbjpenoalbd'
$files='background.js','field.js','help.js','help.html','luma32.png','luma128.png','manifest.json'
foreach($file in $files){
    $source=Join-Path $ExtensionSource $file
    $target=Join-Path $extension $file
    Copy-Item -LiteralPath $source -Destination $target -Force
    if((Get-FileHash -LiteralPath $source).Hash -ne (Get-FileHash -LiteralPath $target).Hash){throw "Extension copy failed: $file"}
}
Copy-Item -LiteralPath $BridgeSource -Destination $hostPath -Force
if((Get-FileHash -LiteralPath $BridgeSource).Hash -ne (Get-FileHash -LiteralPath $hostPath).Hash){throw 'Browser host copy failed.'}
$manifest=[ordered]@{name='com.lumavault.desktop';description='Luma Vault local picker';path=$hostPath;type='stdio';allowed_origins=@("chrome-extension://$id/")}
[IO.File]::WriteAllText($manifestPath,($manifest|ConvertTo-Json),[Text.UTF8Encoding]::new($false))
$vendors='Google\Chrome','Microsoft\Edge','Chromium','Citro Labs\ego lite'
foreach($vendor in $vendors){
    $subkey="Software\$vendor\NativeMessagingHosts\com.lumavault.desktop"
    $key=[Microsoft.Win32.Registry]::CurrentUser.CreateSubKey($subkey)
    try{
        $key.SetValue('',$manifestPath,[Microsoft.Win32.RegistryValueKind]::String)
        if($key.GetValue('') -ne $manifestPath){throw "Native host registration failed for $vendor"}
    }finally{$key.Dispose()}
}
[pscustomobject]@{ExtensionFolder=$extension;NativeHost=$hostPath;ExtensionId=$id}
