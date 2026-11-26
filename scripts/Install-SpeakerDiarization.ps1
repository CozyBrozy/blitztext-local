#requires -Version 7.0
[CmdletBinding()]
param(
    [switch]$VerifyOnly,
    [switch]$Offline,
    [string]$ReserveRoot = (Join-Path $env:USERPROFILE 'BlitztextLocalReserve')
)

$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $ReserveRoot 'SpeakerDiarization'))
$target = Join-Path $root 'v1'
$cache = Join-Path $root 'packages'
$project = Join-Path $PSScriptRoot '../tools/SpeakerDiarization'
$source = (Resolve-Path -LiteralPath (Join-Path $project 'Program.cs')).Path
$sourceHash = (Get-FileHash -LiteralPath $source).Hash
$release = 'https://github.com/k2-fsa/sherpa-onnx/releases/download'
$runtime = 'sherpa-onnx-v1.12.20-win-x64-shared-no-tts'
$segmentation = 'sherpa-onnx-pyannote-segmentation-3-0'
$embedding = 'nemo_en_titanet_large.onnx'
$hashes = @{
    'segmentation.onnx' = '220AD67CA923BEF2FA91F2390C786097BF305BCEB5E261D4AF67B38E938E1079'
    'embedding.onnx' = 'D51ABCF31717EF28162F26ACB9D44DD4127C3D44C9B8624F699F3425DACA8E77'
    'onnxruntime.dll' = 'B9DBA35EC85D49C0186332C19A01601AE598EDE701B79DCC70DE50D4DBA36FA6'
    'sherpa-onnx-c-api.dll' = '4388ACA28BD6D1E70CF0B12E471B30A14907791DC2CE477B99281E5D35A51316'
    'segmentation-license.txt' = '14D7016AD68E7394D6E6B78D96CC2AE431C905287B89674CFDF021E79E62B8BA'
    'SOURCES.txt' = (Get-FileHash -LiteralPath (Join-Path $project 'SOURCES.txt')).Hash
}

function Test-Hash([string]$path, [string]$expected) {
    (Test-Path -LiteralPath $path -PathType Leaf) -and (Get-FileHash -LiteralPath $path).Hash -eq $expected
}

function Test-Installation([string]$directory) {
    $manifest = Join-Path $directory 'build.json'
    if (!(Test-Path -LiteralPath $manifest)) { return $false }
    try { $build = Get-Content -LiteralPath $manifest -Raw | ConvertFrom-Json }
    catch { return $false }
    if ($build.source -ne $sourceHash -or !(Test-Hash (Join-Path $directory 'SpeakerDiarization.exe') $build.executable)) {
        return $false
    }
    foreach ($name in $hashes.Keys) {
        if (!(Test-Hash (Join-Path $directory $name) $hashes[$name])) { return $false }
    }
    return $true
}

function Get-Package([string]$tag, [string]$name, [string]$sha) {
    $path = Join-Path $cache $name
    if (!(Test-Hash $path $sha)) {
        if ($Offline) { throw "Lokale Paketreserve fehlt oder ist beschaedigt: $name" }
        $partial = "$path.$([guid]::NewGuid().ToString('N')).tmp"
        try {
            Invoke-WebRequest "$release/$tag/$name" -OutFile $partial
            if (!(Test-Hash $partial $sha)) { throw "Pruefsumme des Downloads ist falsch: $name" }
            [IO.File]::Move($partial, $path, $true)
        } finally { if ([IO.File]::Exists($partial)) { [IO.File]::Delete($partial) } }
    }
    return $path
}

if (Test-Installation $target) { Write-Output "Sprechererkennung geprueft: $target"; return }
if ($VerifyOnly) { throw "Installation der Sprechererkennung fehlt oder ist beschaedigt: $target" }
if (![Environment]::Is64BitOperatingSystem) { throw 'Windows x64 erforderlich.' }
$null = New-Item -ItemType Directory -Path $cache -Force
# Exclusive writer, released automatically on process termination.
$lock = [IO.File]::Open((Join-Path $root 'install.lock'), 'OpenOrCreate', 'ReadWrite', 'None')
$stage = Join-Path $root ('.stage-' + [guid]::NewGuid().ToString('N'))
try {
    if (Test-Installation $target) { Write-Output "Sprechererkennung geprueft: $target"; return }
    $null = New-Item -ItemType Directory -Path $stage
    $runtimeArchive = Get-Package 'v1.12.20' "$runtime.tar.bz2" 'C10A095DF39D10D48D97E22D9297EBD3BC12CCA80EC3BE70EB71F7A5B4A2F6C3'
    $modelArchive = Get-Package 'speaker-segmentation-models' "$segmentation.tar.bz2" '24615EE884C897D9D2BA09BB4D30DA6BB1B15E685065962DB5B02E76E4996488'
    $embeddingPath = Get-Package 'speaker-recongition-models' $embedding $hashes['embedding.onnx']
    & tar.exe -xf $runtimeArchive -C $stage --strip-components 2 "$runtime/lib/onnxruntime.dll" "$runtime/lib/sherpa-onnx-c-api.dll"
    if ($LASTEXITCODE -ne 0) { throw 'Entpacken der Laufzeit fehlgeschlagen.' }
    & tar.exe -xf $modelArchive -C $stage --strip-components 1 "$segmentation/model.onnx" "$segmentation/LICENSE"
    if ($LASTEXITCODE -ne 0) { throw 'Entpacken des Modells fehlgeschlagen.' }
    Rename-Item -LiteralPath (Join-Path $stage 'model.onnx') -NewName 'segmentation.onnx'
    Rename-Item -LiteralPath (Join-Path $stage 'LICENSE') -NewName 'segmentation-license.txt'
    Copy-Item -LiteralPath $embeddingPath -Destination (Join-Path $stage 'embedding.onnx')
    Copy-Item -LiteralPath (Join-Path $project 'SOURCES.txt') -Destination $stage
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
    $exe = Join-Path $stage 'SpeakerDiarization.exe'
    & $compiler /nologo /optimize+ /platform:x64 "/out:$exe" $source
    if ($LASTEXITCODE -ne 0) { throw 'Kompilieren der lokalen Sprechererkennung fehlgeschlagen.' }
    @{source=$sourceHash; executable=(Get-FileHash -LiteralPath $exe).Hash} |
        ConvertTo-Json | Set-Content -LiteralPath (Join-Path $stage 'build.json') -Encoding utf8
    if (!(Test-Installation $stage)) { throw 'Integritaetspruefung vor Installation fehlgeschlagen.' }
    if ([IO.Directory]::Exists($target)) {
        # Preserve the previous directory and roll back if promotion fails.
        $previous = Join-Path $root ('v1.before-' + [guid]::NewGuid().ToString('N'))
        [IO.Directory]::Move($target, $previous)
        try { [IO.Directory]::Move($stage, $target) }
        catch { [IO.Directory]::Move($previous, $target); throw }
    } else { [IO.Directory]::Move($stage, $target) }
    Write-Output "Sprechererkennung installiert: $target"
} finally {
    $lock.Dispose()
    if ([IO.Directory]::Exists($stage) -and [IO.Path]::GetDirectoryName($stage) -eq $root) {
        Remove-Item -LiteralPath $stage -Recurse -Force
    }
}
