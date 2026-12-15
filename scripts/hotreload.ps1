param(
    [switch]$IncludeHost,
    [string]$GameRoot = "D:\SteamLibrary\steamapps\common\Touhou Mystia Izakaya",
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$coreProj = Join-Path $repoRoot "src\MystiaNightAI\MystiaNightAI.csproj"
$hostProj = Join-Path $repoRoot "src\MystiaNightAI.Host\MystiaNightAI.Host.csproj"

$pluginsDir = Join-Path $GameRoot "BepInEx\plugins"
$hotReloadDir = Join-Path $GameRoot "BepInEx\hotreload\MystiaNightAI"

# Core 빌드 및 핫 리로드 폴더 배포
Write-Host "[1/2] Core 빌드 중..." -ForegroundColor Cyan
dotnet build $coreProj -c $Configuration --nologo
if ($LASTEXITCODE -ne 0) {
    throw "Core 빌드 실패 (exit code: $LASTEXITCODE)"
}

New-Item -ItemType Directory -Path $hotReloadDir -Force | Out-Null
$coreBinDir = Join-Path $repoRoot "src\MystiaNightAI\bin\$Configuration\net6.0"
Copy-Item (Join-Path $coreBinDir "MystiaNightAI.dll") $hotReloadDir -Force
if (Test-Path (Join-Path $coreBinDir "MystiaNightAI.pdb")) {
    Copy-Item (Join-Path $coreBinDir "MystiaNightAI.pdb") $hotReloadDir -Force
}
Write-Host "Core 배포 완료: $hotReloadDir" -ForegroundColor Green

# Host 초기 배포 (게임 재시작 1회 필요)
if ($IncludeHost) {
    Write-Host "[2/2] Host 빌드 및 배포 중..." -ForegroundColor Cyan
    dotnet build $hostProj -c $Configuration --nologo
    if ($LASTEXITCODE -ne 0) {
        throw "Host 빌드 실패 (exit code: $LASTEXITCODE)"
    }

    New-Item -ItemType Directory -Path $pluginsDir -Force | Out-Null
    $hostBinDir = Join-Path $repoRoot "src\MystiaNightAI.Host\bin\$Configuration\net6.0"
    Copy-Item (Join-Path $hostBinDir "MystiaNightAI.Host.dll") $pluginsDir -Force

    # 구 단일 플러그인 DLL이 남아 있으면 BepInEx 중복 로드 방지를 위해 제거
    $legacyCoreInPlugins = Join-Path $pluginsDir "MystiaNightAI.dll"
    if (Test-Path $legacyCoreInPlugins) {
        Remove-Item $legacyCoreInPlugins -Force
        Write-Host "구 플러그인 제거 완료: $legacyCoreInPlugins" -ForegroundColor Yellow
    }

    Write-Host "Host 배포 완료: $pluginsDir\MystiaNightAI.Host.dll" -ForegroundColor Green
}

Write-Host "완료! 인게임에서 Num4를 누르면 최신 Core가 즉시 반영됩니다." -ForegroundColor Magenta
