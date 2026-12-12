<#
.SYNOPSIS
Deploys data cache, dashboard and trader to the FH cluster "cloud-lab" from your own machine.

.DESCRIPTION
docu/operations.md#deploy-to-cloud-lab, docu/decisions.md #47. The cluster API is reachable only
through the FH VPN, so CI pushes the images and a team member deploys them with this script:
  - tag: the short commit hash of master on GitHub (the tag CI pushed), or the one given
  - renders deploy/cloud-lab with that tag and checks that all three images carry it
  - checks cluster access and the hand-made Secrets, shows what runs now, asks before applying
  - kubectl apply, waits for the rollout; on failure shows the pods and the last events
Needs git, kubectl, the FH VPN (or eduroam) and your own kubeconfig ($env:KUBECONFIG, default
~\.kube\cloud-lab). Secrets are never created or changed here (operations.md, step 3).
scripts/deploy-cloud-lab.sh does the same in Bash; keep both in step.

.PARAMETER Tag
An image tag CI pushed, e.g. an older commit for a rollback (default: latest master).

.PARAMETER DryRun
Only print the manifests that would be applied; no cluster access.

.PARAMETER Yes
Don't ask before applying.

.EXAMPLE
powershell -ExecutionPolicy Bypass -File scripts\deploy-cloud-lab.ps1

