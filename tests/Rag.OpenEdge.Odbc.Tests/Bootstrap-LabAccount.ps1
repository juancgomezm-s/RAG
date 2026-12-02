$ErrorActionPreference='Stop'
[Console]::InputEncoding=[Text.UTF8Encoding]::new($false)
[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
$r=ConvertFrom-Json ([Console]::In.ReadToEnd())
try {
 if([Environment]::Is64BitProcess){throw 'Expected x86'}
 if($r.user -notmatch '^rag_read_[a-f0-9]{8}$'){throw 'Invalid scratch identity'}
 $b=[Data.Odbc.OdbcConnectionStringBuilder]::new();$b.Driver='Progress OpenEdge 11.7 Driver'
 $b['HostName']='127.0.0.1';$b['PortNumber']=[string]$r.port;$b['Database']='sports2000'
 $b['UID']=$env:USERNAME;$b['PWD']='';$b['EncryptionMethod']='1';$b['ValidateServerCertificate']='1';$b['HostNameInCertificate']='localhost';$b['TrustStore']=[string]$r.trustStore;$b['LoginTimeout']='10'
 $c=[Data.Odbc.OdbcConnection]::new($b.ConnectionString)
 try{
  $c.Open();$q=$c.CreateCommand();$q.CommandTimeout=10
  # The first explicit SQL account must be a DBA; otherwise implicit owner login ceases to exist.
  $admin='rag_admin_'+[Guid]::NewGuid().ToString('N').Substring(0,8)
  $tx=$c.BeginTransaction();$q.Transaction=$tx
  try{
   $q.CommandText="CREATE USER '$admin', '$($r.password)' FOR SQL ONLY";[void]$q.ExecuteNonQuery()
   $q.CommandText="GRANT DBA TO '$admin'";[void]$q.ExecuteNonQuery();$tx.Commit()
  }finally{$tx.Dispose();$q.Dispose()}
  $c.Dispose();$b['UID']=$admin;$b['PWD']=[string]$r.password
  $c=[Data.Odbc.OdbcConnection]::new($b.ConnectionString);$c.Open()
  $q=$c.CreateCommand();$q.CommandTimeout=10
  $tx=$c.BeginTransaction();$q.Transaction=$tx
  try{
   $q.CommandText="CREATE USER '$($r.user)', '$($r.password)' FOR SQL ONLY";[void]$q.ExecuteNonQuery()
   $q.CommandText="GRANT SELECT ON PUB.Customer TO '$($r.user)'";[void]$q.ExecuteNonQuery()
   $tx.Commit()
  }finally{$tx.Dispose();$q.Dispose()}
 }finally{$c.Dispose()}
 [Console]::Out.Write('{"ok":true,"bits":32,"tls":true}')
}catch{
 $e=$_.Exception;while($e.InnerException){$e=$e.InnerException}
 $codes=@();if($e -is [Data.Odbc.OdbcException]){$codes=@($e.Errors|ForEach-Object {@{state=$_.SQLState;native=$_.NativeError}})}
 [Console]::Out.Write((ConvertTo-Json -Compress -Depth 5 -InputObject @{ok=$false;type=$e.GetType().FullName;codes=$codes}))
}
