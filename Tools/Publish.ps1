param([string]$StagingDirectory, [string]$BrandDirectory)
$ErrorActionPreference='Stop'
Set-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
$project='DCS Director.csproj'
dotnet msbuild $project -t:UpdateDirectorVersion -nologo -v:q
if($LASTEXITCODE -ne 0){throw 'Version update failed'}
$props=([xml](Get-Content -LiteralPath $project -Raw -Encoding UTF8)).Project.PropertyGroup
$version=$props.InformationalVersion
$name=$props.AssemblyName
if($version -notmatch '^V\d+\.\d{3}$'){throw 'Expected a release label like V1.003.'}
$out=Join-Path $PWD "Delivery\$name $version"
$archive=Join-Path $PWD "Delivery\$($name.Replace(' ','-'))-$version-win-x64.zip"
if($StagingDirectory){ $out=[IO.Path]::GetFullPath($StagingDirectory) }
if((!$StagingDirectory -and (Test-Path -LiteralPath $archive)) -or (Test-Path -LiteralPath $out)){throw 'Release output already exists. Use a new version.'}
$properties = @()
$art = @('director.ico', 'PolarisB2.png', 'PolarisWing.png')
if ($BrandDirectory) {
    $brand = (Resolve-Path -LiteralPath $BrandDirectory).Path
    foreach ($file in $art) {
        if (!(Test-Path -LiteralPath (Join-Path $brand $file) -PathType Leaf)) { throw "Missing artwork: $file" }
    }
    $properties += "-p:ApplicationIcon=$brand\director.ico"
}
dotnet publish $project @properties -c Release -r win-x64 --self-contained true -p:DebugType=None -p:DebugSymbols=false -o $out -v:minimal
if($LASTEXITCODE -ne 0){throw 'publish failed'}
if((Get-Item -LiteralPath "$out\$name.exe").VersionInfo.ProductVersion -ne $version){throw 'Published version mismatch'}
$config=Get-Content -LiteralPath "$out\$name.runtimeconfig.json" -Raw|ConvertFrom-Json
$packages=if($env:NUGET_PACKAGES){$env:NUGET_PACKAGES}else{"$env:USERPROFILE\.nuget\packages"}
foreach($framework in $config.runtimeOptions.includedFrameworks){
    $path=Join-Path $packages "$($framework.name).runtime.win-x64\$($framework.version)"
    foreach($notice in 'LICENSE','LICENSE.TXT','THIRD-PARTY-NOTICES.TXT'){
        if(Test-Path -LiteralPath "$path\$notice"){Copy-Item -LiteralPath "$path\$notice" -Destination "$out\$($framework.name)-$notice"}
    }
}
if($BrandDirectory){
    $null = New-Item -ItemType Directory -Force -Path "$out\Assets"
    foreach($file in $art){ Copy-Item -LiteralPath (Join-Path $brand $file) -Destination "$out\Assets" }
}
if($StagingDirectory){return}
[IO.Compression.ZipFile]::CreateFromDirectory($out,$archive,[IO.Compression.CompressionLevel]::Optimal,$false)
Get-FileHash -LiteralPath $archive | Format-List
