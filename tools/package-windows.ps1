param([string]$GamePath = 'E:\My Summer Car')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$mods = Join-Path $GamePath 'Mods'
$stage = Join-Path ([IO.Path]::GetTempPath()) ([Guid]::NewGuid().ToString('N'))
$package = Join-Path $stage 'Mods'
$server = Join-Path $package 'Assets\MscMpClient\Server'
$refs = Join-Path $package 'References'
$output = Join-Path $root 'bin\My.Summer.Multi-win-x64.zip'

dotnet build (Join-Path $root 'MscMp.Client') -c Release "-p:GamePath=$GamePath"
if ($LASTEXITCODE) { throw 'Сборка мода завершилась ошибкой.' }
dotnet publish (Join-Path $root 'MscMp.Server') -c Release -r win-x64 --self-contained true -o $server
if ($LASTEXITCODE) { throw 'Сборка домашнего сервера завершилась ошибкой.' }
New-Item -ItemType Directory -Force $refs, (Split-Path $output) | Out-Null
Copy-Item (Join-Path $mods 'MscMpClient.dll') $package
Copy-Item (Join-Path $mods 'References\MscMp.Shared.dll') $refs
Compress-Archive -LiteralPath $package -DestinationPath $output -Force
Write-Output $output
