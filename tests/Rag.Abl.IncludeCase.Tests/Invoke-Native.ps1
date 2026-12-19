param([Parameter(Mandatory=$true)][string]$InstallationRoot,[Parameter(Mandatory=$true)][string]$OutputDirectory,[string]$SourceProbeRoot)
$ErrorActionPreference='Stop'
$root=[IO.Path]::GetFullPath($OutputDirectory)
if(-not [IO.Path]::IsPathFullyQualified($OutputDirectory) -or $root.StartsWith('\\') -or (Test-Path -LiteralPath $root)){throw 'Fresh absolute local output required'}
$dlc=[IO.Path]::GetFullPath($InstallationRoot);$exe=Join-Path $dlc 'bin\_progres.exe'
if((Get-FileHash -LiteralPath $exe).Hash -ine '42220641518B1EF139A2A9B47231AA1DA3AF197197305D23199AFDD5FCFF8A96'){throw 'Unexpected AVM'}
New-Item -ItemType Directory -Path $root,(Join-Path $root 'a'),(Join-Path $root 'b'),(Join-Path $root 'temp')|Out-Null
$ascii=[Text.Encoding]::ASCII
[IO.File]::WriteAllText((Join-Path $root 'a\selection.i'),'DEFINE VARIABLE picked AS CHARACTER NO-UNDO INITIAL "A".',$ascii)
[IO.File]::WriteAllText((Join-Path $root 'b\selection.i'),'DEFINE VARIABLE picked AS CHARACTER NO-UNDO INITIAL "B".',$ascii)
[IO.File]::WriteAllText((Join-Path $root 'main.p'),@'
{selection.I}
OUTPUT TO VALUE(SESSION:PARAMETER + ".txt").
PUT UNFORMATTED "OPSYS=" OPSYS SKIP "PROVERSION=" PROVERSION SKIP
 "NUM-DBS=" NUM-DBS SKIP "PROPATH=" PROPATH SKIP
 "PICKED=" picked SKIP "SEARCH=" SEARCH("selection.I") SKIP "COMPLETE=YES" SKIP.
OUTPUT CLOSE.
QUIT.
'@,$ascii)
$pf=Join-Path $root 'isolated.pf';[IO.File]::WriteAllText($pf,'-cpinternal ISO8859-1 -cpstream ISO8859-1 -cpcoll Basic',$ascii)
if($SourceProbeRoot){$SourceProbeRoot=[IO.Path]::GetFullPath($SourceProbeRoot);if($SourceProbeRoot.StartsWith('\\') -or -not(Test-Path -LiteralPath (Join-Path $SourceProbeRoot 'dsOrderTT.i'))){throw 'Known local source required'}
 [IO.File]::WriteAllText((Join-Path $root 'probe.p'),@'
OUTPUT TO "source.txt".
PUT UNFORMATTED "OPSYS=" OPSYS SKIP "PROVERSION=" PROVERSION SKIP "NUM-DBS=" NUM-DBS SKIP
 "PROPATH=" PROPATH SKIP "FOUND=" SEARCH("dsOrderTT.I") SKIP "COMPLETE=YES" SKIP.
OUTPUT CLOSE.
QUIT.
'@,$ascii)
}
$receipt=[ordered]@{version='own-include-case-native/1';noDatabase=$true;exeSha256=(Get-FileHash -LiteralPath $exe).Hash.ToLowerInvariant();fileVersion=(Get-Item -LiteralPath $exe).VersionInfo.FileVersion;runs=@();acceptsF2=$false}
foreach($case in $(if($SourceProbeRoot){@('ab','ba','source')}else{@('ab','ba')})){
 $folders=if($case -eq 'ab'){@('A','b')}else{@('B','a')};$propath=if($case -eq 'source'){$SourceProbeRoot}else{($folders|ForEach-Object {Join-Path $root $_}) -join ','};$propath+=",$root,$dlc\tty,$dlc\tty\netlib.pl"
 $ini=Join-Path $root ($case+'.ini');$settings=@("DLC=$dlc","PROMSGS=$dlc\promsgs","PROCFG=$dlc\progress.cfg","PROSTARTUP=$pf","PROPATH=$propath");[IO.File]::WriteAllLines($ini,@('[Startup]')+$settings+@('[WinChar Startup]')+$settings,$ascii)
 $psi=[Diagnostics.ProcessStartInfo]::new($exe);$psi.WorkingDirectory=$root;$psi.UseShellExecute=$false;$psi.CreateNoWindow=$true;$psi.WindowStyle='Hidden';$psi.RedirectStandardOutput=$true;$psi.RedirectStandardError=$true
 foreach($k in @($psi.Environment.Keys)){if($k -match '^(PRO|DLC$)'){[void]$psi.Environment.Remove($k)}}
 foreach($pair in @{DLC=$dlc;PROMSGS="$dlc\promsgs";PROCFG="$dlc\progress.cfg";PROSTARTUP=$pf;PROPATH=$propath}.GetEnumerator()){$psi.Environment[$pair.Key]=$pair.Value}
 $program=if($case -eq 'source'){'probe.p'}else{'main.p'}
 foreach($arg in @('-b','-basekey','INI','-ininame',$ini,'-pf',$pf,'-T',(Join-Path $root 'temp'),'-p',(Join-Path $root $program),'-param',$case)){$psi.ArgumentList.Add($arg)}
 $p=[Diagnostics.Process]::new();$p.StartInfo=$psi;$child=$null;$exit=$null
 try{$null=$p.Start();$child=$p.Id;$stdout=$p.StandardOutput.ReadToEndAsync();$stderr=$p.StandardError.ReadToEndAsync();if(-not $p.WaitForExit(30000)){throw 'Native deadline'};$exit=$p.ExitCode;[IO.File]::WriteAllText((Join-Path $root ($case+'.stdout')),$stdout.GetAwaiter().GetResult());[IO.File]::WriteAllText((Join-Path $root ($case+'.stderr')),$stderr.GetAwaiter().GetResult());if($exit -ne 0){throw 'Native failed'}}
 finally{if($child -and -not $p.HasExited){$p.Kill();$p.WaitForExit()};$receipt.runs+=@([ordered]@{case=$case;pid=$child;exit=$exit;closed=($child -and $p.HasExited);propath=$propath});$receipt|ConvertTo-Json -Depth 6|Set-Content (Join-Path $root 'receipt.json') -Encoding utf8;$p.Dispose()}
 $lines=Get-Content -LiteralPath (Join-Path $root ($case+'.txt'));$want=if($case -eq 'ab'){'PICKED=A'}else{'PICKED=B'}
 if(($case -ne 'source' -and $lines -notcontains $want) -or $lines -notcontains 'OPSYS=WIN32' -or $lines -notcontains 'NUM-DBS=0' -or $lines -notcontains 'COMPLETE=YES'){throw 'Native comparison not confirmed'}
 if($case -eq 'source'){$found=@($lines|Where-Object {$_ -like 'FOUND=*'});if($found.Count -ne 1){throw 'Source lookup missing'};$path=$found[0].Substring(6);if([IO.Path]::GetFullPath($path) -ine (Join-Path $SourceProbeRoot 'dsOrderTT.I') -or (Get-FileHash -LiteralPath $path).Hash -ne (Get-FileHash -LiteralPath (Join-Path $SourceProbeRoot 'dsOrderTT.i')).Hash){throw 'Different source resolved'};$receipt['sourceProbeRoot']=$SourceProbeRoot;$receipt['sourceProbeSha256']=(Get-FileHash -LiteralPath $path).Hash.ToLowerInvariant()}
}
$receipt['status']='Passed';$receipt['provenPolicy']='Windows ASCII include lookup ignores case and respects ordered PROPATH in this laboratory';$receipt|ConvertTo-Json -Depth 6|Set-Content (Join-Path $root 'receipt.json') -Encoding utf8
Get-ChildItem -LiteralPath $root -File -Recurse|Where-Object {$_.Name -ne 'hashes.json'}|ForEach-Object {[ordered]@{file=[IO.Path]::GetRelativePath($root,$_.FullName);sha256=(Get-FileHash -LiteralPath $_.FullName).Hash.ToLowerInvariant()}}|ConvertTo-Json|Set-Content (Join-Path $root 'hashes.json') -Encoding utf8
Write-Output ('PASS: uppercase include, ordered PROPATH, WIN32, no database; '+$receipt.runs.Count+' owned processes closed')
