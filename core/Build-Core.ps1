# Windows x64, Go 1.26.12. Dependencies are resolved using the pinned dependencies.sum.
$ErrorActionPreference='Stop'
$archive=Join-Path $PSScriptRoot 'sing-box-v1.14.11.zip'
if ((Get-FileHash -LiteralPath $archive).Hash -ne 'E6FFE6C6EBB601DE18E6147DCD429C432F555239E29CF50359271AD020882B13') {throw 'Wrong source archive'}
$folder=Join-Path $PSScriptRoot ('build-'+[Guid]::NewGuid().ToString('N'))
Expand-Archive -LiteralPath $archive -DestinationPath $folder
$source=Join-Path $folder 'github.com\sagernet\sing-box@v1.14.11'
foreach($name in (Get-Content (Join-Path $PSScriptRoot 'files.json') -Raw | ConvertFrom-Json)){
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot ([IO.Path]::GetFileName($name))) -Destination (Join-Path $source $name) -Force
}
foreach ($ext in @('mod','sum')) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot "dependencies.$ext") -Destination (Join-Path $source "go.$ext") -Force
}
$dest=Join-Path $folder 'sing-box.exe'
$env:GOTOOLCHAIN='go1.26.12'
$env:CGO_ENABLED='0'
Push-Location $source
try{
    $tags=(Get-Content 'release\DEFAULT_BUILD_TAGS_WINDOWS' -Raw).Trim()
    go build -mod=readonly -p 6 -trimpath -buildvcs=false -tags $tags -ldflags '-s -w -checklinkname=0 -X github.com/sagernet/sing-box/constant.Version=1.14.11-iz238' -o $dest ./cmd/sing-box
    if($LASTEXITCODE -ne 0){throw 'Build failed'}
    Get-FileHash -LiteralPath $dest
    Write-Output $dest
}finally{Pop-Location}
