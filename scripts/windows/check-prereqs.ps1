<#
  EPMS: Windows prerequisite check.
  Run:   pwsh -File scripts/windows/check-prereqs.ps1
  (Works in Windows PowerShell 5.1 too, and tells you if PowerShell 7 is missing.)
  Exit code 0 = all required items OK; 1 = something required is missing.
#>
$ErrorActionPreference = 'SilentlyContinue'
$results = @()
function Add-Result($name, $ok, $detail, $required = $true, $fix = '') {
  $script:results += [pscustomobject]@{ Item = $name; Status = $(if ($ok) { 'OK' } elseif ($required) { 'MISSING' } else { 'optional' }); Detail = $detail; Fix = $fix; Required = $required }
}
function Get-Ver($cmd, [string[]]$verArgs = @("--version")) {
  $c = Get-Command $cmd -ErrorAction SilentlyContinue
  if (-not $c) { return $null }
  try { return ((& $cmd @verArgs 2>&1) | Select-Object -First 1).ToString().Trim() } catch { return 'installed' }
}
function Test-MinVersion($text, [int]$major) {
  if (-not $text) { return $false }
  $m = [regex]::Match($text, '(\d+)\.(\d+)')
  return $m.Success -and [int]$m.Groups[1].Value -ge $major
}

# --- Hardware / OS --------------------------------------------------------
$os = Get-CimInstance Win32_OperatingSystem
$ramGB = [math]::Round((Get-CimInstance Win32_ComputerSystem).TotalPhysicalMemory / 1GB)
Add-Result 'Windows version' ([int]$os.BuildNumber -ge 19045) "$($os.Caption) build $($os.BuildNumber)" $true 'Windows 10 22H2 or Windows 11 required'
Add-Result 'RAM >= 16 GB' ($ramGB -ge 16) "$ramGB GB (32 GB recommended)" $true 'Add RAM or reduce Docker services'
$drive = (Get-Location).Drive.Name; $free = [math]::Round((Get-PSDrive $drive).Free / 1GB)
Add-Result 'Free disk >= 60 GB' ($free -ge 60) "$free GB free on ${drive}:" $true 'Free up disk space'
$virt = (Get-CimInstance Win32_Processor | Select-Object -First 1).VirtualizationFirmwareEnabled
$hyp = (Get-CimInstance Win32_ComputerSystem).HypervisorPresent
Add-Result 'Virtualization enabled' ($virt -or $hyp) "firmware=$virt hypervisor=$hyp" $true 'Enable VT-x/AMD-V in BIOS'
$lp = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\FileSystem' -Name LongPathsEnabled).LongPathsEnabled
Add-Result 'Windows long paths' ($lp -eq 1) "LongPathsEnabled=$lp" $true 'install-prereqs.ps1 enables it (admin)'

# --- Shell / package manager ---------------------------------------------
Add-Result 'PowerShell 7 (pwsh)' ([bool](Get-Command pwsh)) (Get-Ver pwsh '--version') $true 'winget install -e --id Microsoft.PowerShell'
Add-Result 'winget' ([bool](Get-Command winget)) (Get-Ver winget '--version') $true 'Install "App Installer" from Microsoft Store'

# --- WSL2 + Docker -------------------------------------------------------
$wsl = (wsl --status 2>&1) -join ' '
Add-Result 'WSL2' ($LASTEXITCODE -eq 0 -and $wsl -notmatch 'not installed') ($wsl.Substring(0, [Math]::Min(80, $wsl.Length))) $true 'wsl --install  (reboot required)'
$dv = Get-Ver docker '--version'
Add-Result 'Docker Desktop' ([bool]$dv) $dv $true 'winget install -e --id Docker.DockerDesktop'
if ($dv) {
  docker info --format '{{.ServerVersion}}' *> $null
  Add-Result 'Docker engine running' ($LASTEXITCODE -eq 0) 'docker info' $true 'Start Docker Desktop (WSL2 backend)'
  $cv = (docker compose version 2>&1 | Select-Object -First 1)
  Add-Result 'Docker Compose v2+' (Test-MinVersion $cv 2) "$cv" $true 'Update Docker Desktop'
  $mem = (docker info --format '{{.MemTotal}}' 2>$null); if ($mem) { $memGB = [math]::Round([double]$mem / 1GB) } else { $memGB = 0 }
  Add-Result 'Docker memory >= 8 GB' ($memGB -ge 8) "$memGB GB" $true 'Set memory=10GB in %UserProfile%\.wslconfig, then wsl --shutdown'
}

