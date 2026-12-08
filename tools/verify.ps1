<#
.SYNOPSIS
  Automated repository guardrail for Micro850 PLC + FactoryTalk Optix 1.4.0.938 HMI.
.DESCRIPTION
  Runs deterministic checks in <5 seconds:
    1. Compiles WriteMatches.csproj via Optix's bundled .NET 6 SDK (0 errors, 0 warnings).
    2. Enforces single-source-of-truth for GenerateHMI.cs and SVG asset parity.
    3. Verifies PLC ST <-> Local/Global CSV <-> GenerateHMI.cs tag contract (57 tags, Z_DOWN polarity, TIME blank init, single-point TON calls).
    4. Verifies every [ExportMethod] in GenerateHMI.cs is registered in NetLogic.yaml.
#>
[CmdletBinding()]
param(
    [switch]$SkipDotnetBuild
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$failures = New-Object System.Collections.Generic.List[string]

function Pass([string]$msg) { Write-Host "[PASS] $msg" -ForegroundColor Green }
function Fail([string]$msg) { Write-Host "[FAIL] $msg" -ForegroundColor Red; $script:failures.Add($msg) }

# --- Paths ---
$optixDotnet = "D:\MYSOFTWAREOFtechnology\OPtixOFLuoKEWeiER\Studio 1.4.0.938\Tools\DotNetSdk\dotnet.exe"
$csproj      = Join-Path $repoRoot "hmi\project\WriteMatches\ProjectFiles\NetSolution\WriteMatches.csproj"
$genCs       = Join-Path $repoRoot "hmi\project\WriteMatches\ProjectFiles\NetSolution\GenerateHMI.cs"
$dupGenCs    = Join-Path $repoRoot "hmi\scripts\GenerateHMI.cs"
$netLogicYml = Join-Path $repoRoot "hmi\project\WriteMatches\Nodes\NetLogic\NetLogic.yaml"
$stPath      = Join-Path $repoRoot "plc\st\Draw_HNUST.st"
$globalCsv   = Join-Path $repoRoot "plc\vars\Optix_GlobalVars.csv"
$localCsv    = Join-Path $repoRoot "plc\vars\Draw_HNUST_LocalVars.csv"

Write-Host "=== 1. Single Source of Truth & Asset Parity ==="
if (Test-Path $dupGenCs) {
    Fail "Duplicate script exists at hmi/scripts/GenerateHMI.cs (SSOT is hmi/project/WriteMatches/ProjectFiles/NetSolution/GenerateHMI.cs)."
} else {
    Pass "GenerateHMI.cs single source of truth confirmed."
}

foreach ($svg in @("xy_grid_backdrop.svg", "z_leadscrew_backdrop.svg")) {
    $src = Join-Path $repoRoot "hmi\assets\$svg"
    $dst = Join-Path $repoRoot "hmi\project\WriteMatches\ProjectFiles\res\$svg"
    if (-not (Test-Path $src) -or -not (Test-Path $dst)) {
        Fail "Missing SVG asset pair for $svg."
    } elseif ((Get-FileHash $src).Hash -ne (Get-FileHash $dst).Hash) {
        Fail "SVG drift detected between hmi/assets/$svg and ProjectFiles/res/$svg."
    } else {
        Pass "SVG parity verified: $svg"
    }
}

Write-Host "`n=== 2. PLC ST & CSV Invariants (CCW ISaGRAF Rules) ==="
$stText = Get-Content $stPath -Raw -Encoding UTF8
$tonWaitCalls = ([regex]::Matches($stText, '\bTON_Wait\s*\(')).Count
$tonGapCalls  = ([regex]::Matches($stText, '\bTON_Gap\s*\(')).Count
$tonHbCalls   = ([regex]::Matches($stText, '\bTON_Hb\s*\(')).Count
if ($tonWaitCalls -ne 1 -or $tonGapCalls -ne 1 -or $tonHbCalls -ne 1) {
    Fail "CCW single-point TON violation: TON_Wait=$tonWaitCalls, TON_Gap=$tonGapCalls, TON_Hb=$tonHbCalls (expected 1 each)."
} else {
    Pass "CCW single-point TON rule verified (TON_Wait=1, TON_Gap=1, TON_Hb=1)."
}

$localRows = Import-Csv $localCsv
$badTime = $localRows | Where-Object { $_.DataType -eq "TIME" -and -not [string]::IsNullOrWhiteSpace($_.InitialValue) }
if ($badTime.Count -gt 0) {
    Fail "TIME local variable(s) have non-blank InitialValue: $(($badTime | ForEach-Object Name) -join ', ')"
} else {
    Pass "All TIME local variables leave InitialValue blank."
}

$zDownRow = $localRows | Where-Object { $_.Name -eq "Z_DOWN" } | Select-Object -First 1
if (-not $zDownRow -or ([double]$zDownRow.InitialValue) -ge 0) {
    Fail "Z_DOWN InitialValue must be negative (paper is -Z); got '$($zDownRow.InitialValue)'."
} else {
    Pass "Z-axis polarity verified (Z_DOWN = $($zDownRow.InitialValue))."
}

Write-Host "`n=== 3. PLC <-> Optix Tag Contract Parity ==="
$genText = Get-Content $genCs -Raw -Encoding UTF8
$globalRows = Import-Csv $globalCsv

# Extract BuildPlcInterfaceModel() and SetupOfflineMicro850AndBind() bodies
$modelMatch = [regex]::Match($genText, 'BuildPlcInterfaceModel\(\)[\s\S]*?(?=private Dictionary<string, IUAVariable> BuildUiStateModel)')
$mcMatch    = [regex]::Match($genText, 'SetupOfflineMicro850AndBind\(\)[\s\S]*?(?=private static void CollectPlcTags)')

$modelTags = [regex]::Matches($modelMatch.Value, 'Add(?:Bool|Int32|Float|FloatArray|BoolArray)\("([^"]+)"') | ForEach-Object { $_.Groups[1].Value }
$mcTags    = [regex]::Matches($mcMatch.Value, 'AddMcTag\("([^"]+)"') | ForEach-Object { $_.Groups[1].Value }

if ($modelTags.Count -eq 0 -or $modelTags.Count -ne $mcTags.Count) {
    Fail "Tag count mismatch: BuildPlcInterfaceModel=$($modelTags.Count), SetupOfflineMicro850AndBind=$($mcTags.Count)."
} else {
    Pass "Model/PLC_Interface and Micro850 CIP tag counts match ($($modelTags.Count) tags)."
}

$missingInSt    = @()
$missingInModel = @()
$missingInMc    = @()
foreach ($row in $globalRows) {
    $n = $row.Name
    if ($stText -notmatch "\b$([regex]::Escape($n))\b") { $missingInSt += $n }
    if ($modelTags -notcontains $n) { $missingInModel += $n }
    if ($mcTags -notcontains $n) { $missingInMc += $n }
}

if ($missingInSt.Count -gt 0)    { Fail "Optix_GlobalVars missing in Draw_HNUST.st: $($missingInSt -join ', ')" }
if ($missingInModel.Count -gt 0) { Fail "Optix_GlobalVars missing in BuildPlcInterfaceModel: $($missingInModel -join ', ')" }
if ($missingInMc.Count -gt 0)    { Fail "Optix_GlobalVars missing in SetupOfflineMicro850AndBind: $($missingInMc -join ', ')" }
if ($missingInSt.Count -eq 0 -and $missingInModel.Count -eq 0 -and $missingInMc.Count -eq 0) {
    Pass "All $($globalRows.Count) HMI_* tags verified across Draw_HNUST.st, Model/PLC_Interface, and Micro850 CIP tags."
}

Write-Host "`n=== 4. NetLogic.yaml <-> [ExportMethod] Registration ==="
$ymlText = Get-Content $netLogicYml -Raw -Encoding UTF8
$exportedMethods = [regex]::Matches($genText, '\[ExportMethod\]\s*public\s+void\s+(\w+)\s*\(') | ForEach-Object { $_.Groups[1].Value }
foreach ($m in $exportedMethods) {
    if ($ymlText -notmatch "Name:\s*$([regex]::Escape($m))\b") {
        Fail "[ExportMethod] '$m' is not registered in Nodes/NetLogic/NetLogic.yaml."
    }
}
if ($exportedMethods.Count -gt 0 -and ($failures | Where-Object { $_ -match 'NetLogic\.yaml' }).Count -eq 0) {
    Pass "All $($exportedMethods.Count) [ExportMethod] commands registered in NetLogic.yaml ($($exportedMethods -join ', '))."
}

Write-Host "`n=== 4B. 3D Digital Twin Assets & RuntimeNetLogic ==="
$twinCs = Join-Path $repoRoot "hmi\project\WriteMatches\ProjectFiles\NetSolution\DigitalTwinServer.cs"
if (-not (Test-Path $twinCs)) {
    Fail "Missing DigitalTwinServer.cs at $twinCs."
} elseif ($ymlText -notmatch "Name:\s*DigitalTwinServer\b") {
    Fail "DigitalTwinServer is not registered in Nodes/NetLogic/NetLogic.yaml."
} else {
    Pass "DigitalTwinServer.cs exists and is registered in NetLogic.yaml."
}

$webDir = Join-Path $repoRoot "hmi\project\WriteMatches\ProjectFiles\web"
$requiredWebFiles = @(
    "index.html",
    "app.js",
    "ai-writer.html",
    "ai-writer.js",
    "writer-canvas.js",
    "vector-importers.js",
    "rag-chat.html",
    "rag-chat.js",
    "ops-center.html",
    "ops-center.js",
    "i18n\zh-CN.js",
    "i18n\en-US.js",
    "data\strokes_zh.json",
    "data\rag_index.json",
    "vendor\three.module.min.js",
    "vendor\OrbitControls.js",
    "vendor\GLTFLoader.js",
    "vendor\BufferGeometryUtils.js"
)
$missingWeb = @()
foreach ($wf in $requiredWebFiles) {
    if (-not (Test-Path (Join-Path $webDir $wf))) { $missingWeb += $wf }
}
if ($missingWeb.Count -gt 0) {
    Fail "Missing offline 3D Twin / AI Writer web file(s): $($missingWeb -join ', ')"
} else {
    Pass "All $($requiredWebFiles.Count) offline 3D Twin & AI Writer web files present."
}

$nodeCmd = Get-Command node -ErrorAction SilentlyContinue
if ($nodeCmd) {
    $jsErrors = @()
    Get-ChildItem (Join-Path $webDir "*.js"), (Join-Path $webDir "i18n\*.js") | ForEach-Object {
        $chk = & $nodeCmd.Source --check $_.FullName 2>&1
        if ($LASTEXITCODE -ne 0) { $jsErrors += "$($_.Name): $chk" }
    }
    if ($jsErrors.Count -gt 0) {
        Fail "JS syntax error(s): $($jsErrors -join ' | ')"
    } else {
        Pass "All offline web JS modules passed node --check syntax verification."
    }
}

# Verify DigitalTwinServer [ExportMethod] registration
$twinText = Get-Content $twinCs -Raw -Encoding UTF8

# ADR-0012 guard: the HTTP request pipeline must never write PLC variables directly; only WebPlcWrite() (allowlist-gated) may.
$hStart = $twinText.IndexOf('private async Task HandleRequestAsync')
$hEnd   = $twinText.IndexOf('private void SwitchOptixScreenByKey')
if ($hStart -lt 0 -or $hEnd -le $hStart) {
    Fail "ADR-0012 guard could not locate HandleRequestAsync region in DigitalTwinServer.cs."
} else {
    $handlerBody = $twinText.Substring($hStart, $hEnd - $hStart)
    $directWrites = ([regex]::Matches($handlerBody, '\bWritePlcVar\s*\(')).Count
    if ($directWrites -gt 0) {
        Fail "ADR-0012 violation: HandleRequestAsync contains $directWrites direct WritePlcVar() call(s); route through WebPlcWrite()."
    } else {
        Pass "ADR-0012 guard: HTTP pipeline has zero direct PLC writes (all via allowlist-gated WebPlcWrite)."
    }
}
$allowMatch = [regex]::Match($twinText, 'WebWriteAllowlist\s*=\s*new\(StringComparer\.Ordinal\)\s*\{([\s\S]*?)\};')
$forbidden  = @('HMI_StartDyn','HMI_StartHNUST','HMI_JogZDown','HMI_JogZUp','HMI_CalRecord','HMI_CalGoMid','HMI_Stop','HMI_DynX','HMI_DynY','HMI_DynPen','HMI_DynDiag','HMI_DynCount','HMI_DynSeq','HMI_DynCrc','HMI_DynIsLast')
$badAllow   = $forbidden | Where-Object { $allowMatch.Groups[1].Value -match "`"$_`"" }
if (-not $allowMatch.Success) {
    Fail "ADR-0012 guard: WebWriteAllowlist not found in DigitalTwinServer.cs."
} elseif ($badAllow) {
    Fail "ADR-0012 violation: WebWriteAllowlist contains forbidden motion/trigger variable(s): $($badAllow -join ', ')"
} else {
    Pass "ADR-0012 guard: Web write allowlist excludes all trajectory-trigger / jog / e-stop variables."
}
$twinMethods = [regex]::Matches($twinText, '\[ExportMethod\]\s*public\s+void\s+(\w+)\s*\(') | ForEach-Object { $_.Groups[1].Value }
$missingTwinMethods = @()
foreach ($tm in $twinMethods) {
    if ($ymlText -notmatch "Name:\s*$([regex]::Escape($tm))\b") { $missingTwinMethods += $tm }
}
if ($missingTwinMethods.Count -gt 0) {
    Fail "DigitalTwinServer [ExportMethod] not registered in NetLogic.yaml: $($missingTwinMethods -join ', ')"
} else {
    Pass "All $($twinMethods.Count) DigitalTwinServer [ExportMethod] commands registered in NetLogic.yaml ($($twinMethods -join ', '))."
}

# Verify offline Chinese stroke library & .gitignore API key protection
$zhPath = Join-Path $webDir "data\strokes_zh.json"
if (Test-Path $zhPath) {
    $zhJson = Get-Content $zhPath -Raw -Encoding UTF8 | ConvertFrom-Json
    $zhCount = [int]$zhJson.meta.count
    if ($zhCount -lt 3000) {
        Fail "Offline Chinese stroke library too small: $zhCount chars (expected >= 3000)."
    } else {
        Pass "Offline canonical Chinese stroke library verified ($zhCount chars)."
    }
}

$ragPath = Join-Path $webDir "data\rag_index.json"
if (Test-Path $ragPath) {
    $ragJson = Get-Content $ragPath -Raw -Encoding UTF8 | ConvertFrom-Json
    $ragChunks = [int]$ragJson.meta.chunkCount
    $ragMedia  = [int]$ragJson.meta.mediaCount
    if ($ragChunks -lt 50 -or $ragMedia -lt 6) {
        Fail "Offline multimodal RAG index incomplete: chunks=$ragChunks, media=$ragMedia."
    } else {
        Pass "Offline multimodal RAG index verified ($ragChunks chunks, $ragMedia engineering media cards)."
    }
}
$gitignorePath = Join-Path $repoRoot ".gitignore"
$gitignoreText = if (Test-Path $gitignorePath) { Get-Content $gitignorePath -Raw -Encoding UTF8 } else { "" }
if ($gitignoreText -notmatch 'llm_config\.json' -or $gitignoreText -notmatch '\*\.sqlite') {
    Fail ".gitignore must ignore llm_config.json and *.sqlite runtime files."
} else {
    Pass ".gitignore protects local llm_config.json secrets and runtime SQLite files."
}

$glbSrc = Join-Path $repoRoot "hmi\assets\writing_machine.glb"
$glbDst = Join-Path $webDir "models\writing_machine.glb"
if (-not (Test-Path $glbSrc) -or -not (Test-Path $glbDst)) {
    Fail "Missing writing_machine.glb pair (hmi/assets vs ProjectFiles/web/models)."
} elseif ((Get-FileHash $glbSrc).Hash -ne (Get-FileHash $glbDst).Hash) {
    Fail "GLB drift detected between hmi/assets/writing_machine.glb and ProjectFiles/web/models/writing_machine.glb."
} else {
    $magicBytes = [System.IO.File]::ReadAllBytes($glbSrc)[0..3]
    $magicStr = [System.Text.Encoding]::ASCII.GetString($magicBytes)
    if ($magicStr -ne "glTF") {
        Fail "Invalid GLB magic header in writing_machine.glb: got '$magicStr', expected 'glTF'."
    } else {
        Pass "writing_machine.glb parity & glTF 2.0 header verified ($([Math]::Round((Get-Item $glbSrc).Length / 1KB, 1)) KB)."
    }
}

Write-Host "`n=== 5. Optix 1.4.0.938 C# Build Check ==="
if ($SkipDotnetBuild) {
    Write-Host "[SKIP] Dotnet build skipped by flag." -ForegroundColor Yellow
} elseif (-not (Test-Path $optixDotnet)) {
    Write-Host "[SKIP] Optix bundled dotnet.exe not found at $optixDotnet." -ForegroundColor Yellow
} else {
    $buildOut = & $optixDotnet build $csproj --nologo -v minimal -warnaserror 2>&1
    if ($LASTEXITCODE -ne 0) {
        $buildOut | ForEach-Object { Write-Host $_ }
        Fail "WriteMatches.csproj build failed (exit code $LASTEXITCODE)."
    } else {
        Pass "WriteMatches.csproj compiled cleanly (0 errors, 0 warnings)."
    }
}

Write-Host ""
if ($failures.Count -gt 0) {
    Write-Host "VERIFY FAILED ($($failures.Count) issue(s))." -ForegroundColor Red
    exit 1
} else {
    Write-Host "ALL CHECKS PASSED." -ForegroundColor Green
    exit 0
}
