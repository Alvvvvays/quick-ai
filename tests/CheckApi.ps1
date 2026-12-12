$ErrorActionPreference = 'Stop'
$root = (Get-Item -LiteralPath $PSScriptRoot).Parent.FullName
$output = [IO.Directory]::CreateDirectory((Join-Path $root 'bin\tests')).FullName
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (!(Test-Path -LiteralPath $compiler)) {
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
}
foreach ($suite in @('ChatTests','OfflineTests')) {
    $exe = Join-Path $output "$suite.exe"
    & $compiler /nologo /langversion:5 /codepage:65001 /optimize+ /warnaserror+ "/out:$exe" `
        /reference:System.Net.Http.dll /reference:System.Web.Extensions.dll `
        (Join-Path $root 'ApiClient.cs') (Join-Path $root 'ApiEndpoint.cs') (Join-Path $PSScriptRoot "$suite.cs")
    if ($LASTEXITCODE -ne 0) { throw "Failed to compile $suite." }
    & $exe
    if ($LASTEXITCODE -ne 0) { throw "Failed $suite." }
}
