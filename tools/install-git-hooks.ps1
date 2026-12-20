# 把 tools/git-hooks/ 里的钩子装进本仓库的 .git/hooks/，并让 git push 默认只推 main。
# 克隆或解压到新电脑后跑一次：powershell -ExecutionPolicy Bypass -File tools\install-git-hooks.ps1
# 不用 core.hooksPath 指向 tools/git-hooks：切到没有这个目录的旧分支（archive/*）时钩子会跟着消失。
$ErrorActionPreference = 'Stop'
$root = git -C $PSScriptRoot rev-parse --show-toplevel
$dst = Join-Path (git -C $root rev-parse --absolute-git-dir) 'hooks'
Get-ChildItem (Join-Path $PSScriptRoot 'git-hooks') -File | ForEach-Object {
    $bytes = [IO.File]::ReadAllBytes($_.FullName)
    $text = [Text.Encoding]::UTF8.GetString($bytes) -replace "`r`n", "`n"          # sh 脚本必须是 LF
    [IO.File]::WriteAllBytes((Join-Path $dst $_.Name), [Text.UTF8Encoding]::new($false).GetBytes($text))
    "已安装钩子 $($_.Name)"
}
foreach ($r in git -C $root remote) {
    if ((git -C $root remote get-url $r) -match 'github\.com') {
        git -C $root config "remote.$r.push" 'refs/heads/main:refs/heads/main'
        "远端 $r：git push 默认只推 main"
    }
}