.EXAMPLE
powershell -ExecutionPolicy Bypass -File scripts\deploy-cloud-lab.ps1 -Tag 1a2b3c4 -DryRun
#>
[CmdletBinding()]
param(
    [string]$Tag,
    [switch]$DryRun,
    [switch]$Yes
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$Namespace = 'grp-eg-ttm'
$Registry = 'ghcr.io/randagaf'
$Services = @('data-cache', 'dashboard', 'trader')
$Remote = if ($env:DEPLOY_REMOTE) { $env:DEPLOY_REMOTE } else { 'hub' }   # the GitHub remote
$Placeholder = 'set-a-pushed-tag'   # newTag in deploy/cloud-lab/kustomization.yaml

# Messages go to stderr, as in the Bash script, so that -DryRun prints nothing but the manifests.
function Write-Info([string]$Message) { [Console]::Error.WriteLine($Message) }

function Stop-Deploy([string]$Message) {
    Write-Info "error: $Message"
    exit 1
}

# Windows PowerShell 5.1 turns stderr of a native command into errors (fatal with 'Stop'); this
# runs one with stdout and stderr as plain text and returns its exit code.
function Invoke-Native([string]$Exe, [string[]]$Arguments) {
    $ErrorActionPreference = 'Continue'
    $output = & $Exe @Arguments 2>&1 | ForEach-Object {
        if ($_ -is [System.Management.Automation.ErrorRecord]) { $_.Exception.Message } else { "$_" }
    }
    [pscustomobject]@{ Output = ($output -join "`n"); ExitCode = $LASTEXITCODE }
}

$repoRoot = Split-Path -Parent $PSScriptRoot
$savedKubeconfig = $env:KUBECONFIG
$rendered = $null
Push-Location $repoRoot
try {
    if (-not $Tag) {
        $fetch = Invoke-Native git @('fetch', '--quiet', $Remote, 'master')
        if ($fetch.ExitCode -ne 0) {
            Write-Info $fetch.Output
            Stop-Deploy "cannot fetch master from remote '$Remote' (set DEPLOY_REMOTE to the GitHub remote)"
        }
        $sha = (& git rev-parse FETCH_HEAD).Trim()
        $Tag = $sha.Substring(0, 7)   # CI tags with the first 7 characters of the commit hash
        $subject = & git log -1 --format='%cs %s' FETCH_HEAD
        Write-Info "Tag ${Tag}: latest master on $Remote ($subject)"
    }
    if ($Tag -cnotmatch '^[A-Za-z0-9_][A-Za-z0-9_.-]{0,127}$') { Stop-Deploy "'$Tag' is not a valid image tag" }
    if ($Tag -eq $Placeholder) { Stop-Deploy 'give a tag CI pushed' }

    $lines = & kubectl kustomize deploy/cloud-lab
    if ($LASTEXITCODE -ne 0) { Stop-Deploy 'kubectl kustomize deploy/cloud-lab failed' }
    $pattern = '^(\s*image: ' + [regex]::Escape($Registry) + '/eg-ttm-[a-z-]*):' + [regex]::Escape($Placeholder) + '$'
    $lines = @($lines | ForEach-Object { $_ -replace $pattern, ('$1:' + $Tag) })
    # deploy/cloud-lab must name the registry CI pushes to and keep the placeholder tag, or the
    # replacement above silently does nothing.
    foreach ($service in $Services) {
        if (-not ($lines | Where-Object { $_.Trim() -ceq "image: $Registry/eg-ttm-${service}:$Tag" })) {
            Stop-Deploy "deploy/cloud-lab does not use $Registry/eg-ttm-${service}:$Placeholder"
        }
    }

    if ($DryRun) {
        foreach ($line in $lines) { [Console]::Out.WriteLine($line) }   # unwrapped, unlike plain output
        return
    }

    $rendered = [System.IO.Path]::GetTempFileName()
    [System.IO.File]::WriteAllLines($rendered, [string[]]$lines)   # UTF-8 without BOM

    if (-not $env:KUBECONFIG) {
        $env:KUBECONFIG = Join-Path $HOME '.kube\cloud-lab'
        if (-not (Test-Path -LiteralPath $env:KUBECONFIG)) { Stop-Deploy 'no kubeconfig: save yours as ~\.kube\cloud-lab or set $env:KUBECONFIG' }
    }
    $context = Invoke-Native kubectl @('config', 'current-context')
    if ($context.ExitCode -ne 0) { Stop-Deploy "no current context in $env:KUBECONFIG" }
    $context = $context.Output.Trim()

    $answer = (Invoke-Native kubectl @('auth', 'can-i', 'create', 'deployments', '-n', $Namespace, '--request-timeout=15s')).Output.Trim()
    if ($answer -ne 'yes') {
        if ($answer -like 'no*') { Stop-Deploy "context '$context' may not create Deployments in $Namespace (wrong kubeconfig or namespace?)" }
        Write-Info $answer
        Stop-Deploy "cannot reach the cluster of context '$context': connect the FH VPN (the API is reachable from the FH network only)"
    }

    # Only the names are checked; the hand-made Secrets are never shown or changed.
    $missing = @(foreach ($secret in 'eg-ttm-data-cache', 'eg-ttm-dashboard', 'eg-ttm-trader', 'registry-pull') {
        if ((Invoke-Native kubectl @('-n', $Namespace, 'get', 'secret', $secret, '-o', 'name')).ExitCode -ne 0) { $secret }
    })
    if ($missing.Count -gt 0) { Stop-Deploy "Secrets missing in ${Namespace}: $($missing -join ' ') (create them once: docu/operations.md#deploy-to-cloud-lab, step 3)" }

    Write-Info "Context:   $context"
    Write-Info "Namespace: $Namespace"
    foreach ($service in $Services) {
        $current = Invoke-Native kubectl @('-n', $Namespace, 'get', 'deploy', "eg-ttm-$service", '-o', 'jsonpath={.spec.template.spec.containers[0].image}')
        $now = if ($current.ExitCode -eq 0) { $current.Output } else { '(not deployed)' }
        Write-Info "  eg-ttm-${service}: $now -> $Registry/eg-ttm-${service}:$Tag"
    }
    if (-not $Yes) {
        $reply = Read-Host "Deploy ${Tag}? Pods restart (strategy Recreate: short downtime) [y/N]"
        if ($reply -notin @('y', 'Y', 'yes')) { Write-Info 'Nothing deployed.'; exit 1 }
    }

    & kubectl apply -f $rendered
    if ($LASTEXITCODE -ne 0) { Stop-Deploy 'kubectl apply failed' }
    foreach ($service in $Services) {
        & kubectl -n $Namespace rollout status "deploy/eg-ttm-$service" --timeout=5m
        if ($LASTEXITCODE -ne 0) {
            (Invoke-Native kubectl @('-n', $Namespace, 'get', 'pods', '-o', 'wide')).Output
            ((Invoke-Native kubectl @('-n', $Namespace, 'get', 'events', '--sort-by=.lastTimestamp')).Output -split "`n" | Select-Object -Last 30) -join "`n"
            Stop-Deploy "eg-ttm-$service did not become ready with $Tag (troubleshooting: docu/operations.md#deploy-to-cloud-lab)"
        }
    }
    Write-Info "Deployed $Tag to $Namespace. Dashboard: kubectl -n $Namespace port-forward svc/eg-ttm-dashboard 8080:80"
}
finally {
    if ($rendered) { Remove-Item -LiteralPath $rendered -Force -ErrorAction SilentlyContinue }
    $env:KUBECONFIG = $savedKubeconfig
    Pop-Location
}
