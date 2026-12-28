#requires -Version 7.4
param([Parameter(Mandatory)][string]$BaseZip,[Parameter(Mandatory)][string]$CoreExe,[Parameter(Mandatory)][string]$GuardExe)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot
$target=Join-Path $root 'portable\App'
if(!(Test-Path "$target\iZolate.dll")){throw 'Build the UI first'}
if ((Get-FileHash -LiteralPath $BaseZip).Hash -ne 'E1C6FF6C3C7B3C8D57221909E73C6590269239BC7F7C7EA0FC7347AE12D54287'){throw 'Expected original 2.3.7 archive'}
$zip=[IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $BaseZip).Path)
try{
    foreach($e in $zip.Entries){
        if($e.FullName.StartsWith('App/Flowseal/') -or $e.FullName -in @('App/Probe.exe','App/libcronet.dll','App/LICENSE')){
            $f=Join-Path $root ('portable/'+$e.FullName)
            [IO.Directory]::CreateDirectory((Split-Path $f))|Out-Null
            [IO.Compression.ZipFileExtensions]::ExtractToFile($e,$f,$true)
        }
    }
}finally{$zip.Dispose()}
Copy-Item -LiteralPath $CoreExe -Destination "$target\sing-box.exe" -Force
Copy-Item -LiteralPath $GuardExe -Destination "$target\Guard.exe" -Force
foreach($name in 'CoreHashes','Flowseal'){
    $data=Get-Content -LiteralPath "$root\src\$name.json" -Raw |ConvertFrom-Json -AsHashtable
    $base=if($name -eq 'Flowseal'){Join-Path $target 'Flowseal'}else{$target}
    foreach($k in $data.Keys){
        if((Get-FileHash -LiteralPath (Join-Path $base $k)).Hash -ne $data[$k]){throw "Hash mismatch $k"}
    }
}
$pack="$target\sing-box-1.14.11-iz238-source.zip"
$src=[IO.File]::Open($pack,'Create','Write','None')
try{
    $arc=[IO.Compression.ZipArchive]::new($src,[IO.Compression.ZipArchiveMode]::Create)
    try{
        foreach($f in Get-ChildItem "$root\core" -File){
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($arc,$f.FullName,$f.Name)|Out-Null
        }
    }finally{$arc.Dispose()}
}finally{$src.Dispose()}
'Verified 4 native components and 70 Flowseal files.'
