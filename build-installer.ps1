# Builds the System Mania installer and update packages into .\Releases.
# Requires the .NET 10 SDK. The packaging tool (vpk) is restored from dotnet-tools.json.
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

[xml]$project = Get-Content .\SystemMania.csproj
$version = $project.Project.PropertyGroup.Version
Write-Host "Building System Mania $version"

git submodule update --init
if ($LASTEXITCODE -ne 0) { throw 'The common code could not be fetched.' }
dotnet tool restore
if (Test-Path .\publish) { Remove-Item .\publish -Recurse -Force }
dotnet publish .\SystemMania.csproj -c Release -r win-x64 --self-contained true -o .\publish
if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }

dotnet vpk pack --packId SystemMania --packVersion $version --packDir .\publish `
    --mainExe SystemMania.exe --packTitle 'System Mania' --icon .\app.ico --outputDir .\Releases
if ($LASTEXITCODE -ne 0) { throw 'Packaging failed.' }

Write-Host "Done. Installer: .\Releases\SystemMania-win-Setup.exe"
