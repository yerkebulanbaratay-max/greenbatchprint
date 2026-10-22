$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'src\GreenBatchPrint.csproj'
$publish = Join-Path $PSScriptRoot 'app-1.0.6'
dotnet publish $project -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -o $publish
if ($LASTEXITCODE -ne 0) { throw "Сборка завершилась с кодом $LASTEXITCODE" }
