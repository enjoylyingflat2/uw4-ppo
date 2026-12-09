# Opus helper launcher for Neon.
#
# Normal case: run on the Max subscription (same as plain `claude -p`).
# Only if Max answers "usage limit reached" does it run the same task again on the Anthropic API key
# (pay per token). The key is read from the USER environment variable NEON_OPUS_API_KEY,
# so plain `claude` everywhere else on this machine keeps using Max and never sees the key.
#
# Tested 2026-12-04: with the normal config dir, claude -p keeps the stored Max login and ignores
# ANTHROPIC_API_KEY. So the API run uses its own config dir (artifacts/neon/.claude-api) with no
# stored login, which makes the key the only credential.
#
# Usage (from D:\UW4_GAME):
#   powershell -NoProfile -File D:\UW4_GAME\artifacts\neon\opus.ps1 "<task>" [extra claude args...]
#   powershell -NoProfile -File D:\UW4_GAME\artifacts\neon\opus.ps1 -Check          (show both logins)
#   powershell -NoProfile -File D:\UW4_GAME\artifacts\neon\opus.ps1 -ApiOnly "<task>" (skip Max)
param(
    [Parameter(Position = 0)][string]$Prompt,
    [switch]$Check,
    [switch]$ApiOnly,
    [Parameter(ValueFromRemainingArguments = $true)][string[]]$Rest
)

[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$key = [Environment]::GetEnvironmentVariable('NEON_OPUS_API_KEY', 'User')
$apiConfig = Join-Path $PSScriptRoot '.claude-api'

function Set-Billing([bool]$api) {
    # These would override the login choice; clear them for this process only.
    Remove-Item Env:ANTHROPIC_AUTH_TOKEN, Env:ANTHROPIC_API_KEY, Env:CLAUDE_CODE_OAUTH_TOKEN, Env:CLAUDE_CONFIG_DIR -ErrorAction SilentlyContinue
    if ($api) {
        # Tested 2026-12-04: the Claude desktop app passes CLAUDE_CODE_ORGANIZATION_UUID (the Max org) and other
        # CLAUDE*/ANTHROPIC* vars down to every child process (Neon included). With them, the API call is billed
        # to the Max org and fails with "Credit balance is too low". Clear them all for the API run.
        Get-ChildItem Env: | Where-Object { $_.Name -match '^(CLAUDE|ANTHROPIC)' } | ForEach-Object {
            Remove-Item -LiteralPath ('Env:' + $_.Name) -ErrorAction SilentlyContinue
        }
        $env:ANTHROPIC_API_KEY = $key
        $env:CLAUDE_CONFIG_DIR = $apiConfig
    }
}

function Invoke-Opus([bool]$api) {
    Set-Billing $api
    $label = if ($api) { 'API key' } else { 'Max subscription' }
    [Console]::Error.WriteLine("[opus.ps1] billing: $label")
    $args2 = @('-p', $Prompt, '--model', 'claude-opus-5-5', '--effort', 'high', '--dangerously-skip-permissions')
    if ($Rest) { $args2 += $Rest }
    $out = & claude @args2 2>&1 | ForEach-Object { $_.ToString() }
    $code = $LASTEXITCODE
    return @{ Out = ($out -join "`n"); Code = $code }
}

if ($Check) {
    Set-Billing $false; "--- Max ---"; claude auth status
    if ($key) { Set-Billing $true; "--- API ---"; claude auth status } else { "--- API: NEON_OPUS_API_KEY not set ---" }
    exit 0
}
if (-not $Prompt) { [Console]::Error.WriteLine('[opus.ps1] missing task text'); exit 2 }

$limitPattern = '(?i)usage limit|limit reached|hit your limit|5-hour limit|weekly limit|session limit'

# 2026-12-05 owner: Max was at ~89%, and the Claude Code session that keeps Neon alive also runs on Max.
# While the flag file prefer_api exists next to this script, helpers go to the API key first and only
# fall back to Max when the API account has no credit. Delete the file to go back to Max-first.
if (-not $ApiOnly -and $key -and (Test-Path (Join-Path $PSScriptRoot 'prefer_api'))) {
    $r = Invoke-Opus $true
    if (-not ($r.Out -match '(?i)credit balance is too low')) { $r.Out; exit $r.Code }
    [Console]::Error.WriteLine('[opus.ps1] API account has no credit -> falling back to Max')
    $r = Invoke-Opus $false
    $r.Out
    exit $r.Code
}

if (-not $ApiOnly) {
    $r = Invoke-Opus $false
    if ($r.Code -eq 0 -or -not ($r.Out -match $limitPattern)) { $r.Out; exit $r.Code }
    [Console]::Error.WriteLine('[opus.ps1] Max usage limit reached -> retrying the same task on the API key')
    if (-not $key) { [Console]::Error.WriteLine('[opus.ps1] NEON_OPUS_API_KEY not set; cannot fall back'); $r.Out; exit $r.Code }
}

$r = Invoke-Opus $true
if ($r.Out -match '(?i)credit balance is too low') {
    [Console]::Error.WriteLine('[opus.ps1] API account has no credit (Credit balance is too low): owner must top up at console.anthropic.com')
}
$r.Out
exit $r.Code
