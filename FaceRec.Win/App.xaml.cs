using Paway.WPF;
using System;
using System.Linq;
using System.Windows;

using FaceRec.Core;

namespace FaceRec.Win
{
    /// <summary>
    /// App.xaml 的交互逻辑
    /// <para>无启动窗体（StartupUri），由这里显式创建，方便 --selftest 命令行自测不弹窗。</para>
    /// </summary>
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            PMethod.InitApp();

            // 命令行：FaceRec.Win.exe --selftest [图片目录] [camera] [gpu] / --liveprobe [图片目录] [gpu] / --import-faces <根目录> [--gallery <目录>] [gpu]
            if (e.Args.Length > 0 &&
                (string.Equals(e.Args[0], "--selftest", StringComparison.OrdinalIgnoreCase)
                 || string.Equals(e.Args[0], "--liveprobe", StringComparison.OrdinalIgnoreCase)))
            {
                int code = SelfTest.Run(e.Args);
                Shutdown(code);
                return;
            }
            if (e.Args.Length > 0 && string.Equals(e.Args[0], "--import-faces", StringComparison.OrdinalIgnoreCase))
            {
                int code = FaceImportCommand.Run(e.Args);
                Shutdown(code);
                return;
            }
            new MainWindow().Show();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            FaceContext.Dispose();
            base.OnExit(e);
        }
    }
}
