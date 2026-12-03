using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace VexBotDesktop
{
    internal sealed class BrowserFailureEventArgs : EventArgs
    {
        public string Message { get; private set; }

        public BrowserFailureEventArgs(string message)
        {
            Message = message;
        }
    }

    internal sealed class BrowserSurface : Panel
    {
        private readonly Uri origin;
        private readonly WebView2 browser;
        public event EventHandler<BrowserFailureEventArgs> Failed;

        public BrowserSurface(Uri origin)
        {
            if (origin == null || origin.Scheme != Uri.UriSchemeHttp || !origin.IsLoopback ||
                !String.IsNullOrEmpty(origin.UserInfo))
                throw new ArgumentException("控制台必须使用本机 HTTP 地址。", "origin");
            this.origin = origin;
            browser = new WebView2 { Dock = DockStyle.Fill };
            Controls.Add(browser);
        }

        public async Task InitializeAsync()
        {
            try
            {
                var environment = await CoreWebView2Environment.CreateAsync(null, ProfileDirectory());
                if (IsDisposed) return;
                await browser.EnsureCoreWebView2Async(environment);
                if (IsDisposed) return;

                var web = browser.CoreWebView2;
                web.Settings.AreHostObjectsAllowed = false;
                web.Settings.IsWebMessageEnabled = false;
                web.Settings.IsStatusBarEnabled = false;
                web.NavigationStarting += OnNavigationStarting;
                // Guard the request as well as the navigation event. Browser
                // speculation and redirected document requests can precede it.
                web.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.Document,
                                                  CoreWebView2WebResourceRequestSourceKinds.All);
                web.WebResourceRequested += (sender, args) =>
                {
                    Uri target;
                    if (TryGetTarget(args.Request.Uri, out target) && IsConsole(target)) return;
                    args.Response = environment.CreateWebResourceResponse(null, 403, "Forbidden", null);
                };
                web.FrameNavigationStarting += (sender, args) =>
                {
                    Uri target;
                    if (!TryGetTarget(args.Uri, out target) || !IsConsole(target)) args.Cancel = true;
                };
                web.NewWindowRequested += OnNewWindowRequested;
                web.PermissionRequested += (sender, args) => args.State = CoreWebView2PermissionState.Deny;
                web.NavigationCompleted += (sender, args) =>
                {
                    if (!args.IsSuccess && args.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
                        ReportFailure("控制台页面暂时无法加载，请重试。");
                };
                web.ProcessFailed += (sender, args) =>
                {
                    if (args.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited ||
                        args.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited)
                        ReportFailure("WebView2 窗口已退出，请重试。");
                };
                web.Navigate(origin.AbsoluteUri);
            }
            catch (WebView2RuntimeNotFoundException error)
            {
                throw new InvalidOperationException("找不到 Microsoft Edge WebView2 运行时。请安装 WebView2 Evergreen 后重试，也可在浏览器打开控制台。", error);
            }
            catch (Exception error)
            {
                throw new InvalidOperationException("WebView2 无法启动。请检查 WebView2 运行时与本机用户目录的写入权限，也可在浏览器打开控制台。", error);
            }
        }

        public void ReloadPage()
        {
            if (!IsDisposed && browser.CoreWebView2 != null) browser.Reload();
        }

        private static string ProfileDirectory()
        {
            // Isolate multiple installations, even if they use the same loopback port.
            var folder = Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory).ToUpperInvariant();
            using (var sha256 = SHA256.Create())
            {
                var hash = BitConverter.ToString(sha256.ComputeHash(Encoding.UTF8.GetBytes(folder))).Replace("-", "");
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                                    "VexBot", "WebView2", hash);
            }
        }

        private bool IsConsole(Uri target)
        {
            if (target.Scheme != origin.Scheme || target.Port != origin.Port) return false;
            if (target.IdnHost == origin.IdnHost) return true;
            IPAddress targetAddress, consoleAddress;
            return IPAddress.TryParse(target.IdnHost.Trim('[', ']'), out targetAddress) &&
                   IPAddress.TryParse(origin.IdnHost.Trim('[', ']'), out consoleAddress) &&
                   targetAddress.Equals(consoleAddress);
        }

        private static bool TryGetTarget(string address, out Uri target)
        {
            return Uri.TryCreate(address, UriKind.Absolute, out target) &&
                   (target.Scheme == Uri.UriSchemeHttp || target.Scheme == Uri.UriSchemeHttps) &&
                   !String.IsNullOrEmpty(target.Host) && String.IsNullOrEmpty(target.UserInfo);
        }

        private void OnNavigationStarting(object sender, CoreWebView2NavigationStartingEventArgs args)
        {
            Uri target;
            // WebView2 can mark script-driven navigations as user-initiated. Do not
            // hand them to another app. The console's explicit new-tab links have
            // their own event, which distinguishes clicks from automatic popups.
            if (!TryGetTarget(args.Uri, out target) || !IsConsole(target)) args.Cancel = true;
        }

        private void OnNewWindowRequested(object sender, CoreWebView2NewWindowRequestedEventArgs args)
        {
            args.Handled = true;
            Uri target;
            if (!args.IsUserInitiated || !TryGetTarget(args.Uri, out target)) return;
            OpenWebLink(target);
        }

        private static void OpenWebLink(Uri target)
        {
            try
            {
                using (Process.Start(new ProcessStartInfo(target.AbsoluteUri) { UseShellExecute = true })) { }
            }
            catch (System.ComponentModel.Win32Exception)
            {
                MessageBox.Show("无法打开系统浏览器。", "VexBot", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void ReportFailure(string message)
        {
            var failed = Failed;
            if (!IsDisposed && failed != null) failed(this, new BrowserFailureEventArgs(message));
        }
    }
}
