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
    foreach ($p in '.gitignore','.gitattributes','global.json','README.md','README.en.md','使用说明.md','DCS Director 快速上手.txt',
        'docs/Install.zh-CN.md','docs/Install.en.md','docs/Guide.en.md','docs/flight-deck.svg',
        'DCS Director.csproj','DCS Director.sln','Tools/Version.targets','App.cs','Main.xaml','Main.xaml.cs',
        'Bridge/SkyDirectorHook.lua','Bridge/Catalog.lua','Bridge/Mission.lua','Shaders/Landscape.hlsl',
        'Shaders/LiveUnits.hlsl','Shaders/Natural.hlsl','Shaders/Projection.hlsl','Shaders/RangeBlend.hlsl') {
        if ($paths -cnotcontains $p) { throw "Not staged: $p" }
    }
    $disallowed = @($paths | Where-Object {
        $_ -match '(^|/)\.[^/]+/|(^|/)(Assets|UnitArt|Local|artifacts|Delivery|bin|obj|node_modules|Saved Games|sdk)(/|$)' -or
        $_ -match '(^|/)(AGENTS|SKILL|MEMORY)\.md$|\.(jsonl|ndjson|etl|etl[x]|mdmp|sqlite|db|tsv|csv|bmp|pdf|tar|nupkg)$' -or
        $_ -match '^Tools/Installer/(Art/|.*\.isl$)' -or
        $_ -match '(^|/)\.env|\.local\.|\.(miz|knee\.json|exe|dll|pdb|zip|7z|rar|bak|key|pem|pfx|log|resources|tiles|bin|dat|png|bmp|ico|gz|dmp)$'
    })
    $disallowed += @(Read-DirectorIndex ls-files --cached --ignored --exclude-per-directory=.gitignore)
    $allow = @(Read-DirectorIndex show ':.gitignore' | Where-Object { $_ -cmatch '^!/[^*?]+[^/]$' } | ForEach-Object { $_.Substring(2) })
    $disallowed += @($paths | Where-Object { $allow -cnotcontains $_ })
    if ($disallowed.Count) { throw "Local or ignored files staged: $(($disallowed | Sort-Object -Unique) -join ', ')" }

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
