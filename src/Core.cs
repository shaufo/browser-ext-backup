using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace BrowserExtBackup
{
    public class BrowserInfo
    {
        public string Key;
        public string DisplayName;
        public string UserDataDir;
        public string ProcessName;
        public string ExePath;
        public override string ToString() { return DisplayName; }
    }

    public class ExtensionInfo
    {
        public string Id;
        public string Name;
        public string Version;
        public string Source;      // 商店 / 解压 / 仅数据
        public bool HasData;
        public bool IsKnown;       // 商店或解压安装（"仅数据" 为 false）
        public bool? Enabled;      // 备份时扩展的启用/禁用状态（未知为 null）
    }

    public class ProfileInfo
    {
        public string Name;
        public string DirPath;
        public List<ExtensionInfo> Extensions = new List<ExtensionInfo>();
        public int KnownCount
        {
            get
            {
                int n = 0;
                foreach (ExtensionInfo e in Extensions) if (e.IsKnown) n++;
                return n;
            }
        }
        public int CountAll { get { return Extensions.Count; } }
    }

    public class BackupOptions
    {
        public string UserDataDir;
        public List<string> ProfileNames = new List<string>();
        public string OutputZip;
        public bool IncludeExtensionFiles = true;
        public bool IncludeRegistration = true;
        public Action<string, int> Progress;
    }

    public class BackupResult
    {
        public string ZipPath;
        public long ZipSize;
        public List<string> Profiles = new List<string>();
        public int ExtensionCount;
        public int FileCount;
        public long SourceBytes;
        public List<string> Warnings = new List<string>();
    }

    public class RestoreOptions
    {
        public string ZipPath;
        public string SourceProfile;
        public string TargetUserDataDir;
        public string TargetProfile = "Default";
        public bool RestoreRegistration;
        public string BrowserExePath;
        public Action<string, int> Progress;
    }

    public class RestoreResult
    {
        public string TargetProfileDir;
        public int DataGroups;
        public int ExtensionsCopied;
        public int StorageIds;
        public bool RegistrationRestored;
        public bool RegistrationPresent;
        public bool PermissionsReforged;
        public string PermissionDetail = "";
        public int ExtensionStatesRestored;
        public string StateDetail = "";
        public int ManualExtensionsRestored;
        public string ManualExtensionDetail = "";
        public string SafetyZip;
        public List<string> Warnings = new List<string>();
    }

    public class PermissionRepairResult
    {
        public int ExtensionsUpdated;
        public bool PermissionsReforged;
        public string PermissionDetail = "";
        public string SafetyBackup = "";
        public List<string> Warnings = new List<string>();
    }

    public class BackupInfoView
    {
        public string CreatedAt = "";
        public string Computer = "";
        public string SourceBrowser = "";
        public int TotalExtensions = -1;
        public bool IncludeExtensionFiles;
        public List<string> Profiles = new List<string>();
        public bool HasRegistration;
    }

    public static class Core
    {
        public const string AppVersion = "1.6.0";
        public const string FormatName = "browser-ext-backup";
        public const char Sep = '\u0001'; // HTML 表格用不到

        private static readonly string[] WholeDataDirs = new string[] {
            "Extension Rules", "Extension Scripts", "Extension State", "UnpackedExtensions"
        };
        private static readonly string[] PerIdDataDirs = new string[] {
            "Local Extension Settings", "Sync Extension Settings", "Managed Extension Settings"
        };
        private static readonly string[] AllDataDirs = new string[] {
            "Local Extension Settings", "Sync Extension Settings", "Extension Rules",
            "Extension Scripts", "Extension State", "Managed Extension Settings", "UnpackedExtensions"
        };

        // ------------------------------------------------------------------
        // 基础
        // ------------------------------------------------------------------

        public static string FormatSize(long bytes)
        {
            if (bytes < 1024) return bytes.ToString() + " B";
            if (bytes < 1024L * 1024L) return (bytes / 1024.0).ToString("0.0") + " KB";
            if (bytes < 1024L * 1024L * 1024L) return (bytes / 1048576.0).ToString("0.0") + " MB";
            return (bytes / 1073741824.0).ToString("0.00") + " GB";
        }

        public static string JsonEscape(string s)
        {
            if (s == null) return "";
            StringBuilder sb = new StringBuilder();
            foreach (char c in s)
            {
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '"': sb.Append("\\\""); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 32) sb.Append("\\u" + ((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            return sb.ToString();
        }

        public static string HtmlEscape(string s)
        {
            if (s == null) return "";
            return s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
        }

        // ------------------------------------------------------------------
        // 浏览器 / 配置文件 / 扩展扫描
        // ------------------------------------------------------------------

        public static string FindExe(string exeName, string[] candidates)
        {
            try
            {
                string v = Convert.ToString(Microsoft.Win32.Registry.GetValue(
                    @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + exeName, "", null));
                if (!string.IsNullOrEmpty(v) && File.Exists(v)) return v;
                v = Convert.ToString(Microsoft.Win32.Registry.GetValue(
                    @"HKEY_CURRENT_USER\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + exeName, "", null));
                if (!string.IsNullOrEmpty(v) && File.Exists(v)) return v;
            }
            catch { }
            foreach (string c in candidates)
            {
                if (!string.IsNullOrEmpty(c) && File.Exists(c)) return c;
            }
            return "";
        }

        public static List<BrowserInfo> DetectBrowsers()
        {
            List<BrowserInfo> list = new List<BrowserInfo>();
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

            BrowserInfo chrome = new BrowserInfo();
            chrome.Key = "chrome";
            chrome.DisplayName = "Google Chrome";
            chrome.UserDataDir = Path.Combine(local, @"Google\Chrome\User Data");
            chrome.ProcessName = "chrome";
            chrome.ExePath = FindExe("chrome.exe", new string[] {
                Path.Combine(pf, @"Google\Chrome\Application\chrome.exe"),
                Path.Combine(pf86, @"Google\Chrome\Application\chrome.exe"),
                Path.Combine(local, @"Google\Chrome\Application\chrome.exe")
            });
            if (Directory.Exists(chrome.UserDataDir)) list.Add(chrome);

            BrowserInfo edge = new BrowserInfo();
            edge.Key = "edge";
            edge.DisplayName = "Microsoft Edge";
            edge.UserDataDir = Path.Combine(local, @"Microsoft\Edge\User Data");
            edge.ProcessName = "msedge";
            edge.ExePath = FindExe("msedge.exe", new string[] {
                Path.Combine(pf86, @"Microsoft\Edge\Application\msedge.exe"),
                Path.Combine(pf, @"Microsoft\Edge\Application\msedge.exe")
            });
            if (Directory.Exists(edge.UserDataDir)) list.Add(edge);

            return list;
        }

        public static List<string> ListProfileNames(string userDataDir)
        {
            List<string> names = new List<string>();
            if (!Directory.Exists(userDataDir)) return names;
            foreach (string dir in Directory.GetDirectories(userDataDir))
            {
                string n = Path.GetFileName(dir);
                if (string.Equals(n, "Default", StringComparison.OrdinalIgnoreCase) ||
                    n.StartsWith("Profile ", StringComparison.OrdinalIgnoreCase))
                {
                    names.Add(n);
                }
            }
            names.Sort(delegate(string a, string b)
            {
                if (string.Equals(a, "Default", StringComparison.OrdinalIgnoreCase)) return -1;
                if (string.Equals(b, "Default", StringComparison.OrdinalIgnoreCase)) return 1;
                int na = ExtractTrailingNumber(a), nb = ExtractTrailingNumber(b);
                int c = na.CompareTo(nb);
                return c != 0 ? c : string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
            });
            return names;
        }

        private static int ExtractTrailingNumber(string s)
        {
            Match m = Regex.Match(s, "(\\d+)$");
            if (m.Success)
            {
                int n;
                if (int.TryParse(m.Groups[1].Value, out n)) return n;
            }
            return 0;
        }

        public static List<ProfileInfo> GetProfiles(string userDataDir)
        {
            List<ProfileInfo> result = new List<ProfileInfo>();
            foreach (string name in ListProfileNames(userDataDir))
            {
                ProfileInfo p = new ProfileInfo();
                p.Name = name;
                p.DirPath = Path.Combine(userDataDir, name);
                p.Extensions = ScanExtensions(p.DirPath);
                result.Add(p);
            }
            return result;
        }

        private static string ReadJsonStringField(string json, string field)
        {
            if (json == null) return null;
            Match m = Regex.Match(json, "\"" + Regex.Escape(field) + "\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
            if (!m.Success) return null;
            try { return Regex.Unescape(m.Groups[1].Value); }
            catch { return m.Groups[1].Value; }
        }

        private static string ResolveMsgName(string rawName, string extDir)
        {
            if (rawName == null) return "";
            if (rawName.StartsWith("__MSG_") && rawName.EndsWith("__") && rawName.Length > 8)
            {
                string key = rawName.Substring(6, rawName.Length - 8);
                string defaultLocale = null;
                try
                {
                    string mp = Path.Combine(extDir, "manifest.json");
                    if (File.Exists(mp)) defaultLocale = ReadJsonStringField(File.ReadAllText(mp, Encoding.UTF8), "default_locale");
                }
                catch { }
                string[] locales = new string[] { defaultLocale, "zh_CN", "zh", "en" };
                foreach (string loc in locales)
                {
                    if (string.IsNullOrEmpty(loc)) continue;
                    string mf = Path.Combine(extDir, Path.Combine("_locales", loc));
                    mf = Path.Combine(mf, "messages.json");
                    if (!File.Exists(mf)) continue;
                    try
                    {
                        string text = File.ReadAllText(mf, Encoding.UTF8);
                        Match km = Regex.Match(text, "\"" + Regex.Escape(key) + "\"\\s*:\\s*\\{", RegexOptions.IgnoreCase);
                        if (!km.Success) continue;
                        string sub = text.Substring(km.Index, Math.Min(1200, text.Length - km.Index));
                        Match mm = Regex.Match(sub, "\"message\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"", RegexOptions.IgnoreCase);
                        if (mm.Success)
                        {
                            try { return Regex.Unescape(mm.Groups[1].Value); }
                            catch { return mm.Groups[1].Value; }
                        }
                    }
                    catch { }
                }
            }
            return rawName;
        }

        private static void FillFromManifest(ExtensionInfo info, string dir)
        {
            string mp = Path.Combine(dir, "manifest.json");
            if (!File.Exists(mp)) return;
            string json = File.ReadAllText(mp, Encoding.UTF8);
            string rawName = ReadJsonStringField(json, "name");
            string ver = ReadJsonStringField(json, "version");
            if (rawName != null) info.Name = ResolveMsgName(rawName, dir);
            if (ver != null) info.Version = ver;
        }

        public static List<ExtensionInfo> ScanExtensions(string profileDir)
        {
            List<ExtensionInfo> list = new List<ExtensionInfo>();
            Dictionary<string, ExtensionInfo> map = new Dictionary<string, ExtensionInfo>(StringComparer.OrdinalIgnoreCase);
            string storageRoot = Path.Combine(profileDir, "Local Extension Settings");
            Dictionary<string, bool> stateMap = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (ExtensionStateInfo st in ChromePrefIntegrity.ReadExtensionStates(profileDir))
                    stateMap[st.Id] = st.Enabled;
            }
            catch { }

            // 1. 商店/常规安装（Extensions\<id>\<version>）
            string extRoot = Path.Combine(profileDir, "Extensions");
            if (Directory.Exists(extRoot))
            {
                foreach (string idDir in Directory.GetDirectories(extRoot))
                {
                    string id = Path.GetFileName(idDir);
                    DirectoryInfo latest = null;
                    foreach (string vd in Directory.GetDirectories(idDir))
                    {
                        if (latest == null || Directory.GetLastWriteTimeUtc(vd) > latest.LastWriteTimeUtc)
                            latest = new DirectoryInfo(vd);
                    }
                    ExtensionInfo info = new ExtensionInfo();
                    info.Id = id;
                    info.Name = "";
                    info.Version = "";
                    info.Source = "商店";
                    info.IsKnown = true;
                    if (latest != null)
                    {
                        info.Version = latest.Name;
                        try { FillFromManifest(info, latest.FullName); } catch { }
                        if (!string.IsNullOrEmpty(info.Version)) info.Version = info.Version.Trim();
                    }
                    if (string.IsNullOrEmpty(info.Name)) info.Name = "（未知扩展）";
                    info.HasData = Directory.Exists(Path.Combine(storageRoot, id));
                    if (stateMap.ContainsKey(id)) info.Enabled = stateMap[id];
                    list.Add(info);
                    map[id] = info;
                }
            }

            // 2. 手动安装 / 解压加载（location=4/8，源目录可能在配置文件外）
            string unRoot = Path.Combine(profileDir, "UnpackedExtensions");
            HashSet<string> handledUnpacked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<ManualExtensionInfo> manualList = new List<ManualExtensionInfo>();
            try { manualList = ChromePrefIntegrity.ReadManualExtensions(profileDir); } catch { }
            foreach (ManualExtensionInfo m in manualList)
            {
                if (m == null || string.IsNullOrEmpty(m.Id)) continue;
                if (map.ContainsKey(m.Id)) continue;
                ExtensionInfo info = new ExtensionInfo();
                info.Id = m.Id;
                info.Source = "手动";
                info.IsKnown = true;
                info.Name = m.Name ?? "";
                info.Version = m.Version ?? "";
                bool exists = false;
                try { exists = !string.IsNullOrEmpty(m.OriginalPath) && Directory.Exists(m.OriginalPath); } catch { }
                if (exists)
                {
                    ExtensionInfo tmp = new ExtensionInfo();
                    try { FillFromManifest(tmp, m.OriginalPath); } catch { }
                    if (!string.IsNullOrWhiteSpace(tmp.Name)) info.Name = tmp.Name;
                    if (!string.IsNullOrWhiteSpace(tmp.Version)) info.Version = tmp.Version;
                }
                if (string.IsNullOrEmpty(info.Name)) info.Name = "(手动扩展)";
                info.HasData = Directory.Exists(Path.Combine(storageRoot, m.Id));
                if (stateMap.ContainsKey(m.Id)) info.Enabled = stateMap[m.Id];
                list.Add(info);
                map[m.Id] = info;
                try
                {
                    if (m.Internal && !string.IsNullOrEmpty(m.UnpackedRel))
                        handledUnpacked.Add(Path.GetFullPath(Path.Combine(unRoot, m.UnpackedRel.Replace('/', '\\'))).TrimEnd('\\'));
                    else if (exists)
                        handledUnpacked.Add(Path.GetFullPath(m.OriginalPath).TrimEnd('\\'));
                }
                catch { }
            }

            // 2.1 配置文件内 UnpackedExtensions 中未被注册信息覆盖的目录（兜底显示）
            if (Directory.Exists(unRoot))
            {
                foreach (string d in Directory.GetDirectories(unRoot))
                {
                    string dfull = "";
                    try { dfull = Path.GetFullPath(d).TrimEnd('\\'); } catch { dfull = d; }
                    bool handled = false;
                    foreach (string hp in handledUnpacked)
                    {
                        if (dfull.Equals(hp, StringComparison.OrdinalIgnoreCase) ||
                            dfull.StartsWith(hp + "\\", StringComparison.OrdinalIgnoreCase))
                        {
                            handled = true;
                            break;
                        }
                    }
                    if (handled) continue;
                    ExtensionInfo info = new ExtensionInfo();
                    info.Id = Path.GetFileName(d);
                    info.Source = "解压";
                    info.IsKnown = true;
                    info.HasData = false;
                    info.Name = info.Id;
                    try
                    {
                        string[] mfs = Directory.GetFiles(d, "manifest.json", SearchOption.AllDirectories);
                        if (mfs.Length > 0)
                        {
                            string json = File.ReadAllText(mfs[0], Encoding.UTF8);
                            string rawName = ReadJsonStringField(json, "name");
                            string ver = ReadJsonStringField(json, "version");
                            if (rawName != null) info.Name = ResolveMsgName(rawName, Path.GetDirectoryName(mfs[0]));
                            if (ver != null) info.Version = ver;
                        }
                    }
                    catch { }
                    string uid = Path.GetFileName(d);
                    if (stateMap.ContainsKey(uid)) info.Enabled = stateMap[uid];
                    list.Add(info);
                }
            }

            // 3. 只有本地存储数据的扩展 ID（已卸载残留或开发版）
            if (Directory.Exists(storageRoot))
            {
                foreach (string d in Directory.GetDirectories(storageRoot))
                {
                    string id = Path.GetFileName(d);
                    if (map.ContainsKey(id)) continue;
                    bool dup = false;
                    foreach (ExtensionInfo e in list) if (string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase)) { dup = true; break; }
                    if (dup) continue;
                    ExtensionInfo info = new ExtensionInfo();
                    info.Id = id;
                    info.Name = "（仅本地数据，未找到扩展本体）";
                    info.Version = "";
                    info.Source = "仅数据";
                    info.IsKnown = false;
                    info.HasData = true;
                    if (stateMap.ContainsKey(id)) info.Enabled = stateMap[id];
                    list.Add(info);
                }
            }
            return list;
        }

        // ------------------------------------------------------------------
        // 进程控制
        // ------------------------------------------------------------------

        public static bool IsProcessRunning(string procName)
        {
            try { return Process.GetProcessesByName(procName).Length > 0; }
            catch { return false; }
        }

        public static int CloseProcessesGracefully(string procName, int waitMs)
        {
            try
            {
                foreach (Process p in Process.GetProcessesByName(procName))
                {
                    try { if (p.MainWindowHandle != IntPtr.Zero) p.CloseMainWindow(); } catch { }
                }
            }
            catch { }
            int waited = 0;
            while (waited < waitMs && IsProcessRunning(procName))
            {
                System.Threading.Thread.Sleep(400);
                waited += 400;
            }
            return Process.GetProcessesByName(procName).Length;
        }

        public static void KillProcesses(string procName)
        {
            try
            {
                foreach (Process p in Process.GetProcessesByName(procName))
                {
                    try { p.Kill(); } catch { }
                }
            }
            catch { }
            System.Threading.Thread.Sleep(800);
        }

        // ------------------------------------------------------------------
        // 备份
        // ------------------------------------------------------------------

        private class FileEntry
        {
            public string SourcePath;
            public string EntryName;
            public long Length;
            public string Content;   // 非空时直接写入这段文本（用于扩展开关状态等元数据）
        }

        private static readonly HashSet<string> ManualExcludeDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".git", ".svn", ".hg", "node_modules"
        };

        private static void CollectDir(string srcDir, string zipPrefix, List<FileEntry> files, List<string> warnings)
        {
            if (!Directory.Exists(srcDir)) return;
            string fullPrefix = Path.GetFullPath(srcDir);
            if (!fullPrefix.EndsWith("\\")) fullPrefix += "\\";
            string[] all;
            try { all = Directory.GetFiles(srcDir, "*", SearchOption.AllDirectories); }
            catch (Exception ex) { warnings.Add("枚举失败 " + srcDir + "：" + ex.Message); return; }
            foreach (string f in all)
            {
                try
                {
                    // LevelDB 的 LOCK 文件是运行时锁，浏览器关闭后自动重建，备不备份都不影响恢复
                    if (string.Equals(Path.GetFileName(f), "LOCK", StringComparison.OrdinalIgnoreCase)) continue;
                    FileInfo fi = new FileInfo(f);
                    FileEntry fe = new FileEntry();
                    fe.SourcePath = f;
                    fe.Length = fi.Length;
                    string rel = f.Substring(fullPrefix.Length).Replace('\\', '/');
                    fe.EntryName = zipPrefix + rel;
                    files.Add(fe);
                }
                catch (Exception ex) { warnings.Add(f + "：" + ex.Message); }
            }
        }

        /// <summary>
        /// 收集手动加载扩展的源码目录，跳过 .git / node_modules 等与扩展运行无关的大目录。
        /// </summary>
        private static void CollectManualDir(string srcDir, string zipPrefix, List<FileEntry> files, List<string> warnings)
        {
            if (!Directory.Exists(srcDir)) return;
            try { CollectManualDirRec(srcDir, "", zipPrefix, files, warnings); }
            catch (Exception ex) { warnings.Add("枚举手动扩展目录失败 " + srcDir + "：" + ex.Message); }
        }

        private static void CollectManualDirRec(string dir, string relPrefix, string zipPrefix, List<FileEntry> files, List<string> warnings)
        {
            string[] fileList;
            try { fileList = Directory.GetFiles(dir); }
            catch (Exception ex) { warnings.Add("枚举失败 " + dir + "：" + ex.Message); return; }
            foreach (string f in fileList)
            {
                try
                {
                    FileInfo fi = new FileInfo(f);
                    FileEntry fe = new FileEntry();
                    fe.SourcePath = f;
                    fe.Length = fi.Length;
                    fe.EntryName = zipPrefix + relPrefix + fi.Name;
                    files.Add(fe);
                }
                catch (Exception ex) { warnings.Add(f + "：" + ex.Message); }
            }
            string[] dirList;
            try { dirList = Directory.GetDirectories(dir); }
            catch (Exception ex) { warnings.Add("枚举失败 " + dir + "：" + ex.Message); return; }
            foreach (string d in dirList)
            {
                try
                {
                    DirectoryInfo di = new DirectoryInfo(d);
                    if (ManualExcludeDirs.Contains(di.Name)) continue;
                    if ((di.Attributes & FileAttributes.ReparsePoint) != 0) continue; // 避免符号链接/目录联接造成循环
                    CollectManualDirRec(d, relPrefix + di.Name + "/", zipPrefix, files, warnings);
                }
                catch (Exception ex) { warnings.Add(d + "：" + ex.Message); }
            }
        }

        private static void AddProfileFiles(string profileDir, string profileName, bool includeExt, bool includeReg,
            List<FileEntry> files, List<string> warnings)
        {
            string pfx = "profiles/" + profileName + "/";
            foreach (string d in AllDataDirs)
            {
                string src = Path.Combine(profileDir, d);
                if (Directory.Exists(src)) CollectDir(src, pfx + d + "/", files, warnings);
            }
            string idb = Path.Combine(profileDir, "IndexedDB");
            if (Directory.Exists(idb))
            {
                foreach (string d in Directory.GetDirectories(idb))
                {
                    string n = Path.GetFileName(d);
                    if (n.StartsWith("chrome-extension_", StringComparison.OrdinalIgnoreCase))
                        CollectDir(d, pfx + "IndexedDB/" + n + "/", files, warnings);
                }
            }
            if (includeExt)
            {
                string ext = Path.Combine(profileDir, "Extensions");
                if (Directory.Exists(ext)) CollectDir(ext, pfx + "Extensions/", files, warnings);
            }
            if (includeReg)
            {
                foreach (string f in new string[] { "Preferences", "Secure Preferences" })
                {
                    string src = Path.Combine(profileDir, f);
                    if (File.Exists(src))
                    {
                        try
                        {
                            FileInfo fi = new FileInfo(src);
                            FileEntry fe = new FileEntry();
                            fe.SourcePath = src;
                            fe.Length = fi.Length;
                            fe.EntryName = pfx + "_registration/" + f;
                            files.Add(fe);
                        }
                        catch (Exception ex) { warnings.Add(src + "：" + ex.Message); }
                    }
                }
            }
            // 无论是否包含注册信息/扩展本体，都记录每个扩展当前的启用/禁用状态
            try
            {
                string statesJson = ChromePrefIntegrity.BuildExtensionStatesJson(profileDir);
                if (!string.IsNullOrEmpty(statesJson))
                {
                    FileEntry se = new FileEntry();
                    se.EntryName = pfx + "extension-states.json";
                    se.Content = statesJson;
                    se.Length = Encoding.UTF8.GetByteCount(statesJson);
                    files.Add(se);
                }
            }
            catch (Exception ex) { warnings.Add("读取扩展开关状态失败：" + ex.Message); }

            // 手动安装 / 加载的扩展：外部源目录打包进备份，配置内目录随 UnpackedExtensions 整目录备份
            try
            {
                List<ManualExtensionInfo> manual = ChromePrefIntegrity.ReadManualExtensions(profileDir);
                foreach (ManualExtensionInfo m in manual)
                {
                    if (m == null || string.IsNullOrEmpty(m.Id)) continue;
                    if (m.Name == null) m.Name = "";
                    if (m.Internal)
                    {
                        string rel = (m.UnpackedRel ?? "").Replace('/', '\\');
                        string full = Path.Combine(profileDir, "UnpackedExtensions", rel);
                        if (!Directory.Exists(full))
                            warnings.Add("手动扩展「" + m.Name + "」的目录不存在：" + m.OriginalPath);
                        continue;
                    }
                    string srcDir = m.OriginalPath;
                    if (!string.IsNullOrEmpty(srcDir) && Directory.Exists(srcDir))
                    {
                        int before = files.Count;
                        string bundleDir = "UnpackedExtensionFiles/" + m.Id;
                        CollectManualDir(srcDir, pfx + bundleDir + "/", files, warnings);
                        if (files.Count > before)
                        {
                            m.HasBundle = true;
                            m.BundleDir = bundleDir;
                        }
                        else
                        {
                            warnings.Add("手动扩展「" + m.Name + "」没有可备份的文件：" + srcDir);
                        }
                    }
                    else
                    {
                        warnings.Add("手动扩展「" + m.Name + "」的源目录不存在，无法备份文件：" + (srcDir ?? ""));
                    }
                }
                string manualJson = ChromePrefIntegrity.BuildManualExtensionsJson(manual);
                FileEntry me = new FileEntry();
                me.EntryName = pfx + "manual-extensions.json";
                me.Content = manualJson;
                me.Length = Encoding.UTF8.GetByteCount(manualJson);
                files.Add(me);
            }
            catch (Exception ex) { warnings.Add("读取/备份手动扩展失败：" + ex.Message); }
        }

        private static string BuildInfoJson(BrowserInfo browser, List<ProfileInfo> profiles, bool includeExt)
        {
            StringBuilder sb = new StringBuilder();
            DateTime now = DateTime.Now;
            sb.Append("{\n");
            sb.Append("  \"format\": \"" + FormatName + "\",\n");
            sb.Append("  \"formatVersion\": 2,\n");
            sb.Append("  \"app\": \"浏览器扩展备份工具\",\n");
            sb.Append("  \"appVersion\": \"" + AppVersion + "\",\n");
            sb.Append("  \"createdAt\": \"" + now.ToString("yyyy-MM-dd HH:mm:ss") + "\",\n");
            sb.Append("  \"computer\": \"" + JsonEscape(Environment.MachineName) + "\",\n");
            sb.Append("  \"user\": \"" + JsonEscape(Environment.UserName) + "\",\n");
            sb.Append("  \"sourceBrowser\": \"" + JsonEscape(browser != null ? browser.DisplayName : "") + "\",\n");
            sb.Append("  \"includeExtensionFiles\": " + (includeExt ? "true" : "false") + ",\n");
            List<string> names = new List<string>();
            int totalExt = 0;
            foreach (ProfileInfo p in profiles) { names.Add(p.Name); totalExt += p.KnownCount; }
            sb.Append("  \"profileNames\": [" + string.Join(", ", names.Select(delegate(string n) { return "\"" + JsonEscape(n) + "\""; }).ToArray()) + "],\n");
            sb.Append("  \"totalExtensions\": " + totalExt + ",\n");
            sb.Append("  \"profiles\": [\n");
            for (int i = 0; i < profiles.Count; i++)
            {
                ProfileInfo p = profiles[i];
                sb.Append("    {\n");
                sb.Append("      \"name\": \"" + JsonEscape(p.Name) + "\",\n");
                sb.Append("      \"extensionCount\": " + p.KnownCount + ",\n");
                sb.Append("      \"extensions\": [\n");
                bool first = true;
                foreach (ExtensionInfo e in p.Extensions)
                {
                    if (!e.IsKnown) continue;
                    if (!first) sb.Append(",\n");
                    first = false;
                    sb.Append("        {\"id\": \"" + JsonEscape(e.Id) + "\", \"name\": \"" + JsonEscape(e.Name) + "\", \"version\": \"" + JsonEscape(e.Version) + "\", \"source\": \"" + JsonEscape(e.Source) + "\", \"hasData\": " + (e.HasData ? "true" : "false") + "}");
                }
                sb.Append("\n      ]\n    }" + (i < profiles.Count - 1 ? "," : "") + "\n");
            }
            sb.Append("  ]\n}\n");
            return sb.ToString();
        }

        private static string BuildHtml(BrowserInfo browser, List<ProfileInfo> profiles, bool includeExt)
        {
            StringBuilder sb = new StringBuilder();
            sb.Append("<!doctype html><html lang=\"zh-CN\"><head><meta charset=\"utf-8\"><title>扩展清单</title>");
            sb.Append("<style>body{font-family:'Microsoft YaHei UI','Segoe UI',sans-serif;background:#f4f6fb;color:#1f2937;margin:0;padding:28px;line-height:1.6}");
            sb.Append(".wrap{max-width:920px;margin:0 auto}h1{font-size:20px;margin:0 0 6px}.sub{color:#6b7280;font-size:13px;margin-bottom:18px}");
            sb.Append(".card{background:#fff;border-radius:14px;padding:18px 20px;margin-bottom:16px;box-shadow:0 2px 10px rgba(0,0,0,.06)}");
            sb.Append("h2{font-size:15px;margin:0 0 12px}table{width:100%;border-collapse:collapse;font-size:13px}th,td{text-align:left;padding:7px 8px;border-bottom:1px solid #eef0f4;vertical-align:top}");
            sb.Append("th{color:#6b7280;font-weight:600;background:#f9fafb}code{background:#eef2ff;color:#3730a3;padding:1px 5px;border-radius:5px;font-size:12px}");
            sb.Append("a{color:#2563eb;text-decoration:none}a:hover{text-decoration:underline}.tag{font-size:11px;border-radius:99px;padding:1px 8px;background:#e0e7ff;color:#3730a3}.mut{color:#9ca3af}</style></head><body><div class=\"wrap\">");
            sb.Append("<h1>扩展清单</h1><div class=\"sub\">备份时间：" + HtmlEscape(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")) + " · 来源浏览器：" + HtmlEscape(browser != null ? browser.DisplayName : "") + " · 电脑：" + HtmlEscape(Environment.MachineName) + "</div>");
            sb.Append("<div class=\"card\"><h2>换电脑怎么恢复</h2><ol style=\"margin:0;padding-left:20px;font-size:13px\">");
            sb.Append("<li>在新电脑上用本工具的“开始恢复”选择同一个备份 zip，优先选择“完整迁移”。</li>");
            sb.Append("<li>如果 Chrome 里个别扩展没出现或被停用：打开 <code>chrome://extensions</code> 开启开发者模式，点“加载已解压的扩展程序”，选择备份解压目录里的 <code>profiles\\Default\\Extensions\\扩展ID\\版本号</code> 文件夹（商店扩展的 manifest 带 key，加载后 ID 不变，原来的设置数据会直接生效）。</li>");
            sb.Append("<li>或者直接点击下表“商店链接”重新安装同款扩展，安装后本工具恢复的本地设置会自动生效。</li>");
            sb.Append("</ol></div>");
            foreach (ProfileInfo p in profiles)
            {
                sb.Append("<div class=\"card\"><h2>配置文件：" + HtmlEscape(p.Name) + "（" + p.KnownCount + " 个扩展）</h2>");
                sb.Append("<table><tr><th>名称</th><th>版本</th><th>状态</th><th>来源</th><th>扩展 ID</th><th>本地设置</th><th>商店页面</th></tr>");
                foreach (ExtensionInfo e in p.Extensions)
                {
                    if (!e.IsKnown) continue;
                    string url = "https://chromewebstore.google.com/detail/" + e.Id;
                    string stateText = e.Enabled.HasValue ? (e.Enabled.Value ? "启用" : "禁用") : "—";
                    string stateStyle = e.Enabled.HasValue && !e.Enabled.Value ? " style=\"color:#b91c1c;font-weight:600\"" : "";
                    sb.Append("<tr><td>" + HtmlEscape(e.Name) + "</td><td>" + HtmlEscape(e.Version) + "</td><td" + stateStyle + ">" + stateText + "</td><td><span class=\"tag\">" + HtmlEscape(e.Source) + "</span></td>");
                    sb.Append("<td><code>" + HtmlEscape(e.Id) + "</code></td><td>" + (e.HasData ? "有" : "<span class=\"mut\">无</span>") + "</td>");
                    sb.Append("<td>" + (e.Source == "商店" ? "<a href=\"" + url + "\" target=\"_blank\">打开</a>" : "<span class=\"mut\">—</span>") + "</td></tr>");
                }
                sb.Append("</table></div>");
            }
            sb.Append("<div class=\"sub\">提示：备份里可能包含部分扩展的登录凭据或敏感设置，请勿把备份文件分享给他人。</div>");
            sb.Append("</div></body></html>");
            return sb.ToString();
        }

        private static void AddTextEntry(ZipArchive zip, string entryName, string text)
        {
            ZipArchiveEntry e = zip.CreateEntry(entryName, CompressionLevel.Optimal);
            using (Stream s = e.Open())
            {
                byte[] b = new UTF8Encoding(false).GetBytes(text);
                s.Write(b, 0, b.Length);
            }
        }

        public static BackupResult Backup(BackupOptions opt)
        {
            if (string.IsNullOrEmpty(opt.UserDataDir) || !Directory.Exists(opt.UserDataDir))
                throw new Exception("找不到浏览器用户数据目录：" + opt.UserDataDir);
            if (opt.ProfileNames == null || opt.ProfileNames.Count == 0)
                throw new Exception("没有选择要备份的配置文件");

            BackupResult result = new BackupResult();
            result.ZipPath = opt.OutputZip;

            // 重新扫描选中配置
            List<ProfileInfo> profiles = new List<ProfileInfo>();
            foreach (string pn in opt.ProfileNames)
            {
                string pd = Path.Combine(opt.UserDataDir, pn);
                if (!Directory.Exists(pd)) { result.Warnings.Add("跳过不存在的配置：" + pn); continue; }
                ProfileInfo pi = new ProfileInfo();
                pi.Name = pn;
                pi.DirPath = pd;
                pi.Extensions = ScanExtensions(pd);
                profiles.Add(pi);
            }
            if (profiles.Count == 0) throw new Exception("选择的配置文件都不存在");

            List<FileEntry> files = new List<FileEntry>();
            foreach (ProfileInfo p in profiles)
                AddProfileFiles(p.DirPath, p.Name, opt.IncludeExtensionFiles, opt.IncludeRegistration, files, result.Warnings);

            long total = 0;
            foreach (FileEntry fe in files) total += fe.Length;
            result.SourceBytes = total;
            result.FileCount = files.Count;

            if (opt.Progress != null) opt.Progress("正在生成备份信息…", 2);

            string outDir = Path.GetDirectoryName(opt.OutputZip);
            if (!string.IsNullOrEmpty(outDir) && !Directory.Exists(outDir)) Directory.CreateDirectory(outDir);
            if (File.Exists(opt.OutputZip))
            {
                try { File.Delete(opt.OutputZip); }
                catch (Exception ex) { throw new Exception("无法覆盖已存在的备份文件（可能正被占用）：" + ex.Message); }
            }

            BrowserInfo browser = null;
            List<BrowserInfo> bs = DetectBrowsers();
            foreach (BrowserInfo b in bs) if (string.Equals(b.UserDataDir, opt.UserDataDir, StringComparison.OrdinalIgnoreCase)) browser = b;
            if (browser == null)
            {
                browser = new BrowserInfo();
                browser.DisplayName = "Chromium 浏览器";
                browser.UserDataDir = opt.UserDataDir;
            }

            try
            {
                using (FileStream fs = new FileStream(opt.OutputZip, FileMode.Create, FileAccess.Write, FileShare.None))
                using (ZipArchive zip = new ZipArchive(fs, ZipArchiveMode.Create))
                {
                    AddTextEntry(zip, "backup-info.json", BuildInfoJson(browser, profiles, opt.IncludeExtensionFiles));
                    AddTextEntry(zip, "扩展清单.html", BuildHtml(browser, profiles, opt.IncludeExtensionFiles));

                    long done = 0;
                    int idx = 0;
                    int lastPct = -1;
                    foreach (FileEntry fe in files)
                    {
                        idx++;
                        AddFileEntry(zip, fe, result.Warnings);
                        done += fe.Length;
                        int pct = total <= 0 ? 99 : (int)(3 + 95.0 * done / total);
                        if (pct > 99) pct = 99;
                        if (opt.Progress != null && (pct != lastPct || idx == files.Count))
                        {
                            lastPct = pct;
                            opt.Progress(string.Format("正在打包 {0}/{1}：{2}", idx, files.Count, ShortName(fe)), pct);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                throw new Exception("写入备份文件失败：" + ex.Message);
            }

            FileInfo zf = new FileInfo(opt.OutputZip);
            result.ZipSize = zf.Length;
            int extCount = 0;
            foreach (ProfileInfo p in profiles) { result.Profiles.Add(p.Name); extCount += p.KnownCount; }
            result.ExtensionCount = extCount;
            if (opt.Progress != null) opt.Progress("备份完成", 100);
            return result;
        }

        private static string ShortName(FileEntry fe)
        {
            string s = fe.EntryName;
            int i = s.LastIndexOf('/');
            if (i >= 0 && i < s.Length - 1) return s.Substring(i + 1);
            return s;
        }

        private static void AddFileEntry(ZipArchive zip, FileEntry fe, List<string> warnings)
        {
            ZipArchiveEntry entry = null;
            try
            {
                entry = zip.CreateEntry(fe.EntryName, CompressionLevel.Optimal);
                using (Stream outS = entry.Open())
                {
                    if (fe.Content != null)
                    {
                        byte[] b = new UTF8Encoding(false).GetBytes(fe.Content);
                        outS.Write(b, 0, b.Length);
                    }
                    else
                    {
                        using (FileStream inS = new FileStream(fe.SourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                        {
                            byte[] buf = new byte[65536];
                            int n;
                            while ((n = inS.Read(buf, 0, buf.Length)) > 0) outS.Write(buf, 0, n);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                if (entry != null) { try { entry.Delete(); } catch { } }
                warnings.Add("跳过无法读取的文件 " + fe.EntryName + "：" + ex.Message.Trim());
            }
        }

        // ------------------------------------------------------------------
        // 读取备份信息
        // ------------------------------------------------------------------

        public static List<string> GetZipProfiles(string zipPath)
        {
            List<string> names = new List<string>();
            using (FileStream fs = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (ZipArchive zip = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                foreach (ZipArchiveEntry e in zip.Entries)
                {
                    string n = e.FullName.Replace('\\', '/');
                    if (!n.StartsWith("profiles/")) continue;
                    string rest = n.Substring("profiles/".Length);
                    int slash = rest.IndexOf('/');
                    if (slash <= 0) continue;
                    string p = rest.Substring(0, slash);
                    if (!names.Contains(p)) names.Add(p);
                }
            }
            names.Sort(delegate(string a, string b)
            {
                if (string.Equals(a, "Default", StringComparison.OrdinalIgnoreCase)) return -1;
                if (string.Equals(b, "Default", StringComparison.OrdinalIgnoreCase)) return 1;
                return string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
            });
            return names;
        }

        public static bool ZipHasRegistration(string zipPath, string profileName)
        {
            string target = "profiles/" + profileName + "/_registration/Preferences";
            using (FileStream fs = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (ZipArchive zip = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                foreach (ZipArchiveEntry e in zip.Entries)
                    if (string.Equals(e.FullName.Replace('\\', '/'), target, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        public static BackupInfoView ReadBackupInfo(string zipPath)
        {
            BackupInfoView v = new BackupInfoView();
            using (FileStream fs = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (ZipArchive zip = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                ZipArchiveEntry info = null;
                foreach (ZipArchiveEntry e in zip.Entries)
                {
                    string n = e.FullName.Replace('\\', '/');
                    if (string.Equals(n, "backup-info.json", StringComparison.OrdinalIgnoreCase)) { info = e; break; }
                    if (n.StartsWith("profiles/")) { v.Profiles.Add(n); }
                }
                if (info == null) throw new Exception("不是有效的备份文件（缺少 backup-info.json）");
                string text;
                using (Stream s = info.Open())
                using (StreamReader sr = new StreamReader(s, Encoding.UTF8))
                    text = sr.ReadToEnd();
                string s1;
                s1 = ReadJsonStringField(text, "createdAt"); if (s1 != null) v.CreatedAt = s1;
                s1 = ReadJsonStringField(text, "computer"); if (s1 != null) v.Computer = s1;
                s1 = ReadJsonStringField(text, "sourceBrowser"); if (s1 != null) v.SourceBrowser = s1;
                Match m = Regex.Match(text, "\"totalExtensions\"\\s*:\\s*(\\d+)");
                if (m.Success) int.TryParse(m.Groups[1].Value, out v.TotalExtensions);
                m = Regex.Match(text, "\"includeExtensionFiles\"\\s*:\\s*(true|false)");
                if (m.Success) v.IncludeExtensionFiles = m.Groups[1].Value == "true";
            }
            v.Profiles = GetZipProfiles(zipPath);
            if (v.Profiles.Count > 0) v.HasRegistration = ZipHasRegistration(zipPath, v.Profiles[0]);
            return v;
        }

        // ------------------------------------------------------------------
        // 恢复
        // ------------------------------------------------------------------

        private static void CopyDirectory(string srcDir, string dstDir)
        {
            Directory.CreateDirectory(dstDir);
            foreach (string dir in Directory.GetDirectories(srcDir, "*", SearchOption.AllDirectories))
            {
                string rel = dir.Substring(srcDir.Length).TrimStart('\\');
                Directory.CreateDirectory(Path.Combine(dstDir, rel));
            }
            foreach (string file in Directory.GetFiles(srcDir, "*", SearchOption.AllDirectories))
            {
                string rel = file.Substring(srcDir.Length).TrimStart('\\');
                string dst = Path.Combine(dstDir, rel);
                string parent = Path.GetDirectoryName(dst);
                if (!Directory.Exists(parent)) Directory.CreateDirectory(parent);
                File.Copy(file, dst, true);
            }
        }

        private static void ReplaceDirectory(string srcDir, string dstDir)
        {
            if (Directory.Exists(dstDir)) Directory.Delete(dstDir, true);
            CopyDirectory(srcDir, dstDir);
        }

        private static string GetPreRestoreDir()
        {
            string baseDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BrowserExtBackup");
            string d = Path.Combine(baseDir, "pre-restore");
            if (!Directory.Exists(d)) Directory.CreateDirectory(d);
            return d;
        }

        private static string CreateSafetyZip(string targetProfileDir, string targetProfile)
        {
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            string zipPath = Path.Combine(GetPreRestoreDir(), "pre-restore_" + targetProfile + "_" + stamp + ".zip");
            List<FileEntry> files = new List<FileEntry>();
            List<string> w = new List<string>();
            AddProfileFiles(targetProfileDir, targetProfile, false, true, files, w);
            if (files.Count == 0) return null;
            using (FileStream fs = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (ZipArchive zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                string info = "{\n  \"format\": \"" + FormatName + "\",\n  \"formatVersion\": 2,\n  \"app\": \"浏览器扩展备份工具\",\n  \"appVersion\": \"" + AppVersion + "\",\n  \"createdAt\": \"" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\",\n  \"computer\": \"" + JsonEscape(Environment.MachineName) + "\",\n  \"sourceBrowser\": \"恢复前保险备份\",\n  \"includeExtensionFiles\": false,\n  \"totalExtensions\": 0,\n  \"profiles\": []\n}\n";
                AddTextEntry(zip, "backup-info.json", info);
                foreach (FileEntry fe in files)
                {
                    try
                    {
                        ZipArchiveEntry e = zip.CreateEntry(fe.EntryName, CompressionLevel.Optimal);
                        using (Stream outS = e.Open())
                        using (FileStream inS = new FileStream(fe.SourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                        {
                            byte[] buf = new byte[65536]; int n;
                            while ((n = inS.Read(buf, 0, buf.Length)) > 0) outS.Write(buf, 0, n);
                        }
                    }
                    catch { }
                }
            }
            return zipPath;
        }

        private static bool ManualDirHasManifestKey(string dir)
        {
            try
            {
                string mp = Path.Combine(dir, "manifest.json");
                if (!File.Exists(mp)) return false;
                string json = File.ReadAllText(mp, Encoding.UTF8);
                return Regex.IsMatch(json, "\"key\"\\s*:\\s*\"[^\"]+\"");
            }
            catch { return false; }
        }

        /// <summary>
        /// 无 manifest key 的手动扩展 ID 由绝对路径散列得到；恢复目录变化后把按旧 ID 存放的
        /// chrome.storage 目录与 IndexedDB 目录迁移到新 ID。
        /// </summary>
        private static void RenameExtensionDataForRemap(string targetProfileDir, string oldId, string newId, List<string> warnings)
        {
            if (string.IsNullOrEmpty(oldId) || string.IsNullOrEmpty(newId) || string.Equals(oldId, newId, StringComparison.OrdinalIgnoreCase))
                return;
            foreach (string d in PerIdDataDirs)
            {
                string oldDir = Path.Combine(Path.Combine(targetProfileDir, d), oldId);
                string newDir = Path.Combine(Path.Combine(targetProfileDir, d), newId);
                if (!Directory.Exists(oldDir)) continue;
                try
                {
                    if (Directory.Exists(newDir)) Directory.Delete(newDir, true);
                    Directory.Move(oldDir, newDir);
                }
                catch (Exception ex)
                {
                    warnings.Add("迁移扩展存储目录失败（" + d + "）：" + ex.Message);
                }
            }
            string idb = Path.Combine(targetProfileDir, "IndexedDB");
            if (!Directory.Exists(idb)) return;
            string oldPrefix = "chrome-extension_" + oldId + "_";
            try
            {
                foreach (string sub in Directory.GetDirectories(idb))
                {
                    string name = Path.GetFileName(sub);
                    if (!name.StartsWith(oldPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                    string newName = "chrome-extension_" + newId + "_" + name.Substring(oldPrefix.Length);
                    string dest = Path.Combine(idb, newName);
                    try
                    {
                        if (Directory.Exists(dest)) Directory.Delete(dest, true);
                        Directory.Move(sub, dest);
                    }
                    catch (Exception ex)
                    {
                        warnings.Add("迁移 IndexedDB 目录失败：" + ex.Message);
                    }
                }
            }
            catch (Exception ex) { warnings.Add("枚举 IndexedDB 目录失败：" + ex.Message); }
        }

        private static void RemapStateIds(List<ExtensionStateInfo> states, List<ManualExtensionInfo> manual)
        {
            if (states == null || states.Count == 0 || manual == null || manual.Count == 0) return;
            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (ManualExtensionInfo m in manual)
            {
                if (m == null) continue;
                if (!string.IsNullOrEmpty(m.TargetId) && !string.Equals(m.Id, m.TargetId, StringComparison.OrdinalIgnoreCase))
                    map[m.Id] = m.TargetId;
            }
            if (map.Count == 0) return;
            foreach (ExtensionStateInfo st in states)
            {
                string nid;
                if (st != null && !string.IsNullOrEmpty(st.Id) && map.TryGetValue(st.Id, out nid)) st.Id = nid;
            }
        }

        public static RestoreResult Restore(RestoreOptions opt)
        {
            if (!File.Exists(opt.ZipPath)) throw new Exception("找不到备份文件：" + opt.ZipPath);
            if (string.IsNullOrEmpty(opt.TargetUserDataDir)) throw new Exception("未指定目标浏览器数据目录");
            if (string.IsNullOrEmpty(opt.TargetProfile)) opt.TargetProfile = "Default";

            RestoreResult result = new RestoreResult();
            string manualRegDetail = "";
            if (opt.Progress != null) opt.Progress("正在读取备份信息…", 3);

            List<string> zipProfiles = GetZipProfiles(opt.ZipPath);
            if (zipProfiles.Count == 0) throw new Exception("不是有效的备份文件（缺少 profiles 目录）");
            string srcProfile = opt.SourceProfile;
            if (string.IsNullOrEmpty(srcProfile) || !zipProfiles.Contains(srcProfile))
            {
                srcProfile = zipProfiles.Contains("Default") ? "Default" : zipProfiles[0];
            }
            bool hasReg = ZipHasRegistration(opt.ZipPath, srcProfile);
            result.RegistrationPresent = hasReg;

            string targetProfileDir = Path.Combine(opt.TargetUserDataDir, opt.TargetProfile);
            result.TargetProfileDir = targetProfileDir;
            if (!Directory.Exists(targetProfileDir)) Directory.CreateDirectory(targetProfileDir);

            // 1. 保险备份
            if (opt.Progress != null) opt.Progress("正在为当前扩展数据创建保险备份…", 8);
            try
            {
                result.SafetyZip = CreateSafetyZip(targetProfileDir, opt.TargetProfile);
            }
            catch (Exception ex)
            {
                result.Warnings.Add("保险备份失败：" + ex.Message);
            }

            string tempRoot = Path.Combine(Path.GetTempPath(), "BrowserExtBackup_" + Guid.NewGuid().ToString("N"));
            string stage = Path.Combine(tempRoot, "stage");
            Directory.CreateDirectory(stage);
            try
            {
                // 2. 解压到临时目录
                if (opt.Progress != null) opt.Progress("正在解压备份…", 12);
                string prefix = "profiles/" + srcProfile + "/";
                using (FileStream fs = new FileStream(opt.ZipPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (ZipArchive zip = new ZipArchive(fs, ZipArchiveMode.Read))
                {
                    long totalCompressed = 0;
                    foreach (ZipArchiveEntry e in zip.Entries)
                    {
                        string n = e.FullName.Replace('\\', '/');
                        if (n.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && !n.EndsWith("/")) totalCompressed += e.Length;
                    }
                    long done = 0;
                    int lastPct = -1;
                    string stageFull = Path.GetFullPath(stage);
                    foreach (ZipArchiveEntry e in zip.Entries)
                    {
                        string n = e.FullName.Replace('\\', '/');
                        if (!n.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                        if (n.EndsWith("/")) continue;
                        string rel = n.Substring(prefix.Length);
                        if (rel.Length == 0) continue;
                        string dst = Path.GetFullPath(Path.Combine(stage, rel.Replace('/', Path.DirectorySeparatorChar)));
                        if (!dst.StartsWith(stageFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                        {
                            result.Warnings.Add("跳过异常路径：" + n);
                            continue;
                        }
                        string parent = Path.GetDirectoryName(dst);
                        if (!Directory.Exists(parent)) Directory.CreateDirectory(parent);
                        using (Stream inS = e.Open())
                        using (FileStream outS = new FileStream(dst, FileMode.Create, FileAccess.Write, FileShare.None))
                        {
                            byte[] buf = new byte[65536]; int r;
                            while ((r = inS.Read(buf, 0, buf.Length)) > 0) outS.Write(buf, 0, r);
                        }
                        done += e.Length;
                        int pct = totalCompressed <= 0 ? 45 : (int)(12 + 38.0 * done / totalCompressed);
                        if (pct > 50) pct = 50;
                        if (opt.Progress != null && pct != lastPct) { lastPct = pct; opt.Progress("正在解压备份…", pct); }
                    }
                }

                // 2.1 读取备份中的手动扩展清单与源 Secure Preferences（用于补全注册信息）
                List<ManualExtensionInfo> manual = new List<ManualExtensionInfo>();
                string srcSpfText = null;
                try
                {
                    string srcSpfPath = Path.Combine(stage, "_registration", "Secure Preferences");
                    if (File.Exists(srcSpfPath)) srcSpfText = File.ReadAllText(srcSpfPath, Encoding.UTF8);
                    string manualJsonPath = Path.Combine(stage, "manual-extensions.json");
                    if (File.Exists(manualJsonPath))
                        manual = ChromePrefIntegrity.ParseManualExtensionsJson(File.ReadAllText(manualJsonPath, Encoding.UTF8));
                    else if (!string.IsNullOrEmpty(srcSpfText))
                        manual = ChromePrefIntegrity.ReadManualExtensionsFromSpfJson(srcSpfText, null); // 兼容旧备份
                }
                catch (Exception ex) { result.Warnings.Add("读取备份中的手动扩展清单失败：" + ex.Message); }

                // 3. 应用扩展数据
                if (opt.Progress != null) opt.Progress("正在恢复扩展数据…", 55);
                int step = 0;

                // 3.1 整目录替换
                foreach (string d in WholeDataDirs)
                {
                    string s = Path.Combine(stage, d);
                    if (Directory.Exists(s))
                    {
                        ReplaceDirectory(s, Path.Combine(targetProfileDir, d));
                        result.DataGroups++;
                    }
                    step++;
                    if (opt.Progress != null) opt.Progress("正在恢复扩展数据：" + d, 55 + step * 2);
                }

                // 3.2 按扩展 ID 合并
                foreach (string d in PerIdDataDirs)
                {
                    string s = Path.Combine(stage, d);
                    if (!Directory.Exists(s)) continue;
                    string td = Path.Combine(targetProfileDir, d);
                    if (!Directory.Exists(td)) Directory.CreateDirectory(td);
                    foreach (string sub in Directory.GetDirectories(s))
                    {
                        string name = Path.GetFileName(sub);
                        ReplaceDirectory(sub, Path.Combine(td, name));
                        result.StorageIds++;
                    }
                    result.DataGroups++;
                }

                // 3.3 IndexedDB（仅扩展专属）
                string sIdb = Path.Combine(stage, "IndexedDB");
                if (Directory.Exists(sIdb))
                {
                    string tIdb = Path.Combine(targetProfileDir, "IndexedDB");
                    if (!Directory.Exists(tIdb)) Directory.CreateDirectory(tIdb);
                    foreach (string sub in Directory.GetDirectories(sIdb))
                    {
                        string name = Path.GetFileName(sub);
                        if (!name.StartsWith("chrome-extension_", StringComparison.OrdinalIgnoreCase)) continue;
                        ReplaceDirectory(sub, Path.Combine(tIdb, name));
                        result.DataGroups++;
                    }
                }

                // 3.4 扩展程序本体
                if (opt.Progress != null) opt.Progress("正在恢复扩展程序文件…", 72);
                string sExt = Path.Combine(stage, "Extensions");
                if (Directory.Exists(sExt))
                {
                    string tExt = Path.Combine(targetProfileDir, "Extensions");
                    if (!Directory.Exists(tExt)) Directory.CreateDirectory(tExt);
                    string[] idDirs = Directory.GetDirectories(sExt);
                    int doneIds = 0;
                    foreach (string idDir in idDirs)
                    {
                        string id = Path.GetFileName(idDir);
                        foreach (string verDir in Directory.GetDirectories(idDir))
                        {
                            string ver = Path.GetFileName(verDir);
                            ReplaceDirectory(verDir, Path.Combine(Path.Combine(tExt, id), ver));
                            result.ExtensionsCopied++;
                        }
                        doneIds++;
                        if (opt.Progress != null && idDirs.Length > 0)
                            opt.Progress("正在恢复扩展程序文件（" + doneIds + "/" + idDirs.Length + "）…", 72 + (int)(18.0 * doneIds / idDirs.Length));
                    }
                }

                // 3.4.1 手动安装 / 解压加载的扩展文件
                if (manual.Count > 0)
                {
                    if (opt.Progress != null) opt.Progress("正在恢复手动安装的扩展…", 91);
                    string tUnpacked = Path.GetFullPath(Path.Combine(targetProfileDir, "UnpackedExtensions"));
                    Directory.CreateDirectory(tUnpacked);
                    string tUnpackedPrefix = tUnpacked.EndsWith("\\") ? tUnpacked : tUnpacked + "\\";
                    foreach (ManualExtensionInfo m in manual)
                    {
                        if (m == null || string.IsNullOrEmpty(m.Id)) continue;
                        string name = string.IsNullOrEmpty(m.Name) ? m.Id : m.Name;
                        string dest = "";
                        if (m.Internal)
                        {
                            string rel = (m.UnpackedRel ?? "").Replace('/', '\\').TrimStart('\\');
                            if (rel.Length > 0)
                            {
                                try
                                {
                                    string candidate = Path.GetFullPath(Path.Combine(tUnpacked, rel));
                                    if (!candidate.StartsWith(tUnpackedPrefix, StringComparison.OrdinalIgnoreCase))
                                        result.Warnings.Add("跳过异常的手动扩展路径：" + name);
                                    else if (Directory.Exists(candidate)) dest = candidate;
                                    else result.Warnings.Add("备份中缺少手动扩展「" + name + "」的目录：" + rel);
                                }
                                catch (Exception ex) { result.Warnings.Add("恢复手动扩展「" + name + "」失败：" + ex.Message); }
                            }
                        }
                        else
                        {
                            string bundleStage = Path.Combine(stage, "UnpackedExtensionFiles", m.Id);
                            if (Directory.Exists(bundleStage))
                            {
                                try
                                {
                                    dest = Path.GetFullPath(Path.Combine(tUnpacked, m.Id));
                                    ReplaceDirectory(bundleStage, dest);
                                }
                                catch (Exception ex)
                                {
                                    result.Warnings.Add("恢复手动扩展「" + name + "」文件失败：" + ex.Message);
                                    dest = "";
                                }
                            }
                            else
                            {
                                result.Warnings.Add("备份中未包含手动扩展「" + name + "」的文件（可能是旧版备份）");
                            }
                        }
                        if (string.IsNullOrEmpty(dest) || !Directory.Exists(dest)) continue;

                        m.TargetPath = dest;
                        bool hasKey = ManualDirHasManifestKey(dest);
                        if (hasKey) m.TargetId = m.Id;
                        else m.TargetId = ChromePrefIntegrity.ChromePathExtensionId(dest);
                        if (string.IsNullOrEmpty(m.TargetId)) m.TargetId = m.Id;
                        if (!string.Equals(m.TargetId, m.Id, StringComparison.OrdinalIgnoreCase))
                            RenameExtensionDataForRemap(targetProfileDir, m.Id, m.TargetId, result.Warnings);
                        result.ManualExtensionsRestored++;
                    }
                }

                // 3.5 扩展注册信息（Preferences / Secure Preferences）与扩展开关状态
                List<ExtensionStateInfo> extStates = new List<ExtensionStateInfo>();
                try
                {
                    string stateJsonPath = Path.Combine(stage, "extension-states.json");
                    if (File.Exists(stateJsonPath))
                        extStates = ChromePrefIntegrity.ParseExtensionStatesJson(File.ReadAllText(stateJsonPath, new UTF8Encoding(false)));
                    else
                    {
                        string srcSpfPath = Path.Combine(stage, "_registration", "Secure Preferences");
                        if (File.Exists(srcSpfPath))
                            extStates = ChromePrefIntegrity.ReadExtensionStatesFromSpfJson(File.ReadAllText(srcSpfPath, new UTF8Encoding(false)));
                    }
                }
                catch (Exception ex) { result.Warnings.Add("读取备份中的扩展开关状态失败：" + ex.Message); }
                // 无 key 的手动扩展目录变化后 ID 会改变，同步把开关状态映射到新 ID
                RemapStateIds(extStates, manual);

                if (opt.RestoreRegistration)
                {
                    string sReg = Path.Combine(stage, "_registration");
                    if (Directory.Exists(sReg))
                    {
                        // 在覆盖前先记录目标机现有配置的校验样本，用来确认本机浏览器签名种子
                        List<MacValidationSample> oldSamples = null;
                        try { oldSamples = ChromePrefIntegrity.CaptureValidationSamples(targetProfileDir); } catch { }
                        bool any = false;
                        foreach (string f in new string[] { "Preferences", "Secure Preferences" })
                        {
                            string sf = Path.Combine(sReg, f);
                            if (File.Exists(sf))
                            {
                                File.Copy(sf, Path.Combine(targetProfileDir, f), true);
                                any = true;
                            }
                        }
                        result.RegistrationRestored = any;
                        if (any && File.Exists(Path.Combine(targetProfileDir, "Secure Preferences")))
                        {
                            if (opt.Progress != null) opt.Progress("正在恢复手动扩展与扩展开关状态…", 92);
                            // 手动扩展：更新路径 / 迁移无 key 扩展的 ID / 补写注册信息
                            if (manual.Count > 0)
                            {
                                int mremap;
                                string mdetail;
                                ChromePrefIntegrity.ApplyManualExtensionsToProfile(targetProfileDir, manual, srcSpfText,
                                    out mremap, out mdetail, result.Warnings);
                                manualRegDetail = mdetail ?? "";
                            }
                            if (extStates.Count > 0)
                            {
                                int matched, changed;
                                string stateDetail;
                                changed = ChromePrefIntegrity.ApplyExtensionStatesToProfile(targetProfileDir, extStates, out matched, out stateDetail);
                                result.ExtensionStatesRestored = matched;
                                result.StateDetail = stateDetail ?? "";
                            }
                            string detail;
                            bool ok = ChromePrefIntegrity.ReforgeProfile(targetProfileDir, opt.BrowserExePath, oldSamples, out detail);
                            result.PermissionsReforged = ok;
                            result.PermissionDetail = detail ?? "";
                            if (!ok) result.Warnings.Add("扩展权限自动修复失败：" + detail);
                        }
                    }
                    else if (manual.Count > 0)
                    {
                        result.Warnings.Add("备份不含注册信息，手动扩展仅恢复了文件，需在浏览器中手动加载或使用包含注册信息的备份");
                    }
                }
                else
                {
                    // 仅恢复扩展数据模式：不改其它浏览器偏好；写入手动扩展注册、同步扩展开关状态并重算校验
                    string spfPath = Path.Combine(targetProfileDir, "Secure Preferences");
                    List<MacValidationSample> oldSamples = null;
                    try { oldSamples = ChromePrefIntegrity.CaptureValidationSamples(targetProfileDir); } catch { }
                    int manualChanged = 0;
                    if (manual.Count > 0 && File.Exists(spfPath))
                    {
                        if (opt.Progress != null) opt.Progress("正在写入手动扩展注册信息…", 93);
                        int mremap;
                        string mdetail;
                        manualChanged = ChromePrefIntegrity.ApplyManualExtensionsToProfile(targetProfileDir, manual, srcSpfText,
                            out mremap, out mdetail, result.Warnings);
                        manualRegDetail = mdetail ?? "";
                    }
                    int stateChanged = 0;
                    if (extStates.Count > 0 && File.Exists(spfPath))
                    {
                        if (opt.Progress != null) opt.Progress("正在恢复扩展开关状态…", 94);
                        int matched, changed;
                        string stateDetail;
                        changed = ChromePrefIntegrity.ApplyExtensionStatesToProfile(targetProfileDir, extStates, out matched, out stateDetail);
                        result.ExtensionStatesRestored = matched;
                        result.StateDetail = stateDetail ?? "";
                        stateChanged = changed;
                    }
                    if ((manualChanged > 0 || stateChanged > 0) && File.Exists(spfPath))
                    {
                        string detail;
                        bool ok = ChromePrefIntegrity.ReforgeProfile(targetProfileDir, opt.BrowserExePath, oldSamples, out detail);
                        if (!ok) result.Warnings.Add("手动扩展/扩展开关状态已写入，但重新签名失败：" + detail);
                    }
                }
            }
            catch (Exception ex)
            {
                throw new Exception("恢复过程失败：" + ex.Message);
            }
            finally
            {
                try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true); } catch { }
            }

            if (result.ManualExtensionsRestored > 0 || !string.IsNullOrEmpty(manualRegDetail))
            {
                StringBuilder mb = new StringBuilder();
                mb.Append("已恢复手动扩展文件 " + result.ManualExtensionsRestored + " 个");
                if (!string.IsNullOrEmpty(manualRegDetail)) mb.Append("；" + manualRegDetail);
                result.ManualExtensionDetail = mb.ToString();
            }
            if (opt.Progress != null) opt.Progress("恢复完成", 100);
            return result;
        }

        /// <summary>
        /// 只从备份中重新应用扩展权限字段并重算校验，不覆盖目标机现有扩展数据。
        /// 用于完整恢复后浏览器已重置权限、又不想重新恢复整份配置的场景。
        /// </summary>
        public static PermissionRepairResult RepairPermissions(RestoreOptions opt)
        {
            if (!File.Exists(opt.ZipPath)) throw new Exception("找不到备份文件：" + opt.ZipPath);
            if (string.IsNullOrEmpty(opt.TargetUserDataDir)) throw new Exception("未指定目标浏览器数据目录");
            if (string.IsNullOrEmpty(opt.TargetProfile)) opt.TargetProfile = "Default";
            string targetProfileDir = Path.Combine(opt.TargetUserDataDir, opt.TargetProfile);
            if (!File.Exists(Path.Combine(targetProfileDir, "Secure Preferences")))
                throw new Exception("目标配置中找不到 Secure Preferences：" + targetProfileDir);

            List<string> zipProfiles = GetZipProfiles(opt.ZipPath);
            if (zipProfiles.Count == 0) throw new Exception("不是有效的备份文件（缺少 profiles 目录）");
            string srcProfile = opt.SourceProfile;
            if (string.IsNullOrEmpty(srcProfile) || !zipProfiles.Contains(srcProfile))
                srcProfile = zipProfiles.Contains("Default") ? "Default" : zipProfiles[0];
            if (!ZipHasRegistration(opt.ZipPath, srcProfile))
                throw new Exception("备份中不含注册信息（Secure Preferences），无法修复扩展权限；请选择创建备份时未关闭“注册信息”的备份文件。");

            if (opt.Progress != null) opt.Progress("正在读取备份中的扩展权限…", 15);
            string sourceSpf = null;
            string entryName = "profiles/" + srcProfile + "/_registration/Secure Preferences";
            using (FileStream fs = new FileStream(opt.ZipPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (ZipArchive zip = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                foreach (ZipArchiveEntry e in zip.Entries)
                {
                    string n = e.FullName.Replace('\\', '/');
                    if (string.Equals(n, entryName, StringComparison.OrdinalIgnoreCase))
                    {
                        using (Stream s = e.Open())
                        using (StreamReader sr = new StreamReader(s, new UTF8Encoding(false), true))
                            sourceSpf = sr.ReadToEnd();
                        break;
                    }
                }
            }
            if (sourceSpf == null) throw new Exception("备份中没有找到：" + entryName);

            List<MacValidationSample> samples = ChromePrefIntegrity.CaptureValidationSamples(targetProfileDir);
            if (opt.Progress != null) opt.Progress("正在修复扩展权限并重新签名…", 65);
            PermissionRepairResult res = new PermissionRepairResult();
            bool reforged;
            string detail;
            string safety;
            res.ExtensionsUpdated = ChromePrefIntegrity.ApplyPermissionsFromBackup(sourceSpf, targetProfileDir, opt.BrowserExePath,
                samples, out reforged, out detail, out safety, res.Warnings);
            res.PermissionsReforged = reforged;
            res.PermissionDetail = detail ?? "";
            res.SafetyBackup = safety ?? "";
            if (opt.Progress != null) opt.Progress("扩展权限修复完成", 100);
            return res;
        }
    }
}