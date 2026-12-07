param(
    [Parameter(Mandatory=$true)][string]$AppPath,
    [Parameter(Mandatory=$true)][string]$OutputPath,
    [string]$ProductVersion
)
$ErrorActionPreference = 'Stop'
$app = (Get-Item -LiteralPath $AppPath).FullName
$output = [IO.Path]::GetFullPath($OutputPath)
$outputDirectory = [IO.Path]::GetDirectoryName($output)
[IO.Directory]::CreateDirectory($outputDirectory) | Out-Null
$stage = Join-Path $outputDirectory ('.msi-build-' + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($stage) | Out-Null

function Write-Table([string]$name, [string[]]$rows) {
    $path = Join-Path $stage ($name + '.idt')
    $content = ($rows | ForEach-Object { $_.Replace('~', "`t") }) -join "`r`n"
    [IO.File]::WriteAllText($path, $content + "`r`n", [Text.Encoding]::ASCII)
    $db.Import($stage, $name + '.idt')
}
function Add-Stream([string]$table, [string]$name, [string]$path) {
    $view = $db.OpenView(('INSERT INTO `{0}` (`Name`, `Data`) VALUES (?, ?)' -f $table))
    $record = $installer.CreateRecord(2)
    try {
        $record.StringData(1) = $name
        $record.SetStream(2, $path)
        $view.Execute($record)
    } finally {
        $view.Close()
        [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($record)
        [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($view)
    }
}
function Set-Summary([int]$index, $value) {
    $summary.GetType().InvokeMember('Property', [Reflection.BindingFlags]::SetProperty, $null, $summary, @($index,$value)) | Out-Null
}

$installer = $db = $summary = $null
try {
    $file = Get-Item -LiteralPath $app
    $info = $file.VersionInfo
    $fileVersion = '{0}.{1}.{2}.{3}' -f $info.FileMajorPart,$info.FileMinorPart,$info.FileBuildPart,$info.FilePrivatePart
    if (!$ProductVersion) { $ProductVersion = '{0}.{1}.{2}' -f $info.FileMajorPart,$info.FileMinorPart,$info.FileBuildPart }
    if ($ProductVersion -notmatch '^\d+\.\d+\.\d+$') { throw 'ProductVersion must have three numeric fields.' }
    $version = [Version]$ProductVersion
    if ($version.Major -gt 255 -or $version.Minor -gt 255 -or $version.Build -gt 65535) { throw 'ProductVersion exceeds MSI field limits.' }
    $ProductVersion = $version.ToString(3)
    $versionHex = '{0:X2}{1:X2}{2:X4}' -f $version.Major,$version.Minor,$version.Build
    $product = '{C91248FA-F583-426E-A227-5141' + $versionHex + '}'
    $upgrade = '{B7EB05D3-BF56-4015-AEAD-B102AA8508C3}'
    $component = '{A58D854A-A883-47D5-9EBB-FD45C5ABA673}'
    $registryRun = 'Software\Microsoft\Windows\CurrentVersion\Run'
    $package = [Guid]::NewGuid().ToString('B').ToUpperInvariant()
    $msiPath = Join-Path $stage 'QuickAI.msi'
    Copy-Item -LiteralPath $app -Destination (Join-Path $stage 'QuickAI.exe')
    Push-Location -LiteralPath $stage
    try {
        & (Join-Path $env:WINDIR 'System32\makecab.exe') /D CompressionType=MSZIP QuickAI.exe payload.cab | Out-Null
        if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath 'payload.cab' -PathType Leaf)) { throw 'makecab failed.' }
    } finally { Pop-Location }

    $installer = New-Object -ComObject WindowsInstaller.Installer
    $db = $installer.OpenDatabase($msiPath, 3)
    $summary = $db.SummaryInformation(12)
    Set-Summary 1 ([int]1252)
    Set-Summary 2 'Installation Database'
    Set-Summary 3 'Quick AI'
    Set-Summary 4 'Quick AI'
    Set-Summary 7 'Intel;1033'
    Set-Summary 9 $package
    Set-Summary 14 ([int]500)
    # Compressed source (2) + no elevated privileges required (8).
    Set-Summary 15 ([int]10)
    Set-Summary 18 'Quick AI MSI builder'
    $summary.Persist()

    Write-Table 'Property' @(
        'Property~Value','s72~l0','Property~Property',
        "ProductCode~$product","UpgradeCode~$upgrade","ProductVersion~$ProductVersion",
        'ProductLanguage~1033','ProductName~Quick AI','Manufacturer~Quick AI','INSTALLLEVEL~1',
        'ARPNOMODIFY~1','ARPNOREPAIR~1','ARPPRODUCTICON~QuickAI.ico',
        'SecureCustomProperties~OLDERFOUND;NEWERFOUND;STARTUPENABLED'
    )
    Write-Table 'Directory' @(
        'Directory~Directory_Parent~DefaultDir','s72~S72~l255','Directory~Directory',
        'TARGETDIR~~SourceDir','LocalAppDataFolder~TARGETDIR~.','LocalPrograms~LocalAppDataFolder~Programs',
        'INSTALLFOLDER~LocalPrograms~QuickAI','ProgramMenuFolder~TARGETDIR~.'
    )
    Write-Table 'Component' @(
        'Component~ComponentId~Directory_~Attributes~Condition~KeyPath','s72~S38~s72~i2~S255~S72','Component~Component',
        "Application~$component~INSTALLFOLDER~0~~QuickAI.exe"
    )
    Write-Table 'Feature' @(
        'Feature~Feature_Parent~Title~Description~Display~Level~Directory_~Attributes',
        's38~S38~L64~L255~I2~i2~S72~i2','Feature~Feature',
        'QuickAI~~Quick AI~~1~1~INSTALLFOLDER~0'
    )
    Write-Table 'FeatureComponents' @(
        'Feature_~Component_','s38~s72','FeatureComponents~Feature_~Component_','QuickAI~Application'
    )
    Write-Table 'File' @(
        'File~Component_~FileName~FileSize~Version~Language~Attributes~Sequence',
        's72~s72~l255~i4~S72~S20~I2~i2','File~File',
        ('QuickAI.exe~Application~QuickAI.exe~{0}~{1}~~16896~1' -f $file.Length,$fileVersion)
    )
    Write-Table 'Media' @(
        'DiskId~LastSequence~DiskPrompt~Cabinet~VolumeLabel~Source',
        'i2~i2~L64~S255~S32~S72','Media~DiskId','1~1~~#payload.cab~~'
    )
    Add-Stream '_Streams' 'payload.cab' (Join-Path $stage 'payload.cab')
    Write-Table 'Icon' @('Name~Data','s72~v0','Icon~Name')
    Add-Stream 'Icon' 'QuickAI.ico' (Join-Path (Split-Path -Parent $PSScriptRoot) 'QuickAI.ico')
    Write-Table 'Shortcut' @(
        'Shortcut~Directory_~Name~Component_~Target~Arguments~Description~Hotkey~Icon_~IconIndex~ShowCmd~WkDir',
        's72~s72~l128~s72~s72~S255~L255~I2~S72~I2~I2~S72','Shortcut~Shortcut',
        'StartMenuShortcut~ProgramMenuFolder~QUICKAI|Quick AI~Application~[#QuickAI.exe]~~Quick AI~~~~1~INSTALLFOLDER'
    )
    Write-Table 'Registry' @(
        'Registry~Root~Key~Name~Value~Component_','s72~i2~l255~L255~L0~s72','Registry~Registry',
        ('Startup~1~{0}~QuickAI~"[#QuickAI.exe]" --startup~Application' -f $registryRun)
    )
    # AppSearch joins these MSI schema tables even when there is only a raw Registry search.
    # CurrentRun deliberately has no Signature row so its registry value is returned verbatim.
    Write-Table 'Signature' @(
        'Signature~FileName~MinVersion~MaxVersion~MinSize~MaxSize~MinDate~MaxDate~Languages',
        's72~s255~S20~S20~I4~I4~I4~I4~S255','Signature~Signature'
    )
    Write-Table 'DrLocator' @('Signature_~Parent~Path~Depth','s72~S72~S255~I2','DrLocator~Signature_~Parent~Path')
    Write-Table 'CompLocator' @('Signature_~ComponentId~Type','s72~s38~I2','CompLocator~Signature_')
    Write-Table 'IniLocator' @(
        'Signature_~FileName~Section~Key~Field~Type','s72~s255~s96~s128~I2~I2','IniLocator~Signature_'
    )
    Write-Table 'RegLocator' @(
        'Signature_~Root~Key~Name~Type','s72~i2~s255~S255~I2','RegLocator~Signature_',
        ('CurrentRun~1~{0}~QuickAI~2' -f $registryRun)
    )
    Write-Table 'AppSearch' @('Property~Signature_','s72~s72','AppSearch~Property~Signature_','RUNONLOGIN~CurrentRun')
    Write-Table 'Upgrade' @(
        'UpgradeCode~VersionMin~VersionMax~Language~Attributes~Remove~ActionProperty',
        's38~S20~S20~S255~i4~S255~s72','Upgrade~UpgradeCode~VersionMin~VersionMax~Language~Attributes',
        "${upgrade}~~${ProductVersion}~~0~~OLDERFOUND",
        "${upgrade}~${ProductVersion}~~~2~~NEWERFOUND"
    )
    Write-Table 'LaunchCondition' @(
        'Condition~Description','s255~l255','LaunchCondition~Condition',
        'Installed OR NOT NEWERFOUND~A newer version of Quick AI is already installed.',
        'NOT ALLUSERS~Quick AI supports per-user installation only.'
    )
    Write-Table 'CustomAction' @(
        'Action~Type~Source~Target','s72~i2~S72~S255','CustomAction~Action','SaveInstallLocation~51~ARPINSTALLLOCATION~[INSTALLFOLDER]'
    )
    # Startup is the only Registry row. Keep its component installed in both modes so a later
    # in-app opt-in is still removed on uninstall. AppSearch snapshots the prior value before
    # a major upgrade removes its predecessor, and repair never turns an absent value back on.
    $startup = '(STARTUPENABLED = "1") OR ((NOT STARTUPENABLED) AND (RUNONLOGIN OR (NOT Installed AND NOT OLDERFOUND)))'
    Write-Table 'InstallExecuteSequence' @(
        'Action~Condition~Sequence','s72~S255~I2','InstallExecuteSequence~Action',
        'FindRelatedProducts~~25','AppSearch~~50','LaunchConditions~~100','CostInitialize~~800','FileCost~~900',
        'CostFinalize~~1000','SaveInstallLocation~~1010','InstallValidate~~1400','InstallInitialize~~1500',
        'RemoveExistingProducts~OLDERFOUND~1501','ProcessComponents~~1600','UnpublishFeatures~~1800',
        'RemoveRegistryValues~~2600','RemoveShortcuts~~3200','RemoveFiles~~3500','InstallFiles~~4000',
        'CreateShortcuts~~4500',"WriteRegistryValues~$startup~5000",'RegisterUser~~6000',
        'RegisterProduct~~6100','PublishFeatures~~6300','PublishProduct~~6400','InstallFinalize~~6600'
    )
    $db.Commit()
    [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($summary)
    $summary = $null
    [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($db)
    $db = $null
    if ([IO.File]::Exists($output)) { [IO.File]::Replace($msiPath, $output, (Join-Path $stage 'previous.msi')) }
    else { [IO.File]::Move($msiPath, $output) }
    Write-Output $output
} finally {
    foreach ($com in @($summary, $db, $installer)) {
        if ($null -ne $com) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($com) }
    }
    # This directory was created by this invocation under the requested output directory.
    $resolvedStage = [IO.Path]::GetFullPath($stage)
    if ([IO.Path]::GetDirectoryName($resolvedStage) -eq $outputDirectory -and
        [IO.Path]::GetFileName($resolvedStage) -match '^\.msi-build-[a-fA-F0-9]{32}$') {
        Remove-Item -LiteralPath $resolvedStage -Recurse -Force
    }
}
