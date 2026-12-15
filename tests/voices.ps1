# Offline synthetic speech for integration tests. Never opens a microphone.
param([string]$Python = 'python')
$ErrorActionPreference = 'Stop'
$dir = (New-Item -ItemType Directory -Force "$PSScriptRoot/../.tools/voices").FullName
$testLib = Join-Path $PSScriptRoot '../.tools/jatest'
if (Test-Path $testLib) {
    & $Python -B -X utf8 -c "import sys,wave;sys.path.insert(0,sys.argv[1]);import pyopenjtalk as p;import numpy as n;a,rate=p.tts('会議は午後三時に始まります。');f=wave.open(sys.argv[2],'wb');f.setparams((1,2,16000,0,'NONE','NONE'));f.writeframes(n.clip(a[::rate//16000],-32768,32767).astype('<i2').tobytes());f.close()" $testLib "$dir/ja.wav"
}
Add-Type -AssemblyName System.Speech
$synth = New-Object System.Speech.Synthesis.SpeechSynthesizer
try {
    $synth.SelectVoiceByHints([System.Speech.Synthesis.VoiceGender]::Female, [System.Speech.Synthesis.VoiceAge]::Adult, 0, [cultureinfo]'en-US')
    $format = [System.Speech.AudioFormat.SpeechAudioFormatInfo]::new(16000,16,1)
    $synth.SetOutputToWaveFile("$dir/en.wav",$format)
    $synth.Speak("The meeting starts at three o'clock this afternoon.")
} finally { $synth.Dispose() }
