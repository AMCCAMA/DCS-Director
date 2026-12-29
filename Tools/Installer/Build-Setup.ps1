[CmdletBinding()]
param(
    [string]$PayloadDirectory,
    [ValidatePattern('^V\d+\.\d{3}$')][string]$TestVersion,
    [string]$Compiler = "$PSScriptRoot\..\..\artifacts\InstallerBuild\compiler\ISCC.exe",
    [string]$OutputDirectory = "$PSScriptRoot\..\..\Delivery"
)
$ErrorActionPreference='Stop'
$root = (Resolve-Path -LiteralPath "$PSScriptRoot\..\..").Path
if(!$TestVersion){
    dotnet msbuild "$root\DCS Director.csproj" -t:UpdateDirectorVersion -nologo -v:q
    if($LASTEXITCODE -ne 0){throw 'Version update failed'}
}
$props=([xml](Get-Content -LiteralPath "$root\DCS Director.csproj" -Raw -Encoding UTF8)).Project.PropertyGroup
$name=$props.AssemblyName
$release=$props.InformationalVersion
if($release -notmatch '^V\d+\.\d{3}$'){throw 'Expected release like V1.003'}
if($PayloadDirectory){
    $portable=(Resolve-Path -LiteralPath $PayloadDirectory).Path
}else{
    $portable=Join-Path $root ("artifacts\InstallerBuild\payload-"+[guid]::NewGuid().ToString("N"))
    & "$root\Tools\Publish.ps1" -StagingDirectory $portable
}
$binary=Get-Item -LiteralPath "$portable\$name.exe"
$actualVersion=$binary.VersionInfo.ProductVersion.Trim()
if($actualVersion -ne $release -and !($TestVersion -and $actualVersion -eq $TestVersion)){throw 'Wrong application release'}
foreach($file in @("$name.dll", "$name Quickstart.txt","LICENSE","docs\THIRD-PARTY-NOTICES.txt","Bridge\SkyDirectorHook.lua","Bridge\Mission.lua","Bridge\Catalog.lua","coreclr.dll","PresentationFramework.dll")){
    if(!(Test-Path -LiteralPath "$portable\$file" -PathType Leaf)){throw "Missing $file"}
}
if (!$TestVersion) {
    $null=New-Item -ItemType Directory -Path $OutputDirectory -Force
}
$dest = (Resolve-Path -LiteralPath $OutputDirectory).Path
if($TestVersion){
    $sandbox=[IO.Path]::GetFullPath("$root\artifacts\")
    if(!$dest.StartsWith($sandbox,[StringComparison]::OrdinalIgnoreCase)){throw 'Test version builds must stay in artifacts'}
    $release=$TestVersion
}
$baseName=$name.Replace(' ','-')
$setup=Join-Path $dest "$baseName-$release-Setup-x64.exe"
if(Test-Path -LiteralPath $setup){throw "Existing release $setup"}
if(!(Test-Path -LiteralPath $Compiler -PathType Leaf)){throw 'Specify -Compiler pointing to Inno Setup 6.7.4 ISCC.exe'}
$flags = @()
if ((Test-Path -LiteralPath "$PSScriptRoot\Art\Panel.bmp") -and (Test-Path -LiteralPath "$PSScriptRoot\Art\Mark.bmp")) {
    $flags += '/DWizardArtwork'
}
if (Test-Path -LiteralPath "$portable\Assets\director.ico") { $flags += '/DDirectorIcon' }
if (Test-Path -LiteralPath "$PSScriptRoot\ChineseSimplified.isl") { $flags += '/DChineseMessages' }
$subFiles = Get-ChildItem -LiteralPath $portable -Recurse -File | Where-Object {
    $_.DirectoryName -ne $portable -or $_.Extension -notin @('.exe','.dll')
} | ForEach-Object { $_.FullName.Substring($portable.Length).TrimStart('\') }
if ($subFiles -match "'") { throw "Invalid quote in payload path" }
$protectedPaths = ($subFiles -join '|')+'|'
& $Compiler /Q @flags "/DProtectedPaths=$protectedPaths" "/DAppName=$name" "/DBaseName=$baseName" "/DPayloadHash=$((Get-FileHash -LiteralPath $binary.FullName).Hash)" "/DAppRelease=$release" "/DBinaryVersion=$($binary.VersionInfo.FileVersion)" "/DReleaseDir=$portable" "/DOutputDirPath=$dest" "$PSScriptRoot\Polaris.iss"
if($LASTEXITCODE -ne 0){throw 'Inno Setup compilation failed'}
if((Get-Item -LiteralPath $setup).VersionInfo.ProductVersion.Trim() -ne $release){throw 'Setup metadata mismatch'}
Get-FileHash -LiteralPath $setup
