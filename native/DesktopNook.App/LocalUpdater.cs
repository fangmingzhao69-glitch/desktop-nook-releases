using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using DesktopNook.Core;

namespace DesktopNook.App;

internal sealed class UpdatePlan
{
    public string Target {get;set;}="";
    public string Candidate {get;set;}="";
    public string CandidateHash {get;set;}="";
    public string PreviousHash {get;set;}="";
    public string Version {get;set;}="";
    public string DataRoot {get;set;}="";
    public string? Sandbox {get;set;}
    public bool Installer {get;set;}
    public int ProcessId {get;set;}
    public string StateFingerprint {get;set;}="";
    public bool? CloseEndsProcess {get;set;}
    public SortedDictionary<string,string>? CandidateInventory {get;set;}
    public SortedDictionary<string,string>? HelperInventory {get;set;}
    public SortedDictionary<string,string>? MetadataInventory {get;set;}
    public SortedDictionary<string,string>? PreviousInventory {get;set;}
    public string? DownloadFolder {get;set;}
}
internal static class LocalUpdater
{
    private static readonly JsonSerializerOptions Json=new(){WriteIndented=true};
    internal static string Hash(string path){using var file=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(file));}
    internal static string Fingerprint(DesktopNook.Core.NookState state)=>Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(state))));
    internal static (Version Version,bool Installer) Inspect(string path)
    {
        var info=FileVersionInfo.GetVersionInfo(path);
        if(info.ProductName is not ("DesktopNook" or "桌面小筑" or "轻匣" or "一处" or "折页"))throw new IOException("请选择折页的新版本程序或安装包。");
        if(!Version.TryParse(info.FileVersion,out var version))throw new IOException("无法读取所选程序版本。");
        version=new Version(version.Major,version.Minor,Math.Max(0,version.Build),Math.Max(0,version.Revision));
        return(version,info.FileDescription?.Contains("安装程序")==true);
    }
    public static (string Helper,string Plan,string Version) Stage(string source,string target,string dataRoot,string? sandbox=null,int? processId=null,StartupOptions? options=null,DesktopNook.Core.NookState? state=null)
    {
        source=Path.GetFullPath(source);target=Path.GetFullPath(target);
        if(state is not null&&Fingerprint(JsonSerializer.Deserialize<DesktopNook.Core.NookState>(File.ReadAllText(Path.Combine(dataRoot,"state.json")))!)!=Fingerprint(state))
            throw new IOException("当前运行配置与保存的分类不一致，请重新打开折页核对后再更新；本次未替换程序。");
        if(source.Equals(target,StringComparison.OrdinalIgnoreCase))throw new IOException("请选择其他位置的新版本文件。");
        var candidate=Inspect(source);var current=Inspect(target);
        if(candidate.Version<current.Version)throw new IOException("所选版本较旧，请选择当前版本或更新版本。");
        if(candidate.Installer && (!Path.GetFileName(target).Equals("DesktopNook.exe",StringComparison.OrdinalIgnoreCase)||!File.Exists(Path.Combine(Path.GetDirectoryName(target)!,"卸载桌面小筑.exe"))))throw new IOException("当前是免安装版，请选择新版折页 EXE；安装版可选择安装包覆盖升级。");
        var dir=Path.Combine(dataRoot,"updates",Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);
        var staged=Path.Combine(dir,candidate.Installer?"package.exe":"candidate.exe");var helper=Path.Combine(dir,"DesktopNook.Updater.exe");
        DesktopNook.Core.NookStore.CopyPreservingStreams(source,staged);DesktopNook.Core.NookStore.CopyPreservingStreams(Environment.ProcessPath!,helper);
        if(Hash(staged)!=Hash(source))throw new IOException("更新文件校验失败，当前程序未更改。");
        // Save metadata only; never duplicate or relocate managed user files/folders during updates.
        options?.PersistForUpdate();
        var metadata=Path.Combine(dir,"metadata-backup");Directory.CreateDirectory(metadata);
        foreach(var name in new[]{"state.json","state.json.bak","item-order.json","item-order.json.bak","migration.json","category-policy.json","category-policy.json.bak","preferences.json","preferences.json.bak","storage.json"}){var file=Path.Combine(dataRoot,name);if(File.Exists(file))File.Copy(file,Path.Combine(metadata,name),false);}
        foreach (string log in Directory.EnumerateFiles(dataRoot, "manifest-sync-*"))
        {
            if ((File.GetAttributes(log) & FileAttributes.ReparsePoint) == 0)
                File.Copy(log, Path.Combine(metadata, Path.GetFileName(log)), false);
        }
        var vault=Path.Combine(dataRoot,"vault");if(Directory.Exists(vault))foreach(var folder in Directory.EnumerateDirectories(vault)){if(Guid.TryParseExact(Path.GetFileName(folder),"N",out _)&&File.Exists(Path.Combine(folder,"entry.json"))){var dest=Path.Combine(metadata,"vault",Path.GetFileName(folder));Directory.CreateDirectory(dest);File.Copy(Path.Combine(folder,"entry.json"),Path.Combine(dest,"entry.json"),false);}}
        var notes=Path.Combine(dataRoot,"Notes");if(Directory.Exists(notes))DesktopNook.Core.VerifiedContent.Copy(notes,Path.Combine(metadata,"Notes"));
        foreach (var name in new[] { "settings.json", "settings.json.bak", "Engine/settings.json", "Engine/start.json", "Engine/system.json" })
        {
            var sourceFile = Path.Combine(dataRoot, "FloatingTaskbar", name);
            if (!File.Exists(sourceFile)) continue;
            var backupFile = Path.Combine(metadata, "FloatingTaskbar", name);
            Directory.CreateDirectory(Path.GetDirectoryName(backupFile)!);
            File.Copy(sourceFile, backupFile);
        }
        var appearance=new DesktopNook.Core.TaskbarAppearanceStore(dataRoot);
        if(File.Exists(appearance.SettingsPath))
        {
            var appearanceBackup=Path.Combine(metadata,"TaskbarAppearance");
            Directory.CreateDirectory(appearanceBackup);
            File.Copy(appearance.SettingsPath,Path.Combine(appearanceBackup,"settings.json"));
        }
        var plan=new UpdatePlan{Target=target,Candidate=staged,CandidateHash=Hash(staged),PreviousHash=Hash(target),Version=candidate.Version.ToString(),DataRoot=Path.GetFullPath(dataRoot),Sandbox=sandbox,Installer=candidate.Installer,ProcessId=processId??Environment.ProcessId};
        if(state is not null)plan.StateFingerprint=Fingerprint(state);
        plan.CloseEndsProcess=options?.CloseEndsProcess;
        plan.CandidateInventory = VerifiedContent.Snapshot(staged);
        plan.HelperInventory = VerifiedContent.Snapshot(helper);
        plan.MetadataInventory = VerifiedContent.Snapshot(metadata);
        plan.PreviousInventory = VerifiedContent.Snapshot(target);
        string? downloadFolder = Path.GetDirectoryName(source);
        string? downloadName = Path.GetFileName(downloadFolder);
        if (downloadName is not null && IsDownloadFolder(downloadName) &&
            SamePath(Path.GetDirectoryName(downloadFolder)!, Path.Combine(dataRoot, "updates")) &&
            Path.GetFileName(source).Equals("candidate.exe", StringComparison.OrdinalIgnoreCase) &&
            VerifiedContent.Equal(plan.CandidateInventory, VerifiedContent.Snapshot(source)))
            plan.DownloadFolder = downloadName;
        var planFile=Path.Combine(dir,"update.json");File.WriteAllText(planFile,JsonSerializer.Serialize(plan,Json));
        return(helper,planFile,plan.Version);
    }
    private static bool SamePath(string a, string b) =>
        Path.GetFullPath(a).Equals(Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    private static bool IsDownloadFolder(string name) =>
        name.StartsWith("download-", StringComparison.Ordinal) && Guid.TryParseExact(name["download-".Length..], "N", out _);

    private static bool IsRetentionFailure(Exception error) => error is
        IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException or NotSupportedException;

    private sealed record CompletedUpdate(string Directory, UpdatePlan Plan, string? Backup, DateTime Completed);

    internal static void PruneConfirmedBackups(string dataRoot, string target)
    {
        string updates = Path.Combine(dataRoot, "updates");
        string programDirectory = Path.GetDirectoryName(target)!;
        if (!Directory.Exists(updates) || (File.GetAttributes(updates) & FileAttributes.ReparsePoint) != 0) return;
        var finished = new List<CompletedUpdate>();
        foreach (string folder in Directory.EnumerateDirectories(updates))
        {
            if (!Guid.TryParseExact(Path.GetFileName(folder), "N", out _)) continue;
            try
            {
                if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) continue;
                string receipt = Path.Combine(folder, "update-result.json");
                if (!File.Exists(receipt)) continue;
                string planPath = Path.Combine(folder, "update.json");
                if ((File.GetAttributes(receipt) & FileAttributes.ReparsePoint) != 0 ||
                    (File.GetAttributes(planPath) & FileAttributes.ReparsePoint) != 0) continue;
                using var json = JsonDocument.Parse(File.ReadAllText(receipt));
                var result = json.RootElement;
                var plan = JsonSerializer.Deserialize<UpdatePlan>(File.ReadAllText(planPath));
                if (plan?.CandidateInventory is null || plan.HelperInventory is null || plan.MetadataInventory is null ||
                    !result.TryGetProperty("success", out var success) || success.ValueKind != JsonValueKind.True ||
                    !result.TryGetProperty("target", out var savedTarget) || savedTarget.GetString() is not { } receiptTarget ||
                    !SamePath(receiptTarget, target) || !SamePath(plan.Target, target) || !SamePath(plan.DataRoot, dataRoot) ||
                    !result.TryGetProperty("version", out var version) || version.GetString() != plan.Version ||
                    !result.TryGetProperty("previousHash", out var hash) || hash.GetString() != plan.PreviousHash ||
                    !SamePath(plan.Candidate, Path.Combine(folder, plan.Installer ? "package.exe" : "candidate.exe")))
                    continue;

                string? backup = null;
                if (plan.PreviousInventory is not null && result.TryGetProperty("backup", out var file) && file.GetString() is { Length: > 0 } path)
                {
                    string name = Path.GetFileName(path);
                    const string prefix = ".DesktopNook-previous-";
                    if (SamePath(Path.GetDirectoryName(path)!, programDirectory) &&
                        name.StartsWith(prefix, StringComparison.Ordinal) && name.EndsWith(".exe", StringComparison.Ordinal) &&
                        Guid.TryParseExact(name[prefix.Length..^4], "N", out _) && File.Exists(path) &&
                        VerifiedContent.Equal(plan.PreviousInventory, VerifiedContent.Snapshot(path)))
                        backup = path;
                }
                finished.Add(new(folder, plan, backup, File.GetLastWriteTimeUtc(receipt)));
            }
            catch (Exception error) when (IsRetentionFailure(error)) { }
        }

        var kept = finished.OrderByDescending(entry => entry.Completed).ThenByDescending(entry => entry.Directory, StringComparer.Ordinal).ToArray();
        var keepMetadata = kept.Where(entry => Directory.Exists(Path.Combine(entry.Directory, "metadata-backup"))).Take(2).ToHashSet();
        foreach (var entry in kept.Where(HasValidRollback).Take(2)) keepMetadata.Add(entry);
        foreach (var entry in kept)
        {
            var plan = entry.Plan;
            TryRemoveCopy(plan.Candidate, plan.CandidateInventory);
            TryRemoveCopy(Path.Combine(entry.Directory, "DesktopNook.Updater.exe"), plan.HelperInventory);
            if (plan.DownloadFolder is { } download && IsDownloadFolder(download))
                TryRemoveCopy(Path.Combine(updates, download, "candidate.exe"), plan.CandidateInventory);
            if (keepMetadata.Contains(entry)) continue;
            if (entry.Backup is not null && !TryRemoveCopy(entry.Backup, plan.PreviousInventory)) continue;
            TryRemoveCopy(Path.Combine(entry.Directory, "metadata-backup"), plan.MetadataInventory);
        }

        static bool HasValidRollback(CompletedUpdate entry)
        {
            if (entry.Backup is null) return false;
            try
            {
                string metadata = Path.Combine(entry.Directory, "metadata-backup");
                return Directory.Exists(metadata) && VerifiedContent.Equal(entry.Plan.MetadataInventory!, VerifiedContent.Snapshot(metadata));
            }
            catch (Exception error) when (IsRetentionFailure(error)) { return false; }
        }

        static bool TryRemoveCopy(string path, IReadOnlyDictionary<string, string>? recorded)
        {
            if (SamePath(path, Environment.ProcessPath!) || recorded is null) return false;
            try { VerifiedContent.RemoveVerifiedUpdateCopy(path, recorded); return true; }
            catch (FileNotFoundException) { return true; }
            catch (DirectoryNotFoundException) { return true; }
            catch (Exception error) when (IsRetentionFailure(error)) { return false; }
        }
    }

    private static bool TryRestoreOldProgram(UpdatePlan plan, string backup, string directory, out string? rejected)
    {
        rejected = null;
        if (plan.Installer || !File.Exists(backup) || plan.MetadataInventory is null) return false;
        string proposed = plan.Target + ".rollback-" + Guid.NewGuid().ToString("N");
        try
        {
            if (Hash(plan.Target) != plan.CandidateHash || Hash(backup) != plan.PreviousHash ||
                !VerifiedContent.Equal(plan.MetadataInventory, VerifiedContent.Snapshot(Path.Combine(directory, "metadata-backup"))))
                return false;

            // A child that already changed data might now require a newer format.
            foreach (var entry in plan.MetadataInventory)
            {
                if (entry.Value.StartsWith("directory:", StringComparison.Ordinal)) continue;
                string live = Path.Combine(plan.DataRoot, entry.Key.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(live) || VerifiedContent.Snapshot(live)[""] != entry.Value) return false;
            }

            foreach (string primary in new[] { "state.json", "item-order.json", "category-policy.json",
                "preferences.json", "storage.json", "Notes/notes.json", "TaskbarAppearance/settings.json" })
            {
                if (!plan.MetadataInventory.ContainsKey(primary) &&
                    File.Exists(Path.Combine(plan.DataRoot, primary.Replace('/', Path.DirectorySeparatorChar))))
                    return false;
            }

            NookStore.CopyPreservingStreams(backup, proposed);
            if (Hash(proposed) != plan.PreviousHash) return false;
            string displaced = plan.Target + ".failed-" + Guid.NewGuid().ToString("N");
            File.Move(plan.Target, displaced);
            try { File.Move(proposed, plan.Target); }
            catch
            {
                if (!File.Exists(plan.Target)) File.Move(displaced, plan.Target);
                throw;
            }
            rejected = displaced;
            return true;
        }
        catch (Exception error) when (IsRetentionFailure(error)) { return false; }
        finally
        {
            try { if (File.Exists(proposed)) File.Delete(proposed); }
            catch (Exception error) when (IsRetentionFailure(error)) { }
        }
    }

    public static int Apply(string planPath)
    {
        var log=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(planPath))!,"update-result.json");var backup="";var replaced=false;UpdatePlan? plan=null;
        try
        {
            plan=JsonSerializer.Deserialize<UpdatePlan>(File.ReadAllText(planPath))??throw new IOException("更新计划无效。");
            var directory=Path.GetDirectoryName(Path.GetFullPath(planPath))!;
            if(!Path.GetDirectoryName(Path.GetFullPath(plan.Candidate))!.Equals(directory,StringComparison.OrdinalIgnoreCase)||Hash(plan.Candidate)!=plan.CandidateHash)throw new IOException("更新文件不完整，当前程序保留。");
            var candidate=Inspect(plan.Candidate);var current=Inspect(plan.Target);
            if(candidate.Version<current.Version||candidate.Installer!=plan.Installer||Hash(plan.Target)!=plan.PreviousHash)throw new IOException("当前程序或更新文件已发生变化，请重新选择更新。");
            if(plan.ProcessId>0){try{using var process=Process.GetProcessById(plan.ProcessId);if(!string.Equals(process.MainModule?.FileName,plan.Target,StringComparison.OrdinalIgnoreCase))throw new IOException("待退出程序身份不一致。");if(!process.WaitForExit(30000))throw new IOException("旧程序仍在运行，尚未更新。");}catch(ArgumentException){}}
            if(plan.Installer)
            {
                var info=new ProcessStartInfo(plan.Candidate){UseShellExecute=false,CreateNoWindow=true};info.ArgumentList.Add("/S");info.ArgumentList.Add("/D="+Path.GetDirectoryName(plan.Target));using var installer=Process.Start(info)??throw new IOException("未能启动更新包。");installer.WaitForExit();if(installer.ExitCode!=0)throw new IOException("更新包未完成，退出码 "+installer.ExitCode);
                if(Inspect(plan.Target).Version<candidate.Version)throw new IOException("安装包未更新到目标版本。");
            }
            else
            {
                // Rename first: handles Explorer mapping an old icon resource without overwriting it.
                backup=Path.Combine(Path.GetDirectoryName(plan.Target)!,".DesktopNook-previous-"+Guid.NewGuid().ToString("N")+".exe");
                File.Move(plan.Target,backup,false);
                try{DesktopNook.Core.NookStore.CopyPreservingStreams(plan.Candidate,plan.Target);if(Hash(plan.Target)!=plan.CandidateHash)throw new IOException("新版程序校验失败。");replaced=true;}
                catch{if(File.Exists(plan.Target))File.Move(plan.Target,plan.Target+".failed-"+Guid.NewGuid().ToString("N"));File.Move(backup,plan.Target);backup="";throw;}
            }
            var start=new ProcessStartInfo(plan.Target){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(plan.Target)!};
            if(plan.Sandbox is not null){start.ArgumentList.Add("--sandbox");start.ArgumentList.Add(plan.Sandbox);start.ArgumentList.Add("--data-root");start.ArgumentList.Add(plan.DataRoot);}
            else{start.ArgumentList.Add("--data-root");start.ArgumentList.Add(plan.DataRoot);}
            start.ArgumentList.Add("--resume-update");start.ArgumentList.Add(Path.GetFullPath(planPath));
            start.ArgumentList.Add("--update-ready");var ready=Path.Combine(directory,"ready.json");start.ArgumentList.Add(ready);
            using var updated=Process.Start(start)??throw new IOException("新版程序未能启动，备份已保留。");
            var confirmed=false;for(var i=0;i<100;i++){if(File.Exists(ready))
            {
                try
                {
                    using var actual=JsonDocument.Parse(File.ReadAllText(ready));var value=actual.RootElement;
                    confirmed=value.GetProperty("version").GetString()==plan.Version&&value.GetProperty("pid").GetInt32()==updated.Id
                        &&(string.IsNullOrEmpty(plan.StateFingerprint)||(value.TryGetProperty("stateFingerprint",out var fingerprint)&&fingerprint.GetString()==plan.StateFingerprint))
                        &&(plan.CloseEndsProcess is null||(value.TryGetProperty("closeEndsProcess",out var closing)&&closing.GetBoolean()==plan.CloseEndsProcess));
                    break;
                }
                catch(IOException) { /* Scanner/EFS locks are transient; keep waiting. */ }
                catch(UnauthorizedAccessException) { }
                catch(JsonException) { /* A legacy writer may still be publishing. */ }
            }if(updated.HasExited)break;Thread.Sleep(100);}
            string? failedBinary = null;
            bool rolledBack = !confirmed && replaced && updated.HasExited &&
                TryRestoreOldProgram(plan, backup, directory, out failedBinary);
            File.WriteAllText(log, JsonSerializer.Serialize(new
            {
                success = confirmed, version = plan.Version, replaced = replaced && !rolledBack, backup, processId = updated.Id,
                target = plan.Target, previousHash = plan.PreviousHash, rolledBack, failedBinary,
                reason = confirmed ? "" : rolledBack ? "新版未通过启动验证，已恢复旧程序" : "新版未确认就绪，旧程序备份保留"
            }, Json));
            if (confirmed && !plan.Installer)
            {
                try
                {
                    using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\DesktopNook", true);
                    if (string.Equals(key?.GetValue("InstallLocation") as string, Path.GetDirectoryName(plan.Target), StringComparison.OrdinalIgnoreCase))
                        key!.SetValue("DisplayVersion", plan.Version);
                }
                catch (Exception error) when (IsRetentionFailure(error) || error is System.Security.SecurityException) { }
            }
            if (confirmed)
            {
                // Cleanup is opportunistic. The successful update receipt stays authoritative.
                try { PruneConfirmedBackups(plan.DataRoot, plan.Target); }
                catch (Exception error) when (IsRetentionFailure(error)) { }
            }
            return confirmed?0:2;
        }
        catch(Exception ex)
        {
            File.WriteAllText(log,JsonSerializer.Serialize(new{success=false,error=ex.Message,backup,replaced},Json));
            System.Windows.MessageBox.Show("更新未完成：\n"+ex.Message+"\n\n收纳数据保留。","折页更新");return 1;
        }
    }
}
