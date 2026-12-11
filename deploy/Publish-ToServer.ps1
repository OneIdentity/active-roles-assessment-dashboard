<#
.SYNOPSIS
	Publishes the Active Roles Dashboard and deploys it to a target IIS server,
	preserving machine-specific configuration and keys.

.DESCRIPTION
	Repeatable deploy for multi-user testing. Steps:
	  1. MSBuild publish (Release, framework-dependent â€” target needs the
		 ASP.NET Core 11 Hosting Bundle).
	  2. Stop the IIS app pool on the target to release locked DLLs.
	  3. Robocopy the publish output to the target, EXCLUDING:
		   - appsettings.json and appsettings.<Environment>.json (target config +
			 machine-encrypted passwords)
		   - App_Data\ (holds the Data Protection key ring; these keys
			 decrypt ProtectedPassword and must NOT be overwritten)
		   - usersettings\, logs\, tools\ and publish\ (runtime state and artifacts)
	  4. Restart the app pool.

	On the FIRST deploy to a new machine, appsettings.json will not yet exist on
	the target. Pass -IncludeAppSettings to copy it once, then set the
	ServiceAccount Username/ProtectedPassword on the target (run the app with
	--protect-secret ON THE TARGET to generate a value valid for its keys).

.PARAMETER Target
	Target machine name (mandatory), e.g. winemeaapp04.

.PARAMETER RemotePath
	UNC path to the site folder on the target.
	Default: \\<Target>\C$\inetpub\wwwroot\ActiveRolesDashboard

.PARAMETER AppPool
	IIS application pool name to stop/start on the target (mandatory).

