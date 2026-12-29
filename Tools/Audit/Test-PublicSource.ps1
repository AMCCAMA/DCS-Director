#requires -Version 7.0
# Read the index, including previously tracked files that .gitignore no longer admits.
# No add/commit, network access or output containing matched values.
[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
Push-Location (Join-Path $PSScriptRoot '..\..')
try {
    function Read-DirectorIndex {
        $result = & git -c core.quotepath=false @args
        if ($LASTEXITCODE) { throw 'Git index unavailable. Initialize the source repository and stage the intended files first.' }
        $result
    }
    $root = Read-DirectorIndex rev-parse --show-toplevel
    if ([IO.Path]::GetFullPath($root) -ne $PWD.Path) { throw 'Check the repository root before publishing.' }
    $entries = @(Read-DirectorIndex ls-files --stage)
    $paths = foreach ($line in $entries) {
        if ($line -notmatch '^100(?:644|755) [a-f0-9]+ 0\t(.+)$') { throw 'Unexpected file type, link or unmerged index entry.' }
        $Matches[1]
    }
    $illustrations = @('docs/media/director.svg') + @(foreach ($locale in 'zh','en') {
        foreach ($file in 'setup.svg','folder.png','kneeboard.jpg','director.jpg','display.jpg','export.jpg','route.gif','trails.gif','range.gif','loadout.gif','radio.gif','export.webp','deploy.webp','smoke.webp','message.webp') {
            "docs/media/$locale/$file"
        }
    })
    foreach ($p in '.gitignore','.gitattributes','global.json','LICENSE','docs/THIRD-PARTY-NOTICES.txt','README.md','docs/Home.en.md','docs/Guide.zh-CN.md','docs/Quickstart.txt',
        'docs/Install.zh-CN.md','docs/Install.en.md','docs/Guide.en.md','Tools/Audit/Test-PublicSource.ps1',
        'Tools/Publish.ps1','Tools/Installer/Build-Setup.ps1','Tools/Installer/Polaris.iss',
        'DCS Director.csproj','DCS Director.sln','Tools/Version.targets','src/Application/App.cs','src/Workspace/Main.xaml','src/Workspace/Main.xaml.cs',
        'Bridge/SkyDirectorHook.lua','Bridge/Catalog.lua','Bridge/Mission.lua','Shaders/Landscape.hlsl',
        'Shaders/LiveUnits.hlsl','Shaders/Natural.hlsl','Shaders/Projection.hlsl','Shaders/RangeBlend.hlsl') {
        if ($paths -cnotcontains $p) { throw "Not staged: $p" }
    }
    foreach ($p in $illustrations) {
        if ($paths -cnotcontains $p) { throw "Missing illustration: $p" }
    }
    $disallowed = @($paths | Where-Object {
        ($_ -match '^docs/media/|\.(svg|png|jpe?g|gif|webp|avif|tiff?|bgra|mp4|webm)$' -and $illustrations -cnotcontains $_) -or
        $_ -match '(^|/)\.[^/]+/|(^|/)(Assets|UnitArt|Local|artifacts|Delivery|bin|obj|node_modules|Saved Games|sdk)(/|$)' -or
        $_ -match '(^|/)(AGENTS|SKILL|MEMORY)\.md$|\.(jsonl|ndjson|etl|etl[x]|mdmp|sqlite|db|tsv|csv|bmp|pdf|tar|nupkg)$' -or
        $_ -match '^Tools/Installer/(Art/|.*\.isl$)' -or
        $_ -match '(^|/)\.env|\.local\.|\.(miz|knee\.json|exe|dll|pdb|zip|7z|rar|bak|key|pem|pfx|log|resources|tiles|bin|dat|bmp|ico|gz|dmp)$'
    })
    $disallowed += @(Read-DirectorIndex ls-files --cached --ignored --exclude-per-directory=.gitignore)
    $allow = @(Read-DirectorIndex show ':.gitignore' | Where-Object { $_ -cmatch '^!/[^*?]+[^/]$' } | ForEach-Object { $_.Substring(2) })
    $disallowed += @($paths | Where-Object { $allow -cnotcontains $_ })
    if ($disallowed.Count) { throw "Local or ignored files staged: $(($disallowed | Sort-Object -Unique) -join ', ')" }
    if (@($allow | Where-Object { $paths -cnotcontains $_ }).Count) { throw 'The index is missing files listed in .gitignore.' }

    # Search staged blobs rather than a potentially different working copy.
    $rules = @(
        '-----BEGIN ([A-Z0-9]+ )*PRIVATE KEY-----',
        '(gh[pousr]_[[:alnum:]]{20,}|github_pat_[[:alnum:]_]{30,}|AKIA[A-Z0-9]{16}|sk-[a-zA-Z0-9_-]{32,})',
        '(QQ|Discord)(：|:)[[:space:]]*[a-zA-Z0-9_]{5,}',
        '[a-zA-Z]:[/\\]+Users[/\\]+[^/\\[:space:]]+[/\\]+',
        '(api[_-]?key|password|access[_-]?token|private[_-]?key|client[_-]?secret)[[:space:]]*[:=][[:space:]]*["''][^"'']{8,}["'']'
    )
    foreach ($rule in $rules) {
        $hits = & git -c core.quotepath=false grep --cached -I -l -i -E -e $rule --
        if ($LASTEXITCODE -eq 0) { throw "Review sensitive content in $($hits -join ', ')" }
        if ($LASTEXITCODE -ne 1) { throw 'Git content check failed.' }
    }
    "PASS $($entries.Count) staged source files. Checked the index only, not earlier commits or release attachments."
}
finally { Pop-Location }
