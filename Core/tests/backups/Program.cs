using System.Text.Json.Nodes;
using System.Diagnostics;
using RimworldLauncher.Core;

internal static class Program
{
    private static int passed;
    private static void Main()
    {
        var root = Path.Combine(AppContext.BaseDirectory, "fixtures", Guid.NewGuid().ToString("N"));
        var data = Path.Combine(root, "中文 user data");
        var storage = Path.Combine(root, "launcher-data");
        var config = Path.Combine(data, "Config", "ModsConfig.xml");
        var save = Path.Combine(data, "Saves", "殖民地.第二章.rws");
        var service = new LauncherService(storage, () => false);
        Write(config, Config("test.alpha"));
        var original = File.ReadAllBytes(config);
        var snap = service.CreateConfigSnapshot(data, "原版测试");
        Check(snap.Kind == "配置快照" && snap.PackageIds.SequenceEqual(["ludeon.rimworld", "test.alpha"]), "snapshot records exact mod order");
        Check(File.ReadAllBytes(config).SequenceEqual(original), "snapshot leaves original bytes untouched");
        Check(service.ListBackups(data).Single().ContentHash == snap.ContentHash, "durable manifest roundtrip");
        var good = service.CreateConfigSnapshot(data, "确认能玩", true);
        Check(good.IsKnownGood && good.Kind == "用户标记可用", "known-good snapshot is explicitly user-marked");
        Write(config, Config("test.beta"));
        var beforeRestore = File.ReadAllBytes(config);
        var recoveryPath = service.RestoreBackup(data, snap);
        Check(File.ReadAllBytes(config).SequenceEqual(original), "config restore restores byte-for-byte including unrelated XML");
        Check(File.ReadAllBytes(recoveryPath).SequenceEqual(beforeRestore), "restore preserves previous target as recovery backup");
        Check(service.ListBackups(data).Any(b => b.Kind == "恢复前配置"), "recovery is visible in center");

        var legacyFile = config + ".backup-20261026-123456-789-test";
        Write(legacyFile, Config("legacy.mod"));
        File.SetLastWriteTime(legacyFile, new DateTime(2001, 1, 1));
        var legacy = service.ListBackups(data).Single(b => b.Kind == "旧配置备份");
        Check(legacy.PackageIds.Last() == "legacy.mod", "legacy config backups discovered with mod list");
        Check(legacy.CreatedAt == new DateTime(2026, 10, 26, 12, 34, 56, 789) && legacy.SourceLastWriteTimeUtc == File.GetLastWriteTimeUtc(legacyFile), "legacy creation time comes from backup filename while source timestamp remains intact");
        service.RestoreBackup(data, legacy);
        Check(service.ReadActiveMods(data).Last() == "legacy.mod", "legacy restore works");
        Write(legacyFile, Config("changed.mod"));
        Reject(() => service.RestoreBackup(data, legacy), "stale legacy selection rejected");

        var forged = snap with { TargetPath = Path.Combine(root, "outside.xml") };
        Reject(() => service.RestoreBackup(data, forged), "forged outside target rejected");
        Reject(() => service.RestoreBackup(Path.Combine(root, "other-data"), snap), "cross-profile restore rejected");
        Reject(() => service.CreateSaveBackup(data, config), "config cannot be disguised as manual save");
        var outsideSave = Path.Combine(root, "outside.rws"); Write(outsideSave, "outside");
        Reject(() => service.CreateSaveBackup(data, outsideSave), "outside save rejected");

        Write(save, "save-v1");
        var manual = service.CreateSaveBackup(data, save);
        Check(manual.Kind == "手动存档" && File.ReadAllText(manual.FilePath) == "save-v1", "manual save backup preserves bytes");
        var automatic = service.BackupSavesBeforeLaunch(data, 2);
        Check(automatic.Count == 1, "first launch backs up save");
        Check(service.BackupSavesBeforeLaunch(data, 2).Count == 0, "unchanged saves skipped on next launch");
        for (var i = 2; i <= 4; i++)
        {
            Write(save, "save-version-" + i);
            File.SetLastWriteTimeUtc(save, DateTime.UtcNow.AddSeconds(i));
            Check(service.BackupSavesBeforeLaunch(data, 2).Count == 1, "changed save copied " + i);
        }
        var afterRetention = service.ListBackups(data);
        Check(afterRetention.Count(b => b.Kind == "启动前存档") == 2, "retention prunes only excess auto snapshots");
        Check(afterRetention.Any(b => b.Id == manual.Id) && afterRetention.Any(b => b.Id == good.Id) && afterRetention.Any(b => b.Kind == "恢复前配置"), "retention preserves manual known-good and recovery snapshots");
        var saveRecovery = service.RestoreBackup(data, manual);
        Check(File.ReadAllText(save) == "save-v1" && File.ReadAllText(saveRecovery) == "save-version-4", "save restore preserves former save");
        File.Delete(save);
        Check(service.RestoreBackup(data, manual) == "" && File.ReadAllText(save) == "save-v1", "deleted save can be restored without a previous target");

        var damaged = service.CreateSaveBackup(data, save);
        File.WriteAllText(damaged.FilePath, "SAVE-v1");
        var intactSave = File.ReadAllText(save);
        Reject(() => service.RestoreBackup(data, damaged), "same-size payload corruption caught by hash");
        Check(File.ReadAllText(save) == intactSave, "failed restore leaves destination unchanged");

        var invalidConfig = config + ".backup-invalid";
        Write(invalidConfig, "<ModsConfigData><activeMods><li>missing.core</li></activeMods></ModsConfigData>");
        Check(service.ListBackups(data).All(b => b.FilePath != invalidConfig) && service.BackupIssues.Count > 0, "invalid legacy configs excluded with diagnostic");
        Write(config, "broken current config");
        service.RestoreBackup(data, snap);
        Check(service.ReadActiveMods(data).Last() == "test.alpha" && service.ListBackups(data).Any(b => b.Kind == "恢复前配置" && File.ReadAllText(b.FilePath) == "broken current config"), "corrupt current config can be recovered and is preserved");

        var stopped = false;
        var protectedService = new LauncherService(Path.Combine(root, "blocked-store"), () => !stopped);
        Reject(() => protectedService.CreateConfigSnapshot(data, "no"), "running game blocks config snapshot");
        Reject(() => protectedService.CreateSaveBackup(data, save), "running game blocks manual save backup");
        Reject(() => protectedService.BackupSavesBeforeLaunch(data, 2), "running game blocks launch backup");
        Reject(() => protectedService.RestoreBackup(data, snap), "running game blocks restore before IO");
        Check(!Directory.Exists(protectedService.StorageDirectory), "blocked operations create no storage");
        Reject(() => service.BackupSavesBeforeLaunch(data, 0), "invalid retention rejected");

        var recordPath = Path.ChangeExtension(snap.FilePath, ".json");
        var record = File.ReadAllText(recordPath);
        var node = JsonNode.Parse(record)!.AsObject(); node["TargetRelativePath"] = "Saves/../../outside.rws";
        File.WriteAllText(recordPath, node.ToJsonString());
        Reject(() => service.RestoreBackup(data, snap), "manifest traversal rejected");
        File.WriteAllText(recordPath, record);
        var nested = Path.Combine(data, "Saves", "nested", "nested.rws"); Write(nested, "nested");
        Reject(() => service.CreateSaveBackup(data, nested), "nested save target rejected");

        var unsafeLink = Path.Combine(root, "linked-data");
        if (OperatingSystem.IsWindows())
        {
            var sourceJunction = Path.Combine(data, "Saves", "linked.rws");
            var emptyTarget = Path.Combine(root, "empty-link-target");
            Directory.CreateDirectory(emptyTarget);
            try
            {
            var start = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var argument in new[] { "/c", "mklink", "/J", unsafeLink, data }) start.ArgumentList.Add(argument);
            using var process = Process.Start(start)!;
            process.WaitForExit();
            if (process.ExitCode != 0) throw new Exception("Could not create isolated junction test fixture: " + process.StandardError.ReadToEnd());
            Reject(() => service.CreateConfigSnapshot(unsafeLink, "unsafe"), "junction in data root rejected");
            // A directory junction with a save extension must also never be read as a save file.
            var sourceStart = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var argument in new[] { "/c", "mklink", "/J", sourceJunction, emptyTarget }) sourceStart.ArgumentList.Add(argument);
            using var sourceProcess = Process.Start(sourceStart)!; sourceProcess.WaitForExit();
            if (sourceProcess.ExitCode != 0) throw new Exception("Could not create isolated save-link fixture.");
            Reject(() => service.CreateSaveBackup(data, sourceJunction), "reparse save source rejected");
            }
            finally
            {
                RemoveFixtureJunction(sourceJunction, root);
                RemoveFixtureJunction(unsafeLink, root);
            }
        }

        var changingRunningState = 0;
        var interrupted = new LauncherService(storage, () => ++changingRunningState >= 2);
        var beforeInterruptedRestore = File.ReadAllBytes(config);
        Reject(() => interrupted.RestoreBackup(data, snap), "game starting during restore cancels replacement");
        Check(File.ReadAllBytes(config).SequenceEqual(beforeInterruptedRestore), "game-start race leaves current config untouched");
        var targetRaceStep = 0;
        var targetRace = new LauncherService(storage, () =>
        {
            if (++targetRaceStep == 3) Write(config, Config("external.manager.change"));
            return false;
        });
        Reject(() => targetRace.RestoreBackup(data, snap), "external target edit after recovery copy cancels replacement");
        Check(service.ReadActiveMods(data).Last() == "external.manager.change", "external manager's changed config survives cancelled restore");

        Console.WriteLine($"{passed} backup checks passed. Fixtures: {root}");
    }
    private static string Config(string id) => $"<?xml version=\"1.0\"?><ModsConfigData><version>1.7.4985</version><activeMods><li>ludeon.rimworld</li><li>{id}</li></activeMods><!-- keep --><knownExpansions><li>royalty</li></knownExpansions></ModsConfigData>";
    private static void Write(string path, string text) { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text); }
    private static void RemoveFixtureJunction(string path, string root)
    {
        var relative = Path.GetRelativePath(root, path);
        if (relative.StartsWith("..") || Path.IsPathRooted(relative)) throw new InvalidOperationException("Cleanup escaped test fixture.");
        if (Directory.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) Directory.Delete(path, recursive: false);
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception("FAIL: " + message); passed++; Console.WriteLine("PASS: " + message); }
    private static void Reject(Action action, string message)
    {
        try { action(); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or InvalidOperationException) { Check(true, message); return; }
        throw new Exception("FAIL: " + message);
    }
}