.PARAMETER IncludeAppSettings
	Also copy appsettings.json (use only on first deploy / when intentionally
	updating the target's config).

.EXAMPLE
	# Normal repeat deploy (preserves target config + keys):
	.\deploy\Publish-ToServer.ps1 -Target winemeaapp04 -AppPool ActiveRolesDashboard

.EXAMPLE
	# First-time deploy, seeding appsettings.json:
	.\deploy\Publish-ToServer.ps1 -Target winemeaapp04 -AppPool ActiveRolesDashboard -IncludeAppSettings
#>
[CmdletBinding()]
param(
	[Parameter(Mandatory = $true)]
	[string]$Target,

	[string]$RemotePath,

	[Parameter(Mandatory = $true)]
	[string]$AppPool,

	[switch]$IncludeAppSettings
)

$ErrorActionPreference = "Stop"

# Resolve paths relative to this script (repo\deploy\ -> repo root).
$repoRoot   = Split-Path -Parent $PSScriptRoot
$project    = Join-Path $repoRoot "ActiveRolesDashboard.csproj"
$publishDir = Join-Path $repoRoot "publish\$Target"

if (-not $RemotePath) {
	$RemotePath = "\\$Target\C$\inetpub\wwwroot\ActiveRolesDashboard"
}

Write-Host "==> Publishing (Release, framework-dependent)..." -ForegroundColor Cyan
# The project has a COM reference, which the .NET SDK MSBuild (dotnet publish) cannot resolve
# (MSB4803), so use the Visual Studio (.NET Framework) MSBuild located via vswhere.
$vswhere = Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio\Installer\vswhere.exe"
if (-not (Test-Path $vswhere)) { throw "vswhere.exe not found; Visual Studio with MSBuild is required to publish." }
$msbuild = & $vswhere -latest -prerelease -requires Microsoft.Component.MSBuild -find "MSBuild\**\Bin\MSBuild.exe" | Select-Object -First 1
if (-not $msbuild) { throw "Visual Studio MSBuild not found." }

# Clear stale Release intermediates/output; the client build regenerates hashed asset names,
# which otherwise leaves the static web asset compression manifest pointing at missing files.
Remove-Item -Recurse -Force (Join-Path $repoRoot "obj\Release"), $publishDir -ErrorAction SilentlyContinue

& $msbuild $project /t:Restore,Publish /p:Configuration=Release "/p:PublishDir=$publishDir\" /p:SelfContained=false /v:m /nologo
if ($LASTEXITCODE -ne 0) { throw "MSBuild publish failed with exit code $LASTEXITCODE." }

Write-Host "==> Stopping app pool '$AppPool' on $Target..." -ForegroundColor Cyan
try {
	Invoke-Command -ComputerName $Target -ScriptBlock {
		param($pool)
		Import-Module WebAdministration -ErrorAction SilentlyContinue
		if ((Get-WebAppPoolState -Name $pool -ErrorAction SilentlyContinue).Value -eq "Started") {
			Stop-WebAppPool -Name $pool
			Start-Sleep -Seconds 2
		}
	} -ArgumentList $AppPool
} catch {
	Write-Warning "Could not stop app pool remotely ($($_.Exception.Message)). Continuing; files may be locked if the app is running."
}

# Ensure the target directory exists.
if (-not (Test-Path $RemotePath)) {
	New-Item -ItemType Directory -Path $RemotePath -Force | Out-Null
}

Write-Host "==> Copying to $RemotePath (preserving target config + keys)..." -ForegroundColor Cyan
# /MIR mirrors the tree but we ALWAYS exclude machine-specific state from the mirror so
# redeploys don't clobber the target's protected secret or Data Protection key ring:
#   - App_Data\          (Data Protection key ring and application data)
#   - usersettings\, logs\, tools\ and publish\ (runtime state and artifacts)
#   - appsettings*.json  (target configuration and machine-encrypted passwords)
# When -IncludeAppSettings is set we copy appsettings.json explicitly AFTERWARDS, so the
# mirror's /XF exclusion and the intentional seed can't conflict.
$robocopyArgs = @($publishDir, $RemotePath, "/MIR", "/R:2", "/W:2", "/NFL", "/NDL", "/NP",
                  "/XD", "App_Data", "usersettings", "logs", "tools", "publish", "/XF", "appsettings.json", "appsettings.*.json")

robocopy @robocopyArgs
# Robocopy exit codes 0-7 are success (8+ are failures).
if ($LASTEXITCODE -ge 8) { throw "robocopy failed with exit code $LASTEXITCODE." }

if ($IncludeAppSettings) {
    $srcAppSettings = Join-Path $publishDir "appsettings.json"
    $dstAppSettings = Join-Path $RemotePath "appsettings.json"
    Copy-Item -Path $srcAppSettings -Destination $dstAppSettings -Force
    Write-Host "==> Seeded appsettings.json on the target." -ForegroundColor Cyan
    Write-Host "    IMPORTANT: the ProtectedPassword in it (if any) was encrypted on THIS machine" -ForegroundColor Yellow
    Write-Host "    and will NOT decrypt on $Target. Regenerate it there:" -ForegroundColor Yellow
    Write-Host "        dotnet ActiveRolesDashboard.dll --protect-secret `"<password>`"" -ForegroundColor Yellow
}
else {
    Write-Host "==> Preserved the target's existing appsettings.json (not overwritten)." -ForegroundColor DarkGray
    Write-Host "    Re-run with -IncludeAppSettings to seed it on a fresh machine." -ForegroundColor DarkGray
}

Write-Host "==> Starting app pool '$AppPool' on $Target..." -ForegroundColor Cyan
try {
	Invoke-Command -ComputerName $Target -ScriptBlock {
		param($pool)
		Import-Module WebAdministration -ErrorAction SilentlyContinue
		# preloadEnabled only takes effect when the IIS Application Initialization feature is
		# installed; without it the app (and its superset cache) only starts on the first request.
		if (Get-Command Get-WindowsFeature -ErrorAction SilentlyContinue) {
			$appInit = Get-WindowsFeature Web-AppInit
			if ($appInit -and -not $appInit.Installed) {
				Write-Host "    Installing IIS Application Initialization (Web-AppInit)..." -ForegroundColor Cyan
				try { Install-WindowsFeature Web-AppInit -ErrorAction Stop | Out-Null }
				catch { Write-Warning "Could not install Web-AppInit ($($_.Exception.Message)). The app will start on first request instead of at pool start." }
			}
		} else {
			Write-Warning "Cannot verify IIS Application Initialization (Get-WindowsFeature unavailable). Ensure it is installed so preload works."
		}
		# Keep the process (and its in-memory caches) alive: no idle shutdown, no periodic recycle,
		# and preload every application in this pool so it starts without waiting for a request.
		Set-ItemProperty "IIS:\AppPools\$pool" -Name processModel.idleTimeout -Value ([TimeSpan]::Zero)
		Set-ItemProperty "IIS:\AppPools\$pool" -Name recycling.periodicRestart.time -Value ([TimeSpan]::Zero)
		Set-ItemProperty "IIS:\AppPools\$pool" -Name startMode -Value AlwaysRunning
		Get-WebApplication | Where-Object applicationPool -eq $pool | ForEach-Object {
			$site = ($_.ItemXPath -split "'")[1]
			Set-ItemProperty "IIS:\Sites\$site$($_.path)" -Name preloadEnabled -Value $true
		}
		Start-WebAppPool -Name $pool
	} -ArgumentList $AppPool
} catch {
	Write-Warning "Could not start app pool remotely ($($_.Exception.Message)). Start it manually on $Target."
}

Write-Host "==> Deploy complete." -ForegroundColor Green
if ($IncludeAppSettings) {
	Write-Host "    NOTE: appsettings.json was copied. On the target, set ServiceAccount:Username and" -ForegroundColor Yellow
	Write-Host "    a ProtectedPassword generated ON THE TARGET (pass the password as an argument):" -ForegroundColor Yellow
	Write-Host "        dotnet ActiveRolesDashboard.dll --protect-secret `"<password>`"" -ForegroundColor Yellow
}
