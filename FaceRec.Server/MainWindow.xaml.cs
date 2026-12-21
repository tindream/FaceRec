using Paway.Helper;
using Paway.Model;
using Paway.WPF;
using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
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
        private WinForms.NotifyIcon notifyIcon;
        private WinForms.ToolStripMenuItem showMenuItem;
        private bool iClose;

        private void InitialTray()
        {
            if (notifyIcon != null) return;
            notifyIcon = new WinForms.NotifyIcon
            {
                BalloonTipText = "FaceRec.Server 服务开启中。"
            };
            notifyIcon.ShowBalloonTip(2000);
            notifyIcon.Text = string.IsNullOrEmpty(Title) ? "FaceRec.Server" : Title;
            notifyIcon.Visible = true;
            try
            {
                var uri = new Uri(@"pack://application:,,,/FaceRec.Server;component/logo.ico");
                var res = Application.GetResourceStream(uri);
                if (res != null)
                {
                    using (var stream = res.Stream) notifyIcon.Icon = new System.Drawing.Icon(stream);
                }
            }
            catch { }

            showMenuItem = new WinForms.ToolStripMenuItem("隐藏");
            showMenuItem.Click += ShowMenuItem_Click;
            var quitMenuItem = new WinForms.ToolStripMenuItem("退出");
            quitMenuItem.Click += QuitMenuItem_Click;
            var contextMenu = new WinForms.ContextMenuStrip();
            contextMenu.Items.Add(showMenuItem);
            contextMenu.Items.Add(quitMenuItem);
            notifyIcon.ContextMenuStrip = contextMenu;
            notifyIcon.MouseClick += NotifyIcon_MouseClick;

            StateChanged += MainWindow_StateChanged;
            Activated += MainWindow_Activated;
        }

        private void ToHide()
        {
            Visibility = Visibility.Hidden;
            if (showMenuItem != null) showMenuItem.Text = "显示";
            ShowInTaskbar = false;
        }

        private void ToShow()
        {
            Visibility = Visibility.Visible;
            if (showMenuItem != null) showMenuItem.Text = "隐藏";
            ShowInTaskbar = true;
            Activate();
        }

        private void MainWindow_StateChanged(object sender, EventArgs e)
        {
            if (WindowState == WindowState.Minimized) ToHide();
        }

        private void MainWindow_Activated(object sender, EventArgs e)
        {
            if (Visibility == Visibility.Hidden) ToShow();
        }

        private void NotifyIcon_MouseClick(object sender, WinForms.MouseEventArgs e)
        {
            if (e.Button == WinForms.MouseButtons.Left) ToShow();
        }

        private void ShowMenuItem_Click(object sender, EventArgs e)
        {
            if (Visibility == Visibility.Hidden) ToShow();
            else ToHide();
        }

        private void QuitMenuItem_Click(object sender, EventArgs e)
        {
            if (PMethod.Ask(this, $"确认退出 {Title}"))
            {
                iClose = true;
                Close();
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
                    notifyIcon.Dispose();
                    notifyIcon = null;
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
