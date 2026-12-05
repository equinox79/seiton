# Seiton の一括テスト: .\test.ps1
#   1) 自動テスト（Seiton.Tests。名前の案・日付振り分け・空フォルダー・重複・文字の取り出し・AI の答えの整形・実際のファイル操作と Ctrl+Z）
#   2) アプリ本体のビルド
#   3) 起動の確認（一時フォルダーで起動し、ウィンドウが出て、落ちずに、正常に閉じられること）
# オプション: -Fast（Ollama を実際に呼ぶ遅いテストを省く） -NoApp（2・3 を省く）
param([switch]$Fast, [switch]$NoApp)

$ErrorActionPreference = 'Continue'  # dotnet が標準エラーに出す進捗で止まらないように
$root = $PSScriptRoot
$env:Path = [Environment]::GetEnvironmentVariable('Path', 'Machine') + ';' + [Environment]::GetEnvironmentVariable('Path', 'User')
$failed = @()

function Step($name) { Write-Host "`n=== $name" -ForegroundColor Cyan }

# 起動中の Seiton は exe をロックするので、先に閉じる（設定は保存される）
Get-Process Seiton -ErrorAction SilentlyContinue | ForEach-Object { [void]$_.CloseMainWindow(); [void]$_.WaitForExit(8000) }

Step '1) 自動テスト'
$filter = if ($Fast) { @('--filter', 'Category!=Ollama') } else { @() }
dotnet test "$root\Seiton.Tests" -nologo -v q @filter
if ($LASTEXITCODE -ne 0) { $failed += '自動テスト' }

if (-not $NoApp) {
    Step '2) アプリ本体のビルド'
    dotnet build "$root\Seiton" -nologo -v q
    if ($LASTEXITCODE -ne 0) { $failed += 'アプリのビルド' }

    if ($LASTEXITCODE -eq 0) {
        Step '3) 起動の確認'
        $exe = "$root\Seiton\bin\Debug\net8.0-windows10.0.19041.0\win-x64\Seiton.exe"
        $dir = Join-Path $env:TEMP ("seiton-smoke-" + [guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory $dir | Out-Null
        Set-Content (Join-Path $dir 'a.txt') 'x'
        try {
            $p = Start-Process $exe -ArgumentList "`"$dir`"" -PassThru
            $deadline = (Get-Date).AddSeconds(15)
            while ((Get-Date) -lt $deadline -and -not $p.HasExited) {
                $p.Refresh()
                if ($p.MainWindowHandle -ne 0) { break }
                Start-Sleep -Milliseconds 300
            }
            if ($p.HasExited) { throw "起動直後に終了しました（終了コード $($p.ExitCode)）" }
            if ($p.MainWindowHandle -eq 0) { throw 'ウィンドウが 15 秒以内に出ませんでした' }
            Start-Sleep -Seconds 3                       # 読み込みの途中で落ちないか
            if ($p.HasExited) { throw "起動の数秒後に終了しました（終了コード $($p.ExitCode)）" }
            [void]$p.CloseMainWindow()
            if (-not $p.WaitForExit(10000)) { $p.Kill(); throw '閉じる操作で 10 秒以内に終了しませんでした' }
            Write-Host '起動・表示・終了: OK' -ForegroundColor Green
        }
        catch {
            Write-Host "起動の確認に失敗: $($_.Exception.Message)" -ForegroundColor Red
            $failed += '起動の確認'
            Get-Process Seiton -ErrorAction SilentlyContinue | Stop-Process -Force
        }
        finally {
            Remove-Item $dir -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

Write-Host ''
if ($failed.Count -eq 0) { Write-Host '全部 OK' -ForegroundColor Green; exit 0 }
Write-Host ("失敗: " + ($failed -join '、')) -ForegroundColor Red
exit 1
