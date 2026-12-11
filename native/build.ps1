<# Builds and stages the optional native components: early startup's loader and guard, and the Windows-key helper.
   Does not run, register or enable any of them. It does run the two check programs built with them, which show
   nothing: one works on made-up key presses, the other on a registry key of its own that it deletes again. #>
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$nativeBuild = Join-Path $repo 'artifacts\native'
$stage = Join-Path $repo 'artifacts\early-startup'
cmake -S $PSScriptRoot -B $nativeBuild -G 'Visual Studio 17 2022' -A x64
if ($LASTEXITCODE -ne 0) { throw 'CMake configuration failed' }
cmake --build $nativeBuild --config Release --parallel
if ($LASTEXITCODE -ne 0) { throw 'Native build failed' }
foreach ($check in @('ClearStart.WinKeyCheck.exe', 'ClearStart.TaskbarEdgeCheck.exe')) {
    & (Join-Path $nativeBuild "Release\$check")
    if ($LASTEXITCODE -ne 0) { throw "$check failed" }
}
dotnet publish (Join-Path $repo 'src\ClearStart.csproj') -c Release -r win-x64 --self-contained true -p:PublishReadyToRun=true -o $stage
if ($LASTEXITCODE -ne 0) { throw 'ClearStart publish failed' }
foreach ($name in @('ClearStart.Loader.exe', 'ClearStart.ExplorerGuard.dll', 'ClearStart.WinKey.exe')) {
    Copy-Item -LiteralPath (Join-Path $nativeBuild "Release\$name") -Destination $stage
}
Copy-Item -LiteralPath (Join-Path $nativeBuild 'Detours-LICENSE.txt') -Destination $stage
Write-Host "Built the disabled early-startup candidate in $stage"
