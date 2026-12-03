param([Parameter(Mandatory=$true)][string]$OpenEdgeHome,
      [string]$LabParent = [IO.Path]::GetTempPath(),
      [string]$PublishedAppDirectory)
$ErrorActionPreference='Stop'
if($PSVersionTable.PSVersion.Major -lt 7){throw 'Use existing PowerShell 7; no installation is performed'}
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$d=[IO.Path]::GetFullPath($OpenEdgeHome)
foreach($name in @('prodb.exe','_mprosrv.exe','_mprshut.exe')){if(-not(Test-Path -LiteralPath (Join-Path $d "bin/$name"))){throw 'Required existing OpenEdge tools unavailable'}}
$ports=51237,51238,51239,5186,53286
if([Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().GetActiveTcpListeners()|Where-Object Port -in $ports){throw 'A dedicated lab port is occupied; no process is changed'}
$root=Join-Path ([IO.Path]::GetFullPath($LabParent)) ('rag-openedge-lab-'+[Guid]::NewGuid().ToString('N'))
if(Test-Path -LiteralPath $root){throw 'New scratch directory required'}
New-Item -ItemType Directory -Path "$root/keys"|Out-Null
$rsa=[Security.Cryptography.RSA]::Create(2048)
$req=[Security.Cryptography.X509Certificates.CertificateRequest]::new('CN=localhost',$rsa,[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pkcs1)
$san=[Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder]::new();$san.AddDnsName('localhost');$req.CertificateExtensions.Add($san.Build())
$req.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509BasicConstraintsExtension]::new($false,$false,0,$true))
$cert=$req.CreateSelfSigned([DateTimeOffset]::UtcNow.AddMinutes(-5),[DateTimeOffset]::UtcNow.AddDays(2))
[IO.File]::WriteAllText("$root/keys/rag_lab.pem",$rsa.ExportRSAPrivateKeyPem()+[Environment]::NewLine+$cert.ExportCertificatePem())
[IO.File]::WriteAllText("$root/trust.pem",$cert.ExportCertificatePem())
$rsa.Dispose();$cert.Dispose()
[IO.File]::WriteAllText("$root/tls.pf", '-keyaliaspasswd ""')
Write-Output "Disposable lab evidence: $root"
$env:DLC=$d;$env:WRKDIR=$root;$env:JREHOME="$d\jre";$env:PATH="$d\bin;$env:PATH"
Set-Location -LiteralPath $root
& "$d\bin\prodb.exe" sports2000 sports2000 > copy.log 2>&1
if($LASTEXITCODE -ne 0){throw 'PRODB failed'}

