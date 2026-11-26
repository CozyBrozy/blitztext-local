# Synthetic two-voice A/B/A test for the installed offline engine. Uses no recording devices.
[CmdletBinding()]
param([string]$Engine = (Join-Path $env:USERPROFILE 'BlitztextLocalReserve/SpeakerDiarization/v1/SpeakerDiarization.exe'))
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Speech
$synth = [System.Speech.Synthesis.SpeechSynthesizer]::new()
$temporaryRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\','/')
$folder = Join-Path $temporaryRoot ('blitztext-speaker-test-' + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $folder
try {
    $names = @($synth.GetInstalledVoices() | Where-Object Enabled | ForEach-Object { $_.VoiceInfo.Name })
    if ('Microsoft David Desktop' -notin $names -or 'Microsoft Zira Desktop' -notin $names) {
        throw 'This repeatable speech test requires the Microsoft David Desktop and Microsoft Zira Desktop SAPI voices.'
    }
    $prompt = [System.Speech.Synthesis.PromptBuilder]::new()
    foreach ($name in 'Microsoft David Desktop','Microsoft Zira Desktop','Microsoft David Desktop') {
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
    & $Engine $audio $result
    if ($LASTEXITCODE -ne 0) { throw 'Speaker inference failed.' }
    $data = Get-Content -LiteralPath $result -Raw | ConvertFrom-Json
    $changes = @()
    foreach ($turn in $data.turns) {
        if (!($turn.end -gt $turn.start -and $turn.start -ge 0)) { throw 'Invalid turn duration.' }
        if (!$changes.Count -or $changes[-1] -ne $turn.speaker) { $changes += $turn.speaker }
    }
    if ($data.version -ne 1 -or ($changes -join ',') -ne '1,2,1') { throw 'Expected the speaker order A/B/A.' }
    Write-Output "Synthetic A/B/A passed ($($data.turns.Count) speech intervals)."
} finally {
    $synth.Dispose()
    if ([IO.Path]::GetDirectoryName($folder) -eq $temporaryRoot) { Remove-Item -LiteralPath $folder -Recurse -Force }
}
