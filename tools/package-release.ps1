param(
    [string]$RuntimeIdentifier = "win-x64",
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$projectPath = Join-Path $repoRoot "src\ModbusTool.App\ModbusTool.App.csproj"
$releaseRoot = Join-Path $repoRoot "release"
$publishDir = Join-Path $releaseRoot "ModbusTool-$RuntimeIdentifier"
$zipPath = Join-Path $releaseRoot "ModbusTool-$RuntimeIdentifier.zip"

if (Test-Path $publishDir) {
    Remove-Item -LiteralPath $publishDir -Recurse -Force
}

if (Test-Path $zipPath) {
    Remove-Item -LiteralPath $zipPath -Force
}

New-Item -ItemType Directory -Path $releaseRoot -Force | Out-Null

dotnet publish $projectPath `
    --configuration $Configuration `
    --runtime $RuntimeIdentifier `
    --self-contained true `
    --output $publishDir `
    -p:PublishSingleFile=false `
    -p:DebugType=None `
    -p:DebugSymbols=false

if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE"
}

$readmePath = Join-Path $publishDir "README.txt"
@(
    "Modbus device monitor",
    "",
    "How to start:",
    "1. Double-click ModbusTool.App.exe.",
    "2. Logs are saved in the logs folder beside the exe.",
    "3. Important Excel logs are saved by date, for example important-logs-2026-07-09.xlsx.",
    "",
    "Notes:",
    "- This is a self-contained Windows package. Visual Studio and .NET SDK are not required on the target PC.",
    "- If Windows Firewall asks for permission, allow access to the device network.",
    "- Check device IP, port, and PC network segment before use."
) | Set-Content -LiteralPath $readmePath -Encoding UTF8

Compress-Archive -Path (Join-Path $publishDir "*") -DestinationPath $zipPath -Force

Write-Host "Publish folder: $publishDir"
Write-Host "Zip package: $zipPath"
