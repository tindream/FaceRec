using CommunityToolkit.Mvvm.Messaging;
using Paway.WPF;
using System.Windows;

namespace FaceRec
{
    /// <summary>
    /// MainWindow.xaml 的交互逻辑
    /// </summary>
    public partial class MainWindow : WindowEXT
    {
        public MainWindow()
        {
            InitializeComponent();
        }

        public override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            // 把 Frame 交给 MainWindowModel，由它按标签切换页面
            WeakReferenceMessenger.Default.Send(new MainLoadMessage() { Obj = frame });
        }
    }
}
