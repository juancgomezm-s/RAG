# Test-only child. No database, environment dump or credential output.
$ErrorActionPreference='Stop'
[Console]::InputEncoding=[Text.UTF8Encoding]::new($false)
[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
if([Environment]::Is64BitProcess){throw 'Expected x86'}
$request=ConvertFrom-Json ([Console]::In.ReadToEnd())
$environment=[Environment]::GetEnvironmentVariables()
$referencesAbsent=-not $environment.Contains('RAG_ODBC_CANARY_USER') -and -not $environment.Contains('RAG_ODBC_CANARY_PASSWORD')
$canaryValuesAbsent=$true
foreach($value in $environment.Values){
 if([string]$value -ceq [string]$request.user -or [string]$value -ceq [string]$request.password){$canaryValuesAbsent=$false}
}
$flags=@{referencesAbsent=$referencesAbsent;canaryValuesAbsent=$canaryValuesAbsent;
 stdinReceived=([string]$request.user).Length -eq 32 -and ([string]$request.password).Length -eq 32;
 ordinaryEnvironmentPreserved=$environment['RAG_ODBC_CANARY_SAFE'] -ceq 'ordinary-driver-environment'}
[Console]::Out.Write((ConvertTo-Json -Compress -Depth 5 @{contract='openedge-odbc-read/1';bits=32;ok=$true;rows=@($flags)}))
