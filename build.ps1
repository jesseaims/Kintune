# Crea dist\Kintune.exe: un solo file, con .NET incluso.
$ErrorActionPreference = 'Stop'
dotnet publish "$PSScriptRoot\src\Kintune.csproj" -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true -p:DebugType=none -o "$PSScriptRoot\dist"
if ($LASTEXITCODE -ne 0) { throw 'Compilazione non riuscita.' }
Get-FileHash "$PSScriptRoot\dist\Kintune.exe" -Algorithm SHA256