# --- Languages / SDKs ----------------------------------------------------
$gv = Get-Ver git '--version';         Add-Result 'Git' ([bool]$gv) $gv $true 'winget install -e --id Git.Git'
$nv = Get-Ver node '--version';        Add-Result 'Node.js >= 22 LTS' (Test-MinVersion $nv 22) $nv $true 'winget install -e --id OpenJS.NodeJS.LTS'
$pv = Get-Ver pnpm '--version';        Add-Result 'pnpm >= 9' (Test-MinVersion $pv 9) $pv $true 'npm install -g pnpm@latest'
$dn = (dotnet --list-sdks 2>$null) -join '; '
Add-Result '.NET SDK 10' ($dn -match '(^|; )10\.') $dn $true 'winget install -e --id Microsoft.DotNet.SDK.10'
$ef = (dotnet tool list -g 2>$null) -match 'dotnet-ef'
Add-Result 'dotnet-ef tool' ([bool]$ef) "$ef" $true 'dotnet tool install --global dotnet-ef'
$py = Get-Ver python '--version';      Add-Result 'Python 3 (mockup server, scripts)' (Test-MinVersion $py 3) $py $true 'winget install -e --id Python.Python.3.13'

# --- Testing / QA ----------------------------------------------------------
$pw = Test-Path "$env:LOCALAPPDATA\ms-playwright"
Add-Result 'Playwright browsers' $pw "$env:LOCALAPPDATA\ms-playwright" $true 'npx playwright install --with-deps chromium firefox webkit'
$k6 = Get-Ver k6 'version';            Add-Result 'k6 (load tests)' ([bool]$k6) $k6 $true 'winget install -e --id GrafanaLabs.k6'

# --- Delivery / ops (needed from M00 Helm skeleton on) --------------------
$hv = Get-Ver helm 'version';          Add-Result 'Helm' ([bool]$hv) $hv $true 'winget install -e --id Helm.Helm'
$kv = (kubectl version --client 2>&1 | Select-Object -First 1); Add-Result 'kubectl' ([bool](Get-Command kubectl)) "$kv" $true 'winget install -e --id Kubernetes.kubectl'
$kd = Get-Ver kind 'version';          Add-Result 'kind (local K8s for Helm tests)' ([bool]$kd) $kd $true 'winget install -e --id Kubernetes.kind'
$tv = Get-Ver trivy '--version';       Add-Result 'Trivy (image/IaC scan)' ([bool]$tv) $tv $false 'winget install -e --id AquaSecurity.Trivy  (CI also runs it in Docker)'
$gh = Get-Ver gh '--version';          Add-Result 'GitHub CLI' ([bool]$gh) $gh $false 'winget install -e --id GitHub.cli'
$tf = Get-Ver tofu '--version';        Add-Result 'OpenTofu' ([bool]$tf) $tf $false 'winget install -e --id OpenTofu.Tofu'

# --- Git settings ----------------------------------------------------------
if ($gv) {
  Add-Result 'git core.longpaths=true' ((git config --global core.longpaths) -eq 'true') (git config --global core.longpaths) $true 'git config --global core.longpaths true'
  Add-Result 'git core.autocrlf=false' ((git config --global core.autocrlf) -eq 'false') (git config --global core.autocrlf) $true 'git config --global core.autocrlf false'
}

# --- Hosts entries -----------------------------------------------------------
$hosts = Get-Content "$env:WINDIR\System32\drivers\etc\hosts" -Raw
foreach ($h in 'nour.localhost', 'test-b.localhost', 'keycloak.localhost') {
  Add-Result "hosts: $h" ($hosts -match [regex]::Escape($h)) '' $true "Add '127.0.0.1 $h' (install-prereqs.ps1 does it as admin)"
}

# --- Ports free --------------------------------------------------------------
$busy = @()
foreach ($p in 5173, 5174, 8080, 8081, 5432, 6379, 9200, 8333, 3310, 3000, 3100, 9090, 4317, 1025, 8025) {
  if (Get-NetTCPConnection -LocalPort $p -State Listen -ErrorAction SilentlyContinue) { $busy += $p }
}
Add-Result 'Dev ports free' ($busy.Count -eq 0) $(if ($busy) { "in use: $($busy -join ', ')" } else { 'all free' }) $false 'Stop the processes using these ports, or change them in deploy/compose/.env'

# --- Output ------------------------------------------------------------------
$results | Format-Table Item, Status, Detail, Fix -AutoSize -Wrap
$missing = $results | Where-Object { $_.Required -and $_.Status -eq 'MISSING' }
if ($missing) { Write-Host "`n$($missing.Count) required item(s) missing. Run scripts/windows/install-prereqs.ps1 (as Administrator), then re-check." -ForegroundColor Yellow; exit 1 }
Write-Host "`nAll required prerequisites OK." -ForegroundColor Green; exit 0
