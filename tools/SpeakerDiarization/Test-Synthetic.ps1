# Synthetic returning speakers for the installed offline engine. Uses no recording devices.
[CmdletBinding()]
param([string]$Engine = (Join-Path $env:USERPROFILE 'BlitztextLocalReserve/SpeakerDiarization/v2/SpeakerDiarization.exe'),
    [switch]$ThreeSpeakers)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Speech
$synth = [System.Speech.Synthesis.SpeechSynthesizer]::new()
$temporaryRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\','/')
$folder = Join-Path $temporaryRoot ('blitztext-speaker-test-' + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $folder
try {
    $names = @($synth.GetInstalledVoices() | Where-Object Enabled | ForEach-Object { $_.VoiceInfo.Name })
    $voices = if ($ThreeSpeakers) { 'Microsoft David Desktop','Microsoft Zira Desktop','Microsoft Mark','Microsoft David Desktop','Microsoft Zira Desktop' }
        else { 'Microsoft David Desktop','Microsoft Zira Desktop','Microsoft David Desktop' }
    foreach ($name in $voices) { if ($name -notin $names) { throw "SAPI voice missing: $name" } }
    $prompt = [System.Speech.Synthesis.PromptBuilder]::new()
    foreach ($name in $voices) {
        $prompt.StartVoice($name)
        $prompt.AppendText('We should test the different voices in this meeting. Everyone has enough time to speak and answer questions. The next person will continue after this final sentence.')
        $prompt.EndVoice()
        $prompt.AppendBreak([TimeSpan]::FromSeconds(1.3))
    }
    $audio = Join-Path $folder 'synthetic.wav'
    $result = Join-Path $folder 'turns.json'
    $synth.SetOutputToWaveFile($audio, [System.Speech.AudioFormat.SpeechAudioFormatInfo]::new(16000, 16, 1))
    $synth.Speak($prompt)
    $synth.SetOutputToNull()
    $arguments = @($audio, $result)
    if ($ThreeSpeakers) { $arguments += '3' }
    & $Engine @arguments
    if ($LASTEXITCODE -ne 0) { throw 'Speaker inference failed.' }
    $data = Get-Content -LiteralPath $result -Raw | ConvertFrom-Json
    $changes = @()
    foreach ($turn in $data.turns) {
        if (!($turn.end -gt $turn.start -and $turn.start -ge 0)) { throw 'Invalid turn duration.' }
        if (!$changes.Count -or $changes[-1] -ne $turn.speaker) { $changes += $turn.speaker }
    }
    $expectedOrder = if ($ThreeSpeakers) { '1,2,3,1,2' } else { '1,2,1' }
    if ($data.version -ne 1 -or ($changes -join ',') -ne $expectedOrder) { throw "Expected $expectedOrder, got $($changes -join ',')." }
    Write-Output "Synthetic $expectedOrder passed ($($data.turns.Count) speech intervals)."
} finally {
    $synth.Dispose()
    if ([IO.Path]::GetDirectoryName($folder) -eq $temporaryRoot) { Remove-Item -LiteralPath $folder -Recurse -Force }
}
