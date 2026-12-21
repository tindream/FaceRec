using FaceRec.Core;
using Paway.Helper;
using Paway.Model;
using Paway.WPF;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace FaceRec.Server
{
    public class MainWindowModel : ViewModelBasePlus
    {
        #region 字段
        private ServerOptions options;
        private string[] startupArgs = Array.Empty<string>();
        private SettingsStore store;
        private FaceServerHost host;
        private string[] args;
        private bool started;
        private readonly DispatcherTimer statTimer;
        private readonly object fileLock = new object();
        private readonly string logFolder;
        private int logIndex;
        #endregion

        #region 属性
        private string _title = "FaceRec服务端";
        public string Title
        {
            get { return _title; }
            set { if (_title != value) { _title = value; OnPropertyChanged(); } }
        }

        private string _addressText = "";
        public string AddressText
        {
            get { return _addressText; }
            set { if (_addressText != value) { _addressText = value; OnPropertyChanged(); } }
        }

        private string _storageText = "";
        public string StorageText
        {
            get { return _storageText; }
            set { if (_storageText != value) { _storageText = value; OnPropertyChanged(); } }
        }

        private string _httpPortText = "";
        public string HttpPortText
        {
            get { return _httpPortText; }
            set { if (_httpPortText != value) { _httpPortText = value; OnPropertyChanged(); } }
        }

        private string _requestCountText = "0";
        public string RequestCountText
        {
            get { return _requestCountText; }
            set { if (_requestCountText != value) { _requestCountText = value; OnPropertyChanged(); } }
        }

        private string _httpsPortText = "未启用";
        public string HttpsPortText
        {
            get { return _httpsPortText; }
            set { if (_httpsPortText != value) { _httpsPortText = value; OnPropertyChanged(); } }
        }

        private string _deviceText = "启动中";
        public string DeviceText
        {
            get { return _deviceText; }
            set { if (_deviceText != value) { _deviceText = value; OnPropertyChanged(); } }
        }

        private string _livenessText = "";
        public string LivenessText
        {
            get { return _livenessText; }
            set { if (_livenessText != value) { _livenessText = value; OnPropertyChanged(); } }
        }

        private string _galleryText = "底库加载中";
        public string GalleryText
        {
            get { return _galleryText; }
            set { if (_galleryText != value) { _galleryText = value; OnPropertyChanged(); } }
        }

        private Brush _httpConnectBrush = ColorType.Warn.Color().ToBrush();
        public Brush HttpConnectBrush
        {
            get { return _httpConnectBrush; }
            set { if (_httpConnectBrush != value) { _httpConnectBrush = value; OnPropertyChanged(); } }
        }

        private Brush _httpsConnectBrush = ColorType.Info.Color().ToBrush();
        public Brush HttpsConnectBrush
        {
            get { return _httpsConnectBrush; }
            set { if (_httpsConnectBrush != value) { _httpsConnectBrush = value; OnPropertyChanged(); } }
        }

        private Brush _engineConnectBrush = ColorType.Warn.Color().ToBrush();
        public Brush EngineConnectBrush
        {
            get { return _engineConnectBrush; }
            set { if (_engineConnectBrush != value) { _engineConnectBrush = value; OnPropertyChanged(); } }
        }

        private Brush _galleryConnectBrush = ColorType.Warn.Color().ToBrush();
        public Brush GalleryConnectBrush
        {
            get { return _galleryConnectBrush; }
            set { if (_galleryConnectBrush != value) { _galleryConnectBrush = value; OnPropertyChanged(); } }
        }

        public ObservableCollection<OperLogInfo> LogList { get; } = new ObservableCollection<OperLogInfo>();
        #endregion

        public MainWindowModel()
        {
            logFolder = Path.Combine(AppContext.BaseDirectory, "logs");
            // 每秒刷新请求数 / 底库人数（后台线程写，UI 定时读）
            statTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
            statTimer.Tick += (s, e) => UpdateStats();
        }

        /// <summary>由 App 在创建窗口前注入启动配置。</summary>
        public void Configure(ServerOptions opt, string[] mergedArgs, SettingsStore loadedStore)
        {
            options = opt;
            startupArgs = mergedArgs;
            store = loadedStore;
            args = mergedArgs;
            RefreshStaticLabels(opt, null);
        }

        private void RefreshStaticLabels(ServerOptions opt, FaceApiService svc)
        {
            HttpPortText = opt.Port.ToString();
            HttpsPortText = opt.HttpsPort > 0 ? opt.HttpsPort.ToString() : "未启用";
            HttpsConnectBrush = opt.HttpsPort > 0 ? ColorType.Success.Color().ToBrush() : ColorType.Info.Color().ToBrush();

            var urls = new List<string>();
            if (!string.IsNullOrWhiteSpace(opt.PublicUrl))
            {
                urls.Add(opt.PublicUrl);
            }
            else
            {
                urls.Add($"http://localhost:{opt.Port}");
                if (opt.HttpsPort > 0) urls.Add($"https://localhost:{opt.HttpsPort}");
            }
            AddressText = string.Join("  ·  ", urls);

            string gallery = svc != null ? svc.GalleryFolder : (string.IsNullOrWhiteSpace(opt.GalleryFolder) ? FaceGallery.DefaultFolder : Path.GetFullPath(opt.GalleryFolder));
            StorageText = "底库本地目录：" + gallery + "（注册后写入 gallery.bin 与 thumbs/）";
        }

        /// <summary>窗口 Loaded 时调用（在 UI 线程）。</summary>
        public async void Start()
        {
            if (started) return;
            started = true;
            Log("FaceRec.Server 启动；参数：" + (startupArgs.Length == 0 ? "（settings.ini / 默认值）" : string.Join(" ", startupArgs)));
            Log("日志文件：" + CurrentLogFile());
            await StartHostAsync(options);
        }

        private async Task StartHostAsync(ServerOptions opt)
        {
            var newHost = new FaceServerHost(opt, OnHostLog);
            var old = host;
            host = newHost;
            if (old != null)
            {
                try { await old.StopAsync(); } catch { }
            }
            try
            {
                await Task.Run(async () => await newHost.StartAsync());
                // 启动期间若已有更新的 host（快速重启），放弃旧的成功状态处理
                if (!ReferenceEquals(host, newHost)) return;
                var svc = newHost.Service;
                RefreshStaticLabels(opt, svc);
                HttpConnectBrush = ColorType.Success.Color().ToBrush();
                EngineConnectBrush = ColorType.Success.Color().ToBrush();
                GalleryConnectBrush = ColorType.Success.Color().ToBrush();
                DeviceText = svc.DeviceText;
                LivenessText = svc.LivenessAvailable ? "活体：已加载" : "活体：未加载";
                GalleryText = $"底库 {svc.PersonCountNow} 人 / {svc.EmbeddingCountNow} 条";
                UpdateStats();
                statTimer.Start();
            }
            catch (Exception ex)
            {
                if (!ReferenceEquals(host, newHost)) return;
                HttpConnectBrush = ColorType.Error.Color().ToBrush();
                EngineConnectBrush = ColorType.Error.Color().ToBrush();
                GalleryConnectBrush = ColorType.Error.Color().ToBrush();
                if (opt.HttpsPort > 0) HttpsConnectBrush = ColorType.Error.Color().ToBrush();
                HttpPortText = opt.Port.ToString();
                DeviceText = "启动失败";
                GalleryText = "底库未加载";
                Log("启动失败：" + ex.Message, HostLogLevel.Error);
                try { PMethod.Hit(Application.Current?.MainWindow, "服务启动失败：" + ex.Message, ColorType.Error); } catch { }
            }
        }

        private void UpdateStats()
        {
            var h = host;
            if (h == null) return;
            try { RequestCountText = h.RequestCount.ToString("N0"); } catch { }
            var svc = h.Service;
            if (svc != null && h.IsRunning)
            {
                try
                {
                    GalleryText = $"底库 {svc.PersonCountNow} 人 / {svc.EmbeddingCountNow} 条";
                    DeviceText = svc.DeviceText;
                    LivenessText = svc.LivenessAvailable ? "活体：已加载" : "活体：未加载";
                }
                catch { }
            }
        }

        #region 日志
        private string CurrentLogFile()
        {
            return Path.Combine(logFolder, "server-" + DateTime.Now.ToString("yyyyMMdd") + ".log");
        }

        private void OnHostLog(HostLogLevel level, string message)
        {
            Log(message, level);
        }

        public void Log(string message, HostLogLevel level = HostLogLevel.Info)
        {
            var levelType = level == HostLogLevel.Error ? LevelType.Error : level == HostLogLevel.Warn ? LevelType.Warn : LevelType.Info;
            WriteFile(message, level);
            var app = Application.Current;
            if (app == null) return;
            if (app.Dispatcher.CheckAccess()) AddLog(message, levelType);
            else app.Dispatcher.BeginInvoke(new Action(() => AddLog(message, levelType)));
        }

        private void AddLog(string message, LevelType levelType)
        {
            lock (LogList)
            {
                var info = new OperLogInfo(message, levelType) { UserName = "服务端" };
                info.Id = ++logIndex;
                while (LogList.Count >= 5000) LogList.RemoveAt(LogList.Count - 1);
                LogList.Insert(0, info);
            }
        }

        private void WriteFile(string message, HostLogLevel level)
        {
            try
            {
                lock (fileLock)
                {
                    Directory.CreateDirectory(logFolder);
                    var tag = level == HostLogLevel.Error ? "ERROR" : level == HostLogLevel.Warn ? "WARN " : "INFO ";
                    File.AppendAllText(CurrentLogFile(), $"[{DateTime.Now:HH:mm:ss}] [{tag}] {message}{Environment.NewLine}", Encoding.UTF8);
                }
            }
            catch { }
        }

        public void ClearLog()
        {
            lock (LogList) LogList.Clear();
            Log("日志已清空");
        }
        #endregion

        #region 功能栏动作
        public override bool Action(string item)
        {
            switch (item)
            {
                case "清空":
                    ClearLog();
                    return true;
                case "设置":
                    OpenSettings();
                    return true;
                case "底库管理":
                    OpenGallery();
                    return true;
                case "关于":
                    ShowAbout();
                    return true;
                case "打开Web":
                    OpenWeb();
                    return true;
                case "复制地址":
                    CopyAddress();
                    return true;
            }
            return true;
        }

        private GalleryWindow galleryWindow;

        private void OpenGallery()
        {
            try
            {
                var svc = host?.Service;
                if (svc == null)
                {
                    PMethod.Hit(Application.Current?.MainWindow, "服务尚未启动完成，请稍后再打开底库管理", ColorType.Warn);
                    return;
                }
                if (galleryWindow != null)
                {
                    if (galleryWindow.WindowState == WindowState.Minimized) galleryWindow.WindowState = WindowState.Normal;
                    galleryWindow.Activate();
                    return;
                }
                var win = new GalleryWindow(svc) { Owner = Application.Current?.MainWindow };
                win.Closed += (s, e) => { if (ReferenceEquals(galleryWindow, win)) galleryWindow = null; };
                galleryWindow = win;
                win.Show();
            }
            catch (Exception ex)
            {
                Log("打开底库管理失败：" + ex.Message, HostLogLevel.Error);
                MessageBox.Show("打开底库管理失败：" + ex.Message, "FaceRec.Server", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void OpenSettings()
        {
            try
            {
                var svc = host?.Service;
                var dialog = new SettingsWindow(options, startupArgs, store, svc)
                {
                    Owner = Application.Current?.MainWindow,
                };
                if (dialog.ShowDialog() == true)
                {
                    Log("设置已保存到 " + SettingsStore.DefaultPath + "（重启程序后生效）");
                    try { PMethod.Hit(Application.Current?.MainWindow, "设置已保存，重启程序后生效", ColorType.Success); } catch { }
                }
            }
            catch (Exception ex)
            {
                Log("打开设置失败：" + ex.Message, HostLogLevel.Error);
                MessageBox.Show("打开设置失败：" + ex.Message, "FaceRec.Server", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void ShowAbout()
        {
            var svc = host?.Service;
            var version = typeof(MainWindowModel).Assembly.GetName().Version;
            var sb = new StringBuilder();
            sb.AppendLine("FaceRec.Server — 人脸 1:N 注册与识别后台（Web / 小程序 API）");
            sb.AppendLine("版本：" + (version != null ? version.ToString() : "1.0"));
            sb.AppendLine();
            sb.AppendLine("推理设备：" + DeviceText + (LivenessText.Length > 0 ? "；" + LivenessText : ""));
            sb.AppendLine("底库状态：" + GalleryText);
            sb.AppendLine("底库目录：" + (svc != null ? svc.GalleryFolder : "（未启动）"));
            sb.AppendLine("模型目录：" + (svc != null ? svc.ModelsDir : "（未启动）"));
            sb.AppendLine("识别阈值：" + options.Threshold.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)
                          + "；活体阈值：" + options.LivenessThreshold.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
            sb.AppendLine("监听：" + (options.Bind ?? "0.0.0.0") + " HTTP " + options.Port + (options.HttpsPort > 0 ? " / HTTPS " + options.HttpsPort : ""));
            if (!string.IsNullOrWhiteSpace(options.PublicUrl)) sb.AppendLine("对外地址：" + options.PublicUrl);
            sb.AppendLine();
            sb.AppendLine("注册的人脸特征与缩略图保存在本地底库目录（gallery.bin + thumbs/），重启后自动加载。");
            sb.AppendLine("底库管理：右上角功能栏 / 地址栏「底库管理」可查看、搜索、筛选、删除、清空底库。");
            sb.AppendLine("Web 页面已内嵌在程序中；接口：/api/health、/api/recognize、/api/register、/api/gallery、/api/thumb/{id}。");
            sb.AppendLine("小程序端：Meals 工程「我的 → 人脸识别」页面填写本服务地址。");
            MessageBox.Show(sb.ToString(), "关于 FaceRec.Server", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private string LocalWebUrl()
        {
            return "http://localhost:" + options.Port + "/";
        }

        private void OpenWeb()
        {
            try
            {
                var url = LocalWebUrl();
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                Log("打开 Web：" + url);
            }
            catch (Exception ex)
            {
                Log("打开浏览器失败：" + ex.Message, HostLogLevel.Warn);
                MessageBox.Show("打不开浏览器：" + ex.Message, "FaceRec.Server", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void CopyAddress()
        {
            try
            {
                var url = string.IsNullOrWhiteSpace(options.PublicUrl) ? LocalWebUrl() : options.PublicUrl;
                Clipboard.SetText(url);
                Log("已复制地址：" + url);
                try { PMethod.Hit(Application.Current?.MainWindow, "已复制地址", ColorType.Success); } catch { }
            }
            catch (Exception ex)
            {
                Log("复制地址失败：" + ex.Message, HostLogLevel.Warn);
            }
        }
        #endregion

        /// <summary>退出前停止 Kestrel 并释放模型（App.OnExit 调用，在 UI 线程上，不能直接同步等待异步任务）。</summary>
        public void Shutdown()
        {
            try { statTimer.Stop(); } catch { }
            var h = host;
            host = null;
            if (h == null) return;
            try
            {
                // 放到后台线程执行，避免 StopAsync 的 await 回到被阻塞的 UI 线程造成死锁；
                // 限时等待，即使停止过程卡住也能正常退出。
                var task = Task.Run(() => h.StopAsync());
                if (!task.Wait(TimeSpan.FromSeconds(6)))
                {
                    try { Log("停止服务超时，直接退出", HostLogLevel.Warn); } catch { }
                }
            }
            catch { }
        }
    }
}
