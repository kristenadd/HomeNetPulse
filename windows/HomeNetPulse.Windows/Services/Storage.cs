using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using Microsoft.Win32;

namespace HomeNetPulse
{
    public static class Paths
    {
        /// %APPDATA%\HomeNetPulse (roams with the user profile): settings.
        public static string Roaming => Dir(Environment.SpecialFolder.ApplicationData);
        /// %LOCALAPPDATA%\HomeNetPulse (this PC only): event history.
        public static string Local => Dir(Environment.SpecialFolder.LocalApplicationData);

        static string Dir(Environment.SpecialFolder f)
        {
            var d = Path.Combine(Environment.GetFolderPath(f), AppInfo.AppID);
            Directory.CreateDirectory(d);
            return d;
        }
    }

    public static class Json
    {
        public static T Read<T>(string path) where T : class
        {
            try
            {
                if (!File.Exists(path)) return null;
                using (var s = File.OpenRead(path)) return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(s);
            }
            catch { return null; }
        }

        public static T Parse<T>(string text) where T : class
        {
            try
            {
                using (var s = new MemoryStream(Encoding.UTF8.GetBytes(text))) return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(s);
            }
            catch { return null; }
        }

        public static string Stringify<T>(T value)
        {
            using (var s = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(T)).WriteObject(s, value);
                return Encoding.UTF8.GetString(s.ToArray());
            }
        }

