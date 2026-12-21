using Paway.Helper;
using Paway.Model;
using Paway.WPF;
using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Forms;
using WinForms = System.Windows.Forms;

namespace FaceRec.Server
{
    /// <summary>
    /// FaceRec.Server 主窗口：参考 Meals.Server 的状态栏 + 日志列表 + 底部状态条 + 右侧功能栏 + 托盘。
    /// 关闭窗口收进托盘，服务继续监听；真正退出走托盘菜单。
    /// </summary>
    public partial class MainWindow : WindowEXT
    {
        public MainWindow()
        {
            InitializeComponent();
            Loaded += (s, e) =>
            {
                var model = DataContext as MainWindowModel ?? ViewModelLocator.Default.Main;
                model.Start();
            };
        }

        public override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            InitialTray();
        }

        #region 托盘图标
        private NotifyIcon notifyIcon;
        private ToolStripMenuItem showMenuItem;
        private bool iClose;

        /// <summary>
        /// 此方法用于制作右下角的图标。
        /// </summary>
        private void InitialTray()
        {
            //窗体打开的时候隐藏。
            //this.Visibility = Visibility.Hidden;
            //实例化NotifyIcon以及为其设置属性。
            notifyIcon = new NotifyIcon
            {
                //当运行程序的时候右下角先显示服务开启中。
                BalloonTipText = "服务开启中。"
            };
            //服务开启中这几个字显示的秒数。
            notifyIcon.ShowBalloonTip(2000);
            //当光标放在上面之后，显示视频预览几个字。
            notifyIcon.Text = Title;
            //图标在通知栏区域中可见。
            notifyIcon.Visible = true;
            //设置图标。 
            var uri = new Uri(@"pack://application:,,,/FaceRec.Server;component/logo.ico");
            notifyIcon.Icon = uri.ToIcon();
            //设置菜单栏。有3个item选项，分别是显示、隐藏、退出。并为其添加事件。
            this.showMenuItem = new ToolStripMenuItem("隐藏");
            showMenuItem.Click += ShowMenuItem_Click;
            var quitMenuItem = new ToolStripMenuItem("退出");
            quitMenuItem.Click += QuitMenuItem_Click;
            var contextMenu = new ContextMenuStrip();
            contextMenu.Items.Add(showMenuItem);
            contextMenu.Items.Add(quitMenuItem);
            //为notifyIconContextMenu。 
            notifyIcon.ContextMenuStrip = contextMenu;
            //notifyIcon的MouseDown事件。
            notifyIcon.MouseClick += NotifyIcon_MouseClick;
            //窗体的StateChanged事件。
            this.StateChanged += MainWindow_StateChanged;
            this.Activated += MainWindow_Activated;
        }
        private void ToHide()
        {
            this.Visibility = Visibility.Hidden;
            this.showMenuItem.Text = "显示";
            //不让在任务栏显示。
            this.ShowInTaskbar = false;
        }
        private void ToShow()
        {
            this.Visibility = Visibility.Visible;
            this.showMenuItem.Text = "隐藏";
            //不让在任务栏显示。
            this.ShowInTaskbar = true;
            //将窗口至于前台并激活。
            var hwnd = this.Handle();
            Win32Helper.ActiveForm(hwnd);
        }
        private void MainWindow_StateChanged(object sender, EventArgs e)
        {
            //如果最小化就隐藏。
            if (this.WindowState == WindowState.Minimized) ToHide();
        }
        private void MainWindow_Activated(object sender, EventArgs e)
        {
            if (this.Visibility == Visibility.Hidden) ToShow();
        }
        private void NotifyIcon_MouseClick(object sender, System.Windows.Forms.MouseEventArgs e)
        {
            //如果点击了鼠标左键。
            if (e.Button == MouseButtons.Left) ToShow();
        }
        private void ShowMenuItem_Click(object sender, EventArgs e)
        {
            //切换。
            if (this.Visibility == Visibility.Hidden) ToShow();
            else ToHide();
        }
        private void QuitMenuItem_Click(object sender, EventArgs e)
        {
            if (PMethod.Ask(this, $"确认退出 {Title}"))
            {
                iClose = true;
                this.Close();
            }
        }
        protected override void OnClosing(CancelEventArgs e)
        {
            if (notifyIcon != null)
            {
                if (!iClose)
                {
                    e.Cancel = true;
                    ToHide();
                }
                else
                {
                    notifyIcon.Visible = false;
                }
            }
            base.OnClosing(e);
        }

        #endregion

        private void DataGrid_CleanUpVirtualizedItem(object sender, CleanUpVirtualizedItemEventArgs e)
        {
            // 日志行无额外资源，保留以匹配 DataGridEXT 的可视化回收
        }
    }
}
