using System.Reflection;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32;

namespace RagWindowsSetup;

internal static class Program
{
    const string InstallMarker = "rag-install.json";
    const string DataMarker = "rag-user-data-v1";
    const string OfflineTokenVariable = "RAG_OFFLINE_EMBEDDING_TOKEN";
    const string OfflineModel = "rag-offline-term-hashing";
    static readonly string Revision = typeof(Program).Assembly.GetCustomAttributes<System.Reflection.AssemblyMetadataAttribute>()
        .Single(x => x.Key == "RagProductRevision").Value ?? throw new InvalidOperationException("Missing product revision");
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    static readonly string Exe = Environment.ProcessPath ?? throw new InvalidOperationException();
    static readonly string Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    static readonly string DefaultInstall = Path.Combine(Local,"Programs","RAG OpenEdge");
    static readonly string DefaultData = Path.Combine(Local,"RAG OpenEdge","Data");
    static readonly string RegistryKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\RagOpenEdgeLocal";
    record Installed(string Product, string Revision, string Data, int Port, bool Shortcuts);
    record OwnedRun(int Pid, long StartTicks, string Exe, int? EmbeddingPid = null, long? EmbeddingStartTicks = null,
        int? EmbeddingPort = null, string? SessionId = null);
    record Manifest(string Revision, Entry[] Files);
    record Entry(string Path,long Bytes,string Sha256);

    [STAThread]
    static int Main(string[] args)
    {
        bool quiet = args.Contains("--quiet", StringComparer.Ordinal);
        try
        {
            Application.EnableVisualStyles();
            var installedHere=File.Exists(Path.Combine(AppContext.BaseDirectory,InstallMarker));
            var verb=args.FirstOrDefault()??(installedHere?"launch":"install");
            var options=Parse(args.Skip(1).ToArray());
            var root=SafeAbsolute(options.GetValueOrDefault("root", installedHere?AppContext.BaseDirectory:DefaultInstall));
            return verb switch
            {
                "install" => Install(root,SafeAbsolute(options.GetValueOrDefault("data",DefaultData)), options, quiet),
                "launch" => Launch(root, options.ContainsKey("no-browser"), quiet),
                "stop" => WithLock(root,()=>{Stop(root, ReadInstall(root));return 0;}),
                "uninstall" => Uninstall(root,quiet),
                "remove-worker" => UninstallWorker(root,options),
                _ => throw new ArgumentException("Comando desconocido.")
            };
        }
        catch (Exception e)
        {
            Debug.WriteLine(e.ToString());
            if(!quiet) MessageBox.Show(e.Message,"RAG OpenEdge",MessageBoxButtons.OK,MessageBoxIcon.Error);
            else {try { if(args is not null && OptFile(args) is { } file) File.AppendAllText(file,e.ToString()+Environment.NewLine); } catch {}}
            return 1;
        }
    }

    static string? OptFile(string[] a) => Array.IndexOf(a,"--error-log") is int at && at>=0 && at+1<a.Length ? a[at+1] : null;

    static Dictionary<string,string> Parse(string[] args)
    {
        var parsed=new Dictionary<string,string>(StringComparer.Ordinal);
        for(int i=0;i<args.Length;i++)
        {
            var key=args[i];
            if(key is "--quiet" or "--no-shortcuts" or "--no-browser"){ parsed.Add(key[2..],"true"); continue; }
            if(key is not ("--root" or "--data" or "--port" or "--parent" or "--error-log") || ++i>=args.Length)
                throw new ArgumentException("Opción no reconocida o sin valor.");
            parsed.Add(key[2..],args[i]);
        }
        return parsed;
    }

