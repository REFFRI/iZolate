#requires -Version 7.4
param([switch]$Initialize, [string]$Manifest)
$ErrorActionPreference='Stop'
$root=Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'iZolate-Release'
$key=Join-Path $root 'release-p256.dpapi'
$public=Join-Path $PSScriptRoot '..\src\ReleaseKey.txt'
$ec=[Security.Cryptography.ECDsa]::Create([Security.Cryptography.ECCurve+NamedCurves]::nistP256)
try {
    if($Initialize) {
        if((Test-Path $public) -or (Test-Path $key)){throw 'Key already present. Do not rotate automatically.'}
        [IO.Directory]::CreateDirectory($root)|Out-Null
        $bytes=$ec.ExportPkcs8PrivateKey()
        try {
            $encrypted=[Security.Cryptography.ProtectedData]::Protect($bytes,$null,'CurrentUser')
            $stream=[IO.File]::Open($key,'CreateNew','Write','None')
            try {$stream.Write($encrypted,0,$encrypted.Length)} finally {$stream.Dispose()}
        } finally {[Array]::Clear($bytes,0,$bytes.Length)}
        [IO.File]::WriteAllText($public,[Convert]::ToBase64String($ec.ExportSubjectPublicKeyInfo()))
        return
    }
    if(!$Manifest){throw 'Specify a manifest to sign.'}
    $bytes=[Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($key),$null,'CurrentUser')
    try {$length=0;$ec.ImportPkcs8PrivateKey($bytes,[ref]$length)} finally {[Array]::Clear($bytes,0,$bytes.Length)}
    if([Convert]::ToBase64String($ec.ExportSubjectPublicKeyInfo()) -cne [IO.File]::ReadAllText($public).Trim()){throw 'Wrong signing key'}
    $file=(Resolve-Path -LiteralPath $Manifest).Path
    $info=Get-Content -LiteralPath $file -Raw|ConvertFrom-Json -AsHashtable
    $info.Remove('signature');$info.Remove('signed')
    if($info.version -notmatch '^\d+\.\d+\.\d+$' -or $info.patchUrl){throw 'Expected a full versioned package'}
    $zip=Get-Item -LiteralPath (Join-Path (Split-Path $file) ("iZolate-win-x64-"+$info.version+".zip"))
    if($zip.Length -ne $info.fullSize -or (Get-FileHash -LiteralPath $zip.FullName).Hash -ne $info.fullSha256){throw 'Archive does not match manifest'}
    $payload=[Text.Encoding]::UTF8.GetBytes(($info|ConvertTo-Json -Depth 10 -Compress))
    $info.signed=[Convert]::ToBase64String($payload)
    $info.signature=[Convert]::ToBase64String($ec.SignData($payload,[Security.Cryptography.HashAlgorithmName]::SHA256))
    [IO.File]::WriteAllText($file,($info|ConvertTo-Json -Depth 10))
} finally {$ec.Dispose()}
