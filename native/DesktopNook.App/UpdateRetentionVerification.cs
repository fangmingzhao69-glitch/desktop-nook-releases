using System.IO;
using System.Text.Json;
using DesktopNook.Core;

namespace DesktopNook.App;

internal static class UpdateRetentionVerification
{
    internal static int Run(string root)
    {
        var checks = new List<string>();
        string? failure = null;
        try
        {
            var install = Path.Combine(root, "install");
            var data = Path.Combine(install, "Data");
            var updates = Path.Combine(data, "updates");
            Directory.CreateDirectory(updates);
            var target = Path.Combine(install, "DesktopNook.exe");
            File.WriteAllText(target, "installed");
            string lastBackup = "", previousBackup = "", lastMetadata = "", previousMetadata = "";
            string firstBackup = "", firstMetadata = "";
            string unverified = Path.Combine(install, ".DesktopNook-previous-" + Guid.NewGuid().ToString("N") + ".exe");
            File.WriteAllText(unverified, "legacy");
            for (int index = 0; index < 10; index++)
            {
                string folder = Path.Combine(updates, Guid.NewGuid().ToString("N"));
                string metadata = Path.Combine(folder, "metadata-backup");
                string download = "download-" + Guid.NewGuid().ToString("N");
                Directory.CreateDirectory(metadata);
                Directory.CreateDirectory(Path.Combine(updates, download));
                string candidate = Path.Combine(folder, "candidate.exe");
                string helper = Path.Combine(folder, "DesktopNook.Updater.exe");
                string backup = Path.Combine(install, ".DesktopNook-previous-" + Guid.NewGuid().ToString("N") + ".exe");
                string downloaded = Path.Combine(updates, download, "candidate.exe");
                File.WriteAllText(candidate, "candidate " + index);
                File.WriteAllText(helper, "helper " + index);
                File.WriteAllText(backup, "backup " + index);
                File.Copy(candidate, downloaded);
                File.WriteAllText(Path.Combine(metadata, "state.json"), "metadata " + index);
                string version = $"0.21.{index}.0", hash = LocalUpdater.Hash(backup);
                var plan = new UpdatePlan
                {
                    Target = target, DataRoot = data, Candidate = candidate, Version = version, PreviousHash = hash,
                    CandidateInventory = VerifiedContent.Snapshot(candidate), HelperInventory = VerifiedContent.Snapshot(helper),
                    MetadataInventory = VerifiedContent.Snapshot(metadata), PreviousInventory = VerifiedContent.Snapshot(backup),
                    DownloadFolder = download
                };
                var receipt = Path.Combine(folder, "update-result.json");
                File.WriteAllText(Path.Combine(folder, "update.json"), JsonSerializer.Serialize(plan));
                File.WriteAllText(receipt, JsonSerializer.Serialize(new { success = true, target, version, previousHash = hash, backup }));
                File.SetLastWriteTimeUtc(receipt, DateTime.UnixEpoch.AddDays(index + 1));
                using (var held = File.Open(helper, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    LocalUpdater.PruneConfirmedBackups(data, target);
                    Check(File.Exists(helper) && !File.Exists(candidate) && !File.Exists(downloaded),
                        "已确认更新清理重复下载和候选，保留正在占用的助手");
                }
                LocalUpdater.PruneConfirmedBackups(data, target);
                Check(!File.Exists(helper), "占用解除后补做助手清理");
                if (index == 0) { firstBackup = backup; firstMetadata = metadata; }
                previousBackup = lastBackup; previousMetadata = lastMetadata;
                lastBackup = backup; lastMetadata = metadata;
            }
            Check(!File.Exists(firstBackup) && !Directory.Exists(firstMetadata), "旧的已验证程序和元数据副本会一起退出保留窗口");
            Check(File.Exists(lastBackup) && File.Exists(previousBackup) && Directory.Exists(lastMetadata) && Directory.Exists(previousMetadata),
                "最近两次可回滚程序及元数据保留");
            Check(Directory.GetFiles(install, ".DesktopNook-previous-*.exe").Length == 3 &&
                File.Exists(unverified) && File.ReadAllText(target) == "installed", "历史未知文件和当前程序留在原位置");
        }
        catch (Exception error) { failure = error.ToString(); }
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "update-retention-verification.json"),
            JsonSerializer.Serialize(new { success = failure is null, passed = checks.Count, failure, checks }));
        return failure is null ? 0 : 1;
        void Check(bool result, string label) { if (!result) throw new IOException(label); checks.Add(label); }
    }
}
