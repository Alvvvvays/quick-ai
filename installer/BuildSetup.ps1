param([string]$OutputPath = (Join-Path $PSScriptRoot '..\bin\QuickAI-Setup.exe'))
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$destination = [IO.Path]::GetFullPath($OutputPath)
$outputDir = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($destination)).FullName
$app = Join-Path $outputDir 'QuickAI.exe'
$msi = Join-Path $outputDir 'QuickAI.msi'
if ($destination -eq $app -or $destination -eq $msi) { throw 'Choose a separate name for the setup executable.' }
& (Join-Path $root 'build.ps1') -OutputPath $app
& (Join-Path $PSScriptRoot 'BuildMsi.ps1') -AppPath $app -OutputPath $msi
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (!(Test-Path -LiteralPath $compiler)) { $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
$options = @('/nologo','/langversion:5','/target:winexe','/platform:anycpu','/optimize+','/warnaserror+','/codepage:65001',
    '/reference:System.dll','/reference:System.Core.dll','/reference:System.Windows.Forms.dll','/reference:System.Drawing.dll',
    "/out:$destination","/resource:$msi,QuickAI.Setup.msi","/win32icon:$root\QuickAI.ico",
    "/win32manifest:$PSScriptRoot\Setup.manifest",(Join-Path $PSScriptRoot 'Setup.cs'))
& $compiler @options
if ($LASTEXITCODE -ne 0) { throw "Setup compiler failed with exit code $LASTEXITCODE" }
Write-Output $destination
