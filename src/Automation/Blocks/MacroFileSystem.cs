using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace CustomTouchpad;

internal interface IMacroSystemEffects
{
    void Recycle(string path);
    Task<int> Power(string arguments, CancellationToken token);
    bool Logoff();
    void Open(string path, string executable);
}
internal sealed class MacroSystemEffects : IMacroSystemEffects
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileOp { public IntPtr Owner; public uint Function; [MarshalAs(UnmanagedType.LPWStr)] public string From; [MarshalAs(UnmanagedType.LPWStr)] public string? To; public ushort Flags; [MarshalAs(UnmanagedType.Bool)] public bool Aborted; public IntPtr Mappings; public string? Title; }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHFileOperation(ref FileOp op);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool ExitWindowsEx(uint flags, uint reason);
    public void Recycle(string path) {
        var op = new FileOp { Function = 3, From = path + '\0' + '\0', Flags = 0x40 | 0x10 | 0x4 | 0x400 };
        int result = SHFileOperation(ref op);
        if (result != 0 || op.Aborted) throw new IOException("Recycle Bin operation did not complete: " + result);
    }
    public async Task<int> Power(string arguments, CancellationToken token) {
        using var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), arguments) { UseShellExecute = false, CreateNoWindow = true }) ?? throw new IOException("Power command failed to start.");
        await process.WaitForExitAsync(token).ConfigureAwait(false); return process.ExitCode;
    }
    public bool Logoff() => ExitWindowsEx(0, 0);
    public void Open(string path, string executable) {
        var info = new ProcessStartInfo(executable.Length == 0 ? path : executable) { UseShellExecute = true };
        if (executable.Length > 0) info.ArgumentList.Add(path);
        Process.Start(info)?.Dispose();
    }
}
internal static class MacroFileSystem
{
    private static SystemCommandParam P(string name, string title, string kind = "text", bool required = false, string[]? choices = null, int min = 0, int max = 100) => new(name,title,kind,required,choices,min,max);
    private static SystemCommandInfo C(string id, string title, string description, params SystemCommandParam[] args) => new(id, "Files", title, description, args);
    internal static readonly SystemCommandInfo[] Commands = {
        new SystemCommandInfo("script.powershell","System & Power","Run PowerShell script","Runs PowerShell code and saves its output to a variable. Inside the script, use $name instead of {{name}}.",new[]{P("script","Script","script",true),P("timeoutSec","Timeout (s)","int",false,null,1,600),P("window","Window","choice",false,new[]{"gizli","görünür"})}),
        new SystemCommandInfo("power.shutdown","System & Power","Shut down / restart PC","Shuts down, restarts, or signs out of Windows (with an optional delay in minutes).",new[]{P("action","Action","choice",true,new[]{"kapat","yeniden başlat","oturumu kapat"}),P("delayMin","Delay (minutes)","int",false,null,0,1440)}),
        new SystemCommandInfo("power.cancelShutdown","System & Power","Cancel scheduled shutdown","Cancels a pending scheduled Windows shutdown or restart.",Array.Empty<SystemCommandParam>()),
        C("file.recycle","Move to Recycle Bin","Moves the selected file or folder to the Recycle Bin without permanently deleting it.",P("path","Path","path",true)),
        C("file.copy","Copy file or folder","Copies a file or folder to the target folder (not Ctrl+C) and stores the new path in a variable.",P("source","Source","path",true),P("targetFolder","Destination folder","folder",true),P("newName","New name"),P("ifExists","If destination exists","choice",false,new[]{"yeni ad ver","üzerine yaz","dur"})),
        C("file.move","Move file or folder","Moves a file or folder to the target folder and stores the new full path in a variable.",P("source","Source","path",true),P("targetFolder","Destination folder","folder",true),P("newName","New name"),P("ifExists","If destination exists","choice",false,new[]{"yeni ad ver","üzerine yaz","dur"})),
        C("file.rename","Rename file or folder","Renames a file or folder in place and stores the new full path in a variable.",P("path","Path","path",true),P("newName","New name","text",true)),
        C("file.newest","Find file","Filters files in a folder by pattern, name, and age, then stores the first matching full path in a variable.",
            P("folder","Folder","folder",true),
            P("pattern","Pattern (e.g. *.pdf;*.md)"),
            P("nameContains","Name contains (optional)"),
            P("sortBy","Selection rule","choice",false,new[]{"En yeni","En eski","En büyük","En küçük"}),
            P("maxAge","Max age (e.g. 30m, 2h, 5d)"),
            P("includeSubfolders","Include subfolders","choice",false,new[]{"hayır","evet"})),
        C("file.open","Open file or folder","Opens the file or folder with the default app (or a chosen .exe).",P("path","Path","path",true),P("with","App (optional)","exe"))
    };
    internal static bool Handles(string id) => Commands.Any(c=>c.Id==id);
    internal static string? Validation(SystemCommandCall call) {
        string A(string key) => call.Args.GetValueOrDefault(key,"");
        if(call.Id=="script.powershell" && A("script").Contains("{{",StringComparison.Ordinal)) return "Use $name variables in PowerShell instead of {{name}}.";
        if(call.Id=="power.shutdown" && A("action")=="oturumu kapat" && A("delayMin") is not ("" or "0")) return "Delayed sign-out is not supported.";
        if(call.Id=="file.rename" && !MacroValues.References(A("newName")).Any()) {try { Name(A("newName")); } catch(Exception ex) {return ex.Message;} }
        return null;
    }
    internal static double? ParseAgeMinutes(string raw) {
        string s=(raw??"").Trim();
        if(s.Length==0||s=="0")return null;
        var m=Regex.Match(s,@"^(\d+)\s*(gün|gun|g|d|saat|sa|s|h|dakika|dk|min|m)?$",RegexOptions.IgnoreCase);
        if(!m.Success)throw new InvalidDataException("Invalid age format (e.g. 30m, 2h, 5d).");
        if(!double.TryParse(m.Groups[1].Value,NumberStyles.Integer,CultureInfo.InvariantCulture,out double n)||n<=0)return null;
        string unit=m.Groups[2].Value.ToLower(CultureInfo.GetCultureInfo("tr-TR"));
        return unit switch {
            "gün" or "gun" or "g" or "d"=>n*1440,
            "saat" or "sa" or "s" or "h"=>n*60,
            _=>n
        };
    }
    internal static string PowerArguments(string action,int delay) => (action=="yeniden başlat"?"/r":"/s")+" /t "+checked(delay*60)+" /c \"CustomTouchpad macro\"";
    internal static string FullPath(string path) {
        if(!Path.IsPathFullyQualified(path)||path.IndexOfAny(new[]{'*','?','\0'})>=0) throw new InvalidDataException("A full path without wildcards is required.");
        string result=Path.GetFullPath(path);
        if(result.Length>Path.GetPathRoot(result)!.Length)result=result.TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar);
        if(result.IndexOf(':',2)>=0)throw new InvalidDataException("Alternate data streams are not allowed.");
        return result;
    }
    private static void AssertNotProtected(string full) {
        string driveRoot=Path.GetPathRoot(full)!;
        string trimmed=full.TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar);
        string[] protectedPaths={driveRoot, Environment.GetFolderPath(Environment.SpecialFolder.Windows),Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),AppContext.BaseDirectory,Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CustomTouchpad"),Environment.GetFolderPath(Environment.SpecialFolder.Startup)};
        foreach(string item in protectedPaths.Where(p=>p.Length>0)) {
            string root=Path.GetFullPath(item).TrimEnd('\\','/');
            if(trimmed.Equals(root,StringComparison.OrdinalIgnoreCase) || root.StartsWith(trimmed+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Protected path cannot be moved to the Recycle Bin.");
            if(item!=protectedPaths[0] && item!=protectedPaths[4] && trimmed.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Operations inside protected folders are not allowed.");
        }
    }
    internal static void ValidateReparseChain(string full, Func<string, bool> isReparse, Func<string, string?> resolveTarget) {
        for(string? at=full;at!=null;at=Path.GetDirectoryName(at)) {
            if(!isReparse(at)) continue;
            string? resolved=resolveTarget(at);
            // Cloud placeholders (OneDrive etc.) carry ReparsePoint with a null link target.
            if(resolved==null) continue;
            if(at.Equals(full,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Symbolic links or junctions cannot be moved to the Recycle Bin.");
            string targetFull=FullPath(resolved);
            AssertNotProtected(targetFull);
            string relative=Path.GetRelativePath(at,full);
            if(!string.IsNullOrEmpty(relative) && relative!=".") AssertNotProtected(FullPath(Path.Combine(targetFull,relative)));
        }
    }
    private static string? ResolveReparseTarget(string at) {
        try {
            if(File.Exists(at)) return File.ResolveLinkTarget(at,returnFinalTarget:true)?.FullName;
            if(Directory.Exists(at)) return Directory.ResolveLinkTarget(at,returnFinalTarget:true)?.FullName;
            return null;
        } catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) {
            throw new InvalidDataException("Could not verify link target; refusing to recycle.",ex);
        }
    }
    internal static void RecycleAllowed(string path) {
        string full=FullPath(path);
        AssertNotProtected(full);
        ValidateReparseChain(full, at=>(File.Exists(at)||Directory.Exists(at))&&(File.GetAttributes(at)&FileAttributes.ReparsePoint)!=0, ResolveReparseTarget);
    }
    internal static void WriteAllowed(string path) {
        string full=FullPath(path);
        AssertNotProtected(full);
        ValidateReparseChain(full, at=>(File.Exists(at)||Directory.Exists(at))&&(File.GetAttributes(at)&FileAttributes.ReparsePoint)!=0, ResolveReparseTarget);
    }
    internal static void Name(string name) {
        if(string.IsNullOrWhiteSpace(name)||name is "." or ".."||name.IndexOfAny(Path.GetInvalidFileNameChars())>=0||name.EndsWith('.')||name.EndsWith(' '))throw new InvalidDataException("New name cannot contain path separators or invalid characters.");
    }
    private static bool Exists(string path)=>File.Exists(path)||Directory.Exists(path);
    private static void Copy(string source,string destination) {
        if(File.Exists(source)){File.Copy(source,destination,false);return;}
        if((File.GetAttributes(source)&FileAttributes.ReparsePoint)!=0)throw new IOException("Cannot copy a linked folder.");
        Directory.CreateDirectory(destination);
        foreach(string entry in Directory.EnumerateFileSystemEntries(source))Copy(entry,Path.Combine(destination,Path.GetFileName(entry)));
    }
    internal static async Task<AutomationActionResult> Execute(AutomationStep step,SystemCommandCall c,MacroValues values,CancellationToken token,IMacroSystemEffects? effects=null) {
        effects ??=new MacroSystemEffects();
        if(SystemCommandRegistry.Validate(c) is {} error)throw new InvalidDataException(error);
        string A(string key,string fallback="")=>c.Args.GetValueOrDefault(key,fallback);
        string? output=null;bool changed=false;
        token.ThrowIfCancellationRequested();
        if (MacroLocalCommands.OutputPrefix(c.Id) != null && !MacroValues.ValidName(step.Output ?? "")) throw new InvalidDataException("Output variable name is missing or invalid.");
        try {
        switch(c.Id) {
            case "script.powershell": output=await MacroPowerShell.Run(A("script"),MacroPowerShell.FilterValuesForScript(values.Snapshot(),A("script")),int.TryParse(A("timeoutSec"),out int sec)?sec:30,A("window")=="görünür",token);changed=true;break;
            case "power.shutdown":
                int delay=int.TryParse(A("delayMin"),out int min)?min:0;
                changed=true;
                if(A("action")=="oturumu kapat"){if(!effects.Logoff())throw new IOException("Failed to sign out.");}
                else if(await effects.Power(PowerArguments(A("action"),delay),token)!=0)throw new IOException("Power command failed."); changed=true;break;
            case "power.cancelShutdown":
                int code=await effects.Power("/a",token);if(code!=0&&code!=1116)throw new IOException("Could not cancel shutdown: "+code);
                return new(AutomationStatus.Verified,code==1116?"No shutdown was scheduled.":"Scheduled shutdown cancelled.",code==0);
            case "file.recycle":
                string recycle=FullPath(A("path"));RecycleAllowed(recycle);if(!Exists(recycle))throw new FileNotFoundException("File not found.");changed=true;effects.Recycle(recycle);break;
            case "file.copy":case "file.move":case "file.rename":
                string source=FullPath(A(c.Id=="file.rename"?"path":"source"));if(!Exists(source))throw new FileNotFoundException("File not found.");
                string folder=c.Id=="file.rename"?Path.GetDirectoryName(source)!:FullPath(A("targetFolder"));if(!Directory.Exists(folder))throw new DirectoryNotFoundException("Destination folder not found.");
                string name=A("newName",Path.GetFileName(source));if(name.Length==0)name=Path.GetFileName(source);Name(name);
                string destination=Path.Combine(folder,name);if(source.Equals(destination,StringComparison.OrdinalIgnoreCase)||destination.StartsWith(source+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new IOException("Cannot copy or move a folder into itself.");
                if(c.Id!="file.copy")RecycleAllowed(source);
                if(Exists(destination)) {
                    string mode=A("ifExists","yeni ad ver");if(c.Id=="file.rename"||mode=="dur")throw new IOException("Destination already exists.");
                    if(mode=="üzerine yaz"){RecycleAllowed(destination);changed=true;effects.Recycle(destination);}
                    else {int n=2;string stem=Path.GetFileNameWithoutExtension(name),ext=Path.GetExtension(name);do{destination=Path.Combine(folder,stem+" ("+(n++)+")"+ext);}while(Exists(destination));}
                }
                WriteAllowed(destination);
                token.ThrowIfCancellationRequested();
                changed=true;
                if(c.Id=="file.copy")Copy(source,destination);else if(Directory.Exists(source))Directory.Move(source,destination);else File.Move(source,destination);
                output=destination;changed=true;break;
            case "file.newest":
                string dir=FullPath(A("folder"));
                string rawPattern=A("pattern","*");
                string[] patterns=rawPattern.Split(new[]{';',','},StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
                if(patterns.Length==0)patterns=new[]{"*"};
                foreach(string pat in patterns)if(pat.IndexOfAny(new[]{'\\','/',':'})>=0)throw new InvalidDataException("Pattern must contain only a file name.");
                bool recurse=string.Equals(A("includeSubfolders"),"evet",StringComparison.OrdinalIgnoreCase);
                var enumOpts=new EnumerationOptions{IgnoreInaccessible=true,RecurseSubdirectories=recurse,MatchCasing=MatchCasing.CaseInsensitive};
                var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var candidates=new List<FileInfo>();
                foreach(string pat in patterns)
                    foreach(string p in Directory.EnumerateFiles(dir,pat,enumOpts))
                        if(seen.Add(p))candidates.Add(new FileInfo(p));
                var files=candidates.Where(f=>f.Length>0&&!new[]{".crdownload",".part",".tmp"}.Contains(f.Extension,StringComparer.OrdinalIgnoreCase));
                string nameContains=A("nameContains").Trim();
                if(nameContains.Length>0) {
                    var compare=CultureInfo.GetCultureInfo("tr-TR").CompareInfo;
                    files=files.Where(f=>compare.IndexOf(f.Name,nameContains,CompareOptions.IgnoreCase)>=0);
                }
                string rawAge=A("maxAge").Trim();
                if(rawAge.Length==0)rawAge=A("maxAgeMin").Trim();
                double? ageMinutes=ParseAgeMinutes(rawAge);
                if(ageMinutes.HasValue)files=files.Where(f=>(DateTime.UtcNow-f.LastWriteTimeUtc).TotalMinutes<=ageMinutes.Value);
                string sortBy=A("sortBy","En yeni");
                var ordered=sortBy switch {
                    "En eski"=>files.OrderBy(f=>f.LastWriteTimeUtc),
                    "En büyük"=>files.OrderByDescending(f=>f.Length),
                    "En küçük"=>files.OrderBy(f=>f.Length),
                    _=>files.OrderByDescending(f=>f.LastWriteTimeUtc)
                };
                output=ordered.ThenBy(f=>f.FullName,StringComparer.Ordinal).FirstOrDefault()?.FullName??throw new FileNotFoundException("No file matched the filter.");break;
            case "file.open":
                string file=FullPath(A("path"));if(!Exists(file))throw new FileNotFoundException("File not found.");string exe=A("with");if(exe.Length>0&&(!Path.IsPathFullyQualified(exe)||!Path.GetExtension(exe).Equals(".exe",StringComparison.OrdinalIgnoreCase)))throw new InvalidDataException("App must be a full .exe path.");changed=true;effects.Open(file,exe);break;
            default:throw new InvalidDataException("Command is not supported.");
        }
        if(output!=null){if(string.IsNullOrEmpty(step.Output))throw new InvalidDataException("Missing output variable name.");values.Set(step.Output,output);}
        return new(AutomationStatus.Verified,"Done.",changed){Value=output};
        } catch(Exception ex) when (changed && ex is not WindowsOperationException) { throw new WindowsOperationException("Local action result is uncertain; not retried.",true,ex); }
    }
}

internal static class MacroPowerShell
{
    internal static IReadOnlyDictionary<string,string> FilterValuesForScript(IReadOnlyDictionary<string,string> values, string script) {
        if (Regex.IsMatch(script, @"(?:\$pano\b|\$N\[['""]pano['""]\]|\$env:N_pano\b|\bN_pano\b)", RegexOptions.IgnoreCase) || !values.ContainsKey("pano"))
            return values;
        var filtered = new Dictionary<string,string>(values.Count, StringComparer.Ordinal);
        foreach (var item in values)
            if (!string.Equals(item.Key, "pano", StringComparison.Ordinal))
                filtered[item.Key] = item.Value;
        return filtered;
    }
    internal static string Prelude(IReadOnlyDictionary<string,string> values) {
        var b=new StringBuilder("[Console]::OutputEncoding = [Text.Encoding]::UTF8\r\n$ErrorActionPreference = 'Stop'\r\n$ProgressPreference = 'SilentlyContinue'\r\n$N = @{}\r\n");
        foreach(string name in values.Keys) {
            string escaped=name.Replace("'","''");b.Append("$N['").Append(escaped).Append("'] = [Environment]::GetEnvironmentVariable('N_").Append(escaped).Append("')\r\n");
            // PowerShell automatic/reserved variables remain accessible through $N.
            if(Regex.IsMatch(name,@"^[\p{L}_][\p{L}\p{Nd}_]*$")&&!new[]{"N","env","PID","HOME","true","false","null","ErrorActionPreference","ProgressPreference"}.Contains(name,StringComparer.OrdinalIgnoreCase))b.Append('$').Append(name).Append(" = $N['").Append(escaped).Append("']\r\n");
        }
        return b.ToString();
    }
    internal static string ErrorText(string stderr) {
        string Decode(string text) => Regex.Replace(text, @"_x([0-9a-fA-F]{4})_", m => ((char)Convert.ToInt32(m.Groups[1].Value,16)).ToString());
        var errors = new List<string>();
        string plain = Regex.Replace(stderr, @"<Objs\b.*?</Objs>", m => {
            try {
                using var reader = System.Xml.XmlReader.Create(new StringReader(m.Value), new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Prohibit, XmlResolver = null });
                var doc = System.Xml.Linq.XDocument.Load(reader);
                errors.AddRange(doc.Descendants().Where(e => e.Name.LocalName == "S" && (string?)e.Attribute("S") == "Error").Select(e => Decode(e.Value)));
            } catch (System.Xml.XmlException) { errors.Add("Could not parse PowerShell error output."); }
            return "";
        }, RegexOptions.Singleline);
        plain = plain.Replace("#< CLIXML", "");
        errors.Add(Decode(plain));
        return errors.SelectMany(e => e.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries)).Select(e=>e.Trim()).FirstOrDefault(e=>e.Length>0) ?? "";
    }
    internal static async Task<string> Run(string script,IReadOnlyDictionary<string,string> values,int timeout,bool visible,CancellationToken token,string? workingDirectory=null) {
        if(script.Contains("{{",StringComparison.Ordinal))throw new InvalidDataException("Use $name variables in PowerShell instead of {{name}}.");
        if(timeout is <1 or >600)throw new InvalidDataException("Timeout must be 1–600 seconds.");
        token.ThrowIfCancellationRequested();
        string gateName="Local\\CustomTouchpadScript_"+Guid.NewGuid().ToString("N");
        using var gate=new EventWaitHandle(false,EventResetMode.ManualReset,gateName);
        string body="$gate = [Threading.EventWaitHandle]::OpenExisting('"+gateName+"'); if (-not $gate.WaitOne(30000)) { exit 124 }; $gate.Dispose();\r\n"+Prelude(values)+"try {\r\n"+script+"\r\n} catch { [Console]::Error.WriteLine($_.Exception.Message); exit 1 }";
        var info=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"WindowsPowerShell","v1.0","powershell.exe")){UseShellExecute=false,CreateNoWindow=!visible,WindowStyle=visible?ProcessWindowStyle.Normal:ProcessWindowStyle.Hidden,RedirectStandardOutput=true,RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8,WorkingDirectory=workingDirectory??Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)};
        foreach(string arg in new[]{"-NoLogo","-NoProfile","-NonInteractive","-EncodedCommand",Convert.ToBase64String(Encoding.Unicode.GetBytes(body))})info.ArgumentList.Add(arg);
        foreach(var item in values)info.Environment["N_"+item.Key]=item.Value;
        using var job=new MacroProcessJob();
        using var process=Process.Start(info)??throw new IOException("Could not start PowerShell.");
        var watch=Stopwatch.StartNew();bool cut=false;int code=-1;string output="";
        try {
            job.Assign(process); // Gate prevents user code and children before job membership.
            gate.Set();
            async Task<(string,bool)> Read(StreamReader reader,int limit) {
                var b=new StringBuilder();var buffer=new char[4096];int bytes=0;bool clipped=false;
                while(true){int read=await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false);if(read==0)break;string part=new(buffer,0,read);foreach(var rune in part.EnumerateRunes()){int size=rune.Utf8SequenceLength;if(bytes+size<=limit&&!clipped){b.Append(rune.ToString());bytes+=size;}else clipped=true;}}
                return(b.ToString(),clipped);
            }
            var stdout=Read(process.StandardOutput,65536);var stderr=Read(process.StandardError,65536);
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(TimeSpan.FromSeconds(timeout));
            try {await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);}
            catch(OperationCanceledException){job.Dispose();try{process.Kill(true);}catch(InvalidOperationException){}await process.WaitForExitAsync().ConfigureAwait(false);await Task.WhenAll(stdout,stderr).ConfigureAwait(false);token.ThrowIfCancellationRequested();throw new TimeoutException("PowerShell timed out; process tree terminated.");}
            code=process.ExitCode; job.Dispose(); // Also closes children that outlived the script.
            var result=await stdout.ConfigureAwait(false);output=result.Item1.TrimEnd();cut=result.Item2;string error=ErrorText((await stderr.ConfigureAwait(false)).Item1);
            if(code!=0||error.Length>0){string line=error.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()??("PowerShell exit code: "+code);throw new IOException(line[..Math.Min(200,line.Length)]);}
            return output;
        } finally {
            job.Dispose();try{if(!process.HasExited)process.Kill(true);}catch(InvalidOperationException){}
            MacroTrace.Info("step","script.powershell","PowerShell completed.",new{hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(script)))[..12],durationMs=watch.ElapsedMilliseconds,exitCode=code,outputLength=output.Length,kesildi=cut});
        }
    }
}
internal sealed class MacroProcessJob : IDisposable
{
    private readonly SafeFileHandle _handle;
    [StructLayout(LayoutKind.Sequential)] private struct Basic { public long PerProcess,PerJob; public uint Flags; public UIntPtr Min,Max; public uint Active; public UIntPtr Affinity; public uint Priority,Scheduling; }
    [StructLayout(LayoutKind.Sequential)] private struct Io { public ulong ReadOps,WriteOps,OtherOps,ReadBytes,WriteBytes,OtherBytes; }
    [StructLayout(LayoutKind.Sequential)] private struct Limits { public Basic Basic; public Io Io; public UIntPtr ProcessMemory,JobMemory,PeakProcess,PeakJob; }
    internal MacroProcessJob(){_handle=CreateJobObject(IntPtr.Zero,null);if(_handle.IsInvalid)throw new System.ComponentModel.Win32Exception();var limits=new Limits{Basic=new Basic{Flags=0x2000}};if(!SetInformationJobObject(_handle,9,ref limits,Marshal.SizeOf<Limits>())){_handle.Dispose();throw new System.ComponentModel.Win32Exception();}}
    internal void Assign(Process process){if(!AssignProcessToJobObject(_handle,process.Handle))throw new System.ComponentModel.Win32Exception();}
    public void Dispose()=>_handle.Dispose();
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] private static extern SafeFileHandle CreateJobObject(IntPtr attributes,string? name);
    [DllImport("kernel32.dll",SetLastError=true)] private static extern bool SetInformationJobObject(SafeFileHandle job,int type,ref Limits info,int size);
    [DllImport("kernel32.dll",SetLastError=true)] private static extern bool AssignProcessToJobObject(SafeFileHandle job,IntPtr process);
}
