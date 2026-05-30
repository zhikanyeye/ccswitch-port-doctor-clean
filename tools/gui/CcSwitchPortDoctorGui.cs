using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace CcSwitchPortDoctor
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            if (args.Any(a => string.Equals(a, "--fix-on-start", StringComparison.OrdinalIgnoreCase)))
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                var form = new MainForm(true);
                Application.Run(form);
                return;
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm(false));
        }
    }

    internal sealed class MainForm : Form
    {
        private readonly TextBox logBox;
        private readonly Label statusLabel;
        private readonly Button checkButton;
        private readonly Button fixButton;
        private readonly Button watchButton;
        private readonly Button stopWatchButton;
        private readonly CheckBox restartCcSwitchBox;
        private readonly CheckBox restartProxyBox;
        private readonly CheckBox stopConflictingProxyBox;
        private readonly CheckBox autoFixBox;
        private readonly Timer monitorTimer;
        private readonly Dictionary<string, long> logOffsets = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

        private bool monitoring;
        private DateTime lastAutoRepairAt = DateTime.MinValue;

        public MainForm(bool fixOnStart)
        {
            Text = "CC Switch / Clash 端口修复工具";
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(820, 560);
            Size = new Size(920, 640);
            Font = new Font("Microsoft YaHei UI", 9F);

            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 5,
                Padding = new Padding(16)
            };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(root);

            var title = new Label
            {
                Text = "CC Switch / Clash 端口修复工具",
                AutoSize = true,
                Font = new Font("Microsoft YaHei UI", 17F, FontStyle.Bold),
                ForeColor = Color.FromArgb(26, 32, 44),
                Margin = new Padding(0, 0, 0, 6)
            };
            root.Controls.Add(title, 0, 0);

            var hint = new Label
            {
                Text = "用于处理启动路由服务失败、启动代理服务器失败、地址绑定失败、os error 10013 等端口绑定问题。",
                AutoSize = true,
                ForeColor = Color.FromArgb(74, 85, 104),
                Margin = new Padding(0, 0, 0, 12)
            };
            root.Controls.Add(hint, 0, 1);

            var buttonPanel = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                WrapContents = true,
                Margin = new Padding(0, 0, 0, 10)
            };
            root.Controls.Add(buttonPanel, 0, 2);

            checkButton = MakeButton("检测", Color.FromArgb(49, 130, 206));
            checkButton.Click += (sender, e) => RunCheck();
            buttonPanel.Controls.Add(checkButton);

            fixButton = MakeButton("一键修复", Color.FromArgb(221, 107, 32));
            fixButton.Click += (sender, e) => RunFixWithElevationIfNeeded();
            buttonPanel.Controls.Add(fixButton);

            watchButton = MakeButton("开始监控", Color.FromArgb(47, 133, 90));
            watchButton.Click += (sender, e) => StartMonitoring();
            buttonPanel.Controls.Add(watchButton);

            stopWatchButton = MakeButton("停止监控", Color.FromArgb(113, 128, 150));
            stopWatchButton.Enabled = false;
            stopWatchButton.Click += (sender, e) => StopMonitoring();
            buttonPanel.Controls.Add(stopWatchButton);

            restartCcSwitchBox = new CheckBox { Text = "修复后重启 CC Switch", Checked = true, AutoSize = true, Margin = new Padding(16, 7, 8, 3) };
            buttonPanel.Controls.Add(restartCcSwitchBox);

            restartProxyBox = new CheckBox { Text = "修复后重启 Clash Verge", Checked = true, AutoSize = true, Margin = new Padding(8, 7, 8, 3) };
            buttonPanel.Controls.Add(restartProxyBox);

            stopConflictingProxyBox = new CheckBox { Text = "关闭冲突代理进程", Checked = false, AutoSize = true, Margin = new Padding(8, 7, 8, 3) };
            buttonPanel.Controls.Add(stopConflictingProxyBox);

            autoFixBox = new CheckBox { Text = "监控到错误后自动修复", Checked = true, AutoSize = true, Margin = new Padding(8, 7, 8, 3) };
            buttonPanel.Controls.Add(autoFixBox);

            logBox = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BackColor = Color.FromArgb(247, 250, 252),
                BorderStyle = BorderStyle.FixedSingle,
                Font = new Font("Consolas", 10F),
                Margin = new Padding(0, 0, 0, 10)
            };
            root.Controls.Add(logBox, 0, 3);

            statusLabel = new Label
            {
                Text = "状态：就绪",
                AutoSize = true,
                ForeColor = Color.FromArgb(45, 55, 72)
            };
            root.Controls.Add(statusLabel, 0, 4);

            monitorTimer = new Timer { Interval = 3000 };
            monitorTimer.Tick += (sender, e) => CheckLogsForBindErrors();

            Log("工具已启动。建议先点“检测”，确认当前端口状态。");
            Log(IsAdministrator() ? "当前权限：管理员。" : "当前权限：普通用户；一键修复时会自动请求管理员权限。");

            Shown += (sender, e) =>
            {
                if (fixOnStart)
                {
                    RunFix();
                }
            };
        }

        private static Button MakeButton(string text, Color color)
        {
            return new Button
            {
                Text = text,
                AutoSize = true,
                BackColor = color,
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Margin = new Padding(0, 0, 8, 8),
                Padding = new Padding(16, 6, 16, 6),
                UseVisualStyleBackColor = false
            };
        }

        private void RunCheck()
        {
            SetBusy(true, "正在检测...");
            try
            {
                Log("");
                Log("开始检测目标端口...");
                var results = Diagnose();
                PrintResults(results);
                if (results.Any(r => r.IsProblem))
                {
                    SetStatus("状态：发现端口问题，可点“一键修复”。");
                }
                else
                {
                    SetStatus("状态：未发现绑定冲突。");
                    Log("未发现需要修复的端口绑定问题。");
                }
            }
            finally
            {
                SetBusy(false, null);
            }
        }

        private void RunFixWithElevationIfNeeded()
        {
            if (!IsAdministrator())
            {
                RelaunchElevated("--fix-on-start");
                return;
            }

            RunFix();
        }

        private void RunFix()
        {
            SetBusy(true, "正在修复...");
            try
            {
                Log("");
                Log("开始修复。");
                var before = Diagnose();
                PrintResults(before);
                var bad = before.Where(r => r.IsProblem).ToList();

                if (bad.Count == 0)
                {
                    Log("未发现需要修复的端口绑定问题。");
                    SetStatus("状态：未发现绑定冲突。");
                    return;
                }

                foreach (var result in bad)
                {
                    foreach (var range in result.ExcludedRanges)
                    {
                        RunCommand("netsh", "interface ipv4 delete excludedportrange protocol=tcp startport=" + result.Port + " numberofports=1");
                    }
                }

                if (stopConflictingProxyBox.Checked)
                {
                    StopConflictingProxyProcesses(bad);
                }

                RestartWinNat();

                if (restartCcSwitchBox.Checked)
                {
                    RestartCcSwitch();
                }
                if (restartProxyBox.Checked)
                {
                    RestartClashVerge();
                }

                Log("修复动作完成，重新检测...");
                var after = Diagnose();
                PrintResults(after);
                SetStatus(after.Any(r => r.IsProblem) ? "状态：仍有问题，请查看日志。" : "状态：修复完成。");
            }
            finally
            {
                SetBusy(false, null);
            }
        }

        private List<PortResult> Diagnose()
        {
            var targets = GetTargets();
            var excludedRanges = GetExcludedPortRanges();
            var results = new List<PortResult>();

            foreach (var target in targets.OrderBy(t => t.Port))
            {
                var owners = GetPortOwners(target.Port);
                var excluded = excludedRanges.Where(r => target.Port >= r.Start && target.Port <= r.End).ToList();
                var bindLocal = TestBind("127.0.0.1", target.Port);
                var bindAny = TestBind("0.0.0.0", target.Port);
                var state = "OK";
                var isProblem = false;

                if (excluded.Count > 0)
                {
                    state = "RESERVED";
                    isProblem = true;
                }
                else if (owners.Count > 0)
                {
                    if (owners.Any(o => Regex.IsMatch(o.ProcessName, target.ExpectedProcessRegex, RegexOptions.IgnoreCase)))
                    {
                        state = "OK_" + target.Role.ToUpperInvariant() + "_LISTENING";
                    }
                    else
                    {
                        state = "OCCUPIED";
                        isProblem = true;
                    }
                }
                else if (!bindLocal.Ok || !bindAny.Ok)
                {
                    if (bindLocal.ErrorCode == 10013 || bindAny.ErrorCode == 10013)
                    {
                        state = "ACCESS_DENIED_10013";
                    }
                    else
                    {
                        state = "BIND_FAILED";
                    }
                    isProblem = true;
                }
                else
                {
                    state = "FREE";
                }

                results.Add(new PortResult
                {
                    Target = target,
                    Owners = owners,
                    ExcludedRanges = excluded,
                    BindLocal = bindLocal,
                    BindAny = bindAny,
                    State = state,
                    IsProblem = isProblem
                });
            }

            return results;
        }

        private List<PortTarget> GetTargets()
        {
            var targets = new List<PortTarget>
            {
                new PortTarget(15721, "ccswitch", "^cc-switch$")
            };

            foreach (var port in GetClashVergePorts())
            {
                targets.Add(new PortTarget(port, "proxy", "(clash|verge|mihomo|sing-box|v2ray|xray|nekoray)"));
            }

            return targets
                .GroupBy(t => t.Port)
                .Select(g => new PortTarget(g.Key, string.Join("+", g.Select(x => x.Role).Distinct().ToArray()), string.Join("|", g.Select(x => x.ExpectedProcessRegex).Distinct().ToArray())))
                .ToList();
        }

        private static IEnumerable<int> GetClashVergePorts()
        {
            var ports = new HashSet<int>();
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var baseDir = Path.Combine(appData, "io.github.clash-verge-rev.clash-verge-rev");
            var files = new[]
            {
                Path.Combine(baseDir, "clash-verge.yaml"),
                Path.Combine(baseDir, "clash-verge-check.yaml"),
                Path.Combine(baseDir, "config.yaml")
            };

            foreach (var file in files)
            {
                if (!File.Exists(file))
                {
                    continue;
                }

                int parsedPort;
                foreach (var line in File.ReadLines(file).Take(120))
                {
                    var m = Regex.Match(line, @"^\s*(mixed-port|socks-port|redir-port|tproxy-port):\s*(\d+)\s*$", RegexOptions.IgnoreCase);
                    if (m.Success && int.TryParse(m.Groups[2].Value, out parsedPort))
                    {
                        ports.Add(parsedPort);
                        continue;
                    }

                    m = Regex.Match(line, @"^\s*listen:\s*(?:0\.0\.0\.0|127\.0\.0\.1|\[::\])?:(\d+)\s*$", RegexOptions.IgnoreCase);
                    if (m.Success && int.TryParse(m.Groups[1].Value, out parsedPort))
                    {
                        ports.Add(parsedPort);
                        continue;
                    }

                    m = Regex.Match(line, @"^\s*listen:\s*:?\s*(\d+)\s*$", RegexOptions.IgnoreCase);
                    if (m.Success && int.TryParse(m.Groups[1].Value, out parsedPort))
                    {
                        ports.Add(parsedPort);
                    }
                }
            }

            return ports.Where(p => p > 0 && p < 65536);
        }

        private static List<ExcludedRange> GetExcludedPortRanges()
        {
            var list = new List<ExcludedRange>();
            var output = RunCapture("netsh", "interface ipv4 show excludedportrange protocol=tcp");
            foreach (var line in output.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None))
            {
                var m = Regex.Match(line, @"^\s*(\d+)\s+(\d+)");
                if (m.Success)
                {
                    list.Add(new ExcludedRange(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value)));
                }
            }
            return list;
        }

        private static List<PortOwner> GetPortOwners(int port)
        {
            var owners = new List<PortOwner>();
            var output = RunCapture("netstat", "-ano -p tcp");
            foreach (var line in output.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None))
            {
                var m = Regex.Match(line, @"^\s*TCP\s+(.+):" + port + @"\s+\S+\s+LISTENING\s+(\d+)\s*$", RegexOptions.IgnoreCase);
                if (!m.Success)
                {
                    continue;
                }

                var pid = int.Parse(m.Groups[2].Value);
                string processName = "unknown";
                string path = "";
                try
                {
                    var proc = Process.GetProcessById(pid);
                    processName = proc.ProcessName;
                    try { path = proc.MainModule.FileName; } catch { path = ""; }
                }
                catch
                {
                    processName = "unknown";
                }

                owners.Add(new PortOwner
                {
                    LocalAddress = m.Groups[1].Value,
                    Port = port,
                    Pid = pid,
                    ProcessName = processName,
                    Path = path
                });
            }
            return owners;
        }

        private static BindResult TestBind(string address, int port)
        {
            TcpListener listener = null;
            try
            {
                listener = new TcpListener(IPAddress.Parse(address), port);
                listener.Start();
                return new BindResult(true, 0, "bind ok");
            }
            catch (SocketException ex)
            {
                return new BindResult(false, ex.ErrorCode, ex.Message);
            }
            catch (Exception ex)
            {
                return new BindResult(false, -1, ex.Message);
            }
            finally
            {
                if (listener != null)
                {
                    listener.Stop();
                }
            }
        }

        private void PrintResults(List<PortResult> results)
        {
            foreach (var result in results)
            {
                Log("端口 " + result.Port + " (" + result.Target.Role + "): " + result.State);
                foreach (var owner in result.Owners)
                {
                    Log("  监听进程: " + owner.LocalAddress + ":" + owner.Port + " pid=" + owner.Pid + " process=" + owner.ProcessName + " path=" + owner.Path);
                }
                foreach (var range in result.ExcludedRanges)
                {
                    Log("  系统保留端口段: " + range.Start + "-" + range.End);
                }
                if (Regex.IsMatch(result.State, @"^OK_.+_LISTENING$"))
                {
                    Log("  目标进程已正常监听；端口已被正常占用，省略 bind 失败细节。");
                }
                else if (result.State == "FREE")
                {
                    Log("  端口当前空闲；这不是端口绑定冲突。");
                }
                else if (result.State == "ACCESS_DENIED_10013" || result.State == "BIND_FAILED")
                {
                    if (!result.BindLocal.Ok)
                    {
                        Log("  bind 127.0.0.1 失败: " + result.BindLocal.ErrorCode + " " + result.BindLocal.Message);
                    }
                    if (!result.BindAny.Ok)
                    {
                        Log("  bind 0.0.0.0 失败: " + result.BindAny.ErrorCode + " " + result.BindAny.Message);
                    }
                }
            }
        }

        private void RestartWinNat()
        {
            Log("刷新 WinNAT 服务...");
            RunCommand("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -Command \"Restart-Service -Name WinNAT -Force -ErrorAction SilentlyContinue\"");
        }

        private void RestartCcSwitch()
        {
            Log("重启 CC Switch...");
            StopProcesses("cc-switch");
            var exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "CC Switch", "cc-switch.exe");
            StartIfExists(exe);
        }

        private void RestartClashVerge()
        {
            Log("重启 Clash Verge...");
            StopProcesses("clash-verge", "verge-mihomo", "verge-mihomo-alpha");
            var candidates = new[]
            {
                @"E:\Clash Verge\clash-verge.exe",
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Clash Verge", "clash-verge.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Clash Verge Rev", "clash-verge.exe")
            };

            var exe = candidates.FirstOrDefault(File.Exists);
            if (exe == null)
            {
                Log("未找到 Clash Verge 主程序，请手动启动代理软件。");
                return;
            }
            StartIfExists(exe);
        }

        private void StopConflictingProxyProcesses(List<PortResult> results)
        {
            var proxyRegex = new Regex("(clash|verge|mihomo|sing-box|v2ray|xray|nekoray|hysteria|trojan)", RegexOptions.IgnoreCase);
            var pids = results.SelectMany(r => r.Owners)
                .Where(o => proxyRegex.IsMatch(o.ProcessName))
                .Select(o => o.Pid)
                .Distinct()
                .ToList();

            foreach (var pid in pids)
            {
                try
                {
                    var proc = Process.GetProcessById(pid);
                    Log("关闭冲突代理进程: pid=" + pid + " name=" + proc.ProcessName);
                    proc.Kill();
                }
                catch (Exception ex)
                {
                    Log("关闭进程失败 pid=" + pid + ": " + ex.Message);
                }
            }
        }

        private static void StopProcesses(params string[] names)
        {
            foreach (var name in names)
            {
                foreach (var proc in Process.GetProcessesByName(name))
                {
                    try { proc.Kill(); } catch { }
                }
            }
        }

        private void StartIfExists(string exe)
        {
            if (!File.Exists(exe))
            {
                Log("程序不存在: " + exe);
                return;
            }

            try
            {
                Process.Start(exe);
                Log("已启动: " + exe);
            }
            catch (Exception ex)
            {
                Log("启动失败: " + ex.Message);
            }
        }

        private void StartMonitoring()
        {
            monitoring = true;
            logOffsets.Clear();
            foreach (var path in GetLogPaths())
            {
                try { logOffsets[path] = new FileInfo(path).Length; } catch { }
            }
            monitorTimer.Start();
            watchButton.Enabled = false;
            stopWatchButton.Enabled = true;
            SetStatus("状态：监控中。");
            Log("已开始监控日志。");
        }

        private void StopMonitoring()
        {
            monitoring = false;
            monitorTimer.Stop();
            watchButton.Enabled = true;
            stopWatchButton.Enabled = false;
            SetStatus("状态：已停止监控。");
            Log("已停止监控。");
        }

        private void CheckLogsForBindErrors()
        {
            if (!monitoring)
            {
                return;
            }

            foreach (var path in GetLogPaths())
            {
                try
                {
                    var info = new FileInfo(path);
                    if (!logOffsets.ContainsKey(path))
                    {
                        logOffsets[path] = info.Length;
                        continue;
                    }

                    var offset = logOffsets[path];
                    if (info.Length < offset)
                    {
                        offset = 0;
                    }
                    if (info.Length == offset)
                    {
                        continue;
                    }

                    string text;
                    using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    {
                        stream.Seek(offset, SeekOrigin.Begin);
                        using (var reader = new StreamReader(stream, Encoding.UTF8, true))
                        {
                            text = reader.ReadToEnd();
                        }
                    }
                    logOffsets[path] = info.Length;

                    if (Regex.IsMatch(text, "(os error 10013|bind.*10013|address.*bind|地址绑定失败|启动路由服务失败|启动代理服务器失败)", RegexOptions.IgnoreCase))
                    {
                        Log("监控到绑定错误: " + path);
                        if (autoFixBox.Checked)
                        {
                            if ((DateTime.Now - lastAutoRepairAt).TotalSeconds < 30)
                            {
                                Log("自动修复冷却中，跳过本次触发。");
                                continue;
                            }
                            lastAutoRepairAt = DateTime.Now;
                            RunFixWithElevationIfNeeded();
                        }
                    }
                }
                catch (IOException)
                {
                }
                catch (Exception ex)
                {
                    Log("监控日志失败: " + ex.Message);
                }
            }
        }

        private static IEnumerable<string> GetLogPaths()
        {
            var paths = new List<string>();
            var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var ccLog = Path.Combine(userProfile, ".cc-switch", "logs", "cc-switch.log");
            if (File.Exists(ccLog))
            {
                paths.Add(ccLog);
            }

            var proxyLogDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "io.github.clash-verge-rev.clash-verge-rev", "logs");
            if (Directory.Exists(proxyLogDir))
            {
                paths.AddRange(Directory.GetFiles(proxyLogDir, "*.log"));
            }

            return paths;
        }

        private static string RunCapture(string fileName, string arguments)
        {
            try
            {
                var startInfo = new ProcessStartInfo(fileName, arguments)
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.Default,
                    StandardErrorEncoding = Encoding.Default
                };
                using (var process = Process.Start(startInfo))
                {
                    var output = process.StandardOutput.ReadToEnd();
                    process.WaitForExit(10000);
                    return output;
                }
            }
            catch
            {
                return "";
            }
        }

        private void RunCommand(string fileName, string arguments)
        {
            Log("> " + fileName + " " + arguments);
            try
            {
                var startInfo = new ProcessStartInfo(fileName, arguments)
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.Default,
                    StandardErrorEncoding = Encoding.Default
                };
                using (var process = Process.Start(startInfo))
                {
                    var output = process.StandardOutput.ReadToEnd();
                    var error = process.StandardError.ReadToEnd();
                    process.WaitForExit(30000);
                    if (!string.IsNullOrWhiteSpace(output)) Log(output.TrimEnd());
                    if (!string.IsNullOrWhiteSpace(error)) Log(error.TrimEnd());
                    Log("exit code: " + process.ExitCode);
                }
            }
            catch (Exception ex)
            {
                Log("执行失败: " + ex.Message);
            }
        }

        private static bool IsAdministrator()
        {
            using (var identity = WindowsIdentity.GetCurrent())
            {
                var principal = new WindowsPrincipal(identity);
                return principal.IsInRole(WindowsBuiltInRole.Administrator);
            }
        }

        private void RelaunchElevated(string arguments)
        {
            try
            {
                var exe = Application.ExecutablePath;
                var startInfo = new ProcessStartInfo(exe, arguments)
                {
                    UseShellExecute = true,
                    Verb = "runas"
                };
                Process.Start(startInfo);
                Log("已请求管理员权限，新窗口会继续修复。");
            }
            catch (Win32Exception)
            {
                Log("用户取消了管理员授权。");
            }
            catch (Exception ex)
            {
                Log("请求管理员权限失败: " + ex.Message);
            }
        }

        private void SetBusy(bool busy, string status)
        {
            checkButton.Enabled = !busy;
            fixButton.Enabled = !busy;
            watchButton.Enabled = !busy && !monitoring;
            stopWatchButton.Enabled = !busy && monitoring;
            if (status != null)
            {
                SetStatus("状态：" + status);
            }
        }

        private void SetStatus(string text)
        {
            statusLabel.Text = text;
        }

        private void Log(string message)
        {
            var line = string.IsNullOrEmpty(message) ? "" : "[" + DateTime.Now.ToString("HH:mm:ss") + "] " + message;
            logBox.AppendText(line + Environment.NewLine);
        }
    }

    internal sealed class PortTarget
    {
        public PortTarget(int port, string role, string expectedProcessRegex)
        {
            Port = port;
            Role = role;
            ExpectedProcessRegex = expectedProcessRegex;
        }

        public int Port { get; private set; }
        public string Role { get; private set; }
        public string ExpectedProcessRegex { get; private set; }
    }

    internal sealed class PortResult
    {
        public PortTarget Target { get; set; }
        public int Port { get { return Target.Port; } }
        public string State { get; set; }
        public bool IsProblem { get; set; }
        public List<PortOwner> Owners { get; set; }
        public List<ExcludedRange> ExcludedRanges { get; set; }
        public BindResult BindLocal { get; set; }
        public BindResult BindAny { get; set; }
    }

    internal sealed class PortOwner
    {
        public string LocalAddress { get; set; }
        public int Port { get; set; }
        public int Pid { get; set; }
        public string ProcessName { get; set; }
        public string Path { get; set; }
    }

    internal sealed class ExcludedRange
    {
        public ExcludedRange(int start, int end)
        {
            Start = start;
            End = end;
        }

        public int Start { get; private set; }
        public int End { get; private set; }
    }

    internal sealed class BindResult
    {
        public BindResult(bool ok, int errorCode, string message)
        {
            Ok = ok;
            ErrorCode = errorCode;
            Message = message;
        }

        public bool Ok { get; private set; }
        public int ErrorCode { get; private set; }
        public string Message { get; private set; }
    }
}
