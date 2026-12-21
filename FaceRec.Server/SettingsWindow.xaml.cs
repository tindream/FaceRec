using FaceRec.Core;
using Paway.WPF;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Windows;

namespace FaceRec.Server
{
    /// <summary>设置窗口：读取当前生效配置，保存为程序目录 settings.ini（键名与命令行参数一致）。</summary>
    public partial class SettingsWindow : WindowEXT
    {
        private readonly ServerOptions current;

        public string[] ResultArguments { get; private set; }

        public SettingsWindow(ServerOptions options, string[] activeArgs, SettingsStore store, FaceApiService svc)
        {
            InitializeComponent();
            current = options;

            tbBind.Text = options.Bind ?? "0.0.0.0";
            tbPort.Text = options.Port.ToString(CultureInfo.InvariantCulture);
            tbHttpsPort.Text = options.HttpsPort.ToString(CultureInfo.InvariantCulture);
            cbCpu.IsChecked = !options.UseGpu;
            tbThreshold.Text = options.Threshold.ToString("0.00", CultureInfo.InvariantCulture);
            tbLiveThreshold.Text = options.LivenessThreshold.ToString("0.00", CultureInfo.InvariantCulture);

            string gallery = svc != null
                ? svc.GalleryFolder
                : (string.IsNullOrWhiteSpace(options.GalleryFolder) ? FaceGallery.DefaultFolder : Path.GetFullPath(options.GalleryFolder));
            string models = svc != null
                ? svc.ModelsDir
                : (string.IsNullOrWhiteSpace(options.ModelsDir) ? Path.Combine(AppContext.BaseDirectory, "Models") : Path.GetFullPath(options.ModelsDir));
            tbGallery.Text = gallery;
            tbModels.Text = models;
            tbPublicUrl.Text = options.PublicUrl ?? "";
        }

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            ErrorText.Text = "";
            string bind = (tbBind.Text ?? "").Trim();
            string port = (tbPort.Text ?? "").Trim();
            string httpsPort = (tbHttpsPort.Text ?? "").Trim();
            string threshold = (tbThreshold.Text ?? "").Trim();
            string liveThreshold = (tbLiveThreshold.Text ?? "").Trim();
            string gallery = (tbGallery.Text ?? "").Trim();
            string models = (tbModels.Text ?? "").Trim();
            string publicUrl = (tbPublicUrl.Text ?? "").Trim();

            if (bind.Length == 0) { ErrorText.Text = "监听地址不能为空"; return; }
            if (!int.TryParse(port, out int p) || p < 1 || p > 65535) { ErrorText.Text = "HTTP 端口需为 1~65535"; return; }
            if (!int.TryParse(httpsPort, out int hp) || hp < 0 || hp > 65535) { ErrorText.Text = "HTTPS 端口需为 0~65535（0 = 不启用）"; return; }
            if (hp == p) { ErrorText.Text = "HTTP 与 HTTPS 端口不能相同"; return; }
            if (gallery.Length == 0) { ErrorText.Text = "底库目录不能为空"; return; }
            if (models.Length == 0) { ErrorText.Text = "模型目录不能为空"; return; }

            var args = new List<string>();
            args.Add("--bind"); args.Add(bind);
            args.Add("--port"); args.Add(p.ToString(CultureInfo.InvariantCulture));
            args.Add("--https-port"); args.Add(hp.ToString(CultureInfo.InvariantCulture));
            if (cbCpu.IsChecked == true) args.Add("--cpu");
            args.Add("--threshold"); args.Add(threshold);
            args.Add("--live-threshold"); args.Add(liveThreshold);

            string defaultGallery = Path.GetFullPath(FaceGallery.DefaultFolder).TrimEnd('\\', '/');
            if (!string.Equals(Path.GetFullPath(gallery).TrimEnd('\\', '/'), defaultGallery, StringComparison.OrdinalIgnoreCase))
            {
                args.Add("--gallery"); args.Add(gallery);
            }
            string defaultModels = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "Models")).TrimEnd('\\', '/');
            if (!string.Equals(Path.GetFullPath(models).TrimEnd('\\', '/'), defaultModels, StringComparison.OrdinalIgnoreCase))
            {
                args.Add("--models"); args.Add(models);
            }
            if (publicUrl.Length > 0) { args.Add("--public-url"); args.Add(publicUrl); }

            // 保留命令行/旧配置里的证书项（界面不暴露）
            if (!string.IsNullOrWhiteSpace(current.CertPath)) { args.Add("--cert"); args.Add(current.CertPath); }
            if (!string.IsNullOrWhiteSpace(current.CertPassword) && current.CertPassword != "facetest") { args.Add("--cert-pass"); args.Add(current.CertPassword); }

            var parsed = FaceServerHost.ParseOptions(args.ToArray(), out string error);
            if (parsed == null)
            {
                ErrorText.Text = error ?? "参数有误";
                return;
            }

            try
            {
                SettingsStore.FromArguments(SettingsStore.DefaultPath, args.ToArray()).Save();
            }
            catch (Exception ex)
            {
                ErrorText.Text = "保存失败：" + ex.Message;
                return;
            }

            ResultArguments = args.ToArray();
            DialogResult = true;
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }
    }
}
