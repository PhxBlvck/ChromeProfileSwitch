using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using Microsoft.Win32;

internal static class ChromeProfiles
{
    private const string ChromeExe = @"Google\Chrome\Application\chrome.exe";
    private const string AppPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\chrome.exe";
    private static readonly string LocalAppData =
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static readonly string UserData = Path.Combine(LocalAppData, @"Google\Chrome\User Data");
    private static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = Int32.MaxValue };

    internal static string[] ListRegularProfiles()
    {
        var state = ReadJson(Path.Combine(UserData, "Local State"));
        var entries = Value(state, "profile", "info_cache") as IDictionary<string, object>;
        if (entries == null) return new string[0];

        return entries.Keys.Where(folder =>
            Regex.IsMatch(folder, @"\A(Default|Profile [0-9]+)\z") &&
            !Equals(Value(entries[folder], "is_omitted"), true) &&
            !Equals(Value(entries[folder], "is_ephemeral"), true) &&
            Directory.Exists(Path.Combine(UserData, folder))).ToArray();
    }

    internal static string Identify(string[] args, string[] profiles)
    {
        const string flag = "--parent-window=";
        string option = args.FirstOrDefault(arg => arg.StartsWith(flag, StringComparison.Ordinal));
        long number;
        if (option == null || !Int64.TryParse(option.Substring(flag.Length), out number) || number == 0)
            return null;

        var handle = new IntPtr(number);
        var root = GetAncestor(handle, 2);
        var owner = GetAncestor(handle, 3);
        foreach (IntPtr window in new[] { owner, root, handle }.Distinct())
        {
            if (window == IntPtr.Zero || !IsChromeWindow(window)) continue;
            string profile = ResolveAppId(ReadAppId(window), profiles);
            if (profile != null) return profile;
        }
        return null;
    }

    internal static string ResolveAppId(string appId, string[] profiles)
    {
        if (String.IsNullOrEmpty(appId)) return null;
        const string browserId = @"Chrome(?:\.[A-Z2-7]{26})?";
        foreach (string profile in profiles)
        {
            string ending = profile == "Default"
                ? ""
                : @"\.UserData\." + Regex.Escape(profile.Replace(" ", ""));
            if (Regex.IsMatch(appId, @"\A" + browserId + ending + @"\z", RegexOptions.IgnoreCase))
                return profile;
        }
        return null;
    }

    internal static bool HasSharedExtension(string profile, string extensionId)
    {
        string expected = Path.Combine(
            Directory.GetParent(AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\', '/')).FullName,
            "extension");
        foreach (string name in new[] { "Secure Preferences", "Preferences" })
        {
            var prefs = ReadJson(Path.Combine(UserData, profile, name));
            var entry = Value(prefs, "extensions", "settings", extensionId);
            string path = Value(entry, "path") as string;
            var disabled = Value(entry, "disable_reasons") as ICollection;
            if (String.Equals(path, expected, StringComparison.OrdinalIgnoreCase) &&
                Equals(Value(entry, "location"), 4) &&
                (disabled == null || disabled.Count == 0)) return true;
        }
        return false;
    }

    internal static string FindBrowser()
    {
        return new[]
        {
            Registry.GetValue(@"HKEY_CURRENT_USER\" + AppPath, null, null) as string,
            Registry.GetValue(@"HKEY_LOCAL_MACHINE\" + AppPath, null, null) as string,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), ChromeExe),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), ChromeExe),
            Path.Combine(LocalAppData, ChromeExe),
        }.FirstOrDefault(IsChromePath);
    }

    private static bool IsChromeWindow(IntPtr handle)
    {
        uint processId;
        GetWindowThreadProcessId(handle, out processId);
        if (processId == 0) return false;

        try
        {
            using (var process = Process.GetProcessById((int)processId))
                return IsChromePath(process.MainModule.FileName);
        }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
        catch (Win32Exception) { return false; }
    }

    private static bool IsChromePath(string path)
    {
        return !String.IsNullOrEmpty(path) && Path.IsPathRooted(path) &&
            path.EndsWith(@"\" + ChromeExe, StringComparison.OrdinalIgnoreCase) && File.Exists(path);
    }

    private static object ReadJson(string path)
    {
        try
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(stream))
                return Json.DeserializeObject(reader.ReadToEnd());
        }
        catch (IOException) { return null; }
        catch (ArgumentException) { return null; }
        catch (InvalidOperationException) { return null; }
    }

    private static object Value(object node, params string[] path)
    {
        foreach (string key in path)
        {
            var map = node as IDictionary<string, object>;
            if (map == null || !map.TryGetValue(key, out node)) return null;
        }
        return node;
    }

    private static string ReadAppId(IntPtr window)
    {
        var iid = typeof(IPropertyStore).GUID;
        IPropertyStore store;
        if (SHGetPropertyStoreForWindow(window, ref iid, out store) != 0 || store == null)
            return null;

        try
        {
            var key = new PropertyKey { Format = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), Id = 5 };
            PropertyValue value;
            if (store.GetValue(ref key, out value) != 0) return null;
            try
            {
                return value.Type == 31 ? Marshal.PtrToStringUni(value.StringPointer) : null;
            }
            finally { PropVariantClear(ref value); }
        }
        finally { Marshal.ReleaseComObject(store); }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct PropertyKey
    {
        internal Guid Format;
        internal uint Id;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropertyValue
    {
        [FieldOffset(0)] internal ushort Type;
        [FieldOffset(8)] internal IntPtr StringPointer;
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropertyValue value);
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr window, uint type);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("shell32.dll")]
    private static extern int SHGetPropertyStoreForWindow(IntPtr window, ref Guid iid, out IPropertyStore store);

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropertyValue value);
}