$broker=Start-Process -FilePath "$d\bin\_mprosrv.exe" -ArgumentList @('sports2000','-H','localhost','-S','51237','-ServerType','SQL','-minport','51238','-maxport','51239','-n','8','-Mn','1','-Ma','3','-Mi','1','-ssl','-keystorepath',"$root\keys",'-keyalias','rag_lab','-pf',"$root\tls.pf") -WorkingDirectory $root -WindowStyle Hidden -RedirectStandardOutput "$root\broker2.stdout" -RedirectStandardError "$root\broker2.stderr" -PassThru
try {
 $ready=$false
 for($i=0;$i -lt 40;$i++){
  $tcp=[Net.Sockets.TcpClient]::new();try{$tcp.Connect('127.0.0.1',51237);$ready=$true;break}catch{}finally{$tcp.Dispose()}
  Start-Sleep -Milliseconds 200
 }
 if(-not $ready){throw 'Broker not ready'}
 $password=[Guid]::NewGuid().ToString('N');$user='rag_read_'+[Guid]::NewGuid().ToString('N').Substring(0,8)
 $psi=[Diagnostics.ProcessStartInfo]::new("$env:windir\SysWOW64\WindowsPowerShell\v1.0\powershell.exe")
 $psi.UseShellExecute=$false;$psi.CreateNoWindow=$true;$psi.RedirectStandardInput=$true;$psi.RedirectStandardOutput=$true;$psi.RedirectStandardError=$true
 foreach($arg in @('-NoProfile','-NonInteractive','-File',"$PSScriptRoot\Bootstrap-LabAccount.ps1")){$psi.ArgumentList.Add($arg)}
 $proc=[Diagnostics.Process]::Start($psi)
 $proc.StandardInput.Write((ConvertTo-Json -Compress @{port=51237;trustStore="$root\trust.pem";password=$password;user=$user}));$proc.StandardInput.Close()
 $result=$proc.StandardOutput.ReadToEnd();$err=$proc.StandardError.ReadToEnd();$proc.WaitForExit()
 if($err){throw 'Bootstrap emitted an error; credentials not logged'}
 $bootstrap=$result|ConvertFrom-Json
 if(-not $bootstrap.ok){$result;throw 'TLS/bootstrap failed'}
 $sqlListeners=@([Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().GetActiveTcpListeners()|Where-Object Port -in 51237,51238,51239)
 if($sqlListeners|Where-Object {-not [Net.IPAddress]::IsLoopback($_.Address)}){throw 'A scratch SQL listener is not loopback'}
 $parameters=@(@{name='minimum';kind='Integer';minimum=0;maximum=100000},@{name='maximum';kind='Integer';minimum=0;maximum=100000})
 function Query($id,$sql,$params,$rows){ @{query=@{id=$id;operation='DataRead';parameters=@($params);maxRows=$rows;maxBytes=4096;timeout='00:00:15';maxConcurrency=1};sql=$sql} }
 $helper=if($PublishedAppDirectory){Join-Path ([IO.Path]::GetFullPath($PublishedAppDirectory)) 'workers/openedge_odbc/read.ps1'}else{"$repo\workers\openedge_odbc\read.ps1"}
 # Separate native TLS negative: same real endpoint/account, deliberately wrong certificate name.
 $tlsRequest=@{contract='openedge-odbc-read/1';host='127.0.0.1';port=51237;database='sports2000';serverName='wrong.invalid';trustStore="$root\trust.pem";user=$user;password=$password;sql='SELECT CustNum FROM PUB.Customer WHERE CustNum = ?';parameters=@(@{name='id';kind='Integer';value=1});maxRows=1;maxBytes=4096;timeout=10}
 $tlsStart=[Diagnostics.ProcessStartInfo]::new("$env:windir\SysWOW64\WindowsPowerShell\v1.0\powershell.exe")
 $tlsStart.UseShellExecute=$false;$tlsStart.CreateNoWindow=$true;$tlsStart.RedirectStandardInput=$true;$tlsStart.RedirectStandardOutput=$true;$tlsStart.RedirectStandardError=$true
 foreach($arg in @('-NoProfile','-NonInteractive','-File',$helper)){$tlsStart.ArgumentList.Add($arg)}
 $tlsChild=[Diagnostics.Process]::Start($tlsStart)
 $tlsChild.StandardInput.Write((ConvertTo-Json -Compress -Depth 8 $tlsRequest));$tlsChild.StandardInput.Close()
 $tlsOutput=$tlsChild.StandardOutput.ReadToEnd();$tlsError=$tlsChild.StandardError.ReadToEnd();$tlsChild.WaitForExit()
 $tlsResult=$tlsOutput|ConvertFrom-Json
 if($tlsError -or $tlsChild.ExitCode -ne 0 -or $tlsResult.ok -or $tlsResult.error -ne 'ProviderFailure'){throw 'Native wrong-name TLS control failed'}
 [IO.File]::WriteAllText("$root\tls-negative.json",(ConvertTo-Json @{wrongCertificateNameRejected=$true;childPid=$tlsChild.Id;bits=$tlsResult.bits}))
 $config=@{contract='openedge-odbc-host/1';providerId='openedge-lab';label='OpenEdge 11.7 Sports2000 laboratorio real (solo lectura)';bridge=@{helperScript=$helper;helperSha256=(Get-FileHash -LiteralPath $helper -Algorithm SHA256).Hash.ToLowerInvariant();trustStore="$root\trust.pem";destination=@{host='127.0.0.1';port=51237;database='sports2000'};expectedServerName='localhost'};userEnvironment='RAG_OE_LAB_USER';passwordEnvironment='RAG_OE_LAB_PASSWORD';queries=@((Query 'customer-range' 'SELECT CustNum,Name,SalesRep FROM PUB.Customer WHERE CustNum >= ? AND CustNum <= ? ORDER BY CustNum' $parameters 10),(Query 'excluded-order' 'SELECT COUNT(*) AS RecordCount FROM PUB.Order' @() 1),(Query 'customer-budget' 'SELECT CustNum,Name,SalesRep FROM PUB.Customer WHERE CustNum >= ? AND CustNum <= ? ORDER BY CustNum' $parameters 1))}
 $config|ConvertTo-Json -Depth 12|Set-Content -LiteralPath "$root\host.json" -Encoding utf8
 if(-not(Test-Path -LiteralPath "$root\state")){
  & dotnet "$repo\artifacts\bin\Rag.Cli\Release\net10.0\Rag.Cli.dll" init --state "$root\state" > "$root\init.log"
  if($LASTEXITCODE -ne 0){throw 'State init failed'}
 }
 $webExecutable=if($PublishedAppDirectory){Join-Path ([IO.Path]::GetFullPath($PublishedAppDirectory)) 'Rag.Web.exe'}else{(Get-Command dotnet).Source}
 $psi=[Diagnostics.ProcessStartInfo]::new($webExecutable)
 $psi.UseShellExecute=$false;$psi.CreateNoWindow=$true;$psi.RedirectStandardOutput=$true;$psi.RedirectStandardError=$true
 if(-not $PublishedAppDirectory){$psi.ArgumentList.Add("$repo\artifacts\bin\Rag.Web\Release\net10.0\Rag.Web.dll")}
 foreach($arg in @('--state',"$root\state",'--port','5186','--openedge-odbc-host',"$root\host.json")){$psi.ArgumentList.Add($arg)}
 $psi.Environment['RAG_OE_LAB_USER']=$user;$psi.Environment['RAG_OE_LAB_PASSWORD']=$password
 $web=[Diagnostics.Process]::Start($psi)
 $webout=$web.StandardOutput.ReadToEndAsync();$weberr=$web.StandardError.ReadToEndAsync()
 try{
  $ready=$false
  for($i=0;$i -lt 60;$i++){
   try{$response=Invoke-WebRequest 'http://127.0.0.1:5186/api/remote-database/execution/status' -TimeoutSec 2;if($response.StatusCode -eq 200){$ready=$true;break}}catch{}
   if($web.HasExited){break};Start-Sleep -Milliseconds 200
  }
  if(-not $ready){throw 'Web not ready'}
  & node "$repo\tests\Rag.OpenEdge.Odbc.Tests\real-engine.mjs" 'http://127.0.0.1:5186' $root
  if($LASTEXITCODE -ne 0){throw 'App/engine QA failed'}
  & "$d\bin\_mprshut.exe" "$root\sports2000" -by > "$root\source-stop.log" 2>&1
  if($LASTEXITCODE -ne 0){throw 'Scratch broker stop failed'}
  & node "$repo\tests\Rag.OpenEdge.Odbc.Tests\source-unavailable.mjs" 'http://127.0.0.1:5186' $root
  if($LASTEXITCODE -ne 0){throw 'Source-unavailable QA failed'}
 }finally{
  if(-not $web.HasExited){$web.Kill($true)};$web.WaitForExit()
  [IO.File]::WriteAllText("$root\web.log",$webout.GetAwaiter().GetResult()+$weberr.GetAwaiter().GetResult())
 }
}finally{
 if(Test-Path -LiteralPath "$root\sports2000.lk"){& "$d\bin\_mprshut.exe" "$root\sports2000" -by > shutdown2.log 2>&1}
 $remaining=@([Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().GetActiveTcpListeners()|Where-Object Port -in $ports)
 [IO.File]::WriteAllText("$root\process-receipt.json",(ConvertTo-Json -Depth 5 @{brokerPid=$broker.Id;bootstrapPid=$proc.Id;webPid=$web.Id;brokerVersion=(Get-Item -LiteralPath "$d\bin\_mprosrv.exe").VersionInfo.FileVersion;sqlListeners=@($sqlListeners|ForEach-Object {@{address=[string]$_.Address;port=$_.Port}});remainingLabListeners=@($remaining|ForEach-Object {$_.Port});webExecutable=$webExecutable;helper=$helper;helperSha256=(Get-FileHash -LiteralPath $helper).Hash;live5079Modified=$false}))
 if($remaining.Count){throw 'Unexpected remaining lab listener; preserve evidence'}
}
