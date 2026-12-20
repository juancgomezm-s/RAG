param([Parameter(Mandatory=$true)][string]$InstallationRoot,[Parameter(Mandatory=$true)][string]$OutputDirectory)
$ErrorActionPreference='Stop'
$root=[IO.Path]::GetFullPath($OutputDirectory);$dlc=[IO.Path]::GetFullPath($InstallationRoot);$exe=Join-Path $dlc 'bin\_progres.exe'
if(-not [IO.Path]::IsPathFullyQualified($OutputDirectory) -or $root.StartsWith('\\') -or (Test-Path -LiteralPath $root)){throw 'Fresh absolute local output required'}
if((Get-FileHash -LiteralPath $exe).Hash -ine '42220641518B1EF139A2A9B47231AA1DA3AF197197305D23199AFDD5FCFF8A96'){throw 'Unexpected AVM'}
New-Item -ItemType Directory -Path $root,(Join-Path $root 'temp')|Out-Null
$ascii=[Text.Encoding]::ASCII
function Source([string]$name,[string]$text){[IO.File]::WriteAllText((Join-Path $root $name),$text.Replace("`r`n","`n"),$ascii)}
$declaration="DEFINE VARIABLE h AS HANDLE NO-UNDO.`n";$creation='RUN "alpha.p" PERSISTENT SET h.'+"`n"
$routine="PROCEDURE invokeWorker:`nRUN identify IN h.`nEND PROCEDURE.`n"
Source 'ordered.p' ($declaration+$creation+"RUN invokeWorker.`n"+$routine)
Source 'external.p' ($declaration+"PROCEDURE initialize:`n"+$creation+"END PROCEDURE.`n"+$routine)
Source 'reinit.p' ($declaration+$creation+"RUN invokeWorker.`nPROCEDURE resetWorker:`n"+'RUN "beta.p" PERSISTENT SET h.'+"`nEND PROCEDURE.`n"+$routine)
Source 'alpha.p' @'
PROCEDURE identify:
 OUTPUT TO VALUE(SESSION:PARAMETER + ".observed") APPEND.
 PUT UNFORMATTED "MARKER=alpha;CHILD=" STRING(THIS-PROCEDURE) ";OWNER=" STRING(SOURCE-PROCEDURE) SKIP.
 OUTPUT CLOSE.