    static string SafeAbsolute(string p)
    {
        if(!Path.IsPathFullyQualified(p) || p.StartsWith(@"\\",StringComparison.Ordinal))
            throw new ArgumentException("Se requiere una ruta absoluta en un disco local.");
        var full=Path.TrimEndingDirectorySeparator(Path.GetFullPath(p));
        var drive=Path.GetPathRoot(full);
        if(drive is null || full.Equals(Path.TrimEndingDirectorySeparator(drive),StringComparison.OrdinalIgnoreCase) ||
          new DriveInfo(drive).DriveType!=DriveType.Fixed)
            throw new ArgumentException("Selecciona una carpeta de un disco local fijo.");
        NoLinks(full);
        return full;
    }
    static void NoLinks(string full)
    {
        for(string? dir=full;dir!=null;dir=Path.GetDirectoryName(dir))
        {
            try { if((File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0)
                 throw new IOException("No se permiten enlaces ni redirecciones en las carpetas de instalación."); }
            catch(FileNotFoundException) {} catch(DirectoryNotFoundException) {}
        }
    }
    static bool Inside(string a,string b) =>
        a.StartsWith(b+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
    static int Port(Dictionary<string,string> options)
    {
        if(!int.TryParse(options.GetValueOrDefault("port","5078"),out var port) || port<1024 || port>65535 || port==5079)
            throw new ArgumentException("Usa un puerto entre 1024 y 65535, distinto de 5079.");
        return port;
    }
    static void RequireFree(int port)
    {
        var l=new TcpListener(IPAddress.Loopback,port);
        try { l.ExclusiveAddressUse=true; l.Start(); } 
        catch(SocketException) { throw new IOException($"El puerto local {port} está ocupado. No se detuvo ningún proceso."); }
        finally { l.Stop(); }
    }
    static string Digest(string file){
        using var stream=File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    static int Install(string root,string data,Dictionary<string,string> options,bool quiet)
    {
        if(Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE")!="AMD64" && !string.Equals(
            System.Runtime.InteropServices.RuntimeInformation.OSArchitecture.ToString(),"X64",StringComparison.Ordinal))
            throw new PlatformNotSupportedException("Este instalador es para Windows x64.");
        if(root.Equals(data,StringComparison.OrdinalIgnoreCase)||Inside(root,data)||Inside(data,root))
            throw new IOException("La aplicación y los datos deben quedar en carpetas separadas.");
        if(Directory.Exists(root)||File.Exists(root))
            throw new IOException("La carpeta de instalación ya existe. No se sobrescribió. Desinstala la versión anterior o elige otra carpeta.");
        var existingOwnedData=File.Exists(Path.Combine(data,DataMarker));
        if(Directory.Exists(data))
        {
            var owner=Path.Combine(data,DataMarker);
            if(!File.Exists(owner)&&Directory.EnumerateFileSystemEntries(data).Any())
                throw new IOException("La carpeta de datos elegida no pertenece al instalador y no está vacía.");
            if(File.Exists(owner)&&!File.ReadAllText(owner).Equals(root,StringComparison.OrdinalIgnoreCase))
                throw new IOException("Esta carpeta de datos pertenece a otra ubicación de instalación.");
        }
        var isDefault=root.Equals(DefaultInstall,StringComparison.OrdinalIgnoreCase)&&data.Equals(DefaultData,StringComparison.OrdinalIgnoreCase);
        var shortcuts=isDefault&&!options.ContainsKey("no-shortcuts");
        if(shortcuts&&ShortcutPaths().Any(File.Exists))
            throw new IOException("Ya existe un acceso directo llamado RAG OpenEdge. No se cambió.");
        var port=Port(options);
        RequireFree(port);
        if(existingOwnedData) LocalAccessPolicy.Prepare(data, true); // Fail before changing an older unsecured installation.
        var archive=Path.Combine(AppContext.BaseDirectory,"RAG-payload.zip");
        var hash=Path.Combine(AppContext.BaseDirectory,"RAG-payload.sha256");
        if(!File.Exists(archive)||!File.Exists(hash)||!Digest(archive).Equals(File.ReadAllText(hash).Trim(),StringComparison.OrdinalIgnoreCase))
            throw new IOException("No se pudo validar RAG-payload.zip. Extrae todos los archivos del instalador juntos.");
        if(!quiet&&MessageBox.Show($"Instalar RAG OpenEdge para tu usuario en:\n{root}\n\nDatos en:\n{data}\n\nPuerto local: {port}. No se abre a la red.","Instalar RAG OpenEdge",MessageBoxButtons.OKCancel,MessageBoxIcon.Information)!=DialogResult.OK)
            return 2;
        var parent=Path.GetDirectoryName(root)!;
        Directory.CreateDirectory(parent);
        var staged=Path.Combine(parent,".rag-setup-"+Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(staged);
            ZipFile.ExtractToDirectory(archive,staged);
            var manifest=JsonSerializer.Deserialize<Manifest>(File.ReadAllText(Path.Combine(staged,"payload.json"))) ??
                          throw new IOException("Falta manifiesto.");
            if(manifest.Revision!=Revision) throw new IOException("La revisión del paquete no coincide.");
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var item in manifest.Files)
            {
                var dest=Path.GetFullPath(Path.Combine(staged,item.Path));
                if(!Inside(dest,staged)||!seen.Add(dest)||new FileInfo(dest).Length!=item.Bytes||
                   !Digest(dest).Equals(item.Sha256,StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Falló la integridad del contenido.");
            }
            if(Directory.EnumerateFiles(staged,"*",SearchOption.AllDirectories).Count()!=seen.Count+1)
                throw new IOException("El paquete tiene contenido fuera de su inventario.");
            File.Copy(Exe,Path.Combine(staged,"RAG OpenEdge.exe"));
            Directory.CreateDirectory(data);
            File.WriteAllText(Path.Combine(data,DataMarker),root);
            Directory.CreateDirectory(Path.Combine(data,"estado"));
            Directory.CreateDirectory(Path.Combine(data,"documentos"));
            Directory.CreateDirectory(Path.Combine(data,"config"));
            LocalAccessPolicy.Prepare(data, existingOwnedData);
            File.WriteAllText(Path.Combine(staged,InstallMarker),JsonSerializer.Serialize(new Installed("RAG OpenEdge",Revision,data,port,shortcuts),Json));
            NoLinks(root);
            Directory.Move(staged,root);
        }
        finally { if(Directory.Exists(staged)) DeleteOwned(staged,parent,".rag-setup-"); }
        if(shortcuts)
        {
            MakeShortcuts(root);
            using var k=Registry.CurrentUser.CreateSubKey(RegistryKey);
            k.SetValue("DisplayName","RAG OpenEdge");
            k.SetValue("DisplayVersion",Revision[..7]);
            k.SetValue("InstallLocation",root);
            k.SetValue("UninstallString",$"\"{Path.Combine(root,"RAG OpenEdge.exe")}\" uninstall");
            k.SetValue("DisplayIcon",Path.Combine(root,"RAG OpenEdge.exe"));
            k.SetValue("NoModify",1,RegistryValueKind.DWord);
            k.SetValue("NoRepair",1,RegistryValueKind.DWord);
        }
        if(!quiet) MessageBox.Show("RAG OpenEdge quedó instalado. Ábrelo desde el menú Inicio. Empieza en Documentos: añade y publica; después usa Preguntar.","RAG OpenEdge");
        return 0;
    }

    static Installed ReadInstall(string root)
    {
        NoLinks(root);
        var m=JsonSerializer.Deserialize<Installed>(File.ReadAllText(Path.Combine(root,InstallMarker)));
        if(m is null || m.Product!="RAG OpenEdge" || m.Revision!=Revision || m.Port is <1024 or >65535 or 5079)
            throw new IOException("Esta carpeta no pertenece a esta instalación.");
        var data=SafeAbsolute(m.Data);
        if(data.Equals(root,StringComparison.OrdinalIgnoreCase)||Inside(data,root)||Inside(root,data)||!File.Exists(Path.Combine(data,DataMarker))||!File.ReadAllText(Path.Combine(data,DataMarker)).Equals(root,StringComparison.OrdinalIgnoreCase))
            throw new IOException("La ubicación de datos no coincide con la instalación.");
        return m;
    }

    static void MakeShortcuts(string root)
    {
        var t=Type.GetTypeFromProgID("WScript.Shell")??throw new PlatformNotSupportedException("Windows Shell no está disponible.");
        dynamic shell=Activator.CreateInstance(t)!;
        foreach(var link in ShortcutPaths())
        {
            Directory.CreateDirectory(Path.GetDirectoryName(link)!);
            if(File.Exists(link)) throw new IOException("Ya existe un acceso directo llamado RAG OpenEdge.");
            dynamic sc=shell.CreateShortcut(link);
            sc.TargetPath=Path.Combine(root,"RAG OpenEdge.exe");
            sc.Arguments="launch";
            sc.WorkingDirectory=root;
            sc.Description="Abrir RAG OpenEdge en el navegador";
            sc.IconLocation=Path.Combine(root,"RAG OpenEdge.exe")+",0";
            sc.Save();
        }
    }
    static IEnumerable<string> ShortcutPaths()
    {
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),"RAG OpenEdge.lnk");
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs),"RAG OpenEdge.lnk");
    }

    static int WithLock(string root,Func<int> task)
    {
        var key=Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(root.ToUpperInvariant())));
        using var mutex=new Mutex(false,@"Local\RagSetup-"+key);
        bool taken; try{taken=mutex.WaitOne(TimeSpan.FromSeconds(15));}catch(AbandonedMutexException){taken=true;}
        if(!taken) throw new IOException("Otra operación está usando la instalación.");
        try{return task();}finally{mutex.ReleaseMutex();}
    }
    static OwnedRun? ReadRun(Installed m)
    {
        var file=Path.Combine(m.Data,"running.json");
        return File.Exists(file)?JsonSerializer.Deserialize<OwnedRun>(File.ReadAllText(file)):null;
    }
    static Process? MatchProcess(int pid,long start,string path)
    {
        Process? p=null;
        try{
            p=Process.GetProcessById(pid);
            if(p.StartTime.ToUniversalTime().Ticks==start&&!p.HasExited&&
              string.Equals(p.MainModule?.FileName,path,StringComparison.OrdinalIgnoreCase)) return p;
        }catch(ArgumentException){}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}
        p?.Dispose();return null;
    }
    static Process? ReadProcess(string root,Installed m)
    {
        var run=ReadRun(m);
        var path=Path.Combine(root,"app","Rag.Web.exe");
        return run is not null&&run.Exe.Equals(path,StringComparison.OrdinalIgnoreCase)?
            MatchProcess(run.Pid,run.StartTicks,path):null;
    }
    static Process? ReadAdapter(string root,Installed m)
    {
        var run=ReadRun(m);
        return run?.EmbeddingPid is int pid&&run.EmbeddingStartTicks is long start?
            MatchProcess(pid,start,Path.Combine(root,"python","python.exe")):null;
    }
    static void StopOwned(Process? p)
    {
        if(p is not null&&!p.HasExited){p.Kill(false);if(!p.WaitForExit(10000))throw new IOException("No se confirmó el cierre del proceso propio.");}
    }
    static void Stop(string root,Installed m)
    {
        using var p=ReadProcess(root,m);
        using var adapter=ReadAdapter(root,m);
        StopOwned(p);StopOwned(adapter);
        var run=ReadRun(m);
        var marker=Path.Combine(m.Data,"running.json");
        if(File.Exists(marker)) File.Delete(marker);
        if(Guid.TryParseExact(run?.SessionId,"N",out var id)){
            var profile=Path.Combine(m.Data,"config","offline-"+id.ToString("N")+".json");
            if(File.Exists(profile)) File.Delete(profile);
        }
    }

    static HttpClient Http() => new(new HttpClientHandler { UseProxy=false, AllowAutoRedirect=false, UseDefaultCredentials=true }) { Timeout=TimeSpan.FromSeconds(2) };
    static bool Healthy(int port)
    {
        try{
            using var http=Http();
            var body=http.GetStringAsync(LocalBrowserOrigin(port)+"/release-info.json").GetAwaiter().GetResult();
            using var parsed=JsonDocument.Parse(body);
            return parsed.RootElement.GetProperty("commit").GetString()==Revision;
        }catch{return false;}
    }
    static string LocalBrowserOrigin(int port) => $"http://localhost:{port}";
    static void OpenBrowser(int port) => Process.Start(new ProcessStartInfo(LocalBrowserOrigin(port)+"/"){UseShellExecute=true})?.Dispose();

    static int Launch(string root,bool noBrowser,bool quiet)
    {
        var m=ReadInstall(root);
        bool started=false;
        var result=WithLock(root,()=>{
            using var running=ReadProcess(root,m);
            if(running is not null){
                if(!Healthy(m.Port))throw new IOException("El proceso registrado no responde.");
                using var existingAdapter=ReadAdapter(root,m);
                if(ReadRun(m)?.EmbeddingPid is not null&&existingAdapter is null)
                    throw new IOException("El adaptador registrado no responde. Detén el servidor y vuelve a abrir.");
                return 0;
            }
            if(ReadRun(m) is not null)Stop(root,m);
            RequireFree(m.Port);
            var app=Path.Combine(root,"app");
            var info=new ProcessStartInfo(Path.Combine(app,"Rag.Web.exe")){WorkingDirectory=app,UseShellExecute=false,CreateNoWindow=true};
            foreach(var prefix in new[]{"ASPNETCORE_","DOTNET_","PYTHON","Kestrel__","Hosting__","URLS"})
                foreach(var key in info.Environment.Keys.Where(k=>k.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)).ToArray())
                    info.Environment.Remove(key);
            info.Environment["DOTNET_MULTILEVEL_LOOKUP"]="0";
            info.Environment["PATH"]=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"System32")+";"+Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            var a=info.ArgumentList;
            foreach(var token in new[]{"--state",Path.Combine(m.Data,"estado"),"--source",Path.Combine(m.Data,"documentos"),
               "--library","rag-local","--manage-library","true","--port",m.Port.ToString(System.Globalization.CultureInfo.InvariantCulture),
               "--python",Path.Combine(root,"python","python.exe"),"--worker",Path.Combine(root,"worker","extract.py")}) a.Add(token);
            var dir=Path.Combine(m.Data,"config");
            var policy=Path.Combine(dir,"access-policy.json");
            NoLinks(policy);
            if(!File.Exists(policy)) throw new IOException("Falta config/access-policy.json. No se inicia una Web sin identidad Windows.");
            a.Add("--identity");a.Add("windows");a.Add("--access-policy");a.Add(policy);
            var embeddings=Path.Combine(dir,"embeddings.json");
            var generation=Path.Combine(dir,"generacion.json");
            Process? adapter=null,p=null;
            string? sessionId=null,readyFile=null,temporaryProfile=null;
            int? sidePort=null;
            try{
                info.Environment.Remove("RAG_INFERENCE_ALLOW_REMOTE");
                if(!File.Exists(embeddings))
                {
                    sessionId=Guid.NewGuid().ToString("N");
                    readyFile=Path.Combine(dir,"offline-"+sessionId+".port");
                    temporaryProfile=Path.Combine(dir,"offline-"+sessionId+".json");
                    var token=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                    var helper=new ProcessStartInfo(Path.Combine(root,"python","python.exe")){
                        WorkingDirectory=app,UseShellExecute=false,CreateNoWindow=true};
                    helper.Environment.Clear();
                    foreach(var pair in info.Environment) if(pair.Value is not null)helper.Environment[pair.Key]=pair.Value;
                    helper.Environment[OfflineTokenVariable]=token;
                    foreach(var x in new[]{"-B",Path.Combine(root,"worker","offline_embeddings.py"),"--ready",readyFile})helper.ArgumentList.Add(x);
                    adapter=Process.Start(helper)??throw new IOException("No arrancó el adaptador local.");
                    for(int i=0; i<80&&!adapter.HasExited;i++)
                    {
                        if(File.Exists(readyFile)&&int.TryParse(File.ReadAllText(readyFile),out var n)&&n is >=1024 and <=65535)
                        {sidePort=n;break;}
                        Thread.Sleep(100);
                    }
                    if(sidePort is null)throw new IOException("El adaptador local no llegó a responder.");
                    File.WriteAllText(temporaryProfile,JsonSerializer.Serialize(new{
                        provider="openai-compatible",endpoint="http://127.0.0.1:"+sidePort,model=OfflineModel,
                        modelRevision="offline-signed-term-hashing-sha256-256-v1",dimensions=256,batchSize=8,
                        timeoutSeconds=30,apiKeyVariable=OfflineTokenVariable,remote=false,verifyModel=true},Json));
                    embeddings=temporaryProfile;
                    info.Environment[OfflineTokenVariable]=token;
                }
                a.Add("--provider");a.Add(embeddings);
                if(File.Exists(generation)){a.Add("--generator");a.Add(generation);}
                  var openEdge = Path.Combine(dir,"openedge-odbc-host.json");
                  if(File.Exists(openEdge)){a.Add("--openedge-odbc-host");a.Add(openEdge);}
                p=Process.Start(info)??throw new IOException("No arrancó el servidor.");
                File.WriteAllText(Path.Combine(m.Data,"running.json"),JsonSerializer.Serialize(new OwnedRun(
                    p.Id,p.StartTime.ToUniversalTime().Ticks,info.FileName,adapter?.Id,
                    adapter?.StartTime.ToUniversalTime().Ticks,sidePort,sessionId),Json));
                for(var i=0;i<60&&!p.HasExited;i++)
                {
                    if(Healthy(m.Port)){started=true;return 0;}
                    Thread.Sleep(150);
                }
                throw new IOException("El servidor no llegó a responder. No se inició otro proceso.");
            }
            catch {
                StopOwned(p);StopOwned(adapter);
                var marker=Path.Combine(m.Data,"running.json");
                if(File.Exists(marker))File.Delete(marker);
                if(temporaryProfile is not null&&File.Exists(temporaryProfile))File.Delete(temporaryProfile);
                throw;
            }
            finally {
                p?.Dispose();adapter?.Dispose();
                if(readyFile is not null&&File.Exists(readyFile))File.Delete(readyFile);
            }

        });
        if(!noBrowser)OpenBrowser(m.Port);
        if(started&&!quiet)
        {
            using var trayIcon=Icon.ExtractAssociatedIcon(Exe);
            using var tray=new NotifyIcon{Icon=trayIcon??SystemIcons.Application,Text="RAG OpenEdge (local)",Visible=true};
            using var controls=new ContextMenuStrip();
            controls.Items.Add("Abrir RAG",null,(_,_)=>OpenBrowser(m.Port));
            controls.Items.Add("Detener servidor",null,(_,_)=>{
                try{WithLock(root,()=>{Stop(root,m);return 0;});Application.ExitThread();}
                catch(Exception e){MessageBox.Show(e.Message,"RAG OpenEdge");}
            });
            tray.ContextMenuStrip=controls;
            tray.DoubleClick+=(_,_)=>OpenBrowser(m.Port);
            using var watchdog=new System.Windows.Forms.Timer { Interval=2500 };
            watchdog.Tick+=(_,_)=>{using var p=ReadProcess(root,m);if(p is null)Application.ExitThread();};
            watchdog.Start();
            Application.Run();
        }
        return result;
    }

    static int Uninstall(string root,bool quiet)
    {
        var m=ReadInstall(root);
        if(!quiet && MessageBox.Show("Desinstalar RAG OpenEdge. Tus documentos e índices se conservarán.","RAG OpenEdge",MessageBoxButtons.OKCancel)!=DialogResult.OK)
            return 2;
        if(Inside(Exe,root))
        {
            var dir=Path.Combine(Path.GetTempPath(),"rag-remove-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var copy=Path.Combine(dir,"remove.exe");
            File.Copy(Exe,copy);
            var info=new ProcessStartInfo(copy){UseShellExecute=false,CreateNoWindow=true};
            foreach(var x in new[]{"remove-worker","--root",root,"--parent",Environment.ProcessId.ToString()}) info.ArgumentList.Add(x);
            Process.Start(info)?.Dispose();
            return 0;
        }
        return Remove(root,m);
    }
    static int UninstallWorker(string root,Dictionary<string,string> options)
    {
        if(options.TryGetValue("parent",out var pid)&&int.TryParse(pid,out var n))
        {
            try { using var p=Process.GetProcessById(n);p.WaitForExit(10000); } catch(ArgumentException) {}
        }
        return Remove(root,ReadInstall(root));
    }
    static int Remove(string root,Installed m)=>WithLock(root,()=>{
        Stop(root,m);
        if(m.Shortcuts)
        {
            var t=Type.GetTypeFromProgID("WScript.Shell");
            if(t is not null)
            {
                dynamic shell=Activator.CreateInstance(t)!;
                foreach(var link in ShortcutPaths()) if(File.Exists(link))
                {
                    dynamic sc=shell.CreateShortcut(link); string target=sc.TargetPath;
                    if(target.Equals(Path.Combine(root,"RAG OpenEdge.exe"),StringComparison.OrdinalIgnoreCase)) File.Delete(link);
                }
            }
            using var k=Registry.CurrentUser.OpenSubKey(RegistryKey);
            if((k?.GetValue("InstallLocation") as string)?.Equals(root,StringComparison.OrdinalIgnoreCase)==true)
                Registry.CurrentUser.DeleteSubKey(RegistryKey,false);
        }
        NoLinks(root);
        var parent=Path.GetDirectoryName(root)!;
        var quarantine=Path.Combine(parent,".rag-uninstall-"+Guid.NewGuid().ToString("N"));
        // Refuse an unexpected link anywhere under the installed directory before moving it.
        AssertTreeNoLinks(root);
        for(int i=0;;i++){
            try {Directory.Move(root,quarantine);break;}
            catch(IOException) when(i<19) {Thread.Sleep(200);}
        }
        DeleteOwned(quarantine,parent,".rag-uninstall-"); return 0;
    });
    static void AssertTreeNoLinks(string root)
    {
        foreach(var path in Directory.EnumerateFileSystemEntries(root)){
            var attr=File.GetAttributes(path);
            if((attr&FileAttributes.ReparsePoint)!=0)throw new IOException("El árbol de la aplicación contiene un enlace; no se eliminó.");
            if((attr&FileAttributes.Directory)!=0)AssertTreeNoLinks(path);
        }
    }
    static void DeleteOwned(string path,string parent,string prefix)
    {
        var full=SafeAbsolute(path);
        if(!string.Equals(Path.GetDirectoryName(full),parent,StringComparison.OrdinalIgnoreCase)||
            !Path.GetFileName(full).StartsWith(prefix,StringComparison.Ordinal)) throw new IOException("Ruta temporal no reconocida.");
        AssertTreeNoLinks(full);Directory.Delete(full,true);
    }
}

