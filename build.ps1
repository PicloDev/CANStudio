$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$dotnet = (Get-Command dotnet -ErrorAction Stop).Source

& $dotnet build (Join-Path $root 'CanStudio.sln') -c Release; if ($LASTEXITCODE -ne 0) { throw "dotnet failed" }
& $dotnet publish (Join-Path $root 'src\CanStudio.App\CanStudio.App.csproj') -c Release -r win-x86 --self-contained true -p:PublishSingleFile=false -o (Join-Path $root 'publish\win-x86'); if ($LASTEXITCODE -ne 0) { throw "dotnet failed" }
& $dotnet publish (Join-Path $root 'src\CanStudio.DriverHost\CanStudio.DriverHost.csproj') -c Release -r win-x86 --self-contained true -p:PublishSingleFile=false -o (Join-Path $root 'publish\win-x86\driver-host'); if ($LASTEXITCODE -ne 0) { throw "dotnet failed" }
& $dotnet publish (Join-Path $root 'src\CanStudio.Cli\CanStudio.Cli.csproj') -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -o (Join-Path $root 'publish\cli-win-x64'); if ($LASTEXITCODE -ne 0) { throw "dotnet failed" }
