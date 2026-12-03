param(
    [Parameter(Mandatory)][string]$ApplicationDirectory,
    [Parameter(Mandatory)][string]$Config,
    [ValidatePattern('^[A-Za-z0-9_-]{3,64}$')][string]$Name = 'thinkpad-reader'
)
$ErrorActionPreference = 'Stop'
# Local provisioning only. No secret in command arguments, terminal output, transcript or a plaintext file.
$exe = Join-Path (Resolve-Path -LiteralPath $ApplicationDirectory) 'Rag.Mcp.HttpsReadOnly.exe'
$output = Join-Path $env:LOCALAPPDATA "Rag\McpReader\$Name.token.clixml"
if (Test-Path -LiteralPath $output) { throw 'An encrypted credential already exists; revoke/rotate explicitly.' }
$info = [Diagnostics.ProcessStartInfo]::new($exe)
$info.UseShellExecute = $false; $info.CreateNoWindow = $true
$info.RedirectStandardOutput = $true; $info.RedirectStandardError = $true
$info.Environment.Clear()
foreach ($key in @('SystemRoot','WINDIR','TEMP','TMP','USERPROFILE','LOCALAPPDATA','APPDATA')) { $info.Environment[$key] = [Environment]::GetEnvironmentVariable($key) }
foreach ($arg in @('--create-reader',(Resolve-Path -LiteralPath $Config).Path,'--name',$Name)) { $info.ArgumentList.Add($arg) }
$process = [Diagnostics.Process]::Start($info)
try {
    $read = $process.StandardOutput.ReadToEndAsync(); $errorRead = $process.StandardError.ReadToEndAsync()
    if (-not $process.WaitForExit(30000)) { $process.Kill($true); throw 'Local credential preparation timed out.' }
    $raw = $read.GetAwaiter().GetResult(); $diagnostic = $errorRead.GetAwaiter().GetResult()
    if ($process.ExitCode -ne 0) { throw 'Local credential preparation failed; no secret was printed.' }
    try { $credential = $raw | ConvertFrom-Json -ErrorAction Stop } catch { throw 'Invalid local credential response.' }
    if ($credential.token -notmatch '^rag_[A-Za-z0-9_-]{20,96}$') { throw 'Invalid credential response.' }
    $directory = Split-Path -Parent $output; New-Item -ItemType Directory -Path $directory -Force | Out-Null
    $secure = ConvertTo-SecureString -String $credential.token -AsPlainText -Force
    $secure | Export-Clixml -LiteralPath $output -NoClobber
    $acl = [Security.AccessControl.FileSecurity]::new()
    $acl.SetAccessRuleProtection($true,$false)
    foreach ($sid in @([Security.Principal.WindowsIdentity]::GetCurrent().User.Value,'S-1-5-18','S-1-5-32-544')) {
        $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new([Security.Principal.SecurityIdentifier]::new($sid),'FullControl','Allow'))
    }
    Set-Acl -LiteralPath $output -AclObject $acl
    [pscustomobject]@{ id=$credential.Id; expiresUtc=$credential.ExpiresUtc; encryptedLocalToken=$output; scope='fixed-library reader'; clientProvisioned=$false }
} finally {
    $raw=$null; $diagnostic=$null; $credential=$null
    if ($secure) { $secure.Dispose() }
    if (-not $process.HasExited) { $process.Kill($true) }
    $process.Dispose()
}
