using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using HomeNetPulse.Update;

namespace HomeNetPulse
{
    /// The app's side of self-updating (see HomeNetPulseUpdater/UpdaterApp.cs for the other side):
    /// hands a version to HomeNetPulseUpdater.exe, quits when the updater asks, and after an update
    /// installs the new updater from the zip the updater left behind.
    public static class SelfUpdate
    {
        static string Dir => Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
        static string UpdaterPath => Path.Combine(Dir, UpdatePackage.UpdaterExe);

        /// Only release builds stamped by the release workflow (build number > 0) with the updater
        /// beside them update themselves; local builds and the Debug app don't.
        public static bool CanInstall => !AppInfo.IsDebugBuild && AppInfo.Build != "0" && File.Exists(UpdaterPath);

        /// Starts the updater for `version`. It shows its own progress window and quits this app when
        /// the download has verified.
        public static bool Start(string version)
        {
            if (!UpdatePackage.IsValidVersion(version) || !CanInstall) return false;
            try
            {
                Process.Start(new ProcessStartInfo(UpdaterPath, $"--version {version} --pid {Process.GetCurrentProcess().Id}")
                {
                    UseShellExecute = false,
                    WorkingDirectory = Dir,
                });
                return true;
            }
            catch { return false; }
        }

        /// The updater sets this event to ask the app to quit before it replaces the exe.
        public static void ListenForQuit(Action quit)
        {
            var signal = new EventWaitHandle(false, EventResetMode.AutoReset, UpdatePackage.QuitEventName);
            new Thread(() => { signal.WaitOne(); quit(); }) { IsBackground = true, Name = "UpdaterQuit" }.Start();
        }

        /// After an update: checks the zip the updater left is signed and is the release this exe came
        /// from, installs the HomeNetPulseUpdater.exe from it, then deletes the zip, its signature and
        /// the previous exe.
        public static Task FinishPendingUpdate() => Task.Run(() =>
        {
            TryDelete(Path.Combine(Dir, UpdatePackage.AppExe + ".old"));
            string zipPath = Path.Combine(Dir, UpdatePackage.LeftoverZip), sigPath = Path.Combine(Dir, UpdatePackage.LeftoverSig);
            if (!File.Exists(zipPath)) { TryDelete(sigPath); return; }
            try
            {
                var zip = File.ReadAllBytes(zipPath);
                var sig = File.Exists(sigPath) ? File.ReadAllBytes(sigPath) : null;
                if (!UpdatePackage.Verify(zip, sig)) return;
                using (var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read))
                {
                    // Only take the updater from the release that's now running.
                    var app = Entry(archive, UpdatePackage.AppExe);
                    var updater = Entry(archive, UpdatePackage.UpdaterExe);
                    if (app == null || updater == null || !SameAsRunningExe(app)) return;
                    WaitForUpdaterToExit();
                    var staged = UpdaterPath + ".new";
                    using (var s = updater.Open()) using (var f = File.Create(staged)) s.CopyTo(f);
                    for (int i = 0; ; i++)
                    {
                        try
                        {
                            if (File.Exists(UpdaterPath)) File.Delete(UpdaterPath);
                            File.Move(staged, UpdaterPath);
                            break;
                        }
                        catch (IOException) when (i < 20) { Thread.Sleep(500); }
                        catch (UnauthorizedAccessException) when (i < 20) { Thread.Sleep(500); }
                    }
                }
            }
            catch (Exception e) { Debug.WriteLine(e); }
            finally
            {
                TryDelete(zipPath);
                TryDelete(sigPath);
                TryDelete(UpdaterPath + ".new");
            }
        });

        static ZipArchiveEntry Entry(ZipArchive archive, string name) =>
            archive.Entries.FirstOrDefault(e => e.FullName.Equals(name, StringComparison.OrdinalIgnoreCase));

        static bool SameAsRunningExe(ZipArchiveEntry entry)
        {
            var self = File.ReadAllBytes(Assembly.GetExecutingAssembly().Location);
            if (entry.Length != self.Length) return false;
            using (var s = entry.Open()) using (var m = new MemoryStream()) { s.CopyTo(m); return m.ToArray().SequenceEqual(self); }
        }

        static void WaitForUpdaterToExit()
        {
            foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(UpdatePackage.UpdaterExe)))
            {
                try
                {
                    if (string.Equals(p.MainModule.FileName, UpdaterPath, StringComparison.OrdinalIgnoreCase)) p.WaitForExit(15000);
                }
                catch { }
            }
        }

        static void TryDelete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch { } }
    }
}
