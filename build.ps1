param([ValidateSet('Import','Store','Analysis','App','Integration','Visual','All','Audit','Core')][string]$Part='All',[string]$ApplicationFile='build\BoardTrace.exe')
$ErrorActionPreference='Stop'
Set-Location -LiteralPath $PSScriptRoot
$unit=$Part.ToLowerInvariant()
$work=Join-Path $PSScriptRoot "tmp\$unit"
foreach($p in @($work,"qa\$unit",'build')){[System.IO.Directory]::CreateDirectory((Join-Path $PSScriptRoot ([System.IO.Path]::GetRelativePath($PSScriptRoot,[System.IO.Path]::GetFullPath($p,$PSScriptRoot))))) | Out-Null}
$env:TEMP=$work; $env:TMP=$work; $env:TMPDIR=$work; $env:DOTNET_CLI_HOME=$work; $env:DOTNET_NOLOGO='1'; $env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE='1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'; $env:DOTNET_GENERATE_ASPNET_CERTIFICATE='false'; $env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH='0'; $env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE='1'
$framework=Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319'
$compiler=(Get-ChildItem -Path "$env:ProgramFiles\dotnet\sdk\*\Roslyn\bincore\csc.dll" | Sort-Object -Property LastWriteTime -Descending | Select-Object -First 1).FullName
if(!$compiler){throw 'A .NET SDK (8+) is required to build BoardTrace.'}
$common=@($compiler,'/nostdlib+','/noconfig','/nologo','/deterministic+','/utf8output','/codepage:65001','/warn:4','/warnaserror+','/optimize+','/debug-','/langversion:10','/platform:anycpu')
foreach($r in @('mscorlib','System','System.Core','System.Numerics','System.Data','System.Web.Extensions','System.Xml','System.Xml.Linq','System.Runtime.Serialization','System.IO.Compression','System.IO.Compression.FileSystem','System.Drawing','System.Xaml','System.Windows.Forms')){
    $common+="/r:$framework\$r.dll"
}
foreach($r in @('PresentationCore','PresentationFramework','WindowsBase')){$common+="/r:$framework\WPF\$r.dll"}
function Invoke-BoardCompiler([string[]]$items){
    & dotnet @common @items
    if($LASTEXITCODE -ne 0){throw "BoardTrace $Part compile error $LASTEXITCODE"}
}
function Get-BoardSources([string[]]$dirs){
    foreach($dir in $dirs){Get-ChildItem -LiteralPath $dir -File -Filter '*.cs' | Sort-Object Name | Select-Object -ExpandProperty FullName}
}
function Invoke-BoardTest([string]$program){
    & $program
    if($LASTEXITCODE -ne 0){throw "$Part failed $LASTEXITCODE"}
}
if($Part -eq 'All'){
    foreach($stage in @('Import','Store','Analysis','App','Integration','Visual')){ & "$PSScriptRoot\build.ps1" -Part $stage }
    return
}
if($Part -in @('Import','Store','Analysis')){
    $exe=Join-Path $work "$Part.exe"
    Invoke-BoardCompiler (@('/target:exe',"/out:$exe","/main:BoardTrace.$($Part)Tests",'src\Model.cs')+@(Get-BoardSources @("src\$Part","tests\$Part")))
    Invoke-BoardTest $exe
    return
}
$core=@('src\Model.cs')+@(Get-BoardSources @('src\Import','src\Store','src\Analysis'))
if($Part -eq 'Core'){Invoke-BoardCompiler (@('/target:library','/out:build\BoardTrace.Core.dll')+$core);return}
if($Part -eq 'Audit'){
    $app=(Resolve-Path -LiteralPath $ApplicationFile).ProviderPath
    if(!$app.StartsWith($PSScriptRoot+'\',[StringComparison]::OrdinalIgnoreCase) -or
      (Get-FileHash -LiteralPath $app).Hash -ne (Get-FileHash -LiteralPath 'build\BoardTrace.exe').Hash){throw 'Expected exact local BoardTrace release'}
    $audit=Join-Path $work ([Guid]::NewGuid().ToString('N'))
    [System.IO.Directory]::CreateDirectory($audit)|Out-Null
    $copy=Join-Path $audit 'BoardTrace.exe'
    Copy-Item -LiteralPath $app -Destination $copy
    $exec=Join-Path $audit 'Audit.exe'
    Invoke-BoardCompiler @('/target:exe',"/out:$exec","/r:$copy",'tests\Audit.cs')
    Invoke-BoardTest $exec
    return
}
$src=$core+@(Get-BoardSources @('src\UI'))
$res=@('/resource:examples\生产记录.csv,BoardTrace.demo.csv','/resource:src\UI\Theme.xaml,BoardTrace.theme','/resource:docs\使用指南.txt,BoardTrace.guide')
if($Part -eq 'Integration'){
    $exe=Join-Path $work 'Integration.exe'
    Invoke-BoardCompiler (@('/target:exe',"/out:$exe",'/main:BoardTrace.IntegrationTests','tests\Integration.cs','src\UI\Service.cs','/resource:examples\生产记录.csv,BoardTrace.demo.csv')+$core)
    Invoke-BoardTest $exe
    return
}
if($Part -eq 'App'){
    Invoke-BoardCompiler @('/target:exe',"/out:$work\Brand.exe",'tools\Brand.cs')
    & "$work\Brand.exe"
    if($LASTEXITCODE -ne 0){throw 'Icon generation failed'}
    Invoke-BoardCompiler (@('/target:winexe','/main:BoardTrace.Program','/out:build\BoardTrace.exe','/win32manifest:src\app.manifest','/win32icon:build\BoardTrace.ico')+$res+$src)
    Get-FileHash -LiteralPath 'build\BoardTrace.exe' | Select-Object -ExpandProperty Hash
    return
}
$exe=Join-Path $work "$Part.exe"
Invoke-BoardCompiler (@('/target:exe',"/out:$exe","/main:BoardTrace.$($Part)Tests","tests\$Part.cs")+$res+$src)
Invoke-BoardTest $exe
