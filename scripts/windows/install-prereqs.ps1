<#
  EPMS: install missing Windows prerequisites (idempotent).
  Run in an ELEVATED PowerShell (Run as Administrator):
      powershell -ExecutionPolicy Bypass -File scripts/windows/install-prereqs.ps1
  Then reboot if asked, start Docker Desktop once, and run check-prereqs.ps1.
#>
$ErrorActionPreference = 'Continue'
$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) { Write-Host 'Please run this script as Administrator.' -ForegroundColor Red; exit 1 }
if (-not (Get-Command winget -ErrorAction SilentlyContinue)) { Write-Host 'winget not found: install "App Installer" from the Microsoft Store, then re-run.' -ForegroundColor Red; exit 1 }

$rebootNeeded = $false
function Install-Winget($id, $cmd) {
  if ($cmd -and (Get-Command $cmd -ErrorAction SilentlyContinue)) { Write-Host "[skip] $id ($cmd present)"; return }
  Write-Host "[install] $id" -ForegroundColor Cyan
  winget install -e --id $id --accept-package-agreements --accept-source-agreements --silent
}

# 1. OS features
Write-Host '== Windows features ==' -ForegroundColor Green
Set-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\FileSystem' -Name LongPathsEnabled -Value 1
$wslOk = $true; wsl --status *> $null; if ($LASTEXITCODE -ne 0) { $wslOk = $false }
if (-not $wslOk) { Write-Host '[install] WSL2'; wsl --install --no-distribution; $rebootNeeded = $true } else { wsl --update | Out-Null }

# 2. Tools
Write-Host '== Tools ==' -ForegroundColor Green
Install-Winget 'Microsoft.PowerShell'      'pwsh'
Install-Winget 'Git.Git'                   'git'
Install-Winget 'OpenJS.NodeJS.LTS'         'node'
Install-Winget 'Microsoft.DotNet.SDK.10'   $null
Install-Winget 'Python.Python.3.13'        'python'
Install-Winget 'Docker.DockerDesktop'      'docker'
Install-Winget 'GrafanaLabs.k6'            'k6'
Install-Winget 'Helm.Helm'                 'helm'
Install-Winget 'Kubernetes.kubectl'        'kubectl'
Install-Winget 'Kubernetes.kind'           'kind'
Install-Winget 'AquaSecurity.Trivy'        'trivy'
Install-Winget 'GitHub.cli'                'gh'
Install-Winget 'OpenTofu.Tofu'             'tofu'

# refresh PATH for this session
$env:Path = [Environment]::GetEnvironmentVariable('Path', 'Machine') + ';' + [Environment]::GetEnvironmentVariable('Path', 'User')

# 3. Node / .NET global tools
Write-Host '== Global tools ==' -ForegroundColor Green
if (Get-Command npm -ErrorAction SilentlyContinue) { npm install -g pnpm@latest }
if (Get-Command dotnet -ErrorAction SilentlyContinue) {
  if (-not ((dotnet tool list -g) -match 'dotnet-ef')) { dotnet tool install --global dotnet-ef } else { dotnet tool update --global dotnet-ef }
  dotnet dev-certs https --trust
}
if (Get-Command npx -ErrorAction SilentlyContinue) { npx --yes playwright install --with-deps chromium firefox webkit }

# 4. Git settings
if (Get-Command git -ErrorAction SilentlyContinue) {
  git config --global core.longpaths true
  git config --global core.autocrlf false
  git config --global init.defaultBranch main
}

# 5. Hosts entries
$hostsPath = "$env:WINDIR\System32\drivers\etc\hosts"
$hosts = Get-Content $hostsPath -Raw
foreach ($h in 'nour.localhost', 'test-b.localhost', 'keycloak.localhost') {
  if ($hosts -notmatch [regex]::Escape($h)) { Add-Content -Path $hostsPath -Value "127.0.0.1`t$h"; Write-Host "[hosts] added $h" }
}

# 6. Docker / WSL resources
$wslconfig = "$env:UserProfile\.wslconfig"
if (-not (Test-Path $wslconfig)) {
  $ram = [math]::Round((Get-CimInstance Win32_ComputerSystem).TotalPhysicalMemory / 1GB)
  $mem = [math]::Max(8, [math]::Min(16, [math]::Floor($ram * 0.6)))
  "[wsl2]`nmemory=${mem}GB`nprocessors=4`nswap=8GB" | Set-Content $wslconfig
  Write-Host "[wsl] wrote $wslconfig (memory=${mem}GB)"
}

Write-Host ''
if ($rebootNeeded) { Write-Host 'REBOOT REQUIRED (WSL2). After reboot: start Docker Desktop once (accept terms, WSL2 backend), then run check-prereqs.ps1.' -ForegroundColor Yellow }
else { Write-Host 'Done. Start Docker Desktop once (WSL2 backend), then run: pwsh -File scripts/windows/check-prereqs.ps1' -ForegroundColor Green }
