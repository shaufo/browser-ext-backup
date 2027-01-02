using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace BrowserExtBackup
{
    /// <summary>
    /// 处理 Chrome / Edge 的 Secure Preferences 完整性校验（legacy HMAC）。
    /// 换电脑恢复后 Windows 用户 SID 变化，原有 MAC 会失效，浏览器会把扩展权限重置为默认值。
    /// 这里在目标电脑按新的 SID 重算 MAC，并移除新版的 *_encrypted_hash，让浏览器自动回退到 legacy MAC 校验。
    /// </summary>
    public class MacValidationSample
    {
        public string Path;
        public string JsonValue;
        public string Mac;
    }

    public class ExtensionStateInfo
    {
        public string Id;
        public bool Enabled = true;
        public bool HasLegacyState;
        public int LegacyState = 1;
        public List<int> DisableReasons = new List<int>();
    }

    /// <summary>
    /// 手动安装 / 解压加载的扩展（chrome://extensions 的“加载已解压的扩展程序”）。
    /// </summary>
    public class ManualExtensionInfo
    {
        public string Id = "";
        public string Name = "";
        public string Version = "";
        public int Location = 4;
        public string OriginalPath = "";
        public bool Internal;          // 源目录位于配置文件 UnpackedExtensions 内（已随整目录备份）
        public string UnpackedRel = ""; // Internal 时相对于 UnpackedExtensions 的子路径
        public bool HasBundle;         // 外部源目录已打包到 UnpackedExtensionFiles/&lt;id&gt;/
        public bool HasKey;            // manifest 含 key，扩展 ID 与路径无关
        public string BundleDir = "";  // 压缩包内的打包目录（相对 profile）
        public string TargetPath = ""; // 恢复时：目标机上的实际目录
        public string TargetId = "";   // 恢复时：目标机上的扩展 ID（无 key 时随路径变化）
    }

    internal enum JKind { Null, Bool, Number, String, Array, Object }

    internal class JProp
    {
        public string Key;
        public JNode Value;
        public JProp(string k, JNode v) { Key = k; Value = v; }
    }

    internal class JNode
    {
        public JKind Kind;
        public string Str;
        public bool BoolVal;
        public List<JNode> Items;
        public List<JProp> Props;

        public static JNode Null() { JNode n = new JNode(); n.Kind = JKind.Null; return n; }
        public static JNode Bool(bool b) { JNode n = new JNode(); n.Kind = JKind.Bool; n.BoolVal = b; return n; }
        public static JNode Number(string raw) { JNode n = new JNode(); n.Kind = JKind.Number; n.Str = raw; return n; }
        public static JNode String(string s) { JNode n = new JNode(); n.Kind = JKind.String; n.Str = s; return n; }
        public static JNode Array() { JNode n = new JNode(); n.Kind = JKind.Array; n.Items = new List<JNode>(); return n; }
        public static JNode Object() { JNode n = new JNode(); n.Kind = JKind.Object; n.Props = new List<JProp>(); return n; }

        public JNode Clone()
        {
            JNode c = new JNode();
            c.Kind = Kind;
            c.Str = Str;
            c.BoolVal = BoolVal;
            if (Kind == JKind.Array)
            {
                c.Items = new List<JNode>();
                foreach (JNode it in Items) c.Items.Add(it.Clone());
            }
            else if (Kind == JKind.Object)
            {
                c.Props = new List<JProp>();
                foreach (JProp p in Props) c.Props.Add(new JProp(p.Key, p.Value.Clone()));
            }
            return c;
        }

        public JNode GetProp(string key)
        {
            if (Kind != JKind.Object) return null;
            foreach (JProp p in Props) if (p.Key == key) return p.Value;
            return null;
        }

        public void SetProp(string key, JNode value)
        {
            if (Kind != JKind.Object) return;
            foreach (JProp p in Props)
            {
                if (p.Key == key) { p.Value = value; return; }
            }
            Props.Add(new JProp(key, value));
        }

        public bool RemoveProp(string key)
        {
            if (Kind != JKind.Object) return false;
            for (int i = 0; i < Props.Count; i++)
            {
                if (Props[i].Key == key) { Props.RemoveAt(i); return true; }
            }
            return false;
        }
    }

    internal static class MiniJson
    {
        public static JNode Parse(string text)
        {
            if (text == null) throw new Exception("JSON 内容为空");
            int i = 0;
            if (text.Length > 0 && text[0] == '\uFEFF') i = 1;
            SkipWs(text, ref i);
            JNode n = ParseValue(text, ref i);
            SkipWs(text, ref i);
            if (i != text.Length) throw new Exception("JSON 末尾存在多余内容");
            return n;
        }

        private static void SkipWs(string s, ref int i)
        {
            while (i < s.Length)
            {
                char c = s[i];
                if (c == ' ' || c == '\t' || c == '\r' || c == '\n') i++;
                else break;
            }
        }

        private static JNode ParseValue(string s, ref int i)
        {
            if (i >= s.Length) throw new Exception("JSON 意外结束");
            char c = s[i];
            if (c == '{') return ParseObject(s, ref i);
            if (c == '[') return ParseArray(s, ref i);
            if (c == '"') return JNode.String(ParseString(s, ref i));
            if (c == 't' && Match(s, i, "true")) { i += 4; return JNode.Bool(true); }
            if (c == 'f' && Match(s, i, "false")) { i += 5; return JNode.Bool(false); }
            if (c == 'n' && Match(s, i, "null")) { i += 4; return JNode.Null(); }
            if (c == '-' || (c >= '0' && c <= '9')) return ParseNumber(s, ref i);
            throw new Exception("JSON 非法字符位置 " + i);
        }

        private static bool Match(string s, int i, string lit)
        {
            if (i + lit.Length > s.Length) return false;
            return string.CompareOrdinal(s, i, lit, 0, lit.Length) == 0;
        }

        private static JNode ParseObject(string s, ref int i)
        {
            JNode obj = JNode.Object();
            i++; // {
            SkipWs(s, ref i);
            if (i < s.Length && s[i] == '}') { i++; return obj; }
            while (true)
            {
                SkipWs(s, ref i);
                if (i >= s.Length || s[i] != '"') throw new Exception("JSON 对象缺少键");
                string key = ParseString(s, ref i);
                SkipWs(s, ref i);
                if (i >= s.Length || s[i] != ':') throw new Exception("JSON 对象缺少冒号");
                i++;
                SkipWs(s, ref i);
                JNode val = ParseValue(s, ref i);
                obj.SetProp(key, val);
                SkipWs(s, ref i);
                if (i >= s.Length) throw new Exception("JSON 对象未结束");
                if (s[i] == ',') { i++; continue; }
                if (s[i] == '}') { i++; break; }
                throw new Exception("JSON 对象非法分隔符");
            }
            return obj;
        }

        private static JNode ParseArray(string s, ref int i)
        {
            JNode arr = JNode.Array();
            i++; // [
            SkipWs(s, ref i);
            if (i < s.Length && s[i] == ']') { i++; return arr; }
            while (true)
            {
                SkipWs(s, ref i);
                arr.Items.Add(ParseValue(s, ref i));
                SkipWs(s, ref i);
                if (i >= s.Length) throw new Exception("JSON 数组未结束");
                if (s[i] == ',') { i++; continue; }
                if (s[i] == ']') { i++; break; }
                throw new Exception("JSON 数组非法分隔符");
            }
            return arr;
        }

        private static string ParseString(string s, ref int i)
        {
            StringBuilder sb = new StringBuilder();
            i++; // opening quote
            while (i < s.Length)
            {
                char c = s[i++];
                if (c == '"') return sb.ToString();
                if (c != '\\') { sb.Append(c); continue; }
                if (i >= s.Length) break;
                char e = s[i++];
                switch (e)
                {
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        if (i + 4 > s.Length) throw new Exception("JSON Unicode 转义不完整");
                        string hex = s.Substring(i, 4);
                        i += 4;
                        sb.Append((char)Convert.ToInt32(hex, 16));
                        break;
                    default: throw new Exception("JSON 非法转义字符");
                }
            }
            throw new Exception("JSON 字符串未结束");
        }

        private static JNode ParseNumber(string s, ref int i)
        {
            int start = i;
            if (s[i] == '-') i++;
            while (i < s.Length && s[i] >= '0' && s[i] <= '9') i++;
            if (i < s.Length && s[i] == '.')
            {
                i++;
                while (i < s.Length && s[i] >= '0' && s[i] <= '9') i++;
            }
            if (i < s.Length && (s[i] == 'e' || s[i] == 'E'))
            {
                i++;
                if (i < s.Length && (s[i] == '+' || s[i] == '-')) i++;
                while (i < s.Length && s[i] >= '0' && s[i] <= '9') i++;
            }
            return JNode.Number(s.Substring(start, i - start));
        }

        public static string Serialize(JNode n, bool cleanEmpty)
        {
            StringBuilder sb = new StringBuilder();
            WriteNode(sb, n, cleanEmpty);
            // 与 Chrome 的 base::JSONWriter 行为保持一致：仅转义 '<'，不转义 '>'
            return sb.ToString().Replace("<", "\\u003C");
        }

        private static bool IsEmptyContainerAfterClean(JNode n, bool cleanEmpty)
        {
            if (!cleanEmpty) return false;
            return (n.Kind == JKind.Object && n.Props.Count == 0) || (n.Kind == JKind.Array && n.Items.Count == 0);
        }

        private static bool ShouldDrop(JNode n, bool cleanEmpty)
        {
            if (!cleanEmpty) return false;
            return n.Kind == JKind.Null || IsEmptyContainerAfterClean(n, cleanEmpty);
        }

        private static void WriteNode(StringBuilder sb, JNode n, bool cleanEmpty)
        {
            switch (n.Kind)
            {
                case JKind.Null: sb.Append("null"); break;
                case JKind.Bool: sb.Append(n.BoolVal ? "true" : "false"); break;
                case JKind.Number: sb.Append(n.Str); break;
                case JKind.String: WriteString(sb, n.Str); break;
                case JKind.Array:
                    sb.Append('[');
                    bool firstA = true;
                    foreach (JNode it in n.Items)
                    {
                        // cleanEmpty 下递归判断子节点是否为空
                        if (cleanEmpty)
                        {
                            if (it.Kind == JKind.Null) continue;
                            JNode tmp = CleanClone(it);
                            if (IsEmptyContainerAfterClean(tmp, true)) continue;
                            if (!firstA) sb.Append(',');
                            firstA = false;
                            WriteNode(sb, it, true);
                        }
                        else
                        {
                            if (!firstA) sb.Append(',');
                            firstA = false;
                            WriteNode(sb, it, false);
                        }
                    }
                    sb.Append(']');
                    break;
                case JKind.Object:
                    sb.Append('{');
                    bool firstO = true;
                    foreach (JProp p in n.Props)
                    {
                        if (cleanEmpty)
                        {
                            if (p.Value.Kind == JKind.Null) continue;
                            JNode tmp = CleanClone(p.Value);
                            if (IsEmptyContainerAfterClean(tmp, true)) continue;
                            if (!firstO) sb.Append(',');
                            firstO = false;
                            WriteString(sb, p.Key);
                            sb.Append(':');
                            WriteNode(sb, p.Value, true);
                        }
                        else
                        {
                            if (!firstO) sb.Append(',');
                            firstO = false;
                            WriteString(sb, p.Key);
                            sb.Append(':');
                            WriteNode(sb, p.Value, false);
                        }
                    }
                    sb.Append('}');
                    break;
            }
        }

        public static JNode CleanClone(JNode n)
        {
            if (n.Kind == JKind.Object)
            {
                JNode o = JNode.Object();
                foreach (JProp p in n.Props)
                {
                    if (p.Value.Kind == JKind.Null) continue;
                    JNode cv = CleanClone(p.Value);
                    if (IsEmptyContainerAfterClean(cv, true)) continue;
                    o.Props.Add(new JProp(p.Key, cv));
                }
                return o;
            }
            if (n.Kind == JKind.Array)
            {
                JNode a = JNode.Array();
                foreach (JNode it in n.Items)
                {
                    if (it.Kind == JKind.Null) continue;
                    JNode cv = CleanClone(it);
                    if (IsEmptyContainerAfterClean(cv, true)) continue;
                    a.Items.Add(cv);
                }
                return a;
            }
            return n.Clone();
        }

        private static void WriteString(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20)
                        {
                            sb.Append("\\u");
                            sb.Append(((int)c).ToString("x4"));
                        }
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }
    }

    public static class ChromePrefIntegrity
    {
        // Chrome resources.pak 中固定的 64 字节 HMAC seed（resource id 146）
        private static readonly byte[] KnownChromeSeed = HexToBytes(
            "e748f336d85ea5f9dcdf25d8f347a65b4cdf667600f02df6724a2af18a212d2" +
            "6b788a25086910cf3a90313696871f3dc05823730c91df8ba5c4fd9c884b505a8");

        private static readonly string[] PermissionFields = new string[]
        {
            "active_permissions",
            "granted_permissions",
            "withholding_permissions",
            "user_scripts_enabled",
            "allowlist",
            "newAllowFileAccess",
            "allowFileAccess",
            "incognito",
            "runtime_granted_permissions",
            "persistent_script_url_patterns",
            "user_scripts_worlds",
            "content_settings",
            "incognito_content_settings"
        };

        private class MacEntry
        {
            public string Path;
            public string Mac;
        }

        private static byte[] HexToBytes(string hex)
        {
            byte[] b = new byte[hex.Length / 2];
            for (int i = 0; i < b.Length; i++)
                b[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            return b;
        }

        private static string ToHex(byte[] bytes)
        {
            StringBuilder sb = new StringBuilder(bytes.Length * 2);
            foreach (byte b in bytes) sb.Append(b.ToString("X2"));
            return sb.ToString();
        }

        private static string Utf8NoBom(string path)
        {
            return File.ReadAllText(path, new UTF8Encoding(false));
        }

        private static void WriteUtf8NoBom(string path, string text)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(path, text, new UTF8Encoding(false));
        }

        public static string GetSidWithoutRid()
        {
            WindowsIdentity wi = WindowsIdentity.GetCurrent();
            if (wi == null || wi.User == null) throw new Exception("无法获取当前 Windows 用户 SID");
            string sid = wi.User.Value;
            int idx = sid.LastIndexOf('-');
            if (idx > 0) return sid.Substring(0, idx);
            return sid;
        }

        private static string HmacHex(byte[] seed, string message)
        {
            using (HMACSHA256 h = new HMACSHA256(seed))
            {
                byte[] hash = h.ComputeHash(Encoding.UTF8.GetBytes(message));
                return ToHex(hash);
            }
        }

        private static string CanonicalValue(JNode value)
        {
            JNode clean = MiniJson.CleanClone(value);
            return MiniJson.Serialize(clean, false);
        }

        private static bool TryGetPath(JNode root, string path, out JNode value)
        {
            value = root;
            if (root == null || root.Kind != JKind.Object) { value = null; return false; }
            string[] parts = path.Split('.');
            JNode cur = root;
            for (int i = 0; i < parts.Length; i++)
            {
                if (cur == null || cur.Kind != JKind.Object) { value = null; return false; }
                JNode next = cur.GetProp(parts[i]);
                if (next == null) { value = null; return false; }
                cur = next;
            }
            value = cur;
            return true;
        }

        private static bool IsEncryptedHashKey(string key)
        {
            return key != null && key.EndsWith("_encrypted_hash", StringComparison.Ordinal);
        }

        private static void FlattenMacs(JNode node, string prefix, List<MacEntry> entries)
        {
            if (node == null || node.Kind != JKind.Object) return;
            foreach (JProp p in node.Props)
            {
                if (IsEncryptedHashKey(p.Key)) continue;
                string path = prefix.Length == 0 ? p.Key : prefix + "." + p.Key;
                if (p.Value.Kind == JKind.String)
                {
                    MacEntry e = new MacEntry();
                    e.Path = path;
                    e.Mac = p.Value.Str;
                    entries.Add(e);
                }
                else if (p.Value.Kind == JKind.Object)
                {
                    FlattenMacs(p.Value, path, entries);
                }
            }
        }

        private static JNode BuildMacTree(List<MacEntry> entries)
        {
            JNode root = JNode.Object();
            foreach (MacEntry e in entries)
            {
                string[] parts = e.Path.Split('.');
                JNode cur = root;
                bool ok = true;
                for (int i = 0; i < parts.Length - 1; i++)
                {
                    JNode child = cur.GetProp(parts[i]);
                    if (child == null)
                    {
                        child = JNode.Object();
                        cur.SetProp(parts[i], child);
                    }
                    else if (child.Kind != JKind.Object)
                    {
                        ok = false;
                        break;
                    }
                    cur = child;
                }
                if (!ok) continue;
                cur.SetProp(parts[parts.Length - 1], JNode.String(e.Mac));
            }
            return root;
        }

        private static JNode LoadJsonFile(string path, bool required)
        {
            if (!File.Exists(path))
            {
                if (required) throw new Exception("找不到文件：" + path);
                return JNode.Object();
            }
            return MiniJson.Parse(Utf8NoBom(path));
        }

        public static List<MacValidationSample> CaptureValidationSamples(string profileDir)
        {
            List<MacValidationSample> samples = new List<MacValidationSample>();
            try
            {
                string spfPath = Path.Combine(profileDir, "Secure Preferences");
                string prefsPath = Path.Combine(profileDir, "Preferences");
                if (!File.Exists(spfPath)) return samples;
                JNode spf = LoadJsonFile(spfPath, true);
                JNode prefs = LoadJsonFile(prefsPath, false);
                JNode prot = spf.GetProp("protection");
                if (prot == null) return samples;
                JNode macs = prot.GetProp("macs");
                if (macs == null) return samples;
                List<MacEntry> entries = new List<MacEntry>();
                FlattenMacs(macs, "", entries);
                string sid = GetSidWithoutRid();
                foreach (MacEntry e in entries)
                {
                    if (samples.Count >= 5) break;
                    if (e.Mac == null || e.Mac.Length != 64) continue;
                    JNode val;
                    if (!TryGetPath(spf, e.Path, out val))
                    {
                        if (!TryGetPath(prefs, e.Path, out val)) continue;
                    }
                    MacValidationSample s = new MacValidationSample();
                    s.Path = e.Path;
                    s.JsonValue = CanonicalValue(val);
                    s.Mac = e.Mac;
                    samples.Add(s);
                }
            }
            catch { }
            return samples;
        }

        private static string FindResourcesPak(string exePath)
        {
            if (string.IsNullOrEmpty(exePath)) return null;
            string dir = Path.GetDirectoryName(exePath);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return null;
            string direct = Path.Combine(dir, "resources.pak");
            if (File.Exists(direct)) return direct;
            try
            {
                string[] subs = Directory.GetDirectories(dir);
                Array.Sort(subs, delegate(string a, string b) { return string.CompareOrdinal(b, a); });
                foreach (string sub in subs)
                {
                    string p = Path.Combine(sub, "resources.pak");
                    if (File.Exists(p)) return p;
                }
            }
            catch { }
            return null;
        }

        private static void AddUniqueCandidate(List<byte[]> list, HashSet<string> seen, byte[] buf, int off)
        {
            if (buf == null || off < 0 || off + 64 > buf.Length) return;
            byte[] c = new byte[64];
            Buffer.BlockCopy(buf, off, c, 0, 64);
            string key = ToHex(c);
            if (!seen.Contains(key))
            {
                seen.Add(key);
                list.Add(c);
            }
        }

        private static void ParsePakLayout(byte[] data, int headerSize, int entrySize, bool count32, int dataStartOffset, List<byte[]> candidates, HashSet<string> seen)
        {
            try
            {
                if (data == null || data.Length < headerSize + entrySize) return;
                int count;
                if (count32) count = (int)BitConverter.ToUInt32(data, dataStartOffset);
                else count = (int)BitConverter.ToUInt16(data, dataStartOffset);
                if (count <= 0 || count > 200000) return;
                int entriesStart = headerSize;
                long tableEnd = (long)entriesStart + (long)(count + 1) * entrySize;
                if (tableEnd > data.Length) return;
                int prevOffset = -1;
                long prevId;
                for (int i = 0; i <= count; i++)
                {
                    int pos = entriesStart + i * entrySize;
                    int id;
                    int off;
                    if (entrySize == 6)
                    {
                        id = BitConverter.ToUInt16(data, pos);
                        off = (int)BitConverter.ToUInt32(data, pos + 2);
                    }
                    else
                    {
                        id = (int)BitConverter.ToUInt32(data, pos);
                        off = (int)BitConverter.ToUInt32(data, pos + 4);
                    }
                    if (i > 0)
                    {
                        if (off < prevOffset || off > data.Length) return;
                        if (off - prevOffset == 64 && prevOffset >= tableEnd)
                        {
                            AddUniqueCandidate(candidates, seen, data, prevOffset);
                        }
                    }
                    prevId = id;
                    prevOffset = off;
                }
            }
            catch { }
        }

        private static List<byte[]> GetSeedCandidates(string exePath)
        {
            List<byte[]> list = new List<byte[]>();
            HashSet<string> seen = new HashSet<string>();
            list.Add(KnownChromeSeed);
            seen.Add(ToHex(KnownChromeSeed));
            string pak = FindResourcesPak(exePath);
            if (pak == null) return list;
            try
            {
                byte[] data = File.ReadAllBytes(pak);
                if (data.Length < 16) return list;
                // Chrome 标准格式：12 字节头 + 6 字节条目（u16 id + u32 offset）
                ParsePakLayout(data, 12, 6, false, 8, list, seen);
                // Edge 当前版本格式：16 字节头 + 8 字节条目（u32 id + u32 offset）
                ParsePakLayout(data, 16, 8, true, 8, list, seen);
            }
            catch { }
            return list;
        }

        private static byte[] SelectSeed(string exePath, List<MacValidationSample> samples, out string detail)
        {
            List<byte[]> candidates = GetSeedCandidates(exePath);
            bool hasSamples = samples != null && samples.Count > 0;
            if (hasSamples)
            {
                foreach (byte[] cand in candidates)
                {
                    bool ok = true;
                    foreach (MacValidationSample s in samples)
                    {
                        string mac = HmacHex(cand, GetSidWithoutRid() + s.Path + s.JsonValue);
                        if (!string.Equals(mac, s.Mac, StringComparison.OrdinalIgnoreCase))
                        {
                            ok = false;
                            break;
                        }
                    }
                    if (ok)
                    {
                        detail = (cand == KnownChromeSeed ? "Chrome 内置种子" : "浏览器 resources.pak 种子") + "（已通过本机校验）";
                        return cand;
                    }
                }
                // 校验样本也可能来自之前已经失效的配置；Chrome 仍优先使用已知种子重算
                string exeName = string.IsNullOrEmpty(exePath) ? "" : Path.GetFileName(exePath).ToLowerInvariant();
                if (exeName.Contains("chrome"))
                {
                    detail = "Chrome 内置种子（未通过旧配置校验，仍按 Chrome 种子重算）";
                    return KnownChromeSeed;
                }
                detail = "无法验证浏览器签名种子（校验样本不匹配）";
                return null;
            }
            detail = "Chrome 内置种子（无本机校验样本）";
            return KnownChromeSeed;
        }

        /// <summary>
        /// 重算指定配置目录中 Secure Preferences 的全部 MAC / super_mac，并移除加密哈希。
        /// </summary>
        public static bool ReforgeProfile(string profileDir, string exePath, List<MacValidationSample> samples, out string detail)
        {
            detail = "";
            try
            {
                string spfPath = Path.Combine(profileDir, "Secure Preferences");
                string prefsPath = Path.Combine(profileDir, "Preferences");
                if (!File.Exists(spfPath))
                {
                    detail = "未找到 Secure Preferences，跳过权限校验重算";
                    return false;
                }
                JNode spf = LoadJsonFile(spfPath, true);
                JNode prefs = LoadJsonFile(prefsPath, false);
                JNode prot = spf.GetProp("protection");
                if (prot == null || prot.Kind != JKind.Object)
                {
                    detail = "Secure Preferences 中没有 protection 节点，跳过重算";
                    return false;
                }
                JNode oldMacs = prot.GetProp("macs");
                if (oldMacs == null || oldMacs.Kind != JKind.Object)
                {
                    detail = "Secure Preferences 中没有 protection.macs，跳过重算";
                    return false;
                }

                string sid = GetSidWithoutRid();
                string seedDetail;
                byte[] seed = SelectSeed(exePath, samples, out seedDetail);
                if (seed == null)
                {
                    detail = seedDetail;
                    return false;
                }

                // 移除新版本的加密哈希字段（Chrome 会自动回退到 legacy MAC 校验并重新生成）
                for (int i = prot.Props.Count - 1; i >= 0; i--)
                {
                    string k = prot.Props[i].Key;
                    if (k != "macs" && IsEncryptedHashKey(k)) prot.Props.RemoveAt(i);
                }

                List<MacEntry> oldEntries = new List<MacEntry>();
                FlattenMacs(oldMacs, "", oldEntries);
                List<MacEntry> newEntries = new List<MacEntry>();
                int missing = 0;
                foreach (MacEntry e in oldEntries)
                {
                    JNode val;
                    if (!TryGetPath(spf, e.Path, out val))
                    {
                        if (!TryGetPath(prefs, e.Path, out val))
                        {
                            missing++;
                            continue;
                        }
                    }
                    // 根值为对象时需要按 Chrome 规则清洗空对象/空数组/null
                    string json = CanonicalValue(val);
                    string mac = HmacHex(seed, sid + e.Path + json);
                    MacEntry ne = new MacEntry();
                    ne.Path = e.Path;
                    ne.Mac = mac;
                    newEntries.Add(ne);
                }

                JNode newMacs = BuildMacTree(newEntries);
                prot.SetProp("macs", newMacs);
                string superMac = HmacHex(seed, sid + MiniJson.Serialize(newMacs, false));
                prot.SetProp("super_mac", JNode.String(superMac));

                WriteUtf8NoBom(spfPath, MiniJson.Serialize(spf, false));
                detail = seedDetail + "，已重算 " + newEntries.Count + " 项校验值" + (missing > 0 ? "，移除 " + missing + " 项失效条目" : "");
                return true;
            }
            catch (Exception ex)
            {
                detail = "重算 Secure Preferences 失败：" + ex.Message;
                return false;
            }
        }

        private static bool TryReadInt(JNode n, out int value)
        {
            value = 0;
            if (n == null) return false;
            if (n.Kind == JKind.Number) return int.TryParse(n.Str, out value);
            if (n.Kind == JKind.String) return int.TryParse(n.Str, out value);
            if (n.Kind == JKind.Bool) { value = n.BoolVal ? 1 : 0; return true; }
            return false;
        }

        private static List<int> ReadIntArray(JNode n)
        {
            List<int> list = new List<int>();
            if (n == null || n.Kind != JKind.Array) return list;
            foreach (JNode it in n.Items)
            {
                int v;
                if (TryReadInt(it, out v)) list.Add(v);
            }
            return list;
        }

        private static JNode IntArrayNode(List<int> list)
        {
            JNode arr = JNode.Array();
            foreach (int v in list) arr.Items.Add(JNode.Number(v.ToString()));
            return arr;
        }

        private static bool IntListsEqual(List<int> a, List<int> b)
        {
            if (a == null) a = new List<int>();
            if (b == null) b = new List<int>();
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++) if (a[i] != b[i]) return false;
            return true;
        }

        /// <summary>
        /// 读取 Secure Preferences 中每个扩展的启用/禁用状态。
        /// Chrome 新版用 disable_reasons 判断（空 = 启用，非空 = 禁用），旧版可能带 state 字段（1 启用 / 0 禁用）。
        /// </summary>
        public static List<ExtensionStateInfo> ReadExtensionStates(string profileDir)
        {
            try
            {
                string spfPath = Path.Combine(profileDir, "Secure Preferences");
                if (!File.Exists(spfPath)) return new List<ExtensionStateInfo>();
                return ReadExtensionStatesFromSpfJson(Utf8NoBom(spfPath));
            }
            catch { return new List<ExtensionStateInfo>(); }
        }

        public static List<ExtensionStateInfo> ReadExtensionStatesFromSpfJson(string spfJson)
        {
            List<ExtensionStateInfo> result = new List<ExtensionStateInfo>();
            JNode spf = MiniJson.Parse(spfJson);
            JNode ext = spf.GetProp("extensions");
            JNode settings = ext == null ? null : ext.GetProp("settings");
            if (settings == null || settings.Kind != JKind.Object) return result;
            foreach (JProp p in settings.Props)
            {
                if (p.Value == null || p.Value.Kind != JKind.Object) continue;
                ExtensionStateInfo st = new ExtensionStateInfo();
                st.Id = p.Key;
                JNode dr = p.Value.GetProp("disable_reasons");
                if (dr != null) st.DisableReasons = ReadIntArray(dr);
                JNode legacy = p.Value.GetProp("state");
                int lv;
                if (legacy != null && TryReadInt(legacy, out lv))
                {
                    st.HasLegacyState = true;
                    st.LegacyState = lv;
                }
                st.Enabled = st.DisableReasons.Count == 0 && !(st.HasLegacyState && st.LegacyState == 0);
                result.Add(st);
            }
            return result;
        }

        public static List<ExtensionStateInfo> ParseExtensionStatesJson(string jsonText)
        {
            List<ExtensionStateInfo> result = new List<ExtensionStateInfo>();
            if (string.IsNullOrEmpty(jsonText)) return result;
            JNode root = MiniJson.Parse(jsonText);
            JNode exts = root.GetProp("extensions");
            if (exts == null || exts.Kind != JKind.Object) return result;
            foreach (JProp p in exts.Props)
            {
                if (p.Value == null || p.Value.Kind != JKind.Object) continue;
                ExtensionStateInfo st = new ExtensionStateInfo();
                st.Id = p.Key;
                JNode en = p.Value.GetProp("enabled");
                if (en != null && en.Kind == JKind.Bool) st.Enabled = en.BoolVal;
                JNode dr = p.Value.GetProp("disable_reasons");
                if (dr != null) st.DisableReasons = ReadIntArray(dr);
                JNode legacy = p.Value.GetProp("state");
                int lv;
                if (legacy != null && TryReadInt(legacy, out lv))
                {
                    st.HasLegacyState = true;
                    st.LegacyState = lv;
                }
                result.Add(st);
            }
            return result;
        }

        public static string BuildExtensionStatesJson(string profileDir)
        {
            List<ExtensionStateInfo> states = ReadExtensionStates(profileDir);
            JNode root = JNode.Object();
            root.SetProp("formatVersion", JNode.Number("1"));
            root.SetProp("createdAt", JNode.String(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")));
            JNode exts = JNode.Object();
            foreach (ExtensionStateInfo st in states)
            {
                JNode e = JNode.Object();
                e.SetProp("enabled", JNode.Bool(st.Enabled));
                e.SetProp("disable_reasons", IntArrayNode(st.DisableReasons));
                if (st.HasLegacyState) e.SetProp("state", JNode.Number(st.LegacyState.ToString()));
                exts.SetProp(st.Id, e);
            }
            root.SetProp("extensions", exts);
            return MiniJson.Serialize(root, false);
        }

        /// <summary>
        /// 把备份中的扩展启用/禁用状态写回目标配置的 Secure Preferences（只改状态字段，不覆盖其它设置）。
        /// 返回实际更新状态的扩展数量；matched 为在目标配置中找到的扩展数量。
        /// </summary>
        public static int ApplyExtensionStatesToProfile(string profileDir, List<ExtensionStateInfo> states,
            out int matched, out string detail)
        {
            matched = 0;
            detail = "";
            if (states == null || states.Count == 0) return 0;
            string spfPath = Path.Combine(profileDir, "Secure Preferences");
            if (!File.Exists(spfPath)) { detail = "目标配置中没有 Secure Preferences，跳过扩展开关状态恢复"; return 0; }
            JNode spf = LoadJsonFile(spfPath, true);
            JNode ext = spf.GetProp("extensions");
            JNode settings = ext == null ? null : ext.GetProp("settings");
            if (settings == null || settings.Kind != JKind.Object)
            {
                detail = "目标配置的 Secure Preferences 中没有 extensions.settings，跳过扩展开关状态恢复";
                return 0;
            }
            int updated = 0;
            foreach (ExtensionStateInfo st in states)
            {
                JNode dst = settings.GetProp(st.Id);
                if (dst == null || dst.Kind != JKind.Object) continue;
                matched++;
                bool changed = false;

                List<int> desiredReasons;
                if (st.Enabled) desiredReasons = new List<int>();
                else if (st.DisableReasons != null && st.DisableReasons.Count > 0) desiredReasons = new List<int>(st.DisableReasons);
                else desiredReasons = new List<int>(new int[] { 1 }); // 旧版 state=0：按用户手动禁用处理

                JNode curReasonsNode = dst.GetProp("disable_reasons");
                if (curReasonsNode != null)
                {
                    List<int> curReasons = ReadIntArray(curReasonsNode);
                    if (!IntListsEqual(curReasons, desiredReasons))
                    {
                        dst.SetProp("disable_reasons", IntArrayNode(desiredReasons));
                        changed = true;
                    }
                }
                else if (!st.Enabled)
                {
                    // 目标是启用状态（没有 disable_reasons 字段），需要显式写入禁用原因
                    dst.SetProp("disable_reasons", IntArrayNode(desiredReasons));
                    changed = true;
                }

                JNode curLegacyNode = dst.GetProp("state");
                if (st.HasLegacyState)
                {
                    int curLegacy;
                    if (curLegacyNode == null || !TryReadInt(curLegacyNode, out curLegacy) || curLegacy != st.LegacyState)
                    {
                        dst.SetProp("state", JNode.Number(st.LegacyState.ToString()));
                        changed = true;
                    }
                }
                else if (curLegacyNode != null)
                {
                    int desiredLegacy = st.Enabled ? 1 : 0;
                    int curLegacy;
                    if (!TryReadInt(curLegacyNode, out curLegacy) || curLegacy != desiredLegacy)
                    {
                        dst.SetProp("state", JNode.Number(desiredLegacy.ToString()));
                        changed = true;
                    }
                }

                if (changed) updated++;
            }
            if (updated > 0)
            {
                WriteUtf8NoBom(spfPath, MiniJson.Serialize(spf, false));
                detail = "匹配 " + matched + " 个扩展，更新 " + updated + " 个启用/禁用状态";
            }
            else
            {
                detail = "匹配 " + matched + " 个扩展，状态均与备份一致";
            }
            return updated;
        }

        // ------------------------------------------------------------------
        // 手动安装 / 解压加载的扩展（location=4/8）
        // ------------------------------------------------------------------

        /// <summary>
        /// 计算没有 manifest key 的“加载已解压的扩展程序”的扩展 ID。
        /// Chrome 使用绝对路径 UTF-16LE 字节的 SHA-256 前 16 字节映射为 a-p。
        /// </summary>
        public static string ChromePathExtensionId(string path)
        {
            if (string.IsNullOrEmpty(path)) return "";
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.Unicode.GetBytes(path));
                StringBuilder sb = new StringBuilder(32);
                for (int i = 0; i < 16; i++)
                {
                    sb.Append((char)('a' + (hash[i] >> 4)));
                    sb.Append((char)('a' + (hash[i] & 0x0F)));
                }
                return sb.ToString();
            }
        }

        public static List<ManualExtensionInfo> ReadManualExtensions(string profileDir)
        {
            List<ManualExtensionInfo> list = new List<ManualExtensionInfo>();
            try
            {
                string spfPath = Path.Combine(profileDir, "Secure Preferences");
                if (!File.Exists(spfPath)) return list;
                return ReadManualExtensionsFromSpfJson(Utf8NoBom(spfPath), profileDir);
            }
            catch { return list; }
        }

        public static List<ManualExtensionInfo> ReadManualExtensionsFromSpfJson(string spfJson, string profileDir)
        {
            List<ManualExtensionInfo> list = new List<ManualExtensionInfo>();
            if (string.IsNullOrEmpty(spfJson)) return list;
            JNode spf = MiniJson.Parse(spfJson);
            JNode ext = spf.GetProp("extensions");
            JNode settings = ext == null ? null : ext.GetProp("settings");
            if (settings == null || settings.Kind != JKind.Object) return list;
            foreach (JProp p in settings.Props)
            {
                if (p.Value == null || p.Value.Kind != JKind.Object) continue;
                JNode locNode = p.Value.GetProp("location");
                int loc;
                if (!TryReadInt(locNode, out loc)) continue;
                if (loc != 4 && loc != 8) continue;
                JNode pathNode = p.Value.GetProp("path");
                if (pathNode == null || pathNode.Kind != JKind.String || string.IsNullOrEmpty(pathNode.Str)) continue;
                string raw = pathNode.Str;
                string full = raw;
                try
                {
                    string pth = raw.Replace('/', '\\');
                    if (Path.IsPathRooted(pth)) full = Path.GetFullPath(pth);
                    else if (!string.IsNullOrEmpty(profileDir)) full = Path.GetFullPath(Path.Combine(profileDir, pth));
                }
                catch { full = raw; }

                ManualExtensionInfo info = new ManualExtensionInfo();
                info.Id = p.Key;
                info.Location = loc;
                info.OriginalPath = full;
                info.Name = "";
                info.Version = "";

                // 判断是否位于配置文件内的 UnpackedExtensions 目录（该目录已随整目录备份）
                try
                {
                    if (!string.IsNullOrEmpty(profileDir))
                    {
                        string unRoot = Path.GetFullPath(Path.Combine(profileDir, "UnpackedExtensions"));
                        string unPrefix = unRoot.EndsWith("\\") ? unRoot : unRoot + "\\";
                        if (full.StartsWith(unPrefix, StringComparison.OrdinalIgnoreCase))
                        {
                            info.Internal = true;
                            info.UnpackedRel = full.Substring(unPrefix.Length);
                        }
                    }
                    if (!info.Internal)
                    {
                        // 旧备份兜底：根据路径中的 \UnpackedExtensions\ 推断
                        string probe = "\\" + full.Replace('/', '\\');
                        int idx = probe.IndexOf("\\UnpackedExtensions\\", StringComparison.OrdinalIgnoreCase);
                        if (idx >= 0)
                        {
                            info.Internal = true;
                            info.UnpackedRel = probe.Substring(idx + "\\UnpackedExtensions\\".Length);
                        }
                    }
                }
                catch { }

                // 读取源目录 manifest 里的名称、版本、是否带 key
                try
                {
                    if (!string.IsNullOrEmpty(full))
                    {
                        string mp = Path.Combine(full, "manifest.json");
                        if (File.Exists(mp))
                        {
                            JNode m = MiniJson.Parse(Utf8NoBom(mp));
                            JNode nn = m.GetProp("name");
                            if (nn != null && nn.Kind == JKind.String) info.Name = nn.Str ?? "";
                            JNode vv = m.GetProp("version");
                            if (vv != null && vv.Kind == JKind.String) info.Version = vv.Str ?? "";
                            JNode kk = m.GetProp("key");
                            info.HasKey = kk != null && kk.Kind == JKind.String && !string.IsNullOrEmpty(kk.Str);
                        }
                    }
                }
                catch { }

                // 源目录不在时尽量从 SPF 里的 manifest 副本读取名称
                if (string.IsNullOrEmpty(info.Name))
                {
                    JNode mf = p.Value.GetProp("manifest");
                    if (mf != null && mf.Kind == JKind.Object)
                    {
                        JNode nn = mf.GetProp("name");
                        if (nn != null && nn.Kind == JKind.String) info.Name = nn.Str ?? "";
                        JNode vv = mf.GetProp("version");
                        if (vv != null && vv.Kind == JKind.String) info.Version = vv.Str ?? "";
                    }
                }
                list.Add(info);
            }
            return list;
        }

        public static string BuildManualExtensionsJson(List<ManualExtensionInfo> list)
        {
            JNode root = JNode.Object();
            root.SetProp("formatVersion", JNode.Number("1"));
            root.SetProp("createdAt", JNode.String(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")));
            JNode exts = JNode.Object();
            if (list != null)
            {
                foreach (ManualExtensionInfo m in list)
                {
                    if (m == null || string.IsNullOrEmpty(m.Id)) continue;
                    JNode e = JNode.Object();
                    e.SetProp("name", JNode.String(m.Name ?? ""));
                    e.SetProp("version", JNode.String(m.Version ?? ""));
                    e.SetProp("location", JNode.Number(m.Location.ToString()));
                    e.SetProp("originalPath", JNode.String(m.OriginalPath ?? ""));
                    e.SetProp("internal", JNode.Bool(m.Internal));
                    e.SetProp("unpackedRel", JNode.String(m.UnpackedRel ?? ""));
                    e.SetProp("hasBundle", JNode.Bool(m.HasBundle));
                    e.SetProp("hasKey", JNode.Bool(m.HasKey));
                    e.SetProp("bundleDir", JNode.String(m.BundleDir ?? ""));
                    exts.SetProp(m.Id, e);
                }
            }
            root.SetProp("extensions", exts);
            return MiniJson.Serialize(root, false);
        }

        public static List<ManualExtensionInfo> ParseManualExtensionsJson(string jsonText)
        {
            List<ManualExtensionInfo> list = new List<ManualExtensionInfo>();
            if (string.IsNullOrEmpty(jsonText)) return list;
            JNode root = MiniJson.Parse(jsonText);
            JNode exts = root.GetProp("extensions");
            if (exts == null || exts.Kind != JKind.Object) return list;
            foreach (JProp p in exts.Props)
            {
                if (p.Value == null || p.Value.Kind != JKind.Object) continue;
                ManualExtensionInfo m = new ManualExtensionInfo();
                m.Id = p.Key;
                m.Name = ReadNodeString(p.Value, "name");
                m.Version = ReadNodeString(p.Value, "version");
                int loc;
                if (TryReadInt(p.Value.GetProp("location"), out loc)) m.Location = loc;
                m.OriginalPath = ReadNodeString(p.Value, "originalPath");
                m.Internal = ReadNodeBool(p.Value, "internal");
                m.UnpackedRel = ReadNodeString(p.Value, "unpackedRel");
                m.HasBundle = ReadNodeBool(p.Value, "hasBundle");
                m.HasKey = ReadNodeBool(p.Value, "hasKey");
                m.BundleDir = ReadNodeString(p.Value, "bundleDir");
                list.Add(m);
            }
            return list;
        }

        private static string ReadNodeString(JNode obj, string key)
        {
            JNode n = obj == null ? null : obj.GetProp(key);
            return n != null && n.Kind == JKind.String ? (n.Str ?? "") : "";
        }

        private static bool ReadNodeBool(JNode obj, string key)
        {
            JNode n = obj == null ? null : obj.GetProp(key);
            return n != null && n.Kind == JKind.Bool && n.BoolVal;
        }

        private static JNode EnsureObject(JNode parent, string key)
        {
            JNode n = parent.GetProp(key);
            if (n == null || n.Kind != JKind.Object)
            {
                n = JNode.Object();
                parent.SetProp(key, n);
            }
            return n;
        }

        /// <summary>
        /// 把备份中的手动扩展注册信息写入目标配置的 Secure Preferences：
        /// 补全缺失条目、更新 path 指向目标机目录；如果无 manifest key 导致扩展 ID 随路径改变，同时迁移 settings 键名，
        /// 以及 Preferences 中的固定扩展引用。调用方随后负责迁移扩展数据目录并重算 MAC。
        /// </summary>
        public static int ApplyManualExtensionsToProfile(string targetProfileDir, List<ManualExtensionInfo> manual,
            string sourceSpfJson, out int remapped, out string detail, List<string> warnings)
        {
            remapped = 0;
            detail = "";
            if (manual == null || manual.Count == 0) return 0;
            string spfPath = Path.Combine(targetProfileDir, "Secure Preferences");
            if (!File.Exists(spfPath))
            {
                if (warnings != null) warnings.Add("目标配置中没有 Secure Preferences，无法写入手动扩展注册信息");
                return 0;
            }
            JNode srcSettings = null;
            if (!string.IsNullOrEmpty(sourceSpfJson))
            {
                try
                {
                    JNode srcSpf = MiniJson.Parse(sourceSpfJson);
                    JNode srcExt = srcSpf.GetProp("extensions");
                    srcSettings = srcExt == null ? null : srcExt.GetProp("settings");
                }
                catch { }
            }

            JNode dstSpf = LoadJsonFile(spfPath, true);
            JNode dstExt = EnsureObject(dstSpf, "extensions");
            JNode dstSettings = EnsureObject(dstExt, "settings");

            int updated = 0;
            Dictionary<string, string> idMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            List<KeyValuePair<string, string>> macPairs = new List<KeyValuePair<string, string>>();
            foreach (ManualExtensionInfo m in manual)
            {
                if (m == null || string.IsNullOrEmpty(m.Id) || string.IsNullOrEmpty(m.TargetPath)) continue;
                string oldId = m.Id;
                string newId = string.IsNullOrEmpty(m.TargetId) ? oldId : m.TargetId;
                JNode node = dstSettings.GetProp(oldId);
                if ((node == null || node.Kind != JKind.Object) && !string.Equals(newId, oldId, StringComparison.OrdinalIgnoreCase))
                    node = dstSettings.GetProp(newId);
                if ((node == null || node.Kind != JKind.Object) && srcSettings != null)
                {
                    JNode sn = srcSettings.GetProp(oldId);
                    if (sn != null && sn.Kind == JKind.Object) node = sn.Clone();
                }
                if (node == null || node.Kind != JKind.Object)
                {
                    if (warnings != null) warnings.Add("备份中缺少手动扩展「" + (m.Name ?? oldId) + "」的注册信息，无法自动注册");
                    continue;
                }
                bool changed = false;
                string curPath = ReadNodeString(node, "path");
                if (!string.Equals(curPath, m.TargetPath, StringComparison.Ordinal))
                {
                    node.SetProp("path", JNode.String(m.TargetPath));
                    changed = true;
                }
                int curLoc;
                if (!TryReadInt(node.GetProp("location"), out curLoc) || curLoc != 4)
                {
                    node.SetProp("location", JNode.Number("4"));
                    changed = true;
                }
                bool renamed = !string.Equals(newId, oldId, StringComparison.OrdinalIgnoreCase);
                if (renamed)
                {
                    dstSettings.RemoveProp(oldId);
                    idMap[oldId] = newId;
                    remapped++;
                    changed = true;
                }
                dstSettings.SetProp(newId, node);
                macPairs.Add(new KeyValuePair<string, string>(oldId, newId));
                if (changed) updated++;
            }

            // 同步 protection.macs 中 extensions.settings.<id> 的键名：
            // 扩展 ID 变化后必须把旧条目的 MAC 路径迁移到新 ID（占位值会由后续 ReforgeProfile 重算），
            // 否则浏览器会因为新 ID 缺少有效校验条目而忽略该手动扩展。
            if (macPairs.Count > 0)
            {
                JNode prot = dstSpf.GetProp("protection");
                JNode macs = prot == null ? null : prot.GetProp("macs");
                JNode mExt = macs == null ? null : macs.GetProp("extensions");
                if (mExt != null && mExt.Kind == JKind.Object)
                {
                    JNode mSettings = mExt.GetProp("settings");
                    if (mSettings == null || mSettings.Kind != JKind.Object)
                    {
                        mSettings = JNode.Object();
                        mExt.SetProp("settings", mSettings);
                    }
                    foreach (KeyValuePair<string, string> pair in macPairs)
                    {
                        string oldId = pair.Key;
                        string newId = pair.Value;
                        JNode macNode = mSettings.GetProp(oldId);
                        if (macNode == null && !string.Equals(newId, oldId, StringComparison.OrdinalIgnoreCase))
                            macNode = mSettings.GetProp(newId);
                        if (macNode != null && !string.Equals(newId, oldId, StringComparison.OrdinalIgnoreCase))
                            mSettings.RemoveProp(oldId);
                        if (macNode == null) macNode = JNode.String(new string('0', 64));
                        mSettings.SetProp(newId, macNode);
                    }
                }
            }

            if (updated > 0)
                WriteUtf8NoBom(spfPath, MiniJson.Serialize(dstSpf, false));

            // 同步 Preferences 中的固定扩展（pinned_extensions）列表里的扩展 ID
            if (idMap.Count > 0)
            {
                string prefsPath = Path.Combine(targetProfileDir, "Preferences");
                if (File.Exists(prefsPath))
                {
                    try
                    {
                        JNode prefs = LoadJsonFile(prefsPath, true);
                        bool prefChanged = false;
                        JNode pext = prefs.GetProp("extensions");
                        JNode pinned = pext == null ? null : pext.GetProp("pinned_extensions");
                        if (pinned != null && pinned.Kind == JKind.Array)
                        {
                            foreach (JNode it in pinned.Items)
                            {
                                if (it == null || it.Kind != JKind.String) continue;
                                string mapped;
                                if (idMap.TryGetValue(it.Str ?? "", out mapped) && !string.Equals(mapped, it.Str, StringComparison.Ordinal))
                                {
                                    it.Str = mapped;
                                    prefChanged = true;
                                }
                            }
                        }
                        if (prefChanged) WriteUtf8NoBom(prefsPath, MiniJson.Serialize(prefs, false));
                    }
                    catch { }
                }
            }

            detail = "已写入手动扩展注册信息 " + updated + " 个" + (remapped > 0 ? "，其中 " + remapped + " 个因目录变化迁移了扩展 ID" : "");
            return updated;
        }

        /// <summary>
        /// 从备份的 Secure Preferences 中读取每个扩展的权限字段，写回目标配置并重算校验。
        /// 用于已经恢复过但权限被浏览器重置的新机，不覆盖扩展数据、书签等其它设置。
        /// </summary>
        public static int ApplyPermissionsFromBackup(string sourceSpfJson, string targetProfileDir, string exePath,
            List<MacValidationSample> samples, out bool reforged, out string detail, out string safetyBackup, List<string> warnings)
        {
            reforged = false;
            detail = "";
            safetyBackup = "";
            string spfPath = Path.Combine(targetProfileDir, "Secure Preferences");
            if (!File.Exists(spfPath)) throw new Exception("目标配置中找不到 Secure Preferences：" + spfPath);
            JNode srcSpf = MiniJson.Parse(sourceSpfJson);
            JNode dstSpf = LoadJsonFile(spfPath, true);
            JNode srcExt = srcSpf.GetProp("extensions");
            JNode dstExt = dstSpf.GetProp("extensions");
            JNode srcSettings = srcExt == null ? null : srcExt.GetProp("settings");
            JNode dstSettings = dstExt == null ? null : dstExt.GetProp("settings");
            if (srcSettings == null || srcSettings.Kind != JKind.Object)
                throw new Exception("备份的 Secure Preferences 中没有 extensions.settings");
            if (dstSettings == null || dstSettings.Kind != JKind.Object)
                throw new Exception("目标配置的 Secure Preferences 中没有 extensions.settings");

            int matched = 0;
            int updated = 0;
            foreach (JProp sp in srcSettings.Props)
            {
                string extId = sp.Key;
                if (sp.Value == null || sp.Value.Kind != JKind.Object) continue;
                JNode dstExtNode = dstSettings.GetProp(extId);
                if (dstExtNode == null || dstExtNode.Kind != JKind.Object)
                {
                    warnings.Add("目标配置缺少扩展 " + extId + "，已跳过权限修复");
                    continue;
                }
                matched++;
                bool changed = false;
                foreach (string field in PermissionFields)
                {
                    JNode srcField = sp.Value.GetProp(field);
                    JNode dstField = dstExtNode.GetProp(field);
                    if (srcField != null)
                    {
                        string a = MiniJson.Serialize(srcField, false);
                        string b = dstField == null ? null : MiniJson.Serialize(dstField, false);
                        if (a != b)
                        {
                            dstExtNode.SetProp(field, srcField.Clone());
                            changed = true;
                        }
                    }
                    else if (dstField != null)
                    {
                        // 备份里没有该字段：移除目标上的旧值，恢复默认关闭
                        dstExtNode.RemoveProp(field);
                        changed = true;
                    }
                }
                if (changed) updated++;
            }

            // 写回目标 Secure Preferences 前先保存原始文件
            string preDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BrowserExtBackup", "pre-restore");
            if (!Directory.Exists(preDir)) Directory.CreateDirectory(preDir);
            string bak = Path.Combine(preDir, "pre-repair_" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "_Secure Preferences.json");
            try { File.Copy(spfPath, bak, true); safetyBackup = bak; } catch { }

            WriteUtf8NoBom(spfPath, MiniJson.Serialize(dstSpf, false));
            reforged = ReforgeProfile(targetProfileDir, exePath, samples, out detail);
            if (!reforged)
                warnings.Add("权限字段已写入，但重新签名失败：" + detail);
            return updated;
        }
    }
}
