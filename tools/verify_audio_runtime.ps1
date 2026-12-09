param([string]$Godot)
& (Join-Path $PSScriptRoot 'verify_audio_workspace.ps1') -Godot $Godot -Renderer Headless -RuntimeOnly
exit $LASTEXITCODE
