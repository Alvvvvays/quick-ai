param([string]$OutputPath = (Join-Path $PSScriptRoot 'bin\QuickAI.exe'))
$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
if (!(Test-Path -LiteralPath (Join-Path $framework 'csc.exe'))) {
    $framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319'
}
$compiler = Join-Path $framework 'csc.exe'
$output = [IO.Path]::GetFullPath($OutputPath)
[IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($output)) | Out-Null
$options = @('/nologo', '/target:winexe', '/platform:anycpu', '/langversion:5',
    '/codepage:65001', '/optimize+', '/warnaserror+', "/out:$output",
    "/win32manifest:$PSScriptRoot\QuickAI.manifest", "/win32icon:$PSScriptRoot\QuickAI.ico",
    "/resource:$PSScriptRoot\MainView.xaml,QuickAI.MainView.xaml")
$libraries = @('System.dll', 'System.Core.dll', 'System.Xaml.dll', 'System.Drawing.dll',
    'System.Net.Http.dll', 'System.Security.dll', 'System.Web.Extensions.dll', 'System.Windows.Forms.dll',
    'WPF\WindowsBase.dll', 'WPF\PresentationCore.dll', 'WPF\PresentationFramework.dll')
foreach ($library in $libraries) {
    $options += '/reference:' + (Join-Path $framework $library)
}
$sources = @('Program.cs', 'MainWindow.cs', 'MainWindow.Images.cs', 'AttachedImage.cs', 'MarkdownAnswer.cs', 'MarkdownBlocks.cs', 'MarkdownInline.cs', 'MarkdownMath.cs',
    'Preferences.cs', 'StartupRegistration.cs', 'ApiEndpoint.cs', 'ApiClient.cs', 'Hotkey.cs', 'DesktopShell.cs', 'FloatingOrb.cs', 'FullscreenForeground.cs', 'WordDeck.cs',
    'QuestionArchive.cs', 'HistoryWindow.cs')
foreach ($source in $sources) { $options += Join-Path $PSScriptRoot $source }
& $compiler @options
if ($LASTEXITCODE -ne 0) { throw "C# compiler failed with exit code $LASTEXITCODE" }
Write-Output $output
