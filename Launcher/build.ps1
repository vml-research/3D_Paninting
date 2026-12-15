# 학생 PC 런처 빌드 (지시서 042): dotnet build → Builds/Launcher/PaintWorldLauncher.exe
# 배포 공개키(trust/release-public.json)를 EXE에 넣고, 서버 prepare가 대조할 지문·해시를 옆에 쓴다.
# 공개키는 서버 PC에서 `uv run python launcher_release.py keygen`이 만든다 (개인키는 저장소 밖).
param(
    [string]$TrustFile = (Join-Path $PSScriptRoot 'trust\release-public.json'),
    [string]$OutDir = (Join-Path $PSScriptRoot '..\Builds\Launcher')
)
$ErrorActionPreference = 'Stop'

if (-not (Test-Path -LiteralPath $TrustFile)) {
    throw "배포 공개키가 없습니다: $TrustFile`n서버 PC에서 'cd Server; uv run python launcher_release.py keygen'을 먼저 실행하세요."
}
$TrustFile = (Resolve-Path -LiteralPath $TrustFile).Path
$trust = Get-Content -LiteralPath $TrustFile -Raw -Encoding UTF8 | ConvertFrom-Json
if (-not $trust.n -or -not $trust.e -or -not $trust.fingerprint) { throw "공개키 파일 형식이 다릅니다: $TrustFile" }

$core = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'LauncherCore.cs') -Raw -Encoding UTF8
if ($core -notmatch 'public const int ManagementProtocol = (\d+);') { throw 'LauncherCore.ManagementProtocol을 찾지 못했습니다.' }
$protocol = [int]$Matches[1]

$project = Join-Path $PSScriptRoot 'PaintWorldLauncher.csproj'
& dotnet build $project -c Release --no-incremental -nologo "-p:TrustFile=$TrustFile"
if ($LASTEXITCODE -ne 0) { throw "dotnet build 실패 ($LASTEXITCODE)" }

$built = Join-Path $PSScriptRoot 'bin\Release\net48\PaintWorldLauncher.exe'
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$OutDir = (Resolve-Path -LiteralPath $OutDir).Path
$exe = Join-Path $OutDir 'PaintWorldLauncher.exe'
Copy-Item -LiteralPath $built -Destination $exe -Force
$sha = (Get-FileHash -Algorithm SHA256 -LiteralPath $exe).Hash.ToLowerInvariant()

$utf8 = New-Object System.Text.UTF8Encoding $false
[System.IO.File]::WriteAllText((Join-Path $OutDir 'release-key.fingerprint'), $trust.fingerprint, $utf8)
$info = [ordered]@{ managementProtocol = $protocol; sha256 = $sha; fingerprint = $trust.fingerprint } | ConvertTo-Json
[System.IO.File]::WriteAllText((Join-Path $OutDir 'launcher-build.json'), $info, $utf8)

Write-Host "런처 빌드 완료: $exe"
Write-Host "SHA-256 $sha  (설치 확인 코드 $($sha.Substring(0,4).ToUpper())-$($sha.Substring(4,4).ToUpper()))"
Write-Host "배포 키 지문 $($trust.fingerprint), 관리 프로토콜 $protocol"
