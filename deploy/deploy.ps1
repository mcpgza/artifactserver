# Deploys the working tree to the server: uploads the sources, creates deploy/.env with random secrets on the first
# run (secrets stay on the server), then builds and starts the compose stack.
# The deploy target is not kept in the repository: pass the parameters, or put them in deploy/deploy.local.psd1
# (git-ignored), for example
#   @{ Server = '203.0.113.10'; SiteAddress = 'forms.example.com'; ProxyNetwork = 'proxy_default'
#      Key = 'C:\Users\me\.ssh\id_ed25519'; User = 'root'; RemoteDir = '/opt/artifactserver' }
# ProxyNetwork is the compose network of the reverse proxy that serves SITE_ADDRESS (see docker-compose.yml); it is
# written into deploy/.env on the first deploy only.
param(
    [string]$Server,
    [string]$SiteAddress,
    [string]$ProxyNetwork,
    [string]$User,
    [string]$Key,
    [string]$RemoteDir
)
$ErrorActionPreference = 'Stop'
$localSettings = Join-Path $PSScriptRoot 'deploy.local.psd1'
$local = if (Test-Path $localSettings) { Import-PowerShellDataFile $localSettings } else { @{} }
if (-not $Server) { $Server = $local.Server }
if (-not $SiteAddress) { $SiteAddress = $local.SiteAddress }
if (-not $ProxyNetwork) { $ProxyNetwork = $local.ProxyNetwork }
if (-not $User) { $User = if ($local.User) { $local.User } else { 'root' } }
if (-not $Key) { $Key = if ($local.Key) { $local.Key } else { "$HOME\.ssh\id_ed25519" } }
if (-not $RemoteDir) { $RemoteDir = if ($local.RemoteDir) { $local.RemoteDir } else { '/opt/artifactserver' } }
if (-not $Server -or -not $SiteAddress -or -not $ProxyNetwork) {
    throw "Set -Server, -SiteAddress and -ProxyNetwork, or create $localSettings (see the header of this script)."
}
$root = Split-Path $PSScriptRoot -Parent
$archive = Join-Path ([IO.Path]::GetTempPath()) 'artifactserver-deploy.tgz'
$target = "$User@$Server"
$sshArgs = @('-i', $Key, '-o', 'BatchMode=yes')

Push-Location $root
try {
    tar -czf $archive --exclude=bin --exclude=obj --exclude=.vs --exclude=deploy/.env --exclude=deploy/app.env --exclude=deploy/deploy.local.psd1 `
        ArtifactServer.slnx Directory.Build.props src deploy
    if ($LASTEXITCODE -ne 0) { throw 'tar failed' }
} finally { Pop-Location }

ssh @sshArgs $target "mkdir -p $RemoteDir"
scp @sshArgs $archive "${target}:/tmp/artifactserver-deploy.tgz"
if ($LASTEXITCODE -ne 0) { throw 'upload failed' }

$script = @"
set -euo pipefail
cd $RemoteDir
rm -rf src deploy/caddy deploy/Dockerfile deploy/docker-compose.yml
tar -xzf /tmp/artifactserver-deploy.tgz
rm /tmp/artifactserver-deploy.tgz
if [ ! -f deploy/.env ]; then
  umask 077
  printf 'SITE_ADDRESS=%s\nPLATFORM_NETWORK=%s\nPOSTGRES_PASSWORD=%s\nAPI_KEY=%s\n' \
    '$SiteAddress' '$ProxyNetwork' "`$(openssl rand -hex 24)" "`$(openssl rand -hex 32)" > deploy/.env
  echo 'created deploy/.env with new secrets'
fi
cd deploy
docker compose up -d --build --remove-orphans
docker image prune -f >/dev/null
docker compose ps
"@
# Passed base64-encoded: PowerShell appends CRLF to text piped into a native command, which breaks the last bash line.
$encoded = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes(($script -replace "`r", '')))
ssh @sshArgs $target "echo $encoded | base64 -d | bash"
if ($LASTEXITCODE -ne 0) { throw 'remote deploy failed' }
Write-Host "Deployed: https://$SiteAddress/admin (API key: ssh $target grep API_KEY $RemoteDir/deploy/.env)"
