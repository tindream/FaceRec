using Paway.WPF;
using System;
using System.Windows;

namespace FaceRec.Server
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            PMethod.InitApp(null, "FaceRec服务端");

            foreach (var arg in e.Args)
            {
                if (arg == "--help" || arg == "-h" || arg == "/?")
                {
                    MessageBox.Show(FaceServerHost.Usage, "FaceRec.Server — 命令行参数",
                        MessageBoxButton.OK, MessageBoxImage.Information);
                    Shutdown(0);
                    return;
                }
            }

            var store = SettingsStore.Load(SettingsStore.DefaultPath);
            var args = SettingsStore.Merge(store.ToArguments(), e.Args);
            var options = FaceServerHost.ParseOptions(args, out string error);
            if (options == null)
            {
                MessageBox.Show("启动参数有误：" + error + "\n\n可删除程序目录的 settings.ini 恢复默认值。\n\n" + FaceServerHost.Usage,
                    "FaceRec.Server", MessageBoxButton.OK, MessageBoxImage.Warning);
                Shutdown(1);
                return;
            }

            ViewModelLocator.Default.Main.Configure(options, args, store);
            var window = new MainWindow();
            MainWindow = window;
            window.Show();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try { ViewModelLocator.Default.Main.Shutdown(); } catch { }
            base.OnExit(e);
        }
    }
}
