# Полный прогон на чистой Windows: синтетическое видео с настоящей речью, русские имена файлов, всё скачивается само.
$ErrorActionPreference = 'Stop'
$ff = (Get-Command ffmpeg -ErrorAction SilentlyContinue).Source
if (-not $ff) { choco install ffmpeg -y --no-progress | Out-Null; $ff = (Get-Command ffmpeg).Source }
Add-Type -AssemblyName System.Speech
$s = New-Object System.Speech.Synthesis.SpeechSynthesizer
$s.SetOutputToWaveFile("$pwd\speech.wav")
$t = "I need the money by tomorrow. Do you understand? The bank called again this morning. They want everything back. What are you going to do? I have a plan, but you will not like it. Tell me the truth. Did you take it? No. I would never lie to you. Then who did? The police are asking questions. We have to leave tonight. I am not running away from my own house. "
$s.Speak($t); $s.SelectVoice($s.GetInstalledVoices()[-1].VoiceInfo.Name); $s.Speak("Listen to me. My brother is in danger. If we do not pay, they will kill him. How much do they want? One million. Where would I get a million? You could sell the company. That company is my life. And he is my family. Fine. Call them. Tell them we have a deal. "); $s.Speak($t); $s.Dispose()
$film = "$pwd\Фильм с пробелами S01E01.mp4"
& $ff -v error -y -f lavfi -i "testsrc2=s=1280x720:r=25" -i speech.wav -shortest -c:v libx264 -preset ultrafast -g 50 -c:a aac $film
if ($LASTEXITCODE) { exit 1 }
$p = Start-Process bin\Filmorez.exe -ArgumentList "`"$film`"",'--Language','en','--Clips','2','--OutputDir',"`"$pwd\готово`"" -PassThru -Wait -NoNewWindow -RedirectStandardOutput shots\run.txt -RedirectStandardError shots\run-err.txt
Get-Content shots\run.txt -Encoding UTF8 | Select-Object -Last 60
Get-Content shots\run-err.txt -Encoding UTF8
if ($p.ExitCode) { exit 1 }
$out = Get-ChildItem готово -Filter *.mp4
$out | ForEach-Object { $_.Name; Copy-Item $_.FullName "shots\clip$([array]::IndexOf($out,$_)).mp4" }
if ($out.Count -lt 1) { exit 1 }
if (-not (Select-String -Path shots\run.txt -Pattern 'речь разобрана' -Encoding UTF8)) { Write-Error 'Речь не распознана'; exit 1 }
