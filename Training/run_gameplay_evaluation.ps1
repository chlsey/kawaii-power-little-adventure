[CmdletBinding()]
param(
    [ValidateSet('all', 'Cathedral', 'Caves', 'Catacombs', 'Hell')]
    [string] $Level = 'all',
    [ValidateRange(1, 1000)]
    [int] $Episodes = 100,
    [int] $Seed = 904000,
    [ValidateRange(1, 20000)]
    [int] $ActionLimit = 7200,
    [ValidateSet('gameplay', 'control')]
    [string] $Agent = 'gameplay',
    [switch] $CavePolicy,
    [string] $Output,
    [string] $Unity = 'C:/Program Files/Unity/Hub/Editor/6000.3.2f1/Editor/Unity.exe'
)

$ErrorActionPreference = 'Stop'
if ($CavePolicy -and ($Level -ne 'Caves' -or $Agent -ne 'gameplay')) {
    throw '-CavePolicy requires -Level Caves and the gameplay agent.'
}
$project = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
if (!$Output) {
    $timestamp = [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss')
    $Output = Join-Path $project "Logs/qa-updated-levels/$timestamp-$Level-$Agent"
}
$run = [IO.Path]::GetFullPath($Output)
if (Test-Path -LiteralPath $run) { throw "Run directory already exists: $run" }
New-Item -ItemType Directory -Path $run -Force | Out-Null
$gitPath = $project.Replace('\', '/')
$revision = git -c "safe.directory=$gitPath" -C $project rev-parse HEAD
if ($LASTEXITCODE -ne 0) { throw 'Could not identify the game revision.' }
$sourcePaths = @(
    'Assets/PCGDungeon/Scripts/QA/QaGameplayAgent.cs',
    'Assets/PCGDungeon/Scripts/QA/QaGameplayEvaluation.cs',
    'Assets/PCGDungeon/Scripts/QA/QaObservedFloorRecovery.cs',
    'Assets/PCGDungeon/Scripts/QA/QaNavigator4.cs',
    'Assets/PCGDungeon/Scripts/QA/ModelSensorPackage.cs',
    'Assets/PCGDungeon/Scripts/QA/QaPlayerController.cs',
    'Assets/PCGDungeon/Scripts/QA/QaPolicyRunner.cs',
    'Assets/PCGDungeon/Settings/Settings.asset',
    'Assets/PCGDungeon/Settings/CavesSettings.asset',
    'Assets/PCGDungeon/Settings/HellGenerationSettings.asset',
    'Assets/PCGDungeon/Scripts/Generation/PcgDungeonManager.cs',
    'Training/run_gameplay_evaluation.ps1'
)
if ($CavePolicy) {
    $sourcePaths += @(
        'Assets/DemoModels/PCGCaves/pcg_caves.onnx',
        'Assets/Scenes/CavesQaTraining.unity',
        'Assets/PCGDungeon/Scripts/Policy/CavePolicyMapping.cs',
        'Assets/PCGDungeon/Scripts/Policy/PcgPolicyRunner.cs'
    )
}
$hashes = [ordered]@{}
foreach ($source in $sourcePaths) {
    $hashes[$source] = (Get-FileHash -LiteralPath (Join-Path $project $source) -Algorithm SHA256).Hash.ToLowerInvariant()
}
[ordered]@{ game_revision = $revision; sha256 = $hashes } | ConvertTo-Json -Depth 4 |
    Set-Content -LiteralPath (Join-Path $run 'source.json') -Encoding UTF8

$log = Join-Path $run 'unity.log'
$unityArguments = @(
    '-batchmode', '-nographics', '-projectPath', ('"' + $project + '"'),
    '-executeMethod', 'QaGameplayEvaluation.Run', '-logFile', ('"' + $log + '"'),
    '-qaLevel', $Level, '-qaEpisodes', $Episodes, '-qaSeed', $Seed, '-qaActionLimit', $ActionLimit,
    '-qaAgent', $Agent, '-qaOutput', ('"' + $run + '"')
)
if ($CavePolicy) { $unityArguments += @('-qaCavePolicy', '1') }
$process = Start-Process -FilePath $Unity -ArgumentList $unityArguments -WindowStyle Hidden -PassThru
Write-Output "QA evaluation PID $($process.Id), output $run"
$process.WaitForExit()
if ($process.ExitCode -ne 0) { throw "Unity exited with code $($process.ExitCode). See $log" }

$results = @(Get-Content -LiteralPath (Join-Path $run 'episodes.jsonl') | ConvertFrom-Json)
$expectedLevels = if ($Level -eq 'all') { 4 } else { 1 }
if ($results.Count -ne $expectedLevels * $Episodes) {
    throw "Expected $($expectedLevels * $Episodes) episode records, got $($results.Count). See $log"
}
$allLevels = @('Cathedral', 'Caves', 'Catacombs', 'Hell')
$summary = $results | Group-Object level | ForEach-Object {
    $levelOffset = [Array]::IndexOf($allLevels, $_.Name) * 1000
    $expectedSeeds = ($Seed + $levelOffset)..($Seed + $levelOffset + $Episodes - 1)
    $actualSeeds = @($_.Group.seed | Sort-Object)
    if ($actualSeeds.Count -ne $Episodes -or (Compare-Object $expectedSeeds $actualSeeds)) {
        throw "Unexpected seeds for $($_.Name). See $log"
    }
    $clears = @($_.Group | Where-Object clear).Count
    $exits = @($_.Group | Where-Object reason -eq 'exit').Count
    [PSCustomObject]@{
        level = $_.Name
        full_clears = $clears
        episodes = $_.Count
        exits = $exits
        clear_rate = $clears / $_.Count
        reached_95_percent = 20 * $clears -ge 19 * $_.Count
        outcomes = @($_.Group | Group-Object reason | Select-Object Name, Count)
        solved_puzzles = ($_.Group | Measure-Object -Property puzzles_solved -Sum).Sum
        cleared_arenas = ($_.Group | Measure-Object -Property arenas_cleared -Sum).Sum
        enemy_kills = ($_.Group | Measure-Object -Property kills -Sum).Sum
        failures = @($_.Group | Where-Object { !$_.clear } | Select-Object seed, reason, steps, detail)
    }
}
ConvertTo-Json -InputObject @($summary) -Depth 5 |
    Set-Content -LiteralPath (Join-Path $run 'summary.json') -Encoding UTF8
foreach ($row in $summary) {
    Write-Output "$($row.level)  $($row.full_clears)/$($row.episodes) full clears ($($row.exits) exits)"
}
