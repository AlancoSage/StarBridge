using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace VexBotDesktop
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (var form = new DesktopWindow(AppDomain.CurrentDomain.BaseDirectory))
                Application.Run(form);
        }
    }

    internal sealed class DesktopWindow : Form
    {
        private readonly string root;
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private readonly TableLayoutPanel statusScreen;
        private readonly Label heading;
        private readonly Label detail;
        private readonly ProgressBar progress;
        private readonly Button retry;
        private readonly Button openBrowser;
        private BrowserSurface browser;
        private Uri origin;
        private bool connecting;

        internal DesktopWindow(string root)
        {
            this.root = root;
            Text = "VexBot 控制台";
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(1180, 760);
            MinimumSize = new Size(720, 510);
            BackColor = Color.FromArgb(16, 16, 17);
            ForeColor = Color.WhiteSmoke;
            Font = new Font("Microsoft YaHei UI", 10);
            try { Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath); }
            catch (SystemException) { }

            statusScreen = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 3 };
            statusScreen.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            statusScreen.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 552));
            statusScreen.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            statusScreen.RowStyles.Add(new RowStyle(SizeType.Percent, 45));
            statusScreen.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            statusScreen.RowStyles.Add(new RowStyle(SizeType.Percent, 55));
            var content = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, Padding = new Padding(18) };
            content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var brand = new Label { Text = "VexBot", ForeColor = Color.FromArgb(168, 168, 174), AutoSize = true, Margin = new Padding(0, 0, 0, 8) };
            heading = new Label { AutoSize = true, Font = new Font(Font.FontFamily, 21, FontStyle.Bold), Margin = new Padding(0, 0, 0, 12) };
            detail = new Label { AutoSize = true, MaximumSize = new Size(510, 0), ForeColor = Color.FromArgb(195, 195, 200), Margin = new Padding(0, 0, 0, 16) };
            progress = new ProgressBar { Height = 5, Style = ProgressBarStyle.Marquee, MarqueeAnimationSpeed = 30, Dock = DockStyle.Top, Margin = new Padding(0, 0, 0, 12), AccessibleName = "启动进度" };
            retry = MakeButton("重试");
            retry.Click += async (sender, args) => await ConnectAsync();
            openBrowser = MakeButton("在浏览器中打开");
            openBrowser.Click += async (sender, args) => await OpenVerifiedBrowserAsync();
            var actions = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = false, Margin = Padding.Empty };
            actions.Controls.Add(retry);
            actions.Controls.Add(openBrowser);
            content.Controls.Add(brand);
            content.Controls.Add(heading);
            content.Controls.Add(detail);
            content.Controls.Add(progress);
            content.Controls.Add(actions);
            statusScreen.Controls.Add(content, 1, 1);
            Controls.Add(statusScreen);
            ShowStatus("正在连接控制台", "正在查找本机 VexBot。", true);
            Shown += async (sender, args) => await ConnectAsync();
        }

        private static Button MakeButton(string label)
        {
            var button = new Button { Text = label, AutoSize = true, MinimumSize = new Size(83, 36), Padding = new Padding(9, 0, 9, 0), Margin = new Padding(0, 0, 10, 0), FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(39, 39, 41), ForeColor = Color.WhiteSmoke };
            button.FlatAppearance.BorderColor = Color.FromArgb(83, 83, 86);
            return button;
        }

        private void ShowStatus(string title, string message, bool busy)
        {
            heading.Text = title;
            detail.Text = message;
            progress.Visible = busy;
            retry.Visible = !busy;
            openBrowser.Visible = !busy && origin != null;
            statusScreen.Visible = true;
            statusScreen.BringToFront();
        }

        private void RemoveBrowser()
        {
            if (browser == null) return;
            browser.Failed -= BrowserFailed;
            Controls.Remove(browser);
            browser.Dispose();
            browser = null;
        }

        private async Task ConnectAsync()
        {
            if (connecting || lifetime.IsCancellationRequested) return;
            connecting = true;
            origin = null;
            RemoveBrowser();
            ShowStatus("正在连接控制台", "正在查找本机 VexBot。", true);
            try
            {
                var updates = new Progress<string>(message =>
                {
                    if (!lifetime.IsCancellationRequested && connecting && origin == null) detail.Text = message;
                });
                origin = await Task.Run(() => LocalService.Connect(root, updates, lifetime.Token), lifetime.Token);
                if (lifetime.IsCancellationRequested) return;
                ShowStatus("正在打开控制台", "本机服务已就绪。", true);
                browser = new BrowserSurface(origin) { Dock = DockStyle.Fill, TabStop = true };
                browser.Failed += BrowserFailed;
                Controls.Add(browser);
                await browser.InitializeAsync();
                if (!lifetime.IsCancellationRequested && browser != null && !browser.IsDisposed)
                {
                    statusScreen.Visible = false;
                    browser.BringToFront();
                    browser.Focus();
                }
            }
            catch (OperationCanceledException) { }
            catch (ServiceStartupException error)
            {
                if (!lifetime.IsCancellationRequested) ShowStatus("无法连接 VexBot", error.Message, false);
            }
            catch (Exception)
            {
                if (!lifetime.IsCancellationRequested)
                {
                    RemoveBrowser();
                    ShowStatus("无法打开控制台", origin == null
                        ? "请核对解压目录和本机运行环境后重试。"
                        : "请确认已安装 Microsoft Edge WebView2 运行时，或在浏览器中打开控制台。", false);
                }
            }
            finally { connecting = false; }
        }

        private void BrowserFailed(object sender, BrowserFailureEventArgs error)
        {
            if (!IsHandleCreated || lifetime.IsCancellationRequested) return;
            BeginInvoke((MethodInvoker)delegate
            {
                if (lifetime.IsCancellationRequested || sender != browser) return;
                RemoveBrowser();
                ShowStatus("无法打开控制台", error.Message, false);
            });
        }

        private async Task OpenVerifiedBrowserAsync()
        {
            if (connecting || origin == null || lifetime.IsCancellationRequested) return;
            openBrowser.Enabled = false;
            try
            {
                Uri target = await Task.Run(() => LocalService.FindRunning(root, lifetime.Token), lifetime.Token);
                if (lifetime.IsCancellationRequested || connecting || origin == null) return;
                if (target == null)
                {
                    origin = null;
                    ShowStatus("无法连接 VexBot", "本机服务已断开。点击重试重新连接。", false);
                    return;
                }
                using (Process.Start(new ProcessStartInfo(target.AbsoluteUri) { UseShellExecute = true })) { }
            }
            catch (OperationCanceledException) { }
            catch (Win32Exception)
            {
                if (!lifetime.IsCancellationRequested && !connecting && origin != null)
                    detail.Text = "无法启动默认浏览器。可以在浏览器地址栏打开 " + origin.AbsoluteUri;
            }
            finally { if (!lifetime.IsCancellationRequested) openBrowser.Enabled = true; }
        }

        protected override bool ProcessCmdKey(ref Message message, Keys keys)
        {
            if (keys == Keys.F5 || keys == (Keys.Control | Keys.R))
            {
                if (!connecting)
                {
                    ReloadFromKeyboard();
                    return true;
                }
            }
            return base.ProcessCmdKey(ref message, keys);
        }

        private async void ReloadFromKeyboard()
        {
            if (browser != null && origin != null)
            {
                Uri current;
                try { current = await Task.Run(() => LocalService.FindRunning(root, lifetime.Token), lifetime.Token); }
                catch (OperationCanceledException) { return; }
                if (lifetime.IsCancellationRequested || connecting) return;
                if (browser != null && Equals(origin, current))
                {
                    browser.ReloadPage();
                    return;
                }
            }
            await ConnectAsync();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            lifetime.Cancel();
            base.OnFormClosed(e);
        }
    }

    internal sealed class ServiceStartupException : Exception
    {
        internal ServiceStartupException(string message) : base(message) { }
    }

    internal static class LocalService
    {
        private static readonly TimeSpan StartupTimeout = TimeSpan.FromMinutes(8);

        internal static Uri Connect(string root, IProgress<string> progress, CancellationToken cancellation)
        {
            Uri existing = FindRunning(root, cancellation);
            if (existing != null) return existing;

            string launcher = File.Exists(Path.Combine(root, "VexBot.bat")) ? "VexBot.bat" : "星桥.bat";
            if (!File.Exists(Path.Combine(root, launcher)) || !File.Exists(Path.Combine(root, "starbridge", "__main__.py")))
                throw new ServiceStartupException("请完整解压 VexBot Windows 部署包，再从解压后的目录双击 VexBot.exe。");

            string explanation = File.Exists(Path.Combine(root, ".venv", "Scripts", "python.exe"))
                ? "正在后台启动 VexBot。"
                : "正在准备 Python 和项目依赖。首次运行需要联网，可能耗时几分钟。";
            progress.Report(explanation);
            using (var launch = new Process())
            {
                launch.StartInfo = new ProcessStartInfo
                {
                    FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                    // Only a known name is inserted into cmd syntax. The root is passed via WorkingDirectory.
                    Arguments = "/d /c " + launcher + " start quiet",
                    WorkingDirectory = root,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                try
                {
                    if (!launch.Start()) throw new ServiceStartupException("无法启动后台服务。请检查解压目录的访问权限后重试。");
                }
                catch (Win32Exception)
                {
                    throw new ServiceStartupException("无法启动后台服务。请检查解压目录的访问权限后重试。");
                }

                var clock = Stopwatch.StartNew();
                TimeSpan? exitDeadline = null;
                while (clock.Elapsed < StartupTimeout)
                {
                    cancellation.ThrowIfCancellationRequested();
                    Uri ready = FindRunning(root, cancellation);
                    if (ready != null) return ready;
                    if (launch.HasExited)
                    {
                        if (!exitDeadline.HasValue) exitDeadline = clock.Elapsed + TimeSpan.FromSeconds(3);
                        if (clock.Elapsed >= exitDeadline.Value)
                            throw new ServiceStartupException(launch.ExitCode == 0
                                ? "未找到可访问的本机控制台。请检查 config.toml 中 app.host 的监听设置后重试。"
                                : "后台启动失败。请检查网络、目录写入权限和监听端口，或运行同目录的启动批处理查看具体错误。服务日志位于 data\\server-error.log。");
                    }
                    if (cancellation.WaitHandle.WaitOne(600)) cancellation.ThrowIfCancellationRequested();
                }
            }
            throw new ServiceStartupException("等待本机控制台超时。安装可能仍在后台进行，请稍候重试。也可运行同目录的启动批处理查看进度。");
        }

        internal static Uri FindRunning(string root, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            int pid = RunningPid(root);
            if (pid <= 0) return null;
            foreach (Uri candidate in LocalListeners.ForProcess(pid))
            {
                cancellation.ThrowIfCancellationRequested();
                if (Probe(candidate, cancellation) && RunningPid(root) == pid
                    && LocalListeners.ForProcess(pid).Contains(candidate)) return candidate;
            }
            return null;
        }

        private static int RunningPid(string root)
        {
            try
            {
                string ready = Path.Combine(root, ".runtime", "updates", "ready.json");
                using (var stream = File.Open(ready, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    var data = ParseSmallJson(stream);
                    object value;
                    if (!data.TryGetValue("pid", out value) || !(value is int) || (int)value <= 0) return 0;
                    int pid = (int)value;
                    // The supervisor's ready file is written by its child after the listener starts.
                    // FAT timestamps can round down to a two-second unit.
                    DateTime written = File.GetLastWriteTimeUtc(ready).AddSeconds(2);
                    using (Process service = Process.GetProcessById(pid))
                        return service.StartTime.ToUniversalTime() <= written ? pid : 0;
                }
            }
            catch (IOException) { return 0; }
            catch (InvalidDataException) { return 0; }
            catch (UnauthorizedAccessException) { return 0; }
            catch (ArgumentException) { return 0; }
            catch (InvalidOperationException) { return 0; }
            catch (Win32Exception) { return 0; }
        }

        private static Dictionary<string, object> ParseSmallJson(Stream source)
        {
            var buffer = new byte[4097];
            int length = 0;
            while (length < buffer.Length)
            {
                int count = source.Read(buffer, length, buffer.Length - length);
                if (count == 0) break;
                length += count;
            }
            if (length == buffer.Length) throw new InvalidDataException("JSON response is too large.");
            var serializer = new JavaScriptSerializer { MaxJsonLength = 4096, RecursionLimit = 8 };
            var data = serializer.DeserializeObject(Encoding.UTF8.GetString(buffer, 0, length)) as Dictionary<string, object>;
            if (data == null) throw new InvalidDataException("JSON object expected.");
            return data;
        }

        private static bool Probe(Uri origin, CancellationToken cancellation)
        {
            var request = (HttpWebRequest)WebRequest.Create(new Uri(origin, "/health"));
            request.Proxy = null;
            request.AllowAutoRedirect = false;
            request.Timeout = 1500;
            request.ReadWriteTimeout = 1500;
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            {
                deadline.CancelAfter(1800);
                using (deadline.Token.Register(request.Abort))
                {
                    try
                    {
                        using (var response = (HttpWebResponse)request.GetResponse())
                        {
                            if (response.StatusCode != HttpStatusCode.OK) return false;
                            using (Stream body = response.GetResponseStream())
                            {
                                var data = ParseSmallJson(body);
                                object status, service;
                                return data.TryGetValue("status", out status) && "ok".Equals(status)
                                    && data.TryGetValue("service", out service) && "starbridge".Equals(service);
                            }
                        }
                    }
                    catch (WebException error)
                    {
                        if (error.Response != null) error.Response.Close();
                        return false;
                    }
                    catch (IOException) { return false; }
                    catch (InvalidDataException) { return false; }
                    catch (ArgumentException) { return false; }
                    catch (InvalidOperationException) { return false; }
                }
            }
        }
    }

    internal static class LocalListeners
    {
        private const int IPv4 = 2;
        private const int IPv6 = 23;
        private const int TcpOwnerPidListeners = 3;
        private const uint InsufficientBuffer = 122;

        [DllImport("iphlpapi.dll")]
        private static extern uint GetExtendedTcpTable(IntPtr table, ref int size,
            [MarshalAs(UnmanagedType.Bool)] bool order, int addressFamily, int tableClass, uint reserved);

        internal static List<Uri> ForProcess(int pid)
        {
            var listeners = new List<Uri>();
            Collect(listeners, pid, IPv4);
            Collect(listeners, pid, IPv6);
            return listeners;
        }

        private static void Collect(List<Uri> listeners, int pid, int family)
        {
            int size = 0;
            if (GetExtendedTcpTable(IntPtr.Zero, ref size, false, family, TcpOwnerPidListeners, 0) != InsufficientBuffer) return;
            for (int attempt = 0; attempt < 3 && size >= 4 && size <= 16 * 1024 * 1024; attempt++)
            {
                IntPtr table = Marshal.AllocHGlobal(size);
                try
                {
                    uint result = GetExtendedTcpTable(table, ref size, false, family, TcpOwnerPidListeners, 0);
                    if (result == InsufficientBuffer) continue;
                    if (result != 0) return;
                    ReadRows(table, size, family, pid, listeners);
                    return;
                }
                finally { Marshal.FreeHGlobal(table); }
            }
        }

        private static void ReadRows(IntPtr table, int size, int family, int pid, List<Uri> listeners)
        {
            // Layouts from Windows MIB_TCPROW_OWNER_PID / MIB_TCP6ROW_OWNER_PID.
            bool v4 = family == IPv4;
            int rowSize = v4 ? 24 : 56;
            int count = Marshal.ReadInt32(table);
            if (count < 0 || count > (size - 4) / rowSize) return;
            for (int index = 0; index < count; index++)
            {
                IntPtr row = IntPtr.Add(table, 4 + index * rowSize);
                if (Marshal.ReadInt32(row, v4 ? 20 : 52) != pid) continue;
                var bytes = new byte[v4 ? 4 : 16];
                Marshal.Copy(IntPtr.Add(row, v4 ? 4 : 0), bytes, 0, bytes.Length);
                IPAddress address = new IPAddress(bytes);
                if (address.Equals(IPAddress.Any)) address = IPAddress.Loopback;
                if (address.Equals(IPAddress.IPv6Any)) address = IPAddress.IPv6Loopback;
                if (!IPAddress.IsLoopback(address)) continue;
                int portOffset = v4 ? 8 : 20;
                int port = Marshal.ReadByte(row, portOffset) * 256 + Marshal.ReadByte(row, portOffset + 1);
                if (port == 0) continue;
                var origin = new UriBuilder("http", address.ToString(), port).Uri;
                if (!listeners.Contains(origin)) listeners.Add(origin);
            }
        }
    }
}
