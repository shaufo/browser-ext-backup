using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace BrowserExtBackup
{
    static class Program
    {
        [DllImport("kernel32.dll")]
        private static extern bool AttachConsole(int dwProcessId);

        [STAThread]
        static int Main(string[] args)
        {
            if (args != null && args.Length > 0)
            {
                EnableCliOutput();
                return Cli.Run(args);
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
            return 0;
        }

        static void EnableCliOutput()
        {
            try
            {
                if (!Console.IsOutputRedirected) AttachConsole(-1);
                Stream so = Console.OpenStandardOutput();
                StreamWriter sw = new StreamWriter(so, new UTF8Encoding(false));
                sw.AutoFlush = true;
                Console.SetOut(sw);
                Stream se = Console.OpenStandardError();
                StreamWriter ew = new StreamWriter(se, new UTF8Encoding(false));
                ew.AutoFlush = true;
                Console.SetError(ew);
            }
            catch { }
        }
    }

    // ======================================================================
    // 命令行模式（同 exe 兼顾自动化与调试）
    // ======================================================================
    static class Cli
    {
        public static int Run(string[] args)
        {
            string cmd = args[0].ToLowerInvariant();
            try
            {
                switch (cmd)
                {
                    case "--help": case "-h": case "/?":
                        PrintHelp(); return 0;
                    case "--list": return CmdList();
                    case "--info": return CmdInfo(args);
                    case "--backup": return CmdBackup(args);
                    case "--restore": return CmdRestore(args);
                    default:
                        Console.Error.WriteLine("未知命令：" + args[0] + "（用 --help 查看用法）");
                        return 1;
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("错误：" + ex.Message);
                return 1;
            }
        }

        static void PrintHelp()
        {
            Console.WriteLine("浏览器扩展备份工具 " + Core.AppVersion);
            Console.WriteLine("用法：");
            Console.WriteLine("  浏览器扩展备份.exe                         启动图形界面");
            Console.WriteLine("  浏览器扩展备份.exe --list                  列出检测到的浏览器/配置文件/扩展");
            Console.WriteLine("  浏览器扩展备份.exe --info <备份.zip>       查看备份信息");
            Console.WriteLine("  浏览器扩展备份.exe --backup --output <备份.zip> [--browser chrome|edge]");
            Console.WriteLine("        [--profile Default|Profile 1|all] [--user-data-dir <目录>] [--no-ext-files] [--no-registration] [--quiet]");
            Console.WriteLine("  浏览器扩展备份.exe --restore <备份.zip> [--browser chrome|edge] [--profile Default]");
            Console.WriteLine("        [--source-profile Default] [--mode full|data] [--user-data-dir <目录>]");
            Console.WriteLine("        [--kill] [--force-kill] [--no-process-check] [--quiet]");
        }

        static BrowserInfo FindBrowser(List<BrowserInfo> list, string key)
        {
            if (list.Count == 0) return null;
            if (string.IsNullOrEmpty(key)) return list[0];
            foreach (BrowserInfo b in list)
                if (string.Equals(b.Key, key, StringComparison.OrdinalIgnoreCase)) return b;
            return null;
        }

        static int CmdList()
        {
            List<BrowserInfo> bs = Core.DetectBrowsers();
            if (bs.Count == 0) { Console.WriteLine("未检测到 Chrome 或 Edge 用户数据目录"); return 0; }
            foreach (BrowserInfo b in bs)
            {
                Console.WriteLine("BROWSER {0} | {1} | {2}", b.Key, b.DisplayName, b.UserDataDir);
                foreach (ProfileInfo p in Core.GetProfiles(b.UserDataDir))
                {
                    Console.WriteLine("  PROFILE {0} | extensions={1} | dataOnly={2}", p.Name, p.KnownCount, p.CountAll - p.KnownCount);
                    foreach (ExtensionInfo e in p.Extensions)
                    {
                        if (!e.IsKnown) continue;
                        Console.WriteLine("    [{0}] {1} | v{2} | data={3} | {4}", e.Source, e.Name, e.Version, e.HasData ? "yes" : "no", e.Id);
                    }
                    foreach (ExtensionInfo e in p.Extensions)
                    {
                        if (e.IsKnown) continue;
                        Console.WriteLine("    [{0}] {1} | data=yes", e.Source, e.Id);
                    }
                }
            }
            return 0;
        }

        static int CmdInfo(string[] args)
        {
            if (args.Length < 2) throw new Exception("--info 需要指定备份文件路径");
            BackupInfoView v = Core.ReadBackupInfo(args[1]);
            Console.WriteLine("CREATED {0}", v.CreatedAt);
            Console.WriteLine("COMPUTER {0}", v.Computer);
            Console.WriteLine("BROWSER {0}", v.SourceBrowser);
            Console.WriteLine("EXTENSIONS {0}", v.TotalExtensions);
            Console.WriteLine("INCLUDE_EXT_FILES {0}", v.IncludeExtensionFiles);
            foreach (string p in v.Profiles)
                Console.WriteLine("PROFILE {0} | registration={1}", p, Core.ZipHasRegistration(args[1], p) ? "yes" : "no");
            return 0;
        }

        static int CmdBackup(string[] args)
        {
            string browserKey = "chrome", profileArg = null, userDataDir = null, output = null;
            bool includeExt = true, includeReg = true, quiet = false;
            for (int i = 1; i < args.Length; i++)
            {
                string a = args[i];
                switch (a)
                {
                    case "--output": output = args[++i]; break;
                    case "--browser": browserKey = args[++i]; break;
                    case "--profile": profileArg = args[++i]; break;
                    case "--user-data-dir": userDataDir = args[++i]; break;
                    case "--no-ext-files": includeExt = false; break;
                    case "--no-registration": includeReg = false; break;
                    case "--quiet": quiet = true; break;
                    default: throw new Exception("未知参数：" + a);
                }
            }
            BrowserInfo b;
            if (userDataDir != null)
            {
                b = new BrowserInfo();
                b.Key = "custom";
                b.DisplayName = "自定义目录";
                b.UserDataDir = userDataDir;
                b.ProcessName = "";
            }
            else
            {
                b = FindBrowser(Core.DetectBrowsers(), browserKey);
                if (b == null) throw new Exception("未检测到浏览器：" + browserKey);
            }
            List<string> names = new List<string>();
            if (profileArg == null)
            {
                List<string> avail = Core.ListProfileNames(b.UserDataDir);
                if (avail.Contains("Default")) names.Add("Default");
                else if (avail.Count > 0) names.Add(avail[0]);
                else throw new Exception("没有找到可备份的配置文件");
            }
            else if (string.Equals(profileArg, "all", StringComparison.OrdinalIgnoreCase))
            {
                names = Core.ListProfileNames(b.UserDataDir);
            }
            else
            {
                foreach (string s in profileArg.Split(',')) if (s.Trim().Length > 0) names.Add(s.Trim());
            }
            if (output == null)
            {
                output = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                    "扩展备份_" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".zip");
            }

            BackupOptions opt = new BackupOptions();
            opt.UserDataDir = b.UserDataDir;
            opt.ProfileNames = names;
            opt.OutputZip = output;
            opt.IncludeExtensionFiles = includeExt;
            opt.IncludeRegistration = includeReg;
            int lastPct = -1;
            opt.Progress = delegate(string msg, int pct)
            {
                if (quiet) return;
                if (pct >= 100 || pct - lastPct >= 10) { lastPct = pct; Console.WriteLine("[{0,3}%] {1}", pct, msg); }
            };

            BackupResult res = Core.Backup(opt);
            Console.WriteLine("OK zip={0}", res.ZipPath);
            Console.WriteLine("SIZE {0}", res.ZipSize);
            Console.WriteLine("FILES {0}", res.FileCount);
            Console.WriteLine("SOURCE_BYTES {0}", res.SourceBytes);
            Console.WriteLine("EXTENSIONS {0}", res.ExtensionCount);
            Console.WriteLine("PROFILES {0}", string.Join(",", res.Profiles.ToArray()));
            foreach (string w in res.Warnings) Console.WriteLine("WARN {0}", w);
            return 0;
        }

        static int CmdRestore(string[] args)
        {
            if (args.Length < 2) throw new Exception("--restore 需要指定备份文件路径");
            string zip = args[1];
            string browserKey = "chrome", targetProfile = "Default", sourceProfile = null, userDataDir = null, mode = "full";
            bool kill = false, forceKill = false, noProc = false, quiet = false;
            for (int i = 2; i < args.Length; i++)
            {
                string a = args[i];
                switch (a)
                {
                    case "--browser": browserKey = args[++i]; break;
                    case "--profile": targetProfile = args[++i]; break;
                    case "--source-profile": sourceProfile = args[++i]; break;
                    case "--user-data-dir": userDataDir = args[++i]; break;
                    case "--mode": mode = args[++i].ToLowerInvariant(); break;
                    case "--kill": kill = true; break;
                    case "--force-kill": forceKill = true; kill = true; break;
                    case "--no-process-check": noProc = true; break;
                    case "--quiet": quiet = true; break;
                    default: throw new Exception("未知参数：" + a);
                }
            }
            if (mode != "full" && mode != "data") throw new Exception("--mode 只能是 full 或 data");

            string targetDir;
            string procName = "";
            string browserName = "自定义目录";
            if (userDataDir != null)
            {
                targetDir = userDataDir;
            }
            else
            {
                BrowserInfo b = FindBrowser(Core.DetectBrowsers(), browserKey);
                if (b == null) throw new Exception("未检测到浏览器：" + browserKey);
                targetDir = b.UserDataDir;
                procName = b.ProcessName;
                browserName = b.DisplayName;
            }

            if (userDataDir == null && !noProc && procName.Length > 0 && Core.IsProcessRunning(procName))
            {
                if (!kill) throw new Exception(browserName + " 正在运行，请先完全退出浏览器（或加 --kill / --force-kill 让程序自动关闭）");
                Console.WriteLine("检测到 " + browserName + " 正在运行，尝试关闭…");
                int remain = Core.CloseProcessesGracefully(procName, 12000);
                if (remain > 0 && forceKill)
                {
                    Core.KillProcesses(procName);
                    remain = Process.GetProcessesByName(procName).Length;
                }
                if (remain > 0) throw new Exception("仍有 " + remain + " 个浏览器进程未退出，请手动退出后重试（或加 --force-kill）");
            }

            RestoreOptions opt = new RestoreOptions();
            opt.ZipPath = zip;
            opt.SourceProfile = sourceProfile;
            opt.TargetUserDataDir = targetDir;
            opt.TargetProfile = targetProfile;
            opt.RestoreRegistration = (mode == "full");
            int lastPct = -1;
            opt.Progress = delegate(string msg, int pct)
            {
                if (quiet) return;
                if (pct >= 100 || pct - lastPct >= 10 || pct <= 10) { lastPct = pct; Console.WriteLine("[{0,3}%] {1}", pct, msg); }
            };

            RestoreResult res = Core.Restore(opt);
            Console.WriteLine("OK targetDir={0}", res.TargetProfileDir);
            Console.WriteLine("DATA_GROUPS {0}", res.DataGroups);
            Console.WriteLine("STORAGE_IDS {0}", res.StorageIds);
            Console.WriteLine("EXTENSIONS_COPIED {0}", res.ExtensionsCopied);
            Console.WriteLine("REGISTRATION_PRESENT {0}", res.RegistrationPresent);
            Console.WriteLine("REGISTRATION_RESTORED {0}", res.RegistrationRestored);
            Console.WriteLine("SAFETY_ZIP {0}", res.SafetyZip ?? "");
            foreach (string w in res.Warnings) Console.WriteLine("WARN {0}", w);
            return 0;
        }
    }

    // ======================================================================
    // 图形界面
    // ======================================================================
    class MainForm : Form
    {
        private List<BrowserInfo> browsers = new List<BrowserInfo>();
        private List<ProfileInfo> currentProfiles = new List<ProfileInfo>();
        private List<string> zipProfiles = new List<string>();
        private BackupInfoView loadedInfo = null;
        private bool working = false;
        private bool currentHasReg = false;

        private ComboBox cboBrowser;
        private CheckedListBox clbProfiles;
        private CheckBox chkExtFiles;
        private Button btnBackup;
        private Label lblBackupHint;

        private TextBox txtZip;
        private Button btnBrowse;
        private Label lblInfo;
        private ComboBox cboSourceProfile;
        private ComboBox cboTargetBrowser;
        private ComboBox cboTargetProfile;
        private RadioButton rbFull;
        private RadioButton rbData;
        private Button btnRestore;
        private Label lblRestoreHint;

        private Label lblStatus;
        private ProgressBar progressBar;
        private TextBox txtLog;

        private static readonly Color ColPrimary = Color.FromArgb(37, 99, 235);
        private static readonly Color ColPrimary2 = Color.FromArgb(79, 70, 229);
        private static readonly Color ColOrange = Color.FromArgb(234, 88, 12);
        private static readonly Color ColText = Color.FromArgb(31, 41, 55);
        private static readonly Color ColMuted = Color.FromArgb(107, 114, 128);
        private static readonly Color ColLine = Color.FromArgb(229, 231, 235);

        public MainForm()
        {
            BuildUi();
            LoadBrowsers();
        }

        private void BuildUi()
        {
            this.Text = "浏览器扩展备份与迁移";
            this.ClientSize = new Size(780, 728);
            this.FormBorderStyle = FormBorderStyle.FixedSingle;
            this.MaximizeBox = false;
            this.StartPosition = FormStartPosition.CenterScreen;
            this.BackColor = Color.FromArgb(244, 246, 251);
            this.Font = new Font("Microsoft YaHei UI", 9F);
            this.AutoScaleMode = AutoScaleMode.None;
            try { this.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            // ---------- 顶部横幅 ----------
            Panel header = new Panel();
            header.Location = new Point(0, 0);
            header.Size = new Size(780, 72);
            header.Paint += delegate(object s, PaintEventArgs e)
            {
                using (LinearGradientBrush br = new LinearGradientBrush(header.ClientRectangle, ColPrimary, ColPrimary2, 20f))
                    e.Graphics.FillRectangle(br, header.ClientRectangle);
            };
            this.Controls.Add(header);

            PictureBox logo = new PictureBox();
            logo.Location = new Point(20, 16);
            logo.Size = new Size(40, 40);
            logo.SizeMode = PictureBoxSizeMode.Zoom;
            logo.BackColor = Color.Transparent;
            try
            {
                Icon ic = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (ic != null) logo.Image = ic.ToBitmap();
            }
            catch { }
            header.Controls.Add(logo);

            Label lblTitle = new Label();
            lblTitle.Text = "浏览器扩展备份与迁移";
            lblTitle.AutoSize = true;
            lblTitle.Location = new Point(72, 11);
            lblTitle.ForeColor = Color.White;
            lblTitle.BackColor = Color.Transparent;
            lblTitle.Font = new Font("Microsoft YaHei UI", 15F, FontStyle.Bold);
            header.Controls.Add(lblTitle);

            Label lblSub = new Label();
            lblSub.Text = "一键备份 Chrome / Edge 的全部扩展与设置 · 换电脑一键恢复";
            lblSub.AutoSize = true;
            lblSub.Location = new Point(74, 42);
            lblSub.ForeColor = Color.FromArgb(219, 234, 254);
            lblSub.BackColor = Color.Transparent;
            lblSub.Font = new Font("Microsoft YaHei UI", 8.5F);
            header.Controls.Add(lblSub);

            // ---------- 卡片 1：备份 ----------
            Panel p1 = MakeCard(new Point(18, 84), new Size(744, 252));
            this.Controls.Add(p1);

            Label l1 = new Label();
            l1.Text = "① 备份本机扩展与设置";
            l1.AutoSize = true;
            l1.Location = new Point(18, 13);
            l1.Font = new Font("Microsoft YaHei UI", 11F, FontStyle.Bold);
            l1.ForeColor = ColText;
            p1.Controls.Add(l1);

            Label lb = new Label();
            lb.Text = "浏览器";
            lb.AutoSize = true;
            lb.Location = new Point(18, 50);
            lb.ForeColor = Color.FromArgb(55, 65, 81);
            p1.Controls.Add(lb);

            cboBrowser = new ComboBox();
            cboBrowser.DropDownStyle = ComboBoxStyle.DropDownList;
            cboBrowser.Location = new Point(72, 46);
            cboBrowser.Size = new Size(180, 26);
            cboBrowser.SelectedIndexChanged += delegate { FillProfiles(); };
            p1.Controls.Add(cboBrowser);

            Label lb2 = new Label();
            lb2.Text = "可勾选多个配置文件一起打包；将备份扩展设置数据 + 扩展程序本体 + 注册信息";
            lb2.AutoSize = true;
            lb2.Location = new Point(268, 50);
            lb2.ForeColor = ColMuted;
            lb2.Font = new Font("Microsoft YaHei UI", 8.5F);
            p1.Controls.Add(lb2);

            clbProfiles = new CheckedListBox();
            clbProfiles.Location = new Point(18, 82);
            clbProfiles.Size = new Size(708, 84);
            clbProfiles.CheckOnClick = true;
            clbProfiles.IntegralHeight = false;
            clbProfiles.BorderStyle = BorderStyle.FixedSingle;
            p1.Controls.Add(clbProfiles);

            chkExtFiles = new CheckBox();
            chkExtFiles.Text = "包含扩展程序本体（约 250 MB，换电脑离线恢复时无需再从商店下载）";
            chkExtFiles.AutoSize = true;
            chkExtFiles.Checked = true;
            chkExtFiles.Location = new Point(18, 176);
            chkExtFiles.ForeColor = ColText;
            p1.Controls.Add(chkExtFiles);

            btnBackup = new Button();
            btnBackup.Text = "一键备份";
            btnBackup.Location = new Point(18, 204);
            btnBackup.Size = new Size(150, 36);
            StyleButton(btnBackup, ColPrimary, Color.White, 10F);
            btnBackup.Click += delegate { OnBackupClick(); };
            p1.Controls.Add(btnBackup);

            lblBackupHint = new Label();
            lblBackupHint.Text = "备份文件默认保存到桌面，也可以自行选择位置";
            lblBackupHint.AutoSize = true;
            lblBackupHint.Location = new Point(184, 214);
            lblBackupHint.ForeColor = ColMuted;
            lblBackupHint.Font = new Font("Microsoft YaHei UI", 8.5F);
            p1.Controls.Add(lblBackupHint);

            // ---------- 卡片 2：恢复 ----------
            Panel p2 = MakeCard(new Point(18, 346), new Size(744, 252));
            this.Controls.Add(p2);

            Label l2 = new Label();
            l2.Text = "② 从备份文件恢复";
            l2.AutoSize = true;
            l2.Location = new Point(18, 13);
            l2.Font = new Font("Microsoft YaHei UI", 11F, FontStyle.Bold);
            l2.ForeColor = ColText;
            p2.Controls.Add(l2);

            Label lz = new Label();
            lz.Text = "备份文件";
            lz.AutoSize = true;
            lz.Location = new Point(18, 50);
            lz.ForeColor = Color.FromArgb(55, 65, 81);
            p2.Controls.Add(lz);

            txtZip = new TextBox();
            txtZip.Location = new Point(80, 46);
            txtZip.Size = new Size(534, 26);
            p2.Controls.Add(txtZip);

            btnBrowse = new Button();
            btnBrowse.Text = "选择备份…";
            btnBrowse.Location = new Point(622, 44);
            btnBrowse.Size = new Size(104, 29);
            StyleButton(btnBrowse, Color.FromArgb(224, 231, 255), Color.FromArgb(55, 48, 163), 9F);
            btnBrowse.Click += delegate { OnBrowseClick(); };
            p2.Controls.Add(btnBrowse);

            lblInfo = new Label();
            lblInfo.Text = "尚未选择备份文件（.zip）";
            lblInfo.AutoSize = false;
            lblInfo.AutoEllipsis = true;
            lblInfo.Location = new Point(18, 79);
            lblInfo.Size = new Size(708, 18);
            lblInfo.ForeColor = ColMuted;
            lblInfo.Font = new Font("Microsoft YaHei UI", 8.5F);
            p2.Controls.Add(lblInfo);

            Label ls = new Label();
            ls.Text = "源配置";
            ls.AutoSize = true;
            ls.Location = new Point(18, 110);
            ls.ForeColor = Color.FromArgb(55, 65, 81);
            p2.Controls.Add(ls);

            cboSourceProfile = new ComboBox();
            cboSourceProfile.DropDownStyle = ComboBoxStyle.DropDownList;
            cboSourceProfile.Location = new Point(72, 106);
            cboSourceProfile.Size = new Size(110, 26);
            cboSourceProfile.Enabled = false;
            cboSourceProfile.SelectedIndexChanged += delegate { OnSourceProfileChanged(); };
            p2.Controls.Add(cboSourceProfile);

            Label lt = new Label();
            lt.Text = "目标浏览器";
            lt.AutoSize = true;
            lt.Location = new Point(196, 110);
            lt.ForeColor = Color.FromArgb(55, 65, 81);
            p2.Controls.Add(lt);

            cboTargetBrowser = new ComboBox();
            cboTargetBrowser.DropDownStyle = ComboBoxStyle.DropDownList;
            cboTargetBrowser.Location = new Point(270, 106);
            cboTargetBrowser.Size = new Size(146, 26);
            cboTargetBrowser.SelectedIndexChanged += delegate { FillTargetProfiles(); };
            p2.Controls.Add(cboTargetBrowser);

            Label lp = new Label();
            lp.Text = "目标配置";
            lp.AutoSize = true;
            lp.Location = new Point(430, 110);
            lp.ForeColor = Color.FromArgb(55, 65, 81);
            p2.Controls.Add(lp);

            cboTargetProfile = new ComboBox();
            cboTargetProfile.DropDownStyle = ComboBoxStyle.DropDown;
            cboTargetProfile.Location = new Point(500, 106);
            cboTargetProfile.Size = new Size(150, 26);
            cboTargetProfile.Text = "Default";
            p2.Controls.Add(cboTargetProfile);

            rbFull = new RadioButton();
            rbFull.Text = "完整迁移：连同浏览器偏好与扩展注册信息一起恢复（换电脑推荐，会覆盖目标配置的偏好设置）";
            rbFull.AutoSize = true;
            rbFull.Checked = true;
            rbFull.Location = new Point(18, 142);
            rbFull.ForeColor = ColText;
            rbFull.Font = new Font("Microsoft YaHei UI", 8.5F);
            p2.Controls.Add(rbFull);

            rbData = new RadioButton();
            rbData.Text = "仅恢复扩展数据：不改目标浏览器配置（目标机已装好同款扩展时用，恢复后扩展的设置生效）";
            rbData.AutoSize = true;
            rbData.Location = new Point(18, 167);
            rbData.ForeColor = ColText;
            rbData.Font = new Font("Microsoft YaHei UI", 8.5F);
            p2.Controls.Add(rbData);

            btnRestore = new Button();
            btnRestore.Text = "开始恢复";
            btnRestore.Location = new Point(18, 198);
            btnRestore.Size = new Size(150, 36);
            StyleButton(btnRestore, ColOrange, Color.White, 10F);
            btnRestore.Click += delegate { OnRestoreClick(); };
            p2.Controls.Add(btnRestore);

            lblRestoreHint = new Label();
            lblRestoreHint.Text = "恢复前会自动关闭目标浏览器，并先把当前扩展数据备份到 pre-restore 目录";
            lblRestoreHint.AutoSize = true;
            lblRestoreHint.Location = new Point(184, 208);
            lblRestoreHint.ForeColor = ColMuted;
            lblRestoreHint.Font = new Font("Microsoft YaHei UI", 8.5F);
            p2.Controls.Add(lblRestoreHint);

            // ---------- 底部状态 ----------
            lblStatus = new Label();
            lblStatus.Text = "就绪";
            lblStatus.AutoSize = false;
            lblStatus.AutoEllipsis = true;
            lblStatus.Location = new Point(22, 608);
            lblStatus.Size = new Size(736, 18);
            lblStatus.ForeColor = Color.FromArgb(55, 65, 81);
            this.Controls.Add(lblStatus);

            progressBar = new ProgressBar();
            progressBar.Location = new Point(22, 630);
            progressBar.Size = new Size(736, 14);
            progressBar.Minimum = 0;
            progressBar.Maximum = 100;
            progressBar.Style = ProgressBarStyle.Continuous;
            this.Controls.Add(progressBar);

            txtLog = new TextBox();
            txtLog.Location = new Point(22, 650);
            txtLog.Size = new Size(736, 66);
            txtLog.Multiline = true;
            txtLog.ReadOnly = true;
            txtLog.ScrollBars = ScrollBars.Vertical;
            txtLog.BackColor = Color.White;
            txtLog.BorderStyle = BorderStyle.FixedSingle;
            txtLog.Font = new Font("Microsoft YaHei UI", 8.5F);
            this.Controls.Add(txtLog);

            this.FormClosing += delegate(object s, FormClosingEventArgs e)
            {
                if (working)
                {
                    e.Cancel = true;
                    MessageBox.Show(this, "任务正在进行中，请等待完成后再关闭。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            };
        }

        private Panel MakeCard(Point loc, Size size)
        {
            Panel p = new Panel();
            p.Location = loc;
            p.Size = size;
            p.BackColor = Color.White;
            p.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen pen = new Pen(ColLine, 1f))
                    e.Graphics.DrawRectangle(pen, 0, 0, p.Width - 1, p.Height - 1);
            };
            return p;
        }

        private void StyleButton(Button btn, Color back, Color fore, float fontSize)
        {
            btn.FlatStyle = FlatStyle.Flat;
            btn.FlatAppearance.BorderSize = 0;
            btn.BackColor = back;
            btn.ForeColor = fore;
            btn.Font = new Font("Microsoft YaHei UI", fontSize, FontStyle.Bold);
            btn.Cursor = Cursors.Hand;
            btn.UseVisualStyleBackColor = false;
        }

        private void LoadBrowsers()
        {
            browsers = Core.DetectBrowsers();
            cboBrowser.Items.Clear();
            cboTargetBrowser.Items.Clear();
            foreach (BrowserInfo b in browsers)
            {
                cboBrowser.Items.Add(b);
                cboTargetBrowser.Items.Add(b);
            }
            if (browsers.Count > 0)
            {
                cboBrowser.SelectedIndex = 0;
                cboTargetBrowser.SelectedIndex = 0;
            }
            else
            {
                Log("未检测到 Chrome 或 Edge 的用户数据目录，请先安装并使用对应浏览器。");
                lblStatus.Text = "未检测到可用的浏览器";
                btnBackup.Enabled = false;
                btnRestore.Enabled = false;
            }
        }

        private void FillProfiles()
        {
            clbProfiles.Items.Clear();
            currentProfiles.Clear();
            BrowserInfo b = cboBrowser.SelectedItem as BrowserInfo;
            if (b == null) return;
            cboBrowser.Enabled = false;
            this.Cursor = Cursors.WaitCursor;
            Application.DoEvents();
            try
            {
                currentProfiles = Core.GetProfiles(b.UserDataDir);
                for (int i = 0; i < currentProfiles.Count; i++)
                {
                    ProfileInfo p = currentProfiles[i];
                    string text = string.Format("{0}    （{1} 个扩展）", p.Name, p.KnownCount);
                    clbProfiles.Items.Add(text, i == 0);
                }
            }
            catch (Exception ex)
            {
                Log("读取配置文件失败：" + ex.Message);
            }
            finally
            {
                cboBrowser.Enabled = true;
                this.Cursor = Cursors.Default;
            }
            if (currentProfiles.Count == 0) Log("该浏览器下没有找到配置文件（Default / Profile N）。");
        }

        private void FillTargetProfiles()
        {
            cboTargetProfile.Items.Clear();
            BrowserInfo b = cboTargetBrowser.SelectedItem as BrowserInfo;
            if (b == null) return;
            List<string> names = Core.ListProfileNames(b.UserDataDir);
            foreach (string n in names) cboTargetProfile.Items.Add(n);
            if (names.Contains("Default")) cboTargetProfile.Text = "Default";
            else if (names.Count > 0) cboTargetProfile.Text = names[0];
            else cboTargetProfile.Text = "Default";
        }

        private void Log(string s)
        {
            if (txtLog == null) return;
            if (txtLog.TextLength > 200000) txtLog.Clear();
            txtLog.AppendText("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + s + "\r\n");
        }

        private void SetWorking(bool busy, string status)
        {
            working = busy;
            btnBackup.Enabled = !busy && browsers.Count > 0;
            btnRestore.Enabled = !busy && browsers.Count > 0;
            btnBrowse.Enabled = !busy;
            cboBrowser.Enabled = !busy && browsers.Count > 0;
            clbProfiles.Enabled = !busy;
            chkExtFiles.Enabled = !busy;
            cboTargetBrowser.Enabled = !busy && browsers.Count > 0;
            cboTargetProfile.Enabled = !busy;
            cboSourceProfile.Enabled = !busy && cboSourceProfile.Items.Count > 0;
            rbFull.Enabled = !busy && currentHasReg;
            rbData.Enabled = !busy;
            if (busy) { progressBar.Value = 0; progressBar.Style = ProgressBarStyle.Continuous; }
            if (status != null) lblStatus.Text = status;
        }

        private void OpenInExplorer(string path)
        {
            try { Process.Start("explorer.exe", "/select,\"" + path + "\""); } catch { }
        }

        // ------------------------- 备份 -------------------------

        private void OnBackupClick()
        {
            if (working) return;
            BrowserInfo b = cboBrowser.SelectedItem as BrowserInfo;
            if (b == null) { MessageBox.Show(this, "未检测到可备份的浏览器。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            List<string> sel = new List<string>();
            foreach (int i in clbProfiles.CheckedIndices)
                if (i < currentProfiles.Count) sel.Add(currentProfiles[i].Name);
            if (sel.Count == 0) { MessageBox.Show(this, "请至少勾选一个配置文件。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }

            if (Core.IsProcessRunning(b.ProcessName))
            {
                DialogResult wr = MessageBox.Show(this,
                    b.DisplayName + " 正在运行。\n\n建议先关闭浏览器再备份，数据更完整；直接继续也可以备份，但极少数正在写入的文件可能被跳过。\n\n是否继续备份？",
                    "浏览器正在运行", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                if (wr != DialogResult.Yes) return;
            }

            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            using (SaveFileDialog sfd = new SaveFileDialog())
            {
                sfd.Title = "选择备份文件保存位置";
                sfd.Filter = "备份文件 (*.zip)|*.zip";
                sfd.InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                sfd.FileName = (b.Key == "chrome" ? "Chrome" : (b.Key == "edge" ? "Edge" : "浏览器")) + "扩展备份_" + stamp + ".zip";
                sfd.OverwritePrompt = true;
                if (sfd.ShowDialog(this) != DialogResult.OK) return;

                BackupOptions opt = new BackupOptions();
                opt.UserDataDir = b.UserDataDir;
                opt.ProfileNames = sel;
                opt.OutputZip = sfd.FileName;
                opt.IncludeExtensionFiles = chkExtFiles.Checked;
                opt.IncludeRegistration = true;
                StartBackup(opt);
            }
        }

        private void StartBackup(BackupOptions opt)
        {
            SetWorking(true, "正在扫描并打包…");
            Log("开始备份：" + string.Join("、", opt.ProfileNames.ToArray()) + " → " + opt.OutputZip);
            opt.Progress = delegate(string msg, int pct)
            {
                try
                {
                    if (this.IsDisposed) return;
                    this.BeginInvoke(new Action(delegate()
                    {
                        if (working)
                        {
                            if (msg != null) lblStatus.Text = msg;
                            if (pct >= 0 && pct <= 100) progressBar.Value = pct;
                        }
                    }));
                }
                catch { }
            };
            Thread t = new Thread(delegate()
            {
                try
                {
                    BackupResult res = Core.Backup(opt);
                    try { this.BeginInvoke(new Action(delegate() { OnBackupDone(res); })); } catch { }
                }
                catch (Exception ex)
                {
                    try { this.BeginInvoke(new Action(delegate() { OnWorkError("备份失败", ex); })); } catch { }
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        private void OnBackupDone(BackupResult res)
        {
            SetWorking(false, "备份完成");
            progressBar.Value = 100;
            int skipped = 0;
            foreach (string w in res.Warnings) if (w.StartsWith("跳过无法读取")) skipped++;
            string summary = string.Format(
                "备份完成！\n\n文件：{0}\n大小：{1}（源数据 {2}，共 {3} 个文件）\n配置文件：{4}\n扩展数量：{5} 个{6}",
                res.ZipPath, Core.FormatSize(res.ZipSize), Core.FormatSize(res.SourceBytes), res.FileCount,
                string.Join("、", res.Profiles.ToArray()), res.ExtensionCount,
                skipped > 0 ? "\n\n提示：有 " + skipped + " 个文件因被占用被跳过（建议关闭浏览器后重新备份）。" : "");
            Log(string.Format("备份完成：{0}（{1}，{2} 个文件，{3} 个扩展）", res.ZipPath, Core.FormatSize(res.ZipSize), res.FileCount, res.ExtensionCount));
            if (res.Warnings.Count > 0)
            {
                Log("警告 " + res.Warnings.Count + " 条：");
                foreach (string w in res.Warnings.Take(30)) Log("  " + w);
            }
            lblBackupHint.Text = "上次备份：" + res.ZipPath;
            DialogResult r = MessageBox.Show(this, summary + "\n\n是否打开备份所在文件夹？", "备份完成", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
            if (r == DialogResult.Yes) OpenInExplorer(res.ZipPath);
        }

        // ------------------------- 恢复 -------------------------

        private void OnBrowseClick()
        {
            using (OpenFileDialog ofd = new OpenFileDialog())
            {
                ofd.Title = "选择备份文件";
                ofd.Filter = "备份文件 (*.zip)|*.zip|所有文件 (*.*)|*.*";
                ofd.CheckFileExists = true;
                ofd.InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                if (ofd.ShowDialog(this) != DialogResult.OK) return;
                LoadZipInfo(ofd.FileName);
            }
        }

        private void LoadZipInfo(string path)
        {
            try
            {
                this.Cursor = Cursors.WaitCursor;
                BackupInfoView v = Core.ReadBackupInfo(path);
                loadedInfo = v;
                txtZip.Text = path;
                zipProfiles = v.Profiles;
                cboSourceProfile.Items.Clear();
                foreach (string p in zipProfiles) cboSourceProfile.Items.Add(p);
                cboSourceProfile.Enabled = zipProfiles.Count > 0;
                if (zipProfiles.Count > 0) cboSourceProfile.SelectedIndex = 0;

                string created = string.IsNullOrEmpty(v.CreatedAt) ? "未知" : v.CreatedAt;
                string comp = string.IsNullOrEmpty(v.Computer) ? "未知" : v.Computer;
                string br = string.IsNullOrEmpty(v.SourceBrowser) ? "未知浏览器" : v.SourceBrowser;
                lblInfo.Text = string.Format("备份时间 {0} · 来源电脑 {1} · {2} · 扩展 {3} 个 · 含扩展本体：{4} · 配置文件：{5}",
                    created, comp, br, v.TotalExtensions >= 0 ? v.TotalExtensions.ToString() : "?", v.IncludeExtensionFiles ? "是" : "否",
                    string.Join("、", zipProfiles.ToArray()));
                UpdateRegistrationMode();
                Log("已载入备份：" + path);
                if (!v.IncludeExtensionFiles)
                    Log("注意：该备份未包含扩展程序本体（Extensions），新电脑需要自行安装同款扩展后才能使用恢复的数据。");
            }
            catch (Exception ex)
            {
                loadedInfo = null;
                zipProfiles.Clear();
                cboSourceProfile.Items.Clear();
                cboSourceProfile.Enabled = false;
                currentHasReg = false;
                rbFull.Enabled = false;
                txtZip.Text = path;
                lblInfo.Text = "无法读取该文件：" + ex.Message;
                MessageBox.Show(this, "读取备份文件失败：\n\n" + ex.Message, "提示", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally { this.Cursor = Cursors.Default; }
        }

        private void OnSourceProfileChanged()
        {
            UpdateRegistrationMode();
        }

        private void UpdateRegistrationMode()
        {
            string src = cboSourceProfile.SelectedItem as string;
            currentHasReg = false;
            if (loadedInfo != null && !string.IsNullOrEmpty(src))
            {
                try { currentHasReg = Core.ZipHasRegistration(txtZip.Text, src); } catch { }
            }
            rbFull.Enabled = !working && currentHasReg;
            if (!currentHasReg)
            {
                rbData.Checked = true;
            }
            else
            {
                rbFull.Checked = true;
            }
        }

        private void OnRestoreClick()
        {
            if (working) return;
            if (loadedInfo == null || string.IsNullOrEmpty(txtZip.Text) || !File.Exists(txtZip.Text))
            {
                MessageBox.Show(this, "请先选择一个有效的备份文件（.zip）。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            BrowserInfo tb = cboTargetBrowser.SelectedItem as BrowserInfo;
            if (tb == null) { MessageBox.Show(this, "未检测到目标浏览器。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            string targetProfile = (cboTargetProfile.Text ?? "").Trim();
            if (targetProfile.Length == 0) { MessageBox.Show(this, "请填写目标配置名称（例如 Default）。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            if (targetProfile.IndexOfAny(new char[] { '\\', '/', ':', '*', '?', '"', '<', '>', '|' }) >= 0 || targetProfile.Contains(".."))
            {
                MessageBox.Show(this, "目标配置名称包含非法字符。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            string sourceProfile = cboSourceProfile.SelectedItem as string;
            if (string.IsNullOrEmpty(sourceProfile)) sourceProfile = zipProfiles.Count > 0 ? zipProfiles[0] : "Default";
            bool full = rbFull.Checked && currentHasReg;

            string modeText = full
                ? "完整迁移（会覆盖目标配置的浏览器偏好与扩展注册信息）"
                : "仅恢复扩展数据（不改动目标浏览器配置）";
            string confirm = string.Format(
                "即将把备份中的「{0}」配置恢复到：\n\n浏览器：{1}\n目标配置：{2}\n恢复模式：{3}\n\n恢复前会自动把目标配置现有的扩展数据备份到 pre-restore 目录；扩展数据与已存在的扩展程序会被替换。\n\n确定继续吗？",
                sourceProfile, tb.DisplayName, targetProfile, modeText);
            if (MessageBox.Show(this, confirm, "确认恢复", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;

            // 关闭目标浏览器
            if (Core.IsProcessRunning(tb.ProcessName))
            {
                DialogResult r = MessageBox.Show(this,
                    "检测到 " + tb.DisplayName + " 正在运行，恢复前必须先关闭浏览器。\n\n是否现在自动关闭 " + tb.DisplayName + "？",
                    "需要关闭浏览器", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                if (r != DialogResult.Yes) return;
                lblStatus.Text = "正在关闭 " + tb.DisplayName + "…";
                this.Cursor = Cursors.WaitCursor;
                Application.DoEvents();
                int remain = Core.CloseProcessesGracefully(tb.ProcessName, 12000);
                this.Cursor = Cursors.Default;
                if (remain > 0)
                {
                    r = MessageBox.Show(this,
                        "还有 " + remain + " 个 " + tb.DisplayName + " 后台进程没有退出。\n\n是否强制结束？（强制结束可能导致浏览器里未保存的表单丢失）",
                        "仍有进程在运行", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
                    if (r != DialogResult.Yes) return;
                    Core.KillProcesses(tb.ProcessName);
                    if (Core.IsProcessRunning(tb.ProcessName))
                    {
                        MessageBox.Show(this, "浏览器仍在运行，请手动完全退出后重试。", "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                }
            }

            RestoreOptions opt = new RestoreOptions();
            opt.ZipPath = txtZip.Text;
            opt.SourceProfile = sourceProfile;
            opt.TargetUserDataDir = tb.UserDataDir;
            opt.TargetProfile = targetProfile;
            opt.RestoreRegistration = full;
            StartRestore(opt, tb.DisplayName, full);
        }

        private void StartRestore(RestoreOptions opt, string browserName, bool full)
        {
            SetWorking(true, "正在准备恢复…");
            Log(string.Format("开始恢复：源配置 {0} → {1}\\{2}，模式：{3}", opt.SourceProfile, browserName, opt.TargetProfile, full ? "完整迁移" : "仅扩展数据"));
            opt.Progress = delegate(string msg, int pct)
            {
                try
                {
                    if (this.IsDisposed) return;
                    this.BeginInvoke(new Action(delegate()
                    {
                        if (working)
                        {
                            if (msg != null) lblStatus.Text = msg;
                            if (pct >= 0 && pct <= 100) progressBar.Value = pct;
                        }
                    }));
                }
                catch { }
            };
            Thread t = new Thread(delegate()
            {
                try
                {
                    RestoreResult res = Core.Restore(opt);
                    try { this.BeginInvoke(new Action(delegate() { OnRestoreDone(res, browserName, full); })); } catch { }
                }
                catch (Exception ex)
                {
                    try { this.BeginInvoke(new Action(delegate() { OnWorkError("恢复失败", ex); })); } catch { }
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        private void OnRestoreDone(RestoreResult res, string browserName, bool full)
        {
            SetWorking(false, "恢复完成");
            progressBar.Value = 100;
            string regText = res.RegistrationRestored ? "已恢复（浏览器偏好与扩展注册信息）" : (full ? "未恢复（备份中缺少注册信息）" : "未改动（仅恢复扩展数据）");
            string safetyText = string.IsNullOrEmpty(res.SafetyZip) ? "无（目标配置原本没有扩展数据）" : res.SafetyZip;
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("恢复完成！");
            sb.AppendLine();
            sb.AppendLine("目标配置：" + res.TargetProfileDir);
            sb.AppendLine("扩展程序：已恢复 " + res.ExtensionsCopied + " 个");
            sb.AppendLine("扩展数据：已恢复 " + res.StorageIds + " 个扩展的存储、" + res.DataGroups + " 组数据目录");
            sb.AppendLine("注册信息：" + regText);
            sb.AppendLine("保险备份：" + safetyText);
            if (res.Warnings.Count > 0) sb.AppendLine("警告：" + res.Warnings.Count + " 条（见日志）");
            sb.AppendLine();
            if (full && res.RegistrationRestored)
                sb.AppendLine("请重新打开 " + browserName + "，访问 chrome://extensions 检查扩展是否都在；若个别扩展显示被停用，手动开启即可。");
            else
                sb.AppendLine("如果 " + browserName + " 里还没有这些扩展：请先在扩展商店安装同款扩展（扩展 ID 相同），恢复的数据会自动生效；备份压缩包内的“扩展清单.html”列出了全部扩展和商店链接。");

            Log("恢复完成：" + res.TargetProfileDir);
            Log("  扩展程序 " + res.ExtensionsCopied + " 个，存储 " + res.StorageIds + " 个，数据目录 " + res.DataGroups + " 组，注册信息：" + (res.RegistrationRestored ? "已恢复" : "未恢复"));
            Log("  保险备份：" + safetyText);
            foreach (string w in res.Warnings.Take(30)) Log("  警告：" + w);

            MessageBox.Show(this, sb.ToString(), "恢复完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
            if (!string.IsNullOrEmpty(res.SafetyZip)) lblBackupHint.Text = "最近一次保险备份：" + res.SafetyZip;
        }

        private void OnWorkError(string title, Exception ex)
        {
            SetWorking(false, title);
            Log(title + "：" + ex.Message);
            MessageBox.Show(this, title + "：\n\n" + ex.Message, title, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}