        /// Writes atomically: a temp file, then a replace.
        public static void Write<T>(string path, T value)
        {
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, Stringify(value), new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(tmp, path, null);
            else File.Move(tmp, path);
        }
    }

    /// Stores the router URL and device access code in Windows Credential Manager (this PC only).
    public static class RouterCredentialStore
    {
        static string Target => AppInfo.AppID + ".router";

        [DataContract]
        public sealed class Credentials
        {
            [DataMember(Name = "url")] public string Url;
            [DataMember(Name = "password")] public string Password;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct CREDENTIAL
        {
            public int Flags;
            public int Type;
            public string TargetName;
            public string Comment;
            public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
            public int CredentialBlobSize;
            public IntPtr CredentialBlob;
            public int Persist;
            public int AttributeCount;
            public IntPtr Attributes;
            public string TargetAlias;
            public string UserName;
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool CredReadW(string target, int type, int flags, out IntPtr credential);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool CredWriteW(ref CREDENTIAL credential, int flags);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool CredDeleteW(string target, int type, int flags);
        [DllImport("advapi32.dll")]
        static extern void CredFree(IntPtr buffer);

        const int CRED_TYPE_GENERIC = 1, CRED_PERSIST_LOCAL_MACHINE = 2;

        public static Credentials Load()
        {
            if (!CredReadW(Target, CRED_TYPE_GENERIC, 0, out var ptr)) return null;
            try
            {
                var cred = (CREDENTIAL)Marshal.PtrToStructure(ptr, typeof(CREDENTIAL));
                if (cred.CredentialBlobSize == 0) return null;
                var bytes = new byte[cred.CredentialBlobSize];
                Marshal.Copy(cred.CredentialBlob, bytes, 0, bytes.Length);
                return Json.Parse<Credentials>(Encoding.UTF8.GetString(bytes));
            }
            finally { CredFree(ptr); }
        }

        /// Returns null on success, else an error message.
        public static string Save(Credentials creds)
        {
            var bytes = Encoding.UTF8.GetBytes(Json.Stringify(creds));
            var blob = Marshal.AllocHGlobal(bytes.Length);
            try
            {
                Marshal.Copy(bytes, 0, blob, bytes.Length);
                var cred = new CREDENTIAL
                {
                    Type = CRED_TYPE_GENERIC,
                    TargetName = Target,
                    Comment = $"HomeNet Pulse Router ({creds.Url})",
                    CredentialBlobSize = bytes.Length,
                    CredentialBlob = blob,
                    Persist = CRED_PERSIST_LOCAL_MACHINE,
                    UserName = "router",
                };
                if (CredWriteW(ref cred, 0)) return null;
                int err = Marshal.GetLastWin32Error();
                return $"Credential Manager error {err}: {new Win32Exception(err).Message}";
            }
            finally { Marshal.FreeHGlobal(blob); }
        }

        public static void Delete() => CredDeleteW(Target, CRED_TYPE_GENERIC, 0);

        /// A generic credential's secret as text, or null.
        internal static string ReadText(string target)
        {
            if (!CredReadW(target, CRED_TYPE_GENERIC, 0, out var ptr)) return null;
            try
            {
                var cred = (CREDENTIAL)Marshal.PtrToStructure(ptr, typeof(CREDENTIAL));
                if (cred.CredentialBlobSize == 0) return null;
                var bytes = new byte[cred.CredentialBlobSize];
                Marshal.Copy(cred.CredentialBlob, bytes, 0, bytes.Length);
                return Encoding.UTF8.GetString(bytes);
            }
            finally { CredFree(ptr); }
        }

        /// Saves a generic credential (this PC only), or deletes it when text is empty. Null on success.
        internal static string WriteText(string target, string text, string comment, string user)
        {
            if (string.IsNullOrEmpty(text)) { CredDeleteW(target, CRED_TYPE_GENERIC, 0); return null; }
            var bytes = Encoding.UTF8.GetBytes(text);
            var blob = Marshal.AllocHGlobal(bytes.Length);
            try
            {
                Marshal.Copy(bytes, 0, blob, bytes.Length);
                var cred = new CREDENTIAL
                {
                    Type = CRED_TYPE_GENERIC,
                    TargetName = target,
                    Comment = comment,
                    CredentialBlobSize = bytes.Length,
                    CredentialBlob = blob,
                    Persist = CRED_PERSIST_LOCAL_MACHINE,
                    UserName = user,
                };
                if (CredWriteW(ref cred, 0)) return null;
                int err = Marshal.GetLastWin32Error();
                return $"Credential Manager error {err}: {new Win32Exception(err).Message}";
            }
            finally { Marshal.FreeHGlobal(blob); }
        }
    }

    /// The main AirPort's base station password (the one AirPort Utility asks for), in Credential Manager.
    public static class AirPortPasswordStore
    {
        static string Target => AppInfo.AppID + ".airport";
        public static string Load() => RouterCredentialStore.ReadText(Target);
        /// Saves the password, or deletes it when empty. Returns null on success, else an error message.
        public static string Save(string password) => RouterCredentialStore.WriteText(Target, password, "HomeNet Pulse AirPort", "airport");
    }

    /// "Launch at login" through the current user's Run key.
    public static class LaunchAtLogin
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        static string ValueName => AppInfo.AppID;
        static string Command => $"\"{Process.GetCurrentProcess().MainModule.FileName}\" --background";

        public static bool IsEnabled
        {
            get
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
                    return key?.GetValue(ValueName) is string s && s.Length > 0;
            }
        }

        /// True when the Run entry points at another copy of the app (e.g. after moving it).
        public static bool PointsElsewhere
        {
            get
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
                    return key?.GetValue(ValueName) is string s && !string.Equals(s, Command, StringComparison.OrdinalIgnoreCase);
            }
        }

        /// Returns null on success, else an error message.
        public static string Set(bool enabled)
        {
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (enabled) key.SetValue(ValueName, Command);
                    else key.DeleteValue(ValueName, false);
                }
                return null;
            }
            catch (Exception e)
            {
                return $"Couldn't {(enabled ? "enable" : "disable")} launch at login: {e.Message}";
            }
        }
    }

    public static class Theme
    {
        /// Windows' "Choose your app mode" setting.
        public static bool AppsUseDarkMode
        {
            get
            {
                try
                {
                    using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                        return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
                }
                catch { return false; }
            }
        }

        /// Windows' "Choose your default Windows mode" (taskbar) setting.
        public static bool TaskbarUsesDarkMode
        {
            get
            {
                try
                {
                    using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                        return !(key?.GetValue("SystemUsesLightTheme") is int v && v == 1);
                }
                catch { return true; }
            }
        }
    }

    public static class OSInfo
    {
        /// "Windows 11 Pro 24H2 (build 26100.2605)"
        public static string Description
        {
            get
            {
                try
                {
                    using (var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                    {
                        var product = key?.GetValue("ProductName") as string ?? "Windows";
                        var display = key?.GetValue("DisplayVersion") as string;
                        var build = key?.GetValue("CurrentBuild") as string ?? "";
                        var ubr = key?.GetValue("UBR");
                        if (int.TryParse(build, out var b) && b >= 22000) product = product.Replace("Windows 10", "Windows 11");
                        return $"{product}{(display == null ? "" : " " + display)} (build {build}{(ubr == null ? "" : "." + ubr)})";
                    }
                }
                catch { return Environment.OSVersion.VersionString; }
            }
        }
    }
}
