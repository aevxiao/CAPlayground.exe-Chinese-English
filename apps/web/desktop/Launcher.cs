using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CAPlaygroundLauncher
{
    internal static class AppLog
    {
        public static void Write(PayloadInfo info, string message)
        {
            try
            {
                Directory.CreateDirectory(info.DataRoot);
                string line = "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "] " + message + Environment.NewLine;
                File.AppendAllText(info.LauncherLogPath, line, new UTF8Encoding(false));
            }
            catch
            {
            }
        }
    }

    internal sealed class PayloadInfo
    {
        public const int FooterSize = 56;
        public const string FooterMagic = "CAPLZIP1";

        public string ExePath;
        public long Offset;
        public long Length;
        public byte[] Sha256;
        public string HashHex;
        public string VersionId;
        public string DataRoot;
        public string RuntimeRoot;
        public string VersionRoot;
        public string AppDir;
        public string NodePath;
        public string StatePath;
        public string LauncherLogPath;

        public static PayloadInfo Load()
        {
            PayloadInfo info = new PayloadInfo();
            info.ExePath = Assembly.GetExecutingAssembly().Location;

            using (FileStream fs = new FileStream(info.ExePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                if (fs.Length < FooterSize)
                {
                    throw new InvalidOperationException("此文件不包含 CAPlayground 运行数据，请使用构建脚本生成的完整 EXE。");
                }

                fs.Seek(-FooterSize, SeekOrigin.End);
                BinaryReader reader = new BinaryReader(fs, Encoding.ASCII);
                byte[] magic = reader.ReadBytes(8);
                if (magic.Length != 8 || Encoding.ASCII.GetString(magic) != FooterMagic)
                {
                    throw new InvalidOperationException("找不到 CAPlayground 内嵌运行数据（文件不完整或已被修改）。");
                }

                info.Offset = reader.ReadInt64();
                info.Length = reader.ReadInt64();
                info.Sha256 = reader.ReadBytes(32);

                if (info.Offset <= 0 || info.Length <= 0 || info.Sha256.Length != 32 ||
                    info.Offset + info.Length > fs.Length - FooterSize)
                {
                    throw new InvalidOperationException("CAPlayground 内嵌运行数据已损坏。");
                }
            }

            info.HashHex = ToHex(info.Sha256);
            info.VersionId = info.HashHex.Substring(0, 16);
            info.DataRoot = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CAPlayground");
            info.RuntimeRoot = Path.Combine(info.DataRoot, "runtime");
            info.VersionRoot = Path.Combine(info.RuntimeRoot, info.VersionId);
            info.AppDir = Path.Combine(info.VersionRoot, "app");
            info.NodePath = Path.Combine(info.VersionRoot, "node.exe");
            info.StatePath = Path.Combine(info.DataRoot, "state.ini");
            info.LauncherLogPath = Path.Combine(info.DataRoot, "launcher.log");

            return info;
        }

        private static string ToHex(byte[] data)
        {
            StringBuilder builder = new StringBuilder(data.Length * 2);
            for (int i = 0; i < data.Length; i++)
            {
                builder.Append(data[i].ToString("x2", CultureInfo.InvariantCulture));
            }
            return builder.ToString();
        }
    }

    internal static class RuntimeInstaller
    {
        public static bool IsInstalled(PayloadInfo info)
        {
            return File.Exists(Path.Combine(info.VersionRoot, ".ready")) &&
                   File.Exists(info.NodePath) &&
                   File.Exists(Path.Combine(info.AppDir, "server.js"));
        }

        public static void EnsureRuntime(PayloadInfo info, IProgress<int> progress)
        {
            if (IsInstalled(info))
            {
                if (progress != null)
                {
                    progress.Report(100);
                }
                return;
            }

            if (info.Length > int.MaxValue)
            {
                throw new InvalidOperationException("内嵌运行数据过大，无法加载。");
            }

            if (Directory.Exists(info.VersionRoot))
            {
                try
                {
                    Directory.Delete(info.VersionRoot, true);
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException("无法清理未完成的运行环境目录：" + ex.Message, ex);
                }
            }

            Directory.CreateDirectory(info.VersionRoot);

            try
            {
                byte[] payload = new byte[(int)info.Length];
                using (FileStream fs = new FileStream(info.ExePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    fs.Seek(info.Offset, SeekOrigin.Begin);
                    int written = 0;
                    while (written < payload.Length)
                    {
                        int read = fs.Read(payload, written, payload.Length - written);
                        if (read <= 0)
                        {
                            throw new InvalidDataException("读取内嵌运行数据时意外到达文件末尾。");
                        }
                        written += read;
                    }
                }

                using (SHA256 sha = SHA256.Create())
                {
                    byte[] actual = sha.ComputeHash(payload);
                    if (!BytesEqual(actual, info.Sha256))
                    {
                        throw new InvalidDataException("内嵌运行数据校验失败，请重新获取 CAPlayground.exe。");
                    }
                }

                string rootFull = Path.GetFullPath(info.VersionRoot + Path.DirectorySeparatorChar);
                string[] separators = new string[] { "/", "\\" };
                byte[] buffer = new byte[131072];
                long totalBytes = 0;
                long processedBytes = 0;
                int lastPercent = -1;

                using (MemoryStream memory = new MemoryStream(payload, false))
                using (ZipArchive archive = new ZipArchive(memory, ZipArchiveMode.Read))
                {
                    foreach (ZipArchiveEntry entry in archive.Entries)
                    {
                        if (!string.IsNullOrEmpty(entry.Name))
                        {
                            totalBytes += entry.Length;
                        }
                    }

                    foreach (ZipArchiveEntry entry in archive.Entries)
                    {
                        string normalized = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
                        if (string.IsNullOrEmpty(entry.Name))
                        {
                            string directoryName = normalized.TrimEnd(Path.DirectorySeparatorChar);
                            if (directoryName.Length == 0)
                            {
                                continue;
                            }
                            string directoryPath = Path.GetFullPath(Path.Combine(info.VersionRoot, directoryName));
                            if (!directoryPath.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
                            {
                                throw new InvalidDataException("运行数据包含非法路径。");
                            }
                            Directory.CreateDirectory(directoryPath);
                            continue;
                        }

                        string destinationPath = Path.GetFullPath(Path.Combine(info.VersionRoot, normalized));
                        if (!destinationPath.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
                        {
                            throw new InvalidDataException("运行数据包含非法路径。");
                        }

                        string parent = Path.GetDirectoryName(destinationPath);
                        if (!Directory.Exists(parent))
                        {
                            Directory.CreateDirectory(parent);
                        }

                        using (Stream input = entry.Open())
                        using (FileStream output = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None))
                        {
                            int read;
                            while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                            {
                                output.Write(buffer, 0, read);
                                processedBytes += read;
                                if (progress != null && totalBytes > 0)
                                {
                                    int percent = (int)Math.Min(99L, processedBytes * 100L / totalBytes);
                                    if (percent != lastPercent)
                                    {
                                        lastPercent = percent;
                                        progress.Report(percent);
                                    }
                                }
                            }
                        }
                    }
                }

                File.WriteAllText(
                    Path.Combine(info.VersionRoot, ".ready"),
                    info.HashHex + Environment.NewLine,
                    new UTF8Encoding(false));

                if (progress != null)
                {
                    progress.Report(100);
                }
            }
            catch
            {
                try
                {
                    if (Directory.Exists(info.VersionRoot))
                    {
                        Directory.Delete(info.VersionRoot, true);
                    }
                }
                catch
                {
                }
                throw;
            }
        }

        private static bool BytesEqual(byte[] left, byte[] right)
        {
            if (left == null || right == null || left.Length != right.Length)
            {
                return false;
            }
            int difference = 0;
            for (int i = 0; i < left.Length; i++)
            {
                difference |= left[i] ^ right[i];
            }
            return difference == 0;
        }
    }

    internal static class ServerManager
    {
        public const int PreferredPort = 4000;
        private const int PortSearchCount = 1000;
        private const string UrlPath = "/projects";

        public static bool IsHealthy(int port)
        {
            try
            {
                HttpWebRequest request = (HttpWebRequest)WebRequest.Create(
                    "http://127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture) + "/api/health");
                request.Method = "GET";
                request.Timeout = 1200;
                request.ReadWriteTimeout = 1200;
                request.Proxy = null;
                request.KeepAlive = false;
                request.AllowAutoRedirect = false;

                using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
                {
                    if (response.StatusCode != HttpStatusCode.OK)
                    {
                        return false;
                    }
                    using (StreamReader reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                    {
                        string body = reader.ReadToEnd();
                        string compact = body.Replace(" ", string.Empty).Replace("\r", string.Empty).Replace("\n", string.Empty);
                        return compact.IndexOf("\"app\":\"CAPlayground\"", StringComparison.Ordinal) >= 0 &&
                               compact.IndexOf("\"status\":\"ok\"", StringComparison.Ordinal) >= 0;
                    }
                }
            }
            catch
            {
                return false;
            }
        }

        public static bool TryGetRunningServer(PayloadInfo info, out int port)
        {
            port = 0;
            Dictionary<string, string> state = ReadState(info.StatePath);
            string version;
            string portText;
            if (!state.TryGetValue("version", out version) ||
                !state.TryGetValue("port", out portText) ||
                !string.Equals(version, info.HashHex, StringComparison.OrdinalIgnoreCase) ||
                !int.TryParse(portText, NumberStyles.Integer, CultureInfo.InvariantCulture, out port) ||
                port <= 0 || port > 65535)
            {
                return false;
            }

            if (!IsHealthy(port))
            {
                port = 0;
                return false;
            }

            return true;
        }

        public static bool WaitForRunningServer(PayloadInfo info, int timeoutMilliseconds, out int port)
        {
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMilliseconds);
            while (DateTime.UtcNow < deadline)
            {
                if (TryGetRunningServer(info, out port))
                {
                    return true;
                }
                Thread.Sleep(300);
            }
            port = 0;
            return false;
        }

        public static int StartServer(PayloadInfo info)
        {
            int candidate = PreferredPort;
            Exception lastError = null;

            for (int attempt = 0; attempt < 3; attempt++)
            {
                int port = FindAvailablePort(candidate);
                if (port <= 0)
                {
                    break;
                }
                candidate = port + 1;

                Process process = null;
                try
                {
                    if (!File.Exists(info.NodePath))
                    {
                        throw new FileNotFoundException("找不到内嵌的 Node.js 运行时。", info.NodePath);
                    }
                    if (!File.Exists(Path.Combine(info.AppDir, "server.js")))
                    {
                        throw new FileNotFoundException("找不到内嵌的 CAPlayground 服务入口。", Path.Combine(info.AppDir, "server.js"));
                    }
                    if (!File.Exists(Path.Combine(info.VersionRoot, "launch.cmd")))
                    {
                        throw new FileNotFoundException("找不到内嵌的启动脚本。", Path.Combine(info.VersionRoot, "launch.cmd"));
                    }

                    process = LaunchServerProcess(info, port);
                    AppLog.Write(info, "Started server wrapper PID " + process.Id.ToString(CultureInfo.InvariantCulture) + " on port " + port.ToString(CultureInfo.InvariantCulture));
                    WaitForServer(info, process, port, 45000);
                    WriteState(info, port, process.Id);
                    return port;
                }
                catch (Exception ex)
                {
                    lastError = ex;
                    AppLog.Write(info, "Server attempt on port " + port.ToString(CultureInfo.InvariantCulture) + " failed: " + ex);
                    TryKillTree(process);
                }
            }

            if (lastError != null)
            {
                throw new InvalidOperationException(lastError.Message, lastError);
            }
            throw new InvalidOperationException("找不到可用的本地端口来启动服务。");
        }

        public static void OpenBrowser(int port)
        {
            string url = "http://127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture) + UrlPath;
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("无法自动打开浏览器，请手动访问 " + url + "（" + ex.Message + "）。", ex);
            }
        }

        private static Process LaunchServerProcess(PayloadInfo info, int port)
        {
            string comspec = Environment.GetEnvironmentVariable("ComSpec");
            ProcessStartInfo startInfo = new ProcessStartInfo();
            startInfo.FileName = string.IsNullOrEmpty(comspec) ? "cmd.exe" : comspec;
            startInfo.Arguments = "/d /c \"launch.cmd\"";
            startInfo.WorkingDirectory = info.VersionRoot;
            startInfo.UseShellExecute = false;
            startInfo.CreateNoWindow = true;
            startInfo.WindowStyle = ProcessWindowStyle.Hidden;
            startInfo.EnvironmentVariables["PORT"] = port.ToString(CultureInfo.InvariantCulture);
            startInfo.EnvironmentVariables["HOSTNAME"] = "127.0.0.1";
            startInfo.EnvironmentVariables["NODE_ENV"] = "production";
            startInfo.EnvironmentVariables["NEXT_TELEMETRY_DISABLED"] = "1";

            Process process = Process.Start(startInfo);
            if (process == null)
            {
                throw new InvalidOperationException("无法创建本地服务进程。");
            }
            return process;
        }

        private static void WaitForServer(PayloadInfo info, Process process, int port, int timeoutMilliseconds)
        {
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMilliseconds);
            while (DateTime.UtcNow < deadline)
            {
                if (IsHealthy(port))
                {
                    return;
                }
                if (process.HasExited)
                {
                    throw new InvalidOperationException(
                        "本地 Web 服务提前退出（退出码 " + process.ExitCode.ToString(CultureInfo.InvariantCulture) + "）。" + ReadLogDetails(info));
                }
                Thread.Sleep(300);
            }

            throw new TimeoutException("启动本地 Web 服务超时。" + ReadLogDetails(info));
        }

        private static int FindAvailablePort(int startPort)
        {
            int endPort = Math.Min(65535, startPort + PortSearchCount);
            for (int port = Math.Max(1, startPort); port <= endPort; port++)
            {
                if (IsPortAvailable(port))
                {
                    return port;
                }
            }
            return FindEphemeralPort();
        }

        private static bool IsPortAvailable(int port)
        {
            TcpListener listener = null;
            try
            {
                listener = new TcpListener(IPAddress.Loopback, port);
                listener.ExclusiveAddressUse = true;
                listener.Start();
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (listener != null)
                {
                    try
                    {
                        listener.Stop();
                    }
                    catch
                    {
                    }
                }
            }
        }

        private static int FindEphemeralPort()
        {
            TcpListener listener = null;
            try
            {
                listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start();
                return ((IPEndPoint)listener.LocalEndpoint).Port;
            }
            catch
            {
                return 0;
            }
            finally
            {
                if (listener != null)
                {
                    try
                    {
                        listener.Stop();
                    }
                    catch
                    {
                    }
                }
            }
        }

        private static void WriteState(PayloadInfo info, int port, int processId)
        {
            Directory.CreateDirectory(info.DataRoot);
            string[] lines = new string[]
            {
                "version=" + info.HashHex,
                "port=" + port.ToString(CultureInfo.InvariantCulture),
                "pid=" + processId.ToString(CultureInfo.InvariantCulture),
                "started=" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
            };
            File.WriteAllLines(info.StatePath, lines, new UTF8Encoding(false));
        }

        private static Dictionary<string, string> ReadState(string path)
        {
            Dictionary<string, string> state = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (!File.Exists(path))
                {
                    return state;
                }
                string[] lines = File.ReadAllLines(path, Encoding.UTF8);
                for (int i = 0; i < lines.Length; i++)
                {
                    int index = lines[i].IndexOf('=');
                    if (index > 0)
                    {
                        state[lines[i].Substring(0, index).Trim()] = lines[i].Substring(index + 1).Trim();
                    }
                }
            }
            catch
            {
            }
            return state;
        }

        private static string ReadLogDetails(PayloadInfo info)
        {
            string errors = ReadTail(Path.Combine(info.VersionRoot, "server.err.log"), 1400);
            string output = ReadTail(Path.Combine(info.VersionRoot, "server.log"), 800);

            StringBuilder builder = new StringBuilder();
            if (errors.Length > 0)
            {
                builder.Append(Environment.NewLine).Append(Environment.NewLine).Append("服务错误日志：").Append(Environment.NewLine).Append(errors.Trim());
            }
            if (output.Length > 0)
            {
                builder.Append(Environment.NewLine).Append(Environment.NewLine).Append("服务输出日志：").Append(Environment.NewLine).Append(output.Trim());
            }
            if (builder.Length == 0)
            {
                builder.Append(Environment.NewLine).Append(Environment.NewLine).Append("服务没有输出任何日志。");
            }
            return builder.ToString();
        }

        private static string ReadTail(string path, int maximumCharacters)
        {
            try
            {
                if (!File.Exists(path))
                {
                    return string.Empty;
                }
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    long available = Math.Min(fs.Length, maximumCharacters);
                    if (available <= 0)
                    {
                        return string.Empty;
                    }
                    fs.Seek(-available, SeekOrigin.End);
                    byte[] buffer = new byte[(int)available];
                    int offset = 0;
                    while (offset < buffer.Length)
                    {
                        int read = fs.Read(buffer, offset, buffer.Length - offset);
                        if (read <= 0)
                        {
                            break;
                        }
                        offset += read;
                    }
                    return Encoding.UTF8.GetString(buffer, 0, offset);
                }
            }
            catch
            {
                return string.Empty;
            }
        }

        private static void TryKillTree(Process process)
        {
            if (process == null)
            {
                return;
            }
            try
            {
                if (!process.HasExited)
                {
                    ProcessStartInfo killInfo = new ProcessStartInfo(
                        "taskkill",
                        "/PID " + process.Id.ToString(CultureInfo.InvariantCulture) + " /T /F");
                    killInfo.UseShellExecute = false;
                    killInfo.CreateNoWindow = true;
                    killInfo.WindowStyle = ProcessWindowStyle.Hidden;
                    Process killer = Process.Start(killInfo);
                    if (killer != null)
                    {
                        killer.WaitForExit(5000);
                    }
                }
            }
            catch
            {
            }
            try
            {
                if (!process.HasExited)
                {
                    process.Kill();
                }
            }
            catch
            {
            }
        }
    }

    internal sealed class SplashForm : Form
    {
        private readonly PayloadInfo info;
        private Label statusLabel;
        private ProgressBar progressBar;
        private Label hintLabel;

        public int ExitCode { get; private set; }

        public SplashForm(PayloadInfo info)
        {
            this.info = info;
            this.ExitCode = 0;

            this.Text = "CAPlayground";
            this.ClientSize = new Size(470, 178);
            this.FormBorderStyle = FormBorderStyle.FixedDialog;
            this.MaximizeBox = false;
            this.MinimizeBox = false;
            this.ControlBox = false;
            this.ShowInTaskbar = true;
            this.StartPosition = FormStartPosition.CenterScreen;
            this.BackColor = Color.FromArgb(20, 22, 26);
            this.ForeColor = Color.White;
            this.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular, GraphicsUnit.Point);
            this.AutoScaleMode = AutoScaleMode.Dpi;

            try
            {
                this.Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            }
            catch
            {
            }

            Panel accent = new Panel();
            accent.BackColor = Color.FromArgb(92, 230, 139);
            accent.Location = new Point(0, 0);
            accent.Size = new Size(470, 4);
            accent.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            this.Controls.Add(accent);

            Label title = new Label();
            title.Text = "CAPlayground";
            title.Font = new Font("Segoe UI", 20F, FontStyle.Bold, GraphicsUnit.Point);
            title.ForeColor = Color.White;
            title.AutoSize = true;
            title.Location = new Point(26, 22);
            this.Controls.Add(title);

            this.statusLabel = new Label();
            this.statusLabel.Text = "正在准备启动…";
            this.statusLabel.Font = new Font("Microsoft YaHei UI", 9.5F, FontStyle.Regular, GraphicsUnit.Point);
            this.statusLabel.ForeColor = Color.FromArgb(224, 228, 234);
            this.statusLabel.Location = new Point(28, 75);
            this.statusLabel.Size = new Size(414, 24);
            this.statusLabel.AutoEllipsis = true;
            this.Controls.Add(this.statusLabel);

            this.progressBar = new ProgressBar();
            this.progressBar.Location = new Point(28, 105);
            this.progressBar.Size = new Size(414, 14);
            this.progressBar.Minimum = 0;
            this.progressBar.Maximum = 100;
            this.progressBar.Style = ProgressBarStyle.Continuous;
            this.Controls.Add(this.progressBar);

            this.hintLabel = new Label();
            this.hintLabel.Text = "正在启动本地 Web 控制台。首次运行会自动解压运行环境，请稍候。";
            this.hintLabel.Font = new Font("Microsoft YaHei UI", 8F, FontStyle.Regular, GraphicsUnit.Point);
            this.hintLabel.ForeColor = Color.FromArgb(140, 148, 160);
            this.hintLabel.Location = new Point(28, 133);
            this.hintLabel.Size = new Size(414, 30);
            this.Controls.Add(this.hintLabel);

            this.Shown += OnShown;
        }

        private async void OnShown(object sender, EventArgs e)
        {
            try
            {
                bool installed = RuntimeInstaller.IsInstalled(this.info);
                if (installed)
                {
                    this.statusLabel.Text = "正在启动 CAPlayground 本地服务…";
                    this.progressBar.Value = 15;
                }
                else
                {
                    long megabytes = Math.Max(1L, this.info.Length / (1024L * 1024L));
                    this.statusLabel.Text = "首次启动：正在解压运行环境（约 " + megabytes.ToString(CultureInfo.InvariantCulture) + " MB）…";
                    this.hintLabel.Text = "首次运行会自动解压运行环境，请耐心等待；之后启动会更快。";
                    this.progressBar.Value = 1;
                }

                Progress<int> progress = new Progress<int>(delegate(int value)
                {
                    int safeValue = Math.Max(1, Math.Min(100, value));
                    this.progressBar.Value = safeValue;
                });

                await Task.Run(delegate
                {
                    RuntimeInstaller.EnsureRuntime(this.info, progress);
                });

                this.statusLabel.Text = "正在启动本地 Web 服务…";
                this.progressBar.Value = 100;
                this.hintLabel.Text = "服务就绪后会自动打开默认浏览器。";

                int port = await Task.Run(delegate
                {
                    return ServerManager.StartServer(this.info);
                });

                this.statusLabel.Text = "正在打开浏览器…";
                ServerManager.OpenBrowser(port);
                await Task.Delay(350);
                this.Close();
            }
            catch (Exception ex)
            {
                this.ExitCode = 1;
                AppLog.Write(this.info, "Launch failed: " + ex);
                this.statusLabel.Text = "启动失败。";
                MessageBox.Show(
                    this,
                    "CAPlayground 启动失败：" + Environment.NewLine + Environment.NewLine + ex.Message,
                    "CAPlayground",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
                this.Close();
            }
        }
    }

    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            PayloadInfo info;
            try
            {
                info = PayloadInfo.Load();
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    "CAPlayground 启动失败：" + Environment.NewLine + Environment.NewLine + ex.Message,
                    "CAPlayground",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
                return 1;
            }

            using (Mutex mutex = new Mutex(false, "Local\\CAPlayground.Launcher"))
            {
                bool acquired = false;
                try
                {
                    acquired = mutex.WaitOne(0);
                }
                catch (AbandonedMutexException)
                {
                    acquired = true;
                }

                if (!acquired)
                {
                    int runningPort;
                    if (ServerManager.WaitForRunningServer(info, 90000, out runningPort))
                    {
                        try
                        {
                            ServerManager.OpenBrowser(runningPort);
                            return 0;
                        }
                        catch (Exception ex)
                        {
                            MessageBox.Show(
                                "CAPlayground 启动失败：" + Environment.NewLine + Environment.NewLine + ex.Message,
                                "CAPlayground",
                                MessageBoxButtons.OK,
                                MessageBoxIcon.Error);
                            return 1;
                        }
                    }

                    MessageBox.Show(
                        "CAPlayground 正在启动，请稍候片刻后再双击此程序。",
                        "CAPlayground",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                    return 0;
                }

                try
                {
                    int existingPort;
                    if (ServerManager.TryGetRunningServer(info, out existingPort))
                    {
                        try
                        {
                            ServerManager.OpenBrowser(existingPort);
                            return 0;
                        }
                        catch (Exception ex)
                        {
                            MessageBox.Show(
                                "CAPlayground 启动失败：" + Environment.NewLine + Environment.NewLine + ex.Message,
                                "CAPlayground",
                                MessageBoxButtons.OK,
                                MessageBoxIcon.Error);
                            return 1;
                        }
                    }

                    using (SplashForm form = new SplashForm(info))
                    {
                        Application.Run(form);
                        return form.ExitCode;
                    }
                }
                finally
                {
                    try
                    {
                        mutex.ReleaseMutex();
                    }
                    catch
                    {
                    }
                }
            }
        }
    }
}
