param([ValidateSet('Core','App','Sources')][string]$Target='Core')
$ErrorActionPreference='Stop'
$root=(Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..\..')).ProviderPath
Set-Location -LiteralPath $root
$name=if($Target -eq 'Core'){'BoardTrace.Core.dll'}elseif($Target -eq 'App'){'BoardTrace.exe'}else{'BoardTrace.IntakeStore.dll'}
$assembly=Join-Path $root "build\$name"
if ($Target -ne 'Sources' -and !(Test-Path -LiteralPath $assembly -PathType Leaf)){throw "Build $Target first"}
$isolated=Join-Path $root ("tmp\analysis\cross-"+[Guid]::NewGuid().ToString("N"))
[System.IO.Directory]::CreateDirectory($isolated)|Out-Null
$qa=Join-Path $root 'qa\analysis'
[System.IO.Directory]::CreateDirectory($qa)|Out-Null
$env:TEMP=$isolated; $env:TMP=$isolated; $env:TMPDIR=$isolated; $env:DOTNET_CLI_HOME=$isolated
$env:DOTNET_NOLOGO='1'; $env:DOTNET_CLI_TELEMETRY_OPTOUT='1'; $env:DOTNET_GENERATE_ASPNET_CERTIFICATE='false';$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH='0';$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE='1'
$local=(Join-Path $isolated $name)
$compiler=(Get-ChildItem -Path "$env:ProgramFiles\dotnet\sdk\*\Roslyn\bincore\csc.dll"| Sort-Object LastWriteTime -Descending | Select-Object -First 1).FullName
$fx=Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319'
if($Target -eq 'Sources'){
    $src=@((Join-Path $root 'src\Model.cs'))+@(Get-ChildItem -LiteralPath 'src\Import','src\Store' -File -Filter '*.cs' | Sort-Object -Property FullName | Select-Object -ExpandProperty FullName)
    $hashes=@(Get-FileHash -LiteralPath $src | Select-Object -ExpandProperty Hash)
    $build=@($compiler,'/target:library','/noconfig','/nostdlib+','/nologo','/utf8output','/warnaserror+','/codepage:65001','/deterministic+','/optimize+','/langversion:10','/platform:anycpu','/debug-',"/out:$local")
    foreach($r in @('mscorlib','System','System.Core','System.Xml','System.Xml.Linq','System.IO.Compression','System.IO.Compression.FileSystem')){$build+="/r:$fx\$r.dll"}
    & dotnet @build @src
    if($LASTEXITCODE -ne 0){throw 'Isolated build failed'}
    $after=@(Get-FileHash -LiteralPath $src | Select-Object -ExpandProperty Hash)
    if (($hashes -join '/') -cne ($after -join '/')){throw 'Source changed during build; rerun without concurrent edit'}
}else{
    Copy-Item -LiteralPath $assembly -Destination $isolated
    if ((Get-FileHash -LiteralPath $assembly).Hash -ne (Get-FileHash -LiteralPath $local).Hash) {throw 'Concurrent build, run later'}
}
$exe=Join-Path $isolated 'CrossCheck.exe'
$argsList=@($compiler,'/target:exe','/noconfig','/nostdlib+','/nologo','/utf8output','/warnaserror+','/codepage:65001','/deterministic+','/optimize+','/langversion:10','/platform:anycpu','/debug-',"/out:$exe","/r:$local")
foreach($r in @('mscorlib','System','System.Core','System.Web.Extensions')){ $argsList+="/r:$fx\$r.dll" }
$argsList+=Join-Path $PSScriptRoot 'CrossCheck.cs'
& dotnet @argsList
if($LASTEXITCODE -ne 0){throw 'Cross-check compilation failed'}
& $exe (Join-Path $root 'examples') $qa
if($LASTEXITCODE -ne 0){throw 'Import and ledger cross-check failed'}
