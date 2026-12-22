# 配布する zip（dist\ApexSettingChanger.zip）と、アプリが更新を調べるときに見る dist\latest.txt を作る
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$src = Get-Content src\Program.cs -Raw -Encoding utf8
if ($src -notmatch 'AssemblyVersion\("(\d+\.\d+\.\d+)\.0"\)') { throw '版が読み取れません' }
$v = $Matches[1]

$app = 'dist\ApexSettingChanger'
New-Item -ItemType Directory -Force $app | Out-Null
# build.bat と同じ、Windows 標準のコンパイラで作る
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /codepage:65001 /optimize+ /win32manifest:src\app.manifest /win32icon:src\app.ico /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.IO.Compression.dll "/out:$app\ApexSettingChanger.exe" src\Program.cs
if ($LASTEXITCODE) { throw 'ビルドに失敗しました' }

# 起動することを確かめる
$p = Start-Process "$app\ApexSettingChanger.exe" -PassThru
Start-Sleep 8
if ($p.HasExited) { throw "アプリが起動しません: $($p.ExitCode)" }
Stop-Process $p; $p.WaitForExit()

Copy-Item fonts $app -Recurse
Get-Content README.md -Encoding utf8 | Where-Object { $_ -notmatch '^!\[' } | Set-Content "$app\README.md" -Encoding utf8
Compress-Archive $app dist\ApexSettingChanger.zip

$notes = @(); $on = $false
foreach ($l in Get-Content CHANGELOG.md -Encoding utf8) {
  if ($l -match '^## (.+)$') { $on = $Matches[1].Trim() -eq $v }
  elseif ($on -and $l -match '^- (.+)$') { $notes += $Matches[1] }
}
if (-not $notes) { throw "CHANGELOG.md に $v の変更点がありません" }
$hash = (Get-FileHash dist\ApexSettingChanger.zip -Algorithm SHA256).Hash.ToLower()
$latest = @("version=$v", "sha256=$hash") + ($notes | ForEach-Object { "note=$_" })
[IO.File]::WriteAllText("$PWD\dist\latest.txt", ($latest -join "`n") + "`n")
$guide = @'

## はじめて使うとき
1. 下の `ApexSettingChanger.zip` をダウンロードします
2. **展開する前に**、zip を右クリック →「プロパティ」→「全般」の下にある「許可する」にチェック →「OK」。こうしておくと Windows の警告が出ません
3. zip を展開して、中の `ApexSettingChanger.exe` を開きます

先に展開してしまい「Windows によって PC が保護されました」と出たときは、「詳細情報」→「実行」で開けます。
すでに使っている人は、アプリの右上に出る更新ボタンから更新できます。
'@
[IO.File]::WriteAllText("$PWD\dist\notes.md", (($notes | ForEach-Object { "- $_" }) -join "`n") + "`n$guide`n")
Get-Content dist\latest.txt -Encoding utf8
