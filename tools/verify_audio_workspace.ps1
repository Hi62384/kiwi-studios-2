param(
    [string]$Godot,
    [ValidateSet('ForwardPlus','Compatibility','Headless')][string]$Renderer = 'ForwardPlus',
    [switch]$RuntimeOnly
)
$ErrorActionPreference = 'Stop'
$Project = Split-Path -Parent $PSScriptRoot
if (-not $Godot) {
    $Tools = Join-Path $Project '.godot\tools'
    $Godot = (Get-ChildItem -LiteralPath $Tools -Filter '*mono*console.exe' -Recurse -ErrorAction SilentlyContinue |
        Select-Object -First 1).FullName
}
if (-not $Godot -or -not (Test-Path -LiteralPath $Godot -PathType Leaf)) {
    throw 'Pass the Godot .NET console executable with -Godot.'
}
$Methods = @{ ForwardPlus = 'forward_plus'; Compatibility = 'gl_compatibility'; Headless = 'headless' }
$Tests = @(
    'audio_workspace_modules_test', 'audio_document_test', 'audio_history_budget_test',
    'audio_synthesis_test', 'audio_music_test', 'audio_midi_test'
)
$Report = 'native_audio_runtime'
if (-not $RuntimeOnly) {
    $Report = 'native_audio_workspace'
    $Tests += @(
        'audio_sources_test', 'audio_test', 'audio_workspace_layout_test', 'audio_workspace_ui_test',
        'audio_workspace_extended_test', 'audio_pattern_geometry_test', 'audio_wave_transform_test',
        'audio_loudness_test', 'audio_impulse_test', 'audio_noise_profile_test',
        'audio_pitch_automation_test', 'audio_effect_automation_test', 'timeline_test',
        'timeline_multi_edit_playback_snap_test', 'scene_data_test', 'shader_library_ui_test', 'natural_material_test'
    )
}
$Runner = Join-Path $Project 'scripts\actors\tests\run_regressions.py'
& python $Runner --godot $Godot --renderer $Methods[$Renderer] --report $Report @Tests
exit $LASTEXITCODE