END PROCEDURE.
'@
Source 'beta.p' (([IO.File]::ReadAllText((Join-Path $root 'alpha.p'))).Replace('MARKER=alpha','MARKER=beta'))
$prefix=@'
DEFINE VARIABLE ownerA AS HANDLE NO-UNDO.
DEFINE VARIABLE ownerB AS HANDLE NO-UNDO.
DEFINE VARIABLE rejectedBeforeInit AS LOGICAL NO-UNDO.
DEFINE VARIABLE distinctOwners AS LOGICAL NO-UNDO.
'@
$prefix += "`n"
Source 'ordered-driver.p' ($prefix+'RUN "ordered.p" PERSISTENT SET ownerA.')
Source 'external-driver.p' ($prefix+@'
RUN "external.p" PERSISTENT SET ownerA.
RUN invokeWorker IN ownerA NO-ERROR.
rejectedBeforeInit = ERROR-STATUS:ERROR.
RUN initialize IN ownerA.
RUN invokeWorker IN ownerA.
'@)
Source 'reinit-driver.p' ($prefix+@'
RUN "reinit.p" PERSISTENT SET ownerA.
RUN resetWorker IN ownerA.
RUN invokeWorker IN ownerA.
'@)
Source 'instances-driver.p' ($prefix+@'
RUN "external.p" PERSISTENT SET ownerA.
RUN "external.p" PERSISTENT SET ownerB.
distinctOwners = ownerA <> ownerB.
RUN initialize IN ownerA.
RUN invokeWorker IN ownerA.
RUN invokeWorker IN ownerB NO-ERROR.
rejectedBeforeInit = ERROR-STATUS:ERROR.
RUN initialize IN ownerB.
RUN invokeWorker IN ownerB.
'@)
$suffix=@'
OUTPUT TO VALUE(SESSION:PARAMETER + ".txt").
PUT UNFORMATTED "OPSYS=" OPSYS SKIP "PROVERSION=" PROVERSION SKIP "NUM-DBS=" NUM-DBS SKIP
 "OUTER-ERROR-FLAG=" rejectedBeforeInit SKIP "DISTINCT-OWNERS=" distinctOwners SKIP "COMPLETE=YES" SKIP.
OUTPUT CLOSE.
IF VALID-HANDLE(ownerA) THEN DELETE PROCEDURE ownerA.
IF VALID-HANDLE(ownerB) THEN DELETE PROCEDURE ownerB.
'@
foreach($case in @('ordered','external','reinit','instances')){Source ($case+'-driver.p') (([IO.File]::ReadAllText((Join-Path $root ($case+'-driver.p'))))+"`n"+$suffix)}
Source 'driver.p' @'
DEFINE VARIABLE issue AS INTEGER NO-UNDO.
DEFINE VARIABLE selected AS CHARACTER NO-UNDO.
selected = IF SESSION:PARAMETER = "instances" THEN "external" ELSE SESSION:PARAMETER.
COMPILE VALUE(selected + ".p") PREPROCESS VALUE(SESSION:PARAMETER + ".pre")
 XREF VALUE(SESSION:PARAMETER + ".xref") DEBUG-LIST VALUE(SESSION:PARAMETER + ".debug") NO-ERROR.
IF COMPILER:ERROR THEN DO:
 OUTPUT TO VALUE(SESSION:PARAMETER + ".compile-errors").
 DO issue = 1 TO ERROR-STATUS:NUM-MESSAGES: PUT UNFORMATTED ERROR-STATUS:GET-MESSAGE(issue) SKIP. END.
 OUTPUT CLOSE.
 QUIT.
END.
RUN VALUE(SESSION:PARAMETER + "-driver.p").
QUIT.
'@
$pf=Join-Path $root 'isolated.pf';Source 'isolated.pf' '-cpinternal ISO8859-1 -cpstream ISO8859-1 -cpcoll Basic'
$propath="$root,$dlc\tty,$dlc\tty\netlib.pl";$ini=Join-Path $root 'isolated.ini';$settings=@("DLC=$dlc","PROMSGS=$dlc\promsgs","PROCFG=$dlc\progress.cfg","PROSTARTUP=$pf","PROPATH=$propath")
[IO.File]::WriteAllLines($ini,@('[Startup]')+$settings+@('[WinChar Startup]')+$settings,$ascii)
$receipt=[ordered]@{version='own-instance-handle-native/1';exeSha256=(Get-FileHash -LiteralPath $exe).Hash.ToLowerInvariant();fileVersion=(Get-Item -LiteralPath $exe).VersionInfo.FileVersion;noDatabase=$true;runs=@();acceptsF2=$false}
foreach($case in @('ordered','external','reinit','instances')){
 $psi=[Diagnostics.ProcessStartInfo]::new($exe);$psi.WorkingDirectory=$root;$psi.UseShellExecute=$false;$psi.CreateNoWindow=$true;$psi.WindowStyle='Hidden';$psi.RedirectStandardOutput=$true;$psi.RedirectStandardError=$true
 foreach($k in @($psi.Environment.Keys)){if($k -match '^(PRO|DLC$)'){[void]$psi.Environment.Remove($k)}}
 foreach($pair in @{DLC=$dlc;PROMSGS="$dlc\promsgs";PROCFG="$dlc\progress.cfg";PROSTARTUP=$pf;PROPATH=$propath}.GetEnumerator()){$psi.Environment[$pair.Key]=$pair.Value}
 foreach($arg in @('-b','-basekey','INI','-ininame',$ini,'-pf',$pf,'-T',(Join-Path $root 'temp'),'-p',(Join-Path $root 'driver.p'),'-param',$case)){$psi.ArgumentList.Add($arg)}
 $p=[Diagnostics.Process]::new();$p.StartInfo=$psi;$child=$null;$exit=$null
 try{$null=$p.Start();$child=$p.Id;$stdout=$p.StandardOutput.ReadToEndAsync();$stderr=$p.StandardError.ReadToEndAsync();if(-not $p.WaitForExit(30000)){throw 'Native deadline'};$exit=$p.ExitCode;[IO.File]::WriteAllText((Join-Path $root ($case+'.stdout')),$stdout.GetAwaiter().GetResult());[IO.File]::WriteAllText((Join-Path $root ($case+'.stderr')),$stderr.GetAwaiter().GetResult());if($exit -ne 0){throw 'Native failed'}}
 finally{if($child -and -not $p.HasExited){$p.Kill();$p.WaitForExit()};$receipt.runs+=@([ordered]@{case=$case;pid=$child;exit=$exit;closed=($child -and $p.HasExited)});$receipt|ConvertTo-Json -Depth 6|Set-Content (Join-Path $root 'receipt.json') -Encoding utf8;$p.Dispose()}
 $lines=Get-Content -LiteralPath (Join-Path $root ($case+'.txt'));$observed=Get-Content -LiteralPath (Join-Path $root ($case+'.observed'))
 if($lines -notcontains 'OPSYS=WIN32' -or $lines -notcontains 'NUM-DBS=0' -or $lines -notcontains 'COMPLETE=YES'){throw 'Native context incomplete'}
 # The inner RUN error need not propagate into ERROR-STATUS of the outer RUN.
 # Observe native 2125 and missing invocation, never infer success from the outer flag.
 if($case -in @('external','instances') -and -not ([IO.File]::ReadAllText((Join-Path $root ($case+'.stdout'))).Contains('(2125)'))){throw 'Missing native uninitialized-handle rejection'}
 if($case -eq 'instances' -and $lines -notcontains 'DISTINCT-OWNERS=yes'){throw 'Missing instance distinction'}
 $expected=if($case -in @('reinit','instances')){2}else{1};if($observed.Count -ne $expected){throw 'Unexpected native call count'}
 if($case -eq 'reinit' -and $observed[-1] -notlike 'MARKER=beta;*'){throw 'Reinitialization not observed'}
}
$receipt['status']='Passed';$receipt|ConvertTo-Json -Depth 6|Set-Content (Join-Path $root 'receipt.json') -Encoding utf8
Get-ChildItem -LiteralPath $root -Recurse -File|Where-Object {$_.Name -ne 'hashes.json'}|ForEach-Object {[ordered]@{file=[IO.Path]::GetRelativePath($root,$_.FullName);sha256=(Get-FileHash -LiteralPath $_.FullName).Hash.ToLowerInvariant()}}|ConvertTo-Json|Set-Content (Join-Path $root 'hashes.json') -Encoding utf8
'PASS four no-database native contrasts; all processes closed'
